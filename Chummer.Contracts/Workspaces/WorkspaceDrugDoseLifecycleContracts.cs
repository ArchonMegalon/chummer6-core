using System.Text.Json.Serialization;

namespace Chummer.Contracts.Workspaces;

// Game time is explicit campaign time, never elapsed wall-clock time. A clock
// identity cannot be exchanged for another campaign's clock during a lifecycle.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceDrugDoseTime(string ClockId, long Seconds);
public sealed record WorkspaceDrugDoseApply(Guid TargetDrugId, string PlanDigest,
    WorkspaceDrugDoseTime Time) : WorkspaceWizardAction
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkspaceDrugDoseTableRuling? TableRuling { get; init; }
}
public sealed record WorkspaceDrugDoseAdvanceTime(WorkspaceDrugDoseTime ExpectedTime,
    WorkspaceDrugDoseTime Time) : WorkspaceWizardAction;

// This is an input to the Core lifecycle primitive, NOT a workspace command or
// evidence that a drug is supported. The owner must resolve a complete plan or
// explicitly retain a confirmed campaign ruling and its outstanding obligations.
// PendingTableResolution is not ResolvedNone: expiry cannot discharge aftermath,
// and further doses remain blocked. Digests bind facts; they do not grant them.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceDrugDosePlan(Guid TargetDrugId, decimal Doses,
    string SourceAuthorityDigest, string RuleProfileId, string Delivery,
    WorkspaceDrugDoseTime ConsumedAt, long StartsAtSeconds, long ExpiresAtSeconds,
    IReadOnlyList<WorkspaceDrugDoseContribution> Contributions,
    WorkspaceDrugDoseAftermath Aftermath)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkspaceDrugDoseTableEvidence? TableEvidence { get; init; }
}

public enum WorkspaceDrugDoseAftermath { Unresolved = 0, ResolvedNone = 1, PendingTableResolution = 2 }

// An explicit campaign ruling, never an assertion of a published duration or
// delivery rule. The caller cannot supply effects, stacking or a zero-crash policy.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceDrugDoseTableRuling(long DurationSeconds, string Delivery,
    string RulingReference, bool Confirmed, bool AcknowledgePendingAftermath);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceDrugDoseTableEvidence(WorkspaceDrugDoseTableRuling Ruling,
    string RecipeDigest, string CatalogDigest, string RulesDigest, string RuleStateDigest,
    int AddictionRating, int AddictionThreshold, int AdditionalCrashDamage,
    IReadOnlyList<string> SourceReferences, IReadOnlyList<string> OutstandingObligations);

// Contributions are a lifecycle projection for the eventual conditional-effect
// owner. They do not modify base attributes, dice pools, improvements or PDFs.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceDrugDoseContribution(string Target, decimal Delta);
public enum WorkspaceDrugDosePhase { Pending, Active, Expired }
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceDrugDoseInstance(Guid ApplicationId,
    WorkspaceDrugDosePlan Plan, string PlanDigest, decimal QuantityBefore,
    decimal QuantityAfter, string TargetBeforeDigest, string TargetAfterDigest,
    string ApplicationReceiptDigest);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceDrugDoseClockChange(Guid OperationId,
    WorkspaceDrugDoseTime? Before, WorkspaceDrugDoseTime After, string ReceiptDigest);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceDrugDoseLifecycleState(int Version, string OwnerId,
    CharacterWorkspaceId WorkspaceId, WorkspaceDrugDoseTime Time,
    IReadOnlyList<WorkspaceDrugDoseInstance> Instances,
    IReadOnlyList<WorkspaceDrugDoseClockChange> ClockChanges, string Digest);
public sealed record WorkspaceDrugDoseProjection(Guid ApplicationId,
    WorkspaceDrugDosePhase Phase, IReadOnlyList<WorkspaceDrugDoseContribution> Contributions)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkspaceDrugDoseTableEvidence? TableEvidence { get; init; }
}
