using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>Owned record relocation through the Gear preview, receipt and atomic store protocol.</summary>
public static class CharacterOwnedWeaponSwapTransaction
{
    private static bool Same<T>(T a, T b) => CharacterCareerGearEquipmentTransaction.Same(a, b);
    private static string Fingerprint(XElement node) => CharacterCareerGearEquipmentTransaction.Hash(
        node.ToString(SaveOptions.DisableFormatting));
    private static string Text(XElement node, string field) => node.Elements(field).SingleOrDefault()?.Value.Trim() ?? "";
    private static Guid Id(XElement node, string field = "guid") => Guid.TryParseExact(Text(node, field), "D", out var id)
        && id != Guid.Empty ? id : throw new InvalidOperationException("Equipment needs an exact saved identity.");
    private static XElement? Container(XElement node, string name) => node.Elements(name).SingleOrDefault();
    private static IReadOnlyList<string> List(string text) => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Distinct(StringComparer.Ordinal).ToArray();
    private static XElement Source(XElement saved, IReadOnlyList<XElement> rows)
    {
        Guid id = Id(saved, "sourceid");
        var source = rows.SingleOrDefault(r => Guid.TryParse(Text(r, "id"), out var candidate) && candidate == id)
            ?? throw new InvalidOperationException("The saved equipment source is unavailable or disabled.");
        if (Text(source, "name") != Text(saved, "name") || Text(source, "category") != Text(saved, "category"))
            throw new InvalidOperationException("The saved equipment no longer matches its current source.");
        return source;
    }

    // Effective, enabled source rows are supplied by the captured source resolver, never by the client.
    public static CharacterOwnedWeaponSwapCatalog Capture(string xml, IReadOnlyList<XElement> mountSources,
        IReadOnlyList<XElement> weaponSources, IReadOnlyList<XElement> vehicleSources)
        => Capture(xml, mountSources, weaponSources, vehicleSources, false);

    // Selection validates the installed mount without detaching its weapon or ammunition.
    public static CharacterOwnedWeaponSwapCatalog Capture(string xml, IReadOnlyList<XElement> mountSources,
        IReadOnlyList<XElement> weaponSources, IReadOnlyList<XElement> vehicleSources,
        bool forInstalledWeaponSelection)
    {
        var root = CharacterGearEquipmentCapture.Parse(xml).Root!;
        if (root.Name != "character" || !bool.TryParse(Text(root, "created"), out bool career) || !career)
            throw new InvalidOperationException("Open a saved SR5 Career runner.");
        // Every movable descendant keeps its Guid. Reject aliases anywhere in the inventory,
        // including copies outside the two selected branches.
        var equipment = root.Descendants().Where(n => n.Name.LocalName is "weapon" or "accessory" or "gear"
            or "vehicle" or "weaponmount" or "weaponmountoption" or "mod" or "armor" or "armormod"
            or "cyberware" or "bioware").Where(n => n.Elements("guid").Any()).ToArray();
        if (equipment.Length > 10000 || equipment.Select(n => Id(n)).Distinct().Count() != equipment.Length)
            throw new InvalidOperationException("Equipment identity is ambiguous.");
        var inventory = (Container(root, "weapons")?.Elements("weapon") ?? []).Select(Weapon).ToArray();
        var mounts = new List<CharacterOwnedWeaponSwapMount>();
        foreach (var vehicle in Container(root, "vehicles")?.Elements("vehicle") ?? [])
        foreach (var mount in Container(vehicle, "weaponmounts")?.Elements("weaponmount") ?? [])
        {
            Guid vehicleId = Id(vehicle), mountId = Id(mount);
            var weapons = (Container(mount, "weapons")?.Elements("weapon") ?? []).Select(Weapon).ToArray();
            string? blocker = null;
            int capacity = 0;
            IReadOnlyList<string> categories = [], allowedWeapons = [];
            try
            {
                var chassis = Source(vehicle, vehicleSources);
                var size = Source(mount, mountSources);
                if (Text(size, "category") != "Size") throw new InvalidOperationException("Select a source-defined mount size.");
                if (!bool.TryParse(Text(mount, "equipped"), out bool installed) || !installed)
                    throw new InvalidOperationException("Install the mount before swapping its weapon.");
                if (Container(mount, "mods")?.HasElements == true || Text(mount, "weaponfilter").Length != 0)
                    throw new InvalidOperationException("This mount has additional modifications or filters that need desktop authoring.");
                capacity = Text(size, "weaponcapacity") is "" ? 1 : PositiveInt(Text(size, "weaponcapacity"));
                if (PositiveInt(Text(mount, "weaponcapacity")) != capacity || weapons.Length == 0 || weapons.Length > capacity)
                    throw new InvalidOperationException("The saved mount exceeds or disagrees with source weapon capacity.");
                categories = List(Text(size, "weaponcategories"));
                allowedWeapons = List(Text(size, "allowedweapons"));
                if (!List(Text(mount, "weaponmountcategories")).Order(StringComparer.Ordinal).SequenceEqual(categories.Order(StringComparer.Ordinal)))
                    throw new InvalidOperationException("Saved mount category restrictions differ from the current source.");
                // Empty/absent saved allowedweapons is permitted: Chummer5a's mount writer omits it.
                if (Text(mount, "allowedweapons").Length != 0 && !List(Text(mount, "allowedweapons"))
                    .Order(StringComparer.Ordinal).SequenceEqual(allowedWeapons.Order(StringComparer.Ordinal)))
                    throw new InvalidOperationException("Saved mount weapon restrictions differ from the current source.");
                var options = (Container(mount, "weaponmountoptions")?.Elements("weaponmountoption") ?? []).ToArray();
                var components = new Dictionary<string, string>(StringComparer.Ordinal);
                var sources = new List<XElement> { size };
                foreach (var option in options)
                {
                    var source = Source(option, mountSources);
                    string category = Text(source, "category").ToLowerInvariant();
                    if (category is not ("control" or "flexibility" or "visibility") || !components.TryAdd(category, Text(source, "name")))
                        throw new InvalidOperationException("Mount component choices are missing or ambiguous.");
                    sources.Add(source);
                }
                if (components.Count != 3) throw new InvalidOperationException("The mount needs its saved control, flexibility and visibility components.");
                foreach (var source in sources) ValidateComponents(source, chassis, components);
                foreach (var weapon in weapons)
                    if (weapon.Blocker is not null || !Allowed(categories, allowedWeapons, weapon))
                        throw new InvalidOperationException("An installed weapon is incompatible with this mount.");
            }
            catch (Exception error) when (error is InvalidOperationException or FormatException or OverflowException)
            { blocker = error.Message; }
            mounts.Add(new(vehicleId, mountId, Text(vehicle, "name") + " / " + Text(mount, "name"),
                Fingerprint(mount), capacity, categories, allowedWeapons, weapons, blocker));
        }
        return new(mounts, inventory);

        CharacterOwnedWeaponSwapWeapon Weapon(XElement weapon)
        {
            Guid id = Id(weapon);
            string? blocker = null;
            try
            {
                Source(weapon, weaponSources);
                // A generated weapon belongs to its original owner. Underbarrel records inside
                // <underbarrel> travel with the parent; separate parentid siblings are not split.
                if (!forInstalledWeaponSelection && (Text(weapon, "parentid") is not ("" or "00000000-0000-0000-0000-000000000000")
                    || OptionalBoolean(weapon, "included") || OptionalBoolean(weapon, "includedinparent")
                    || OptionalBoolean(weapon, "cyberware")))
                    throw new InvalidOperationException("Included or generated weapons cannot be detached from their owner.");
                if (!forInstalledWeaponSelection && root.Descendants("weapon").Any(w => w != weapon && !w.Ancestors().Contains(weapon)
                    && Guid.TryParse(Text(w, "parentid"), out var parent) && parent == id))
                    throw new InvalidOperationException("This weapon has separate dependent records; use desktop authoring.");
                foreach (var childWeapon in weapon.DescendantsAndSelf("weapon"))
                    if (!forInstalledWeaponSelection && HasLoadedAmmunition(childWeapon))
                        throw new InvalidOperationException("Unload ammunition before moving this weapon; loaded ammunition belongs to its current inventory.");
                // Unknown hierarchy cannot be relocated as if it were a complete weapon subtree.
                foreach (var child in weapon.Descendants().Where(n => n.Name.LocalName is "weapon" or "accessory" or "gear"))
                    Id(child);
            }
            catch (InvalidOperationException error) { blocker = error.Message; }
            return new(id, Text(weapon, "name"), Text(weapon, "category"), Fingerprint(weapon), blocker);
        }
    }

    private static bool HasLoadedAmmunition(XElement weapon)
    {
        if (Text(weapon, "ammo") is "" or "0") return false;
        var clips = Container(weapon, "clips");
        if (clips is not null)
            return clips.Elements("clip").Any(c => Text(c, "id") is not ("" or "00000000-0000-0000-0000-000000000000"));
        // Native Chummer5a clips take precedence over legacy saved slots.
        return new[] { "", "2", "3", "4" }.Any(suffix =>
            Text(weapon, "ammoloaded" + suffix) is not ("" or "00000000-0000-0000-0000-000000000000"));
    }

    private static bool OptionalBoolean(XElement node, string field)
    {
        string text = Text(node, field);
        return text.Length == 0 ? false : bool.TryParse(text, out bool value) ? value
            : throw new InvalidOperationException("Invalid saved equipment flag.");
    }

    private static int PositiveInt(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture,
        out int number) && number is > 0 and <= 100 ? number : throw new InvalidOperationException("Unsupported weapon capacity.");

    private static void ValidateComponents(XElement source, XElement chassis, IReadOnlyDictionary<string, string> components)
    {
        if (source.Elements().Any(e => e.Name.LocalName is "bonus" or "wirelessbonus" or "weaponfilter" or "addweapon"))
            throw new InvalidOperationException("This mount needs additional source effect or filter authority.");
        foreach (string rule in new[] { "required", "forbidden" })
        {
            var restrictions = Container(source, rule);
            if (restrictions is null) continue;
            if (restrictions.HasAttributes || !restrictions.HasElements)
                throw new InvalidOperationException("Unsupported mount prerequisite.");
            foreach (var details in restrictions.Elements())
            {
                if (details.HasAttributes || !details.HasElements) throw new InvalidOperationException("Unsupported mount prerequisite.");
                if (details.Name == "weaponmountdetails")
                {
                    // Chummer5a filters each option category independently: alternatives within
                    // a category are OR; required categories must all match.
                    foreach (var group in details.Elements().GroupBy(e => e.Name.LocalName))
                    {
                        if (!components.TryGetValue(group.Key, out var chosen) || group.Any(e => e.HasElements || e.HasAttributes))
                            throw new InvalidOperationException("Unsupported mount component prerequisite.");
                        bool matches = group.Any(e => e.Value == chosen);
                        if (rule == "required" ? !matches : matches)
                            throw new InvalidOperationException("The installed mount components are incompatible.");
                    }
                }
                else if (details.Name == "vehicledetails")
                {
                    // Canonical mount chassis constraints use simple OR comparisons. Do not
                    // silently admit custom expression trees requiring another interpreter.
                    bool matches = false;
                    foreach (var condition in details.Elements())
                    {
                        if (condition.HasElements || condition.Attributes().Any(a => a.Name != "operation")
                            || condition.Name.LocalName is not ("category" or "name"))
                            throw new InvalidOperationException("Unsupported mount chassis prerequisite.");
                        string actual = Text(chassis, condition.Name.LocalName);
                        matches |= condition.Attribute("operation")?.Value switch
                        {
                            null or "equals" => actual == condition.Value,
                            "contains" => actual.Contains(condition.Value, StringComparison.Ordinal),
                            _ => throw new InvalidOperationException("Unsupported mount chassis comparison.")
                        };
                    }
                    if (rule == "required" ? !matches : matches)
                        throw new InvalidOperationException("The mount components are incompatible with this chassis.");
                }
                else throw new InvalidOperationException("Unsupported mount prerequisite.");
            }
        }
    }

    private static bool Allowed(IReadOnlyList<string> categories, IReadOnlyList<string> names, CharacterOwnedWeaponSwapWeapon weapon)
        => (categories.Count == 0 || categories.Contains(weapon.Category, StringComparer.Ordinal))
        && (names.Count == 0 || names.Contains(weapon.Name, StringComparer.Ordinal));

    public static string? Blocker(CharacterOwnedWeaponSwapMount mount, CharacterOwnedWeaponSwapWeapon mounted,
        CharacterOwnedWeaponSwapWeapon inventory) => mount.Blocker ?? mounted.Blocker ?? inventory.Blocker
        ?? (mounted.Id == inventory.Id ? "Choose two distinct owned weapons." : null)
        ?? (!Allowed(mount.AllowedCategories, mount.AllowedWeapons, inventory) ? "This weapon category or model is not allowed in the selected mount." : null);

    public static bool IsConfirmed(CharacterCareerGearEquipmentCommand command)
        => command is { WeaponSwap: { Selection: not null, Mount: { Weapons: not null, AllowedCategories: not null, AllowedWeapons: not null }, Mounted: not null, Inventory: not null } plan, Loadout: null, Before: null, Request.Loadout: null }
        && Same(plan.Selection, command.Request.WeaponSwap) && command.Request.Identity?.GearPath is { Count: 0 }
        && command.Request.ExpectedNodeRevision == "" && !command.Request.Equipped
        && plan.Selection.VehicleId != Guid.Empty && plan.Selection.MountId != Guid.Empty
        && plan.Selection.VehicleId == plan.Mount.VehicleId && plan.Selection.MountId == plan.Mount.MountId
        && plan.Selection.MountedWeaponId == plan.Mounted.Id && plan.Selection.InventoryWeaponId == plan.Inventory.Id
        && plan.Mounted.Id != Guid.Empty && plan.Inventory.Id != Guid.Empty
        && plan.Mount.Capacity is > 0 and <= 100 && plan.Mount.Weapons.Count <= plan.Mount.Capacity
        && plan.Mount.Weapons.Count(w => Same(w, plan.Mounted)) == 1
        && CharacterCareerGearEquipmentTransaction.IsDigest(plan.Mount.Fingerprint)
        && CharacterCareerGearEquipmentTransaction.IsDigest(plan.Mounted.Fingerprint)
        && CharacterCareerGearEquipmentTransaction.IsDigest(plan.Inventory.Fingerprint)
        && Blocker(plan.Mount, plan.Mounted, plan.Inventory) is null;

    public static bool TryPlan(CharacterCareerGearEquipmentCatalog catalog, CharacterCareerGearEquipmentRequest request,
        out CharacterCareerGearEquipmentCommand? command)
    {
        command = null;
        if (catalog.WeaponSwaps is not { } swaps || request.WeaponSwap is not { } selection || request.Loadout is not null) return false;
        var mount = swaps.Mounts.SingleOrDefault(m => m.VehicleId == selection.VehicleId && m.MountId == selection.MountId);
        var mounted = mount?.Weapons.SingleOrDefault(w => w.Id == selection.MountedWeaponId);
        var inventory = swaps.Inventory.SingleOrDefault(w => w.Id == selection.InventoryWeaponId);
        if (mount is null || mounted is null || inventory is null || Blocker(mount, mounted, inventory) is not null) return false;
        var candidate = new CharacterCareerGearEquipmentCommand(request, catalog.Binding, null, true,
            WeaponSwap: new(selection, mount, mounted, inventory));
        if (!CharacterCareerGearEquipmentTransaction.IsConfirmedCommand(candidate)) return false;
        command = candidate with { ExplicitlyConfirmed = false };
        return true;
    }

    public static WorkspaceDocument Apply(WorkspaceDocument original, CharacterOwnedWeaponSwapPlan plan)
    {
        var document = CharacterGearEquipmentCapture.Parse(original.Content);
        var root = document.Root!;
        var vehicle = Container(root, "vehicles")!.Elements("vehicle").Single(v => Id(v) == plan.Selection.VehicleId);
        var mount = Container(vehicle, "weaponmounts")!.Elements("weaponmount").Single(m => Id(m) == plan.Selection.MountId);
        var mounted = Container(mount, "weapons")!.Elements("weapon").Single(w => Id(w) == plan.Mounted.Id);
        var inventory = Container(root, "weapons")!.Elements("weapon").Single(w => Id(w) == plan.Inventory.Id);
        if (Fingerprint(mount) != plan.Mount.Fingerprint || Fingerprint(mounted) != plan.Mounted.Fingerprint
            || Fingerprint(inventory) != plan.Inventory.Fingerprint)
            throw new InvalidOperationException("The reviewed weapon records changed.");
        // Clone into the exact two positions. Only containment changes: identities, clips,
        // accessories, underbarrels, firing modes, locations and unknown XML remain intact.
        mounted.ReplaceWith(new XElement(inventory));
        inventory.ReplaceWith(new XElement(mounted));
        return original with { State = original.State with { Payload = document.ToString(SaveOptions.DisableFormatting) } };
    }
}
