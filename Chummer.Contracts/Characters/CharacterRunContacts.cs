using Chummer.Contracts.Workspaces;

namespace Chummer.Contracts.Characters;

/// <summary>Preparation intent for the same logical RewardId consumed by After Run.
/// No contact ratings, favors, tests, expenses or NPC decisions are changed.</summary>
public sealed record CharacterRunContactPlan(Guid RewardId, IReadOnlyList<Guid> ContactIds);
public sealed record CharacterRunContactOption(Guid ContactId, string Name, string Role, bool Available = true);
public sealed record CharacterRunContactsSnapshot(CharacterWorkspaceId WorkspaceId, long ContentRevision,
    CharacterRunContactPlan? Plan, bool Completed, IReadOnlyList<CharacterRunContactOption> Contacts,
    int OmittedContactCount);
public sealed record CharacterRunContactsReview(CharacterRunContactsSnapshot Before,
    CharacterRunContactPlan After, IReadOnlyList<CharacterRunContactOption> Selected,
    IReadOnlyList<CharacterRunContactOption> Removed);
public sealed record CharacterRunContactsReadResult(WorkspaceWizardOutcome Outcome,
    CharacterRunContactsSnapshot? Snapshot = null, string? Error = null);
