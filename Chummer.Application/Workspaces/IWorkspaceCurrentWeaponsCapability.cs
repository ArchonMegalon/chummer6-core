using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Workspaces;

/// <summary>Closed display-only weapons read under the caller's existing owner lease.</summary>
public interface IWorkspaceCurrentWeaponsCapability
{
    CommandResult<CharacterWeaponsSection> GetCurrentDisplayWeapons(
        IOwnerContextAccessor owners, OwnerContextStamp owner, IOwnerContextLease lease,
        CharacterWorkspaceId id, CancellationToken cancellationToken = default);
}

public interface IWorkspaceCurrentWeaponsStoreCapability
{
    CommandResult<CharacterWeaponsSection> GetCurrentDisplayWeapons(
        IOwnerContextAccessor owners, OwnerContextStamp owner, IOwnerContextLease lease,
        CharacterWorkspaceId id, IRulesetWorkspaceCodecResolver unboundCodecs,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Optional weapons projection within an existing bounded display observation.
/// Every read still admits the live owner, record and sources; no mutation authority.
/// </summary>
public interface IWorkspaceCurrentWeaponsObservation
{
    bool SupportsWeapons { get; }
    CommandResult<CharacterWeaponsSection> GetWeapons(
        IOwnerContextLease lease, CancellationToken cancellationToken = default);
}
