using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private static bool TryBlanketSkillCost10801(Owner owner, XElement node, string suffix, bool enabled,
        string unique, out XElement? row)
    {
        row = null;
        string type = node.Name.LocalName switch {
            "activeskillkarmacost" => "ActiveSkillKarmaCost",
            "knowledgeskillkarmacost" => "KnowledgeSkillKarmaCost",
            "knowledgeskillkarmacostmin" => "KnowledgeSkillKarmaCostMinimum", _ => "" };
        if (owner.Kind != "Quality" || type.Length == 0 || Node(node, "name")?.Value != "") return false;
        Need(!node.HasAttributes && node.Elements().All(e => e.Name.LocalName is "name" or "val" or "min" or "max" or "condition"
            && !e.HasAttributes && !e.HasElements) && node.Nodes().All(n => n is XElement || n is XText t && string.IsNullOrWhiteSpace(t.Value)),
            "blanket-skill-cost-shape", owner.Path);
        Need(decimal.TryParse(Text(node, "val"), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var amount), "blanket-skill-cost-value", owner.Path);
        int min = Int(node, "min", 0), max = Int(node, "max", 0);
        Need(min >= 0 && max >= 0 && (max == 0 || max >= min)
            && (type != "KnowledgeSkillKarmaCostMinimum" || amount >= 0), "blanket-skill-cost-bounds", owner.Path);
        Need(CharacterCreationKnowledgeCategoryRules.TryLowerNativeCondition(Text(node, "condition", ""), out var condition),
            "blanket-skill-cost-condition", owner.Path);
        row = Improvement(owner, suffix, enabled, type, "", amount, 0, min, max, 0, false, condition, 1, unique, "");
        return true;
    }

    internal static void ReviewMissingSkillCostMinimum10801(XElement root, ICharacterSourceDataContext context,
        List<CharacterLegacyQualityRecovery10790.QualityChange> changes, List<CharacterSheetOwnerSource> receipts, List<Func<bool>> rechecks)
    {
        if (!Flag(root, "created", false) || Text(root, "gameedition", "") != "SR5"
            || context is not ICharacterSheetOwnerSourceContext sources) return;
        foreach (var saved in Node(root, "qualities")?.Elements("quality") ?? [])
        {
            if (Text(saved, "qualitysource", "") != "Selected") continue;
            Guid sourceId = Id(saved, Node(saved, "sourceid") is null ? "id" : "sourceid");
            if (Node(saved, "id") is not null && Id(saved, "id") != sourceId) continue;
            if (!sources.TryResolveSheetOwnerSource("Quality", sourceId, out var receipt) || receipt is null) continue;
            var source = Parse(receipt.SourceXml);
            if (sourceId != Guid.Parse("624fa943-c0a1-44ee-8cd8-3aef4bea3f4b")
                || Text(source, "name") != "Jack of All Trades Master of None"
                || Text(saved, "name") != receipt.Name || Text(saved, "source") != receipt.SourceBook) continue;
            var bonus = Node(source, "bonus");
            if (bonus is null || bonus.HasAttributes || Node(source, "firstlevelbonus")?.HasElements == true) continue;
            var owner = new Owner("Quality", Id(saved, "guid"), sourceId, saved, source, 1, "", true, "qualities");
            var expectedRows = new List<XElement>(); bool supported = true;
            foreach (var node in bonus.Elements())
            {
                if (!TryBlanketSkillCost10801(owner, node, "", true, "", out var row)) { supported = false; break; }
                expectedRows.Add(row!);
            }
            var minima = expectedRows.Where(e => Text(e, "improvementttype") == "KnowledgeSkillKarmaCostMinimum").ToArray();
            if (!supported || minima is not [var minimum]) continue;
            var container = Node(root, "improvements");
            if (container is null || container.HasAttributes) continue;
            var rows = container.Elements().Where(e => Text(e, "sourcename", "") == owner.Id.ToString("D")).ToArray();
            // Only the one missing source-derived minimum can be proposed. Removed,
            // extra, disabled or altered existing modifiers are never regenerated.
            if (!rows.Select(Key).Order(StringComparer.Ordinal).SequenceEqual(expectedRows.Where(e => e != minimum).Select(Key).Order(StringComparer.Ordinal))) continue;
            receipts.Add(receipt);
            rechecks.Add(() => sources.TryResolveSheetOwnerSource("Quality", sourceId, out var final) && final == receipt);
            changes.Add(new("Quality skill-cost effect", owner.Id, sourceId, receipt.Name, receipt.SourceBook, Text(source, "page", ""),
                "The selected installed quality includes a minimum knowledge-skill Karma cost, but this legacy save has no corresponding effect row. All existing skill-cost modifier rows match and are retained.",
                "Add the missing installed minimum effect: value " + Text(minimum, "val") + ", ranks " + Text(minimum, "min") + " through " + Text(minimum, "max")
                    + ", condition " + Text(minimum, "condition") + ". This changes the separately reviewed copy's pricing effect only. No skill, spell, Karma balance or existing modifier is changed."));
            container.Add(minimum);
        }
    }
}
