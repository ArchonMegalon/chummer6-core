using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

/// <summary>Every purchase/read, including local and historical recovery, requires a fresh issuing owner lease.</summary>
public sealed class WorkspaceCharacterCareerGearPurchaseService(IWorkspaceStore store,
    ICharacterSourceDataResolver sources, IOwnerContextAccessor owners) : ICharacterCareerGearPurchaseService
{
    private readonly IOwnerContextLease? _callerLease;

    private WorkspaceCharacterCareerGearPurchaseService(IWorkspaceStore store,
        ICharacterSourceDataResolver sources, IOwnerContextAccessor owners, IOwnerContextLease callerLease)
        : this(store, sources, owners) => _callerLease = callerLease;

    /// <summary>Runs a synchronous group of shop and journal operations under the current owner lease.</summary>
    public T RunWithOwnerLease<T>(IOwnerContextLeaseAccessor expectedAuthority, OwnerContextStamp expected,
        Func<ICharacterCareerGearPurchaseService, T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (!ReferenceEquals(owners, expectedAuthority) || !expected.IsValid
            || !expectedAuthority.TryAcquire(expected, out var lease) || lease is null)
            throw new InvalidOperationException("The gear purchase owner changed.");
        using (lease)
        {
            if (lease.Stamp != expected || expectedAuthority.Capture() != expected)
                throw new InvalidOperationException("The gear purchase owner changed.");
            return action(new WorkspaceCharacterCareerGearPurchaseService(store, sources, owners, lease));
        }
    }

    private T WithOwner<T>(OwnerScope owner, Func<FileWorkspaceStore, IOwnerContextLeaseAccessor, IOwnerContextLease, T> action, T refused)
    {
        if (!CharacterCareerGearPurchaseTransaction.IsValidOwner(owner)
            || store is not FileWorkspaceStore files || owners is not IOwnerContextLeaseAccessor authority) return refused;
        var stamp = authority.Capture();
        if (_callerLease is { } callerLease)
        {
            // Android excludes owner transitions before its page/revision and
            // journal checks. Reacquiring that nonreentrant lease would deny
            // every catalog/preview/commit/lookup. Use the same live lease.
            try
            {
                if (!stamp.IsValid || stamp.Owner != owner || stamp.Owner.IsLocalSingleUser != owner.IsLocalSingleUser
                    || callerLease.Stamp != stamp) return refused;
            }
            catch (ObjectDisposedException) { return refused; }
            catch (InvalidOperationException) { return refused; }
            return action(files, authority, callerLease);
        }
        if (!stamp.IsValid || stamp.Owner != owner || stamp.Owner.IsLocalSingleUser != owner.IsLocalSingleUser
            || !authority.TryAcquire(stamp, out var lease) || lease is null) return refused;
        using (lease)
        {
            if (lease.Stamp != stamp || authority.Capture() != stamp) return refused;
            return action(files, authority, lease);
        }
    }
    public CharacterCareerGearPurchaseCatalogResult QueryCatalog(OwnerScope owner, CharacterCareerGearPurchaseCatalogQuery query)
        => QueryCatalog(owner, query, CancellationToken.None);

    public CharacterCareerGearPurchaseCatalogResult QueryCatalog(OwnerScope owner, CharacterCareerGearPurchaseCatalogQuery query,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = WithOwner(owner, (files, authority, lease) =>
            files.QueryCurrentCareerGearPurchase(authority, lease, sources, query, cancellationToken),
            new CharacterCareerGearPurchaseCatalogResult(CharacterCareerGearPurchaseOutcome.Conflict, null, null, ["gear_owner_changed"]));
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    public CharacterCareerGearPurchasePreviewResult Preview(OwnerScope owner, CharacterCareerGearPurchaseRequest request,
        CharacterCareerGearPurchaseCatalogSelection selection)
        => selection is null ? new(CharacterCareerGearPurchaseOutcome.Conflict) : PreviewCore(owner, request, selection);
    public CharacterCareerGearPurchasePreviewResult Preview(OwnerScope owner, CharacterCareerGearPurchaseRequest request)
        => PreviewCore(owner, request, null);
    private CharacterCareerGearPurchasePreviewResult PreviewCore(OwnerScope owner, CharacterCareerGearPurchaseRequest request,
        CharacterCareerGearPurchaseCatalogSelection? selection)
        => WithOwner(owner, (files, authority, lease) => files.PreviewCurrentCareerGearPurchase(authority, lease, sources, request, selection),
            new CharacterCareerGearPurchasePreviewResult(CharacterCareerGearPurchaseOutcome.Conflict, Error: "gear_owner_changed"));
    public CharacterCareerGearPurchaseResult Commit(OwnerScope owner, CharacterCareerGearPurchaseCommand command,
        CancellationToken cancellationToken = default)
        => WithOwner(owner, (files, authority, lease) => files.CommitCurrentCareerGearPurchase(authority, lease, sources, command, cancellationToken),
            new CharacterCareerGearPurchaseResult(CharacterCareerGearPurchaseOutcome.Conflict, Error: "gear_owner_changed"));
    public CharacterCareerGearPurchaseResult Lookup(OwnerScope owner, CharacterWorkspaceId workspaceId, Guid operationId, string commandDigest)
        => WithOwner(owner, (files, authority, lease) => files.LookupCurrentCareerGearPurchase(authority, lease, workspaceId, operationId, commandDigest),
            new CharacterCareerGearPurchaseResult(CharacterCareerGearPurchaseOutcome.Conflict, Error: "gear_owner_changed"));
}
