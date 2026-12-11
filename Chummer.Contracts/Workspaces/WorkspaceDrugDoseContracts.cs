using Chummer.Contracts.Characters;

namespace Chummer.Contracts.Workspaces;

// One exact saved custom-drug stack. The owner, revision and stable operation
// identity are supplied by WorkspaceWizardRequest and the workspace capability.
// This first increment exposes recipe evidence only; it cannot issue a command.
public sealed record WorkspaceDrugDoseInspect(Guid TargetDrugId) : WorkspaceWizardAction;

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
    // Recipe arithmetic is not an active-state authority. In particular zero
    // Speed/Duration modifiers do not mean instant onset or unlimited duration.
    public bool CanApply { get; }
    public decimal RequestedDoses { get; } = 1m;
}
