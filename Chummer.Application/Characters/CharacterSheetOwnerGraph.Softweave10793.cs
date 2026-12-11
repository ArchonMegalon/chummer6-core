using System.Globalization;
using System.Xml.Linq;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private static readonly Guid SoftweaveId10793 = Guid.Parse("cf8accf5-4117-4419-ab73-957489038ab9");
    private const string StockSoftweaveExpression10793 = "[-(Capacity * 0.5 + 0.5*(Capacity mod 2))]";
    private const string LegacySoftweaveExpression10793 = "[-(Capacity * 0.5 + 0.5*number((Capacity mod 2) = 1))]";

    // A bounded current-source consumer, not a name-based grant or an interpretation
    // of the old SoftWeave flag. The ordinary saved bonus comparison remains strict.
    private static bool IsStockSoftweave10793(Owner owner) => owner.SourceId == SoftweaveId10793
        && owner.Source.Name == "mod" && Text(owner.Source, "name") == "YNT Softweave Armor"
        && Text(owner.Saved, "name") == "YNT Softweave Armor"
        && Text(owner.Source, "source") == "RG" && Text(owner.Source, "category") == "General"
        && Text(owner.Source, "armor") == "0" && Int(owner.Source, "maxrating") == 1 && owner.Rating == 0
        && Text(owner.Source, "armorcapacity") == StockSoftweaveExpression10793
        && Text(owner.Source, "cost") == "Armor Cost" && Text(owner.Source, "avail") == "+4";

    private static (int Base, int Added, int Total) StockSoftweaveCapacity10793(Owner parent)
    {
        // Armor.CalculatedCapacity subtracts each negative modification from the
        // source base capacity. Restrict this branch to literal integer capacity,
        // no nested gear, no parent bonuses and the one admitted capacity modifier.
        string capacity = Text(parent.Source, "armorcapacity");
        Need(capacity == Text(parent.Saved, "armorcapacity")
            && int.TryParse(capacity, NumberStyles.None, CultureInfo.InvariantCulture, out _),
            "softweave-parent-capacity-unconsumed", parent.Path);
        int value = int.Parse(capacity, CultureInfo.InvariantCulture);
        Need(value is >= 0 and <= 1000000, "softweave-parent-capacity-unconsumed", parent.Path);
        foreach (string field in new[] { "gears", "bonus", "wirelessbonus" })
            Need(Empty3474(parent.Source, field) && Empty3474(parent.Saved, field),
                "softweave-parent-mechanic-unconsumed", parent.Path + "/" + field);
        int added = (value + 1) / 2;
        return (value, added, value + added);
    }

    internal static void ReviewStockSoftweave10793(XElement root, ICharacterSourceDataContext context,
        List<CharacterLegacyQualityRecovery10790.QualityChange> changes,
        List<CharacterSheetOwnerSource> receipts, List<Func<bool>> rechecks)
    {
        var candidates = (Node(root, "armors")?.Elements("armor") ?? [])
            .SelectMany(armor => Node(armor, "armormods")?.Elements("armormod") ?? [])
            .Where(mod => Text(mod, "name") == "YNT Softweave Armor").ToArray();
        if (candidates.Length == 0) return;
        Need(candidates.Length == 1, "softweave-review-ambiguous", "armors");
        var saved = candidates[0];
        if (Empty3474(saved, "bonus") && Text(saved, "armorcapacity") == StockSoftweaveExpression10793) return;
        Need(XNode.DeepEquals(Node(saved, "bonus"), Parse("<bonus><softweave /></bonus>"))
            && Text(saved, "armorcapacity") == LegacySoftweaveExpression10793,
            "softweave-legacy-shape-unconsumed", "armors");
        var ids = root.Descendants("guid").Select(node => Guid.Parse(node.Value)).ToArray();
        Need(ids.All(id => id != Guid.Empty) && ids.Distinct().Count() == ids.Length,
            "duplicate-owner-instance", "armors");

        var graph = new CharacterSheetOwnerGraph(root, context, rechecks, null);
        var parentSaved = saved.Parent!.Parent!;
        Guid parentId = Id(parentSaved, "sourceid");
        var parent = new Owner("Armor", Id(parentSaved, "guid"), parentId, parentSaved,
            graph.ResolveSource("Armor", parentId, parentSaved, "softweave/parent"), Int(parentSaved, "rating", 0),
            Text(parentSaved, "extra", ""), Flag(parentSaved, "equipped", true), "softweave/parent");
        Guid sourceId = graph.ReadSavedSourceIdentity10790("ArmorMod", saved, "softweave/mod");
        var owner = new Owner("ArmorMod", Id(saved, "guid"), sourceId, saved,
            graph.ResolveSource("ArmorMod", sourceId, saved, "softweave/mod"), Int(saved, "rating", 0),
            Text(saved, "extra", ""), parent.Enabled && Flag(saved, "equipped", true), "softweave/mod");
        Need(IsStockSoftweave10793(owner), "softweave-stock-source-unavailable", owner.Path);
        var capacity = StockSoftweaveCapacity10793(parent);

        var improvements = Node(root, "improvements");
        Need(improvements is not null && !improvements.HasAttributes, "improvement-node", "improvements");
        var linked = improvements!.Elements().Where(row => Text(row, "sourcename", "")
            .StartsWith(owner.Id.ToString("D"), StringComparison.OrdinalIgnoreCase)).ToArray();
        var legacy = Improvement(owner, "", owner.Enabled, "SoftWeave", "", 0, 0, 0, 0, 0, false, "", 1, "softweave", "");
        Need(linked.Length == 1 && linked[0].Name == "improvement"
            && linked[0].Elements().GroupBy(e => e.Name).All(g => g.Count() == 1)
            && linked[0].Nodes().All(n => n is XElement || n is XText t && string.IsNullOrWhiteSpace(t.Value))
            && Key(linked[0]) == Key(legacy) && Text(linked[0], "notes", "") == ""
            && Text(linked[0], "notesColor", "") == "" && Int(linked[0], "order", 0) == 0,
            "softweave-linked-effect-unconsumed", owner.Path);
        string previous = "Legacy SoftWeave flag with one linked " + (owner.Enabled ? "enabled" : "disabled")
            + " ArmorMod/SoftWeave improvement. Its legacy behavior is not proven equivalent to the installed rules.\n"
            + "Saved capacity: " + LegacySoftweaveExpression10793 + ". For this armor: base "
            + capacity.Base.ToString(CultureInfo.InvariantCulture) + ", added " + capacity.Added.ToString(CultureInfo.InvariantCulture)
            + ", total " + capacity.Total.ToString(CultureInfo.InvariantCulture) + ".\n"
            + Node(saved, "bonus") + "\nLinked effect to remove only with approval:\n" + linked[0];

        // This tree is a private review candidate. No original/workspace write is
        // available here. Stock has no bonus, so recomputation must yield no rows.
        Node(saved, "bonus")!.RemoveNodes();
        Node(saved, "armorcapacity")!.Value = StockSoftweaveExpression10793;
        graph.ReadContainer(root, "armors", "Armor", "armor", true, "armors", 0);
        foreach (var admitted in graph.owners)
        {
            Need(graph.sources!.TryResolveSheetOwnerSource(admitted.Kind, admitted.SourceId, out var receipt)
                && receipt is not null && XNode.DeepEquals(Parse(receipt.SourceXml), admitted.Source),
                "softweave-review-source-drift", admitted.Path);
            receipts.Add(receipt!);
        }
        graph.CompileContainer(owner, Node(owner.Source, "bonus"), owner.Enabled, "");
        Need(graph.expected.Count == 0, "softweave-stock-effect-unconsumed", owner.Path);
        linked[0].Remove();
        string canonical = "Use the enabled installed YNT Softweave Armor definition. Armor rating change: 0. "
            + "No bonus and zero linked improvements; remove the legacy SoftWeave flag and its linked row.\n"
            + "Replace capacity with " + StockSoftweaveExpression10793 + ". Recomputed from the enabled parent source: "
            + capacity.Base.ToString(CultureInfo.InvariantCulture) + " + " + capacity.Added.ToString(CultureInfo.InvariantCulture)
            + " = " + capacity.Total.ToString(CultureInfo.InvariantCulture) + ". No capacity is lost for this armor.\n"
            + "Only approve if you choose these stock rules. To retain a campaign-specific effect, keep the original, "
            + "have the campaign author supply an authorized supported rules file, and use Import portable runner (.chummer-runner) "
            + "to review the character and frozen rules. A bare legacy effect is not campaign authority.\n"
            + "This creates a separate local copy. It preserves Karma, source IDs, instance IDs and other items; "
            + "it does not promise a working Before Run catalog if another mechanic is blocked.";
        changes.Add(new("ArmorMod", owner.Id, owner.SourceId, Text(owner.Source, "name"), Text(owner.Source, "source"),
            Text(owner.Source, "page", ""), previous, canonical));
    }
}
