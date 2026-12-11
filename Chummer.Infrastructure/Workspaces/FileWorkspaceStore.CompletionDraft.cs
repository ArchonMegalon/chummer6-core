using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore : ICharacterCreationCompletionDraftAtomicCommitCapability, IRetainedCreationStarterStore
{
    CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs>? IRetainedCreationStarterStore.ReadStarterInputs(
        IOwnerContextAccessor owners, OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request,
        CancellationToken cancellationToken)
    {
        if (_retainedCharacterQueries is null) return null;
        try
        {
            return WithCurrentRuleEnvironment(owners, expectedOwner, request.WorkspaceId,
                (stored, resolver) =>
                {
                    if (stored.Document.AuxiliaryState.CharacterCreationCompletionDrafts is { Count: > 0 } drafts
                        && drafts[^1].Baseline.Review.Review.Request.RuleSourceCaptureDigest is not null)
                    {
                        // Keep the validated historical observation through Core's
                        // composite reader. A plain copied view loses that proof;
                        // current sources, choices and owner must still be observed
                        // together before exposing completion inputs after restore.
                        var observed = OwnerBoundCharacterCreationCompletionReader.ObserveCompositeWithInputs(
                            stored, resolver, _retainedCharacterQueries, cancellationToken,
                            out var inputs, expectedOwner.Owner.NormalizedValue);
                        return new CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs>(
                            observed.Outcome, observed.Value is { Blockers.Count: 0 } ? inputs : null, observed.Blockers);
                    }
                    return OwnerBoundCharacterCreationCompletionReader.LoadFromObservation(
                        new WorkspaceContinuationReadView(expectedOwner.Owner, stored), resolver, _retainedCharacterQueries,
                        request, cancellationToken, includeLoadout: true);
                }, cancellationToken);
        }
        catch (Exception error) when (IsRetainedRuleSourceFailure(error))
        {
            return null;
        }
    }

    private static string StarterWorkspaceDigest(GearCurrentEnvironment current, string slot)
        => CharacterCreationFinalizationDigest.Compute(new { Slot = slot, current.Stored.Id, current.Record });

    CharacterCreationFoundationResult<CharacterCreationCompletionDraftReview> IRetainedCreationStarterStore.ReviewStarterDraft(
        IOwnerContextAccessor owners, IOwnerContextLease lease, OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CancellationToken cancellationToken)
    {
        var unavailable = new CharacterCreationFoundationResult<CharacterCreationCompletionDraftReview>(
            CharacterCreationFoundationOutcomes.Blocked, null, [CharacterCreationFinalizationBlockers.WorkspaceUnavailable]);
        if (proposal.CampaignAuthority is not null || proposal.RuleSourceExecutionSchema is not null
            || !TrySecureExistingWorkspaceDirectory(expectedOwner.Owner, allowLegacyMigration: false)
            || TryGetPath(expectedOwner.Owner, workspaceId) is not { } path) return unavailable;
        try
        {
            using var operation = AcquireWorkspaceOperation(expectedOwner.Owner, path, recoverStaleTempFiles: false);
            var observed = ReadGearWorkspaceUnderLease(expectedOwner.Owner, workspaceId, path, owners, lease, expectedOwner,
                out _, out var admitted);
            using var current = admitted;
            if (current is null || !observed.Success || ReadContinuationSlotUnderLease(path) is not { } slot) return unavailable;
            var result = CharacterCreationCompletionDraftReviewer.Review(
                new WorkspaceContinuationReadView(expectedOwner.Owner, current.Stored), lease, expectedOwner, workspaceId,
                current.Capture.CreateReplayResolver(), _retainedCharacterQueries!, proposal, cancellationToken, null,
                StarterWorkspaceDigest(current, slot));
            current.ValidateReadObservation(cancellationToken);
            return result;
        }
        catch (Exception error) when (IsRetainedRuleSourceFailure(error) || error is System.Text.Json.JsonException)
        {
            return unavailable;
        }
    }

    CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> IRetainedCreationStarterStore.ApplyStarterDraft(
        IOwnerContextAccessor owners, IOwnerContextLease lease, OwnerContextStamp expectedOwner,
        CharacterCreationCompletionDraftApplyRequest request, CancellationToken cancellationToken)
    {
        var conflict = CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        var owner = expectedOwner.Owner;
        var id = request.Review.Binding.WorkspaceId;
        if (request.Review.Review.Request.CampaignAuthority is not null || request.Review.Review.Request.RuleSourceExecutionSchema is not null
            || !CharacterCreationCompletionDraftTransaction.IsConfirmed(request) || lease.Stamp != expectedOwner
            || !TrySecureExistingWorkspaceDirectory(owner, allowLegacyMigration: false) || TryGetPath(owner, id) is not { } path)
            return conflict;
        var lookup = CharacterCreationCompletionDraftTransaction.LookupRequest(request);
        try
        {
            using var operation = AcquireWorkspaceOperation(owner, path, recoverStaleTempFiles: false);
            _faultInjector.OnStage(FileWorkspaceStoreFaultStage.BeforeCompletionDraftRead, path, path);
            var observed = ReadGearWorkspaceUnderLease(owner, id, path, owners, lease, expectedOwner,
                out var ledger, out var admitted);
            using var current = admitted;
            if (!observed.Success || current is null || ReadContinuationSlotUnderLease(path) is not { } slot) return conflict;
            var original = current.Stored;
            if (CharacterCreationCompletionDraftTransaction.Lookup(original, lookup, current.Recovery) is { } replay)
            {
                current.ValidateReadObservation(cancellationToken);
                return replay;
            }
            var digest = StarterWorkspaceDigest(current, slot);
            if (digest != request.Review.RetainedWorkspaceDigest) return conflict;
            var source = current.Capture.CreateReplayResolver();
            if (!CharacterCreationCompletionDraftTransaction.TryBuildCore(this, owner, original, source,
                    _retainedCharacterQueries!, request, null, cancellationToken, out var replacement, out var receipt,
                    null, current.Recovery, digest) || replacement is null || receipt is null) return conflict;
            var after = original with { Document = replacement, ContentRevision = receipt.ContentRevision, SavedRevision = receipt.SavedRevision };
            var readmission = current.Execution.ReadmitProposedCurrentEnvironment(original, current.Capture,
                _retainedCharacterQueries!, after, cancellationToken);
            if (readmission.Blockers.Count != 0 || readmission.AfterCapture is not { } capture || readmission.AfterExecution is not { } execution)
                return conflict;
            current.ValidateFinalFence();
            cancellationToken.ThrowIfCancellationRequested();
            current.Recovery.RetainAdmittedCapture(new(capture, _retainedCharacterQueries!), capture.IntegrityDigest);
            var snapshot = new WorkspaceContinuationSnapshot(owner.NormalizedValue,
                new(id, replacement, after.LastUpdatedUtc, after.ContentRevision, after.SavedRevision), []);
            var environment = WorkspacePrivateRuleSourceClosure.DescribeCurrentEnvironment(snapshot, capture,
                execution.ExecutionProfile, execution.ExecutionProfileFingerprint, []);
            var manifest = current.Record.RetainedRuleSources! with
                { References = current.Recovery.SnapshotReferences(), CurrentEnvironment = environment };
            var record = BuildPersistedRecord(replacement, after.ContentRevision, after.SavedRevision,
                original.LocalHistory!, ledger, original.DelegatedGmHistorySegmentStarts) with
                { RecordSchemaVersion = RetainedWorkspaceRecordSchemaVersion, RetainedRuleSources = manifest };
            var admission = new StarterDraftWriteAdmission(this, path, current, after, readmission, record);
            WriteRecordAtomically(path, record, WorkspaceWriteDisposition.ReplaceExisting,
                cancellation: cancellationToken, starterDraft: admission);
        }
        catch (Exception error) when (IsRetainedRuleSourceFailure(error) || error is System.Text.Json.JsonException)
        {
            // A lost acknowledgment is settled through the exact saved command receipt.
        }
        return lease.Stamp == expectedOwner && owners is IOwnerContextLeaseAccessor authority && authority.Capture() == expectedOwner
            ? LookupCompletionDraftReceipt(owner, lookup, cancellationToken) : conflict;
    }

    private sealed class StarterDraftWriteAdmission(FileWorkspaceStore store, string path, GearCurrentEnvironment original,
        WorkspaceStoredDocument after, CharacterCurrentRuleEnvironmentReadmissionResult readmission, PersistedWorkspaceRecord expected)
    {
        internal void ValidateRecord(FileWorkspaceStore writer, string target, PersistedWorkspaceRecord record)
        {
            if (!ReferenceEquals(writer, store) || !PathComparer.Equals(target, path)
                || !ReferenceEquals(expected, record)) throw RetainedRuleSourceRejected();
        }

        internal void ValidateFinalFence(FileWorkspaceStore writer, string target, PersistedWorkspaceRecord record, CancellationToken cancellationToken)
        {
            ValidateRecord(writer, target, record);
            original.ValidateFinalFence();
            if (readmission.AfterExecution is not { } execution || readmission.AfterCapture is not { } capture
                || !execution.Revalidate(after, capture, writer._retainedCharacterQueries!, cancellationToken))
                throw RetainedRuleSourceRejected();
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    public CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> CommitCompletionDraft(
        OwnerScope owner, CharacterCreationCompletionDraftApplyRequest request,
        ICharacterSourceDataResolver resolver, ICharacterFileQueries queries,
        CancellationToken cancellationToken = default)
        => CommitCompletionDraftCore(owner, request, resolver, queries, cancellationToken, null);

    public CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> CommitCompletionDraft(
        OwnerScope owner, CharacterCreationCompletionDraftApplyRequest request,
        ICharacterSourceDataResolver resolver, ICharacterFileQueries queries,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken = default)
        => CommitCompletionDraftCore(owner, request, resolver, queries, cancellationToken, campaign);

    private CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> CommitCompletionDraftCore(
        OwnerScope owner, CharacterCreationCompletionDraftApplyRequest request,
        ICharacterSourceDataResolver resolver, ICharacterFileQueries queries, CancellationToken cancellationToken,
        CharacterCreationCampaignExecutionContext? campaign)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(queries);
        cancellationToken.ThrowIfCancellationRequested();
        if (!owner.IsLocalSingleUser && IsInvalidScopedOwner(owner)
            || !CharacterCreationCompletionDraftTransaction.IsConfirmed(request))
            return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationFinalizationBlockers.ExplicitConfirmationRequired);
        try { request = CharacterCreationCompletionDraftTransaction.Freeze(request); }
        catch (Exception error) when (error is System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
        { return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationFinalizationBlockers.DraftAuthorityInvalid); }
        var id = request.Review.Binding.WorkspaceId;
        string? path = TryGetPath(owner, id);
        if (path is null)
            return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationFinalizationBlockers.WorkspaceUnavailable);
        var lookup = CharacterCreationCompletionDraftTransaction.LookupRequest(request);
        try
        {
            if (!TrySecureExistingWorkspaceDirectory(owner, allowLegacyMigration: false))
                return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationFinalizationBlockers.WorkspaceUnavailable);
            using WorkspaceOperationLease operation = AcquireWorkspaceOperation(owner, path);
            cancellationToken.ThrowIfCancellationRequested();
            // Internal fault seam under the real operation lease, before the persisted read.
            _faultInjector.OnStage(FileWorkspaceStoreFaultStage.BeforeCompletionDraftRead, path, path);
            var read = ReadWorkspaceUnderLease(owner, id, path, out var delegatedLedger);
            if (!read.Success || read.Value is not { } saved)
                return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationFinalizationBlockers.WorkspaceUnavailable);
            var proposal = request.Review.Review.Request;
            bool requiresRetention = proposal.RuleSourceExecutionSchema is not null || proposal.CampaignAuthority is not null;
            using var recovery = OpenSavedRuleSources(owner, id, path, saved, requirePublication: requiresRetention);
            using var historyValidation = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
            CharacterCreationRuleSourceExecutionContext? captured = null;
            if (CharacterCreationCompletionDraftTransaction.Lookup(saved, lookup, recovery) is { } replay) return replay;
            // Committed recovery is private and exact; only a new write needs live Apply.
            if ((proposal.CampaignAuthority is null) != (campaign is null)
                || campaign is not null && !campaign.AuthorizesApplyBinding(owner.Value, request.Review.Binding,
                    proposal.CampaignAuthority, cancellationToken))
                return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationCampaignExecutionContext.Blocker);
            if (!CharacterCreationCompletionDraftTransaction.TryBuild(this, owner, saved, resolver, queries,
                    request, campaign, cancellationToken, out var replacement, out var receipt, value => captured = value, recovery))
                return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationCompletionReviewSchemas.SnapshotConflict);
            if (proposal.RuleSourceExecutionSchema is not null)
            {
                if (captured is null || recovery is null) throw RetainedRuleSourceRejected();
                recovery.RetainAdmittedCapture(captured, proposal.RuleSourceCaptureDigest!);
            }
            if (campaign is not null)
            {
                if (recovery is null) throw RetainedRuleSourceRejected();
                recovery.RetainCommittedDraftCampaign(campaign.CaptureCommitted(receipt!, cancellationToken));
            }
            var record = BuildPersistedRecord(replacement!, receipt!.ContentRevision, receipt.SavedRevision,
                saved.LocalHistory!, delegatedLedger, saved.DelegatedGmHistorySegmentStarts);
            if (recovery is not null)
                record = record with { RetainedRuleSources = BuildRetainedManifest(owner, id,
                    saved.LocalHistory!, replacement!, recovery) };
            cancellationToken.ThrowIfCancellationRequested();
            WriteRecordAtomically(path, record, WorkspaceWriteDisposition.ReplaceExisting,
                beforeTargetReplace: () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!CharacterCreationCompletionDraftTransaction.TryBuild(this, owner, saved, resolver, queries,
                            request, campaign, cancellationToken, out var current, out var checkedReceipt, recovery: recovery)
                        || checkedReceipt!.ReceiptDigest != receipt.ReceiptDigest
                        || current!.Content != replacement!.Content
                        || current.AuxiliaryStateDigest != replacement.AuxiliaryStateDigest)
                        throw new IOException("Composite Creation authority changed before commit.");
                    cancellationToken.ThrowIfCancellationRequested();
                });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            || campaign is not null && error is OperationCanceledException)
        {
            // Only exact durable lookup can settle an unknown acknowledgement.
        }
        try
        {
            using var operation = AcquireWorkspaceOperation(owner, path);
            var observed = ReadWorkspaceUnderLease(owner, id, path);
            if (observed.Success && observed.Value is { } workspace)
            {
                using var recovery = OpenSavedRuleSources(owner, id, path, workspace);
                if (CharacterCreationCompletionDraftTransaction.Lookup(workspace, lookup, recovery) is { } result) return result;
            }
        }
        catch (Exception error) when (IsRetainedRuleSourceFailure(error) || error is System.Text.Json.JsonException) { }
        return CharacterCreationCompletionDraftTransaction.Blocked(CharacterCreationFinalizationBlockers.AtomicPersistenceRejected);
    }
}
