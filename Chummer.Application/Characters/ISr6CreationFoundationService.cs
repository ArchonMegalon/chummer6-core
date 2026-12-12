using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public interface ISr6CreationFoundationService
{
    CharacterCreationFoundationResult<Sr6LifePathProfileCommit> ConfirmLifePathProfile(OwnerContextStamp owner,
        Sr6LifePathProfileConfirmRequest request);
    CharacterCreationFoundationResult<Sr6LifePathState> LoadLifePath(OwnerContextStamp owner, CharacterWorkspaceId workspaceId);
    CharacterCreationFoundationResult<Sr6LifePathPreview> PreviewLifePath(OwnerContextStamp owner,
        Sr6CreationFoundationBinding binding, Sr6LifePathSelection selection);
    CharacterCreationFoundationResult<Sr6LifePathCommit> ConfirmLifePath(OwnerContextStamp owner, Sr6LifePathConfirmRequest request);
    CharacterCreationFoundationResult<Sr6LifePathStoryProjection> ProjectLifePathStory(OwnerContextStamp owner,
        Sr6CreationFoundationBinding binding);
    CharacterCreationFoundationResult<Sr6LifePathPlayerStoryPreview> PreviewLifePathPlayerStory(OwnerContextStamp owner,
        Sr6CreationFoundationBinding binding, Sr6LifePathPlayerChapter chapter);
    CharacterCreationFoundationResult<Sr6LifePathPlayerStoryCommit> ConfirmLifePathPlayerStory(OwnerContextStamp owner,
        Sr6LifePathPlayerStoryConfirmRequest request);
    CharacterCreationFoundationResult<Sr6CreationFoundationState> Load(OwnerContextStamp owner, CharacterWorkspaceId workspaceId);
    CharacterCreationFoundationResult<Sr6CreationFoundationPreview> Preview(OwnerContextStamp owner,
        Sr6CreationFoundationBinding binding, Sr6CreationFoundationSelection selection);
    /// <summary>Materializes the exact saved choices without saving or finalizing the runner.</summary>
    CharacterCreationFoundationResult<Sr6CreationCharacterProjection> ProjectCharacter(OwnerContextStamp owner,
        Sr6CreationFoundationBinding binding);
    CharacterCreationFoundationResult<Sr6CreationFinalizationReview> ReviewFinalization(OwnerContextStamp owner,
        Sr6CreationFoundationBinding binding);
    CharacterCreationFoundationResult<Sr6CreationFinalizationCommit> ConfirmFinalization(OwnerContextStamp owner,
        Sr6CreationFinalizationRequest request);
    CharacterCreationFoundationResult<Sr6CreationFinalizationReceipt> LoadFinalization(OwnerContextStamp owner,
        CharacterWorkspaceId workspaceId);
    CharacterCreationFoundationResult<Sr6CreationFoundationCommit> Confirm(OwnerContextStamp owner,
        Sr6CreationFoundationConfirmRequest request);
}

public interface ISr6LifePathAtomicCommitCapability
{
    CharacterCreationFoundationResult<Sr6LifePathProfileCommit> CommitSr6LifePathProfile(OwnerScope owner,
        Sr6LifePathProfileConfirmRequest request);
    CharacterCreationFoundationResult<Sr6LifePathCommit> CommitSr6LifePath(OwnerScope owner, Sr6LifePathConfirmRequest request);
    CharacterCreationFoundationResult<Sr6LifePathPlayerStoryCommit> CommitSr6LifePathPlayerStory(OwnerScope owner,
        Sr6LifePathPlayerStoryConfirmRequest request);
}

/// <summary>Source revalidation and compare-and-swap under the existing workspace lease.</summary>
public interface ISr6CreationFoundationAtomicCommitCapability
{
    CharacterCreationFoundationResult<Sr6CreationFoundationCommit> CommitSr6Foundation(
        OwnerScope owner, Sr6CreationFoundationConfirmRequest request);
}

public interface ISr6CreationFinalizationAtomicCommitCapability
{
    CharacterCreationFoundationResult<Sr6CreationFinalizationCommit> CommitSr6Finalization(
        OwnerScope owner, Sr6CreationFinalizationRequest request);
}
