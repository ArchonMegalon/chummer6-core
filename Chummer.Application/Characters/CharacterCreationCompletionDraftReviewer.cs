using System.Text.Json;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

// One canonical full Draft reviewer. Callers supply the actual live owner lease.
// No staged/relaxed assessment and no substitute owner accessor.
internal static class CharacterCreationCompletionDraftReviewer
{
    internal static CharacterCreationFoundationResult<CharacterCreationCompletionDraftReview> Review(
        IWorkspaceStore store, IOwnerContextLease lease, OwnerContextStamp expectedOwner,
        CharacterWorkspaceId workspaceId, ICharacterSourceDataResolver sourceResolver,
        ICharacterFileQueries characterQueries, CharacterCreationCompletionReviewRequest proposal,
        CancellationToken cancellationToken, CharacterCreationCampaignExecutionContext? campaign, string? retainedWorkspaceDigest = null)
    {
        var prepared = Prepare(store, lease, expectedOwner, workspaceId, sourceResolver, characterQueries,
            proposal, cancellationToken, campaign, retainedWorkspaceDigest);
        return prepared.Value is { } computation
            ? Complete(store, lease, expectedOwner, workspaceId, sourceResolver, characterQueries,
                proposal, computation, cancellationToken, campaign)
            : new(prepared.Outcome, null, prepared.Blockers);
    }

    // Private, detached computation only. No owner lease, resolver scope, campaign
    // grant or typed draft crosses the boundary. Completion observes them anew.
    internal sealed record Preparation(OwnerContextStamp Owner, CharacterWorkspaceId WorkspaceId,
        long ContentRevision, long SavedRevision, string Content, string? AuxiliaryStateDigest,
        string BootstrapDigest, string InputsDigest,
        CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion Reviewed,
        string? RetainedWorkspaceDigest)
    {
        internal Calculation? Computed { get; init; }
        internal bool Matches(WorkspaceStoredDocument value)
            => value.Id == WorkspaceId && value.ContentRevision == ContentRevision
                && value.SavedRevision == SavedRevision && value.Document.Content == Content
                && value.Document.AuxiliaryStateDigest == AuxiliaryStateDigest
                && (Computed is null || Computed.MatchesEnvelope(value.Document));
    }

    internal sealed record Calculation(CharacterCreationSelectedCompletionWitness Witness,
        CharacterCreationStartingNuyenSource StartingCash, string SourceInputsDigest,
        string RulesetId, int SchemaVersion, string PayloadKind, WorkspaceDocumentFormat Format)
    {
        internal bool MatchesEnvelope(WorkspaceDocument document) => document.RulesetId == RulesetId
            && document.SchemaVersion == SchemaVersion && document.PayloadKind == PayloadKind && document.Format == Format;
    }

    internal static CharacterCreationFoundationResult<Preparation> Prepare(
        IWorkspaceStore store, IOwnerContextLease lease, OwnerContextStamp expectedOwner,
        CharacterWorkspaceId workspaceId, ICharacterSourceDataResolver sourceResolver,
        ICharacterFileQueries characterQueries, CharacterCreationCompletionReviewRequest proposal,
        CancellationToken cancellationToken, CharacterCreationCampaignExecutionContext? campaign, string? retainedWorkspaceDigest = null)
    {
        if (lease.Stamp != expectedOwner)
            return PreparationRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        // Public Draft review starts its own operation at owner admission. A
        // nested attribute rebase already holds that same synchronous owner lease
        // and has replayed this exact history; join only its call-stack memo.
        // Store/source/campaign re-observation below still runs in full.
        using var validation = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        try
        {
            proposal = JsonSerializer.Deserialize<CharacterCreationCompletionReviewRequest>(JsonSerializer.Serialize(proposal))
                ?? throw new InvalidDataException("Completion proposal could not be detached.");
            if (proposal.Selections is null)
                return PreparationRejected(CharacterCreationCompletionReviewSchemas.RequestInvalid);
            var admitted = sourceResolver.ForCreationSourceExecution(proposal.RuleSourceExecutionSchema);
            if (admitted is null)
                return PreparationRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
            using ICharacterSourceDataResolverOperationScope? scope =
                (admitted as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
            ICharacterSourceDataResolver resolver = scope ?? admitted;
            var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, workspaceId,
                reuseReadObservation: true);
            // For a retained runner the store holds the live write-capable workspace lease
            // and passes a detached observation so domain previews can only read it.
            if (retainedWorkspaceDigest is not null
                ? store is not WorkspaceContinuationReadView || !CharacterCreationFinalizationDigest.IsCanonical(retainedWorkspaceDigest)
                : !view.SupportsWorkspaceAuxiliaryStateAtomicCommit)
                return PreparationRejected(CharacterCreationAttributesBlockers.PersistenceAuthorityRequired);
            var read = view.Get(workspaceId);
            if (!read.Success || read.Value is not { } original)
                return PreparationRejected(CharacterCreationFinalizationBlockers.WorkspaceUnavailable);
            if ((proposal.CampaignAuthority is null) != (campaign is null)
                || campaign is not null && (!campaign.AuthorizesOriginal(expectedOwner.Owner.Value, original,
                        proposal.CampaignAuthority, CharacterCreationCampaignPhase.Review, cancellationToken)
                    || proposal.RuleSourceExecutionSchema is null
                    || proposal.CampaignAuthority!.RetainedIdentity.SourceDigest != proposal.RuleSourceCaptureDigest))
                return PreparationRejected(CharacterCreationCampaignExecutionContext.Blocker);
            // Capture an authenticated observation for pure calculations. It cannot
            // authorize a draft or a write; Complete requires a new live admission.
            var calculationCampaign = campaign?.CaptureReviewCalculation(expectedOwner.Owner.Value,
                original, proposal.CampaignAuthority, cancellationToken);
            if (campaign is not null && calculationCampaign is null)
                return PreparationRejected(CharacterCreationCampaignExecutionContext.Blocker);
            CharacterCreationRuleSourceCapture? sourceCapture = null;
            CharacterCreationRuleSourceExecutionContext? ruleSources = null;
            // Saved-rule input identity includes the read-only Gear projection.
            // Use that same projection for both observations of a retained review.
            IWorkspaceStore inputView = retainedWorkspaceDigest is null ? view : store;
            var loaded = OwnerBoundCharacterCreationCompletionReader.LoadForProposal(inputView, resolver, characterQueries,
                new(workspaceId) { IncludeKarmaPurchasePolicy = proposal.Selections.SkillKarmaPurchases is not null },
                proposal, cancellationToken, captured: value =>
                { sourceCapture = value; ruleSources = new(value, characterQueries, expectedOwner.Owner.Value, original); });
            if (loaded.Outcome != CharacterCreationFoundationOutcomes.Success || loaded.Value is not { } inputs)
                return new(loaded.Outcome, null, loaded.Blockers);
            var context = resolver.TryCreateContext(original.Document.Content);
            if (context is null || !CharacterCreationCompletionBootstrapSnapshot.TryCapture(
                    context, original.Document.Content, out var bootstrap))
                return PreparationRejected(CharacterCreationFinalizationBlockers.DraftAuthorityInvalid);
            // Use the actual full review and selected witness. No alternate
            // pricing, invented intermediate draft or finalization projection.
            var evaluated = CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion.Evaluate(
                inputs, proposal, cancellationToken, ruleSources, calculationCampaign);
            if (evaluated.Outcome != CharacterCreationFoundationOutcomes.Success || evaluated.Value is not { } reviewed)
                return new(evaluated.Outcome, null, evaluated.Blockers);
            Calculation? computed = null;
            if (calculationCampaign is not null)
            {
                // Selected replay and full-review equality are still mandatory, but
                // both use the same immutable authenticated calculation inputs.
                var captured = reviewed.Capture(original, bootstrap, cancellationToken);
                if (captured.Outcome != CharacterCreationFoundationOutcomes.Success || captured.Value is not { } witness)
                    return new(captured.Outcome, null, captured.Blockers);
                var cash = CaptureStartingCash(sourceCapture, original, reviewed.ReviewSnapshot, proposal.RuleSourceExecutionSchema);
                if (sourceCapture is null || cash is null)
                    return PreparationRejected(CharacterCreationFinalizationBlockers.StartingCashUnavailable);
                computed = new(witness, cash, sourceCapture.ComputePrivateInputsDigest(), original.Document.RulesetId,
                    original.Document.SchemaVersion, original.Document.PayloadKind, original.Document.Format);
            }
            return new(CharacterCreationFoundationOutcomes.Success,
                new Preparation(expectedOwner, original.Id, original.ContentRevision, original.SavedRevision,
                    original.Document.Content, original.Document.AuxiliaryStateDigest, bootstrap.SnapshotDigest,
                    inputs.SnapshotDigest, reviewed.DetachForContinuation(), retainedWorkspaceDigest) { Computed = computed }, []);
        }
        catch (Exception error) when (IsMalformed(error))
        { return PreparationRejected(CharacterCreationFinalizationBlockers.DraftAuthorityInvalid); }
    }

    internal static CharacterCreationFoundationResult<CharacterCreationCompletionDraftReview> Complete(
        IWorkspaceStore store, IOwnerContextLease lease, OwnerContextStamp expectedOwner,
        CharacterWorkspaceId workspaceId, ICharacterSourceDataResolver sourceResolver,
        ICharacterFileQueries characterQueries, CharacterCreationCompletionReviewRequest proposal,
        Preparation preparation, CancellationToken cancellationToken, CharacterCreationCampaignExecutionContext? campaign)
    {
        if (lease.Stamp != expectedOwner || preparation.Owner != expectedOwner || preparation.WorkspaceId != workspaceId)
            return DraftRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                CharacterCreationFoundationOutcomes.Conflict);
        using var validation = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            proposal = JsonSerializer.Deserialize<CharacterCreationCompletionReviewRequest>(JsonSerializer.Serialize(proposal))
                ?? throw new InvalidDataException("Completion proposal could not be detached.");
            var admitted = sourceResolver.ForCreationSourceExecution(proposal.RuleSourceExecutionSchema);
            if (admitted is null || !preparation.Reviewed.MatchesRequest(proposal))
                return DraftRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                    CharacterCreationFoundationOutcomes.Conflict);
            using ICharacterSourceDataResolverOperationScope? scope =
                (admitted as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
            ICharacterSourceDataResolver resolver = scope ?? admitted;
            var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, workspaceId,
                reuseReadObservation: true);
            var retainedWorkspaceDigest = preparation.RetainedWorkspaceDigest;
            if (retainedWorkspaceDigest is not null
                ? store is not WorkspaceContinuationReadView || !CharacterCreationFinalizationDigest.IsCanonical(retainedWorkspaceDigest)
                : !view.SupportsWorkspaceAuxiliaryStateAtomicCommit)
                return DraftRejected(CharacterCreationAttributesBlockers.PersistenceAuthorityRequired);
            var read = view.Get(workspaceId);
            if (!read.Success || read.Value is not { } original || !preparation.Matches(original))
                return DraftRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                    CharacterCreationFoundationOutcomes.Conflict);
            if ((proposal.CampaignAuthority is null) != (campaign is null)
                || campaign is not null && (!campaign.AuthorizesOriginal(expectedOwner.Owner.Value, original,
                        proposal.CampaignAuthority, CharacterCreationCampaignPhase.Review, cancellationToken)
                    || proposal.RuleSourceExecutionSchema is null
                    || proposal.CampaignAuthority!.RetainedIdentity.SourceDigest != proposal.RuleSourceCaptureDigest))
                return DraftRejected(CharacterCreationCampaignExecutionContext.Blocker);
            if (preparation.Computed is { } computed)
            {
                // Observe actual current source bytes, not a cached review or a
                // caller digest. Equal original XML/auxiliary state and complete
                // captured sources reproduce the deterministic input calculation.
                var currentCapture = CaptureCurrentSources(resolver, original.Document.Content, proposal);
                var publicationContext = resolver.TryCreateContext(original.Document.Content);
                if (currentCapture is null
                    || currentCapture.IntegrityDigest != proposal.RuleSourceCaptureDigest
                    || currentCapture.ComputePrivateInputsDigest() != computed.SourceInputsDigest
                    || publicationContext is null || !CharacterCreationCompletionBootstrapSnapshot.TryCapture(
                        publicationContext, original.Document.Content, out var publicationBootstrap)
                    || publicationBootstrap.SnapshotDigest != preparation.BootstrapDigest)
                    return DraftRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                        CharacterCreationFoundationOutcomes.Conflict);
                // Check the fresh campaign projection of the complete assessment;
                // no row or blocker is removed or replaced to obtain eligibility.
                if (!preparation.Reviewed.MatchesCurrentCampaign(campaign, cancellationToken))
                    return DraftRejected(CharacterCreationCampaignExecutionContext.Blocker);
                var finalView = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, workspaceId,
                    reuseReadObservation: true);
                var final = finalView.Get(workspaceId);
                if (!final.Success || final.Value is not { } publicationOriginal || !preparation.Matches(publicationOriginal))
                    return DraftRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                        CharacterCreationFoundationOutcomes.Conflict);
                var publication = Publish(expectedOwner, workspaceId, publicationOriginal, preparation.InputsDigest,
                    publicationBootstrap.SnapshotDigest, computed.Witness, preparation.Reviewed.ReviewSnapshot,
                    preparation.RetainedWorkspaceDigest);
                cancellationToken.ThrowIfCancellationRequested();
                if (campaign is null || campaign.IsCalculationOnly
                    || !campaign.AuthorizesOriginal(expectedOwner.Owner.Value, publicationOriginal,
                        proposal.CampaignAuthority, CharacterCreationCampaignPhase.Review, cancellationToken))
                    return DraftRejected(CharacterCreationCampaignExecutionContext.Blocker);
                return publication;
            }
            CharacterCreationRuleSourceExecutionContext? ruleSources = null;
            IWorkspaceStore inputView = retainedWorkspaceDigest is null ? view : store;
            var loaded = OwnerBoundCharacterCreationCompletionReader.LoadForProposal(inputView, resolver, characterQueries,
                new(workspaceId) { IncludeKarmaPurchasePolicy = proposal.Selections.SkillKarmaPurchases is not null },
                proposal, cancellationToken, captured: value => ruleSources = new(value, characterQueries, expectedOwner.Owner.Value, original));
            if (loaded.Outcome != CharacterCreationFoundationOutcomes.Success || loaded.Value is not { } inputs)
                return new(loaded.Outcome, null, loaded.Blockers);
            var context = resolver.TryCreateContext(original.Document.Content);
            if (inputs.SnapshotDigest != preparation.InputsDigest
                || context is null || !CharacterCreationCompletionBootstrapSnapshot.TryCapture(
                    context, original.Document.Content, out var bootstrap)
                || bootstrap.SnapshotDigest != preparation.BootstrapDigest)
                return DraftRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                    CharacterCreationFoundationOutcomes.Conflict);
            var reviewed = preparation.Reviewed;
            var captured = reviewed.CaptureCurrent(original, bootstrap, inputs, proposal, ruleSources, campaign, cancellationToken);
            if (captured.Outcome != CharacterCreationFoundationOutcomes.Success || captured.Value is not { } witness)
                return new(captured.Outcome, null, captured.Blockers);

            // The initial read is deliberately coherent and cached. Re-observe
            // the real store and source after selected replay before publishing.
            var currentView = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, workspaceId,
                reuseReadObservation: true);
            var current = currentView.Get(workspaceId);
            if (!current.Success || current.Value is not { } observed
                || observed.Id != original.Id || observed.ContentRevision != original.ContentRevision
                || observed.SavedRevision != original.SavedRevision
                || observed.Document.Content != original.Document.Content
                || observed.Document.AuxiliaryStateDigest != original.Document.AuxiliaryStateDigest)
                return DraftRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                    CharacterCreationFoundationOutcomes.Conflict);
            IWorkspaceStore currentInputView = retainedWorkspaceDigest is null ? currentView : new WorkspaceContinuationReadView(expectedOwner.Owner, observed);
            var reloaded = OwnerBoundCharacterCreationCompletionReader.LoadForProposal(currentInputView, resolver, characterQueries,
                new(workspaceId) { IncludeKarmaPurchasePolicy = proposal.Selections.SkillKarmaPurchases is not null },
                proposal, cancellationToken);
            var currentContext = resolver.TryCreateContext(observed.Document.Content);
            if (reloaded.Outcome != CharacterCreationFoundationOutcomes.Success
                || reloaded.Value?.SnapshotDigest != inputs.SnapshotDigest
                || currentContext is null || !CharacterCreationCompletionBootstrapSnapshot.TryCapture(
                    currentContext, observed.Document.Content, out var currentBootstrap)
                || currentBootstrap.SnapshotDigest != bootstrap.SnapshotDigest)
                return DraftRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                    CharacterCreationFoundationOutcomes.Conflict);
            cancellationToken.ThrowIfCancellationRequested();
            if (campaign is not null && !campaign.AuthorizesOriginal(expectedOwner.Owner.Value, observed,
                    proposal.CampaignAuthority, CharacterCreationCampaignPhase.Review, cancellationToken))
                return DraftRejected(CharacterCreationCampaignExecutionContext.Blocker);
            return Publish(expectedOwner, workspaceId, original, inputs.SnapshotDigest, bootstrap.SnapshotDigest,
                witness, reviewed.ReviewSnapshot, retainedWorkspaceDigest);
        }
        catch (Exception error) when (IsMalformed(error))
        { return DraftRejected(CharacterCreationFinalizationBlockers.DraftAuthorityInvalid); }
    }

    private static CharacterCreationFoundationResult<CharacterCreationCompletionDraftReview> Publish(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId, WorkspaceStoredDocument original,
        string inputsDigest, string bootstrapDigest, CharacterCreationSelectedCompletionWitness witness,
        CharacterCreationCompletionReview review, string? retainedWorkspaceDigest)
    {
            string authorityDigest = CharacterCreationFinalizationDigest.Compute(new
            {
                Schema = CharacterCreationCompletionDraftReview.SchemaV1,
                SnapshotDigest = inputsDigest, BootstrapDigest = bootstrapDigest, witness.WitnessDigest
            });
            var binding = new CharacterCreationFinalizationBinding(workspaceId, original.ContentRevision,
                original.SavedRevision, CharacterCreationFinalizationDigest.ComputeUtf8(original.Document.Content),
                original.Document.AuxiliaryStateDigest, witness.Skills.PrerequisiteDraft.BuildMethod, authorityDigest);
            var result = new CharacterCreationCompletionDraftReview(CharacterCreationCompletionDraftReview.SchemaV1,
                binding, review, witness.WitnessDigest, string.Empty) { OwnerScopeDigest = CharacterCreationFinalizationDigest.Compute(expectedOwner.Owner),
                OwnerStampDigest = CharacterCreationFinalizationDigest.Compute(expectedOwner), RetainedWorkspaceDigest = retainedWorkspaceDigest };
            result = result with { DraftReviewDigest = CharacterCreationCompletionDraftReviewRules.ComputeDigest(result) };
            return new(CharacterCreationFoundationOutcomes.Success, result, []);
    }

    internal static CharacterCreationRuleSourceCapture? CaptureCurrentSources(ICharacterSourceDataResolver resolver,
        string xml, CharacterCreationCompletionReviewRequest request)
    {
        if (resolver is not ICharacterCreationRuleSourceCapture producer) return null;
        CharacterCreationRuleSourceCapture? capture;
        bool ok = request.SourcebookSelection is not null
            ? OwnerBoundCharacterCreationCompletionReader.TryCaptureCompletionSourcebooks(producer,
                xml, request.RuleSourceExecutionSchema!, request.Selections.Vehicles is not null,
                request.RuleSourceCaptureDigest, out capture)
            : producer.TryCaptureRuleSources(xml, out capture);
        return ok && capture is not null && capture.MatchesOriginalCharacter(xml)
            && capture.SourcebookSelection == request.SourcebookSelection ? capture : null;
    }

    private static CharacterCreationStartingNuyenSource? CaptureStartingCash(CharacterCreationRuleSourceCapture? capture,
        WorkspaceStoredDocument original, CharacterCreationCompletionReview review, string? sourceSchema)
    {
        if (review.Blockers.Count != 0 || review.Lifestyles is not { } lifestyles) return null;
        Guid? sourceId = null;
        if (lifestyles.StartingLifestyleId is Guid selected)
        {
            var rows = lifestyles.Lifestyles.Where(row => row.Configuration.LifestyleId == selected).Take(2).ToArray();
            if (rows.Length != 1) return null;
            var options = lifestyles.Authority.LifestyleOptions.Where(row => row.OptionId == rows[0].Configuration.BaseLifestyleOptionId).Take(2).ToArray();
            if (options.Length != 1) return null;
            sourceId = options[0].SourceId;
        }
        else if (lifestyles.Lifestyles.Count != 0) return null;
        var context = capture?.CreateExecutionResolution(sourceSchema)?.Resolver.TryCreateContext(original.Document.Content);
        if (context is null) return null;
        CharacterCreationStartingNuyenSource? source;
        bool ok = sourceId is Guid id ? context.TryResolveCreationPriorityStartingNuyen(id, out source)
            : context.TryResolveCreationDefaultStartingNuyen(out source);
        return ok && source is not null && CharacterCreationFinalizationStartingCashRules.SourcesMatch(source, lifestyles.Authority)
            ? source : null;
    }

    private static bool IsMalformed(Exception error)
        => error is JsonException or ArgumentException or InvalidOperationException
            or IOException or UnauthorizedAccessException or System.Xml.XmlException or OverflowException or FormatException;

    private static CharacterCreationFoundationResult<Preparation> PreparationRejected(
        string blocker, string outcome = CharacterCreationFoundationOutcomes.Blocked)
        => new(outcome, null, [blocker]);

    private static CharacterCreationFoundationResult<CharacterCreationCompletionDraftReview> DraftRejected(
        string blocker, string outcome = CharacterCreationFoundationOutcomes.Blocked)
        => new(outcome, null, [blocker]);
}
