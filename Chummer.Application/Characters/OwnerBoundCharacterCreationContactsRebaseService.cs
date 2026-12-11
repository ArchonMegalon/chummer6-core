using System.Text.Json;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public sealed partial class OwnerBoundCharacterCreationContactsRebaseService(
    IWorkspaceStore store, IOwnerContextAccessor ownerContext,
    ICharacterSourceDataResolver sourceResolver, ICharacterFileQueries queries)
{
    public const string NotApplicable = "creation-contacts-whole-proposal-not-applicable";

    // Loading exposes editable fields, not authority to commit. Preview and Confirm
    // each require live campaign admission as well as a fresh owner/source capture.
    public CharacterCreationContactResult<CharacterCreationContactsState> Load(
        OwnerContextStamp expectedOwner, CharacterCreationContactsLoadRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return new(CharacterCreationContactOutcomes.Conflict, null, [CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
        using (lease)
        using (CharacterCreationCompletionDraftTransaction.BeginValidationOperation())
        {
            try
            {
                var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, request.WorkspaceId);
                var read = view.Get(request.WorkspaceId);
                if (!read.Success || read.Value is not { } original)
                    return new(CharacterCreationContactOutcomes.Unavailable, null, [CharacterCreationContactsBlockers.AuthorityUnavailable]);
                if (original.Document.AuxiliaryState.CharacterCreationCompletionDrafts is not { Count: > 0 } ledger
                    || ledger[^1].Baseline.Review.Review.Request.CompleteAssessmentSchema != CharacterCreationCompleteAssessment.SchemaV4)
                    return new(NotApplicable, null, []);
                var admitted = sourceResolver.ForCreationSourceExecution(ledger[^1].Baseline.Review.Review.Request.RuleSourceExecutionSchema);
                if (admitted is null) return new(CharacterCreationContactOutcomes.Blocked, null, [CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
                using var scope = (admitted as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
                ICharacterSourceDataResolver resolver = scope ?? admitted;
                var loaded = LoadRebaseInputs(view, resolver, queries, original, cancellationToken);
                if (loaded.Value is not { CompositeBaseline: not null } inputs || loaded.Blockers.Count != 0)
                    return new(loaded.Outcome, null, loaded.Blockers);
                // OwnerBoundCreationWorkspaceStore translates its local-call scope
                // through the acquired lease, just like Contacts.InvokeOwner.
                return new CharacterCreationContactsService(view, resolver, queries).ProjectState(OwnerScope.LocalSingleUser, original, inputs);
            }
            catch (Exception error) when (RebaseFailure(error))
            { return new(CharacterCreationContactOutcomes.Conflict, null, [CharacterCreationCompletionReviewSchemas.SnapshotConflict]); }
        }
    }

    public CharacterCreationFoundationResult<CharacterCreationContactsRebasePreview> PreviewRebase(
        OwnerContextStamp expectedOwner, CharacterCreationContactPreviewRequest request, ICharacterCreationCampaignAuthority authority,
        CancellationToken cancellationToken = default)
        => PreviewRebaseCore(expectedOwner, request, authority, false, out _, cancellationToken);

    public CharacterCreationFoundationResult<CharacterCreationContactsRebasePreparation> PrepareRebase(
        OwnerContextStamp expectedOwner, CharacterCreationContactPreviewRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = PreviewRebaseCore(expectedOwner, request, null, true, out var preparation, cancellationToken);
        return new(result.Outcome, preparation, result.Blockers);
    }

    private CharacterCreationFoundationResult<CharacterCreationContactsRebasePreview> PreviewRebaseCore(
        OwnerContextStamp expectedOwner, CharacterCreationContactPreviewRequest request, ICharacterCreationCampaignAuthority? authority,
        bool prepareOnly, out CharacterCreationContactsRebasePreparation? preparation, CancellationToken cancellationToken)
    {
        preparation = null;
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        // Detach before callbacks. Missing rows preserve current allocations; explicit
        // zero is a requested replacement and remains subject to Finish preservation.
        try { request = JsonSerializer.Deserialize<CharacterCreationContactPreviewRequest>(JsonSerializer.Serialize(request))!; }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        { return RebaseRejected<CharacterCreationContactsRebasePreview>(CharacterCreationCompletionReviewSchemas.RequestInvalid); }
        if (request?.Binding is null || request.Edit is null)
            return RebaseRejected<CharacterCreationContactsRebasePreview>(CharacterCreationCompletionReviewSchemas.RequestInvalid);
        if ((expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return RebaseRejected<CharacterCreationContactsRebasePreview>(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        using (lease)
        using (CharacterCreationCompletionDraftTransaction.BeginValidationOperation())
        {
            try
            {
                using var scope = (sourceResolver as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
                ICharacterSourceDataResolver resolver = scope ?? sourceResolver;
                var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner,
                    request.Binding.WorkspaceId, reuseReadObservation: true);
                var read = view.Get(request.Binding.WorkspaceId);
                if (!read.Success || read.Value is not { } original
                    || original.Document.AuxiliaryState.CharacterCreationCompletionDrafts is not { Count: > 0 } ledger)
                    return RebaseRejected<CharacterCreationContactsRebasePreview>(CharacterCreationFinalizationBlockers.DraftAuthorityInvalid);
                CharacterCreationRuleSourceCapture? capture = null;
                var loaded = LoadRebaseInputs(view, resolver, queries, original, cancellationToken, value => capture = value);
                if (loaded.Value is not { CompositeBaseline: { } baseline } inputs || loaded.Blockers.Count != 0)
                    return new(loaded.Outcome, null, loaded.Blockers);
                var projected = new CharacterCreationContactsService(view, resolver, queries)
                    .ProjectRebaseEdit(OwnerScope.LocalSingleUser, original, inputs, request);
                if (projected.Value is not { CanConfirm: true, WritePlan.PendingDraft: { } pending } contact
                    || projected.Blockers.Count != 0)
                    return new(projected.Outcome, null, projected.Blockers);
                var campaign = authority is null ? null : CharacterCreationCampaignExecutionContext.Capture(authority, CharacterCreationCampaignPhase.Review, cancellationToken);
                var currentRequest = ledger[^1].Baseline.Review.Review.Request with
                {
                    InputsSnapshotDigest = inputs.SnapshotDigest, Selections = baseline.Selections,
                    AttributesReplacement = null, ContactsReplacement = null,
                    EffectivePolicyDigest = inputs.EffectivePolicy!.PolicyDigest,
                    RuleSourceCaptureDigest = inputs.RuleSourceCaptureDigest,
                    SourcebookSelection = inputs.SourcebookSelection, CampaignAuthority = campaign?.Binding ?? ledger[^1].Baseline.Review.Review.Request.CampaignAuthority
                };
                var selections = baseline.Selections with { Contacts = pending.Contacts };
                if (selections.Vehicles is { } vehicles)
                {
                    // Same renewal as ObserveCompositeWithSources: retain every
                    // vehicle choice, renew only its revision-bound observation.
                    var execution = capture is null ? null : new CharacterCreationRuleSourceExecutionContext(
                        capture, queries, expectedOwner.Owner.Value, original);
                    if (vehicles.OwnerId != expectedOwner.Owner.Value
                        || execution?.ObserveCompletionVehicles(inputs, currentRequest, expectedOwner.Owner.Value, cancellationToken) is not { } fresh)
                        return RebaseRejected<CharacterCreationContactsRebasePreview>(CharacterCreationVehicleCompletionBlockers.Authority);
                    selections = selections with { Vehicles = vehicles with { ObservationDigest = fresh.ObservationDigest } };
                }
                var intent = new CharacterCreationContactsReplacementIntent(
                    CharacterCreationContactsReplacementIntent.SchemaV1, inputs.Skills.Attributes.Binding,
                    CharacterCreationFinalizationDigest.Compute(expectedOwner.Owner),
                    CharacterCreationFinalizationDigest.Compute(expectedOwner), inputs.SnapshotDigest,
                    CharacterCreationFinalizationDigest.Compute(baseline.Selections),
                    CharacterCreationFinalizationDigest.Compute(selections), selections.Contacts);
                var proposal = ledger[^1].Baseline.Review.Review.Request with
                {
                    InputsSnapshotDigest = inputs.SnapshotDigest, Selections = selections, AttributesReplacement = null, ContactsReplacement = intent,
                    EffectivePolicyDigest = inputs.EffectivePolicy!.PolicyDigest,
                    PolicyConsumptionSchema = CharacterCreationPolicyConsumption.SchemaV1,
                    CompleteAssessmentSchema = CharacterCreationCompleteAssessment.SchemaV4,
                    OriginalCharacterExecutionSchema = CharacterCreationCompletionReviewSchemas.OriginalCharacterExecutionV1,
                    RuleSourceExecutionSchema = inputs.RuleSourceExecutionSchema,
                    RuleSourceCaptureDigest = inputs.RuleSourceCaptureDigest,
                    SourcebookSelection = inputs.RuleSourceExecutionSchema is (CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV3 or CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4)
                        ? inputs.SourcebookSelection : ledger[^1].Baseline.Review.Review.Request.SourcebookSelection, CampaignAuthority = campaign?.Binding ?? ledger[^1].Baseline.Review.Review.Request.CampaignAuthority
                };
                if (prepareOnly)
                {
                    // Detached selection data only; no review or write capability.
                    // Native signing begins after this source/owner operation ends.
                    preparation = new(new(this, expectedOwner, original, inputs, proposal, contact, null));
                    return new(CharacterCreationFoundationOutcomes.Success, null, []);
                }
                using var replacement = CharacterCreationContactsReplacementExecution.EnterLive(
                    lease, expectedOwner, original, inputs, proposal);
                var reviewed = CharacterCreationCompletionDraftReviewer.Review(store, lease, expectedOwner,
                    original.Id, sourceResolver, queries, proposal, cancellationToken, campaign);
                return reviewed.Value is { } review && reviewed.Blockers.Count == 0
                    ? new(CharacterCreationFoundationOutcomes.Success, new(expectedOwner, review, contact, original, inputs), [])
                    : new(reviewed.Outcome, null, reviewed.Blockers);
            }
            catch (Exception error) when (RebaseFailure(error))
            { return RebaseRejected<CharacterCreationContactsRebasePreview>(CharacterCreationCompletionReviewSchemas.SnapshotConflict); }
        }
    }

    public CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> ConfirmRebase(
        OwnerContextStamp expectedOwner, CharacterCreationContactsRebasePreview preview,
        string idempotencyKey, bool explicitlyConfirmed, ICharacterCreationCampaignAuthority authority, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        cancellationToken.ThrowIfCancellationRequested();
        var command = preview.Command(idempotencyKey, explicitlyConfirmed);
        if (preview.Owner != expectedOwner || !CharacterCreationCompletionDraftTransaction.IsConfirmed(command)
            || command.Review.OwnerStampDigest != CharacterCreationFinalizationDigest.Compute(expectedOwner)
            || command.Review.OwnerScopeDigest != CharacterCreationFinalizationDigest.Compute(expectedOwner.Owner))
            return RebaseRejected<CharacterCreationCompletionDraftReceipt>(CharacterCreationFinalizationBlockers.ExplicitConfirmationRequired);
        if ((expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return RebaseRejected<CharacterCreationCompletionDraftReceipt>(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        using (lease)
        using (CharacterCreationCompletionDraftTransaction.BeginValidationOperation())
        {
            try
            {
                var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, command.Review.Binding.WorkspaceId);
                // Exact committed reconciliation precedes unavailable current sources
                // or campaign permission. Never reinterpret retry as a fresh edit.
                var replay = view.LookupCompletionDraftReceipt(expectedOwner.Owner,
                    CharacterCreationCompletionDraftTransaction.LookupRequest(command), cancellationToken);
                if (replay.Value is not null || replay.Blockers.Contains(CharacterCreationFinalizationBlockers.IdempotencyConflict))
                    return replay;
                var read = view.Get(command.Review.Binding.WorkspaceId);
                if (!read.Success || read.Value is not { } original
                    || original.ContentRevision != command.Review.Binding.ContentRevision
                    || original.SavedRevision != command.Review.Binding.SavedRevision
                    || original.Document.AuxiliaryStateDigest != command.Review.Binding.AuxiliaryStateDigest
                    || CharacterCreationFinalizationDigest.ComputeUtf8(original.Document.Content) != command.Review.Binding.RawCharacterXmlDigest)
                    return RebaseRejected<CharacterCreationCompletionDraftReceipt>(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
                // Keep one admitted grammar and poisoned source scope through both
                // atomic commit fences, including when the host resolver starts historical.
                var admitted = sourceResolver.ForCreationSourceExecution(command.Review.Review.Request.RuleSourceExecutionSchema);
                if (admitted is null)
                    return RebaseRejected<CharacterCreationCompletionDraftReceipt>(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
                using var scope = (admitted as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
                ICharacterSourceDataResolver resolver = scope ?? admitted;
                var loaded = LoadRebaseInputs(view, resolver, queries, original, cancellationToken);
                if (loaded.Value is not { } inputs || loaded.Blockers.Count != 0
                    || inputs.SnapshotDigest != command.Review.Review.Request.InputsSnapshotDigest)
                    return RebaseRejected<CharacterCreationCompletionDraftReceipt>(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
                var campaign = CharacterCreationCampaignExecutionContext.Capture(authority, CharacterCreationCampaignPhase.Apply, cancellationToken);
                using var replacement = CharacterCreationContactsReplacementExecution.EnterLive(
                    lease, expectedOwner, original, inputs, command.Review.Review.Request);
                // TryBuild recomputes the entire selected review, validates exact
                // bindings, captures the complete original state, and appends one
                // Draft entry. File store repeats it at both atomic source fences.
                return ((ICharacterCreationCompletionDraftAtomicCommitCapability)view).CommitCompletionDraft(
                    expectedOwner.Owner, command, resolver, queries, campaign, cancellationToken);
            }
            catch (Exception error) when (RebaseFailure(error))
            { return RebaseRejected<CharacterCreationCompletionDraftReceipt>(CharacterCreationCompletionReviewSchemas.SnapshotConflict); }
        }
    }

    private static CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> LoadRebaseInputs(
        IWorkspaceStore view, ICharacterSourceDataResolver resolver, ICharacterFileQueries queries,
        WorkspaceStoredDocument original, CancellationToken cancellationToken,
        Action<CharacterCreationRuleSourceCapture>? captured = null)
        => OwnerBoundCharacterCreationAttributesService.LoadRebaseInputs(view, resolver, queries, original, cancellationToken, captured);

    private static bool RebaseFailure(Exception error) => error is JsonException or IOException
        or UnauthorizedAccessException or InvalidOperationException or ArgumentException
        or OverflowException or FormatException or System.Xml.XmlException;

    private static CharacterCreationFoundationResult<T> RebaseRejected<T>(string blocker) where T : class
        => new(CharacterCreationFoundationOutcomes.Blocked, null, [blocker]);
}
