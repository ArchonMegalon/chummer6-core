using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore : IWorkspaceCurrentWeaponsStoreCapability
{
    public CommandResult<CharacterWeaponsSection> GetCurrentDisplayWeapons(
        IOwnerContextAccessor owners, OwnerContextStamp owner, IOwnerContextLease lease,
        CharacterWorkspaceId id, IRulesetWorkspaceCodecResolver unboundCodecs,
        CancellationToken cancellationToken = default)
    {
        var projection = new DisplayRead(DisplayPart.Weapons);
        var read = ReadCurrentDisplay(owners, owner, lease, id, unboundCodecs, projection, cancellationToken);
        return read.Success && projection.Weapons is { } weapons
            ? new(true, weapons, null, WorkspaceOperationOutcome.Success)
            : new(false, null, read.Error, read.Outcome);
    }
}
