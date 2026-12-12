using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Rulesets.Sr6;

public sealed partial class Sr6CreationFoundationService
{
    public CharacterCreationFoundationResult<Sr6LifePathProfileCommit> ConfirmLifePathProfile(OwnerContextStamp owner,
        Sr6LifePathProfileConfirmRequest request)
    {
        if (!TryAcquire(owner, out var lease))
            return Sr6CreationFoundationRules.Blocked<Sr6LifePathProfileCommit>(Sr6CreationFoundationBlockers.WorkspaceUnavailable);
        using (lease)
        {
            if (!Sr6LifePathIntegrity.IsProfileConfirmed(request))
                return Sr6CreationFoundationRules.Blocked<Sr6LifePathProfileCommit>(Sr6CreationFoundationBlockers.ConfirmationRequired);
            return store is ISr6LifePathAtomicCommitCapability atomic ? atomic.CommitSr6LifePathProfile(owner.Owner, request)
                : Sr6CreationFoundationRules.Blocked<Sr6LifePathProfileCommit>(Sr6CreationFoundationBlockers.PersistenceUnavailable);
        }
    }

    public CharacterCreationFoundationResult<Sr6LifePathPlayerStoryPreview> PreviewLifePathPlayerStory(OwnerContextStamp owner,
        Sr6CreationFoundationBinding binding, Sr6LifePathPlayerChapter chapter)
        => Sr6CreationFoundationIntegrity.ValidBinding(binding)
            ? ReadLifePath(owner, binding.WorkspaceId, saved => Sr6LifePathRules.PreviewPlayerStory(saved, binding, chapter))
            : Sr6CreationFoundationRules.Blocked<Sr6LifePathPlayerStoryPreview>(Sr6CreationFoundationBlockers.StaleBinding);

    public CharacterCreationFoundationResult<Sr6LifePathPlayerStoryCommit> ConfirmLifePathPlayerStory(OwnerContextStamp owner,
        Sr6LifePathPlayerStoryConfirmRequest request)
    {
        if (!TryAcquire(owner, out var lease))
            return Sr6CreationFoundationRules.Blocked<Sr6LifePathPlayerStoryCommit>(Sr6CreationFoundationBlockers.WorkspaceUnavailable);
        using (lease)
        {
            if (!Sr6LifePathIntegrity.IsPlayerStoryConfirmed(request))
                return Sr6CreationFoundationRules.Blocked<Sr6LifePathPlayerStoryCommit>(Sr6CreationFoundationBlockers.ConfirmationRequired);
            return store is ISr6LifePathAtomicCommitCapability atomic ? atomic.CommitSr6LifePathPlayerStory(owner.Owner, request)
                : Sr6CreationFoundationRules.Blocked<Sr6LifePathPlayerStoryCommit>(Sr6CreationFoundationBlockers.PersistenceUnavailable);
        }
    }

    public CharacterCreationFoundationResult<Sr6LifePathState> LoadLifePath(OwnerContextStamp owner, CharacterWorkspaceId workspaceId)
        => ReadLifePath(owner, workspaceId, Sr6LifePathRules.Load);

    public CharacterCreationFoundationResult<Sr6LifePathPreview> PreviewLifePath(OwnerContextStamp owner,
        Sr6CreationFoundationBinding binding, Sr6LifePathSelection selection)
        => Sr6CreationFoundationIntegrity.ValidBinding(binding)
            ? ReadLifePath(owner, binding.WorkspaceId, saved => Sr6LifePathRules.Preview(saved, binding, selection))
            : Sr6CreationFoundationRules.Blocked<Sr6LifePathPreview>(Sr6CreationFoundationBlockers.StaleBinding);

    public CharacterCreationFoundationResult<Sr6LifePathStoryProjection> ProjectLifePathStory(OwnerContextStamp owner,
        Sr6CreationFoundationBinding binding)
        => Sr6CreationFoundationIntegrity.ValidBinding(binding)
            ? ReadLifePath(owner, binding.WorkspaceId, saved => Sr6LifePathRules.ProjectStory(saved, binding))
            : Sr6CreationFoundationRules.Blocked<Sr6LifePathStoryProjection>(Sr6CreationFoundationBlockers.StaleBinding);

    public CharacterCreationFoundationResult<Sr6LifePathCommit> ConfirmLifePath(OwnerContextStamp owner, Sr6LifePathConfirmRequest request)
    {
        if (!TryAcquire(owner, out var lease))
            return Sr6CreationFoundationRules.Blocked<Sr6LifePathCommit>(Sr6CreationFoundationBlockers.WorkspaceUnavailable);
        using (lease)
        {
            if (!Sr6LifePathIntegrity.IsConfirmed(request))
                return Sr6CreationFoundationRules.Blocked<Sr6LifePathCommit>(Sr6CreationFoundationBlockers.ConfirmationRequired);
            return store is ISr6LifePathAtomicCommitCapability atomic ? atomic.CommitSr6LifePath(owner.Owner, request)
                : Sr6CreationFoundationRules.Blocked<Sr6LifePathCommit>(Sr6CreationFoundationBlockers.PersistenceUnavailable);
        }
    }

    private CharacterCreationFoundationResult<T> ReadLifePath<T>(OwnerContextStamp owner, CharacterWorkspaceId id,
        Func<WorkspaceStoredDocument, CharacterCreationFoundationResult<T>> read) where T : class
    {
        if (!TryAcquire(owner, out var lease))
            return Sr6CreationFoundationRules.Blocked<T>(Sr6CreationFoundationBlockers.WorkspaceUnavailable);
        using (lease)
        {
            var result = owner.Owner.IsLocalSingleUser ? store.Get(id) : store.Get(owner.Owner, id);
            return result.Success && result.Value is { } saved ? read(saved)
                : Sr6CreationFoundationRules.Blocked<T>(Sr6CreationFoundationBlockers.WorkspaceUnavailable);
        }
    }
}
