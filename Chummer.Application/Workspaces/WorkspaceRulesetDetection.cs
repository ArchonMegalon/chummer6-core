using System.Text.Json;
using System.Xml;
using Chummer.Contracts.Rulesets;

namespace Chummer.Application.Workspaces;

public static class WorkspaceRulesetDetection
{
    private const long MaximumXmlCharacters = 64 * 1024 * 1024;

    public static string? Detect(string? payloadKind, string? payload)
    {
        string? normalizedPayloadKind = RulesetDefaults.NormalizeOptional(payloadKind);
        if (normalizedPayloadKind is not null)
        {
            if (MatchesRulesetPayloadKind(normalizedPayloadKind, RulesetDefaults.Sr4))
            {
                return RulesetDefaults.Sr4;
            }

            if (MatchesRulesetPayloadKind(normalizedPayloadKind, RulesetDefaults.Sr5))
            {
                return RulesetDefaults.Sr5;
            }

            if (MatchesRulesetPayloadKind(normalizedPayloadKind, RulesetDefaults.Sr6))
            {
                return RulesetDefaults.Sr6;
            }
        }

        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        if (TryDetectJsonRulesetId(payload, out string? jsonRulesetId))
        {
            return jsonRulesetId;
        }

        if (TryDetectHeroLabOnlineRulesetId(payload, out string? heroLabRulesetId))
        {
            return heroLabRulesetId;
        }

        try
        {
            return ReadXmlMetadata(payload, MaximumXmlCharacters, readLabels: false).RulesetId;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    // Roster callers need both identity and labels from the same bounded read.
    // A missing edition permits explicit metadata; an invalid or ambiguous one does not.
    public static (string? RulesetId, string Name, string Alias) ReadCharacterXmlMetadata(
        string xml, long maximumCharacters)
        => ReadXmlMetadata(xml, maximumCharacters, readLabels: true);

    // Native imports and exported envelopes may carry an older character without an edition field.
    // An ambiguous or invalid field must never fall back to the selected ruleset.
    internal static string? ReadCharacterXmlEdition(string xml)
        => ReadXmlMetadata(xml, MaximumXmlCharacters, readLabels: false, requireCharacter: true).RulesetId;

    private static (string? RulesetId, string Name, string Alias) ReadXmlMetadata(
        string xml, long maximumCharacters, bool readLabels, bool requireCharacter = false)
    {
        if (maximumCharacters <= 0) throw new ArgumentOutOfRangeException(nameof(maximumCharacters));
        if (string.IsNullOrWhiteSpace(xml)) throw new XmlException();
        using var text = new StringReader(xml.TrimStart('\uFEFF'));
        using var reader = XmlReader.Create(text, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = maximumCharacters,
            IgnoreComments = true, IgnoreProcessingInstructions = true
        });
        reader.MoveToContent();
        bool isCharacter = reader.Name == "character";
        // General detection also accepts a standalone edition leaf.
        if (reader.NamespaceURI.Length != 0
            || (!isCharacter && (readLabels || requireCharacter || reader.Name is not ("edition" or "gameedition"))))
            throw new XmlException();

        string? name = null, alias = null;
        CharacterXmlEditionResolver editionResolver = new();
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.NamespaceURI.Length == 0
                && reader.Depth == (isCharacter ? 1 : 0))
            {
                if (reader.Name is "edition" or "gameedition")
                {
                    // This rejects nested elements instead of flattening their text.
                    editionResolver.Add(reader.Name, reader.ReadElementContentAsString());
                    continue;
                }

                if (readLabels && reader.Name is "name" or "alias")
                {
                    bool isName = reader.Name == "name";
                    if ((isName ? name : alias) is not null) throw new XmlException();
                    string label = reader.ReadElementContentAsString();
                    if (label.Length > 1024) throw new XmlException();
                    if (isName) name = label; else alias = label;
                    continue;
                }
            }
            reader.Read();
        }

        // Consume the entire document before accepting any edition or labels.
        return (editionResolver.RulesetId, name ?? string.Empty, alias ?? string.Empty);
    }

    private static bool MatchesRulesetPayloadKind(string payloadKind, string rulesetId)
    {
        return string.Equals(payloadKind, rulesetId, StringComparison.Ordinal)
            || payloadKind.StartsWith($"{rulesetId}/", StringComparison.Ordinal);
    }

    private static bool TryDetectJsonRulesetId(string payload, out string? rulesetId)
    {
        rulesetId = null;
        ReadOnlySpan<char> trimmed = payload.AsSpan().TrimStart();
        if (trimmed.IsEmpty || (trimmed[0] != '{' && trimmed[0] != '['))
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            return TryFindRulesetId(document.RootElement, out rulesetId);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryDetectHeroLabOnlineRulesetId(string payload, out string? rulesetId)
    {
        rulesetId = null;
        ReadOnlySpan<char> trimmed = payload.AsSpan().TrimStart();
        if (trimmed.IsEmpty || (trimmed[0] != '{' && trimmed[0] != '['))
        {
            return false;
        }

        try
        {
            rulesetId = HeroLabShadowrunImporter.DetectRulesetFromOnlineJson(payload);
            return rulesetId is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryFindRulesetId(JsonElement element, out string? rulesetId)
    {
        rulesetId = null;

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if ((property.NameEquals("rulesetId") || property.NameEquals("RulesetId"))
                        && property.Value.ValueKind == JsonValueKind.String)
                    {
                        string? normalized = RulesetDefaults.NormalizeOptional(property.Value.GetString());
                        if (normalized is not null)
                        {
                            rulesetId = normalized;
                            return true;
                        }
                    }

                    if (TryFindRulesetId(property.Value, out rulesetId))
                    {
                        return true;
                    }
                }

                return false;

            case JsonValueKind.Array:
                foreach (JsonElement child in element.EnumerateArray())
                {
                    if (TryFindRulesetId(child, out rulesetId))
                    {
                        return true;
                    }
                }

                return false;

            default:
                return false;
        }
    }
}
