using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
namespace Chummer.Application.Characters;

public interface ICharacterCareerSkillGroupOperationScope
{
    // Synchronous only: one actual owner lease covers lookup, projection and commit.
    IDisposable BeginSkillGroupOperation(CancellationToken cancellationToken);
}

public interface ICharacterCareerSkillGroupCurrentCapability
{
    CharacterCareerSkillGroupWorkspaceReadResult ReadCurrentSkillGroup(IOwnerContextAccessor owners,
        OwnerContextStamp stamp, IOwnerContextLease lease, CharacterWorkspaceId id,
        CharacterCareerSkillGroupIdentity identity, CancellationToken cancellationToken = default);
    // The entire list belongs to one owner, one saved revision and one retained rules observation.
    // Only legacy workspaces and implementations without a batch reader may return null.
    IReadOnlyList<CharacterCareerSkillGroupWorkspaceReadResult>? ReadCurrentSkillGroups(
        IOwnerContextAccessor owners, OwnerContextStamp stamp, IOwnerContextLease lease, CharacterWorkspaceId id,
        IReadOnlyList<CharacterCareerSkillGroupIdentity> identities, CancellationToken cancellationToken = default)
        => null;

    CharacterCareerSkillGroupWorkspaceLookupResult LookupCurrentSkillGroup(IOwnerContextAccessor owners,
        OwnerContextStamp stamp, IOwnerContextLease lease, CharacterWorkspaceId id, Guid operationId,
        string commandDigest, CancellationToken cancellationToken = default);
    CharacterCareerSkillGroupWorkspaceCommitResult CommitCurrentSkillGroup(IOwnerContextAccessor owners,
        OwnerContextStamp stamp, IOwnerContextLease lease, CharacterCareerSkillGroupWorkspaceCommitRequest request,
        CancellationToken cancellationToken = default);
}
