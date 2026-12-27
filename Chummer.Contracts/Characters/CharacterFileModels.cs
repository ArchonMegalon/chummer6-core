namespace Chummer.Contracts.Characters;

public sealed record CharacterFileSummary(
    string Name,
    string Alias,
    string Metatype,
    string BuildMethod,
    string CreatedVersion,
    string AppVersion,
    decimal Karma,
    decimal Nuyen,
    bool Created);

public sealed record CharacterValidationIssue(
    string Severity,
    string Code,
    string Message,
    string Path);

public sealed record CharacterValidationResult(
    bool IsValid,
    IReadOnlyList<CharacterValidationIssue> Issues);

public sealed record CharacterMetadataUpdate(
    string? Name,
    string? Alias,
    string? Notes)
{
    public string? GameNotes { get; init; }

    public string? GroupNotes { get; init; }
}

public enum CharacterDocumentFormat
{
    Chum5Xml = 0
}

public sealed record CharacterDocument(
    string Content,
    CharacterDocumentFormat Format = CharacterDocumentFormat.Chum5Xml)
{
    // Read-only edition context from the containing workspace. This is not a
    // character field or mutation authority and must not enter portable archives.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ProjectionRulesetId { get; init; }
}

[Obsolete("Use CharacterDocument instead.")]
public sealed record CharacterXmlDocument(
    string Xml)
{
    public CharacterDocument ToCharacterDocument()
    {
        return new CharacterDocument(Xml, CharacterDocumentFormat.Chum5Xml);
    }
}
