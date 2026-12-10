using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Chummer.Contracts.Characters;

namespace Chummer.Tests;

// Frozen prechange oracle. Deliberately materializes the full payload and does
// not call production canonicalization or streaming helpers.
// Baseline CharacterVehicleWorkshopRules.cs SHA-256: 3b2626cf3590af21dbdd86322e1ba59a051ac7d49234ad8b97cd3dd4794a2345
internal static class VehicleWorkshopMaterializedDigestOracle
{
    public static string ComputeCatalogDigest(CharacterVehicleWorkshopCatalog catalog)
        => ComputeCatalogDigest(catalog, includeSourceSlots: true, includeSourceVariants: true, includeCategorySlots: true);

    /// <summary>Historical v3 catalog identity, exclusively for verifying existing receipts.
    /// New quotes and commits must use ComputeCatalogDigest.</summary>
    public static string ComputeLegacySlotCatalogDigest(CharacterVehicleWorkshopCatalog catalog)
        => ComputeCatalogDigest(catalog, includeSourceSlots: false, includeSourceVariants: false);

    /// <summary>2259 v3 identity before seats/addslots projection changed, for history only.
    /// Never use this identity to authorize a new purchase.</summary>
    public static string ComputeLegacyVariantCatalogDigest(CharacterVehicleWorkshopCatalog catalog)
        => ComputeCatalogDigest(catalog, includeSourceSlots: true, includeSourceVariants: false);

    /// <summary>2281/2296 identity before category authority. Historical receipts only.</summary>
    public static string ComputeLegacyCategoryCatalogDigest(CharacterVehicleWorkshopCatalog catalog)
        => ComputeCatalogDigest(catalog, includeSourceSlots: true, includeSourceVariants: true);

    private static string ComputeCatalogDigest(CharacterVehicleWorkshopCatalog catalog, bool includeSourceSlots, bool includeSourceVariants,
        bool includeCategorySlots = false)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        CharacterVehicleWorkshopSourceBinding binding = catalog.Binding
            ?? new CharacterVehicleWorkshopSourceBinding(string.Empty, string.Empty, string.Empty,
                string.Empty, string.Empty, string.Empty, string.Empty, string.Empty,
                false, 0m, false, 0m, false);
        var lines = new List<string>
        {
            "sr5-vehicle-workshop-catalog-v3",
            binding.RulesetId,
            binding.ProfileId,
            binding.SemanticsVersion,
            binding.ProfileDigest,
            binding.VehiclesDigest,
            binding.WeaponsDigest,
            binding.GearDigest,
            binding.OverlayDigest,
            binding.MultiplyRestrictedCost.ToString(CultureInfo.InvariantCulture),
            binding.RestrictedCostMultiplier.ToString(CultureInfo.InvariantCulture),
            binding.MultiplyForbiddenCost.ToString(CultureInfo.InvariantCulture),
            binding.ForbiddenCostMultiplier.ToString(CultureInfo.InvariantCulture),
            binding.Exact.ToString(CultureInfo.InvariantCulture)
        };
        lines.AddRange((catalog.Chassis ?? []).OrderBy(item => item?.SourceId.Value ?? Guid.Empty)
            .Select(item => item is null ? "null-chassis" : CanonicalChassis(item, includeSourceSlots, includeSourceVariants, includeCategorySlots)));
        lines.AddRange((catalog.Modifications ?? []).OrderBy(item => item?.SourceId.Value ?? Guid.Empty)
            .Select(item => item is null ? "null-modification" : CanonicalModification(item)));
        lines.AddRange((catalog.WeaponMountComponents ?? []).OrderBy(item => item?.SourceId.Value ?? Guid.Empty)
            .Select(item => item is null ? "null-mount-component" : CanonicalComponent(item)));
        return Digest(string.Join("\n", lines));
    }

    private static string CanonicalChassis(CharacterVehicleWorkshopChassisEntry item, bool includeSourceSlots, bool includeSourceVariants,
        bool includeCategorySlots)
    {
        if (!includeCategorySlots && includeSourceVariants && item.LegacyCategoryProjection is { } previous)
            item = item with { ModificationSlots = previous.ModificationSlots,
                ProjectionStatus = previous.ProjectionStatus, UnsupportedReason = previous.UnsupportedReason };
        if (!includeSourceVariants && item.LegacyVariantProjection is { } historical)
        {
            item = item with
            {
                ModificationSlots = historical.ModificationSlots,
                ProjectionStatus = historical.ProjectionStatus,
                UnsupportedReason = historical.UnsupportedReason
            };
        }
        CharacterVehicleWorkshopAvailability availability = item.Availability
            ?? new CharacterVehicleWorkshopAvailability(-1, (CharacterVehicleWorkshopLegality)(-1), false);
        string chassis = string.Join("|", "chassis", item.SourceId.Value.ToString("D"), item.Kind, item.Posture,
            item.Name, item.Category, item.Handling, item.OffRoadHandling, item.Acceleration,
            item.OffRoadAcceleration, item.Speed, item.OffRoadSpeed, item.Pilot, item.Body,
            item.Seats, item.Armor, item.Sensor, item.ModificationSlots, item.ModificationCapacity,
            item.Cost.ToString(CultureInfo.InvariantCulture), availability.Value,
            availability.Legality, availability.AddToParent, item.SourceBook, item.Page, item.GmAuthorityDigest,
            item.ProjectionStatus, item.UnsupportedReason);
        if (includeSourceSlots)
            chassis += "|" + (item.SourceDroneModificationSlots?.ToString(CultureInfo.InvariantCulture) ?? "unresolved-modslots");
        if (includeSourceVariants)
        {
            chassis += "|" + (item.SourceAdditionalModificationSlots?.ToString(CultureInfo.InvariantCulture) ?? "unresolved-addslots");
            chassis += item.LegacyVariantProjection is { } legacy
                ? "|legacy-variants|" + legacy.ModificationSlots.ToString(CultureInfo.InvariantCulture)
                    + "|" + legacy.ProjectionStatus + "|" + legacy.UnsupportedReason
                : "|unresolved-legacy-variants";
        }
        if (includeCategorySlots)
        {
            chassis += item.SourceCategoryModificationSlots is { } slots
                ? "|category-slots-v1|" + string.Join("|", slots.Powertrain.ToString(CultureInfo.InvariantCulture),
                    slots.Protection.ToString(CultureInfo.InvariantCulture), slots.Weapons.ToString(CultureInfo.InvariantCulture),
                    slots.Body.ToString(CultureInfo.InvariantCulture), slots.Electromagnetic.ToString(CultureInfo.InvariantCulture),
                    slots.Cosmetic.ToString(CultureInfo.InvariantCulture), slots.HasSourceFields.ToString(CultureInfo.InvariantCulture))
                : "|unresolved-category-slots";
            chassis += item.LegacyCategoryProjection is { } previousProjection
                ? "|legacy-categories|" + previousProjection.ModificationSlots.ToString(CultureInfo.InvariantCulture)
                    + "|" + previousProjection.ProjectionStatus + "|" + previousProjection.UnsupportedReason
                : "|unresolved-legacy-categories";
        }
        return string.Join("\n", new[] { chassis }
            .Concat((item.FactoryGears ?? [])
                .OrderBy(gear => gear?.Ordinal ?? int.MinValue)
                .Select(gear => gear is null ? "null-factory-gear" : CanonicalFactoryGear(gear)))
            .Concat((item.FactoryModifications ?? [])
                .OrderBy(modification => modification?.Ordinal ?? int.MinValue)
                .Select(modification => modification is null
                    ? "null-factory-modification"
                    : CanonicalFactoryModification(modification))));
    }

    private static string CanonicalFactoryGear(CharacterVehicleWorkshopFactoryGearEntry item)
    {
        CharacterVehicleWorkshopAvailability availability = item.Availability
            ?? new CharacterVehicleWorkshopAvailability(-1, (CharacterVehicleWorkshopLegality)(-1), false);
        return string.Join("|", "factory-gear", item.ProjectionId.Value.ToString("D"),
            item.ChassisSourceId.Value.ToString("D"), item.Ordinal, item.SourceId.Value.ToString("D"),
            item.Name, item.Category, item.Capacity, item.ArmorCapacity, item.MinimumRating,
            item.MaximumRating, item.Rating, item.Quantity.ToString(CultureInfo.InvariantCulture),
            availability.Value, availability.Legality, availability.AddToParent, item.Weight,
            item.SourceBook, item.Page, item.ConsumeCapacity, item.SourceNodeDigest,
            item.InstructionNodeDigest, item.ProjectionStatus, item.UnsupportedReason);
    }

    private static string CanonicalFactoryModification(CharacterVehicleWorkshopFactoryModificationEntry item)
    {
        CharacterVehicleWorkshopAvailability availability = item.Availability
            ?? new CharacterVehicleWorkshopAvailability(-1, (CharacterVehicleWorkshopLegality)(-1), false);
        return string.Join("|", "factory-modification", item.InstructionId.Value.ToString("D"),
            item.ChassisSourceId.Value.ToString("D"), item.Ordinal, item.SourceId.Value.ToString("D"),
            item.Name, item.Category, item.Limit, item.Slots, item.Capacity, item.Rating,
            item.MaximumRating, item.RatingLabel, item.ConditionMonitor, availability.Value,
            availability.Legality, availability.AddToParent, item.Cost, item.Extra, item.SourceBook,
            item.Page, item.Subsystems, item.WeaponMountCategories,
            item.AmmoBonus.ToString(CultureInfo.InvariantCulture),
            item.AmmoBonusPercent.ToString(CultureInfo.InvariantCulture), item.AmmoReplace,
            item.UseOwnAttributesForWeapon, item.SourceNodeDigest, item.InstructionNodeDigest,
            item.ProjectionStatus, item.UnsupportedReason);
    }

    private static string CanonicalModification(CharacterVehicleWorkshopModificationEntry item)
    {
        CharacterVehicleWorkshopAvailability availability = item.Availability
            ?? new CharacterVehicleWorkshopAvailability(-1, (CharacterVehicleWorkshopLegality)(-1), false);
        return string.Join("|", "mod", item.SourceId.Value.ToString("D"), item.Name, item.Category,
            item.MinimumRating, item.MaximumRating, item.BaseCost.ToString(CultureInfo.InvariantCulture),
            item.CostPerRating.ToString(CultureInfo.InvariantCulture), item.BaseSlots, item.SlotsPerRating,
            item.BaseCapacity, item.CapacityPerRating, availability.Value,
            availability.Legality, availability.AddToParent, item.SourceBook, item.Page,
            string.Join(",", (item.AllowedChassis ?? []).OrderBy(id => id.Value).Select(id => id.Value.ToString("D"))),
            item.ProjectionStatus, item.UnsupportedReason);
    }

    private static string CanonicalComponent(CharacterVehicleWeaponMountComponentEntry item)
    {
        CharacterVehicleWorkshopAvailability availability = item.Availability
            ?? new CharacterVehicleWorkshopAvailability(-1, (CharacterVehicleWorkshopLegality)(-1), false);
        return string.Join("|", "mount", item.SourceId.Value.ToString("D"), item.Kind, item.Name,
            item.Cost.ToString(CultureInfo.InvariantCulture), item.Slots, item.Capacity,
            availability.Value, availability.Legality, availability.AddToParent, item.SourceBook, item.Page,
            string.Join(",", (item.AllowedChassis ?? []).OrderBy(id => id.Value).Select(id => id.Value.ToString("D"))),
            string.Join(",", (item.RequiredComponents ?? []).OrderBy(id => id.Value).Select(id => id.Value.ToString("D"))),
            string.Join(",", (item.ForbiddenComponents ?? []).OrderBy(id => id.Value).Select(id => id.Value.ToString("D"))),
            item.ProjectionStatus, item.UnsupportedReason);
    }

    private static string Digest(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

}
