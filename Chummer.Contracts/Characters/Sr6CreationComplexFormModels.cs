using System.Text.Json.Serialization;

namespace Chummer.Contracts.Characters;

/// <summary>Source-owned, expanded variant identity; Subject is only used for a named
/// weapon/drone model. This is a draft selection, not an active Matrix effect.</summary>
public sealed record Sr6CreationComplexFormChoice(string CatalogId, string? Subject = null);
public sealed record Sr6CreationComplexFormSelection(IReadOnlyList<Sr6CreationComplexFormChoice> Choices);
public sealed record Sr6CreationComplexFormOption(string Id, string SourceName, string SourceAnchorId,
    string? SubjectKind = null)
{
    // Live completion guidance, never part of the historical catalog authority.
    // No complex-form runtime profile is admitted yet, including Editor. This
    // deliberately also fails closed for unknown or deserialized option identities.
    // Draft selection, editing and removal remain available under their own rules.
    [JsonIgnore]
    public bool RuntimeStatsAvailable { get; } = false;

    [JsonIgnore]
    public string? CompletionBlocker => RuntimeStatsAvailable ? null : Sr6CreationComplexFormBlockers.RuntimeStats;
}
public sealed record Sr6CreationComplexFormValue(Sr6CreationComplexFormChoice Choice, string SourceName,
    string SourceAnchorId, bool SubjectNeedsGmReview);
public sealed record Sr6CreationComplexFormPreview(IReadOnlyList<Sr6CreationComplexFormValue> Forms,
    int Limit, int SlotsRemaining, int FreeSlotsUsed, int CharacterPointCost,
    string AuthorityDigest, IReadOnlyList<string> SourceAnchorIds);

public static class Sr6CreationComplexFormBlockers
{
    public const string RuntimeStats = "complex-form-runtime-stats";
    public const string InvalidSelection = "sr6-creation-complex-form-invalid-selection";
    public const string TalentRequired = "sr6-creation-complex-form-talent-required";
    public const string CatalogUnavailable = "sr6-creation-complex-form-catalog-unavailable";
    public const string LimitExceeded = "sr6-creation-complex-form-limit-exceeded";
}
