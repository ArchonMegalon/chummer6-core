using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private static readonly Guid RiggerInterface11123 = Guid.Parse("354bd92f-dafc-42a4-979c-e3631be6cf45");
    private readonly HashSet<XElement> stockDroneEquipment11123 = [];
    private void ValidateStockDroneChassis11123(Owner owner, CharacterVehicleWorkshopChassisEntry chassis)
    {
        Need(chassis.Posture == CharacterVehicleChassisPosture.Stock && chassis.GmAuthorityDigest.Length == 0
            && chassis.Category.StartsWith("Drones: ", StringComparison.Ordinal),
            "vehicle-modified-or-custom-chassis-unconsumed", owner.Path);
        // A creation preview may claim only the exact factory loadout, never a workshop edit.
        if (!Flag(root, "created", false))
        {
            Need(CharacterCreationOriginalCharacterSource.HasSingleCreationFieldOnRoot(root)
                && chassis.ProjectionStatus == CharacterVehicleWorkshopProjectionStatus.Exact
                && CharacterCreationOwnedGearGraph1233.SameStructure1277(owner.Saved,
                    CharacterVehicleStockSerializer.Create(chassis, new(owner.Id))),
                "vehicle-modified-or-custom-chassis-unconsumed", owner.Path);
        }
        ScalarShape10798(owner.Source, "id name page source accel armor avail body category cost handling pilot sensor speed seats modslots weaponmodslots",
            "gears mods", owner.Path);
        var mods = Node(owner.Source, "mods");
        Need(mods is not null && !mods.HasAttributes
            && mods.Elements().All(e => e.Name.LocalName is "name" or "addslots" && !e.HasAttributes && !e.HasElements)
            && mods.Elements("name").Count() == 1 && mods.Element("name")!.Value == "Rigger Interface"
            && mods.Elements("addslots").Count() <= 1 && Int(mods, "addslots", 0) >= 0
            && chassis.FactoryModifications is [var factory] && factory.SourceId.Value == RiggerInterface11123
            && factory.ChassisSourceId.Value == owner.SourceId && factory.Ordinal == 0,
            "vehicle-factory-modification-unconsumed", owner.Path);
        var source = ResolveSource("VehicleMod", RiggerInterface11123,
            new XElement("mod", new XElement("name", "Rigger Interface"), new XElement("source", "SR5")), owner.Path);
        ScalarShape10798(source, "id name page source avail category cost rating slots", "", owner.Path);
        // The stock interface enables rigging; it contributes no autonomous attack,
        // character or chassis modifier. A changed effect requires its own consumer.
        Need(Text(source, "name") == "Rigger Interface" && Text(source, "category") == "Cosmetic"
            && Int(source, "rating") == 0 && Int(source, "slots") == 0
            && VehicleSourceDigest10798("VehicleMod", RiggerInterface11123, source, chassis.FactoryModifications[0].SourceNodeDigest),
            "vehicle-factory-modification-effect-unconsumed", owner.Path);
        foreach (var (field, value) in new[] { ("body", chassis.Body), ("armor", chassis.Armor), ("pilot", chassis.Pilot),
            ("sensor", chassis.Sensor), ("seats", chassis.Seats) })
            Need(Int(owner.Source, field, 0) == value && value >= 0, "vehicle-chassis-source-mismatch", owner.Path + "/" + field);
        foreach (var (field, on, off) in new[] { ("handling", chassis.Handling, chassis.OffRoadHandling),
            ("speed", chassis.Speed, chassis.OffRoadSpeed), ("accel", chassis.Acceleration, chassis.OffRoadAcceleration) })
            Need(on >= 0 && off >= 0 && Text(owner.Source, field) == (on == off ? on.ToString(CultureInfo.InvariantCulture)
                : on.ToString(CultureInfo.InvariantCulture) + "/" + off.ToString(CultureInfo.InvariantCulture)),
                "vehicle-chassis-source-mismatch", owner.Path + "/" + field);
    }

    private void BindStockDroneEquipment11123(Owner owner)
    {
        string xml = root.ToString(SaveOptions.DisableFormatting);
        Need(context.TryResolveDroneEquipmentCatalog(xml, out var catalog) && catalog is not null,
            "drone-loadout-source-unavailable", owner.Path);
        var bound = catalog!;
        stockDroneLoadouts11124.Add(owner.Saved, bound);
        string digest = CharacterCreationFinalizationDigest.Compute(bound);
        sourceEvidence.Add(digest);
        checks.Add(() => context.TryResolveDroneEquipmentCatalog(xml, out var final)
            && CharacterCreationFinalizationDigest.Compute(final) == digest);
        var drone = bound.Drones.SingleOrDefault(d => d.Id == owner.Id);
        Need(drone is not null && drone.SourceId == owner.SourceId && drone.Blocker is null
            && drone.Fingerprint == CharacterCareerGearEquipmentTransaction.Hash(owner.Saved.ToString(SaveOptions.DisableFormatting)),
            "drone-loadout-owner-mismatch", owner.Path);
        var mounts = Node(owner.Saved, "weaponmounts");
        if (mounts is not null)
        {
            Need(!mounts.HasAttributes && mounts.Elements().All(e => e.Name == "weaponmount"),
                "drone-mount-shape", owner.Path);
            foreach (var mount in mounts.Elements())
            {
                BindEquipment(mount, "WeaponMount");
                var options = Node(mount, "weaponmountoptions");
                Need(options is not null && !options.HasAttributes && options.Elements().All(e => e.Name == "weaponmountoption"),
                    "drone-mount-options-unconsumed", owner.Path);
                foreach (var option in options!.Elements())
                {
                    Need(Empty3474(option, "weapons") && Empty3474(option, "weaponmountoptions"), "drone-mount-option-child-unconsumed", owner.Path);
                    BindEquipment(option, "WeaponMount");
                }
                var weapons = Node(mount, "weapons");
                Need(weapons is not null && !weapons.HasAttributes && weapons.HasElements
                    && weapons.Elements().All(e => e.Name == "weapon"), "drone-mount-weapons-unconsumed", owner.Path);
                foreach (var weapon in weapons!.Elements())
                {
                    Guid id = Id(weapon, "guid");
                    var installed = drone!.Weapons?.SingleOrDefault(w => w.Id == id && w.MountId == Id(mount, "guid"));
                    Need(installed is { Blocker: null }, "drone-mounted-owner-unconsumed", owner.Path);
                    // Sheet ownership does not depend on ammunition, operating mode,
                    // a selected Targeting copy or the availability of an attack preview.
                    BindMountedWeaponEquipment(weapon);
                }
            }
        }
        foreach (var gear in Node(owner.Saved, "gears")?.Elements() ?? [])
        {
            Need(gear.Name == "gear", "drone-gear-owner-shape", owner.Path);
            if (Text(gear, "category", "") != "Autosofts") continue; // Factory gear is consumed by the ordinary graph.
            var copy = drone!.Assigned.SingleOrDefault(g => g.Id == Id(gear, "guid"));
            Need(copy is { Blocker: null }, "drone-assigned-autosoft-unconsumed", owner.Path);
            BindEquipment(gear, "Gear");
        }

        void BindEquipment(XElement saved, string kind)
        {
            Guid id = Id(saved, "guid"), sourceId = Id(saved, "sourceid");
            Need(!saved.HasAttributes && saved.Elements().GroupBy(e => e.Name).All(g => g.Count() == 1)
                && instances.Add(id), "duplicate-owner-instance", owner.Path);
            var source = ResolveSource(kind, sourceId, saved, owner.Path);
            var equipment = new Owner(kind, id, sourceId, saved, source, Int(saved, "rating", 0), Text(saved, "extra", ""), false, owner.Path);
            if (kind == "WeaponMount")
                ScalarShape10798(source, "id name category source page avail cost slots weaponcapacity weaponcategories allowedweapons",
                    "required forbidden", owner.Path);
            else ValidateSourceShape(equipment);
            // Selection bonuses belong to the existing autosoft consumer, never
            // to the character improvement compiler. All other effects stay closed.
            foreach (string field in new[] { "bonus", "wirelessbonus", "pairbonus", "wirelesspairbonus", "weaponbonus", "flechetteweaponbonus" })
            {
                if (kind == "Gear" && field == "bonus") continue;
                Need(Empty3474(source, field) && Empty3474(saved, field), "drone-equipment-effect-unconsumed", owner.Path + "/" + field);
            }
            foreach (string field in new[] { "children", "gears", "gear", "mods", "cyberwares", "biowares", "accessories", "underbarrel", "underbarrels" })
                Need(Empty3474(saved, field), "drone-equipment-child-unconsumed", owner.Path + "/" + field);
            Need(!(Node(root, "improvements")?.Elements() ?? []).Any(e => Text(e, "sourcename", "").StartsWith(id.ToString("D"), StringComparison.OrdinalIgnoreCase)),
                "drone-equipment-linked-effect-unconsumed", owner.Path);
            stockDroneEquipment11123.Add(saved);
            stockDroneOwners11124.Add(id, equipment);
        }
    }
}
