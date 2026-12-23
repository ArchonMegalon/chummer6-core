using System.Runtime.CompilerServices;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Application.Owners;
using Calculation = Chummer.Application.Characters.CharacterCreationCompletionTransaction.ReviewCalculation;

namespace Chummer.Application.Characters;

public interface ICharacterCreationCampaignReviewedApply
{
    CharacterCreationFoundationResult<CharacterCreationFinalizationReceipt> ApplyReviewedWithCampaign(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionApplyReview review,
        CharacterCreationCompletionApplyRequest request, CharacterCreationCampaignExecutionContext campaign,
        CancellationToken cancellationToken = default);
}

public sealed partial class OwnerBoundCharacterCreationCompletionService : ICharacterCreationCampaignReviewedApply
{
    // One entry per live, successfully published Review. Nothing on the wire,
    // on disk or in a copy of the display can recover this private calculation.
    private sealed class PublishedReview(Calculation calculation, string digest)
    {
        internal Calculation Value { get; } = calculation;
        internal string Digest { get; } = digest;
    }

    private readonly ConditionalWeakTable<CharacterCreationCompletionApplyReview, PublishedReview> verifiedReviews = new();

    public CharacterCreationFoundationResult<CharacterCreationFinalizationReceipt> ApplyReviewedWithCampaign(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionApplyReview review,
        CharacterCreationCompletionApplyRequest request, CharacterCreationCampaignExecutionContext campaign,
        CancellationToken cancellationToken = default)
    {
        if (review is null || !verifiedReviews.TryGetValue(review, out var calculation) || !verifiedReviews.Remove(review))
            return CharacterCreationCompletionTransaction.Blocked(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        cancellationToken.ThrowIfCancellationRequested();
        if (campaign is null || campaign.Phase != CharacterCreationCampaignPhase.Apply
            || campaign.IsCalculationOnly || campaign.IsCommittedReplay || request is null
            || request.Proposal is not { PolicyRequirement: CharacterCreationPolicyRequirement.Complete,
                RuleSourceExecutionSchema: CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4 }
            || CharacterCreationFinalizationDigest.Compute(review) != calculation.Digest)
            return CharacterCreationCompletionTransaction.Blocked(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        return ApplyCore(expectedOwner, request, cancellationToken, campaign, calculation.Value);
    }
}
