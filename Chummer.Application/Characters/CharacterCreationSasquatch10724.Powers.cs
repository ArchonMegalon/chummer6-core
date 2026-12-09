using System.Xml.Linq;
using Chummer.Contracts.Characters;
namespace Chummer.Application.Characters;
public static partial class CharacterCreationSasquatch10724
{
    private static bool TryBuildPowers(CharacterCreationSasquatchSource10724 species, string binding,
        string selection, out IReadOnlyList<string> saved)
    {
        saved = [];
        var declarations = XElement.Parse(species.Source.SourceXml).Element("powers")?.Elements().ToArray();
        if (declarations is not { Length: 3 } || species.Powers.Count != 3) return false;
        var result = new List<string>();
        for (int index = 0; index < 3; index++)
        {
            var reference = species.Powers[index];
            var source = reference.Source;
            var row = XElement.Parse(source.SourceXml);
            var declaration = XElement.Parse(reference.DeclarationXml);
            string name = index switch { 0 => "Dual Natured", 1 => "Mimicry", _ => "Natural Weapon" };
            string extra = index < 2 ? "" : selection;
            var allowed = new HashSet<string>("id name category type action range duration bonus source page translate altpage notes altnotes notesColor".Split(' '), StringComparer.Ordinal);
            if (!XNode.DeepEquals(declarations[index], declaration) || declaration.Value != name
                || (declaration.Attribute("select")?.Value ?? "") != extra
                || reference.OrderedCandidateIds.Count == 0 || reference.OrderedCandidateIds[0] != source.SourceId
                || reference.OrderedCandidateIds.Any(id => id == Guid.Empty)
                || reference.OrderedCandidateIds.Distinct().Count() != reference.OrderedCandidateIds.Count
                || source.Kind != "CritterPower" || source.SourceId == Guid.Empty || source.Name != name
                || !SameContext(species.Source, source) || row.Name != "power" || row.HasAttributes
                || row.Elements().Any(e => !allowed.Contains(e.Name.LocalName) || e.Name.Namespace != XNamespace.None)
                || row.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
                || row.Elements().Where(e => e.Name != "bonus").Any(e => e.HasAttributes || e.HasElements)
                || !Guid.TryParse(row.Element("id")?.Value, out var id) || id != source.SourceId
                || row.Element("name")?.Value != name || row.Element("source")?.Value != source.SourceBook
                || new[] { "category", "type", "action", "range", "duration", "source", "page" }
                    .Any(field => string.IsNullOrWhiteSpace(row.Element(field)?.Value))
                || row.DescendantNodes().Any(n => n is XProcessingInstruction)) return false;
            var bonus = row.Element("bonus");
            var expectedBonus = index switch
            {
                0 => new XElement("bonus", new XElement("unlockskills", new XAttribute("name", "Assensing"), "Name"),
                    new XElement("unlockskills", new XAttribute("name", "Astral Combat"), "Name")),
                1 => null,
                _ => new XElement("bonus", new XElement("selecttext"))
            };
            if (!XNode.DeepEquals(bonus, expectedBonus)) return false;
            Guid owner = CharacterCreationFinalizationProjector.StableGuid($"species-power:{binding}:{index}:{source.SourceId:D}");
            // CritterPower.Create/Save: racial powers are rating/grade/points zero,
            // excluded from the power limit. Natural Weapon's selecttext stores the
            // forced description only; the metatype owns the single Claws weapon.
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

}
