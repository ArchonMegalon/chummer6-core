using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

// Shared by full compilation and selected reconstruction. Source capture is
// admitted separately; merely holding the draft is never execution evidence.
internal static class CharacterCreationHeritageGraph832
{
    internal static bool HasValidIdentity(string kind, string parentId, string? variantId,
        string parentName, string? variantName)
    {
        if (!CanonicalId(parentId) || string.IsNullOrWhiteSpace(parentName)
            || parentName != parentName.Trim()) return false;
        return kind == CharacterCreationPriorityChildKinds.Metatype
            ? variantId is null && variantName is null
            : kind == CharacterCreationPriorityChildKinds.Metavariant
                && CanonicalId(variantId) && variantId != parentId
                && !string.IsNullOrWhiteSpace(variantName) && variantName == variantName.Trim();
    }

    private static bool CanonicalId(string? value) => Guid.TryParseExact(value, "D", out var id)
        && id != Guid.Empty && value == id.ToString("D");

    internal static void ApplyIdentity(XElement root, CharacterCreationPriorityHeritageSelection heritage,
        bool preserveMissingAliases = false)
    {
        if (!HasValidIdentity(heritage.Kind, heritage.MetatypeSourceId, heritage.MetavariantSourceId,
                heritage.MetatypeName, heritage.MetavariantName))
            throw new InvalidDataException("Invalid selected heritage identity.");
        // A confirmed change owns both saved aliases. Validate the original pair
        // before replacing it; conflicting, duplicate or malformed aliases cannot
        // be repaired into apparently authoritative source evidence.
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string field in new[] { "metatype", "metavariant", "metatypeguid", "metatypeid", "metavariantguid", "metavariantid" })
        {
            var nodes = root.Elements().Where(node => node.Name.LocalName == field).Take(2).ToArray();
            if (nodes.Length > 1 || nodes.Length == 1 && (nodes[0].Name != field
                || nodes[0].HasAttributes || nodes[0].HasElements || nodes[0].Value != nodes[0].Value.Trim()))
                throw new InvalidDataException("Invalid saved heritage identity.");
            fields[field] = nodes.FirstOrDefault()?.Value ?? string.Empty;
        }
        foreach (string prefix in new[] { "metatype", "metavariant" })
        {
            Guid? identity = null;
            foreach (string suffix in new[] { "guid", "id" })
            {
                string value = fields[prefix + suffix];
                if (value.Length == 0) continue;
                if (!Guid.TryParseExact(value, "D", out var parsed) || identity.HasValue && identity != parsed)
                    throw new InvalidDataException("Contradictory saved heritage aliases.");
                identity = parsed;
            }
        }
        CharacterCreationFinalizationProjector.SetDirect(root, "metatype", heritage.MetatypeName);
        CharacterCreationFinalizationProjector.SetDirect(root, "metavariant", heritage.MetavariantName ?? string.Empty);
        foreach (string suffix in new[] { "guid", "id" })
        {
            // Historical V1 graphs predate materializing absent aliases. Existing
            // aliases still undergo all validation above and follow the selection.
            if (!preserveMissingAliases || root.Element("metatype" + suffix) is not null)
                CharacterCreationFinalizationProjector.SetDirect(root, "metatype" + suffix, heritage.MetatypeSourceId);
            if (!preserveMissingAliases || root.Element("metavariant" + suffix) is not null)
                CharacterCreationFinalizationProjector.SetDirect(root, "metavariant" + suffix,
                    heritage.MetavariantSourceId ?? Guid.Empty.ToString("D"));
        }
    }

    internal static void ApplyMovement(XElement root, CharacterCreationPriorityHeritageSelection heritage)
    {
        if (heritage.Movement.IsSpecial) return;
        SetMovementField(root, "movement", string.Empty);
        foreach (var (field, rate) in Rates(heritage.Movement))
            SetMovementField(root, field, Rate(rate));
    }

    internal static CharacterCreationMetatypeMovementProjection? MatchingMovement(
        XElement root, CharacterCreationPriorityHeritageSelection heritage)
    {
        if (heritage.Movement.IsSpecial || root.Elements("movement").ToArray() is not [var movement]
            || movement.HasAttributes || movement.HasElements || movement.Value.Length != 0) return null;
        foreach (var (field, rate) in Rates(heritage.Movement))
            if (root.Elements(field).ToArray() is not [var node]
                || node.HasAttributes || node.HasElements || node.Value != Rate(rate)) return null;
        return heritage.Movement;
    }

    private static IEnumerable<(string Field, CharacterCreationMetatypeMovementRate Rate)> Rates(
        CharacterCreationMetatypeMovementProjection movement)
    {
        yield return ("walk", movement.Walk);
        yield return ("run", movement.Run);
        yield return ("sprint", movement.Sprint);
    }

    private static void SetMovementField(XElement root, string field, string value)
    {
        var nodes = root.Elements(field).Take(2).ToArray();
        if (nodes.Length > 1) throw new InvalidDataException("Duplicate movement field.");
        if (nodes.Length == 1) nodes[0].Value = value;
        else root.Add(new XElement(field, value));
    }

    private static string Rate(CharacterCreationMetatypeMovementRate rate) => string.Join('/',
        rate.Ground.ToString(CultureInfo.InvariantCulture), rate.Swim.ToString(CultureInfo.InvariantCulture),
        rate.Fly.ToString(CultureInfo.InvariantCulture));
}

public sealed partial class CharacterCreationRuleSourceScopeInvocation
{
    // Read-only across the Infrastructure boundary. Only the actual compiler
    // caller can attach a result after comparing the final graph's fields.
    [System.Text.Json.Serialization.JsonIgnore]
    public CharacterCreationMetatypeMovementProjection? CompiledMovement832 { get; internal init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool SourceExecution832 { get; internal init; }
}
