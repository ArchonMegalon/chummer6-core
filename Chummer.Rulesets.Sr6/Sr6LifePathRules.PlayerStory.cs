using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Rulesets.Sr6;

public static partial class Sr6LifePathRules
{
    public static CharacterCreationFoundationResult<Sr6LifePathPlayerStoryPreview> PreviewPlayerStory(
        WorkspaceStoredDocument saved, Sr6CreationFoundationBinding binding, Sr6LifePathPlayerChapter chapter)
        => PreviewPlayerStory(saved, binding, chapter, AdmittedContent);

    internal static CharacterCreationFoundationResult<Sr6LifePathPlayerStoryPreview> PreviewPlayerStory(
        WorkspaceStoredDocument saved, Sr6CreationFoundationBinding binding, Sr6LifePathPlayerChapter chapter, Sr6LifePathContent? content)
    {
        var loaded = Load(saved, content);
        if (loaded.Value is not { } current) return new(loaded.Outcome, null, loaded.Blockers);
        if (!Sr6CreationFoundationIntegrity.ValidBinding(binding) || binding != current.Binding)
            return Blocked<Sr6LifePathPlayerStoryPreview>(Sr6CreationFoundationBlockers.StaleBinding);
        if (!Sr6LifePathIntegrity.PlayerChapter(chapter))
            return Blocked<Sr6LifePathPlayerStoryPreview>(Sr6LifePathBlockers.PlayerStoryInvalid);
        if (Sr6LifePathIntegrity.ReceiptCount(saved.Document.AuxiliaryState) >= Sr6LifePathIntegrity.MaximumReceipts)
            return Blocked<Sr6LifePathPlayerStoryPreview>(Sr6LifePathBlockers.HistoryLimit);
        // Player prose does not require, or imply admission of, a licensed module catalog.
        var preview = new Sr6LifePathPlayerStoryPreview(binding, chapter, "");
        return Success(preview with { PreviewDigest = Sr6LifePathIntegrity.PlayerStoryPreviewDigest(preview) });
    }

    public static CharacterCreationFoundationResult<Sr6LifePathPlayerStoryCommit>? LookupPlayerStory(
        WorkspaceStoredDocument saved, Sr6LifePathPlayerStoryConfirmRequest request)
        => LookupPlayerStory(saved, request, AdmittedContent);

    internal static CharacterCreationFoundationResult<Sr6LifePathPlayerStoryCommit>? LookupPlayerStory(
        WorkspaceStoredDocument saved, Sr6LifePathPlayerStoryConfirmRequest request, Sr6LifePathContent? content)
    {
        if (!Sr6LifePathIntegrity.IsPlayerStoryConfirmed(request))
            return Blocked<Sr6LifePathPlayerStoryCommit>(Sr6CreationFoundationBlockers.ConfirmationRequired);
        var loaded = Load(saved, content);
        if (loaded.Value is null) return new(loaded.Outcome, null, loaded.Blockers);
        if (saved.Document.AuxiliaryState.Sr6LifePathReceipts?.Any(r => r.Command.OperationId == request.OperationId) == true
            || saved.Document.AuxiliaryState.Sr6LifePathProfileReceipts?.Any(r => r.Command.OperationId == request.OperationId) == true)
            return Blocked<Sr6LifePathPlayerStoryCommit>(Sr6CreationFoundationBlockers.OperationConflict);
        var prior = saved.Document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts?
            .SingleOrDefault(r => r.Command.OperationId == request.OperationId);
        if (prior is null) return null;
        return saved.CanReplayReceipt(prior.CommittedContentRevision)
            && Sr6LifePathIntegrity.Digest(prior.Command) == Sr6LifePathIntegrity.Digest(request)
            ? Success(new Sr6LifePathPlayerStoryCommit(prior, true))
            : Blocked<Sr6LifePathPlayerStoryCommit>(Sr6CreationFoundationBlockers.OperationConflict);
    }

    public static bool TryBuildPlayerStory(WorkspaceStoredDocument saved, Sr6LifePathPlayerStoryConfirmRequest request,
        out WorkspaceDocument document, out Sr6LifePathPlayerStoryReceipt receipt)
        => TryBuildPlayerStory(saved, request, AdmittedContent, out document, out receipt);

    internal static bool TryBuildPlayerStory(WorkspaceStoredDocument saved, Sr6LifePathPlayerStoryConfirmRequest request,
        Sr6LifePathContent? content, out WorkspaceDocument document, out Sr6LifePathPlayerStoryReceipt receipt)
    {
        document = null!;
        receipt = null!;
        if (!Sr6LifePathIntegrity.IsPlayerStoryConfirmed(request) || LookupPlayerStory(saved, request, content) is not null) return false;
        var preview = PreviewPlayerStory(saved, request.Binding, request.Chapter, content).Value;
        if (preview is null || preview.PreviewDigest != request.PreviewDigest) return false;
        var unsigned = new Sr6LifePathPlayerStoryReceipt(Sr6LifePathPlayerStoryReceipt.SchemaV1,
            request, preview, saved.ContentRevision + 1, "");
        receipt = unsigned with { ReceiptDigest = Sr6LifePathIntegrity.PlayerStoryReceiptDigest(unsigned) };
        document = saved.Document with
        {
            State = saved.Document.State with
            {
                AuxiliaryState = saved.Document.AuxiliaryState with
                {
                    Sr6LifePathPlayerStoryReceipts = [.. saved.Document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts ?? [], receipt]
                }
            }
        };
        return Sr6LifePathIntegrity.IsValidLedger(saved.Id, receipt.CommittedContentRevision, document.AuxiliaryState);
    }
}
