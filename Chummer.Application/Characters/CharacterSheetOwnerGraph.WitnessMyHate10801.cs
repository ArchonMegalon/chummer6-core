using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private static readonly Guid WitnessMyHate10801 = Guid.Parse("f8af38e2-e79a-44f9-8e72-57aba35b7056");
    private static readonly XElement WitnessBonus10801 = XElement.Parse("<bonus><spelldescriptordamage><descriptor>Direct,NOT(Area)</descriptor><val>2</val></spelldescriptordamage><spelldescriptordrain><descriptor>Direct,NOT(Area)</descriptor><val>2</val></spelldescriptordrain></bonus>");
    private static bool TryWitnessRow10801(Owner owner, XElement node, string suffix, bool enabled, string unique, out XElement? row)
    {
        row = null;
        if (owner.Kind != "Quality" || owner.SourceId != WitnessMyHate10801
            || node.Name.LocalName is not ("spelldescriptordamage" or "spelldescriptordrain")) return false;
        Need(suffix.Length == 0 && unique.Length == 0 && Text(owner.Saved, "qualitysource", "") == "Selected"
            && XNode.DeepEquals(Node(owner.Source, "bonus"), WitnessBonus10801)
            && Node(owner.Source, "firstlevelbonus")?.HasElements != true,
            "witness-descriptor-source-unconsumed", owner.Path);
        row = Improvement(owner, "", enabled, node.Name.LocalName == "spelldescriptordamage" ? "SpellDescriptorDamage" : "SpellDescriptorDrain",
            "Direct,NOT(Area)", 2, 0, 0, 0, 0, false, "", 1, "", "");
        return true;
    }

    internal static void ReviewWitnessEffects10801(XElement root, ICharacterSourceDataContext context,
        List<CharacterLegacyQualityRecovery10790.QualityChange> changes, List<CharacterSheetOwnerSource> receipts, List<Func<bool>> rechecks)
    {
        if (!Flag(root, "created", false) || Text(root, "gameedition", "") != "SR5" || context is not ICharacterSheetOwnerSourceContext sources) return;
        var saved = (Node(root, "qualities")?.Elements("quality") ?? []).Where(q =>
            Text(q, "id", "") == WitnessMyHate10801.ToString("D") || Text(q, "sourceid", "") == WitnessMyHate10801.ToString("D")).ToArray();
        if (saved is not [var quality] || Text(quality, "qualitysource", "") != "Selected"
            || Dec(quality, "bp") != 7 || Text(quality, "source") != "RF" || Text(quality, "qualitytype") != "Positive"
            || new[] { "id", "sourceid" }.Any(f => Node(quality, f) is not null && Id(quality, f) != WitnessMyHate10801)
            || !sources.TryResolveSheetOwnerSource("Quality", WitnessMyHate10801, out var receipt) || receipt is null) return;
        var source = Parse(receipt.SourceXml);
        if (Text(quality, "name") != receipt.Name || Dec(source, "karma") != 7
            || !XNode.DeepEquals(Node(source, "bonus"), WitnessBonus10801)) return;
        var owner = new Owner("Quality", Id(quality, "guid"), WitnessMyHate10801, quality, source, 1, "", true, "qualities");
        var container = Node(root, "improvements");
        if (container is null || container.HasAttributes || container.Elements().Any(e => Text(e, "sourcename", "") == owner.Id.ToString("D"))) return;
        var rows = new List<XElement>();
        foreach (var node in WitnessBonus10801.Elements())
        { if (!TryWitnessRow10801(owner, node, "", true, "", out var row)) return; rows.Add(row!); }
        receipts.Add(receipt);
        rechecks.Add(() => sources.TryResolveSheetOwnerSource("Quality", WitnessMyHate10801, out var final) && final == receipt);
        changes.Add(new("Quality spell effects", owner.Id, WitnessMyHate10801, receipt.Name, receipt.SourceBook, Text(source, "page"),
            "This saved selected quality has no damage or drain effect rows. Its installed definition now supplies both. The historical save does not establish those mechanics.",
            "Choose the installed effects in this separate copy: +2 damage and +2 drain for Direct spells that are not Area spells. "
                + "Keep the existing quality and its recorded 7-point investment, all existing modifiers and the Karma balance. "
                + "This is a current rules choice, not a new quality purchase or proof of historical prerequisites. "
                + "Play casting remains unavailable until a contextual damage/drain consumer supports these modifiers."));
        container.Add(rows);
    }
}
