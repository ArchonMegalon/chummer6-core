using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    // Reuse the native owner/source/grade reader and effect compiler without entering
    // the lifestyle owner reader (which itself resolves this pricing authority).
    // This proves only ordinary ware effects, never the rest of the character graph.
    internal static CharacterLifestyleWareCosts? ResolveLifestyleWareCosts10571(
        XElement root, ICharacterSourceDataContext context, out XElement[] consumed)
    {
        consumed = [];
        var checks = new List<Func<bool>>();
        var graph = new CharacterSheetOwnerGraph(root, context, checks, null);
        // Discover declarations from live sources, including missing saved effects.
        // Unrelated owners still belong to the enclosing current admission graph;
        // do not impose this ordinary-cost subset on their other mechanics.
        foreach (var (container, kind, entry) in new[]
            { ("cyberwares", "Cyberware", "cyberware"), ("biowares", "Bioware", "bioware") })
        {
            var selected = new XElement(container);
            var rows = Node(root, container)?.Elements().ToArray() ?? [];
            Need(rows.Length <= 4096, "owner-count", container);
            foreach (var row in rows)
            {
                Need(row.Name == entry && !row.HasAttributes, "owner-shape", container);
                string actualKind = kind == "Cyberware" ? Text(row, "improvementsource", "Cyberware") : kind;
                Need(actualKind == kind || kind == "Cyberware" && actualKind == "Bioware", "ware-source-kind", container);
                var source = graph.ResolveSource(actualKind, Id(row, "sourceid"), row, container);
                if (source.Elements().Where(e => e.Name.LocalName is
                        "bonus" or "wirelessbonus" or "pairbonus" or "wirelesspairbonus" or "firstlevelbonus")
                    .SelectMany(e => e.Descendants()).Any(e => e.Name.LocalName is "lifestylecost" or "basiclifestylecost"))
                    selected.Add(new XElement(row));
            }
            graph.ReadContainer(new XElement("character", selected), container, kind, entry, true, container, 0);
        }
        Need(graph.owners.All(o => o.Kind is "Cyberware" or "Bioware"),
            "lifestyle-nested-ware-unconsumed", "ware");
        foreach (var owner in graph.owners)
        {
            graph.CompileContainer(owner, Node(owner.Source, "bonus"), owner.Enabled, "");
            // Wireless/pair/conditional lifestyle variants are outside this authority.
            Need(!(Node(owner.Source, "wirelessbonus")?.DescendantsAndSelf() ?? [])
                .Any(e => e.Name.LocalName is "lifestylecost" or "basiclifestylecost"),
                "lifestyle-wireless-ware-unconsumed", owner.Path);
            var wireless = Node(owner.Source, "wirelessbonus");
            if (wireless?.HasElements == true)
            {
                Need(wireless.Attribute("mode") is null, "wireless-replacement-unconsumed", owner.Path);
                if (Flag(owner.Saved, "wirelesson", false) && owner.Enabled)
                    graph.CompileContainer(owner, wireless, true, "Wireless");
            }
        }

        var ids = graph.owners.Select(o => o.Id.ToString("D")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var saved = Node(root, "improvements")?.Elements().Where(e =>
            Text(e, "improvementttype", "") is ("LifestyleCost" or "BasicLifestyleCost")
                && Text(e, "improvementsource", "") is ("Cyberware" or "Bioware")
            || ids.Contains(Text(e, "sourcename", ""))).ToArray() ?? [];
        Need(saved.All(e => e.Name == "improvement")
            && saved.Select(Key).Order(StringComparer.Ordinal)
                .SequenceEqual(graph.expected.Select(Key).Order(StringComparer.Ordinal)),
            "owner-effect-graph-mismatch", "ware/improvements");
        var costs = new List<CharacterLifestyleWareCostOccurrence>();
        foreach (var owner in graph.owners)
        {
            int position = 0;
            foreach (var effect in graph.expected.Where(e => Text(e, "sourcename") == owner.Id.ToString("D")))
            {
                int occurrence = position++;
                string type = Text(effect, "improvementttype");
                if (type is not ("LifestyleCost" or "BasicLifestyleCost")) continue;
                Need(type == "LifestyleCost" && Flag(effect, "enabled")
                    && Text(effect, "condition") == "" && Text(effect, "improvedname") == ""
                    && Text(effect, "unique", "") == "" && Text(effect, "target") == ""
                    && !Flag(effect, "addtorating") && Dec(effect, "val") >= -100m,
                    "lifestyle-ware-effect-unconsumed", owner.Path);
                costs.Add(new(owner.Id, owner.SourceId, owner.Kind,
                    CharacterCreationFinalizationDigest.Compute(owner.Source.ToString(SaveOptions.DisableFormatting)),
                    occurrence, Dec(effect, "val")));
            }
        }
        Need(checks.All(check => check()), "source-profile-or-rule-pack-drift", "ware");
        consumed = saved.Where(e => Text(e, "improvementttype") == "LifestyleCost").ToArray();
        if (costs.Count == 0) return null;
        string digest = CharacterCreationFinalizationDigest.Compute(new XElement("lifestyle-ware",
            graph.owners.Select(o => new XElement("owner", new XAttribute("kind", o.Kind),
                new XAttribute("id", o.Id.ToString("D", CultureInfo.InvariantCulture)), o.Source, o.Saved)),
            new XElement("sources", graph.sourceEvidence.Order(StringComparer.Ordinal)
                .Select(d => new XElement("digest", d))),
            new XElement("effects", graph.expected)).ToString(SaveOptions.DisableFormatting));
        return new(digest, costs.ToArray());
    }
}
