using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public static partial class CharacterCreationCompletionTransaction
{
    // Independent historical reconstruction of the issued review. The receipt is
    // hypothetical: no live Apply, persistence or committed capture occurs here.
    private static bool TryProveArchiveReplay(
        WorkspaceStoredDocument original, CharacterCreationCompletionAuthority authority,
        CharacterCreationCompletionFinalizationProjection projection,
        CharacterCreationRuleSourceExecutionContext captured, CharacterCreationCampaignExecutionContext calculation,
        CancellationToken cancellationToken, ICharacterCreationRuleSourceRecovery? recovery)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var proposal = authority.Proposal;
            var binding = projection.Binding;
            if (original.Document.RulesetId != "sr5" || original.Document.Format != WorkspaceDocumentFormat.NativeXml
                || authority.RawCharacterXml != original.Document.Content
                || binding.WorkspaceId != original.Id || binding.ContentRevision != original.ContentRevision
                || binding.SavedRevision != original.SavedRevision
                || binding.RawCharacterXmlDigest != CharacterCreationFinalizationDigest.ComputeUtf8(original.Document.Content)
                || binding.AuxiliaryStateDigest != original.Document.AuxiliaryStateDigest
                || proposal.PolicyRequirement != CharacterCreationPolicyRequirement.Complete
                || proposal.CompleteAssessmentSchema != CharacterCreationCompleteAssessment.SchemaV4
                || proposal.PolicyConsumptionSchema != CharacterCreationPolicyConsumption.SchemaV1
                || proposal.RuleSourceExecutionSchema != CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                || !CharacterCreationCompletionReviewRules.HasValidRuleSourceExecution(proposal)
                || proposal.CampaignAuthority is not { RetainedIdentity: { } identity }
                || identity.SourceDigest != proposal.RuleSourceCaptureDigest
                || captured.HistoricalObservationOwner is not { } owner
                || !calculation.MatchesCalculationOriginal(owner, original, proposal.CampaignAuthority, cancellationToken)
                || !CharacterCreationCompletionReplayCodec.TryDecode(authority.SelectedReplay, out _, out var witness)
                || witness.EffectivePolicy?.Consumers?.Schema != CharacterCreationCompletionConsumerPolicy.SchemaV5)
                return false;

            var request = new CharacterCreationCompletionApplyRequest(binding, proposal, projection.ReviewDigest,
                authority.StartingCash, projection.ProjectionDigest, "historical-validation", true);
            if (!IsConfirmed(request)) return false;
            var (receipt, auxiliary) = DeriveReceiptAndArchive(original, request, authority, projection);
            ICharacterCreationRuleSourceRecovery admitted = new AdmittedCharacterCreationRuleSources(
                proposal.RuleSourceCaptureDigest!, captured.ForArchiveReplay(), recovery);
            var replayRecovery = calculation.CompletionCalculationRecovery(receipt, admitted, cancellationToken);
            // Omit both the live campaign and currentReview: only the hypothetical
            // receipt's recovered history may participate in this full replay.
            if (!TryValidateArchive(original.Id, auxiliary.CharacterCreationFinalizationArchive!, receipt,
                    out var validated, replayRecovery, cancellationToken: cancellationToken)
                || validated is null) return false;
            cancellationToken.ThrowIfCancellationRequested();
            return Same(validated, projection);
        }
        catch (Exception error) when (IsAdmissionFailure(error)) { return false; }
    }
}

public sealed partial class CharacterCreationRuleSourceExecutionContext
{
    // Match retained-file recovery's constructor. Carry source bytes, queries and
    // owner, but no retained live original or its store-local choice history.
    internal CharacterCreationRuleSourceExecutionContext ForArchiveReplay()
        => new(capture, queries, admittedOwnerId8725);
}
