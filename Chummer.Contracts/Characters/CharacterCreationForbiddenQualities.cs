using System.Xml;
using System.Xml.Linq;

namespace Chummer.Contracts.Characters;

/// <summary>
/// A bounded selection gate: a single forbidden/oneof of quality identities.
/// Structural admission is not absence evidence. Pricing must check the complete
/// selection and grants; finalization must check the complete saved graph again.
/// </summary>
public static class CharacterCreationForbiddenQualities
{
    public static bool TryRead(XElement source, out string[] references)
    {
        references = [];
        var gates = source.Elements().Where(node => node.Name.LocalName is "required" or "forbidden").ToArray();
        if (source.Name != "quality" || source.HasAttributes
            || source.Descendants().Any(node => node.Name.Namespace != XNamespace.None)
            || source.Elements("category").ToArray() is not [{ HasAttributes: false, HasElements: false } category]
            || category.Value is not ("Positive" or "Negative")
            || gates is not [var gate] || gate.Name != "forbidden" || gate.HasAttributes
            || gate.Elements().ToArray() is not [var group] || group.Name != "oneof" || group.HasAttributes
            || gate.Nodes().Concat(group.Nodes()).Any(node => node is not (XElement or XComment)
                && !(node is XText text && string.IsNullOrWhiteSpace(text.Value)))) return false;
        var leaves = group.Elements().Take(65).ToArray();
        if (leaves.Length is 0 or > 64 || leaves.Any(node => node.Name != "quality"
            || node.HasAttributes || node.HasElements || !Label(node.Value))) return false;
        references = leaves.Select(node => node.Value).ToArray();
        return true;
    }

    public static bool IsSupported(string sourceXml)
        => Parse(sourceXml) is { } source && TryRead(source, out _);

    // Used only by serializers and selection evaluators that separately enforce
    // Allows/AllowsGraph. A positive owned prerequisite keeps its existing proof.
    public static bool CanProject(string sourceXml, CharacterCreationOwnedQualityPrerequisite? witness)
        => CharacterCreationOwnedQualityPrerequisites.IsSatisfied(sourceXml, witness)
            || witness is null && IsSupported(sourceXml);

    public static bool Allows(string sourceXml, IReadOnlyList<(Guid SourceId, string Name)> completeIdentities)
    {
        if (Parse(sourceXml) is not { } source) return false;
        if (!source.Elements().Any(node => node.Name.LocalName == "forbidden")) return true;
        if (!TryRead(source, out var references) || completeIdentities.Count > 65_536
            || completeIdentities.Any(row => row.SourceId == Guid.Empty || !Label(row.Name))) return false;
        return !references.Any(reference => completeIdentities.Any(row =>
            CharacterCreationOwnedQualityPrerequisites.Matches(reference, row.SourceId.ToString("D"), row.Name)));
    }

    public static bool AllowsGraph(string sourceXml, XElement character)
    {
        if (character.Elements("qualities").ToArray() is not [var container] || container.HasAttributes
            || container.Elements().Any(row => row.Name != "quality")
            || container.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value))) return false;
        var identities = new List<(Guid SourceId, string Name)>();
        foreach (var row in container.Elements())
        {
            if (identities.Count == 65_536 || row.HasAttributes
                || row.Elements("sourceid").ToArray() is not [{ HasAttributes: false, HasElements: false } id]
                || row.Elements("name").ToArray() is not [{ HasAttributes: false, HasElements: false } name]
                || !Guid.TryParseExact(id.Value, "D", out var sourceId) || sourceId == Guid.Empty
                || !Label(name.Value)) return false;
            identities.Add((sourceId, name.Value));
        }
        return Allows(sourceXml, identities);
    }

    private static bool Label(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 512
        && value == value.Trim() && !value.Any(char.IsControl);

    private static XElement? Parse(string xml)
    {
        if (xml is not { Length: > 0 and <= CharacterCreationQualitiesRules.MaximumSourceNodeLength }) return null;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = CharacterCreationQualitiesRules.MaximumSourceNodeLength
            });
            return XElement.Load(reader);
        }
        catch (XmlException) { return null; }
    }
}
