using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

// This is a store boundary, not a second receipt store. A non-rejection still
// requires original-command lookup in a freshly reopened, saved workspace.
public sealed record CharacterAugmentationPurchaseCommitResult(
    bool RejectedBeforeWrite, string? RejectionReason = null);

public interface ICharacterAugmentationPurchaseCommitCapability
{
    CharacterAugmentationPurchaseCommitResult CommitAugmentationPurchase(
        OwnerScope owner, CharacterWorkspaceId workspaceId,
        CharacterAugmentationPurchaseCommand command,
        ICharacterAugmentationPurchaseAuthority authority,
        CancellationToken cancellationToken = default);
}

// Optional local-store capability. True proves that this exact command cannot
// commit here, including after restart or consumer acknowledgement. False is
// unresolved (or already applied), never permission to discard or retry an intent.
public interface ICharacterAugmentationPurchaseResolutionCapability
{
    // The local incarnation is held only in the private intent, never the character XML.
    CharacterAugmentationPurchaseCommitResult CommitAugmentationPurchaseForIncarnation(
        OwnerScope owner, CharacterWorkspaceId workspaceId, string expectedIncarnationId,
        CharacterAugmentationPurchaseCommand command,
        ICharacterAugmentationPurchaseAuthority authority,
        CancellationToken cancellationToken = default);

    bool TryFinalizeUnappliedAugmentationPurchase(
        OwnerScope owner, CharacterWorkspaceId workspaceId, string expectedIncarnationId,
        CharacterAugmentationPurchaseCommand command,
        ICharacterAugmentationPurchaseAuthority authority,
        CancellationToken cancellationToken = default);
}
