using System.Text.Json.Serialization;
using Chummer.Contracts.Workspaces;

namespace Chummer.Contracts.Characters;

// Damage on the physical monitor and damage in overflow are separate counters.
// The first session must be started explicitly before Edge can be edited.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Sr6PlayState(int Physical, int Stun, int Overflow, int? AvailableEdge);

public enum Sr6PlayAction { StartSession = 1, RecordCondition = 2, RecordEdge = 3 }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Sr6PlayReview(
    string Schema, string OwnerId, CharacterWorkspaceId WorkspaceId, string IncarnationId,
    long WorkspaceRevision, long SavedRevision, string SourceDigest, string RuleDigest,
    Sr6PlayState Before, int PhysicalCapacity, int StunCapacity, int OverflowCapacity,
    int StartingEdge, int EdgeCapacity, IReadOnlyList<string> SourceAnchorIds, string BindingDigest);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Sr6PlayCommand(Sr6PlayReview Review, Sr6PlayAction Action, Sr6PlayState After,
    Guid OperationId, bool ExplicitlyConfirmed);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Sr6PlayReceipt(Sr6PlayCommand Command, long CommittedRevision, string ReceiptDigest);

public enum Sr6PlayOutcome
{
    Available, Applied, Replayed, Blocked, Conflict, IdempotencyConflict, Missing, Unavailable, Corrupt, NotFound
}

public sealed record Sr6PlayResult(Sr6PlayOutcome Outcome, Sr6PlayReview? Review = null,
    Sr6PlayReceipt? Receipt = null, string? Error = null);

public static class Sr6PlaySchemas
{
    public const string ReviewV1 = "chummer.core.sr6-play-review/v1";
}
