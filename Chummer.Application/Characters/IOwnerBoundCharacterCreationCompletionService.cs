using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public interface IOwnerBoundCharacterCreationCompletionService
{
    /// <summary>Reads current source terms for the proposed starting lifestyle.
    /// It does not roll dice, save a purchase, or authorize completion.</summary>
    CharacterCreationFoundationResult<CharacterCreationStartingNuyenSource> LoadStartingCash(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new(CharacterCreationFoundationOutcomes.Blocked, null,
            [CharacterCreationFinalizationBlockers.StartingCashUnavailable]);
    }

    /// <summary>Reviews legal proposed Creation choices without dice, carryover or
    /// finalization projection. Success is read-only; it does not authorize a save.</summary>
    CharacterCreationFoundationResult<CharacterCreationCompletionDraftReview> ReviewDraft(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new(CharacterCreationFoundationOutcomes.Blocked, null,
            [CharacterCreationCompletionReviewSchemas.AuthorityUnavailable]);
    }

    CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> ApplyDraft(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionDraftApplyRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationFinalizationBlockers.DraftAuthorityInvalid);
    }

    /// <summary>Independent draft review under live Review authority; no cash or finalization.</summary>
    CharacterCreationFoundationResult<CharacterCreationCompletionDraftReview> ReviewDraftWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationCampaignExecutionContext campaign,
        CancellationToken cancellationToken = default)
        => new(CharacterCreationFoundationOutcomes.Blocked, null, [CharacterCreationCampaignExecutionContext.Blocker]);

    /// <summary>Computes the canonical review under the original owner. The opaque
    /// result is not a draft and cannot authorize Apply. Release this campaign
    /// operation before requesting fresh admission for CompleteDraftReviewWithCampaign.</summary>
    CharacterCreationFoundationResult<CharacterCreationCompletionDraftComputation> PrepareDraftReviewWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationCampaignExecutionContext campaign,
        CancellationToken cancellationToken = default)
        => new(CharacterCreationFoundationOutcomes.Blocked, null, [CharacterCreationCampaignExecutionContext.Blocker]);

    /// <summary>Consumes one computation under a freshly acquired owner lease and
    /// live Review grant. Rechecks inputs, captures and independently replays the
    /// selected witness, then re-observes store/source/campaign before issuing a draft.</summary>
    CharacterCreationFoundationResult<CharacterCreationCompletionDraftReview> CompleteDraftReviewWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationCompletionDraftComputation computation,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default)
        => new(CharacterCreationFoundationOutcomes.Blocked, null, [CharacterCreationCampaignExecutionContext.Blocker]);

    /// <summary>Exact committed recovery precedes live Apply admission for a new draft.</summary>
    CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> ApplyDraftWithCampaign(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionDraftApplyRequest request,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default)
        => CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationCampaignExecutionContext.Blocker);

    /// <summary>Read-only calculation for one exact confirmed save. No write or
    /// Apply authority; release Review admission before requesting fresh Apply.</summary>
    CharacterCreationFoundationResult<CharacterCreationCompletionDraftApplyComputation> PrepareDraftApplyWithCampaign(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionDraftApplyRequest request,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default)
        => new(CharacterCreationFoundationOutcomes.Blocked, null, [CharacterCreationCampaignExecutionContext.Blocker]);

    CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> ApplyCalculatedDraftWithCampaign(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionDraftApplyRequest request,
        CharacterCreationCompletionDraftApplyComputation computation,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default)
        => CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationCampaignExecutionContext.Blocker);

    CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> LookupDraft(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionDraftReceiptLookup request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationFinalizationBlockers.DraftAuthorityInvalid);
    }

    CharacterCreationFoundationResult<CharacterCreationCompletionApplyReview> Review(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationStartingCashChoice startingCash,
        CancellationToken cancellationToken = default);

    CharacterCreationFoundationResult<CharacterCreationFinalizationReceipt> Apply(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionApplyRequest request,
        CancellationToken cancellationToken = default);
    CharacterCreationFoundationResult<CharacterCreationStartingNuyenSource> LoadStartingCashWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationCampaignExecutionContext campaign,
        CancellationToken cancellationToken = default)
        => new(CharacterCreationFoundationOutcomes.Blocked, null, [CharacterCreationCampaignExecutionContext.Blocker]);

    CharacterCreationFoundationResult<CharacterCreationCompletionApplyReview> ReviewWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationStartingCashChoice startingCash,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default)
        => new(CharacterCreationFoundationOutcomes.Blocked, null, [CharacterCreationCampaignExecutionContext.Blocker]);

    CharacterCreationFoundationResult<CharacterCreationFinalizationReceipt> ApplyWithCampaign(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionApplyRequest request,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default)
        => CharacterCreationCompletionTransaction.Blocked(CharacterCreationCampaignExecutionContext.Blocker);
}
