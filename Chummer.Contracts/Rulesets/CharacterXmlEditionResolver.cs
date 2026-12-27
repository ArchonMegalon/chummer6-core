using System.Xml;
using System.Xml.Linq;

namespace Chummer.Contracts.Rulesets;

/// <summary>Resolves native character edition fields without guessing an edition.</summary>
public sealed class CharacterXmlEditionResolver
{
    private readonly HashSet<string> _fields = new(StringComparer.Ordinal);

    public string? RulesetId { get; private set; }

    public void Add(string fieldName, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string? edition = value.Trim().ToUpperInvariant() switch
        {
            "SR4" or "SR4A" or "SHADOWRUN 4" or "SHADOWRUN 4A" or "SHADOWRUN 4TH EDITION"
                or "SHADOWRUN FOURTH EDITION" => RulesetDefaults.Sr4,
            "5" or "SR5" or "SHADOWRUN 5" or "SHADOWRUN 5TH EDITION" => RulesetDefaults.Sr5,
            "SR6" or "SHADOWRUN 6" or "SHADOWRUN 6TH EDITION" => RulesetDefaults.Sr6,
            _ => null
        };

        if (fieldName is not ("edition" or "gameedition") || !_fields.Add(fieldName)
            || edition is null || (RulesetId is not null && RulesetId != edition))
        {
            throw new XmlException("Character edition fields are invalid or ambiguous.");
        }

        RulesetId = edition;
    }

    public static string? Resolve(XElement character, bool allowEmptyEdition = false)
    {
        ArgumentNullException.ThrowIfNull(character);
        if (character.Name != "character")
        {
            throw new XmlException("Expected a native character element.");
        }

        XElement[] fields = character.Elements()
            .Where(field => field.Name == "edition" || field.Name == "gameedition")
            .ToArray();
        // Historical section projections accept one empty field as unspecified.
        // Import detection remains strict, including empty or conflicting fields.
        if (allowEmptyEdition && fields.Length == 1 && !fields[0].HasElements
            && string.IsNullOrWhiteSpace(fields[0].Value))
        {
            return null;
        }

        CharacterXmlEditionResolver resolver = new();
        foreach (XElement field in fields)
        {
            if (field.HasElements)
            {
                throw new XmlException("Character edition fields must contain text only.");
            }

            resolver.Add(field.Name.LocalName, field.Value);
        }

        return resolver.RulesetId;
    }
}
