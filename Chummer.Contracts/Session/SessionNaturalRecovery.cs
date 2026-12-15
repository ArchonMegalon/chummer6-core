using Chummer.Contracts.Characters;

namespace Chummer.Contracts.Session;

public sealed record SessionNaturalRecoveryReview(Sr5RecoveryReview Recovery, string OwnerId, string CharacterId,
    string OverlayId, string OriginDigest, string Cursor, long PlayOrdinal, int EventCount,
    SessionPlayConditionProjection5412 Condition, SessionConditionTransferBinding Canonical, string Digest);
public sealed record SessionNaturalRecoveryIntent(SessionNaturalRecoveryReview Review, Sr5RecoveryCommand Command,
    DateTimeOffset PreparedAtUtc);
public sealed record SessionNaturalRecoveryReceipt(SessionNaturalRecoveryIntent Intent, Sr5RecoveryOperation Operation,
    SessionPlayAuthority ContinuedAuthority, SessionPlayConditionState5412 Condition, string Digest);
public sealed record SessionNaturalRecoveryStored(long Ordinal, SessionNaturalRecoveryIntent Intent,
    SessionNaturalRecoveryReceipt? Unresolved, SessionNaturalRecoveryReceipt? Receipt)
{
    // Absent on older records; never substitutes for a committed recovery receipt.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SessionNaturalRecoveryNoEffect? NoEffect { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsTerminal => Receipt is not null || NoEffect is not null;
}
public sealed record SessionNaturalRecoveryNoEffect(Guid OperationId, string IntentDigest,
    string OriginalRecordDigest, string PlannedRecordDigest, string Digest);
// Replay-only checkpoint. It never replaces the origin, events, or previous result snapshots.
public sealed record SessionNaturalRecoveryCheckpoint(int EventCount, long PlayOrdinal, string Digest,
    SessionPlayConditionState5412 Before, SessionPlayConditionState5412 After);
