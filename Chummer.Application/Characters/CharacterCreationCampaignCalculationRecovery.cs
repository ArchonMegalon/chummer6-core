using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal static class CharacterCreationCampaignCalculationRecovery
{
    // Like DraftCalculationRecovery, this supplies hypothetical receipt history
    // only for independent archive validation. The calculation context was
    // captured against the authenticated original; it cannot admit live Apply.
    internal static ICharacterCreationRuleSourceRecovery CompletionCalculationRecovery(
        this CharacterCreationCampaignExecutionContext campaign,
        CharacterCreationFinalizationReceipt receipt, ICharacterCreationRuleSourceRecovery recovery,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(campaign);
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(recovery);
        var observed = campaign.Revalidate(campaign.Binding, cancellationToken);
        if (!campaign.IsCalculationOnly || campaign.IsCommittedReplay
            || campaign.Phase != CharacterCreationCampaignPhase.Review
            || observed.Failure != CharacterCreationCampaignFailure.None
            || observed.State is not (CharacterCreationCampaignState.AuthenticatedAbsence
                or CharacterCreationCampaignState.AdmittedUnchangedPolicy)
            || campaign.Binding is not { } binding
            || receipt.WorkspaceId != binding.RetainedIdentity.WorkspaceId
            || receipt.PreviousContentRevision != binding.RetainedIdentity.ContentRevision
            || receipt.PreviousSavedRevision != binding.RetainedIdentity.SavedRevision
            || receipt.PreviousRawCharacterXmlDigest != binding.RetainedIdentity.RawCharacterXmlDigest
            || receipt.PreviousAuxiliaryStateDigest != binding.RetainedIdentity.AuxiliaryStateDigest
            || receipt.ReceiptDigest != CharacterCreationFinalizationDigest.ComputeReceiptDigest(receipt))
            throw new InvalidOperationException(CharacterCreationCampaignExecutionContext.Blocker);

        // Preserve earlier draft history and all retained-source checks. Recovery
        // of this exact receipt yields a committed Replay context, never Apply
        // authority or a persisted commit; fresh store/owner admission is required.
        return CharacterCreationCampaignRecovery.WithCommittedDraft(
            new(CharacterCreationCommittedCampaign.SchemaV1, binding, observed.State, receipt.ReceiptDigest), recovery);
    }
}
