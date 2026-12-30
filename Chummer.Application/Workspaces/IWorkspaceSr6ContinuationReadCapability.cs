using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Workspaces;

/// <summary>
/// Ordinary finalized SR6 admission, independent of private SR5 source support.
/// Implementations must validate the current document, owner and complete history
/// under the store lease. An edition candidate alone never grants admission.
/// </summary>
public interface IWorkspaceSr6ContinuationReadCapability : IWorkspaceContinuationReadCapability
{
    bool SupportsSr6ContinuationRead => false;

    CommandResult<WorkspaceContinuationSnapshot> ReadSr6Continuation(OwnerScope owner, CharacterWorkspaceId id) =>
        new(false, null, "Ordinary SR6 continuation reads are unavailable.", WorkspaceOperationOutcome.Unavailable);

    /// <summary>Recapture the same fully validated SR6 state with its current
    /// local incarnation and slot. Never fall back to another edition or lane.</summary>
    CommandResult<WorkspaceContinuationRestoreTarget> ReadSr6ContinuationStorageTarget(
        OwnerScope owner, CharacterWorkspaceId id) =>
        new(false, null, "Ordinary SR6 storage identity is unavailable.", WorkspaceOperationOutcome.Unavailable);
}
