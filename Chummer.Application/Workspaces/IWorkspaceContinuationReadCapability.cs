using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Workspaces;

/// <summary>
/// Explicit complete-state read admission. Implementations must capture the
/// document, revisions, auxiliary state and delegated ledger under one store lease.
/// A public workspace snapshot alone cannot satisfy this capability.
/// </summary>
public interface IWorkspaceContinuationReadCapability
{
    bool SupportsWorkspaceContinuationRead => false;

    /// <summary>Read the actual local incarnation and slot with the admitted complete
    /// snapshot identity under one store lease. This is neither portable ancestry
    /// nor mutation authority; unsupported stores must refuse it.</summary>
    CommandResult<WorkspaceContinuationRestoreTarget> ReadContinuationStorageTarget(
        OwnerScope owner, CharacterWorkspaceId id) =>
        new(false, null, "Workspace continuation storage identity is unavailable.",
            WorkspaceOperationOutcome.Unavailable);

    /// <summary>Prove only the exact, store-local transition that retained
    /// rules for this saved snapshot. Never authorizes a write or replay.</summary>
    bool IsLocalCaptureSuccessor(OwnerScope owner, WorkspaceContinuationRestoreTarget predecessor,
        WorkspaceContinuationRestoreTarget current) => false;

    CommandResult<WorkspaceContinuationSnapshot> ReadContinuation(CharacterWorkspaceId id) =>
        new(false, null, "Complete workspace continuation reads are unavailable.",
            WorkspaceOperationOutcome.Unavailable);

    CommandResult<WorkspaceContinuationSnapshot> ReadContinuation(OwnerScope owner, CharacterWorkspaceId id) =>
        new(false, null, "Owner-scoped workspace continuation reads are unavailable.",
            WorkspaceOperationOutcome.Unavailable);
}
