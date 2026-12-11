using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public interface ICharacterCreationAugmentationAuthority
{
    CharacterAugmentationPurchasePreparation PrepareCreationAugmentation(string projectedCreationXml,
        long revision, CharacterAugmentationKind kind, decimal availableNuyen);
    CharacterCreationAugmentationMaterialization QuoteCreationAugmentation(
        CharacterAugmentationPurchasePreparation preparation, CharacterAugmentationPurchaseSelection selection,
        Guid instanceId);
}

public interface ICharacterCreationAugmentationCommitCapability
{
    Guid? FindPendingCreationAugmentation(OwnerScope owner, CharacterWorkspaceId workspaceId);
    CharacterCreationFoundationResult<CharacterCreationAugmentationReceipt> CommitCreationAugmentation(
        OwnerScope owner, CharacterCreationAugmentationConfirmation confirmation,
        ICharacterSourceDataResolver sources, ICharacterCreationAugmentationAuthority authority,
        CancellationToken cancellationToken = default);
}
