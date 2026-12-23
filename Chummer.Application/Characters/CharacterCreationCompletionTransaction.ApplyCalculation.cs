using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public static partial class CharacterCreationCompletionTransaction
{
    // Shared only after admission. This preserves the live path's independent
    // archive validation; a calculation snapshot is not mutation authority.
    private static bool TryMaterialize(
        WorkspaceStoredDocument workspace, CharacterCreationCompletionApplyRequest request,
        CharacterCreationCompletionAuthority authority, CharacterCreationCompletionFinalizationProjection projection,
        CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion? currentReview8568,
        CharacterCreationRuleSourceExecutionContext? captured, CancellationToken cancellationToken,
        out WorkspaceDocument? replacement, out CharacterCreationFinalizationReceipt? receipt,
        Action<CharacterCreationRuleSourceExecutionContext>? capturedRuleSources = null,
        ICharacterCreationRuleSourceRecovery? recovery = null,
        CharacterCreationCampaignExecutionContext? campaign = null)
    {
        replacement = null; receipt = null;
        var (result, auxiliary) = DeriveReceiptAndArchive(workspace, request, authority, projection);
        ICharacterCreationRuleSourceRecovery? admitted = captured is null ? recovery
            : new AdmittedCharacterCreationRuleSources(request.Proposal.RuleSourceCaptureDigest!, captured, recovery);
        if (campaign is not null) admitted = new CharacterCreationCampaignRecovery(campaign, admitted);
        // A post-flush check can resolve the just-published observation
        // through a committed replay. Preserve that historical context and
        // carry the in-flight calculation separately through the outer visitor.
        if (campaign?.VerifiedApply is { } continuation && admitted is not null)
            admitted = new VerifiedWriteRecovery(continuation, admitted);
        if (!WorkspaceAuxiliaryStateIntegrity.IsValidShape(workspace.Id, result.ContentRevision, auxiliary,
                admitted, cancellationToken, currentReview8568)) return false;
        replacement = workspace.Document with { State = workspace.Document.State with
            { Payload = projection.CharacterXml, AuxiliaryState = auxiliary } };
        receipt = result;
        if (captured is not null) capturedRuleSources?.Invoke(captured);
        return true;
    }

    private static (CharacterCreationFinalizationReceipt Receipt, WorkspaceDocumentAuxiliaryState Auxiliary)
        DeriveReceiptAndArchive(WorkspaceStoredDocument workspace, CharacterCreationCompletionApplyRequest request,
            CharacterCreationCompletionAuthority authority, CharacterCreationCompletionFinalizationProjection projection)
    {
        string key = CharacterCreationFinalizationDigest.ComputeIdempotencyKeyDigest(request.IdempotencyKey);
        string command = CommandDigest(request);
        var result = new CharacterCreationFinalizationReceipt(CharacterCreationFinalizationSchemas.ReceiptV1,
            ReceiptId(workspace.Id, key, command), workspace.Id, key, command,
            workspace.ContentRevision, workspace.ContentRevision + 1,
            workspace.SavedRevision, workspace.ContentRevision + 1, projection.Binding.RawCharacterXmlDigest,
            projection.ExpectedResultRawCharacterXmlDigest, workspace.Document.AuxiliaryStateDigest,
            projection.Binding.AuthorityDigest, projection.ReviewDigest, projection.ProjectionDigest,
            projection.Binding.BuildMethod, true, true, CharacterCreationFinalizationDigest.ReceiptLedgerRootDigest,
            string.Empty)
        {
            CarryoverPolicy = projection.CarryoverPolicy,
            StartingCash = request.StartingCash,
            StartingCashAuthorityDigest = projection.StartingCash.AuthorityDigest,
            CompletionAuthorityDigest = authority!.AuthorityDigest
        };
        result = result with { ReceiptDigest = CharacterCreationFinalizationDigest.ComputeReceiptDigest(result) };
        var auxiliary = new WorkspaceDocumentAuxiliaryState(
            CharacterCreationFinalizationReceipts: [new(key, command, result)],
            CharacterCreationFinalizationArchive: new(workspace.Document.AuxiliaryState)
            { CompletionAuthority = authority });
        return (result, auxiliary);
    }

}
