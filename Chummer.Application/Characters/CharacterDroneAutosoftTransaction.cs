using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>Transfer an owned SR5 autosoft between inventory and a drone's local gear.</summary>
public static class CharacterDroneAutosoftTransaction
{
    public static readonly Guid TargetingSourceId = new("0949997a-acb7-49d9-9905-5ae2cd35626f");
    private sealed record ProgramType(string Name, bool RequiresModel, bool RequiresWeapon = false);

    private static readonly Dictionary<Guid, ProgramType> Programs = new()
    {
        [new Guid("149a8dd2-dfef-473f-94a4-1bdd77e4f855")] = new("Clearsight Autosoft", false),
        [new Guid("f84179b8-34b2-4fb1-bb24-099b0b700b5b")] = new("Electronic Warfare Autosoft", false),
        [new Guid("80137629-41f0-41da-bfed-c8a1388b759e")] = new("[Model] Evasion Autosoft", true),
        [new Guid("9d81218f-ee70-4304-9a09-ac865d84b8e0")] = new("[Model] Maneuvering Autosoft", true),
        [new Guid("c29a96f9-25bf-4ebc-8c56-f4c8afc3c002")] = new("[Model] Stealth Autosoft", true),
        [TargetingSourceId] = new("[Weapon] Targeting Autosoft", false, true)
    };

    private static bool EmptyBonus(XElement? bonus) => bonus is null
        || (!bonus.HasAttributes && !bonus.HasElements && string.IsNullOrWhiteSpace(bonus.Value));

    private static string Text(XElement node, string field) => node.Elements(field).SingleOrDefault()?.Value.Trim() ?? "";
    private static Guid Id(XElement node, string field = "guid") => Guid.TryParseExact(Text(node, field), "D", out var id)
        && id != Guid.Empty ? id : throw new InvalidOperationException("Equipment needs a unique saved identity.");
    private static string Fingerprint(XElement node) => CharacterCareerGearEquipmentTransaction.Hash(node.ToString(SaveOptions.DisableFormatting));
    private static bool Same<T>(T a, T b) => CharacterCareerGearEquipmentTransaction.Same(a, b);
    private static XElement? Container(XElement node, string name) => node.Elements(name).SingleOrDefault();
    private static int Rating(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n)
        && n is > 0 and <= 6 ? n : throw new InvalidOperationException("This autosoft rating needs desktop review.");
    private static bool ModelSelection(XElement? bonus)
        => SourceSelection(bonus, "vehicles.xml", "/chummer/vehicles/vehicle");
    private static bool WeaponSelection(XElement? bonus)
        => SourceSelection(bonus, "weapons.xml", "/chummer/weapons/weapon[type = 'Ranged']");
    private static bool SourceSelection(XElement? bonus, string file, string xpath)
        => bonus is { HasAttributes: false } && bonus.Elements().Count() == 1
            && bonus.Nodes().All(n => n is XElement or XComment || n is XText t && string.IsNullOrWhiteSpace(t.Value))
            && bonus.Elements().Single() is { HasElements: false } select && select.Name == "selecttext"
            && string.IsNullOrWhiteSpace(select.Value) && select.Attributes().Count() == 3
            && select.Attribute("xml")?.Value == file
            && select.Attribute("xpath")?.Value == xpath
            && select.Attribute("allowedit")?.Value == "True";
    private static XElement Source(XElement saved, IReadOnlyList<XElement> rows)
    {
        var id = Id(saved, "sourceid");
        var row = rows.SingleOrDefault(r => Guid.TryParse(Text(r, "id"), out var sourceId) && sourceId == id)
            ?? throw new InvalidOperationException("The owned item's enabled source is unavailable.");
        if (Text(row, "name") != saved.Elements("name").SingleOrDefault()?.Value
            || Text(row, "category") != saved.Elements("category").SingleOrDefault()?.Value)
            throw new InvalidOperationException("The owned item differs from its current source.");
        return row;
    }

    public static CharacterDroneAutosoftCatalog Capture(string xml, IReadOnlyList<XElement> gearSources,
        IReadOnlyList<XElement> vehicleSources)
        => Capture(xml, gearSources, vehicleSources, null, null);

    public static CharacterDroneAutosoftCatalog Capture(string xml, IReadOnlyList<XElement> gearSources,
        IReadOnlyList<XElement> vehicleSources, IReadOnlyList<XElement>? weaponSources,
        IReadOnlyList<XElement>? mountSources)
    {
        var root = CharacterGearEquipmentCapture.Parse(xml).Root!;
        if (root.Name != "character" || !bool.TryParse(Text(root, "created"), out bool career) || !career)
            throw new InvalidOperationException("Open a saved SR5 Career runner.");
        var identities = root.Descendants().Where(n => n.Name.LocalName is "gear" or "vehicle" or "weapon" or "accessory"
            or "armor" or "armormod" or "weaponmount" or "weaponmountoption" or "mod" or "cyberware" or "bioware")
            .Where(n => n.Elements("guid").Any()).Select(n => Id(n)).ToArray();
        if (identities.Length > 10000 || identities.Distinct().Count() != identities.Length)
            throw new InvalidOperationException("Equipment identities are ambiguous.");
        var inventory = (Container(root, "gears")?.Elements("gear") ?? []).Where(IsAutosoft).Select(g => Copy(g)).ToArray();
        // Reuse the mount's source/category/capacity authority. No weapon or ammo is moved.
        var mounts = weaponSources is not null && mountSources is not null
            ? CharacterOwnedWeaponSwapTransaction.Capture(xml, mountSources, weaponSources, vehicleSources,
                forInstalledWeaponSelection: true).Mounts : null;
        var drones = new List<CharacterDroneAutosoftDrone>();
        foreach (var vehicle in Container(root, "vehicles")?.Elements("vehicle") ?? [])
        {
            var id = Id(vehicle); var sourceId = Id(vehicle, "sourceid");
            var localGear = Container(vehicle, "gears");
            var assigned = (localGear?.Descendants("gear") ?? []).Where(IsAutosoft).Select(gear =>
            {
                var copy = Copy(gear);
                return gear.Parent == localGear || copy.Blocker is not null
                    ? copy : copy with { Blocker = "This copy belongs to an installed component." };
            }).ToArray();
            string? blocker = null;
            try
            {
                var source = Source(vehicle, vehicleSources);
                if (!Text(source, "category").StartsWith("Drones: ", StringComparison.Ordinal))
                    throw new InvalidOperationException("Choose an owned source-defined drone.");
                // No program is activated here: retain the complete chassis, Pilot, modifications and installed gear.
            }
            catch (InvalidOperationException error) { blocker = error.Message; }
            drones.Add(new(id, sourceId, Text(vehicle, "name"), Fingerprint(vehicle), assigned, blocker)
            {
                Weapons = mounts?.Where(m => m.VehicleId == id).SelectMany(m => m.Weapons.Select(w =>
                {
                    var saved = vehicle.Descendants("weapon").Single(n => Id(n) == w.Id);
                    string? error = m.Blocker ?? w.Blocker;
                    Guid weaponSourceId = Guid.Empty;
                    try
                    {
                        var source = Source(saved, weaponSources!);
                        weaponSourceId = Id(saved, "sourceid");
                        if (Text(source, "type") != "Ranged"
                            || weaponSources!.Count(r => Text(r, "name") == Text(source, "name")) != 1)
                            throw new InvalidOperationException("Targeting requires one unambiguous ranged weapon source.");
                        if (!bool.TryParse(Text(saved, "equipped"), out bool equipped) || !equipped)
                            throw new InvalidOperationException("Equip the installed weapon before selecting its Targeting program.");
                    }
                    catch (InvalidOperationException failure) { error ??= failure.Message; }
                    return new CharacterDroneAutosoftWeapon(w.Id, weaponSourceId, m.MountId, w.Name, w.Fingerprint, error);
                })).ToArray()
            });
        }
        var consoles = new List<CharacterRccAutosoftConsole>();
        foreach (var console in Container(root, "gears")?.Elements("gear")
            .Where(g => Text(g, "category") == "Rigger Command Consoles") ?? [])
        {
            var id = Id(console);
            Guid.TryParse(Text(console, "sourceid"), out var sourceId);
            int? device = null, processing = null, slots = null;
            bool equipped = false;
            string? blocker = null;
            try
            {
                var source = Source(console, gearSources);
                device = Scalar("devicerating", "devicerating");
                processing = Scalar("dataprocessing", "dataprocessing");
                slots = Scalar("programs", "programlimit");
                if (!bool.TryParse(Text(console, "equipped"), out equipped)
                    || !decimal.TryParse(Text(console, "qty"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity)
                    || quantity != 1 || Text(console, "parentid") is not ("" or "00000000-0000-0000-0000-000000000000"))
                    throw new InvalidOperationException("Choose one independently owned RCC with a valid saved equipped setting.");
                int Scalar(string sourceField, string savedField)
                {
                    if (!int.TryParse(Text(source, sourceField), NumberStyles.None, CultureInfo.InvariantCulture, out int value)
                        || value is < 0 or > 100 || Text(console, savedField) is not { Length: > 0 } saved
                        || !int.TryParse(saved, NumberStyles.None, CultureInfo.InvariantCulture, out int savedValue) || savedValue != value)
                        throw new InvalidOperationException("The RCC's saved attributes differ from its current source; review the console on Windows.");
                    return value;
                }
            }
            catch (InvalidOperationException error) { blocker = error.Message; }
            var children = Container(console, "children");
            var copies = (children?.Descendants("gear") ?? []).Where(IsAutosoft).Select(g =>
            {
                CharacterDroneAutosoftCopy copy;
                try { copy = Copy(g, id); }
                catch (InvalidOperationException error)
                {
                    copy = new(Id(g), Guid.Empty, Text(g, "name"), "", 0, Fingerprint(g), error.Message);
                }
                return g.Parent == children || copy.Blocker is not null ? copy
                    : copy with { Blocker = "This autosoft belongs to an RCC component, not directly to the console." };
            }).ToArray();
            consoles.Add(new(id, sourceId, Text(console, "name"), Fingerprint(console), device, processing, slots,
                equipped, copies, blocker));
        }
        return new(drones, inventory) { Consoles = consoles.Count == 0 ? null : consoles };

        bool IsAutosoft(XElement gear) => Text(gear, "category") == "Autosofts";
        CharacterDroneAutosoftCopy Copy(XElement gear, Guid? consoleId = null)
        {
            var id = Id(gear); var sourceId = Id(gear, "sourceid"); int rating = 0; string? blocker = null;
            try
            {
                var source = Source(gear, gearSources);
                if (!Programs.TryGetValue(sourceId, out var program) || Text(source, "name") != program.Name
                    || Text(source, "category") != "Autosofts")
                    throw new InvalidOperationException("This autosoft type needs its own loadout rules.");
                // Admit the known selection, including character-bound rating amendments, but never interpret new effects as metadata.
                string[] fields = ["id", "name", "category", "rating", "minrating", "source", "page", "avail", "cost", "bonus", "translate", "altpage"];
                if (source.HasAttributes || source.Elements().Any(e => !fields.Contains(e.Name.LocalName, StringComparer.Ordinal))
                    || source.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
                    || source.Elements().Where(e => e.Name != "bonus").Any(e => e.HasAttributes || e.HasElements)
                    || !(program.RequiresWeapon ? WeaponSelection(Container(source, "bonus"))
                        : program.RequiresModel ? ModelSelection(Container(source, "bonus")) : EmptyBonus(Container(source, "bonus"))))
                    throw new InvalidOperationException("The autosoft source has additional semantics requiring desktop review.");
                rating = Rating(Text(gear, "rating"));
                if (rating > Rating(Text(source, "rating")) || Text(source, "minrating") is { Length: > 0 } minimum && rating < Rating(minimum))
                    throw new InvalidOperationException("The owned rating is outside the current source bounds.");
                var savedModel = Container(gear, "extra")?.Value ?? "";
                if ((program.RequiresModel || program.RequiresWeapon) && (savedModel.Length is 0 or > 512 || savedModel != savedModel.Trim()))
                    throw new InvalidOperationException("The autosoft needs its exact saved model or weapon selection.");
                if (!program.RequiresModel && !program.RequiresWeapon && savedModel.Length != 0)
                    throw new InvalidOperationException("This general-purpose autosoft has an unexpected saved selection.");
                if (!decimal.TryParse(Text(gear, "qty"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity) || quantity != 1
                    || Text(gear, "parentid") is not ("" or "00000000-0000-0000-0000-000000000000")
                        && (!Guid.TryParse(Text(gear, "parentid"), out var parent) || parent != consoleId)
                    || Text(gear, "location") is not ("" or "00000000-0000-0000-0000-000000000000")
                    || Container(gear, "children")?.HasElements == true
                    || new[] { "includedinparent", "included", "active", "homenode", "bonded" }.Any(f => Text(gear, f) is not ("" or "False" or "false"))
                    || Text(gear, "weaponguid") is not ("" or "00000000-0000-0000-0000-000000000000")
                    || new[] { "wirelessbonus", "weaponbonus", "flechetteweaponbonus" }.Any(f => Container(gear, f) is { } effect && (effect.HasElements || effect.Value.Length != 0)))
                    throw new InvalidOperationException("Select one independent, unlocated autosoft copy without generated state.");
                if (!EmptyBonus(Container(gear, "bonus")) && !(program.RequiresModel && ModelSelection(Container(gear, "bonus")))
                    && !(program.RequiresWeapon && WeaponSelection(Container(gear, "bonus"))))
                    throw new InvalidOperationException("Saved autosoft effects differ from the current source.");
                if (!bool.TryParse(Text(gear, "equipped"), out _)) throw new InvalidOperationException("The saved autosoft equipped flag is invalid.");
                var effects = root.Descendants("improvement")
                    .Where(n => Text(n, "sourcename").StartsWith(id.ToString("D"), StringComparison.OrdinalIgnoreCase)).ToArray();
                if (effects.Length != 0)
                {
                    // PickGear on an equipped RCC retains the native selecttext Text row.
                    // Admit only that exact inert choice; ordinary inventory/drone transfer
                    // semantics and all other linked effects remain unchanged.
                    bool enabled = bool.Parse(Text(gear, "equipped")) && consoleId is { } consoleOwner
                        && root.Elements("gears").Elements("gear").SingleOrDefault(g => Id(g) == consoleOwner) is { } console
                        && bool.TryParse(Text(console, "equipped"), out bool consoleEquipped) && consoleEquipped;
                    if (consoleId is null || sourceId != TargetingSourceId && sourceId != Guid.Parse("9d81218f-ee70-4304-9a09-ac865d84b8e0")
                        || effects is not [var effect]
                        || !CharacterSheetOwnerGraph.IsAutosoftSelectionTextRow(id, savedModel, enabled, effect))
                        throw new InvalidOperationException("This autosoft owns additional effects requiring desktop review.");
                }
            }
            catch (InvalidOperationException error) { blocker = error.Message; }
            return new(id, sourceId, Text(gear, "name"), Container(gear, "extra")?.Value ?? "", rating, Fingerprint(gear), blocker)
            {
                Equipped = (sourceId == TargetingSourceId || sourceId == Guid.Parse("9d81218f-ee70-4304-9a09-ac865d84b8e0"))
                    && bool.TryParse(Text(gear, "equipped"), out bool equipped) ? equipped : null
            };
        }
    }

    public static string? Blocker(CharacterDroneAutosoftDrone drone, CharacterDroneAutosoftCopy copy)
        => Blocker(drone, copy, new CharacterDroneAutosoftSelection(drone.Id, copy.Id));

    public static string? Blocker(CharacterDroneAutosoftDrone drone, CharacterDroneAutosoftCopy copy,
        CharacterDroneAutosoftSelection selection)
    {
        if (selection.VehicleId != drone.Id || drone.Id == Guid.Empty || selection.GearId != copy.Id
            || copy.Id == Guid.Empty || drone.Assigned is null || drone.Assigned.Any(item => item is null))
            return "The selected drone or autosoft is unavailable.";
        if ((drone.Blocker ?? copy.Blocker) is { } unavailable) return unavailable;

        if (!Programs.TryGetValue(copy.SourceId, out var program) || copy.Name != program.Name
            || (program.RequiresModel || program.RequiresWeapon ? string.IsNullOrWhiteSpace(copy.Model) : copy.Model != ""))
            return "The selected autosoft does not match its source.";
        if (selection.Action == CharacterDroneAutosoftAction.ReturnToInventory)
            return selection.WeaponId is null && selection.ReplacedGearId is null && drone.Assigned.Any(item => Same(item, copy))
                ? null : "Choose the assigned copy to return to inventory.";

        if (program.RequiresWeapon)
        {
            var weapon = drone.Weapons?.SingleOrDefault(w => w.Id == selection.WeaponId);
            if (weapon is null || weapon.Id == Guid.Empty || weapon.SourceId == Guid.Empty || weapon.MountId == Guid.Empty
                || !CharacterCareerGearEquipmentTransaction.IsDigest(weapon.Fingerprint))
                return "Choose the actual installed weapon on this drone.";
            if (weapon.Blocker is not null) return weapon.Blocker;
            if (copy.Model != weapon.Name) return "The Targeting specialization must match the installed weapon's exact source name.";
            if (copy.Equipped is null) return "The saved Targeting equipped setting is unavailable.";
        }
        else if (selection.WeaponId is not null) return "This autosoft does not use a weapon selection.";

        if (program.RequiresModel && copy.Model != drone.Name) return "The autosoft model must match the owned drone exactly.";
        if (drone.Assigned.Any(item => item.Id == copy.Id)) return "Choose the incoming copy from inventory.";
        var installed = drone.Assigned.Where(item => item.SourceId == copy.SourceId
            && (!program.RequiresWeapon || item.Model == copy.Model)).ToArray();
        if (selection.Action == CharacterDroneAutosoftAction.Assign && selection.ReplacedGearId is null)
            return installed.Length == 0 ? null : "Review a replacement or return the assigned copy first.";
        if (selection.Action != CharacterDroneAutosoftAction.Replace || selection.ReplacedGearId is not Guid replaced
            || replaced == Guid.Empty || installed.Length != 1 || installed[0].Id != replaced)
            return "Choose the exact assigned copy to replace.";
        var outgoing = installed[0];
        if (outgoing.Blocker is not null) return outgoing.Blocker;
        return outgoing.Name == program.Name && outgoing.Rating is > 0 and <= 6
            && CharacterCareerGearEquipmentTransaction.IsDigest(outgoing.Fingerprint)
            ? null : "The assigned copy is unavailable for replacement.";
    }

    public static bool IsConfirmed(CharacterCareerGearEquipmentCommand command)
        => command is { Autosoft: { Selection: not null, Drone: { Assigned: not null }, Copy: not null } plan,
            Before: null, Loadout: null, WeaponSwap: null, Request.Loadout: null, Request.WeaponSwap: null }
        && Same(plan.Selection, command.Request.Autosoft) && command.Request.Identity?.GearPath is { Count: 0 }
        && command.Request.ExpectedNodeRevision == "" && !command.Request.Equipped
        && plan.Selection.VehicleId != Guid.Empty && plan.Selection.GearId != Guid.Empty
        && plan.Selection.VehicleId == plan.Drone.Id && plan.Selection.GearId == plan.Copy.Id
        && plan.Copy.Rating is > 0 and <= 6
        && CharacterCareerGearEquipmentTransaction.IsDigest(plan.Drone.Fingerprint)
        && CharacterCareerGearEquipmentTransaction.IsDigest(plan.Copy.Fingerprint) && Blocker(plan.Drone, plan.Copy, plan.Selection) is null;

    public static bool TryPlan(CharacterCareerGearEquipmentCatalog catalog, CharacterCareerGearEquipmentRequest request,
        out CharacterCareerGearEquipmentCommand? command)
    {
        command = null;
        if (catalog.Autosofts is not { } sources || request.Autosoft is not { } selection || request.Loadout is not null || request.WeaponSwap is not null) return false;
        var drone = sources.Drones.SingleOrDefault(d => d.Id == selection.VehicleId);
        if (drone is null) return false;
        var origin = selection.Action == CharacterDroneAutosoftAction.ReturnToInventory ? drone.Assigned : sources.Inventory;
        var copy = origin.SingleOrDefault(g => g.Id == selection.GearId);
        if (copy is null || Blocker(drone, copy, selection) is not null) return false;
        var candidate = new CharacterCareerGearEquipmentCommand(request, catalog.Binding, null, true, Autosoft: new(selection, drone, copy));
        if (!CharacterCareerGearEquipmentTransaction.IsConfirmedCommand(candidate)) return false;
        command = candidate with { ExplicitlyConfirmed = false };
        return true;
    }

    public static WorkspaceDocument Apply(WorkspaceDocument original, CharacterDroneAutosoftPlan plan)
    {
        var document = CharacterGearEquipmentCapture.Parse(original.Content); var root = document.Root!;
        var drone = Container(root, "vehicles")!.Elements("vehicle").Single(v => Id(v) == plan.Selection.VehicleId);
        var selection = plan.Selection;
        if (Fingerprint(drone) != plan.Drone.Fingerprint || Blocker(plan.Drone, plan.Copy, selection) is not null)
            throw new InvalidOperationException("The reviewed drone or autosoft assignment changed.");

        bool returning = selection.Action == CharacterDroneAutosoftAction.ReturnToInventory;
        var copy = DirectCopy(returning ? drone : root, selection.GearId);
        if (Fingerprint(copy) != plan.Copy.Fingerprint)
            throw new InvalidOperationException("The reviewed autosoft changed.");

        if (selection.Action == CharacterDroneAutosoftAction.Replace)
        {
            var outgoing = DirectCopy(drone, selection.ReplacedGearId!.Value);
            var reviewed = plan.Drone.Assigned.Single(g => g.Id == selection.ReplacedGearId);
            if (Fingerprint(outgoing) != reviewed.Fingerprint)
                throw new InvalidOperationException("The assigned copy changed.");
            // Keep both positions as well as the complete gear records, including private extensions.
            copy.ReplaceWith(new XElement(outgoing));
            outgoing.ReplaceWith(copy);
        }
        else
        {
            var destination = returning ? root : drone;
            var gears = Container(destination, "gears");
            if (gears is null) { gears = new XElement("gears"); destination.Add(gears); }
            copy.Remove();
            gears.Add(copy);
        }
        return original with { State = original.State with { Payload = document.ToString(SaveOptions.DisableFormatting) } };
    }
    private static XElement DirectCopy(XElement owner, Guid id)
        => Container(owner, "gears")?.Elements("gear").SingleOrDefault(g => Id(g) == id)
            ?? throw new InvalidOperationException("The reviewed copy is no longer in that inventory.");

}
