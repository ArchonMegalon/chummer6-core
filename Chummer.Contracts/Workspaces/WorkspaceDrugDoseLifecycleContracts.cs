using System.Text.Json.Serialization;

namespace Chummer.Contracts.Workspaces;

// Game time is explicit campaign time, never elapsed wall-clock time. A clock
// identity cannot be exchanged for another campaign's clock during a lifecycle.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceDrugDoseTime(string ClockId, long Seconds);
public sealed record WorkspaceDrugDoseApply(Guid TargetDrugId, string PlanDigest,
    WorkspaceDrugDoseTime Time) : WorkspaceWizardAction;
public sealed record WorkspaceDrugDoseAdvanceTime(WorkspaceDrugDoseTime ExpectedTime,
    WorkspaceDrugDoseTime Time) : WorkspaceWizardAction;

// This is an input to the Core lifecycle primitive, NOT a workspace command or
// evidence that a drug is supported. A rule owner must resolve ALL pharmacology
// before admitting it. This increment supports one nonoverlapping timed plan,
// with no unresolved crash/addiction/other aftermath. No stock/custom profile
// currently supplies that authority. Digests bind facts; they do not grant it.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceDrugDosePlan(Guid TargetDrugId, decimal Doses,
    string SourceAuthorityDigest, string RuleProfileId, string Delivery,
    WorkspaceDrugDoseTime ConsumedAt, long StartsAtSeconds, long ExpiresAtSeconds,
    IReadOnlyList<WorkspaceDrugDoseContribution> Contributions,
    WorkspaceDrugDoseAftermath Aftermath);

public enum WorkspaceDrugDoseAftermath { Unresolved = 0, ResolvedNone = 1 }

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
    WorkspaceDrugDosePhase Phase, IReadOnlyList<WorkspaceDrugDoseContribution> Contributions);
