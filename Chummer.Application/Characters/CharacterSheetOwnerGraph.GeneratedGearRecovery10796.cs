using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    // An explicit stock-copy choice for one proven historical shape. Ordinary
    // reads still reject disagreement; this never edits the original workspace.
    internal static void ReviewGeneratedGear10796(XElement root, ICharacterSourceDataContext context,
        List<CharacterLegacyQualityRecovery10790.QualityChange> changes,
        List<CharacterSheetOwnerSource> receipts, List<Func<bool>> rechecks)
    {
        var parentId = Guid.Parse("b1f2dcee-7304-4e5e-b022-f3393009a78c");
        var childId = Guid.Parse("5d69d002-c33d-4d0f-9c4d-d78db4d78e5d");
        var candidates = root.Descendants("gear").Where(g => Text(g, "name", "") == "Commlink Functionality").ToArray();
        if (candidates.Length == 0) return;
        var ids = root.Descendants("guid").Select(n => Guid.Parse(n.Value)).ToArray();
        Need(ids.All(id => id != Guid.Empty) && ids.Distinct().Count() == ids.Length,
            "duplicate-owner-instance", "generated-gear-review");
        var graph = new CharacterSheetOwnerGraph(root, context, rechecks, null);
        foreach (var saved in candidates)
        {
            const string path = "generated-gear-review/Commlink Functionality";
            Need(graph.ReadSavedSourceIdentity10790("Gear", saved, path) == parentId,
                "generated-gear-review-parent-identity", path);
            var source = graph.ResolveSource("Gear", parentId, saved, path);
            Need(Text(source, "name") == "Commlink Functionality" && Text(source, "source") == "SR5",
                "generated-gear-review-parent-source", path);
            var owner = new Owner("Gear", Id(saved, "guid"), parentId, saved, source,
                Int(saved, "rating", 0), Text(saved, "extra", ""), Flag(saved, "equipped", true), path);
            Need(graph.sources!.TryResolveSheetOwnerSource("Gear", parentId, out var parentReceipt)
                && parentReceipt is not null && XNode.DeepEquals(Parse(parentReceipt.SourceXml), source),
                "generated-gear-review-parent-drift", path);
            receipts.Add(parentReceipt!);
            var instructions = Node(source, "gears");
            Need(instructions is not null, "generated-gear-review-instruction-missing", path);
            var selected = instructions!.Elements().Where(i => Text(i, "name", "") == "Earbuds").ToArray();
            Need(selected is [_], "generated-gear-review-instruction-ambiguous", path);
            var instruction = selected[0];
            Need(Text(instruction, "rating") == "1" && Text(instruction, "maxrating") == "1"
                && Text(instruction, "capacity") == "[0]" && Text(instruction, "category") == "Audio Devices",
                "generated-gear-review-instruction-unconsumed", path);
            var children = Node(saved, "children");
            Need(children is not null && !children.HasAttributes && children.Elements().All(e => e.Name == "gear"),
                "generated-gear-review-children-unconsumed", path);
            var matches = children!.Elements().Where(c => graph.ReadSavedSourceIdentity10790("Gear", c, path) == childId).ToArray();
            Need(matches is [_], "generated-gear-review-child-ambiguous", path);
            var child = matches[0];
            var childSource = graph.ResolveSource("Gear", childId, child, path + "/Earbuds");
            Need(Text(child, "name") == "Earbuds" && Text(childSource, "name") == "Earbuds"
                && Text(childSource, "source") == "SR5" && Text(childSource, "category") == "Audio Devices"
                && Text(child, "category") == Text(instruction, "category")
                && Text(child, "capacity") == Text(instruction, "capacity"),
                "generated-gear-review-child-source", path);
            foreach (var row in instructions.Elements())
            {
                string name = Text(row, "name");
                Need(graph.sources.TryResolveSheetNamedSource("Gear", name, out var named) && named is not null
                    && graph.sources.TryResolveSheetOwnerSource("Gear", named.SourceId, out var keyed) && keyed == named
                    && new[] { named.CatalogDigest, named.CustomDataDigest, named.ProfileDigest, named.PolicyDigest }
                        .All(CharacterCreationFinalizationDigest.IsCanonical), "generated-gear-review-source-unavailable", path);
                if (name == "Earbuds") Need(named!.SourceId == childId && XNode.DeepEquals(Parse(named.SourceXml), childSource),
                    "generated-gear-review-child-identity", path);
                receipts.Add(named!);
                var bound = named!;
                rechecks.Add(() => graph.sources.TryResolveSheetNamedSource("Gear", name, out var final) && final == bound
                    && graph.sources.TryResolveSheetOwnerSource("Gear", bound.SourceId, out var finalId) && finalId == bound);
            }
            string rating = Text(child, "rating"), maximum = Text(child, "maxrating");
            if (rating == Text(instruction, "rating") && maximum == Text(instruction, "maxrating"))
            {
                graph.ValidateGearChildren3474(owner);
                continue;
            }
            Need(rating == "0" && maximum == "0", "generated-gear-review-history-unconsumed", path);
            // Values are taken from the enabled parent's identity-proven usegear row.
            Node(child, "rating")!.Value = Text(instruction, "rating");
            Node(child, "maxrating")!.Value = Text(instruction, "maxrating");
            graph.ValidateGearChildren3474(owner);
            changes.Add(new("Gear", Id(child, "guid"), childId, "Earbuds (Commlink Functionality)",
                Text(childSource, "source"), Text(childSource, "page", ""),
                "Saved generated Earbuds: rating 0; maximum rating 0; capacity [0]. This historical setting differs from the enabled parent instruction.",
                $"Stock-copy option: use the enabled Commlink Functionality instruction: rating {Text(instruction, "rating")}; maximum rating {Text(instruction, "maxrating")}; capacity {Text(instruction, "capacity")}. "
                + "Earbuds and parent source identities were verified against the enabled rules. This changes rating-based behavior. "
                + "Choose this only if you want the installed stock instruction. To retain 0/0, cancel and keep the original or obtain supported campaign rules. "
                + "Only these two saved values change in a separate local copy; IDs, Karma and other gear remain intact. Before Run may still be blocked by another rule."));
        }
    }
}
