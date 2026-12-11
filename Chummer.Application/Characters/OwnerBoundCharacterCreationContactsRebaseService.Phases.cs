using System.Security.Cryptography;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public sealed partial class OwnerBoundCharacterCreationContactsRebaseService
{
    // The native adapter signs a short-lived operation for each phase. Calculations
    // may outlive that operation; the existing reviewer captures comparison data,
    // then requires fresh admission before publication or an atomic write.
    public CharacterCreationFoundationResult<CharacterCreationContactsRebasePreparation> PrepareRebaseReview(
        OwnerContextStamp owner, CharacterCreationContactsRebasePreparation preparation,
        ICharacterCreationCampaignAuthority authority, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var data = preparation.Take(this, owner);
        if (data is null || data.Computation is not null
            || !OwnerContextAdmission.TryAcquire(ownerContext, owner, out var lease))
            return RebaseRejected<CharacterCreationContactsRebasePreparation>(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        using (lease)
        using (CharacterCreationCompletionDraftTransaction.BeginValidationOperation())
        {
            try
            {
                var campaign = CharacterCreationCampaignExecutionContext.Capture(authority, CharacterCreationCampaignPhase.Review, ct);
                var proposal = data.Proposal with { CampaignAuthority = campaign.Binding };
                using var replacement = CharacterCreationContactsReplacementExecution.EnterLive(
                    lease, owner, data.Original, data.Inputs, proposal);
                var result = CharacterCreationCompletionDraftReviewer.Prepare(store, lease, owner, data.Original.Id,
                    sourceResolver, queries, proposal, ct, campaign);
                return new(result.Outcome, result.Value is { } computed && result.Blockers.Count == 0
                    ? new(data with { Proposal = proposal, Computation = new(this, computed) }) : null, result.Blockers);
            }
            catch (Exception error) when (RebaseFailure(error))
            { return RebaseRejected<CharacterCreationContactsRebasePreparation>(CharacterCreationCompletionReviewSchemas.SnapshotConflict); }
        }
    }

    public CharacterCreationFoundationResult<CharacterCreationContactsRebasePreview> CompleteRebase(
        OwnerContextStamp owner, CharacterCreationContactsRebasePreparation preparation,
        ICharacterCreationCampaignAuthority authority, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var data = preparation.Take(this, owner);
        var computed = data?.Computation?.Take(this, owner, data.Original.Id);
        if (data is null || computed is null
            || !OwnerContextAdmission.TryAcquire(ownerContext, owner, out var lease))
            return RebaseRejected<CharacterCreationContactsRebasePreview>(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        using (lease)
        using (CharacterCreationCompletionDraftTransaction.BeginValidationOperation())
        {
            try
            {
                var campaign = CharacterCreationCampaignExecutionContext.Capture(authority, CharacterCreationCampaignPhase.Review, ct);
                using var replacement = CharacterCreationContactsReplacementExecution.EnterLive(
                    lease, owner, data.Original, data.Inputs, data.Proposal);
                var result = CharacterCreationCompletionDraftReviewer.Complete(store, lease, owner, data.Original.Id,
                    sourceResolver, queries, data.Proposal, computed, ct, campaign);
                return new(result.Outcome, result.Value is { } review && result.Blockers.Count == 0
                    ? new(owner, review, data.Contact, data.Original, data.Inputs) : null, result.Blockers);
            }
            catch (Exception error) when (RebaseFailure(error))
            { return RebaseRejected<CharacterCreationContactsRebasePreview>(CharacterCreationCompletionReviewSchemas.SnapshotConflict); }
        }
    }

    public CharacterCreationFoundationResult<CharacterCreationCompletionDraftApplyComputation> PrepareConfirmRebase(
        OwnerContextStamp owner, CharacterCreationContactsRebasePreview preview, string key,
        bool explicitlyConfirmed, ICharacterCreationCampaignAuthority authority, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var command = preview.Command(key, explicitlyConfirmed);
        if (preview.Owner != owner || !CharacterCreationCompletionDraftTransaction.IsConfirmed(command)
            || !OwnerContextAdmission.TryAcquire(ownerContext, owner, out var lease))
            return RebaseRejected<CharacterCreationCompletionDraftApplyComputation>(CharacterCreationFinalizationBlockers.ExplicitConfirmationRequired);
        using (lease)
        using (CharacterCreationCompletionDraftTransaction.BeginValidationOperation())
        {
            try
            {
                var campaign = CharacterCreationCampaignExecutionContext.Capture(authority, CharacterCreationCampaignPhase.Review, ct);
                var view = new OwnerBoundCreationWorkspaceStore(store, lease, owner, preview.Original.Id, reuseReadObservation: true);
                var read = view.Get(preview.Original.Id);
                if (!read.Success || read.Value is not { } original)
                    return RebaseRejected<CharacterCreationCompletionDraftApplyComputation>(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
                var calculation = campaign.CaptureReviewCalculation(owner.Owner.Value, original,
                    command.Review.Review.Request.CampaignAuthority, ct);
                if (calculation is null)
                    return RebaseRejected<CharacterCreationCompletionDraftApplyComputation>(CharacterCreationCampaignExecutionContext.Blocker);
                using var replacementScope = CharacterCreationContactsReplacementExecution.EnterLive(
                    lease, owner, original, preview.Inputs, command.Review.Review.Request);
                string? sources = null;
                if (!CharacterCreationCompletionDraftTransaction.TryBuildCore(view, owner.Owner, original,
                    sourceResolver, queries, command, calculation, ct, out var replacement, out var receipt, captured =>
                    {
                        byte[] bytes = captured.ExportPrivateInputs();
                        try { sources = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)); }
                        finally { CryptographicOperations.ZeroMemory(bytes); }
                    }, null, null, calculationOnly: true) || sources is null)
                    return RebaseRejected<CharacterCreationCompletionDraftApplyComputation>(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
                return new(CharacterCreationFoundationOutcomes.Success,
                    new(this, owner, command, original, replacement!, receipt!, sources), []);
            }
            catch (Exception error) when (RebaseFailure(error))
            { return RebaseRejected<CharacterCreationCompletionDraftApplyComputation>(CharacterCreationCompletionReviewSchemas.SnapshotConflict); }
        }
    }

    public CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> ConfirmRebasePrepared(
        OwnerContextStamp owner, CharacterCreationContactsRebasePreview preview, string key, bool explicitlyConfirmed,
        CharacterCreationCompletionDraftApplyComputation computation, ICharacterCreationCampaignAuthority authority,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var command = preview.Command(key, explicitlyConfirmed);
        if (preview.Owner != owner || !CharacterCreationCompletionDraftTransaction.IsConfirmed(command)
            || !OwnerContextAdmission.TryAcquire(ownerContext, owner, out var lease))
            return RebaseRejected<CharacterCreationCompletionDraftReceipt>(CharacterCreationFinalizationBlockers.ExplicitConfirmationRequired);
        using (lease)
        using (CharacterCreationCompletionDraftTransaction.BeginValidationOperation())
        {
            try
            {
                var view = new OwnerBoundCreationWorkspaceStore(store, lease, owner, command.Review.Binding.WorkspaceId);
                var replay = view.LookupCompletionDraftReceipt(owner.Owner,
                    CharacterCreationCompletionDraftTransaction.LookupRequest(command), ct);
                if (replay.Value is not null || replay.Blockers.Contains(CharacterCreationFinalizationBlockers.IdempotencyConflict))
                    return replay;
                var calculated = computation.Take(this, owner, command);
                if (calculated is null)
                    return RebaseRejected<CharacterCreationCompletionDraftReceipt>(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
                var campaign = CharacterCreationCampaignExecutionContext.Capture(authority, CharacterCreationCampaignPhase.Apply, ct)
                    .WithDraftCalculation(calculated);
                var admitted = sourceResolver.ForCreationSourceExecution(command.Review.Review.Request.RuleSourceExecutionSchema);
                if (admitted is null)
                    return RebaseRejected<CharacterCreationCompletionDraftReceipt>(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
                using var scope = (admitted as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
                ICharacterSourceDataResolver resolver = scope ?? admitted;
                using var replacement = CharacterCreationContactsReplacementExecution.EnterLive(
                    lease, owner, preview.Original, preview.Inputs, command.Review.Review.Request);
                // The normal atomic store still checks actual owner/revision, complete
                // original bytes, captured sources and current Apply campaign admission
                // at both commit fences. The computation is not a permission grant.
                return ((ICharacterCreationCompletionDraftAtomicCommitCapability)view).CommitCompletionDraft(
                    owner.Owner, command, resolver, queries, campaign, ct);
            }
            catch (Exception error) when (RebaseFailure(error))
            { return RebaseRejected<CharacterCreationCompletionDraftReceipt>(CharacterCreationCompletionReviewSchemas.SnapshotConflict); }
        }
    }
}
