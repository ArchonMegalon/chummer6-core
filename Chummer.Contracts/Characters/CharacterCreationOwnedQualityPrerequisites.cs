using System.Xml;
using System.Xml.Linq;

namespace Chummer.Contracts.Characters;

/// <summary>A Core-resolved owned source, bound to the character and prerequisite
/// revision that supplied it. A digest is evidence identity, not write authority.</summary>
public sealed record CharacterCreationOwnedQualityPrerequisite(
    string Kind, string SourceId, string Name, string SourceNodeXml,
    string SourceNodeDigest, string EffectiveSourceDigest,
    string RawCharacterXmlDigest, string PrerequisiteDraftDigest);

/// <summary>The bounded positive purchase gate shared by catalogue, pricing and
/// final graph execution. Unknown facts stay unknown; a witnessed true OR branch
/// proves the disjunction. Unsupported syntax is never an unknown fact.</summary>
public static class CharacterCreationOwnedQualityPrerequisites
{
    public const string Unresolved = "creation-qualities-requirement-projection-pending";

    public static bool TryRead(XElement source, out XElement[] alternatives)
    {
        alternatives = [];
        var gates = source.Elements().Where(node => node.Name.LocalName is "required" or "forbidden").ToArray();
        if (gates.Length != 1 || gates[0].Name != "required"
            || source.Element("category")?.Value != "Positive") return false;
        var required = gates[0];
        var groups = required.Elements().ToArray();
        if (required.HasAttributes || groups.Length != 1 || groups[0].Name != "oneof") return false;
        var oneof = groups[0];
        alternatives = oneof.Elements().Take(65).ToArray();
        return !oneof.HasAttributes && alternatives.Length is > 0 and <= 64
            && required.Nodes().Concat(oneof.Nodes()).All(node => node is XElement or XComment
                || node is XText text && string.IsNullOrWhiteSpace(text.Value))
            && alternatives.All(node => (node.Name == "quality" || node.Name == "power")
                && !node.HasAttributes && !node.HasElements && IsLabel(node.Value));
    }

    public static bool? Evaluate(XElement source, Func<string, string, bool?> owned)
    {
        if (!TryRead(source, out var alternatives)) return null;
        bool unknown = false;
        foreach (var node in alternatives)
        {
            bool? value = owned(node.Name.LocalName, node.Value);
            if (value == true) return true;
            unknown |= value is null;
        }
        return unknown ? null : false;
    }

    public static bool Matches(string reference, string id, string name) => reference == name
        || Guid.TryParse(reference, out var requested) && Guid.TryParseExact(id, "D", out var actual) && requested == actual;

    public static bool IsSatisfied(string sourceXml, CharacterCreationOwnedQualityPrerequisite? witness)
    {
        if (!TryParse(sourceXml, out var source)) return false;
        if (!source!.Elements().Any(node => node.Name.LocalName is "required" or "forbidden")) return witness is null;
        return IsValid(witness) && Evaluate(source, (kind, reference) => kind == witness!.Kind
            && Matches(reference, witness.SourceId, witness.Name) ? true : null) == true;
    }

    public static bool IsValid(CharacterCreationOwnedQualityPrerequisite? witness)
    {
        if (witness is null || witness.Kind is not ("quality" or "power")
            || !Guid.TryParseExact(witness.SourceId, "D", out var id) || id == Guid.Empty
            || witness.SourceId != id.ToString("D") || !IsLabel(witness.Name)
            || !CharacterCreationQualitiesRules.IsCanonicalDigest(witness.EffectiveSourceDigest)
            || !CharacterCreationQualitiesRules.IsCanonicalDigest(witness.RawCharacterXmlDigest)
            || !CharacterCreationQualitiesRules.IsCanonicalDigest(witness.PrerequisiteDraftDigest)
            || !TryParse(witness.SourceNodeXml, out var source) || source!.Name != witness.Kind
            || !Scalar(source, "id", witness.SourceId) || !Scalar(source, "name", witness.Name)
            || witness.SourceNodeDigest != CharacterCreationQualitiesRules.ComputeSourceNodeDigest(witness.SourceNodeXml)) return false;
        return true;
    }

    public static bool MatchesBinding(CharacterCreationOwnedQualityPrerequisite? witness, CharacterCreationQualitiesBinding binding)
        => witness is null || witness.RawCharacterXmlDigest == binding.RawCharacterXmlDigest
            && witness.PrerequisiteDraftDigest == binding.PrerequisiteDraftDigest;

    public static bool IsSatisfiedByGraph(string sourceXml, XElement root)
    {
        if (!TryParse(sourceXml, out var source)) return false;
        if (!source!.Elements().Any(node => node.Name.LocalName is "required" or "forbidden")) return true;
        return Evaluate(source, (kind, reference) => root.Elements(kind == "quality" ? "qualities" : "powers")
            .SelectMany(container => container.Elements(kind)).Any(row =>
                row.Elements("sourceid").Count() == 1 && row.Elements("name").Count() == 1
                && Guid.TryParseExact(row.Element("sourceid")!.Value, "D", out var id) && id != Guid.Empty
                && Matches(reference, row.Element("sourceid")!.Value, row.Element("name")!.Value))) == true;
    }

    private static bool Scalar(XElement source, string name, string expected) => source.Elements(name).Count() == 1
        && source.Element(name) is { HasAttributes: false, HasElements: false } node && node.Value == expected;
    private static bool IsLabel(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 512
        && value == value.Trim() && !value.Any(char.IsControl);
    private static bool TryParse(string xml, out XElement? source)
    {
        source = null;
        if (xml is not { Length: > 0 and <= CharacterCreationQualitiesRules.MaximumSourceNodeLength }) return false;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
            { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = CharacterCreationQualitiesRules.MaximumSourceNodeLength });
            source = XElement.Load(reader);
            return !source.HasAttributes && source.DescendantsAndSelf().All(node => node.Name.Namespace == XNamespace.None);
        }
        catch (XmlException) { return false; }
    }
}
