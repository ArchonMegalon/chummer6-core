using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;

namespace Chummer.Infrastructure.Workspaces;

/// <summary>One synchronous owner lease; the caller holds the journal before entering this adapter.</summary>
public sealed class WorkspaceSessionConditionTransferStore(FileWorkspaceStore store,
    WorkspaceSessionPlayAuthorityResolver resolver, IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
    IOwnerContextLease lease) : ISessionConditionTransferPreflightStore, ISessionConditionTransferInspection
{
    private void Check(OwnerScope owner) => SessionPlayEncoding.Conflict(expected.IsValid && owner == expected.Owner
        && owners.Capture() == expected && lease.Stamp == expected, "session-owner-lease-changed");
    private SessionPlayAuthority Project(WorkspaceStoredDocument saved,
        Chummer.Application.Characters.ICharacterSourceDataResolver sources, string environment,
        Chummer.Application.Characters.CharacterCurrentRuleEnvironmentContext? current)
        => resolver.ResolveObserved5262(expected.Owner, saved.Id.Value, saved, sources, true, environment, current);

    public SessionConditionTransferBinding Read(OwnerScope owner, string characterId)
    { Check(owner); return store.ReadConditionTransfer5460(owners, expected, lease, new(characterId), Project); }
    public SessionConditionTransferBinding InspectUnpublished(OwnerScope owner, string characterId, string operationId)
    {
        Check(owner);
        SessionPlayEncoding.Identity(operationId, "operation-id-required");
        return store.ReadConditionTransfer5460(owners, expected, lease, new(characterId), Project,
            unpublishedOperation: operationId);
    }
    // Display-only authority observation: active recovery still blocks Read/Commit transfers.
    public SessionConditionTransferBinding InspectCurrent(OwnerScope owner, string characterId)
    { Check(owner); return store.ReadConditionTransfer5460(owners, expected, lease, new(characterId), Project,
        inspectActiveRecovery: true); }
    public SessionConditionTransferCanonicalReceipt? Lookup(OwnerScope owner, string characterId, string operationId)
    { Check(owner); return store.LookupConditionTransfer5460(owners, expected, lease, new(characterId), operationId); }
    public SessionConditionTransferCanonicalReceipt Commit(OwnerScope owner, string characterId, SessionConditionTransferCommit admission)
    { Check(owner); return store.CommitConditionTransfer5460(owners, expected, lease, new(characterId), admission, Project); }
    public SessionConditionTransferCanonicalReceipt CommitReviewed(OwnerScope owner, string characterId,
        SessionConditionTransferPreflight preflight)
    { Check(owner); return store.CommitConditionTransfer5460(owners, expected, lease, new(characterId), preflight, Project); }
    public SessionPlayAuthority ReadCommittedAuthority(OwnerScope owner, string characterId, SessionConditionTransferCanonicalReceipt receipt)
    { Check(owner); return store.ReadConditionTransfer5460(owners, expected, lease, new(characterId), Project, receipt).Authority; }
}
