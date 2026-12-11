using System.Xml.Linq;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    // Populated only by the ordinary source declaration validators. An included
    // flag or a nested saved owner is not evidence that the source generated it.
    private readonly Dictionary<XElement, XElement> declaredEquipmentChildren = [];

    private static CharacterSheetOwnerGraph ReadMountedWeaponEquipment(XElement character,
        XElement weapon, ICharacterSourceDataContext context)
    {
        var graph = new CharacterSheetOwnerGraph(character, context, [], null);
        var mount = new XElement("mount", new XElement("weapons", new XElement(weapon)));
        graph.ReadContainer(mount, "weapons", "Weapon", "weapon", true, "mounted-weapon", 0);
        var primary = graph.owners.Single(o => ReferenceEquals(o.Saved.Parent?.Parent, mount));
        Need(mount.Descendants().Where(e => Node(e, "sourceid") is not null || Node(e, "guid") is not null)
            .All(e => graph.owners.Any(o => ReferenceEquals(o.Saved, e))),
            "drone-equipment-owner-unconsumed", primary.Path);
        foreach (var owner in graph.owners)
        {
            Need(!owner.Saved.HasAttributes && owner.Saved.Elements().GroupBy(e => e.Name).All(g => g.Count() == 1),
                "drone-equipment-saved-shape", owner.Path);
            // These effects can escape the weapon and change character-wide
            // results. Do not isolate unknown effects merely because their owner
            // happens to be mounted, or because wireless is currently off.
            foreach (string field in new[] { "bonus", "wirelessbonus", "pairbonus", "wirelesspairbonus",
                "firstlevelbonus", "weaponbonus", "wirelessweaponbonus", "flechetteweaponbonus" })
                Need(Empty3474(owner.Source, field) && Empty3474(owner.Saved, field),
                    "drone-equipment-effect-unconsumed", owner.Path + "/" + field);
            Need(!(Node(character, "improvements")?.Elements() ?? []).Any(e =>
                Text(e, "sourcename", "").StartsWith(owner.Id.ToString("D"), StringComparison.OrdinalIgnoreCase)),
                "drone-equipment-linked-effect-unconsumed", owner.Path);
            if (owner != primary)
                Need((graph.declaredEquipmentChildren.ContainsKey(owner.Saved) || graph.factoryUnderbarrels1855.Contains(owner.Saved))
                    && owner.Saved.Parent?.Parent is { } parent && graph.owners.Any(o => ReferenceEquals(o.Saved, parent))
                    && Id(owner.Saved, "parentid") == Id(parent, "guid")
                    && Dec(owner.Saved, "cost", -1) == 0 && Dec(owner.Saved, "qty", 1) == 1,
                    "drone-equipment-declaration-or-parent-mismatch", owner.Path);
            if (owner.Kind == "Weapon")
            {
                ValidateStockWeaponSource11124(owner);
                // Same-book resolution must validate the declaration grammar too;
                // off-book installed resolution already enforces this vocabulary.
                var accessories = Node(owner.Source, "accessories");
                Need(accessories is null || !accessories.HasAttributes
                    && accessories.Nodes().All(n => n is XElement || n is XComment
                        || n is XText t && string.IsNullOrWhiteSpace(t.Value))
                    && accessories.Elements().All(a => a.Name == "accessory" && !a.HasAttributes
                        && a.Elements().ToArray() is [var name] && name.Name == "name"
                        && !name.HasAttributes && !name.HasElements && !string.IsNullOrWhiteSpace(name.Value)),
                    "drone-accessory-declaration-unconsumed", owner.Path);
            }
            if (owner.Kind == "WeaponAccessory")
            {
                // Weapon.Create installs mandatory accessories internally. Other
                // attachments still require their own installation authority.
                Need(Flag(owner.Saved, "included", false) && Text(owner.Saved, "mount") == "Internal"
                    && Text(owner.Saved, "extramount", "None") is "" or "None"
                    && owner.Rating == Int(owner.Source, "rating", 0),
                    "drone-included-accessory-mismatch", owner.Path);
                foreach (string field in new[] { "accuracy", "damage", "ap", "reach", "conceal" })
                    Need(Text(owner.Saved, field, "0") == Text(owner.Source, field, "0"),
                        "drone-accessory-saved-source-mismatch", owner.Path + "/" + field);
                foreach (string field in new[] { "ammo", "ammobonus", "ammobonuspercent", "ammoreplace" })
                    Need(Text(owner.Saved, field, "0") is "" or "0" && Text(owner.Source, field, "0") is "" or "0",
                        "drone-accessory-ammunition-unconsumed", owner.Path + "/" + field);
            }
            if (owner.Kind == "Gear")
            {
                var instruction = graph.declaredEquipmentChildren[owner.Saved];
                foreach (string field in new[] { "category", "capacity", "armorcapacity", "avail" })
                    Need(Text(owner.Saved, field, "") == Text(instruction, field, Text(owner.Source, field, "")),
                        "drone-generated-gear-source-mismatch", owner.Path + "/" + field);
                Need(!Flag(owner.Saved, "bonded", false), "drone-generated-gear-bond-unconsumed", owner.Path);
            }
        }
        Need(graph.checks.All(check => check()), "drone-equipment-source-changed", primary.Path);
        return graph;
    }

    internal sealed record MountedWeaponFacts(int? AccuracyAdjustment, string? PreviewBlocker, bool EmptyMagazine);

    internal static bool TryReadMountedWeaponFacts(XElement character, XElement weapon, XElement source,
        ICharacterSourceDataContext context, out MountedWeaponFacts? facts)
    {
        facts = null;
        try
        {
            var graph = ReadMountedWeaponEquipment(character, weapon, context);
            var primary = graph.owners[0];
            Need(XNode.DeepEquals(primary.Source, Parse(source.ToString(SaveOptions.DisableFormatting))),
                "drone-weapon-source-mismatch", primary.Path);
            string? previewBlocker = null;
            var adjustments = new List<int>();
            foreach (var owner in graph.owners)
            {
                if (Flag(owner.Saved, "wirelesson", false))
                    previewBlocker ??= "Wireless equipment requires a separate autonomous attack calculation.";
                foreach (string field in new[] { "accuracybonus", "dicepool" })
                    if (Text(owner.Saved, field, "0") is not ("" or "0") || Text(owner.Source, field, "0") is not ("" or "0"))
                        previewBlocker ??= "Additional attack modifiers are not supported by this preview.";
                if (owner.Kind != "WeaponAccessory" || !owner.Enabled
                    || !ReferenceEquals(owner.Saved.Parent?.Parent, primary.Saved)) continue;
                if (!int.TryParse(Text(owner.Source, "accuracy", "0"), System.Globalization.NumberStyles.AllowLeadingSign,
                    System.Globalization.CultureInfo.InvariantCulture, out int adjustment) || adjustment is < 0 or > 100)
                    previewBlocker ??= "This accessory Accuracy expression requires another attack calculation.";
                else if (adjustment != 0) adjustments.Add(adjustment);
            }
            // A single positive accessory adjustment has the same result under
            // both native stacking branches. Multiple adjustments need explicit
            // stacking semantics; never infer those from a display name or GUID.
            if (adjustments.Count > 1)
                previewBlocker ??= "Multiple accessory Accuracy adjustments require a stacking calculation.";
            bool empty = false;
            try { empty = StockMagazine11124(primary) > 0; }
            catch (Exception e) when (IsMountedProjectionError(e)) { /* No ammunition action authority. */ }
            facts = new(previewBlocker is null ? adjustments.Sum() : null, previewBlocker, empty);
            return true;
        }
        catch (Exception e) when (IsMountedProjectionError(e)) { return false; }
    }

    private static bool IsMountedProjectionError(Exception e) => e is InvalidOperationException or InvalidDataException
        or FormatException or ArgumentException or OverflowException or System.Xml.XmlException;

    private void BindMountedWeaponEquipment(XElement weapon)
    {
        var graph = ReadMountedWeaponEquipment(root, weapon, context);
        checks.AddRange(graph.checks);
        sourceEvidence.AddRange(graph.sourceEvidence);
        foreach (var owner in graph.owners)
        {
            var actual = weapon.DescendantsAndSelf().Single(e => Node(e, "guid") is not null && Id(e, "guid") == owner.Id);
            Need(instances.Add(owner.Id), "duplicate-owner-instance", owner.Path);
            stockDroneEquipment11123.Add(actual);
            stockDroneOwners11124.Add(owner.Id, owner with { Saved = actual });
        }
    }
}
