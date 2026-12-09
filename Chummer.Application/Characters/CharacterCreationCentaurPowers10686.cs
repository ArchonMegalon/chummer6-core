using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public sealed record CharacterCreationCentaurPowerSource10686(string DeclarationXml,
    CharacterSheetOwnerSource Source, IReadOnlyList<Guid> OrderedCandidateIds);

public static partial class CharacterCreationCentaurNaturalWeapon10680
{
    private static bool TryBuildPowers10686(CharacterCreationCentaurSource10680 centaur, string binding,
        string selection, out IReadOnlyList<string> saved)
    {
        saved = [];
        var declarations = XElement.Parse(centaur.Source.SourceXml).Element("powers")?.Elements().ToArray();
        if (declarations is not { Length: 2 } || centaur.Powers.Count != 2) return false;
        var result = new List<string>();
        for (int index = 0; index < 2; index++)
        {
            var reference = centaur.Powers[index];
            var source = reference.Source;
            var row = XElement.Parse(source.SourceXml);
            var declaration = XElement.Parse(reference.DeclarationXml);
            string name = index == 0 ? "Search" : "Natural Weapon";
            string extra = index == 0 ? "" : selection;
            var allowed = new HashSet<string>("id name category type action range duration bonus source page translate altpage notes altnotes notesColor".Split(' '), StringComparer.Ordinal);
            if (!XNode.DeepEquals(declarations[index], declaration) || declaration.Value != name
                || (declaration.Attribute("select")?.Value ?? "") != extra
                || reference.OrderedCandidateIds.Count == 0 || reference.OrderedCandidateIds[0] != source.SourceId
                || reference.OrderedCandidateIds.Any(id => id == Guid.Empty)
                || reference.OrderedCandidateIds.Distinct().Count() != reference.OrderedCandidateIds.Count
                || source.Kind != "CritterPower" || source.SourceId == Guid.Empty || source.Name != name
                || !SameContext(centaur.Source, source) || row.Name != "power" || row.HasAttributes
                || row.Elements().Any(e => !allowed.Contains(e.Name.LocalName) || e.Name.Namespace != XNamespace.None)
                || row.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
                || row.Elements().Where(e => e.Name != "bonus").Any(e => e.HasAttributes || e.HasElements)
                || !Guid.TryParse(row.Element("id")?.Value, out var id) || id != source.SourceId
                || row.Element("name")?.Value != name || row.Element("source")?.Value != source.SourceBook
                || new[] { "category", "type", "action", "range", "duration", "source", "page" }
                    .Any(field => string.IsNullOrWhiteSpace(row.Element(field)?.Value))
                || row.DescendantNodes().Any(n => n is XProcessingInstruction)) return false;
            var bonus = row.Element("bonus");
            if (index == 0 ? bonus is not null : bonus is null || bonus.HasAttributes
                || bonus.Elements().ToArray() is not [var select] || select.Name != "selecttext"
                || select.HasAttributes || select.HasElements || select.Value.Length != 0
                || bonus.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))) return false;
            Guid owner = CharacterCreationFinalizationProjector.StableGuid($"centaur-power:{binding}:{index}:{source.SourceId:D}");
            // CritterPower.Create/Save: racial powers are rating/grade/points zero,
            // excluded from the power limit. Natural Weapon's selecttext stores the
            // forced description only; the quality owns the single Kick weapon.
            var power = new XElement("critterpower", new XElement("sourceid", id.ToString("D")),
                new XElement("guid", owner.ToString("D")), new XElement("name", name), new XElement("extra", extra),
                new XElement("rating", 0), new XElement("category", row.Element("category")!.Value),
                new XElement("type", row.Element("type")!.Value), new XElement("action", row.Element("action")!.Value),
                new XElement("range", row.Element("range")!.Value), new XElement("duration", row.Element("duration")!.Value),
                new XElement("grade", 0), new XElement("source", source.SourceBook), new XElement("page", row.Element("page")!.Value),
                new XElement("karma", 0), new XElement("points", 0), new XElement("counttowardslimit", "False"),
                bonus is null ? new XElement("bonus") : new XElement(bonus),
                new XElement("notes", row.Element("altnotes")?.Value ?? row.Element("notes")?.Value ?? ""),
                new XElement("notesColor", row.Element("notesColor")?.Value ?? CharacterFreeSpriteConversionRules.DenialDefaultNotesColor), new XElement("sortorder", 0));
            result.Add(power.ToString(SaveOptions.DisableFormatting));
        }
        saved = result.AsReadOnly();
        return true;
    }

    // A receipt is an observation, never permission to write stale or edited
    // rows. Rebuild from this same live source seam and consume only exact output.
    // The caller still composes the remaining racial effects before finalization.
    public static bool TryConsume10686(ICharacterSourceDataContext context, string seed,
        CharacterCreationCentaurNaturalWeaponPlan10680 proposed, Guid metatypeOwner, out XElement? contribution)
    {
        contribution = null;
        try
        {
            if (metatypeOwner == Guid.Empty || !TryBuild(context, seed, out var current) || current is null
                || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(proposed, current)) return false;
            var result = new XElement("centaurcontribution", new XElement("qualities", XElement.Parse(current.QualityXml)),
                new XElement("weapons", XElement.Parse(current.WeaponXml)),
                new XElement("critterpowers", current.PowerXml.Select(XElement.Parse)));
            if (!CharacterSheetOwnerGraph.TryConsumeCentaurPowers10686(result, context, metatypeOwner, out var effects)) return false;
            result.Add(new XElement("improvements", effects));
            contribution = result;
            return true;
        }
        catch (Exception error) when (error is XmlException or InvalidDataException or ArgumentException
            or InvalidOperationException or FormatException or OverflowException or IOException or UnauthorizedAccessException)
        { return false; }
    }
}
