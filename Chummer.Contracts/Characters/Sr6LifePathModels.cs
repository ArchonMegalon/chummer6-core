using Chummer.Contracts.Workspaces;

namespace Chummer.Contracts.Characters;

/// <summary>Exact admitted SR6 content and frozen amend environment; never an SR5 module identity.</summary>
public sealed record Sr6LifePathContentIdentity(string RulesetId, string CatalogId, string CatalogVersion,
    string SourceId, string SourceVersion, string SourceSha256, string FrozenAmendsDigest);

public sealed record Sr6LifePathSelection(string ChapterId, string OptionId, string OptionVersion);
public sealed record Sr6LifePathStoryFact(string FactId, string Value);
public sealed record Sr6LifePathOption(Sr6LifePathSelection Selection, string Label,
    IReadOnlyList<string> SourceAnchorIds, IReadOnlyList<Sr6LifePathStoryFact> Facts);

/// <summary>Availability is explicit even when the pending workspace can be loaded.</summary>
public sealed record Sr6LifePathState(Sr6CreationFoundationBinding Binding,
    Sr6LifePathContentIdentity? Content, IReadOnlyList<Sr6LifePathOption> Options,
    IReadOnlyList<string> Blockers, string? RequiredContent);

/// <summary>Review of retained story facts only. Does not grant character effects or finalize creation.</summary>
public sealed record Sr6LifePathPreview(Sr6CreationFoundationBinding Binding,
    Sr6LifePathContentIdentity Content, int ChapterIndex, Sr6LifePathOption Option, string PreviewDigest);

public sealed record Sr6LifePathConfirmRequest(Sr6CreationFoundationBinding Binding,
    Sr6LifePathSelection Selection, string PreviewDigest, Guid OperationId, bool ExplicitlyConfirmed);

public sealed record Sr6LifePathReceipt(string Schema, Sr6LifePathConfirmRequest Command,
    Sr6LifePathPreview Preview, long CommittedContentRevision, string ReceiptDigest)
{
    public const string SchemaV1 = "chummer.sr6.life-path-receipt.v1";
}

public sealed record Sr6LifePathCommit(Sr6LifePathReceipt Receipt, bool Replayed);

/// <summary>Character-owned accepted facts, in receipt order. Player prose belongs to the story editor.</summary>
public sealed record Sr6LifePathStoryChapter(int Index, Sr6LifePathSelection Selection, string Label,
    Sr6LifePathContentIdentity Content, IReadOnlyList<string> SourceAnchorIds,
    IReadOnlyList<Sr6LifePathStoryFact> Facts, string ReceiptDigest, long AcceptedRevision);

public sealed record Sr6LifePathStoryProjection(CharacterWorkspaceId WorkspaceId,
    Sr6CreationFoundationBinding Binding, IReadOnlyList<Sr6LifePathStoryChapter> Chapters,
    IReadOnlyList<string> Blockers, string? RequiredContent)
{
    // Kept distinct from admitted module facts, including when the module catalog is unavailable.
    public IReadOnlyList<Sr6LifePathAcceptedPlayerChapter> PlayerChapters { get; init; } = [];
}

public static class Sr6LifePathBlockers
{
    public const string ContentUnavailable = "sr6-life-path-content-unavailable";
    public const string SelectionUnavailable = "sr6-life-path-selection-unavailable";
    public const string HistoryInvalid = "sr6-life-path-history-invalid";
    public const string PlayerStoryInvalid = "sr6-life-path-player-story-invalid";
    public const string HistoryLimit = "sr6-life-path-history-limit";
}
