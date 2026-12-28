using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private XElement? stockDroneSettings11124;
    private readonly Dictionary<XElement, CharacterDroneAutosoftCatalog> stockDroneLoadouts11124 = [];
    private readonly Dictionary<Guid, Owner> stockDroneOwners11124 = [];
    private readonly Dictionary<Guid, string> stockDroneVehicleDigests11124 = [];
    private readonly Dictionary<Guid, (Guid SourceId, string SavedDigest, int Armor)> stockTransports11124 = [];

    // Called only after the complete vehicle and factory-gear validation. Catalog
    // membership alone cannot make a transport an owned, unchanged stock vehicle.
    private void BindStockVehicleSnapshot11124(Owner owner, CharacterVehicleWorkshopChassisEntry chassis)
    {
        if (stockDroneLoadouts11124.ContainsKey(owner.Saved))
            stockDroneVehicleDigests11124.Add(owner.Id, CharacterCreationOwnedGearGraph1233.GraphDigest(owner.Saved));
        if (chassis.Kind == CharacterVehicleChassisKind.Vehicle
            && chassis.Posture == CharacterVehicleChassisPosture.Stock
            && chassis.ProjectionStatus == CharacterVehicleWorkshopProjectionStatus.Exact
            && chassis.GmAuthorityDigest.Length == 0 && chassis.FactoryModifications.Count == 0
            && chassis.Body >= 0 && chassis.Armor >= 0
            && chassis.SourceAdditionalModificationSlots is >= 0 && chassis.SourceDroneModificationSlots is >= 0
            && CharacterVehicleWorkshopRules.HasValidCategorySlots(chassis)
            && Empty3474(owner.Saved, "mods")
            && CharacterCreationOwnedGearGraph1233.SameStructure1277(owner.Saved,
                CharacterVehicleStockSerializer.Create(chassis, new(owner.Id), Text(owner.Saved, "vehiclename", ""))))
            stockTransports11124.Add(owner.Id, (owner.SourceId,
                CharacterCreationOwnedGearGraph1233.GraphDigest(owner.Saved), chassis.Armor));
    }

    private bool IsValidatedStockTransport11124(XElement vehicle)
        => stockTransports11124.TryGetValue(Id(vehicle, "guid"), out var transport)
            && Id(vehicle, "sourceid") == transport.SourceId
            && CharacterCreationOwnedGearGraph1233.GraphDigest(vehicle) == transport.SavedDigest;

    private bool IsValidatedStockDrone11124(XElement vehicle)
        => stockDroneVehicleDigests11124.TryGetValue(Id(vehicle, "guid"), out string? digest)
            && CharacterCreationOwnedGearGraph1233.GraphDigest(vehicle) == digest;

    internal sealed record StockDroneCapacity11124(Guid InstanceId, Guid SourceId, string Kind,
        decimal Available, decimal Used, decimal Remaining);

    // Private owner/source proof only. Never admit a weapon merely because it is
    // nested under a vehicle or appears in a public attack preview.
    internal IReadOnlyList<XElement> CurrentMountedAmmunitionWeapons(XElement calculation,
        ICharacterSourceDataContext source)
    {
        if (!MatchesAmmunitionContext5701(calculation, source)) return [];
        return calculation.Elements("vehicles").Elements("vehicle")
            .Elements("weaponmounts").Elements("weaponmount").Elements("weapons").Elements("weapon")
            .Where(weapon => stockDroneOwners11124.TryGetValue(Id(weapon, "guid"), out var owner)
                && owner.Kind == "Weapon"
                && CharacterCreationOwnedGearGraph1233.GraphDigest(owner.Saved)
                    == CharacterCreationOwnedGearGraph1233.GraphDigest(weapon)).ToArray();
    }

    internal bool IsCurrentStockVehicleArmor11124(XElement calculation, XElement node)
        => node.Name == "armor" && !node.HasAttributes && !node.HasElements
            && node.Parent is { Name.LocalName: "vehicle" } vehicle && vehicle.Parent?.Name == "vehicles"
            && ReferenceEquals(vehicle.Parent.Parent, calculation)
            && (IsValidatedStockDrone11124(vehicle)
                || IsValidatedStockTransport11124(vehicle)
                    && stockTransports11124[Id(vehicle, "guid")].Armor == Int(vehicle, "armor"))
            && MatchesAmmunitionGraph5701(calculation);
    internal sealed record StockDroneNativeLimits11124(Guid InstanceId, int MaximumArmor, int Armor,
        int MaximumPilot, int Pilot, string ArmorBranch, string PilotBranch);

    internal sealed record StockDroneNative11124(CharacterCreationNativeLoadoutPolicy1432 Policy,
        IReadOnlyList<StockDroneNativeLimits11124> Limits)
    {
        internal bool Consumes(string field) => Limits.Count != 0 && Policy.Value(field) is not null && field is
            "dronearmormultiplierenabled" or "dronearmorflatnumber" or "dronemods" or "dronemodsmaximumpilot";
    }

    internal StockDroneNative11124? CurrentStockDroneNative11124(XElement calculation,
        CharacterCreationNativeLoadoutPolicy1432 policy)
    {
        if (stockDroneLoadouts11124.Count == 0)
            return null;
        Need(MatchesAmmunitionGraph5701(calculation) && !Flag(calculation, "ignorerules", false),
            "drone-native-owner-graph-mismatch", "vehicles");
        var vehicles = calculation.Elements("vehicles").Elements("vehicle").ToArray();
        var drones = stockDroneLoadouts11124.Keys.Select(saved => Id(saved, "guid")).ToHashSet();
        // Account for every vehicle, including transports. Only the exact stock
        // owners validated above may accompany the source-bound drone loadouts.
        if (vehicles.Length != drones.Count + stockTransports11124.Count
            || vehicles.Select(vehicle => Id(vehicle, "guid")).Distinct().Count() != vehicles.Length
            || vehicles.Any(vehicle => drones.Contains(Id(vehicle, "guid"))
                ? !IsValidatedStockDrone11124(vehicle) : !IsValidatedStockTransport11124(vehicle)))
            return null;
        // Evaluate Vehicle.MaxArmor/MaxPilot in native order. A setting may be
        // consumed by an early return; never apply the multiplier ahead of it.
        Need(policy.DroneMods is not null && policy.DroneModsMaximumPilot is not null
            && policy.DroneArmorMultiplierEnabled is not null && policy.DroneArmorMultiplier is not null,
            "drone-native-policy-unresolved", "vehicles");
        var limits = new List<StockDroneNativeLimits11124>();
        foreach (var saved in stockDroneLoadouts11124.Keys)
        {
            var chassis = vehicleCatalog3474!.Chassis.Single(c => c.SourceId.Value == Id(saved, "sourceid"));
            limits.Add(EvaluateStockDroneNative11124(chassis, policy, Id(saved, "guid")));
        }
        Need(MatchesAmmunitionGraph5701(calculation), "drone-native-source-changed", "vehicles");
        return new(policy, limits);
    }

    // Only the same reconciled graph and its live source witnesses can supply
    // these owners. Neither serialized evidence nor a caller flag grants access.
    internal IReadOnlyList<StockDroneCapacity11124> CurrentStockDroneCapacity11124(
        XElement calculation, out HashSet<XElement> consumed)
    {
        consumed = [];
        var rows = new List<StockDroneCapacity11124>();
        if (stockDroneLoadouts11124.Count == 0) return rows;
        Need(MatchesAmmunitionGraph5701(calculation), "drone-capacity-owner-graph-mismatch", "vehicles");
        var settings = stockDroneSettings11124!;
        var books = Node(settings, "books");
        Need(books is not null && !books.HasAttributes && books.Elements().All(b => b.Name == "book" && !b.HasAttributes && !b.HasElements),
            "drone-capacity-profile-unresolved", "vehicles");
        bool rigger = books!.Elements("book").Any(b => b.Value == "R5");
        foreach (var (id, transport) in stockTransports11124)
        {
            var matches = calculation.Elements("vehicles").Elements("vehicle").Where(v => Id(v, "guid") == id).ToArray();
            Need(matches is [var current] && IsValidatedStockTransport11124(current),
                "transport-capacity-owner-graph-mismatch", "vehicles");
            var vehicle = matches[0];
            var chassis = vehicleCatalog3474!.Chassis.Single(c => c.SourceId.Value == transport.SourceId);
            // Exact stock transports have no installed modifications or mounts.
            // Keep each native budget explicit; never treat them as drone slots.
            if (rigger)
            {
                foreach (var category in Enum.GetValues<CharacterVehicleModificationCategory>())
                {
                    Need(CharacterVehicleWorkshopRules.TryGetCategoryModificationCapacity(chassis, category, out int available),
                        "transport-capacity-source-unresolved", "vehicles");
                    rows.Add(new(id, transport.SourceId, "Transport" + category + "Slots", available, 0, available));
                }
            }
            else
            {
                Need(chassis.SourceAdditionalModificationSlots is >= 0, "transport-capacity-source-unresolved", "vehicles");
                int available = checked(Math.Max(chassis.Body, 4) + chassis.SourceAdditionalModificationSlots!.Value);
                rows.Add(new(id, transport.SourceId, "TransportSlots", available, 0, available));
            }
            consumed.Add(vehicle);
            consumed.Add(Node(vehicle, "armor")!);
            foreach (var gear in vehicle.Elements("gears").Elements("gear"))
            {
                var factory = chassis.FactoryGears.Single(g => g.SourceId.Value == Id(gear, "sourceid"));
                decimal remaining = GearReservoir(factory.Capacity, factory.Rating);
                _ = GearReservoir(factory.ArmorCapacity, factory.Rating);
                rows.Add(new(Id(gear, "guid"), factory.SourceId.Value, "InstalledGear", remaining, 0, remaining));
                consumed.Add(gear);
            }
        }
        foreach (var (saved, catalog) in stockDroneLoadouts11124)
        {
            var vehicle = calculation.Elements("vehicles").Elements("vehicle").Single(v => Id(v, "guid") == Id(saved, "guid"));
            Need(IsValidatedStockDrone11124(vehicle), "drone-capacity-owner-graph-mismatch", "vehicles");
            var owner = owners.Single(o => ReferenceEquals(o.Saved, saved));
            var chassis = vehicleCatalog3474!.Chassis.Single(c => c.SourceId.Value == owner.SourceId);
            int available = rigger
                ? Flag(settings, "dronemods") ? chassis.SourceDroneModificationSlots ?? -1
                    : checked(chassis.Body + (chassis.SourceCategoryModificationSlots?.Weapons ?? -1))
                : checked(Math.Max(chassis.Body, 4) + (chassis.SourceAdditionalModificationSlots ?? -1));
            Need(available >= 0, "drone-capacity-source-unresolved", owner.Path);
            foreach (var (field, expected) in new[] { ("addslots", chassis.SourceAdditionalModificationSlots),
                ("modslots", chassis.SourceDroneModificationSlots), ("weaponmodslots", chassis.SourceCategoryModificationSlots?.Weapons) })
                Need(Node(vehicle, field) is null || expected is not null && Int(vehicle, field) == expected,
                    "drone-capacity-saved-source-mismatch", owner.Path + "/" + field);
            int used = 0;
            foreach (var mount in vehicle.Elements("weaponmounts").Elements("weaponmount"))
            {
                var mountOwner = Equipment(mount);
                int slots = ComponentSlots(mount, mountOwner);
                foreach (var option in mount.Elements("weaponmountoptions").Elements("weaponmountoption"))
                    slots = checked(slots + ComponentSlots(option, Equipment(option)));
                int weaponCapacity = Int(mountOwner.Source, "weaponcapacity", 1);
                var weapons = mount.Elements("weapons").Elements("weapon").ToArray();
                Need(weaponCapacity > 0 && Int(mount, "weaponcapacity") == weaponCapacity
                    && weapons.Length > 0 && weapons.Length <= weaponCapacity,
                    "drone-mount-capacity-mismatch", owner.Path);
                used = checked(used + slots);
                rows.Add(new(Id(mount, "guid"), mountOwner.SourceId, "WeaponMount", weaponCapacity, weapons.Length, weaponCapacity - weapons.Length));
                consumed.Add(mount);
                foreach (var weapon in weapons)
                {
                    var weaponOwner = Equipment(weapon);
                    SessionPlayAmmoWeapon? custody = null;
                    if (Node(weapon, "clips")?.Elements("clip").Any(clip =>
                        Int(clip, "count") != 0 || Text(clip, "id") != Guid.Empty.ToString("D")) == true)
                    {
                        ProjectAmmunition5701(calculation, [], out var ammunition);
                        custody = ammunition?.Weapons.SingleOrDefault(w => w.WeaponId == weaponOwner.Id);
                        Need(custody is not null, "drone-loaded-ammunition-unconsumed", weaponOwner.Path);
                    }
                    int magazine = StockMagazine11124(weaponOwner, custody);
                    int loaded = custody?.LoadedRounds ?? 0;
                    rows.Add(new(weaponOwner.Id, weaponOwner.SourceId, loaded == 0 ? "EmptyMagazine" : "Magazine",
                        magazine, loaded, magazine - loaded));
                    // Weapon.Save's cyberware=False is a scalar, not a ware owner.
                    if (Node(weapon, "cyberware") is { } flag && !flag.HasAttributes && !flag.HasElements && !Flag(weapon, "cyberware"))
                        consumed.Add(flag);
                }
            }
            Need(used <= available, "drone-modification-capacity-exceeded", owner.Path);
            rows.Add(new(owner.Id, owner.SourceId, "VehicleSlots", available, used, available - used));
            consumed.Add(vehicle);
            if (Node(vehicle, "armor") is { } armor && !armor.HasAttributes && !armor.HasElements && Int(vehicle, "armor") == chassis.Armor)
                consumed.Add(armor);
            foreach (var gear in vehicle.Elements("gears").Elements("gear"))
            {
                Guid sourceId = Id(gear, "sourceid");
                string capacity, armorCapacity;
                if (stockDroneOwners11124.TryGetValue(Id(gear, "guid"), out var assigned))
                {
                    Need(assigned.Kind == "Gear" && catalog.Drones.Single(d => d.Id == owner.Id).Assigned.Any(g => g.Id == assigned.Id && g.Blocker is null),
                        "drone-capacity-gear-owner-mismatch", owner.Path);
                    capacity = Text(assigned.Source, "capacity", "");
                    armorCapacity = Text(assigned.Source, "armorcapacity", "");
                }
                else
                {
                    // The ordinary factory-gear compiler already reconciled the
                    // source-granted rating/capacity overrides and complete closure.
                    var factory = chassis.FactoryGears.Single(g => g.SourceId.Value == sourceId);
                    capacity = factory.Capacity;
                    armorCapacity = factory.ArmorCapacity;
                }
                Need(Text(gear, "capacity", "") == capacity && Text(gear, "armorcapacity", "") == armorCapacity
                    && Empty3474(gear, "children") && Empty3474(gear, "gears"), "drone-gear-capacity-mismatch", owner.Path);
                decimal remaining = GearReservoir(capacity, Int(gear, "rating", 0));
                _ = GearReservoir(armorCapacity, Int(gear, "rating", 0));
                rows.Add(new(Id(gear, "guid"), sourceId, "InstalledGear", remaining, 0, remaining));
                consumed.Add(gear);
            }
        }
        Need(MatchesAmmunitionGraph5701(calculation), "drone-capacity-source-changed", "vehicles");
        return rows;

        Owner Equipment(XElement node)
        {
            Need(stockDroneOwners11124.TryGetValue(Id(node, "guid"), out var found)
                && CharacterCreationOwnedGearGraph1233.GraphDigest(found.Saved) == CharacterCreationOwnedGearGraph1233.GraphDigest(node),
                "drone-capacity-equipment-mismatch", "vehicles");
            return found!;
        }
        static int ComponentSlots(XElement node, Owner owner)
        {
            int slots = Int(owner.Source, "slots");
            Need(slots >= 0 && (Node(node, "slots") is null || Int(node, "slots") == slots)
                && !Flag(node, "included", false) && !Flag(node, "includedinvehicle", false)
                && Empty3474(node, "mods"), "drone-mount-slot-source-mismatch", owner.Path);
            return slots;
        }
        static decimal GearReservoir(string declaration, int rating)
        {
            string[] parts = declaration.Split("/", StringSplitOptions.None);
            Need(parts.Length <= 2 && TryStandaloneCapacityDeclaration6604(parts[0], rating, out _, out _, false),
                "drone-gear-capacity-unresolved", "vehicles");
            _ = TryStandaloneCapacityDeclaration6604(parts[0], rating, out decimal remaining, out _, false);
            if (parts.Length == 2)
                Need(!parts[0].StartsWith('[') && parts[1].StartsWith('[')
                    && TryStandaloneCapacityDeclaration6604(parts[1], rating, out _, out _, false),
                    "drone-gear-plugin-capacity-unresolved", "vehicles");
            return remaining;
        }
    }

    private bool IsCurrentEmptyStockDroneClip11152(XElement calculation, XElement clips)
    {
        if (clips.Name != "clips" || clips.Parent is not { Name.LocalName: "weapon" } weapon
            || !stockDroneOwners11124.TryGetValue(Id(weapon, "guid"), out var owner)
            || owner.Kind != "Weapon" || !ReferenceEquals(owner.Saved, weapon)
            || !ReferenceEquals(Node(owner.Saved, "clips"), clips)
            || !MatchesAmmunitionGraph5701(calculation)) return false;
        // This validates the original source magazine, empty count/id, scalar
        // ammunition fields and complete saved clip shape. Never infer empty
        // ammunition from a directory, label, caller flag or quantity alone.
        if (clips.Elements("clip").Any(clip => Int(clip, "count") != 0
            || Text(clip, "id") != Guid.Empty.ToString("D"))) return false;
        return StockMagazine11124(owner) > 0 && MatchesAmmunitionGraph5701(calculation);
    }

    private static void ValidateStockWeaponSource11124(Owner owner)
    {
        var saved = owner.Saved;
        foreach (string field in new[] { "type", "accuracy", "reach", "damage", "ap", "mode", "rc", "useskill", "useskillspec", "range", "alternaterange" })
            Need(Node(saved, field) is null || Text(saved, field) == Text(owner.Source, field, ""),
                "drone-weapon-saved-source-mismatch", owner.Path + "/" + field);
    }

    private static int StockMagazine11124(Owner owner, SessionPlayAmmoWeapon? custody = null)
    {
        var saved = owner.Saved;
        string ammo = Text(owner.Source, "ammo");
        ValidateStockWeaponSource11124(owner);
        Need(Text(owner.Source, "category") != "Unarmed" && !Flag(saved, "cyberware", false)
            && Text(saved, "weapontype", "gun") == Text(owner.Source, "weapontype", "gun")
            && Int(saved, "ammoslots", 1) == Int(owner.Source, "ammoslots", 1)
            && Int(saved, "ammoslots", 1) == 1 && Int(saved, "activeammoslot", 1) == 1,
            "drone-weapon-mode-unconsumed", owner.Path);
        Need(Text(owner.Source, "type") == "Ranged" && Text(owner.Source, "useskill", "") != "Unarmed Combat"
            && Text(saved, "ammo") == ammo && ammo.EndsWith("(c)", StringComparison.Ordinal)
            && int.TryParse(ammo[..^3], NumberStyles.None, CultureInfo.InvariantCulture, out int parsedCapacity) && parsedCapacity > 0,
            "drone-stock-magazine-source-mismatch", owner.Path);
        int capacity = int.Parse(ammo[..^3], CultureInfo.InvariantCulture);
        foreach (string field in new[] { "ammobonus", "ammobonuspercent", "ammoreplace", "ammoremaining", "ammoremaining2", "ammoremaining3", "ammoremaining4" })
            Need(Text(saved, field, "") is "" or "0", "drone-magazine-modification-unconsumed", owner.Path);
        foreach (string suffix in new[] { "", "2", "3", "4" })
            Need(Text(saved, "ammoloaded" + suffix, "") is "" or "00000000-0000-0000-0000-000000000000",
                "drone-loaded-ammunition-unconsumed", owner.Path);
        if (Node(saved, "clips") is { } clips)
        {
            Need(!clips.HasAttributes && clips.Elements().Count() <= 1, "drone-clip-shape", owner.Path);
            foreach (var clip in clips.Elements())
                Need(clip.Name == "clip" && !clip.HasAttributes && clip.Elements().Count() == 2
                    && clip.Elements().All(e => e.Name.LocalName is "count" or "id" && !e.HasAttributes && !e.HasElements)
                    && (custody is null
                        ? Int(clip, "count") == 0 && Text(clip, "id") == Guid.Empty.ToString("D")
                        : custody.WeaponId == owner.Id && custody.AmmoSlot == 1
                            && custody.LoadedRounds == Int(clip, "count") && custody.LoadedRounds <= capacity
                            && Text(clip, "id") == custody.LoadedGearId.ToString("D")),
                    "drone-loaded-ammunition-unconsumed", owner.Path);
        }
        return capacity;
    }

    internal object? CurrentStockDroneLoadout11123(XElement calculation, out IReadOnlyList<XElement> mountedWeapons,
        out HashSet<XElement> capacityTargets)
    {
        var capacity = CurrentStockDroneCapacity11124(calculation, out capacityTargets);
        var vehicles = calculation.Elements("vehicles").Elements("vehicle")
            .Where(v => stockDroneLoadouts11124.Keys.Any(saved => Id(saved, "guid") == Id(v, "guid"))).ToArray();
        mountedWeapons = vehicles.SelectMany(v => v.Elements("weaponmounts").Elements("weaponmount").Elements("weapons").Elements("weapon")).ToArray();
        return capacity.Count == 0 ? null : new { Capacity = capacity,
            Drones = stockDroneLoadouts11124.Select(p => p.Value.Drones.Single(d => d.Id == Id(p.Key, "guid"))).ToArray(),
            Attacks = stockDroneLoadouts11124.SelectMany(p => p.Value.Attacks?.Where(a => a.DroneId == Id(p.Key, "guid")) ?? []).ToArray(), AuthorityDigest };
    }
    internal static StockDroneNativeLimits11124 EvaluateStockDroneNative11124(CharacterVehicleWorkshopChassisEntry chassis,
        CharacterCreationNativeLoadoutPolicy1432 policy, Guid instanceId)
    {
        Need(policy.DroneMods is not null && policy.DroneModsMaximumPilot is not null
            && policy.DroneArmorMultiplierEnabled is not null && policy.DroneArmorMultiplier is not null,
            "drone-native-policy-unresolved", "vehicles");
            int maximumArmor = policy.DroneMods == true ? int.MaxValue
                : policy.DroneArmorMultiplierEnabled == true
                    ? checked((int)decimal.Round((Math.Max(chassis.Body, 0.5m) + chassis.Armor) * policy.DroneArmorMultiplier!.Value,
                        0, MidpointRounding.AwayFromZero)) : Math.Max(checked(chassis.Body + chassis.Armor), 1);
            int maximumPilot = policy.DroneModsMaximumPilot == true ? Math.Max(checked(chassis.Pilot * 2), 1) : int.MaxValue;
            Need(maximumArmor >= chassis.Armor && maximumPilot >= chassis.Pilot,
                "drone-native-stock-values-clipped", "vehicles");
            return new(instanceId, maximumArmor, chassis.Armor, maximumPilot, chassis.Pilot,
                policy.DroneMods == true ? "DroneMods" : policy.DroneArmorMultiplierEnabled == true ? "Multiplier" : "BodyPlusArmor",
                policy.DroneModsMaximumPilot == true ? "TwiceBasePilot" : "Unbounded");
    }

}
