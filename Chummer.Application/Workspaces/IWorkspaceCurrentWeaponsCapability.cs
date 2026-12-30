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

/// <summary>
/// Optional snapshot and weapons projection from one admitted display observation.
/// Every read still admits the live owner, record and sources; no mutation authority.
/// </summary>
public interface IWorkspaceCurrentWeaponsSnapshotObservation
{
    CommandResult<WorkspaceWeaponsSnapshot> GetWeaponsSnapshot(
        IOwnerContextLease lease, CancellationToken cancellationToken = default);
}

public sealed record WorkspaceWeaponsSnapshot(WorkspaceDocumentSnapshot Snapshot, CharacterWeaponsSection Weapons);

/// <summary>
/// Optional scope covering one synchronous Play opening and its first explicit equipment read.
/// The callback runs under the caller's original lease. A later snapshot needs a fresh lease.
/// No equipment is loaded by the opening itself.
/// </summary>
public interface IWorkspacePlayEquipmentObservation : IWorkspaceCurrentWeaponsSnapshotObservation
{
    bool ObservePlayOpening(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected, IOwnerContextLease lease,
        CharacterWorkspaceId id, Func<bool> project, CancellationToken cancellationToken);

    // Only a successful Play equipment read can offer this optional calculation.
    // The caller must dispose it when the screen changes or the preview is abandoned.
    CommandResult<WorkspaceWeaponsSnapshot> GetWeaponsForPreview(IOwnerContextLease lease,
        out WorkspaceAmmunitionPreviewRead? next, CancellationToken cancellationToken = default)
    {
        next = null;
        return GetWeaponsSnapshot(lease, cancellationToken);
    }
}

/// <summary>One detached calculation for a read-only ammunition preview. No lease or action authority.</summary>
public abstract class WorkspaceAmmunitionPreviewRead : IDisposable
{
    internal WorkspaceAmmunitionPreviewRead() { }

    /// <summary>Consume the original equipment offer for this display instead of a single read.</summary>
    public virtual WorkspaceAmmunitionPreviewDisplay OpenDisplay() =>
        throw new InvalidOperationException("A fresh Play equipment observation is required.");

    public abstract void Dispose();
}

/// <summary>Owned by one unchanged Play equipment frame. Dispose on refresh or departure.</summary>
public abstract class WorkspaceAmmunitionPreviewDisplay : IDisposable
{
    internal WorkspaceAmmunitionPreviewDisplay() { }

    /// <summary>One read per explicit request. No lease, write permission or saved result is reused.</summary>
    public abstract WorkspaceAmmunitionPreviewRead BeginRead();
    public abstract void Dispose();
}
