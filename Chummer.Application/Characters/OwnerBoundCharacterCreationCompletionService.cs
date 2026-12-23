using System.Text.Json;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public sealed partial class OwnerBoundCharacterCreationCompletionService(
    IWorkspaceStore store, IOwnerContextAccessor ownerContext,
    ICharacterSourceDataResolver sourceResolver, ICharacterFileQueries characterQueries)
    : IOwnerBoundCharacterCreationCompletionService, ICharacterCreationCampaignCashCalculation
{
    public CharacterCreationFoundationResult<CharacterCreationStartingNuyenSource> LoadStartingCash(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CancellationToken cancellationToken = default)
        => LoadStartingCashCore(expectedOwner, workspaceId, proposal, cancellationToken, null);

    public CharacterCreationFoundationResult<CharacterCreationStartingNuyenSource> LoadStartingCashWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationCampaignExecutionContext campaign,
        CancellationToken cancellationToken = default)
        => LoadStartingCashCore(expectedOwner, workspaceId, proposal, cancellationToken, campaign);

    private CharacterCreationFoundationResult<CharacterCreationStartingNuyenSource> LoadStartingCashCore(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CancellationToken cancellationToken,
        CharacterCreationCampaignExecutionContext? campaign)
        => LoadStartingCashValidated(expectedOwner, workspaceId, proposal, cancellationToken, campaign, out _);

    public CharacterCreationFoundationResult<CharacterCreationCompletionDraftReview> ReviewDraft(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CancellationToken cancellationToken = default)
        => ReviewDraftCore(expectedOwner, workspaceId, proposal, cancellationToken, null);

    public CharacterCreationFoundationResult<CharacterCreationCompletionDraftReview> ReviewDraftWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationCampaignExecutionContext campaign,
        CancellationToken cancellationToken = default)
        => campaign.Phase == CharacterCreationCampaignPhase.Review
            ? ReviewDraftCore(expectedOwner, workspaceId, proposal, cancellationToken, campaign)
            : DraftRejected(CharacterCreationCampaignExecutionContext.Blocker);

    public CharacterCreationFoundationResult<CharacterCreationCompletionDraftComputation> PrepareDraftReviewWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationCampaignExecutionContext campaign,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        cancellationToken.ThrowIfCancellationRequested();
        if (campaign.Phase != CharacterCreationCampaignPhase.Review)
            return new(CharacterCreationFoundationOutcomes.Blocked, null, [CharacterCreationCampaignExecutionContext.Blocker]);
        if ((expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return new(CharacterCreationFoundationOutcomes.Conflict, null, [CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
        using (lease)
        {
            using var validation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
            var prepared = CharacterCreationCompletionDraftReviewer.Prepare(store, lease, expectedOwner, workspaceId,
                sourceResolver, characterQueries, proposal, cancellationToken, campaign);
            return new(prepared.Outcome, prepared.Value is { } value
                ? new CharacterCreationCompletionDraftComputation(this, value) : null, prepared.Blockers);
        }
    }

    public CharacterCreationFoundationResult<CharacterCreationCompletionDraftReview> CompleteDraftReviewWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationCompletionDraftComputation computation,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentNullException.ThrowIfNull(computation);
        var prepared = computation.Take(this, expectedOwner, workspaceId);
        cancellationToken.ThrowIfCancellationRequested();
        if (campaign.Phase != CharacterCreationCampaignPhase.Review)
            return DraftRejected(CharacterCreationCampaignExecutionContext.Blocker);
        if (prepared is null || (expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return DraftRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                CharacterCreationFoundationOutcomes.Conflict);
        using (lease)
        {
            using var validation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
            var result = CharacterCreationCompletionDraftReviewer.Complete(store, lease, expectedOwner, workspaceId,
                sourceResolver, characterQueries, proposal, prepared, cancellationToken, campaign);
            if (result is { Outcome: CharacterCreationFoundationOutcomes.Success, Value: { } review, Blockers.Count: 0 })
                computation.Published(review, prepared.Computed?.StartingCash);
            return result;
        }
    }

    private CharacterCreationFoundationResult<CharacterCreationCompletionDraftReview> ReviewDraftCore(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CancellationToken cancellationToken,
        CharacterCreationCampaignExecutionContext? campaign)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        cancellationToken.ThrowIfCancellationRequested();
        if ((expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return DraftRejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict,
                CharacterCreationFoundationOutcomes.Conflict);
        using (lease)
        {
            // Each public review owns a fresh memo, even when invoked from a
            // callback inside another operation on this thread.
            using var validation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
            var ordinary = CharacterCreationCompletionDraftReviewer.Review(store, lease, expectedOwner, workspaceId,
                sourceResolver, characterQueries, proposal, cancellationToken, campaign);
            if (ordinary.Value is null && ordinary.Blockers.Contains(CharacterCreationFinalizationBlockers.WorkspaceUnavailable)
                && campaign is null && proposal.CampaignAuthority is null && proposal.RuleSourceExecutionSchema is null
                && store is IRetainedCreationStarterStore retained)
                return retained.ReviewStarterDraft(ownerContext, lease, expectedOwner, workspaceId, proposal, cancellationToken);
            return ordinary;
        }
    }

    public CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> ApplyDraft(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionDraftApplyRequest request,
        CancellationToken cancellationToken = default)
        => ApplyDraftCore(expectedOwner, request, cancellationToken, null);

    public CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> ApplyDraftWithCampaign(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionDraftApplyRequest request,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default)
        => ApplyDraftCore(expectedOwner, request, cancellationToken, campaign);

    public CharacterCreationFoundationResult<CharacterCreationCompletionDraftApplyComputation> PrepareDraftApplyWithCampaign(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionDraftApplyRequest request,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (campaign.Phase != CharacterCreationCampaignPhase.Review || campaign.IsCalculationOnly || campaign.IsCommittedReplay)
            return Rejected(CharacterCreationCampaignExecutionContext.Blocker);
        if ((expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return Rejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        using (lease)
        using (CharacterCreationCompletionDraftTransaction.BeginValidationOperation())
        {
            try
            {
                request = CharacterCreationCompletionDraftTransaction.Freeze(request);
                if (!CharacterCreationCompletionDraftTransaction.IsConfirmed(request)
                    || request.Review.OwnerStampDigest != CharacterCreationFinalizationDigest.Compute(expectedOwner)
                    || request.Review.OwnerScopeDigest != CharacterCreationFinalizationDigest.Compute(expectedOwner.Owner)
                    || request.Review.RetainedWorkspaceDigest is not null)
                    return Rejected(CharacterCreationFinalizationBlockers.ExplicitConfirmationRequired);
                var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner,
                    request.Review.Binding.WorkspaceId, reuseReadObservation: true);
                var read = view.Get(request.Review.Binding.WorkspaceId);
                if (!read.Success || read.Value is not { } original)
                    return Rejected(CharacterCreationFinalizationBlockers.WorkspaceUnavailable);
                var calculation = campaign.CaptureReviewCalculation(expectedOwner.Owner.Value, original,
                    request.Review.Review.Request.CampaignAuthority, cancellationToken);
                if (calculation is null) return Rejected(CharacterCreationCampaignExecutionContext.Blocker);
                string? sources = null;
                if (!CharacterCreationCompletionDraftTransaction.TryBuildCore(view, expectedOwner.Owner, original,
                    sourceResolver, characterQueries, request, calculation, cancellationToken,
                    out var replacement, out var receipt, captured =>
                    {
                        byte[] bytes = captured.ExportPrivateInputs();
                        try { sources = "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)); }
                        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
                    }, null, null, calculationOnly: true) || sources is null)
                    return Rejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
                return new(CharacterCreationFoundationOutcomes.Success,
                    new(this, expectedOwner, request, original, replacement!, receipt!, sources), []);
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException
                or ArgumentException or InvalidOperationException or OverflowException or System.Xml.XmlException)
            { return Rejected(CharacterCreationCompletionReviewSchemas.SnapshotConflict); }
        }
        static CharacterCreationFoundationResult<CharacterCreationCompletionDraftApplyComputation> Rejected(string blocker)
            => new(CharacterCreationFoundationOutcomes.Blocked, null, [blocker]);
    }

    public CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> ApplyCalculatedDraftWithCampaign(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionDraftApplyRequest request,
        CharacterCreationCompletionDraftApplyComputation computation,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(computation);
        if (campaign.Phase != CharacterCreationCampaignPhase.Apply || campaign.IsCalculationOnly || campaign.IsCommittedReplay
            || computation.Take(this, expectedOwner, request) is not { } calculation)
            return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        return ApplyDraftCore(expectedOwner, request, cancellationToken, campaign.WithDraftCalculation(calculation));
    }

    private CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> ApplyDraftCore(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionDraftApplyRequest request,
        CancellationToken cancellationToken, CharacterCreationCampaignExecutionContext? campaign)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        // Capture every caller-owned collection before owner admission or any
        // resolver callback. All later validation/dispatch uses these exact values.
        try { request = CharacterCreationCompletionDraftTransaction.Freeze(request); }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or IOException)
        { return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationFinalizationBlockers.DraftAuthorityInvalid); }
        if (!CharacterCreationCompletionDraftTransaction.IsConfirmed(request) || request.Review.OwnerStampDigest != CharacterCreationFinalizationDigest.Compute(expectedOwner)
            || request.Review.OwnerScopeDigest != CharacterCreationFinalizationDigest.Compute(expectedOwner.Owner))
            return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationFinalizationBlockers.ExplicitConfirmationRequired);
        using var validation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        if ((expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        using (lease)
        {
            if (request.Review.RetainedWorkspaceDigest is not null)
            {
                if (campaign is not null || request.Review.Review.Request.CampaignAuthority is not null
                    || request.Review.Review.Request.RuleSourceExecutionSchema is not null || store is not IRetainedCreationStarterStore retained)
                    return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
                return retained.ApplyStarterDraft(ownerContext, lease, expectedOwner, request, cancellationToken);
            }
            var admitted = sourceResolver.ForCreationSourceExecution(request.Review.Review.Request.RuleSourceExecutionSchema);
            // The atomic store reconciles exact retained receipts before live admission.
            // A refused schema still reaches that lookup; TryBuild refuses fresh execution.
            using ICharacterSourceDataResolverOperationScope? scope =
                (admitted as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
            ICharacterSourceDataResolver operationResolver = scope ?? admitted ?? sourceResolver;
            var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, request.Review.Binding.WorkspaceId);
            if (campaign is not null)
                return ((ICharacterCreationCompletionDraftAtomicCommitCapability)view).CommitCompletionDraft(
                    expectedOwner.Owner, request, operationResolver, characterQueries, campaign, cancellationToken);
            return ((ICharacterCreationCompletionDraftAtomicCommitCapability)view).CommitCompletionDraft(
                expectedOwner.Owner, request, operationResolver, characterQueries, cancellationToken);
        }
    }

    public CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> LookupDraft(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionDraftReceiptLookup request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        using var validation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        if (!CharacterCreationCompletionDraftTransaction.IsLookup(request)
            || (expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        using (lease)
        {
            var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, request.WorkspaceId);
            return view.LookupCompletionDraftReceipt(expectedOwner.Owner, request, cancellationToken);
        }
    }

    private static CharacterCreationFoundationResult<CharacterCreationCompletionDraftReview> DraftRejected(
        string blocker, string outcome = CharacterCreationFoundationOutcomes.Blocked)
        => new(outcome, null, [blocker]);

    public CharacterCreationFoundationResult<CharacterCreationCompletionApplyReview> Review(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationStartingCashChoice startingCash,
        CancellationToken cancellationToken = default)
        => ReviewCore(expectedOwner, workspaceId, proposal, startingCash, cancellationToken, null);

    public CharacterCreationFoundationResult<CharacterCreationCompletionApplyReview> ReviewWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationStartingCashChoice startingCash,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default)
        => campaign.Phase == CharacterCreationCampaignPhase.Review
            ? ReviewCore(expectedOwner, workspaceId, proposal, startingCash, cancellationToken, campaign)
            : Reject([CharacterCreationCampaignExecutionContext.Blocker]);

    private CharacterCreationFoundationResult<CharacterCreationCompletionApplyReview> ReviewCore(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationStartingCashChoice startingCash,
        CancellationToken cancellationToken, CharacterCreationCampaignExecutionContext? campaign)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentNullException.ThrowIfNull(startingCash);
        cancellationToken.ThrowIfCancellationRequested();
        if ((expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return Reject([CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
        using (lease)
        {
            using var validation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
            var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, workspaceId,
                reuseReadObservation: true);
            var read = view.Get(workspaceId);
            if (!read.Success || read.Value is not { } workspace)
                return Reject([CharacterCreationFinalizationBlockers.WorkspaceUnavailable]);
            try
            {
                proposal = JsonSerializer.Deserialize<CharacterCreationCompletionReviewRequest>(JsonSerializer.Serialize(proposal))
                    ?? throw new InvalidDataException("Completion proposal could not be detached.");
                if (!CharacterCreationCompletionTransaction.TryAdmit(view, expectedOwner.Owner, workspace,
                        sourceResolver, characterQueries, proposal, startingCash, cancellationToken,
                        out _, out var projection, out var blockers, campaign: campaign)) return Reject(blockers);
                cancellationToken.ThrowIfCancellationRequested();
                return new(CharacterCreationFoundationOutcomes.Success, new(proposal, projection!), []);
            }
            catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
            { return Reject([CharacterCreationFinalizationBlockers.DraftAuthorityInvalid]); }
        }
    }

    public CharacterCreationFoundationResult<CharacterCreationFinalizationReceipt> Apply(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionApplyRequest request,
        CancellationToken cancellationToken = default)
        => ApplyCore(expectedOwner, request, cancellationToken, null);

    public CharacterCreationFoundationResult<CharacterCreationFinalizationReceipt> ApplyWithCampaign(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionApplyRequest request,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default)
        => ApplyCore(expectedOwner, request, cancellationToken, campaign);

    private CharacterCreationFoundationResult<CharacterCreationFinalizationReceipt> ApplyCore(
        OwnerContextStamp expectedOwner, CharacterCreationCompletionApplyRequest request,
        CancellationToken cancellationToken, CharacterCreationCampaignExecutionContext? campaign,
        CharacterCreationCompletionTransaction.ReviewCalculation? verified = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!CharacterCreationCompletionTransaction.IsConfirmed(request))
            return CharacterCreationCompletionTransaction.Blocked(CharacterCreationFinalizationBlockers.ExplicitConfirmationRequired);
        if ((expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return CharacterCreationCompletionTransaction.Blocked(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        using (lease)
        {
            CharacterCreationCompletionTransaction.ReviewCalculation.ApplyContinuation? continuation = null;
            if (verified is not null && (campaign is null || lease is null
                || !verified.TryCreateApplyContinuation(store, lease, expectedOwner, characterQueries,
                    request, cancellationToken, out continuation) || continuation is null))
                return CharacterCreationCompletionTransaction.Blocked(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
            using var calculated = continuation;
            if (calculated is not null) campaign = campaign!.WithVerifiedApply(calculated);

            // Keep source drift poisoned across initial admission and the check after temp-file flush.
            var admitted = sourceResolver.ForCreationSourceExecution(request.Proposal.RuleSourceExecutionSchema);
            // Receipt recovery uses retained authority even if this live resolver refuses the schema.
            // The transaction must still admit the requested schema before any fresh source read.
            using ICharacterSourceDataResolverOperationScope? sourceScope =
                (admitted as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
            ICharacterSourceDataResolver operationResolver = sourceScope ?? admitted ?? sourceResolver;
            var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, request.Binding.WorkspaceId);
            if (campaign is not null)
                return ((ICharacterCreationCompletionAtomicCommitCapability)view).CommitCompletion(request,
                    operationResolver, characterQueries, campaign, cancellationToken);
            return ((ICharacterCreationCompletionAtomicCommitCapability)view).CommitCompletion(request,
                operationResolver, characterQueries, cancellationToken);
        }
    }

    private static CharacterCreationFoundationResult<CharacterCreationCompletionApplyReview> Reject(IReadOnlyList<string> blockers)
        => new(CharacterCreationFoundationOutcomes.Blocked, null, blockers.Count == 0
            ? [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid] : blockers.ToArray());

    private static CharacterCreationFoundationResult<CharacterCreationStartingNuyenSource> CashRejected(
        string blocker, string outcome = CharacterCreationFoundationOutcomes.Blocked)
        => new(outcome, null, [blocker]);
}
