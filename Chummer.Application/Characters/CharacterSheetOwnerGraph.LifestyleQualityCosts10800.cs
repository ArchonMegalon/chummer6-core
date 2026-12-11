using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    internal static CharacterLifestyleRetainedQualityCosts? ResolveLifestyleQualityCosts10800(
        XElement root, ICharacterSourceDataContext context, out XElement[] consumed)
    {
        consumed = [];
        Need(Text(root, "gameedition") == "SR5" && Flag(root, "created"), "retained-quality-edition-or-phase", "qualities");
        var checks = new List<Func<bool>>();
        var graph = new CharacterSheetOwnerGraph(root, context, checks, null);
        Need(graph.sources is not null, "retained-quality-source-context", "qualities");
        var rows = Node(root, "qualities")?.Elements().ToArray() ?? [];
        Need(rows.Length <= 4096 && rows.All(q => q.Name == "quality" && !q.HasAttributes), "owner-shape", "qualities");
        var ids = rows.Select(q => Id(q, "guid")).ToArray();
        Need(ids.Distinct().Count() == ids.Length, "duplicate-owner-instance", "qualities");
        var selected = new XElement("qualities");
        bool HasCost(XElement row) => row.Descendants().Any(e => e.Name.LocalName is "lifestylecost" or "basiclifestylecost");
        foreach (var row in rows)
        {
            // Resolve even when the saved bonus is missing: deleting both cached
            // copies must not hide a real enabled source cost.
            Guid sourceId = graph.ReadSavedSourceIdentity10790("Quality", row, "qualities");
            var source = graph.ResolveSource("Quality", sourceId, row, "qualities");
            if (!HasCost(row) && !HasCost(source)) continue;
            Need(Text(row, "qualitysource") == "Selected" && Flag(source, "implemented", true),
                "retained-quality-origin", "qualities");
            graph.ValidateRetainedQualityRequirements10800(source, rows);
            selected.Add(new XElement(row));
        }
        graph.ReadContainer(new XElement("character", selected), "qualities", "Quality", "quality", true, "qualities", 0);
        Need(graph.owners.All(o => o.Kind == "Quality"), "retained-quality-nested-owner", "qualities");
        var first = new HashSet<Guid>();
        foreach (var owner in graph.owners)
        {
            graph.CompileContainer(owner, Node(owner.Source, "bonus"), true, "");
            if (first.Add(owner.SourceId)) graph.CompileContainer(owner, Node(owner.Source, "firstlevelbonus"), true, "");
            foreach (string field in new[] { "wirelessbonus", "pairbonus", "wirelesspairbonus" })
                Need(Node(owner.Source, field)?.HasElements != true, "retained-quality-conditional-effect", owner.Path);
        }
        var owners = graph.owners.Select(o => o.Id).ToHashSet();
        var saved = (Node(root, "improvements")?.Elements() ?? []).Where(e =>
            Text(e, "improvementsource", "") == "Quality" && Text(e, "improvementttype", "") is ("LifestyleCost" or "BasicLifestyleCost")
            || Guid.TryParse(Text(e, "sourcename", ""), out var id) && owners.Contains(id)).ToArray();
        Need(saved.All(e => e.Name == "improvement") && saved.Select(Key).Order(StringComparer.Ordinal)
            .SequenceEqual(graph.expected.Select(Key).Order(StringComparer.Ordinal)), "owner-effect-graph-mismatch", "qualities/improvements");
        var costs = new List<CharacterLifestyleRetainedQualityCostOccurrence>();
        foreach (var owner in graph.owners)
        {
            int position = 0;
            foreach (var effect in graph.expected.Where(e => Text(e, "sourcename") == owner.Id.ToString("D")))
            {
                int occurrence = position++;
                string type = Text(effect, "improvementttype");
                if (type is not ("LifestyleCost" or "BasicLifestyleCost")) continue;
                Need(Flag(effect, "enabled") && Text(effect, "condition") == "" && Text(effect, "improvedname") == ""
                    && Text(effect, "unique", "") == "" && Text(effect, "target") == ""
                    && !Flag(effect, "addtorating") && Dec(effect, "val") >= -100m,
                    "retained-quality-cost-unconsumed", owner.Path);
                costs.Add(new(owner.Id, owner.SourceId,
                    CharacterCreationFinalizationDigest.Compute(owner.Source.ToString(SaveOptions.DisableFormatting)), occurrence, Dec(effect, "val"),
                    type == "LifestyleCost" ? CharacterCreationLifestyleCostEffectType.LifestyleCost : CharacterCreationLifestyleCostEffectType.BasicLifestyleCost));
            }
        }
        Need(checks.All(check => check()), "source-profile-or-rule-pack-drift", "qualities");
        consumed = saved.Where(e => Text(e, "improvementttype") is "LifestyleCost" or "BasicLifestyleCost").ToArray();
        if (costs.Count == 0) return null;
        string digest = CharacterCreationFinalizationDigest.Compute(new XElement("retained-quality-costs",
            graph.owners.Select(o => new XElement("owner", new XAttribute("id", o.Id), o.Source, o.Saved)),
            new XElement("sources", graph.sourceEvidence.Order(StringComparer.Ordinal).Select(d => new XElement("digest", d))),
            new XElement("effects", graph.expected)).ToString(SaveOptions.DisableFormatting));
        return new(digest, costs.ToArray());
    }

    private void ValidateRetainedQualityRequirements10800(XElement source, XElement[] saved)
    {
        // Consume supported retained compatibility predicates against authenticated
        // identities. This does not grant a purchase or relax Creation's grammar.
        var identities = saved.Select(q => ReadSavedSourceIdentity10790("Quality", q, "qualities")).ToHashSet();
        foreach (string field in new[] { "required", "forbidden" })
        {
            var gate = Node(source, field);
            if (gate is null) continue;
            Need(!gate.HasAttributes && gate.Elements().Any()
                && gate.Nodes().All(n => n is XElement || n is XText t && string.IsNullOrWhiteSpace(t.Value)),
                "retained-quality-requirement-shape", field);
            var values = gate.Elements().Select(e => Evaluate(e, 0)).ToArray();
            Need(field == "required" ? values.All(v => v) : !values.Any(v => v), "retained-quality-requirement-not-met", field);
        }
        bool Evaluate(XElement node, int depth)
        {
            Need(depth < 16 && !node.HasAttributes && node.Name.Namespace == XNamespace.None,
                "retained-quality-requirement-shape", node.Name.LocalName);
            if (node.Name == "oneof" || node.Name == "allof")
            {
                Need(node.Elements().Any() && node.Nodes().All(n => n is XElement || n is XText t && string.IsNullOrWhiteSpace(t.Value)),
                    "retained-quality-requirement-shape", node.Name.LocalName);
                var values = node.Elements().Select(e => Evaluate(e, depth + 1)).ToArray();
                return node.Name == "oneof" ? values.Any(v => v) : values.All(v => v);
            }
            Need(node.Name == "quality" && !node.HasElements && node.Value.Length > 0 && node.Value == node.Value.Trim(),
                "retained-quality-requirement-unconsumed", node.Name.LocalName);
            Need(sources!.TryResolveSheetNamedSource("Quality", node.Value, out var receipt) && receipt is not null,
                "retained-quality-requirement-source", node.Value);
            var bound = receipt!;
            checks.Add(() => sources.TryResolveSheetNamedSource("Quality", node.Value, out var final) && final == bound);
            sourceEvidence.Add(CharacterCreationFinalizationDigest.Compute(bound));
            return identities.Contains(bound.SourceId);
        }
    }
}
