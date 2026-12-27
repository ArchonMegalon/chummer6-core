using System.Security.Cryptography;
using Chummer.Application.Characters;
using Chummer.Application.Session;
using Chummer.Contracts.Session;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Tx = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore : ICharacterSr5NaturalRecoveryCurrentEnvironmentStore
{
    // Root supplies this only alongside the shared PreserveRetainedRuleSources hook.
    // The existing generic recovery ledger guards remain required independently.
    static partial void VerifyNaturalRecoveryRetainedGuards(ref bool installed);
    public bool SupportsRetainedNaturalRecovery
    {
        get { bool installed = false; VerifyNaturalRecoveryRetainedGuards(ref installed); return SupportsNaturalRecovery && installed; }
    }

    // The existing deterministic entropy seam, with real retained storage enabled.
    internal static FileWorkspaceStore CreateWithRetainedNaturalRecoverySources(string directory,
        ICharacterFileQueries queries, IFileWorkspaceStoreFaultInjector faults, Func<int> die)
        => new(RequireRetainedStateRoot(directory), queries, faults, die);
    private FileWorkspaceStore(string directory, ICharacterFileQueries queries,
        IFileWorkspaceStoreFaultInjector faults, Func<int> die) : this(directory, faults, queries)
        => _naturalRecoveryTestDie = die ?? throw new ArgumentNullException(nameof(die));

    private static void RecoveryOwner(IOwnerContextLeaseAccessor owners, IOwnerContextLease lease, OwnerContextStamp stamp)
    {
        if (!stamp.IsValid || lease.Stamp != stamp || owners.Capture() != stamp)
            throw new IOException("recovery_owner_changed");
    }

    private WorkspaceStoredDocument ReadRecoveryUnderLease(string path, CharacterWorkspaceId id,
        IOwnerContextLeaseAccessor owners, IOwnerContextLease lease, OwnerContextStamp stamp,
        out IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> ledger, out GearCurrentEnvironment? current,
        bool completeReadObservation = false, Sr5RecoveryAction? preparing = null,
        LeasedCompletionProjection? completionProjection = null, CancellationToken cancellationToken = default)
    {
        RecoveryOwner(owners, lease, stamp);
        var record = ReadPrivateRecord(path);
        // No migration/repair or missing-current-closure fallback at this boundary.
        if (!TryMaterializeRecord(record, out _, out _, out _, out bool migration) || migration
            || record.RetainedRuleSources is { CurrentEnvironment: null })
            throw new IOException("recovery_current_source_admission_unavailable");
        // The rest workflow can reuse the immutable document evaluation inside
        // this first leased read. Screens and Reserve's opening preparation may
        // lend the decoded capture only to that read's immediate nested admission.
        // That current-evaluation scope ends before review, application and fresh
        // publication; the explicitly lent completion calculation proves no admission.
        bool preparingRest = preparing is Sr5RecoveryAction.Reserve or Sr5RecoveryAction.Start
            or Sr5RecoveryAction.Roll or Sr5RecoveryAction.Complete;
        var read = completeReadObservation || (preparingRest && CanReuseRecoveryObservation)
            ? ReadGearWorkspaceCoreUnderLease(stamp.Owner, id, path, owners, lease, stamp,
                deferFreeSpriteReadObservation: false, out ledger, out current, completeReadObservation: true,
                lendCurrentRecoveryCapture: completeReadObservation || preparing == Sr5RecoveryAction.Reserve,
                completionProjection: completionProjection, cancellationToken: cancellationToken)
            : ReadGearWorkspaceCoreUnderLease(stamp.Owner, id, path, owners, lease, stamp,
                deferFreeSpriteReadObservation: false, out ledger, out current,
                completionProjection: completionProjection, cancellationToken: cancellationToken);
        if (read.Success && read.Value is { } saved && Tx.IsValidHistory(saved)) return saved;
        current?.Dispose(); current = null;
        throw new IOException("recovery_current_source_admission_unavailable");
    }

    private static ICharacterSourceDataResolver RecoverySources(GearCurrentEnvironment? current,
        ICharacterSourceDataResolver sources, bool readObservationValidated = false)
    {
        return current is null ? sources : RecoveryResolution(current, readObservationValidated).Resolver;
    }

    private static CharacterCreationRuleSourceResolution RecoveryResolution(GearCurrentEnvironment current,
        bool readObservationValidated)
    {
        if (!readObservationValidated || current.Capture.SourcebookSelection is not null)
            current.ValidateReadObservation();
        if (!current.Capture.MatchesOriginalCharacter(current.Stored.Document.Content))
            throw new IOException("recovery_current_capture_mismatch");
        return current.Capture.CreateCurrentEnvironmentResolution(current.Execution.ExecutionProfile,
            current.Execution.ExecutionProfileFingerprint)
            ?? throw new IOException("recovery_current_resolution_unavailable");
    }

    private string RecoveryRuntime(GearCurrentEnvironment? current) => current is null ? NaturalRecoveryRuntimeDigest : Tx.Digest(new
    {
        Runtime = NaturalRecoveryRuntimeDigest, current.Capture.IntegrityDigest, current.Capture.EffectivePolicyDigest,
        current.Execution.ExecutionProfile, current.Execution.ExecutionProfileFingerprint
    });
    private string RecoveryBinding(string path, OwnerContextStamp stamp, WorkspaceStoredDocument saved, GearCurrentEnvironment? current)
        => Tx.Digest(new { stamp, Slot = ReadContinuationSlotUnderLease(path), saved.LocalHistory!.IncarnationId,
            Record = CharacterCreationFinalizationDigest.Compute(ReadPrivateRecord(path)), Runtime = RecoveryRuntime(current) });

    public TResult ReadNaturalRecovery<TResult>(IOwnerContextLeaseAccessor owners, IOwnerContextLease lease,
        CharacterWorkspaceId workspace, ICharacterSourceDataResolver sources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string, string?, TResult> project)
        => ReadNaturalRecovery(owners, lease, workspace, sources,
            (saved, resolver, runtime, binding, _) => project(saved, resolver, runtime, binding));

    public TResult ReadNaturalRecovery<TResult>(IOwnerContextLeaseAccessor owners, IOwnerContextLease lease,
        CharacterWorkspaceId workspace, ICharacterSourceDataResolver sources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string, string?, CharacterCurrentRuleEnvironmentContext?, TResult> project)
    {
        if (!SupportsRetainedNaturalRecovery) throw new IOException("recovery_retained_guards_unavailable");
        var stamp = lease.Stamp; RecoveryOwner(owners, lease, stamp);
        string path = TryGetPath(stamp.Owner, workspace) ?? throw new IOException("recovery_workspace_unavailable");
        using var operation = AcquireWorkspaceOperation(stamp.Owner, path, recoverStaleTempFiles: false);
        using var completionProjection = new LeasedCompletionProjection(this, owners, stamp, lease, workspace, path);
        var saved = ReadRecoveryUnderLease(path, workspace, owners, lease, stamp, out _, out var environment,
            completeReadObservation: true, completionProjection: completionProjection);
        using var current = environment;
        if (HasPendingGearEquipment(saved)) throw new IOException("recovery_pending_equipment");
        using var scope = current is null ? (sources as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope() : null;
        string binding = RecoveryBinding(path, stamp, saved, current);
        // The synchronous complete read just validated this exact environment.
        // With immutable queries, no intervening work changes its evaluation;
        // keep the final live observation below and all write/session observations.
        bool immutable = CanReuseRecoveryObservation;
        var resolution = current is null ? null : RecoveryResolution(current, immutable);
        ICharacterSourceDataResolver resolver = resolution?.Resolver ?? scope ?? sources;
        var imported = LearningContext5703(current, saved);
        TResult result;
        using (var observation = NativeRecoveryReadObservation(saved, current, imported, resolution))
            result = project(saved, observation ?? resolver, RecoveryRuntime(current), binding, imported);
        current?.ValidateReadObservation(); RecoveryOwner(owners, lease, stamp);
        if (RecoveryBinding(path, stamp, saved, current) != binding) throw new IOException("recovery_observation_changed");
        return result;
    }

    private Tx.NativeReadObservation? NativeRecoveryReadObservation(WorkspaceStoredDocument saved,
        GearCurrentEnvironment? current, CharacterCurrentRuleEnvironmentContext? imported,
        CharacterCreationRuleSourceResolution? resolution)
    {
        // Native recovery still uses the native sheet/history reader. Its separate
        // retained context proves only this observation's immutable inputs; it is
        // never passed as imported Priority evidence or carried into a write.
        var native = CanReuseRecoveryObservation && imported is null && current is not null
            && resolution is not null && current.Capture.SourcebookSelection is null
            && CurrentCharacterRuleSourceSemantics.IsNativeExecutionProfile(current.Execution.ExecutionProfile,
                current.Execution.ExecutionProfileFingerprint)
            ? CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(saved,
                current.Capture, _retainedCharacterQueries!) : null;
        return native is not null && current is not null
            && native.SemanticsProfile == current.Execution.ExecutionProfile
            && native.SemanticsFingerprint == current.Execution.ExecutionProfileFingerprint
            ? Tx.NativeReadObservation.TryCreate(native, resolution!) : null;
    }

    public Sr5RecoveryResult LookupNaturalRecovery(IOwnerContextLeaseAccessor owners, IOwnerContextLease lease,
        CharacterWorkspaceId workspace, Guid operationId, string digest)
    {
        try
        {
            var stamp = lease.Stamp; RecoveryOwner(owners, lease, stamp);
            string path = TryGetPath(stamp.Owner, workspace) ?? throw new IOException("recovery_workspace_unavailable");
            using var operation = AcquireWorkspaceOperation(stamp.Owner, path, recoverStaleTempFiles: false);
            var result = LookupRecoveryOriginal5472(path, workspace, stamp.Owner.NormalizedValue, operationId, digest);
            RecoveryOwner(owners, lease, stamp);
            return result;
        }
        catch (Exception ex) when (RecoveryExpected(ex)) { return new(Sr5RecoveryOutcome.Unknown); }
    }

    // Historical display only: the original terminal receipt needs no new quote
    // or current catalog. Planning and all writes still use full current admission.
    public Sr5RecoveryActivity? ReadSavedNaturalRecoveryOutcome(IOwnerContextLeaseAccessor owners,
        IOwnerContextLease lease, CharacterWorkspaceId workspace, long expectedSavedRevision)
    {
        var stamp = lease.Stamp; RecoveryOwner(owners, lease, stamp);
        string path = TryGetPath(stamp.Owner, workspace) ?? throw new IOException("recovery_workspace_unavailable");
        using var operation = AcquireWorkspaceOperation(stamp.Owner, path, recoverStaleTempFiles: false);
        var record = ReadPrivateRecord(path);
        if (!TryMaterializeRecord(record, out var document, out long revision, out long savedRevision, out bool migration)
            || migration || revision != expectedSavedRevision || savedRevision != expectedSavedRevision
            || record.LocalHistory is not { } local || !local.IsValid(revision)
            || document.AuxiliaryState.Sr5NaturalRecovery?.Operations.LastOrDefault() is not { } original
            || !Tx.Terminal(original.Activity)) return null;
        // Use the same original-operation, incarnation, revision and digest checks
        // as recovery lookup. A foreign/imported or unresolved receipt is not a result.
        var result = LookupRecoveryOriginal5472(path, workspace, stamp.Owner.NormalizedValue,
            original.Command.Request.OperationId, original.CommandDigest);
        RecoveryOwner(owners, lease, stamp);
        if (CharacterCreationFinalizationDigest.Compute(ReadPrivateRecord(path)) != CharacterCreationFinalizationDigest.Compute(record))
            throw new IOException("recovery_observation_changed");
        return result.Outcome == Sr5RecoveryOutcome.Recovered && result.Operation?.Digest == original.Digest
            ? result.Operation.Activity : null;
    }

    public Sr5RecoveryResult ExecuteNaturalRecovery(IOwnerContextLeaseAccessor owners, IOwnerContextLease lease,
        Sr5RecoveryCommand command, ICharacterSourceDataResolver sources, CancellationToken token)
        => ExecuteNaturalRecovery(owners, lease, command, sources, token, null, null);

    internal Sr5RecoveryResult ExecuteNaturalRecovery(IOwnerContextLeaseAccessor owners, IOwnerContextLease lease,
        Sr5RecoveryCommand command, ICharacterSourceDataResolver sources, CancellationToken token,
        SessionNaturalRecoveryCommit? continuation,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority>? project)
    {
        var stamp = lease.Stamp;
        if (!SupportsRetainedNaturalRecovery || !Tx.ValidCommand(command) || command.OwnerId != stamp.Owner.NormalizedValue)
            return new(Sr5RecoveryOutcome.Conflict);
        try
        {
            RecoveryOwner(owners, lease, stamp);
            var id = command.Request.WorkspaceId;
            string path = TryGetPath(stamp.Owner, id) ?? throw new IOException("recovery_workspace_unavailable");
            using var operation = AcquireWorkspaceOperation(stamp.Owner, path, recoverStaleTempFiles: false,
                cancellationToken: token);
            using var completionProjection = new LeasedCompletionProjection(this, owners, stamp, lease, id, path);
            (WorkspaceDocument Document, Sr5RecoveryOperation Operation) next;
            {
                var saved = ReadRecoveryUnderLease(path, id, owners, lease, stamp, out var ledger, out var environment,
                    preparing: command.Request.Action, completionProjection: completionProjection, cancellationToken: token);
                using var current = environment;
                var prior = Tx.Lookup(stamp.Owner, saved, command.Request.OperationId, Tx.Digest(command));
                if (prior.Outcome != Sr5RecoveryOutcome.NotFound) return prior;
                if (RecoveryContinuationBlocksWrite(path, command.Request.OperationId,
                        saved.Document.AuxiliaryState.Sr5NaturalRecovery, hasSessionJournal: continuation is not null))
                    return new(Sr5RecoveryOutcome.Conflict);
                if (HasPendingGearEquipment(saved)) return new(Sr5RecoveryOutcome.Unavailable);
                token.ThrowIfCancellationRequested();
                Sr5RecoveryReview Review(bool readObservationValidated = false)
                {
                    using var scope = current is null ? (sources as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope() : null;
                    var resolution = current is null ? null : RecoveryResolution(current, readObservationValidated);
                    string runtime = RecoveryRuntime(current);
                    string binding = RecoveryBinding(path, stamp, saved, current);
                    var imported = LearningContext5703(current, saved);
                    // Each Reserve review reads the same sheet for the quote, the
                    // calendar and their cross-checks. Share only inside this call.
                    // Both publication reviews still validate their own resolution
                    // above and discard the sheet before the final source fence.
                    using var observation = readObservationValidated || command.Request.Action == Sr5RecoveryAction.Reserve
                        ? NativeRecoveryReadObservation(saved, current, imported, resolution) : null;
                    return Tx.Review(stamp.Owner, saved, command.Request, observation ?? resolution?.Resolver ?? scope ?? sources,
                        runtime, binding, imported);
                }
                // The leased read just validated this exact retained observation.
                // Only the initial review can rely on that validation. Publication
                // and sourcebook fallback still make independent observations.
                var review = Review(readObservationValidated: CanReuseRecoveryObservation);
                if (continuation is not null && (project is null
                    || SessionPlayEncoding.Digest(RecoverySessionBinding(path, saved, current, stamp, project))
                        != SessionPlayEncoding.Digest(continuation.Intent.Review.Canonical)))
                    throw new IOException("recovery_session_review_changed");
                if (command != review.Command with { ExplicitlyConfirmed = true }) return new(Sr5RecoveryOutcome.Conflict);
                next = Tx.Apply(saved, review, command);
                if (command.Request.Action == Sr5RecoveryAction.Roll)
                {
                    // This operation is not acknowledged until the complete original
                    // dice receipt is durable. Never publish an entropy-free fence:
                    // interruption after that fence permanently strands the activity.
                    // Prior committed or uncertain operations returned above, without
                    // drawing dice. The existing final owner/source/record fences still
                    // admit the single replacement, including the session continuation.
                    token.ThrowIfCancellationRequested();
                    int[] dice = Enumerable.Range(0, next.Operation.Activity.Quote.DicePool)
                        .Select(_ => _naturalRecoveryTestDie?.Invoke() ?? RandomNumberGenerator.GetInt32(1, 7)).ToArray();
                    next = Tx.FinishRoll(next.Document, next.Operation, dice);
                }
                var published = PublishRecovery(path, owners, lease, stamp, saved, ledger, current, next.Document, next.Operation, token, () =>
                {
                    if (Review().Command != review.Command) throw new IOException("recovery_review_changed");
                }, continuation, project, completionProjection);
                next = (published, next.Operation);
                if (continuation is not null)
                    continuation.Acknowledge(ReadRecoveryContinuationUnderLease5472(path, owners, lease, continuation.Intent, next.Operation, project!));
            }
            return new(Sr5RecoveryOutcome.Applied, next.Operation);
        }
        catch (Exception ex) when (RecoveryExpected(ex))
        {
            // The service observes the same operation after lease release. Never dispatch again.
            return new(Sr5RecoveryOutcome.Unknown);
        }
    }

    private WorkspaceDocument PublishRecovery(string path, IOwnerContextLeaseAccessor owners, IOwnerContextLease lease,
        OwnerContextStamp stamp, WorkspaceStoredDocument saved, IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> ledger,
        GearCurrentEnvironment? current, WorkspaceDocument document, Sr5RecoveryOperation operation,
        CancellationToken token, Action validateSource, SessionNaturalRecoveryCommit? continuation = null,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority>? project = null,
        LeasedCompletionProjection? completionProjection = null)
    {
        document = SessionConditionTransferRules.WithNaturalRecoveryCondition(saved.Document, document, operation);
        using var conditionAdmission = operation.Command.Request.Action == Sr5RecoveryAction.Complete
            ? AdmitNaturalRecoveryCondition5460(path, saved, document, operation) : null;
        using (var projection = current is null ? null : completionProjection?.Bind(current.Record, document, current.Recovery, token))
            if (!IsValidAuxiliaryState(saved.Id, operation.RecordedRevision, document.AuxiliaryState,
                (ICharacterCreationRuleSourceRecovery?)projection ?? current?.Recovery))
                throw new IOException("recovery_auxiliary_invalid");
        string before = CharacterCreationFinalizationDigest.Compute(ReadPrivateRecord(path));
        string? reservationPreimage = continuation is not null && operation.Command.Request.Action == Sr5RecoveryAction.Reserve
            ? RecoveryReservationPreimageDigest(path) : null;
        string? slot = ReadContinuationSlotUnderLease(path);
        var record = BuildPersistedRecord(document, operation.RecordedRevision, operation.RecordedRevision,
            saved.LocalHistory!, ledger, saved.DelegatedGmHistorySegmentStarts);
        // Auxiliary-only steps retain this content version's logical observation
        // time, including cached Play authority. A content change gets a new time.
        // Plan and publish the same value so ordinary readback reproduces the receipt.
        var committedAtUtc = operation.RecordedRevision == saved.ContentRevision
            ? saved.LastUpdatedUtc : DateTimeOffset.UtcNow;
        var proposed = saved with { Document = document, ContentRevision = operation.RecordedRevision,
            SavedRevision = operation.RecordedRevision, LastUpdatedUtc = committedAtUtc };
        // Reserve and Start change only the recovery ledger. Reuse the concrete issuer's
        // frozen reports within this transaction, while retaining fresh admission of
        // the proposed record and every owner, record, archive and quote fence.
        bool reuseFrozenEvaluation = operation.Command.Request.Action is Sr5RecoveryAction.Reserve or Sr5RecoveryAction.Start;
        CharacterCurrentRuleEnvironmentReadmissionResult? readmission = null;
        if (current is not null)
        {
            // Record copies have no creation-history proof. Validate the proposed
            // history against the same leased recovery before fresh readmission.
            using (var projection = completionProjection?.Bind(current.Record, proposed.Document, current.Recovery, token))
                proposed = proposed.WithValidatedCreationReceiptHistory((ICharacterCreationRuleSourceRecovery?)projection ?? current.Recovery);
            readmission = reuseFrozenEvaluation
                ? current.Execution.ReadmitProposedCurrentEnvironmentForTransaction(saved, current.Capture,
                    _retainedCharacterQueries!, proposed, token)
                : current.Execution.ReadmitProposedCurrentEnvironment(saved, current.Capture,
                    _retainedCharacterQueries!, proposed, token);
            if (readmission.AfterCapture is not { } capture || readmission.AfterExecution is not { } execution || readmission.Blockers.Count != 0)
                throw new IOException("recovery_proposed_environment_unavailable");
            current.Recovery.RetainAdmittedCapture(new(capture, _retainedCharacterQueries!), capture.IntegrityDigest);
            var continuationSnapshot = new WorkspaceContinuationSnapshot(stamp.Owner.NormalizedValue,
                new(saved.Id, proposed.Document, proposed.LastUpdatedUtc, proposed.ContentRevision, proposed.SavedRevision), []);
            record = record with { RecordSchemaVersion = RetainedWorkspaceRecordSchemaVersion,
                RetainedRuleSources = current.Record.RetainedRuleSources! with {
                    References = current.Recovery.SnapshotReferences(),
                    CurrentEnvironment = WorkspacePrivateRuleSourceClosure.DescribeCurrentEnvironment(continuationSnapshot,
                        capture, execution.ExecutionProfile, execution.ExecutionProfileFingerprint, []) } };
        }
        using var admission = new NaturalRecoveryWriteAdmission(this, path, record, current, proposed, readmission,
            reuseFrozenEvaluation, reuseFrozenPreparationEvaluation: operation.Command.Request.Action is Sr5RecoveryAction.Roll or Sr5RecoveryAction.Complete,
            cancellationToken: token);
        // All readmission/capacity checks precede intent. The publication plan and
        // workspace record contain the same complete original roll receipt.
        validateSource(); admission.ValidateFinalFence(record);
        using var publication = continuation is null ? null : new RecoveryPublication5472(this, path, record, publishedRecord =>
        {
            // Once the exact plan is durable, keep its intent publication paired
            // with it; cancellation must not strand a plan between those writes.
            admission.ThrowIfCancellationRequested();
            PreserveRecoveryContinuationPlan5472(path, continuation, operation, publishedRecord, reservationPreimage, proposed, readmission, project!);
            continuation.PublishIntent();
        });
        WriteRecordAtomically(path, record, WorkspaceWriteDisposition.ReplaceExisting, logicalLastUpdatedUtc: committedAtUtc, beforeTargetReplace: () =>
        {
            token.ThrowIfCancellationRequested(); RecoveryOwner(owners, lease, stamp);
            if (!SupportsRetainedNaturalRecovery || slot != ReadContinuationSlotUnderLease(path)
                || before != CharacterCreationFinalizationDigest.Compute(ReadPrivateRecord(path)))
                throw new IOException("recovery_record_changed");
            validateSource(); admission.ValidateFinalFence(record);
        }, cancellation: token, completionProjection: completionProjection);
        return document;
    }

    [ThreadStatic] private static NaturalRecoveryWriteAdmission? _naturalRecoveryAdmission;
    private sealed class NaturalRecoveryWriteAdmission : IDisposable
    {
        private readonly NaturalRecoveryWriteAdmission? _previous;
        internal FileWorkspaceStore Store { get; }
        internal string Path { get; }
        internal GearCurrentEnvironment? Current { get; }
        private readonly string _recordDigest;
        private readonly WorkspaceStoredDocument _after;
        private readonly CharacterCurrentRuleEnvironmentReadmissionResult? _readmission;
        private readonly bool _reuseFrozenEvaluation;
        private readonly bool _reuseFrozenPreparationEvaluation;
        private readonly CancellationToken _cancellationToken;
        internal NaturalRecoveryWriteAdmission(FileWorkspaceStore store, string path, PersistedWorkspaceRecord record,
            GearCurrentEnvironment? current, WorkspaceStoredDocument after, CharacterCurrentRuleEnvironmentReadmissionResult? readmission,
            bool reuseFrozenEvaluation, bool reuseFrozenPreparationEvaluation, CancellationToken cancellationToken)
        {
            Store = store; Path = System.IO.Path.GetFullPath(path); Current = current; _after = after; _readmission = readmission;
            _reuseFrozenEvaluation = reuseFrozenEvaluation;
            _reuseFrozenPreparationEvaluation = reuseFrozenEvaluation || reuseFrozenPreparationEvaluation;
            _cancellationToken = cancellationToken;
            _recordDigest = CharacterCreationFinalizationDigest.Compute(record);
            _previous = _naturalRecoveryAdmission; _naturalRecoveryAdmission = this;
        }
        // Roll and Complete have already admitted this exact pair, including
        // the actual dice for Roll. Reuse immutable reports only for repeated
        // preparation. Proposed admission and both final checks stay fresh.
        internal void ValidatePreparation(PersistedWorkspaceRecord record)
            => ValidateFence(record, _reuseFrozenPreparationEvaluation);
        internal void ValidateFinalFence(PersistedWorkspaceRecord record)
            => ValidateFence(record, _reuseFrozenEvaluation);
        internal void ThrowIfCancellationRequested() => _cancellationToken.ThrowIfCancellationRequested();
        internal void ValidateRecord(PersistedWorkspaceRecord record)
        {
            if (CharacterCreationFinalizationDigest.Compute(record) != _recordDigest) throw new IOException("recovery_exact_record_changed");
        }
        private void ValidateFence(PersistedWorkspaceRecord record, bool reuseFrozenEvaluation)
        {
            ThrowIfCancellationRequested();
            ValidateRecord(record);
            if (Current is null) return;
            Current.ValidateFinalFence(reuseFrozenEvaluation: reuseFrozenEvaluation, cancellationToken: _cancellationToken);
            if (_readmission?.AfterCapture is not { } capture || _readmission.AfterExecution is not { } execution
                || !(reuseFrozenEvaluation
                    ? execution.RevalidateFrozenTransaction(_after, capture, Store._retainedCharacterQueries!, _cancellationToken)
                    : execution.Revalidate(_after, capture, Store._retainedCharacterQueries!, _cancellationToken)))
                throw new IOException("recovery_proposed_environment_changed");
            ThrowIfCancellationRequested();
        }
        public void Dispose() => _naturalRecoveryAdmission = _previous;
    }
    private NaturalRecoveryWriteAdmission? NaturalRecoveryAdmissionFor(string path)
        => _naturalRecoveryAdmission is { } admission && ReferenceEquals(admission.Store, this)
            && PathComparer.Equals(admission.Path, System.IO.Path.GetFullPath(path)) ? admission : null;
    internal bool CanReuseRecoveryObservation => _retainedCharacterQueries is
        Chummer.Infrastructure.Xml.XmlCharacterFileQueries { HasImmutableEvaluationQueries2764: true };

    private static bool RecoveryExpected(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
        or ArgumentException or FormatException or OverflowException or System.Xml.XmlException or OperationCanceledException;
}
