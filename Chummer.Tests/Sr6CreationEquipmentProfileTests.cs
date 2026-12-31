using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Workspaces;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class Sr6CreationFoundationTests
{
    [TestMethod]
    [DataRow("human")]
    [DataRow("dwarf")]
    [DataRow("troll")]
    public void Equipment_completion_catalog_retains_every_purchase_option_and_its_historical_wire_shape(string metatype)
    {
        var catalog = Sr6CreationGearRules.Catalog(metatype);
        var completion = Sr6CreationGearRules.CompletionCatalog(metatype);
        CollectionAssert.AreEqual(catalog.ToArray(), completion.Select(row => row.Option).ToArray());
        var historical = catalog.Select(HistoricalEquipmentPurchaseOption).ToArray();
        CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(historical), JsonSerializer.SerializeToUtf8Bytes(catalog));
        Assert.AreEqual(Sr6CreationFoundationIntegrity.Digest(historical), Sr6CreationFoundationIntegrity.Digest(catalog));

        var firstAid = completion.Single(row => row.Option.Id == "first-aid-kit");
        Assert.IsTrue(firstAid.Option.Available);
        Assert.IsNull(firstAid.Option.UnavailableReason);
        Assert.IsFalse(firstAid.RuntimeStatsAvailable);
        Assert.AreEqual("equipment-runtime-stats", firstAid.CompletionBlocker);
        Assert.AreEqual("sr6_core_de_2024:p283", firstAid.Option.SourceAnchorId);
        foreach (var row in completion.Where(row => row.Option.CategoryId is "medical" or "credstick"))
        {
            Assert.IsFalse(row.RuntimeStatsAvailable, row.Option.Id);
            Assert.AreEqual("equipment-runtime-stats", row.CompletionBlocker, row.Option.Id);
        }
    }

    [TestMethod]
    public void Equipment_completion_guidance_preserves_the_historical_gear_authority_digest()
    {
        using var fixture = new Fixture();
        var foundation = fixture.Preview(KarmaSeed("Priority"));
        var catalog = Sr6CreationGearRules.CompletionCatalog(foundation.Selection.MetatypeId);
        var result = Sr6CreationGearRules.Evaluate(foundation,
            new([new(Guid.NewGuid(), "lined-coat", 1), new(Guid.NewGuid(), "first-aid-kit", 1)]));
        Assert.IsNotNull(result.Value);
        string historicalAuthority = Sr6CreationFoundationIntegrity.Digest(new
        {
            Schema = "chummer.sr6.creation-gear.v1", Sr6CreationGearRules.SourceAnchor, Sr6CreationFoundationRules.CoreSourceSha256,
            foundation.Binding.AuthorityDigest, foundation.Selection.MetatypeId,
            Catalog = catalog.Select(row => HistoricalEquipmentPurchaseOption(row.Option)).ToArray(),
            KarmaAuthorityDigest = foundation.Karma?.AuthorityDigest,
            budget = foundation.Karma?.ResourcesNuyen ?? foundation.Budget.ResourcesNuyen,
            Sr6CreationGearRules.MaximumAvailability, Sr6CreationGearRules.MaximumCarryOver
        });
        Assert.AreEqual(historicalAuthority, result.Value.AuthorityDigest);
        foreach (var item in result.Value.Items)
            CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(new
            {
                item.Choice, Option = HistoricalEquipmentPurchaseOption(item.Option), item.TotalPrice
            }), JsonSerializer.SerializeToUtf8Bytes(item));
    }

    [TestMethod]
    public void Equipment_completion_catalog_matches_real_cold_loaded_profiles_for_every_purchasable_option()
    {
        using var fixture = new Fixture();
        var seed = KarmaSeed("Priority") with
        {
            Assignments = [new("heritage", "D"), new("talent", "E"), new("attributes", "B"),
                new("skills", "C"), new("resources", "A")]
        };
        decimal budget = fixture.Preview(seed).Budget.ResourcesNuyen;
        var batch = new List<Sr6CreationGearCompletionOption>();
        decimal spent = 0;
        foreach (var row in Sr6CreationGearRules.CompletionCatalog("human").Where(row => row.Option.Available))
        {
            Assert.IsTrue(row.Option.UnitPrice <= budget, row.Option.Id);
            if (batch.Count == Sr6CreationGearLimits.MaximumItems || spent + row.Option.UnitPrice > budget)
                VerifyBatch();
            batch.Add(row);
            spent += row.Option.UnitPrice;
        }
        if (batch.Count > 0) VerifyBatch();

        void VerifyBatch()
        {
            var selection = seed with { Gear = new(batch.Select(row => new Sr6CreationGearChoice(Guid.NewGuid(), row.Option.Id, 1)).ToArray()) };
            Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
            var cold = new Sr6CreationFoundationService(new FileWorkspaceStore(fixture.Directory), fixture.Owner);
            var state = cold.Load(fixture.Stamp, fixture.Id).Value!;
            var profiles = state.DraftSummary!.Equipment;
            Assert.AreEqual(batch.Count, profiles.Count);
            foreach (var row in batch)
            {
                var profile = profiles.Single(profile => profile.CatalogId == row.Option.Id);
                Assert.AreEqual(profile.StatisticsAvailable, row.RuntimeStatsAvailable, row.Option.Id);
                Assert.AreEqual(profile.StatisticsAvailable ? null : "equipment-runtime-stats", row.CompletionBlocker, row.Option.Id);
                CollectionAssert.Contains(profile.SourceAnchorIds.ToArray(), row.Option.SourceAnchorId);
            }
            var projection = cold.ProjectCharacter(fixture.Stamp, state.Binding).Value!;
            Assert.AreEqual(batch.Any(row => !row.RuntimeStatsAvailable), projection.IncompleteDomains.Contains("equipment-runtime-stats"));
            var xml = XDocument.Parse(projection.Document.Content);
            foreach (var row in batch)
            {
                var item = xml.Descendants("sr6id").Single(id => id.Value == row.Option.Id).Parent!;
                Assert.AreEqual(row.RuntimeStatsAvailable, (bool)item.Element("sr6runtimestatsavailable")!, row.Option.Id);
                Assert.AreEqual("false", item.Element("equipped")!.Value);
            }
            batch.Clear();
            spent = 0;
        }
    }

    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Equipment_completion_warning_keeps_draft_save_edit_remove_and_finalization_gate(string method)
    {
        using var fixture = new Fixture(method);
        var itemId = Guid.NewGuid();
        var coat = new Sr6CreationGearChoice(Guid.NewGuid(), "lined-coat", 1);
        var selection = KarmaSeed(method) with
        {
            Karma = new([], [], 2), Knowledge = new("German", [], []), Contacts = new([]),
            Gear = new([coat, new(itemId, "first-aid-kit", 1)]), Lifestyle = new("street", 1)
        };
        var request = fixture.Request(selection);
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, request).Value);
        var saved = fixture.Store.Get(fixture.Id).Value!;
        byte[] savedBytes = JsonSerializer.SerializeToUtf8Bytes(saved);
        string savedDigest = Sr6CreationFoundationIntegrity.Digest(saved);
        var review = fixture.Service.ReviewFinalization(fixture.Stamp, fixture.Binding).Value!;
        byte[] reviewBytes = JsonSerializer.SerializeToUtf8Bytes(review);
        Assert.IsFalse(review.CanFinalize);
        CollectionAssert.Contains(review.Blockers.ToArray(), "equipment-runtime-stats");

        Assert.IsFalse(Sr6CreationGearRules.CompletionCatalog(selection.MetatypeId)
            .Single(row => row.Option.Id == "first-aid-kit").RuntimeStatsAvailable);
        Assert.IsNull(fixture.Service.ConfirmFinalization(fixture.Stamp,
            new(review.Binding, review.ReviewDigest, Guid.NewGuid(), true, true)).Value);
        var cold = new Sr6CreationFoundationService(new FileWorkspaceStore(fixture.Directory), fixture.Owner);
        var state = cold.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.AreEqual(request.PreviewDigest, state.Selection!.PreviewDigest);
        Assert.IsTrue(cold.Confirm(fixture.Stamp, request).Value!.Replayed);
        CollectionAssert.AreEqual(savedBytes, JsonSerializer.SerializeToUtf8Bytes(fixture.Store.Get(fixture.Id).Value!));
        Assert.AreEqual(savedDigest, Sr6CreationFoundationIntegrity.Digest(fixture.Store.Get(fixture.Id).Value!));
        CollectionAssert.AreEqual(reviewBytes, JsonSerializer.SerializeToUtf8Bytes(cold.ReviewFinalization(fixture.Stamp, state.Binding).Value!));

        selection = selection with { Gear = new([coat, new(itemId, "first-aid-kit", 2)]) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
        state = cold.Load(fixture.Stamp, fixture.Id).Value!;
        var edited = state.Selection!.Gear!.Items.Single(row => row.Choice.Id == itemId);
        Assert.AreEqual(2, edited.Choice.Quantity);
        Assert.AreEqual(100m, edited.TotalPrice);
        CollectionAssert.Contains(cold.ReviewFinalization(fixture.Stamp, state.Binding).Value!.Blockers.ToArray(), "equipment-runtime-stats");

        selection = selection with { Gear = new([coat]) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
        state = cold.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.AreEqual(coat.Id, state.Selection!.Gear!.Items.Single().Choice.Id);
        var ready = cold.ReviewFinalization(fixture.Stamp, state.Binding).Value!;
        Assert.IsTrue(ready.CanFinalize, string.Join(",", ready.Blockers));
        var finalized = cold.ConfirmFinalization(fixture.Stamp, new(ready.Binding, ready.ReviewDigest, Guid.NewGuid(), true, true)).Value!;
        Assert.IsNotNull(finalized);
        byte[] receiptBytes = JsonSerializer.SerializeToUtf8Bytes(finalized.Receipt);
        _ = Sr6CreationGearRules.CompletionCatalog(selection.MetatypeId);
        var reopened = new Sr6CreationFoundationService(new FileWorkspaceStore(fixture.Directory), fixture.Owner);
        CollectionAssert.AreEqual(receiptBytes, JsonSerializer.SerializeToUtf8Bytes(reopened.LoadFinalization(fixture.Stamp, fixture.Id).Value!));
        Assert.AreEqual(ready.Document.Content, fixture.Store.Get(fixture.Id).Value!.Document.Content);
    }

    [TestMethod]
    public void Equipment_completion_support_does_not_override_purchase_availability_or_budget()
    {
        using var fixture = new Fixture();
        var catalog = Sr6CreationGearRules.CompletionCatalog("human");
        foreach (string id in new[] { "ares-red-dog", "aztechnology-tlaloc" })
        {
            var row = catalog.Single(row => row.Option.Id == id);
            Assert.IsTrue(row.RuntimeStatsAvailable);
            Assert.IsNull(row.CompletionBlocker);
            Assert.IsFalse(row.Option.Available);
            Assert.AreEqual(Sr6CreationGearBlockers.AvailabilityExceeded, row.Option.UnavailableReason);
            CollectionAssert.Contains(fixture.Service.Preview(fixture.Stamp, fixture.Binding,
                KarmaSeed("Priority") with { Gear = new([new(Guid.NewGuid(), id, 1)]) }).Blockers.ToArray(), Sr6CreationGearBlockers.AvailabilityExceeded);
        }
        var expensive = catalog.Single(row => row.Option.Id == "fairlight-excalibur");
        Assert.IsTrue(expensive.Option.Available);
        Assert.IsTrue(expensive.RuntimeStatsAvailable);
        CollectionAssert.Contains(fixture.Service.Preview(fixture.Stamp, fixture.Binding,
            KarmaSeed("Priority") with { Gear = new([new(Guid.NewGuid(), expensive.Option.Id, 1)]) }).Blockers.ToArray(), Sr6CreationGearBlockers.BudgetExceeded);
    }

    // The pre-guidance wire contract: new fields must not enter saved purchases or authority hashes.
    private static object HistoricalEquipmentPurchaseOption(Sr6CreationGearOption option) => new
    {
        option.Id, option.SourceName, option.CategoryId, option.Availability, option.Legality,
        option.BasePrice, option.SizeSurchargePercent, option.UnitPrice, option.Rating,
        option.Available, option.UnavailableReason, option.SourceAnchorId
    };

    [TestMethod]
    [DataRow("actioneer-suit", 2, 6)]
    [DataRow("chameleon-suit", 2, 4)]
    [DataRow("full-body-armor", 5, 10)]
    [DataRow("lined-coat", 3, 7)]
    [DataRow("synthleather-jacket", 1, 3)]
    [DataRow("armor-jacket", 4, 8)]
    [DataRow("armor-clothing", 2, 4)]
    [DataRow("armor-vest", 3, 6)]
    [DataRow("urban-explorer", 3, 6)]
    public void Equipment_profiles_retain_source_armor_without_equipping_or_changing_purchase_bytes(string catalogId, int defense, int capacity)
    {
        using var fixture = new Fixture();
        var choice = new Sr6CreationGearChoice(Guid.NewGuid(), catalogId, 2);
        var selection = KarmaSeed("Priority") with { Gear = new([choice]) };
        var request = fixture.Request(selection);
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, request).Value);
        var stored = fixture.Store.Get(fixture.Id).Value!;
        string bytes = Sr6CreationFoundationIntegrity.Digest(stored);
        var state = new Sr6CreationFoundationService(new FileWorkspaceStore(fixture.Directory), fixture.Owner).Load(fixture.Stamp, fixture.Id).Value!;
        var profile = state.DraftSummary!.Equipment.Single();
        Assert.AreEqual(choice.Id, profile.ItemId);
        Assert.AreEqual(2, profile.Quantity);
        Assert.IsTrue(profile.StatisticsAvailable);
        Assert.AreEqual(new Sr6CreationArmorProfile(defense, capacity), profile.Armor);
        Assert.IsNull(profile.Matrix);
        Assert.AreEqual(Sr6CreationFoundationRules.CoreSourceSha256, profile.SourceSha256);
        CollectionAssert.Contains(profile.SourceAnchorIds.ToArray(), "sr6_core_de_2024:p266");
        Assert.IsTrue(profile.Traits.Any(row => row.Id == "armor-does-not-stack"));
        if (catalogId == "chameleon-suit")
        {
            Assert.AreEqual(1, profile.Traits.Single(row => row.Id == "active-suit-stealth-edge").Value);
            Assert.AreEqual(2, profile.Traits.Single(row => row.Id == "wireless-suit-defense-bonus").Value);
        }
        if (catalogId == "urban-explorer") Assert.IsTrue(profile.Traits.Any(row => row.Id == "included-biomonitor"));
        var projection = fixture.Service.ProjectCharacter(fixture.Stamp, fixture.Binding).Value!;
        var root = XDocument.Parse(projection.Document.Content).Root!;
        var armor = root.Element("armors")!.Element("armor")!;
        Assert.AreEqual("false", armor.Element("equipped")!.Value);
        Assert.AreEqual(defense, (int)armor.Element("sr6equipmentprofile")!.Element("armor")!.Element("defenseratingbonus")!);
        Assert.AreEqual(1, (int)root.Element("sr6creationprojection")!.Element("derived")!.Elements("stat")
            .Single(row => row.Attribute("id")!.Value == "unarmored-defense-rating").Element("value")!);
        Assert.AreEqual(request.PreviewDigest, state.Selection!.PreviewDigest);
        Assert.AreEqual(bytes, Sr6CreationFoundationIntegrity.Digest(fixture.Store.Get(fixture.Id).Value!));
        Assert.IsTrue(fixture.Service.Confirm(fixture.Stamp, request).Value!.Replayed);
    }

    [TestMethod]
    [DataRow("meta-link", 1, 1, 0, 0)]
    [DataRow("sony-emperor", 2, 1, 1, 1)]
    [DataRow("renraku-sensei", 3, 2, 0, 1)]
    [DataRow("erika-elite", 4, 2, 1, 2)]
    [DataRow("hermes-ikon", 5, 3, 0, 2)]
    [DataRow("transys-avalon", 6, 3, 1, 3)]
    [DataRow("erika-mcd6", 1, 4, 3, 2)]
    [DataRow("spinrad-falcon", 2, 5, 4, 4)]
    [DataRow("mct360", 3, 6, 5, 6)]
    [DataRow("renraku-kitsune", 4, 7, 6, 8)]
    [DataRow("shiawase-cyber6", 5, 8, 7, 10)]
    [DataRow("fairlight-excalibur", 6, 9, 8, 12)]
    [DataRow("rcc-scrap", 1, 3, 2, -1)]
    [DataRow("allegiance-control-center", 2, 3, 3, -1)]
    [DataRow("essy-dronemaster", 3, 4, 4, -1)]
    [DataRow("horizon-overseer", 4, 5, 4, -1)]
    [DataRow("maersk-spider", 4, 4, 5, -1)]
    [DataRow("vulcan-liegelord", 5, 6, 5, -1)]
    [DataRow("proteus-poseidon", 5, 5, 6, -1)]
    [DataRow("transys-eidolon", 6, 6, 5, -1)]
    public void Equipment_profiles_preserve_matrix_attribute_pairs_zero_and_absent_values(string id, int rating, int first, int second, int programs)
    {
        using var fixture = new Fixture();
        var selection = KarmaSeed("Priority") with { Assignments = [new("heritage", "D"), new("talent", "E"),
            new("attributes", "B"), new("skills", "C"), new("resources", "A")],
            Gear = new([new(Guid.NewGuid(), id, 1)]) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
        var state = fixture.Service.Load(fixture.Stamp, fixture.Id).Value!;
        var profile = state.DraftSummary!.Equipment.Single();
        var device = profile.Matrix!;
        Assert.IsTrue(profile.StatisticsAvailable);
        Assert.IsNull(profile.Armor);
        Assert.AreEqual(rating, device.DeviceRating);
        bool deck = state.Selection!.Gear!.Items.Single().Option.CategoryId == "cyberdeck";
        Assert.AreEqual(first, deck ? device.Attack : device.DataProcessing);
        Assert.AreEqual(second, deck ? device.Sleaze : device.Firewall);
        if (deck) { Assert.IsNull(device.DataProcessing); Assert.IsNull(device.Firewall); }
        else { Assert.IsNull(device.Attack); Assert.IsNull(device.Sleaze); }
        Assert.AreEqual(programs < 0 ? (int?)null : programs, device.ActiveProgramSlots);
        Assert.AreEqual(programs < 0 ? rating * 3 : deck ? (int?)null : first, device.MaximumSlaves);
        Assert.AreEqual(programs < 0 ? first : (int?)null, device.SharedProgramSlots);
        Assert.AreEqual(programs < 0 ? rating : (int?)null, device.NoiseReduction);
        var projection = fixture.Service.ProjectCharacter(fixture.Stamp, fixture.Binding).Value!;
        CollectionAssert.DoesNotContain(projection.IncompleteDomains.ToArray(), "equipment-runtime-stats");
        var xml = XDocument.Parse(projection.Document.Content).Descendants("sr6equipmentprofile").Single().Element("matrix")!;
        Assert.AreEqual(second, (int)xml.Element(deck ? "sleaze" : "firewall")!);
        Assert.IsNull(xml.Element(deck ? "firewall" : "attack"), "Absent device attributes must not become zero.");
    }

    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Equipment_profiles_finalize_with_supported_basket_and_survive_cold_reopen(string method)
    {
        using var fixture = new Fixture(method);
        var selection = KarmaSeed(method) with { Karma = new([], [], 2), Knowledge = new("German", [], []),
            Contacts = new([]), Gear = new([new(Guid.NewGuid(), "lined-coat", 1), new(Guid.NewGuid(), "meta-link", 1)]),
            Lifestyle = new("street", 1) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
        var review = fixture.Service.ReviewFinalization(fixture.Stamp, fixture.Binding).Value!;
        Assert.IsTrue(review.CanFinalize, string.Join(",", review.Blockers));
        var result = fixture.Service.ConfirmFinalization(fixture.Stamp, new(review.Binding, review.ReviewDigest, Guid.NewGuid(), true, true));
        Assert.IsNotNull(result.Value);
        var cold = new FileWorkspaceStore(fixture.Directory);
        var saved = cold.Get(fixture.Id).Value!;
        Assert.AreEqual(review.Document.Content, saved.Document.Content);
        Assert.AreEqual(2, XDocument.Parse(saved.Document.Content).Descendants("sr6equipmentprofile").Count());
        Assert.AreEqual(result.Value.Receipt, new Sr6CreationFoundationService(cold, fixture.Owner).LoadFinalization(fixture.Stamp, fixture.Id).Value);
    }

    [TestMethod]
    public void Equipment_profiles_do_not_bless_unsupported_or_unavailable_items()
    {
        using var fixture = new Fixture();
        var selection = KarmaSeed("Priority") with { Gear = new([new(Guid.NewGuid(), "lined-coat", 1),
            new(Guid.NewGuid(), "first-aid-kit", 1)]) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
        var summary = fixture.Service.Load(fixture.Stamp, fixture.Id).Value!.DraftSummary!;
        Assert.IsFalse(summary.Equipment.Single(row => row.CatalogId == "first-aid-kit").StatisticsAvailable);
        var review = fixture.Service.ReviewFinalization(fixture.Stamp, fixture.Binding).Value!;
        CollectionAssert.Contains(review.Blockers.ToArray(), "equipment-runtime-stats");
        foreach (string id in new[] { "ares-red-dog", "aztechnology-tlaloc" })
            CollectionAssert.Contains(fixture.Service.Preview(fixture.Stamp, fixture.Binding,
                selection with { Gear = new([new(Guid.NewGuid(), id, 1)]) }).Blockers.ToArray(), Sr6CreationGearBlockers.AvailabilityExceeded);
    }
}
