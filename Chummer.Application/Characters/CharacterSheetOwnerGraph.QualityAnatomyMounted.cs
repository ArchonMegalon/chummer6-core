using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private bool IsQualityAnatomyStockFactoryGear(Owner owner)
    {
        if (owner.Kind != "Gear" || owner.Saved.Parent?.Name != "gears"
            || owner.Saved.Parent.Parent is not { } vehicle
            || !stockDroneLoadouts11124.ContainsKey(vehicle)
            || !owners.Any(parent => parent.Kind == "Vehicle" && ReferenceEquals(parent.Saved, vehicle))
            || Text(owner.Saved, "parentid", "") != Id(vehicle, "guid").ToString("D")) return false;
        var chassis = vehicleCatalog3474?.Chassis.SingleOrDefault(item => item.SourceId.Value == Id(vehicle, "sourceid"));
        var factory = chassis?.FactoryGears.SingleOrDefault(item => item.SourceId.Value == owner.SourceId);
        // ValidateVehicleFactory3474 already reconciled the complete declaration,
        // including source-granted capacity/rating overrides. No arbitrary nested
        // gear gets the factory exception to the personal inventory restrictions.
        return factory is not null && factory.ProjectionStatus == CharacterVehicleWorkshopProjectionStatus.Exact
            && owner.Rating == factory.Rating && Dec(owner.Saved, "qty") == factory.Quantity
            && Text(owner.Source, "category") == factory.Category
            && Text(owner.Saved, "category") == factory.Category;
    }

    private bool HasQualityAnatomyNativeInventory()
    {
        // ReadNativeLifestyles3751 has checked the current authority and complete
        // native saved row. Only lifestyles without additional quality owners or
        // effects enter this extension; legacy free-grid owners remain excluded.
        foreach (var owner in owners.Where(owner => owner.Kind == "Lifestyle"))
        {
            if (!ReferenceEquals(owner.Saved.Parent, Node(root, "lifestyles"))
                || !HasNoQualityAnatomyEquipmentEffects(owner)
                || !EmptyQualityAnatomy(owner.Saved, "lifestylequalities")
                || !EmptyQualityAnatomy(owner.Saved, "freegrids")) return false;
        }

        var vehicles = owners.Where(owner => owner.Kind == "Vehicle").ToArray();
        if (vehicles.Length != stockDroneLoadouts11124.Count) return false;
        var equipment = new HashSet<XElement>();
        var modifications = new HashSet<XElement>();
        foreach (var vehicle in vehicles)
        {
            if (!ReferenceEquals(vehicle.Saved.Parent, Node(root, "vehicles"))
                || !stockDroneLoadouts11124.TryGetValue(vehicle.Saved, out var catalog)
                || vehicleCatalog3474 is null || stockDroneSettings11124 is null
                || !HasNoQualityAnatomyEquipmentEffects(vehicle)) return false;
            var chassis = vehicleCatalog3474.Chassis.SingleOrDefault(item => item.SourceId.Value == vehicle.SourceId);
            var drone = catalog.Drones.SingleOrDefault(item => item.Id == vehicle.Id);
            if (chassis is null || chassis.Kind != CharacterVehicleChassisKind.Drone
                || chassis.Posture != CharacterVehicleChassisPosture.Stock || chassis.GmAuthorityDigest.Length != 0
                || drone is null || drone.Blocker is not null || drone.SourceId != vehicle.SourceId
                || drone.Fingerprint != CharacterCareerGearEquipmentTransaction.Hash(vehicle.Saved.ToString(SaveOptions.DisableFormatting)))
                return false;

            foreach (var modification in Node(vehicle.Saved, "mods")?.Elements() ?? [])
            {
                // The stock factory compiler reconciled these to the current
                // effect-free factory source, rather than a saved included flag.
                if (!retainedVehicleMods10798.Contains(modification) || !modifications.Add(modification)) return false;
            }
            foreach (var gear in Node(vehicle.Saved, "gears")?.Elements() ?? [])
            {
                if (!stockDroneOwners11124.TryGetValue(Id(gear, "guid"), out var assigned))
                {
                    var factory = owners.SingleOrDefault(owner => ReferenceEquals(owner.Saved, gear));
                    if (factory is null || !IsQualityAnatomyStockFactoryGear(factory)) return false;
                    continue;
                }
                var copy = drone.Assigned.SingleOrDefault(item => item.Id == assigned.Id);
                if (copy is null || copy.Blocker is not null
                    || copy.SourceId != assigned.SourceId || copy.Rating != assigned.Rating || copy.Model != assigned.Extra
                    || copy.Fingerprint != CharacterCareerGearEquipmentTransaction.Hash(gear.ToString(SaveOptions.DisableFormatting))
                    || Text(assigned.Source, "category") != "Autosofts"
                    || !Bind(gear, "Gear", deviceSelection: true)) return false;
                // Capture's assigned-copy compiler consumes only the native
                // model/weapon selection prompt. It cannot grant a character
                // bonus; the entire character effect graph is compared separately.
            }
            foreach (var mount in Node(vehicle.Saved, "weaponmounts")?.Elements() ?? [])
            {
                if (mount.Name != "weaponmount" || !Bind(mount, "WeaponMount")) return false;
                foreach (var option in Node(mount, "weaponmountoptions")?.Elements() ?? [])
                    if (option.Name != "weaponmountoption" || !Bind(option, "WeaponMount")) return false;
                foreach (var weapon in Node(mount, "weapons")?.Elements() ?? [])
                {
                    if (weapon.Name != "weapon" || !Bind(weapon, "Weapon")) return false;
                    var installed = drone.Weapons?.SingleOrDefault(item => item.Id == Id(weapon, "guid"));
                    var owner = stockDroneOwners11124[Id(weapon, "guid")];
                    if (installed is null || installed.Blocker is not null || installed.MountId != Id(mount, "guid")
                        || installed.SourceId != owner.SourceId
                        || installed.Fingerprint != CharacterCareerGearEquipmentTransaction.Hash(weapon.ToString(SaveOptions.DisableFormatting))
                        || Text(weapon, "parentid", "").Length != 0
                        || Flag(weapon, "includedinparent", false)) return false;
                    // BindMountedWeaponEquipment has proved every descendant's
                    // source declaration, immediate parent, native included state
                    // and effect exclusions. Require those exact saved nodes.
                    foreach (var child in weapon.Descendants().Where(node => Node(node, "guid") is not null
                        || Node(node, "sourceid") is not null))
                        if (!stockDroneOwners11124.TryGetValue(Id(child, "guid"), out var childOwner)
                            || childOwner.Kind is not ("Weapon" or "WeaponAccessory" or "Gear")
                            || !Bind(child, childOwner.Kind)) return false;
                }
            }
        }
        // Capacity cannot run here: its current-graph check needs the completed
        // authority digest and re-enters this anatomy witness. Resolve already
        // runs CurrentStockDroneCapacity11124 after Compile and before returning
        // any mounted graph, proving source slots, mount capacity and clip custody.
        return modifications.SetEquals(retainedVehicleMods10798)
            && equipment.SetEquals(stockDroneEquipment11123)
            && equipment.Count == stockDroneOwners11124.Count
            && owners.Select(owner => owner.Id).Concat(stockDroneOwners11124.Keys).Distinct().Count()
                == owners.Count + stockDroneOwners11124.Count;

        bool Bind(XElement saved, string kind, bool deviceSelection = false)
        {
            if (!stockDroneOwners11124.TryGetValue(Id(saved, "guid"), out var owner)
                || owner.Kind != kind || !ReferenceEquals(owner.Saved, saved)
                || !stockDroneEquipment11123.Contains(saved) || !equipment.Add(saved)) return false;
            return HasNoQualityAnatomyEquipmentEffects(owner, deviceSelection);
        }
    }

    private static bool HasNoQualityAnatomyEquipmentEffects(Owner owner, bool deviceSelection = false)
    {
        if (Flag(owner.Saved, "cyberware", false)
            || owner.Kind == "Weapon" && (owner.Rating != 0 || Text(owner.Source, "type") != "Ranged"
                || Text(owner.Saved, "type", "Ranged") != "Ranged"
                || Text(owner.Saved, "category") != Text(owner.Source, "category"))) return false;
        foreach (string field in new[] { "bonus", "wirelessbonus", "firstlevelbonus", "pairbonus", "wirelesspairbonus",
            "weaponbonus", "wirelessweaponbonus", "flechetteweaponbonus", "ammobonus", "addweapon", "addvehicle" })
        {
            if (deviceSelection && field == "bonus") continue; // Exact assigned-copy catalog proof above owns this prompt.
            if (!EmptyQualityAnatomy(owner.Source, field) || !EmptyQualityAnatomy(owner.Saved, field)) return false;
        }
        return true;
    }
}
