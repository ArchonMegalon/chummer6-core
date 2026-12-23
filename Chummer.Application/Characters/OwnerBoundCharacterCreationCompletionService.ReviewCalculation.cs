using System.Text.Json;
using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>Computation alone never authorizes publication or a save.</summary>
public sealed class CharacterCreationCompletionReviewComputation
{
    private readonly object service;
    private CharacterCreationCompletionTransaction.ReviewCalculation? calculation;

    internal CharacterCreationCompletionReviewComputation(object service,
        CharacterCreationCompletionTransaction.ReviewCalculation calculation)
    {
        this.service = service;
        this.calculation = calculation;
    }

    internal CharacterCreationCompletionTransaction.ReviewCalculation? Take(object issuer)
    {
        var candidate = Interlocked.Exchange(ref calculation, null);
        return ReferenceEquals(service, issuer) ? candidate : null;
    }

    public override string ToString() => nameof(CharacterCreationCompletionReviewComputation);
}

public interface ICharacterCreationCampaignReviewCalculation
{
    CharacterCreationFoundationResult<CharacterCreationCompletionReviewComputation> PrepareCompletionReviewWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationStartingCashChoice startingCash,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default);

    CharacterCreationFoundationResult<CharacterCreationCompletionApplyReview> CompleteCompletionReviewWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationStartingCashChoice startingCash,
        CharacterCreationCompletionReviewComputation computation,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default);
}

public sealed partial class OwnerBoundCharacterCreationCompletionService : ICharacterCreationCampaignReviewCalculation
{
    public CharacterCreationFoundationResult<CharacterCreationCompletionReviewComputation> PrepareCompletionReviewWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationStartingCashChoice startingCash,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (campaign?.Phase != CharacterCreationCampaignPhase.Review)
            return new(CharacterCreationFoundationOutcomes.Blocked, null, [CharacterCreationCampaignExecutionContext.Blocker]);
        if ((expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return new(CharacterCreationFoundationOutcomes.Conflict, null, [CharacterCreationCompletionReviewSchemas.SnapshotConflict]);

        using (lease)
        {
            using var validation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
            if (!CharacterCreationCompletionTransaction.TryCalculateReview(store, lease, expectedOwner, workspaceId,
                    sourceResolver, characterQueries, proposal, startingCash, campaign, cancellationToken,
                    out var calculated, out var blockers) || calculated is null)
                return new(CharacterCreationFoundationOutcomes.Blocked, null, blockers.Count > 0
                    ? blockers.ToArray() : [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid]);
            cancellationToken.ThrowIfCancellationRequested();
            return new(CharacterCreationFoundationOutcomes.Success, new(this, calculated), []);
        }
    }

    public CharacterCreationFoundationResult<CharacterCreationCompletionApplyReview> CompleteCompletionReviewWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationStartingCashChoice startingCash,
        CharacterCreationCompletionReviewComputation computation,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default)
    {
        var calculated = computation?.Take(this);
        cancellationToken.ThrowIfCancellationRequested();
        if (campaign?.Phase != CharacterCreationCampaignPhase.Review)
            return Reject([CharacterCreationCampaignExecutionContext.Blocker]);
        if (calculated is null || (expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return new(CharacterCreationFoundationOutcomes.Conflict, null, [CharacterCreationCompletionReviewSchemas.SnapshotConflict]);

        using (lease)
        {
            using var validation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
            try
            {
                // Publication checks and returns the same privately detached request.
                var request = JsonSerializer.Deserialize<CharacterCreationCompletionReviewRequest>(
                    JsonSerializer.Serialize(proposal));
                if (request is null || startingCash is null)
                    return Reject([CharacterCreationCompletionReviewSchemas.RequestInvalid]);
                CharacterCreationCompletionTransaction.ReviewCalculation? verified = null;
                if (!CharacterCreationCompletionTransaction.TryPublishReview(store, lease, expectedOwner, workspaceId,
                        sourceResolver, characterQueries, request, startingCash, calculated, campaign, cancellationToken,
                        out _, out var projection, out var blockers, value => verified = value) || projection is null)
                    return Reject(blockers);
                cancellationToken.ThrowIfCancellationRequested();
                var review = new CharacterCreationCompletionApplyReview(request, projection);
                if (request.PolicyRequirement == CharacterCreationPolicyRequirement.Complete
                    && request.RuleSourceExecutionSchema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4)
                {
                    if (verified is null) return Reject([CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
                    verifiedReviews.Add(review, new PublishedReview(verified, CharacterCreationFinalizationDigest.Compute(review)));
                }
                return new(CharacterCreationFoundationOutcomes.Success, review, []);
            }
            catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
            {
                return Reject([CharacterCreationFinalizationBlockers.DraftAuthorityInvalid]);
            }
        }
    }
}
