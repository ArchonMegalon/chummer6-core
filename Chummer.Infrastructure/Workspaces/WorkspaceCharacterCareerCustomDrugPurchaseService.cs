using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

/// <summary>Every purchase/read, including local and historical recovery, requires a fresh issuing owner lease.</summary>
public sealed class WorkspaceCharacterCareerCustomDrugPurchaseService(IWorkspaceStore store,
    ICharacterSourceDataResolver sources, IOwnerContextAccessor owners, ICharacterCareerCustomDrugPurchaseComponentValidator validator) : ICharacterCareerCustomDrugPurchaseService
{
    private readonly IOwnerContextLease? _callerLease;

    private WorkspaceCharacterCareerCustomDrugPurchaseService(IWorkspaceStore store,
        ICharacterSourceDataResolver sources, IOwnerContextAccessor owners, ICharacterCareerCustomDrugPurchaseComponentValidator validator, IOwnerContextLease callerLease)
        : this(store, sources, owners, validator) => _callerLease = callerLease;

    /// <summary>Runs a synchronous group of shop and journal operations under the current owner lease.</summary>
    public T RunWithOwnerLease<T>(IOwnerContextLeaseAccessor expectedAuthority, OwnerContextStamp expected,
        Func<ICharacterCareerCustomDrugPurchaseService, T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (!ReferenceEquals(owners, expectedAuthority) || !expected.IsValid
            || !expectedAuthority.TryAcquire(expected, out var lease) || lease is null)
            throw new InvalidOperationException("The gear purchase owner changed.");
        using (lease)
        {
            if (lease.Stamp != expected || expectedAuthority.Capture() != expected)
                throw new InvalidOperationException("The gear purchase owner changed.");
            return action(new WorkspaceCharacterCareerCustomDrugPurchaseService(store, sources, owners, validator, lease));
        }
    }

    private T WithOwner<T>(OwnerScope owner, Func<FileWorkspaceStore, IOwnerContextLeaseAccessor, IOwnerContextLease, T> action, T refused)
    {
        if (!CharacterCareerCustomDrugPurchaseTransaction.IsValidOwner(owner)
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
    public CharacterCareerCustomDrugPurchaseCatalogResult QueryCatalog(OwnerScope owner, CharacterCareerCustomDrugPurchaseCatalogQuery query)
        => WithOwner(owner, (files, authority, lease) => files.QueryCurrentCareerCustomDrugPurchase(authority, lease, sources, validator, query),
            new CharacterCareerCustomDrugPurchaseCatalogResult(CharacterCareerCustomDrugPurchaseOutcome.Conflict, null, null, ["custom_drug_owner_changed"]));
    public CharacterCareerCustomDrugPurchasePreviewResult Preview(OwnerScope owner, CharacterCareerCustomDrugPurchaseRequest request,
        CharacterCareerCustomDrugPurchaseCatalogSelection selection)
        => selection is null ? new(CharacterCareerCustomDrugPurchaseOutcome.Conflict) : PreviewCore(owner, request, selection);
    public CharacterCareerCustomDrugPurchasePreviewResult Preview(OwnerScope owner, CharacterCareerCustomDrugPurchaseRequest request)
        => PreviewCore(owner, request, null);
    private CharacterCareerCustomDrugPurchasePreviewResult PreviewCore(OwnerScope owner, CharacterCareerCustomDrugPurchaseRequest request,
        CharacterCareerCustomDrugPurchaseCatalogSelection? selection)
        => WithOwner(owner, (files, authority, lease) => files.PreviewCurrentCareerCustomDrugPurchase(authority, lease, sources, validator, request, selection),
            new CharacterCareerCustomDrugPurchasePreviewResult(CharacterCareerCustomDrugPurchaseOutcome.Conflict, Error: "custom_drug_owner_changed"));
    public CharacterCareerCustomDrugPurchaseResult Commit(OwnerScope owner, CharacterCareerCustomDrugPurchaseCommand command,
        CancellationToken cancellationToken = default)
        => WithOwner(owner, (files, authority, lease) => files.CommitCurrentCareerCustomDrugPurchase(authority, lease, sources, validator, command, cancellationToken),
            new CharacterCareerCustomDrugPurchaseResult(CharacterCareerCustomDrugPurchaseOutcome.Conflict, Error: "custom_drug_owner_changed"));
    public CharacterCareerCustomDrugPurchaseResult Lookup(OwnerScope owner, CharacterWorkspaceId workspaceId, Guid operationId, string commandDigest)
        => WithOwner(owner, (files, authority, lease) => files.LookupCurrentCareerCustomDrugPurchase(authority, lease, workspaceId, operationId, commandDigest),
            new CharacterCareerCustomDrugPurchaseResult(CharacterCareerCustomDrugPurchaseOutcome.Conflict, Error: "custom_drug_owner_changed"));
}
