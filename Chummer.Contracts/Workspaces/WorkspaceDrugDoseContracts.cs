using Chummer.Contracts.Characters;

namespace Chummer.Contracts.Workspaces;

// One exact saved custom-drug stack. The owner, revision and stable operation
// identity are supplied by WorkspaceWizardRequest and the workspace capability.
// With explicit table choices, review can return the ordinary apply request.
// It never consumes inventory or returns a commit command itself.
public sealed record WorkspaceDrugDoseInspect(Guid TargetDrugId,
    WorkspaceDrugDoseTime? Time = null, WorkspaceDrugDoseTableRuling? TableRuling = null) : WorkspaceWizardAction;

public sealed record WorkspaceDrugDoseReview(
    CharacterWorkspaceId WorkspaceId,
    string OwnerId,
    long ContentRevision,
    Guid OperationId,
    Guid TargetDrugId,
    decimal StockQuantity,
    string RecipeDigest,
    string CatalogDigest,
    string RulesDigest,
    string SettingsProfileId,
    string RuleStateDigest,
    IReadOnlyList<CharacterCustomDrugSelectedComponent> Components,
    CharacterCustomDrugAggregateEffects RecipeEffects,
    string BlockerCode,
    string BlockerReason)
{
    // Missing choices cannot turn zero recipe modifiers into timing authority.
    public bool CanApply => ApplyRequest is not null;
    public decimal RequestedDoses { get; } = 1m;
    public WorkspaceDrugDosePlan? Plan { get; init; }
    public WorkspaceWizardRequest? ApplyRequest { get; init; }
}
