using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public sealed record CharacterInitialEdgeState(CharacterCareerEdgeUseState Edge, string AuthorityDigest);

// A detached read only. Ordinary Play admission and confirmation still own mutation.
public sealed record CharacterInitialEdgeReview(OwnerContextStamp Owner, CharacterWorkspaceId WorkspaceId,
    long ContentRevision, CharacterInitialEdgeState State);

public interface ICharacterInitialEdgeService
{
    CharacterInitialEdgeReview? ReadInitialEdge(OwnerContextStamp owner, CharacterWorkspaceId workspace,
        long revision, CancellationToken cancellationToken = default);
}
