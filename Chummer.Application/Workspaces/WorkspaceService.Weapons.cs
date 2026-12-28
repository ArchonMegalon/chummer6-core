using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Workspaces;

public sealed partial class WorkspaceService : IWorkspaceCurrentWeaponsCapability
{
    public CommandResult<CharacterWeaponsSection> GetCurrentDisplayWeapons(
        IOwnerContextAccessor owners, OwnerContextStamp owner, IOwnerContextLease lease,
        CharacterWorkspaceId id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _workspaceStore is IWorkspaceCurrentWeaponsStoreCapability current
            ? NormalizeCurrentDisplayResult(current.GetCurrentDisplayWeapons(
                owners, owner, lease, id, _workspaceCodecResolver, cancellationToken))
            : CurrentDisplayUnavailable<CharacterWeaponsSection>(RecoveryPhase.DisplayWeaponsCapability);
    }
}
