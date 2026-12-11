using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterVehicleWorkshopCatalogDigestStreamingTests
{
    [DataTestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public void Every_variant_matches_prechange_rows_ordering_and_culture(int variant)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            foreach (string culture in new[] { "", "fr-FR", "ar-SA" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                CharacterVehicleWorkshopCatalog catalog = Catalog();
                AssertEquivalent(catalog, variant);
                // Distinct keys sort independently of input order. Duplicate keys
                // deliberately retain their input order, including factory ordinals.
                var unique = catalog with { Chassis = catalog.Chassis.Take(3).ToArray() };
                Assert.AreEqual(Actual(unique, variant), Actual(unique with
                {
                    Chassis = unique.Chassis.Reverse().ToArray()
                }, variant));
                var ties = catalog with { Chassis = [catalog.Chassis[2], catalog.Chassis[3]] };
                Assert.AreNotEqual(Actual(ties, variant), Actual(ties with
                {
                    Chassis = ties.Chassis.Reverse().ToArray()
                }, variant));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [DataTestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public void Nulls_empty_rows_and_utf16_chunk_boundaries_match_prechange(int variant)
    {
        AssertEquivalent(new(null!, null!, null!, null!, null!), variant);
        AssertEquivalent(new(null!, [null!], [null!], [null!], "ignored"), variant);
        CharacterVehicleWorkshopCatalog catalog = Catalog();
        AssertEquivalent(catalog with
        {
            Binding = catalog.Binding with
            {
                RulesetId = null!, ProfileId = "", SemanticsVersion = "\ud800",
                ProfileDigest = "\udc00\r\n", GearDigest = null!, OverlayDigest = "\n"
            }
        }, variant);

        // Sweep across the encoder's 4096-byte output boundary with one-, two-,
        // three- and four-byte characters, valid pairs and isolated surrogates.
        foreach (int padding in new[] { 4089, 4090, 4091, 4092, 4093, 4094, 4095, 4096, 4097, 8191, 131071 })
        {
            string value = new string('x', padding) + "éΩ\ud83d\ude80\ud800\ud800X\udc00\r\n|\0\ufeff\ud800";
            AssertEquivalent(catalog with
            {
                Binding = catalog.Binding with { ProfileId = value, SemanticsVersion = "\udc00" },
                Chassis = [Chassis(1, value) with
                {
                    UnsupportedReason = value,
                    FactoryGears = [Gear(1, value) with { UnsupportedReason = value }],
                    FactoryModifications = [FactoryModification(1, value) with { UnsupportedReason = value }]
                }],
                Modifications = [Modification(1, value) with { UnsupportedReason = value }],
                WeaponMountComponents = [Component(1, value) with { UnsupportedReason = value }]
            }, variant);
        }
    }

    [TestMethod]
    public void Historical_variants_remain_distinct_and_mutable_catalogs_are_rehashed()
    {
        var chassis = new List<CharacterVehicleWorkshopChassisEntry> { Chassis(1, "original") };
        CharacterVehicleWorkshopCatalog catalog = Catalog() with { Chassis = chassis };
        string[] before = Enumerable.Range(0, 4).Select(v => Actual(catalog, v)).ToArray();
        Assert.AreEqual(4, before.Distinct().Count());
        for (int variant = 0; variant < 4; variant++) AssertEquivalent(catalog, variant);
        chassis[0] = chassis[0] with { Name = "changed\nsource" };
        for (int variant = 0; variant < 4; variant++)
        {
            AssertEquivalent(catalog, variant);
            Assert.AreNotEqual(before[variant], Actual(catalog, variant));
        }
        chassis[0] = chassis[0] with { Name = "original" };
        for (int variant = 0; variant < 4; variant++) Assert.AreEqual(before[variant], Actual(catalog, variant));
    }

    [DataTestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public void Large_catalog_matches_prechange_without_whole_catalog_allocations(int variant)
    {
        // Repeated references keep fixture construction small while requiring
        // 12 MiB of canonical text, plus factory rows, on every digest invocation.
        string name = new('x', 2048);
        var modification = Modification(1, name);
        var gear = Gear(1, name);
        CharacterVehicleWorkshopCatalog catalog = Catalog() with
        {
            Chassis = [Chassis(1, name) with { FactoryGears = Enumerable.Repeat(gear, 512).ToArray() }],
            Modifications = Enumerable.Repeat(modification, 6000).ToArray(),
            WeaponMountComponents = []
        };
        // Warm both paths before measuring per-thread allocation. The budget is
        // relative to the byte-equivalent prechange implementation, not elapsed time.
        AssertEquivalent(Catalog(), variant);
        long start = GC.GetAllocatedBytesForCurrentThread();
        string expected = Materialized(catalog, variant);
        long materializedBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        string actual = Actual(catalog, variant);
        long streamingBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.AreEqual(expected, actual);
        Assert.IsTrue(streamingBytes < materializedBytes * 0.75,
            $"Streaming allocated {streamingBytes:N0}; materialized allocated {materializedBytes:N0} bytes.");
    }

    [TestMethod]
    public void Empty_catalog_matches_independent_literal_payload_and_has_no_hash_prefix()
    {
        const string payload = "sr5-vehicle-workshop-catalog-v3\n\n\n\n\n\n\n\n\nFalse\n0\nFalse\n0\nFalse";
        string expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        Assert.AreEqual("ff0aec99bd3f43d96d94c08ec29dcb9c1af5fa1bb3bd7f096a2d39708114eecd", expected);
        for (int variant = 0; variant < 4; variant++)
        {
            string actual = Actual(new(null!, [], [], [], "ignored"), variant);
            Assert.AreEqual(expected, actual);
            Assert.AreEqual(64, actual.Length);
            Assert.IsTrue(actual.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'));
        }
    }

    private static void AssertEquivalent(CharacterVehicleWorkshopCatalog catalog, int variant)
        => Assert.AreEqual(Materialized(catalog, variant), Actual(catalog, variant), $"Variant {variant}");

    private static string Actual(CharacterVehicleWorkshopCatalog catalog, int variant) => variant switch
    {
        0 => CharacterVehicleWorkshopRules.ComputeCatalogDigest(catalog),
        1 => CharacterVehicleWorkshopRules.ComputeLegacySlotCatalogDigest(catalog),
        2 => CharacterVehicleWorkshopRules.ComputeLegacyVariantCatalogDigest(catalog),
        3 => CharacterVehicleWorkshopRules.ComputeLegacyCategoryCatalogDigest(catalog),
        _ => throw new ArgumentOutOfRangeException(nameof(variant))
    };

    private static string Materialized(CharacterVehicleWorkshopCatalog catalog, int variant) => variant switch
    {
        0 => VehicleWorkshopMaterializedDigestOracle.ComputeCatalogDigest(catalog),
        1 => VehicleWorkshopMaterializedDigestOracle.ComputeLegacySlotCatalogDigest(catalog),
        2 => VehicleWorkshopMaterializedDigestOracle.ComputeLegacyVariantCatalogDigest(catalog),
        3 => VehicleWorkshopMaterializedDigestOracle.ComputeLegacyCategoryCatalogDigest(catalog),
        _ => throw new ArgumentOutOfRangeException(nameof(variant))
    };

    private static Guid Id(int value) => new(value, 0, 0, new byte[8]);
    private static CharacterVehicleWorkshopAvailability Availability => new(7, CharacterVehicleWorkshopLegality.Restricted, true);

    private static CharacterVehicleWorkshopCatalog Catalog() => new(
        new("sr5", "profile\r\nwith|separators", "v3", "profile-digest", "vehicles", "weapons", "gear", "overlay",
            true, 1.2300m, false, -2.50m, true),
        [Chassis(3, "unresolved") with
        {
            SourceDroneModificationSlots = null, SourceAdditionalModificationSlots = null,
            SourceCategoryModificationSlots = null, LegacyVariantProjection = null, LegacyCategoryProjection = null,
            Availability = null!, FactoryGears = null!, FactoryModifications = null!, Name = null!, UnsupportedReason = null!
        }, null!, Chassis(1, "first duplicate"), Chassis(1, "second duplicate")],
        [Modification(3, "third") with { AllowedChassis = null!, Availability = null!, Name = null!, UnsupportedReason = null! },
            null!, Modification(1, "first"), Modification(1, "second")],
        [Component(3, "third") with
        {
            AllowedChassis = null!, RequiredComponents = null!, ForbiddenComponents = null!, Availability = null!, Name = null!
        }, null!, Component(1, "first"), Component(1, "second")], "ignored-declared-digest");

    private static CharacterVehicleWorkshopChassisEntry Chassis(int id, string name) => new(
        new(Id(id)), CharacterVehicleChassisKind.Drone, CharacterVehicleChassisPosture.GmApprovedCustom,
        name, "category|\r\nΩ", -1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 1234.5600m,
        Availability, "source\nbook", "12|34", "gm-digest", CharacterVehicleWorkshopProjectionStatus.Exact, "reason\n",
        [Gear(9, "late"), null!, Gear(2, "tie-a"), Gear(2, "tie-b"), Gear(-1, "early") with
            { Availability = null!, Name = null!, UnsupportedReason = null! }],
        [FactoryModification(9, "late"), null!, FactoryModification(2, "tie-a"), FactoryModification(2, "tie-b"),
            FactoryModification(-1, "early") with { Availability = null!, Name = null!, UnsupportedReason = null! }])
    {
        SourceDroneModificationSlots = 20,
        SourceAdditionalModificationSlots = 21,
        SourceCategoryModificationSlots = new(1, -2, 3, -4, 5, 0, true),
        LegacyVariantProjection = new(22, CharacterVehicleWorkshopProjectionStatus.Unsupported, "variant\nreason\ud800"),
        LegacyCategoryProjection = new(23, CharacterVehicleWorkshopProjectionStatus.Unsupported, "category\nreason\udc00")
    };

    private static CharacterVehicleWorkshopFactoryGearEntry Gear(int ordinal, string name) => new(
        new(Id(ordinal)), new(Id(1)), ordinal, new(Id(100)), name, "gear|category", "[2]", "0", "1", "6", 3, 1.2300m,
        Availability, "0.25", "book", "42", true, "source-digest", "instruction-digest",
        CharacterVehicleWorkshopProjectionStatus.Unsupported, "gear\r\nreason");

    private static CharacterVehicleWorkshopFactoryModificationEntry FactoryModification(int ordinal, string name) => new(
        new(Id(ordinal)), new(Id(1)), ordinal, new(Id(101)), name, "mod|category", "limit", "slots", "capacity", 2,
        "4", "rating-label", 3, Availability, "123.40", "extra\n", "book", "page", "subsystems", "mount-categories",
        1.2500m, -2.50m, "ammo", true, "source-digest", "instruction-digest",
        CharacterVehicleWorkshopProjectionStatus.Unsupported, "factory-mod\r\nreason");

    private static CharacterVehicleWorkshopModificationEntry Modification(int id, string name) => new(
        new(Id(id)), name, "mod|category", -1, 6, 100.2500m, -1.500m, 1, 2, 3, 4, Availability, "book", "page",
        [new(Id(3)), new(Id(1)), new(Id(3))], CharacterVehicleWorkshopProjectionStatus.Unsupported, "mod\nreason");

    private static CharacterVehicleWeaponMountComponentEntry Component(int id, string name) => new(
        new(Id(id)), CharacterVehicleWeaponMountComponentKind.Flexibility, name, 12.500m, 2, 3, Availability,
        "book", "page", [new(Id(3)), new(Id(1)), new(Id(3))], [new(Id(3)), new(Id(1)), new(Id(3))],
        [new(Id(4)), new(Id(2)), new(Id(4))], CharacterVehicleWorkshopProjectionStatus.Unsupported, "mount\nreason");
}
