using System.Text.Json;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public sealed partial class OwnerBoundCharacterCreationCompletionService
{
    public CharacterCreationFoundationResult<CharacterCreationStartingCashComputation> PrepareStartingCashWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationCampaignExecutionContext campaign,
        CancellationToken cancellationToken = default)
    {
        var result = LoadStartingCashValidated(expectedOwner, workspaceId, proposal, cancellationToken,
            campaign, out var computation, prepareCalculation: true);
        return new(result.Outcome,
            result is { Outcome: CharacterCreationFoundationOutcomes.Success, Value: not null, Blockers.Count: 0 }
                ? computation : null, result.Blockers);
    }

    public CharacterCreationFoundationResult<CharacterCreationStartingNuyenSource> CompleteStartingCashWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationStartingCashComputation computation, CharacterCreationCampaignExecutionContext campaign,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(computation);
        var calculated = computation.Take(this, expectedOwner, workspaceId);
        cancellationToken.ThrowIfCancellationRequested();
        if (campaign is null || campaign.Phase != CharacterCreationCampaignPhase.Review
            || campaign.IsCalculationOnly || campaign.IsCommittedReplay)
            return CashRejected(CharacterCreationCampaignExecutionContext.Blocker);
        if (calculated is null || !expectedOwner.IsValid
            || (expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                CharacterCreationFoundationOutcomes.Conflict);
        using (lease)
        using (CharacterCreationCompletionDraftTransaction.BeginValidationOperation())
        {
            try
            {
                if (store is OwnerBoundCreationWorkspaceStore or WorkspaceContinuationReadView)
                    return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                        CharacterCreationFoundationOutcomes.Conflict);
                var proposal = calculated.ReadRequest();
                var source = calculated.ReadStartingCash();
                if (!calculated.MatchesRequest(proposal)
                    || CharacterCreationFinalizationDigest.Compute(source) != calculated.StartingCashDigest)
                    return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                        CharacterCreationFoundationOutcomes.Conflict);
                var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, workspaceId,
                    reuseReadObservation: true);
                var read = view.Get(workspaceId);
                if (!read.Success || read.Value is not { } original || !calculated.MatchesOriginal(original))
                    return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                        CharacterCreationFoundationOutcomes.Conflict);
                if (!campaign.AuthorizesOriginal(expectedOwner.Owner.Value, original, proposal.CampaignAuthority,
                        CharacterCreationCampaignPhase.Review, cancellationToken))
                    return CashRejected(CharacterCreationCampaignExecutionContext.Blocker);
                var admitted = sourceResolver.ForCreationSourceExecution(proposal.RuleSourceExecutionSchema);
                if (admitted is null) return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
                using ICharacterSourceDataResolverOperationScope? scope =
                    (admitted as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
                ICharacterSourceDataResolver resolver = scope ?? admitted;
                if (!MatchesStartingCashCalculationInputs(calculated, resolver, original, proposal, cancellationToken))
                    return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                        CharacterCreationFoundationOutcomes.Conflict);
                if (!calculated.Reviewed.MatchesCurrentCampaign(campaign, cancellationToken))
                    return CashRejected(CharacterCreationCampaignExecutionContext.Blocker);

                // This new view really rereads the underlying store under the new
                // owner lease. Neither the preparation nor its read cache survives.
                var current = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, workspaceId).Get(workspaceId);
                if (!current.Success || current.Value is not { } after || !calculated.MatchesOriginal(after)
                    || !MatchesStartingCashCalculationInputs(calculated, resolver, after, proposal, cancellationToken))
                    return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                        CharacterCreationFoundationOutcomes.Conflict);
                cancellationToken.ThrowIfCancellationRequested();
                if (lease.Stamp != expectedOwner || !calculated.MatchesOriginal(after)
                    || !calculated.MatchesRequest(proposal))
                    return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                        CharacterCreationFoundationOutcomes.Conflict);
                if (!campaign.AuthorizesOriginal(expectedOwner.Owner.Value, after, proposal.CampaignAuthority,
                        CharacterCreationCampaignPhase.Review, cancellationToken))
                    return CashRejected(CharacterCreationCampaignExecutionContext.Blocker);
                return new(CharacterCreationFoundationOutcomes.Success, source, []);
            }
            catch (Exception error) when (IsStartingCashCalculationFailure(error))
            { return CashRejected(CharacterCreationFinalizationBlockers.StartingCashUnavailable); }
        }
    }

    // Keep source, review and reread checks shared between direct and split calls.
    private CharacterCreationFoundationResult<CharacterCreationStartingNuyenSource> LoadStartingCashValidated(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CancellationToken cancellationToken,
        CharacterCreationCampaignExecutionContext? campaign, out CharacterCreationStartingCashComputation? computation,
        bool prepareCalculation = false)
    {
        computation = null;
        ArgumentNullException.ThrowIfNull(proposal);
        cancellationToken.ThrowIfCancellationRequested();
        if (prepareCalculation && (campaign is null || campaign.Phase != CharacterCreationCampaignPhase.Review
            || campaign.IsCalculationOnly || campaign.IsCommittedReplay))
            return CashRejected(CharacterCreationCampaignExecutionContext.Blocker);
        if ((expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                CharacterCreationFoundationOutcomes.Conflict);
        using (lease)
        using (CharacterCreationCompletionDraftTransaction.BeginValidationOperation())
        {
            try
            {
                proposal = JsonSerializer.Deserialize<CharacterCreationCompletionReviewRequest>(JsonSerializer.Serialize(proposal))
                    ?? throw new InvalidDataException("Completion proposal could not be detached.");
                // Direct callers retain the original schema refusal precedence.
                var admitted = prepareCalculation ? null
                    : sourceResolver.ForCreationSourceExecution(proposal.RuleSourceExecutionSchema);
                if (!prepareCalculation && admitted is null)
                    return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
                using var directScope =
                    (admitted as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
                if (proposal.Selections is null)
                    return CashRejected(CharacterCreationCompletionReviewSchemas.RequestInvalid);
                if (prepareCalculation && store is (OwnerBoundCreationWorkspaceStore or WorkspaceContinuationReadView))
                    return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                        CharacterCreationFoundationOutcomes.Conflict);
                var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, workspaceId,
                    reuseReadObservation: true);
                var read = view.Get(workspaceId);
                if (!read.Success || read.Value is not { } original)
                    return CashRejected(CharacterCreationFinalizationBlockers.WorkspaceUnavailable);
                // Capture against the authenticated owner and actual original,
                // BEFORE resolver admission, operation scopes or expensive reads.
                var evaluationCampaign = prepareCalculation
                    ? campaign!.CaptureReviewCalculation(expectedOwner.Owner.Value, original,
                        proposal.CampaignAuthority, cancellationToken) : campaign;
                if (prepareCalculation && (evaluationCampaign is null || proposal.RuleSourceExecutionSchema is null
                    || proposal.CampaignAuthority?.RetainedIdentity.SourceDigest != proposal.RuleSourceCaptureDigest))
                    return CashRejected(CharacterCreationCampaignExecutionContext.Blocker);
                string? originalDigest = prepareCalculation
                    ? CharacterCreationStartingCashComputation.Calculation.ComputeOriginalDigest(original) : null;
                if (prepareCalculation)
                    admitted = sourceResolver.ForCreationSourceExecution(proposal.RuleSourceExecutionSchema);
                if (admitted is null) return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
                using var calculationScope = prepareCalculation
                    ? (admitted as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope() : null;
                ICharacterSourceDataResolver resolver = calculationScope ?? directScope ?? admitted;
                CharacterCreationRuleSourceCapture? sourceCapture = null;
                CharacterCreationRuleSourceExecutionContext? ruleSources = null;
                var loaded = OwnerBoundCharacterCreationCompletionReader.LoadForProposal(
                    view, resolver, characterQueries, new(workspaceId)
                        { IncludeKarmaPurchasePolicy = proposal.Selections.SkillKarmaPurchases is not null },
                    proposal, cancellationToken, captured: value =>
                    { sourceCapture = value; ruleSources = new(value, characterQueries, expectedOwner.Owner.Value, original); });
                if (loaded.Outcome != CharacterCreationFoundationOutcomes.Success || loaded.Value is not { } inputs)
                    return new(loaded.Outcome, null, loaded.Blockers);
                if (!MatchesStartingCashCampaign(evaluationCampaign, prepareCalculation, expectedOwner, original,
                        proposal, cancellationToken))
                    return CashRejected(CharacterCreationCampaignExecutionContext.Blocker);

                CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion? reviewed = null;
                CharacterCreationFoundationResult<CharacterCreationCompletionReview> evaluated;
                if (prepareCalculation)
                {
                    var calculationReview = CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion.Evaluate(
                        inputs, proposal, cancellationToken, ruleSources, evaluationCampaign);
                    reviewed = calculationReview.Value;
                    evaluated = new(calculationReview.Outcome, reviewed?.ReviewSnapshot, calculationReview.Blockers);
                }
                else
                    evaluated = CharacterCreationCompletionReviewService.Review(inputs, proposal, cancellationToken,
                        ruleSources, evaluationCampaign);
                if (evaluated.Outcome != CharacterCreationFoundationOutcomes.Success
                    || evaluated.Value is not { Lifestyles: { } lifestyles } review || review.Blockers.Count != 0)
                    return new(evaluated.Outcome, null, evaluated.Blockers);

                // Resolve the proposed, evaluated purchase, never the saved draft
                // or an invented intermediate selection/dice choice.
                Guid? sourceId = null;
                if (lifestyles.StartingLifestyleId is Guid selected)
                {
                    var rows = lifestyles.Lifestyles.Where(row => row.Configuration.LifestyleId == selected).Take(2).ToArray();
                    if (rows.Length != 1) return CashRejected(CharacterCreationFinalizationBlockers.StartingCashUnavailable);
                    var options = lifestyles.Authority.LifestyleOptions.Where(row =>
                        row.OptionId == rows[0].Configuration.BaseLifestyleOptionId).Take(2).ToArray();
                    if (options.Length != 1) return CashRejected(CharacterCreationFinalizationBlockers.StartingCashUnavailable);
                    sourceId = options[0].SourceId;
                }
                else if (lifestyles.Lifestyles.Count != 0)
                    return CashRejected(CharacterCreationFinalizationBlockers.StartingCashUnavailable);
                var context = resolver.TryCreateContext(original.Document.Content);
                if (context is null || !ResolveStartingCashCalculation(context, sourceId, out var source) || source is null
                    || !CharacterCreationFinalizationStartingCashRules.SourcesMatch(source, lifestyles.Authority))
                    return CashRejected(CharacterCreationFinalizationBlockers.StartingCashUnavailable);

                CharacterCreationStartingCashComputation.Calculation? calculated = null;
                if (prepareCalculation)
                {
                    if (sourceCapture is null || reviewed is null || !reviewed.MatchesRequest(proposal)
                        || sourceCapture.IntegrityDigest != proposal.RuleSourceCaptureDigest
                        || !CharacterCreationCompletionBootstrapSnapshot.TryCapture(context, original.Document.Content,
                            out var bootstrap))
                        return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                            CharacterCreationFoundationOutcomes.Conflict);
                    calculated = new(expectedOwner, workspaceId, originalDigest!, JsonSerializer.Serialize(proposal),
                        CharacterCreationFinalizationDigest.Compute(proposal), inputs.SnapshotDigest, bootstrap.SnapshotDigest,
                        sourceCapture.ComputePrivateInputsDigest(), sourceId, JsonSerializer.Serialize(source),
                        CharacterCreationFinalizationDigest.Compute(source), reviewed.DetachForContinuation());
                }
                cancellationToken.ThrowIfCancellationRequested();
                var current = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, workspaceId).Get(workspaceId);
                if (!current.Success || current.Value is not { } after
                    || after.Id != original.Id || after.ContentRevision != original.ContentRevision
                    || after.SavedRevision != original.SavedRevision || after.Document.Content != original.Document.Content
                    || after.Document.AuxiliaryStateDigest != original.Document.AuxiliaryStateDigest
                    || calculated is not null && !calculated.MatchesOriginal(after))
                    return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                        CharacterCreationFoundationOutcomes.Conflict);
                if (!ResolveStartingCashCalculation(context, sourceId, out var observed)
                    || observed?.AuthorityDigest != source.AuthorityDigest)
                    return CashRejected(CharacterCreationFinalizationBlockers.StartingCashUnavailable);
                if (inputs.EffectivePolicy is not null
                    && OwnerBoundCharacterCreationCompletionReader.LoadForProposal(
                        new WorkspaceContinuationReadView(after), resolver, characterQueries,
                        new(workspaceId) { IncludeKarmaPurchasePolicy = proposal.Selections.SkillKarmaPurchases is not null },
                        proposal, cancellationToken).Outcome != CharacterCreationFoundationOutcomes.Success)
                    return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                        CharacterCreationFoundationOutcomes.Conflict);
                if (calculated is not null && (!calculated.MatchesOriginal(original) || !calculated.MatchesRequest(proposal)
                    || !MatchesStartingCashCalculationInputs(calculated, resolver, after, proposal, cancellationToken)))
                    return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                        CharacterCreationFoundationOutcomes.Conflict);
                cancellationToken.ThrowIfCancellationRequested();
                if (!MatchesStartingCashCampaign(evaluationCampaign, prepareCalculation, expectedOwner, original,
                        proposal, cancellationToken))
                    return CashRejected(CharacterCreationCampaignExecutionContext.Blocker);
                if (calculated is not null)
                {
                    if (lease.Stamp != expectedOwner || !calculated.MatchesOriginal(after))
                        return CashRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                            CharacterCreationFoundationOutcomes.Conflict);
                    computation = new(this, calculated);
                }
                return new(CharacterCreationFoundationOutcomes.Success, source, []);
            }
            catch (Exception error) when (IsStartingCashCalculationFailure(error))
            { return CashRejected(CharacterCreationFinalizationBlockers.StartingCashUnavailable); }
        }
    }

    private static bool MatchesStartingCashCampaign(CharacterCreationCampaignExecutionContext? campaign,
        bool calculationOnly, OwnerContextStamp owner, WorkspaceStoredDocument original,
        CharacterCreationCompletionReviewRequest proposal, CancellationToken cancellationToken)
        => (proposal.CampaignAuthority is null) == (campaign is null)
            && (campaign is null || (calculationOnly
                ? campaign.MatchesCalculationOriginal(owner.Owner.Value, original, proposal.CampaignAuthority, cancellationToken)
                : campaign.AuthorizesOriginal(owner.Owner.Value, original, proposal.CampaignAuthority,
                    CharacterCreationCampaignPhase.Review, cancellationToken)));

    private static bool MatchesStartingCashCalculationInputs(CharacterCreationStartingCashComputation.Calculation calculated,
        ICharacterSourceDataResolver resolver, WorkspaceStoredDocument original,
        CharacterCreationCompletionReviewRequest proposal, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sources = CharacterCreationCompletionDraftReviewer.CaptureCurrentSources(resolver, original.Document.Content, proposal);
        var context = resolver.TryCreateContext(original.Document.Content);
        return sources is not null && sources.IntegrityDigest == proposal.RuleSourceCaptureDigest
            && sources.ComputePrivateInputsDigest() == calculated.PrivateInputsDigest
            && context is not null && CharacterCreationCompletionBootstrapSnapshot.TryCapture(context, original.Document.Content,
                out var bootstrap) && bootstrap.SnapshotDigest == calculated.BootstrapDigest
            && ResolveStartingCashCalculation(context, calculated.StartingLifestyleSourceId, out var cash) && cash is not null
            && CharacterCreationFinalizationDigest.Compute(cash) == calculated.StartingCashDigest;
    }

    private static bool ResolveStartingCashCalculation(ICharacterSourceDataContext context, Guid? sourceId,
        out CharacterCreationStartingNuyenSource? source)
        => sourceId is Guid id ? context.TryResolveCreationPriorityStartingNuyen(id, out source)
            : context.TryResolveCreationDefaultStartingNuyen(out source);

    private static bool IsStartingCashCalculationFailure(Exception error)
        => error is JsonException or ArgumentException or InvalidOperationException
            or IOException or UnauthorizedAccessException or System.Xml.XmlException or OverflowException or FormatException;
}
