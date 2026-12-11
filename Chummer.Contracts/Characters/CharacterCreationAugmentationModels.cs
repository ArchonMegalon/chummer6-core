using Chummer.Contracts.Workspaces;

namespace Chummer.Contracts.Characters;

public static class CharacterCreationAugmentationOutcomes
{
    public const string Unknown = "creation_augmentation_outcome_unknown";
}

public sealed record CharacterCreationAugmentationBinding(string OwnerId, CharacterWorkspaceId WorkspaceId,
    long ContentRevision, long SavedRevision, string RawCharacterDigest, string AuxiliaryDigest);

/// <summary>A Create purchase uses canonical augmentation identities, never Career authorization.</summary>
public sealed record CharacterCreationAugmentationRequest(CharacterCreationAugmentationBinding Binding,
    CharacterAugmentationPurchaseSelection Selection, Guid OperationId, Guid InstanceId);

public sealed record CharacterCreationAugmentationLine(CharacterAugmentationPurchaseSelection Selection,
    Guid InstanceId, string Name, string CatalogDigest, CharacterAugmentationPurchaseQuote Quote,
    string InstalledXml);

public sealed record CharacterCreationAugmentationDraft(string ContextDigest,
    IReadOnlyList<CharacterCreationAugmentationLine> Lines, decimal PurchaseCost,
    IReadOnlyList<CharacterAugmentationPurchaseEffect> SpecialAttributeEffects, string DraftDigest);

public sealed record CharacterCreationAugmentationState(CharacterCreationAugmentationBinding Binding,
    CharacterAugmentationPurchasePreparation Catalog, decimal TotalStartingNuyen, decimal OtherPurchases,
    decimal ReservedAugmentations, decimal RemainingNuyen, CharacterCreationAugmentationDraft? Draft)
{
    public Guid? PendingOperationId { get; init; }
}

public sealed record CharacterCreationAugmentationPreview(CharacterCreationAugmentationRequest Request,
    CharacterCreationAugmentationDraft Draft, CharacterAugmentationPurchaseQuote Quote,
    decimal TotalStartingNuyen, decimal OtherPurchases, decimal RemainingNuyen, string PreviewDigest);

public sealed record CharacterCreationAugmentationConfirmation(CharacterCreationAugmentationPreview Preview,
    bool ExplicitlyConfirmed);

public sealed record CharacterCreationAugmentationReceipt(string OwnerId, CharacterWorkspaceId WorkspaceId,
    Guid OperationId, long PreviousRevision, long ContentRevision, string CommandDigest,
    string PreviousReceiptDigest, CharacterCreationAugmentationDraft Draft, string ReceiptDigest);

public sealed record CharacterCreationAugmentationMaterialization(bool Allowed, string? Blocker,
    string InstalledXml, CharacterAugmentationPurchaseQuote Quote);
