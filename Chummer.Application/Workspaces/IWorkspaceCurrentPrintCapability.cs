using Chummer.Application.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Workspaces;

// Closed print preparation. The existing owner lease and the exact revision remain
// live through projection and the store's final retained-source/document fences.
public interface IWorkspaceCurrentPrintCapability
{
    bool SupportsCurrentPrint { get; }
    CommandResult<WorkspacePrintReceipt> PrintCurrent(
        IOwnerContextAccessor owners, OwnerContextStamp expectedOwner, IOwnerContextLease ownerLease,
        CharacterWorkspaceId id, long expectedContentRevision, CancellationToken cancellationToken = default);
}

public interface IWorkspaceCurrentPrintStoreCapability
{
    CommandResult<WorkspacePrintReceipt> PrintCurrent(
        IOwnerContextAccessor owners, OwnerContextStamp expectedOwner, IOwnerContextLease ownerLease,
        CharacterWorkspaceId id, long expectedContentRevision, IRulesetWorkspaceCodecResolver unboundCodecs,
        CancellationToken cancellationToken = default);
}
