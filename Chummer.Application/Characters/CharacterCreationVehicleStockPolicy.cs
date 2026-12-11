using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterCreationCompleteRuleSourceExecution
{
    internal sealed record StockVehicleCapacity(Guid InstanceId, Guid SourceId, int MaximumArmor,
        int MaximumPilot, IReadOnlyList<decimal> GearCapacityRemaining, string SourceDigest)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public CharacterSheetOwnerGraph.StockDroneNativeLimits11124? Drone { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public int? DroneSlots { get; init; }
    }

    // Vehicle.cs and CharacterCreate.ValidateCharacter: factory IncludedInVehicle
    // mods do not spend modification slots. Non-drones take the native
    // early returns; drones reuse the existing source-bound limit calculation.
    // Added/custom equipment and unprojected factory effects stay closed.
    internal bool TryReadStockVehiclePolicy(XElement graph, out IReadOnlyList<StockVehicleCapacity> rows)
    {
        rows = [];
        if (!HasExactVehicleInventory(graph) || request.Selections.Vehicles is not { } selection
            || ObserveVehicles(selection.OwnerId) is not { } observation) return false;
        var result = new List<StockVehicleCapacity>();
        foreach (var saved in graph.Element("vehicles")!.Elements())
        {
            if (saved.Name != "vehicle" || !Guid.TryParse(saved.Element("guid")?.Value, out var id)
                || !Guid.TryParse(saved.Element("sourceid")?.Value, out var sourceId)) return false;
            var matches = observation.Catalog.Chassis.Where(row => row.SourceId.Value == sourceId).ToArray();
            if (matches is not [var chassis] || chassis.ProjectionStatus != CharacterVehicleWorkshopProjectionStatus.Exact
                || chassis.Posture != CharacterVehicleChassisPosture.Stock
                || chassis.Kind is not (CharacterVehicleChassisKind.Vehicle or CharacterVehicleChassisKind.Drone)
                || chassis.Body < 0 || chassis.Armor < 0
                || !CharacterVehicleWorkshopRules.HasValidCategorySlots(chassis)
                || chassis.FactoryModifications.Any(mod => mod.ConditionMonitor != 0 || mod.AmmoBonus != 0
                    || mod.AmmoBonusPercent != 0 || !string.IsNullOrEmpty(mod.AmmoReplace) || mod.UseOwnAttributesForWeapon)
                || !CharacterCreationOwnedGearGraph1233.SameStructure1277(saved,
                    CharacterVehicleStockSerializer.Create(chassis, new(id), saved.Element("vehiclename")?.Value ?? ""))) return false;
            var capacities = new List<decimal>();
            foreach (var gear in chassis.FactoryGears)
            {
                // Native Gear.CapacityRemaining subtracts children. These exact
                // stock nodes have none; bracket-only capacity supplies no slots.
                string value = gear.Capacity;
                decimal capacity = 0;
                int split = value.IndexOf("/[", StringComparison.Ordinal);
                if (split >= 0) value = value[..split];
                else if (value.StartsWith("[", StringComparison.Ordinal) && value.EndsWith("]", StringComparison.Ordinal)) value = "0";
                if (value.Length != 0 && (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out capacity) || capacity < 0)) return false;
                capacities.Add(capacity);
            }
            bool ignoreRules = bool.TryParse(graph.Element("ignorerules")?.Value, out bool ignore) && ignore;
            CharacterSheetOwnerGraph.StockDroneNativeLimits11124? drone = null;
            int? droneSlots = null;
            if (chassis.Kind == CharacterVehicleChassisKind.Drone)
            {
                if (ignoreRules || Inputs.Magic.Authority.MysticAdeptPowerPointPolicy is not { } settings
                    || !CharacterCreationNativeLoadout1432.TryReadPolicy(XElement.Parse(settings.CanonicalSourceXml), out var policy)
                    || policy is not { DroneMods: not null, DroneModsMaximumPilot: not null,
                        DroneArmorMultiplierEnabled: not null, DroneArmorMultiplier: not null }) return false;
                int baseSlots = policy.DroneMods == true ? chassis.SourceDroneModificationSlots ?? -1
                    : chassis.SourceCategoryModificationSlots?.Weapons ?? -1;
                int additional = chassis.SourceAdditionalModificationSlots ?? -1;
                if (baseSlots < 0 || additional < 0) return false;
                droneSlots = checked(baseSlots + additional); // exact factory IncludedInVehicle mods spend no slots
                drone = CharacterSheetOwnerGraph.EvaluateStockDroneNative11124(chassis, policy, id);
            }
            result.Add(new(id, sourceId, drone?.MaximumArmor ?? (ignoreRules ? int.MaxValue : Math.Max(checked(chassis.Body + chassis.Armor), 1)),
                drone?.MaximumPilot ?? int.MaxValue, capacities, observation.Catalog.DeclaredCatalogDigest)
                { Drone = drone, DroneSlots = droneSlots });
        }
        if (result.Count == 0) return false;
        rows = result;
        return true;
    }
}
