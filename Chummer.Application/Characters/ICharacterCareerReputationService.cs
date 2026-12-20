using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>Local Career wizard authority. No run proposal or GM identity is synthesized.</summary>
public interface ICharacterCareerReputationService
{
    CharacterCareerReputationReadResult Read(CharacterWorkspaceId workspaceId);
    CharacterCareerReputationPreviewResult Preview(CharacterCareerReputationRequest request);
    CharacterCareerReputationResult Commit(CharacterCareerReputationCommand command, CancellationToken cancellationToken = default);
    CharacterCareerReputationResult Lookup(CharacterWorkspaceId workspaceId, Guid operationId, string commandDigest);
    // Preserve this build input with a pending review. It can only be used
    // to prove a retired approval had no effect, never to authorize a write.
    string? ReviewModuleDigest => null;
    bool CanRetireExpiredReview(CharacterCareerReputationCommand command, string originalAuthorityId,
        long originalTransitionRevision, string? originalModuleDigest = null) => false;
}

/// <summary>
/// Dedicated trusted store seam, not a general replacement-document channel.
/// The Core-composed resolver is an executable dependency, never request/model
/// data. Implementations must reload, quote and revalidate it under the same
/// workspace lease used by all other writes, and append only their own receipt.
/// Generic auxiliary replacement is not permission to modify this ledger.
/// </summary>
public interface ICharacterCareerReputationAtomicCommitCapability
{
    string CareerReputationRuntimeDigest { get; }
    CharacterCareerReputationResult CommitCareerReputation(
        CharacterCareerReputationCommand command, ICharacterSourceDataResolver sourceResolver,
        CancellationToken cancellationToken = default);
}
