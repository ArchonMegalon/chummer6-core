using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Xml;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Infrastructure.Workspaces;

public sealed class WorkspaceSessionPlaySource(IWorkspaceStore store, ICharacterSourceDataResolver sources) : ISessionPlayWorkspaceAuthoritySource, IAmmunitionPreviewSource
{
    public ISessionPlayOperationAuthority1139? BeginOperation1139(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        Action<SessionPlayAuthority> validateRuntime)
        => store is FileWorkspaceStore files
            ? files.BeginSessionOperation1139(owners, expected, lease, new(characterId), sources, project, validateRuntime) : null;

    public ISessionPlayOperationAuthority1139? BeginOperation1139(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => store is FileWorkspaceStore files
            ? files.BeginSessionOperation1139(owners, expected, lease, new(characterId), sources, project) : null;

    public SessionPlayAuthority ReadInitial(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => ReadInitial(owners, expected, lease, characterId, project, CancellationToken.None);

    public SessionPlayAuthority ReadInitial(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (store is not FileWorkspaceStore files)
            throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-store-unavailable"));
        // Retention and its final projection synchronously reimport the same
        // private XML. Share only raw XML parsing on this stack;
        // every archive, policy, owner and workspace admission still runs afresh.
        using var inputs = Chummer.Infrastructure.Xml.RetainedCharacterRuleSourceInputs.BeginNativePlayInputPreparation(
            () => expected.IsValid && owners.Capture() == expected && lease.Stamp == expected);
        var initialRead = new FileWorkspaceStore.InitialNativePlayProjection1414(files, owners, expected, lease,
            new(characterId), project, cancellationToken);
        var initialCapture = files.RetainInitialNativePlaySources(owners, expected, lease, new(characterId), sources, initialRead);
        cancellationToken.ThrowIfCancellationRequested();
        if (initialRead.Result is { } initialProjection) return initialProjection;
        return files.ReadSessionPlayCurrent5699(owners, expected, lease, new(characterId), sources,
            (saved, resolver, environment, current) =>
            {
                // This is also the immediate capture's postcommit readback. The
                // ordinary fresh admission above validates retained custody; bind
                // it to this exact operation before exposing a playable frame.
                Conflict(initialCapture is null || saved.LocalHistory?.LastRestore == initialCapture,
                    "session-initial-source-capture-readback-changed");
                return project(saved, resolver, environment, current);
            }, cancellationToken);
    }

    public SessionConditionTransferBinding ReadRecoveryCurrent(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => store is FileWorkspaceStore files ? files.ReadSessionContinuationCurrent5699(owners, expected, lease, new(characterId), sources, project,
            recoveryDisplay: true) : throw new SessionPlayException(SessionPlayFailures.Unavailable("recovery-current-source-unavailable"));
    public SessionCalendarContinuation ReadCalendarContinuation(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId, SessionPlayAuthority before,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => store is FileWorkspaceStore files ? files.ReadCalendarContinuation(owners, expected, lease, new(characterId), before, sources, project)
            : throw new SessionPlayException(SessionPlayFailures.Unavailable("calendar-continuation-source-unavailable"));
    public SessionPlayAuthority ReadCurrent5699(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => ReadCurrent5699(owners, expected, lease, characterId, project, CancellationToken.None);

    public SessionPlayAuthority ReadCurrent5699(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        CancellationToken cancellationToken)
        => store is FileWorkspaceStore files ? files.ReadSessionPlayCurrent5699(owners, expected, lease, new(characterId), sources, project, cancellationToken)
            : throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-store-unavailable"));

    SessionPlayAuthority IAmmunitionPreviewSource.ReadAmmunitionPreview(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId, WorkspaceAmmunitionPreviewRead preview,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        CancellationToken cancellationToken)
        => store is FileWorkspaceStore files
            ? files.ReadSessionPlayCurrent5699(owners, expected, lease, new(characterId), sources, project, cancellationToken, preview)
            : throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-store-unavailable"));

    SessionConditionTransferBinding IAmmunitionPreviewSource.ReadContinuedAmmunitionPreview(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId, WorkspaceAmmunitionPreviewRead preview,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        CancellationToken cancellationToken)
        => store is FileWorkspaceStore files
            ? files.ReadSessionContinuationCurrent5699(owners, expected, lease, new(characterId), sources, project,
                cancellationToken: cancellationToken, preview: preview)
            : throw new SessionPlayException(SessionPlayFailures.Unavailable("session-continuation-custody-unavailable"));

    public SessionConditionTransferBinding ReadContinuationCurrent5699(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => ReadContinuationCurrent5699(owners, expected, lease, characterId, project, CancellationToken.None);

    public SessionConditionTransferBinding ReadContinuationCurrent5699(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        CancellationToken cancellationToken)
        => store is FileWorkspaceStore files ? files.ReadSessionContinuationCurrent5699(owners, expected, lease, new(characterId), sources, project,
            cancellationToken: cancellationToken)
            : throw new SessionPlayException(SessionPlayFailures.Unavailable("session-continuation-custody-unavailable"));

    public SessionConditionTransferBinding ReadContinuation(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, SessionPlayAuthority> project)
        => store is FileWorkspaceStore files ? files.ReadSessionContinuation5485(owners, expected, lease, new(characterId), sources, project)
            : throw new SessionPlayException(SessionPlayFailures.Unavailable("session-continuation-custody-unavailable"));
    public SessionPlayAuthority Read(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected, IOwnerContextLease lease,
        string characterId, Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, SessionPlayAuthority> project)
        => store is FileWorkspaceStore files ? files.ReadSessionPlay5262(owners, expected, lease, new(characterId), sources, project)
            : throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-store-unavailable"));
}

public sealed partial class FileWorkspaceStore
{
    private void CheckInitialPlayOwner(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected, IOwnerContextLease lease)
        => Conflict(expected.IsValid && owners.Capture() == expected && lease.Stamp == expected, "session-owner-lease-changed");

    internal WorkspaceContinuationRestoreReceipt? RetainInitialNativePlaySources(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id, ICharacterSourceDataResolver sources,
        InitialNativePlayProjection1414? initialRead = null)
        => NativeSessionPlayInitialization.Retain(this, owners, expected, lease, id, sources, initialRead);

    internal WorkspaceContinuationRestoreReceipt? EnrollInitialNativePlaySources(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id, ICharacterSourceDataResolver sources,
        InitialNativePlayProjection1414? initialRead = null)
    {
        CheckInitialPlayOwner(owners, expected, lease);
        string? path = TryGetPath(expected.Owner, id);
        if (path is null) throw new SessionPlayException(SessionPlayFailures.Unavailable("owner-workspace-unavailable"));
        InitialNativePlayObservation initial;
        var queries = _retainedCharacterQueries;
        initialRead?.ThrowIfCancellationRequested();
        using var initialCompletion = new InitialNativePlayCompletion(this, owners, expected, lease, id, path);
        using (var operation = AcquireWorkspaceOperation(expected.Owner, path, recoverStaleTempFiles: false))
        {
            var record = ReadPrivateRecord(path);
            // Existing retained environments use the normal fresh admission below.
            // Historical custody is never replaced with the installation's rules.
            if (record.RetainedRuleSources?.CurrentEnvironment is not null) return null;
            Conflict(TryMaterializeRecord(record, out _, out _, out _, out bool migration) && !migration,
                "session-initial-current-record-required");
            if (queries is null)
                throw new SessionPlayException(SessionPlayFailures.Unavailable("session-initial-native-source-unavailable"));
            if (!SupportsWorkspacePrivateRuleSourceClosureRestore || !ValidRestoreOwner(expected.Owner)
                || !ReferenceEquals(queries, _retainedCharacterQueries)
                || !PathComparer.Equals(TryGetPath(expected.Owner, id), path)
                || !TrySecureExistingWorkspaceDirectory(expected.Owner, allowLegacyMigration: false))
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            var observed = ReadPrivateClosureTargetUnderLease(expected.Owner, id, path, out var previous, out var saved,
                initialNativeCompletion: initialCompletion);
            if (saved is null)
                throw new SessionPlayException(SessionPlayFailures.Unavailable("session-initial-native-source-unavailable"));
            Conflict(!HasPendingGearEquipment(saved), "session-initial-pending-workspace-operation");
            initial = ValidateInitialNativePlayObservation(previous, saved, observed);
            initialCompletion.SealInitial(previous!, saved);
        }
        // The journal transaction and original owner lease remain held; release
        // the workspace lock before source preparation and canonical activation.
        // The observation belongs only to this call; it is never cached or lent
        // to the independent supplied-document entry point.
        using var projections2354 = FileSystemCharacterSourceDataResolver.BeginCaptureProjections2354();
        var receipt = EnrollNativePlayObservation(owners, expected, lease, initial, sources, queries, initialRead,
            initialCompletion.Ready ? initialCompletion : null);
        CheckInitialPlayOwner(owners, expected, lease);
        return receipt;
    }

    private sealed record InitialNativePlayObservation(WorkspaceStoredDocument Saved,
        PersistedWorkspaceRecord Record, PrivateClosureRestoreTarget Target);

    private static InitialNativePlayObservation ValidateInitialNativePlayObservation(PersistedWorkspaceRecord? record,
        WorkspaceStoredDocument saved, PrivateClosureRestoreTarget observed)
    {
        if (record is null
            || observed.Result is not { Outcome: WorkspaceContinuationRestoreOutcome.Available, Target.Exists: true }
            || observed.Snapshot is not { } snapshot || observed.Binding is not null
            || record.LocalHistory != saved.LocalHistory
            || snapshot.Workspace.ContentRevision != saved.ContentRevision
            || snapshot.Workspace.SavedRevision != saved.SavedRevision
            || snapshot.Workspace.LastUpdatedUtc != saved.LastUpdatedUtc
            || Digest(snapshot.Workspace.Document) != Digest(saved.Document))
            throw WorkspacePrivateRuleSourceClosure.Rejected();
        NativeSessionPlayInitialization.ValidateNativeSavedRunner(saved);
        RequireInitialNativeCompletionSources(record, saved);
        return new(saved, record, observed);
    }

    // Native first-use is a source-only enrollment of an already saved local
    // workspace. Keep canonical activation/receipt storage and its recovery path,
    // but do not manufacture a portable import decision or an incoming execution.
    internal WorkspaceContinuationRestoreReceipt EnrollExistingNativePlaySources(
        IOwnerContextLeaseAccessor owners, OwnerContextStamp expected, IOwnerContextLease lease,
        WorkspaceStoredDocument saved, ICharacterSourceDataResolver sources, ICharacterFileQueries queries,
        InitialNativePlayProjection1414? initialRead = null)
    {
        CheckInitialPlayOwner(owners, expected, lease);
        var owner = expected.Owner;
        if (!SupportsWorkspacePrivateRuleSourceClosureRestore || !ValidRestoreOwner(owner)
            || !ReferenceEquals(queries, _retainedCharacterQueries) || TryGetPath(owner, saved.Id) is not { } path
            || !TrySecureExistingWorkspaceDirectory(owner, allowLegacyMigration: false))
            throw WorkspacePrivateRuleSourceClosure.Rejected();
        InitialNativePlayObservation initial;
        using (var operation = AcquireWorkspaceOperation(owner, path, recoverStaleTempFiles: false))
        {
            // Supplied documents never inherit an ID-route observation. Read
            // independently and compare exact history, revisions, time and bytes.
            var observed = ReadPrivateClosureTargetUnderLease(owner, saved.Id, path, out var record);
            initial = ValidateInitialNativePlayObservation(record, saved, observed);
        }
        return EnrollNativePlayObservation(owners, expected, lease, initial, sources, queries, initialRead);
    }

    private WorkspaceContinuationRestoreReceipt EnrollNativePlayObservation(
        IOwnerContextLeaseAccessor owners, OwnerContextStamp expected, IOwnerContextLease lease,
        InitialNativePlayObservation initial, ICharacterSourceDataResolver sources, ICharacterFileQueries queries,
        InitialNativePlayProjection1414? initialRead, InitialNativePlayCompletion? initialCompletion = null)
    {
        CheckInitialPlayOwner(owners, expected, lease);
        initialRead?.ThrowIfCancellationRequested();
        var owner = expected.Owner;
        var saved = initial.Saved;
        var previous = initial.Record;
        var observed = initial.Target;
        using var history = WorkspacePrivateRuleSourceClosureCompletion.BeginHistoryObservation();
        using var recovery = OpenRecordRuleSources(owner, saved.Id, previous);
        using var semantics = new RestoreSemanticOperation3287(lease, expected, TimeProvider.System, null, default);
        var snapshotToRetain = observed.Snapshot!;
        // This is exactly AdmitRetainedCurrentEnvironment's storage context:
        // same owner/id/revisions/document, mechanics-only timestamp and no ledger.
        // The portable snapshot below retains the actual timestamp and full ledger.
        var storage = new WorkspaceContinuationSnapshot(owner.NormalizedValue,
            new(saved.Id, saved.Document, DateTimeOffset.UnixEpoch, saved.ContentRevision, saved.SavedRevision), []);
        var capture = CaptureInitialNativePlaySources(saved, sources, recovery);
        initialRead?.ThrowIfCancellationRequested();
        RestoreSemanticOperation3287.Observation? observation;
        try { observation = semantics.ObserveNativeStorage(storage, capture, queries, recovery,
            initialCompletion is null ? null : initialCompletion.ValidateHistory); }
        finally { initialCompletion?.Dispose(); }
        initialRead?.ThrowIfCancellationRequested();
        var canonical = observation is null
            ? CharacterCurrentRuleEnvironmentAdmission.AdmitCurrentEnvironment(
                new WorkspaceStoredDocument(saved.Id, saved.Document, saved.ContentRevision, saved.SavedRevision,
                    DateTimeOffset.UnixEpoch).WithValidatedCreationReceiptHistory(recovery), capture, queries, default) : null;
        var execution = observation?.Execution ?? canonical?.Execution;
        var blockers = observation?.Blockers ?? canonical!.Blockers;
        if (execution is null) throw new WorkspaceCurrentRuleEnvironmentUnavailableException(blockers);
        var environment = WorkspacePrivateRuleSourceClosure.DescribeCurrentEnvironment(snapshotToRetain, capture,
            execution.ExecutionProfile, execution.ExecutionProfileFingerprint, blockers);
        if (!PrivateCurrentRuleEnvironmentAdmission.TryAdmit(storage, capture, environment, queries, default,
                out var current, out var rejected, null, semantics, RestoreSemanticRole3287.StoredNewWorkspace, recovery)
            || current is null) throw new WorkspaceCurrentRuleEnvironmentUnavailableException(rejected);
        // The canonical codec checks the full closure, frozen history and exact
        // archive bytes once. Its internally owned decode never traverses a wire.
        var retained = new Dictionary<string, CharacterCreationRuleSourceCapture>(StringComparer.Ordinal);
        long retainedBytes = 0;
        foreach (var reference in previous.RetainedRuleSources?.References ?? [])
        {
            if ((retainedBytes = checked(retainedBytes + reference.ByteLength)) > WorkspacePrivateRuleSourceClosureBinding.MaximumBytes
                || recovery is null || !recovery.TryRecoverRuleSourceCapture(reference.CaptureDigest, out var historical)
                || historical is null) throw WorkspacePrivateRuleSourceClosure.Rejected();
            retained.Add(reference.CaptureDigest, historical);
        }
        var campaigns = new List<CharacterCreationCommittedCampaign>(previous.RetainedRuleSources?.CommittedDraftCampaigns ?? []);
        if (previous.RetainedRuleSources?.CommittedCampaign is { } committed) campaigns.Add(committed);
        var candidate = WorkspacePrivateRuleSourceClosure.PrepareForNativeEnrollment(snapshotToRetain,
            capture, environment, previous.AuthenticatedHistory, retained, campaigns);
        // Prewarm only the decoded candidate's eligible completion calculation,
        // before the bounded publication window. Earlier record observations
        // cannot seed this separate slot; every store borrower keeps its own
        // live recovery, archive/source/campaign checks and publication fences.
        using var completion = new WorkspacePrivateRuleSourceClosure.IncomingCompletion(
            owner.IsLocalSingleUser ? owner : new(owner.NormalizedValue), queries);
        bool canBorrowCompletion;
        using (var candidateRecovery = new WorkspacePrivateRuleSourceClosure.ObservationRecovery(candidate, queries))
        using (var projection = completion.Bind(candidate, candidateRecovery, default))
        {
            canBorrowCompletion = projection is not null;
            // Projection reuse is optional. Every enrollment must validate the
            // candidate history against its own decoded continuation.
            if (!WorkspacePrivateRuleSourceClosureCompletion.ValidateHistoryObservation(
                    candidate.Snapshot, (ICharacterCreationRuleSourceRecovery?)projection ?? candidateRecovery))
                throw WorkspacePrivateRuleSourceClosure.Rejected();
        }
        initialRead?.ThrowIfCancellationRequested();
        var fresh = CaptureInitialNativePlaySources(saved, sources, recovery, capture.CompatibilityProfile);
        if (!PrivateCurrentRuleEnvironmentAdmission.TryAdmit(storage, fresh, environment, queries, default,
                out _, out rejected, null, semantics, RestoreSemanticRole3287.StoredNewWorkspace, recovery))
            throw new WorkspaceCurrentRuleEnvironmentUnavailableException(rejected);
        if (recovery is not null && !recovery.ValidateRetainedRuleSources()) throw WorkspacePrivateRuleSourceClosure.Rejected();
        CheckInitialPlayOwner(owners, expected, lease);
        Guid operationId = Guid.NewGuid();
        string admissionDigest = Digest(new { Contract = "chummer.native-local-source-enrollment/v1",
            Operation = operationId, Owner = expected, Target = observed.Result.Target,
            observed.RecordDigest, Binding = candidate.Binding });
        var expires = TimeProvider.System.GetUtcNow() + TimeSpan.FromMinutes(5);
        // The screen can retire during preparation. Once publication starts,
        // finish the write and any receipt recovery before honoring cancellation.
        initialRead?.ThrowIfCancellationRequested();
        semantics.BeginPublicationWindow(expires);
        // The durable schema intentionally uses the existing activation receipt.
        // It preserves character/source, portable and authenticated history bytes;
        // it does not introduce a second kind of playable record.
        using var review = new WorkspacePrivateRuleSourceClosureRestoreReview(this, expected, null,
            candidate.Binding, expires, observed.Result, observed.RecordDigest, operationId, admissionDigest)
            { CaptureOnly = true, RoamingBaseDigest = observed.Result.Target!.SnapshotDigest };
        using var admission = new PrivateClosureRestoreAdmission(review, lease, TimeProvider.System, default, current)
            { DeferLocalCaptureReopen = true, NewWorkspaceStorageSemantics = semantics,
                LocalCompletion = canBorrowCompletion ? completion : null };
        WorkspaceContinuationRestoreResult result;
        bool recoveredWrite = false;
        try { result = RestorePrivateClosure(admission, candidate); }
        catch (Exception error) when (WorkspacePrivateRuleSourceClosure.IsFailure(error))
        {
            // Never replay an uncertain write. Reconcile this exact receipt via
            // the same store recovery path; even recovered output needs fresh Play.
            CheckInitialPlayOwner(owners, expected, lease);
            var recovered = RecoverPrivateClosureRestore(owner, saved.Id, operationId, admissionDigest);
            if (recovered.Outcome != WorkspaceContinuationRestoreOutcome.Recovered || recovered.Receipt != admission.Receipt)
                throw new SessionPlayException(SessionPlayFailures.Unavailable("session-initial-source-capture-recovery-required"));
            result = recovered with { Outcome = WorkspaceContinuationRestoreOutcome.Applied };
            recoveredWrite = true;
        }
        CheckInitialPlayOwner(owners, expected, lease);
        Conflict(result.Outcome == WorkspaceContinuationRestoreOutcome.Applied && result.Receipt is not null,
            NativeSessionPlayInitialization.CaptureFailureCode(result));
        // Only a definite commit may lend its still-owned semantic observation to
        // its immediate readback. Recovery, later previews and confirmation stay fresh.
        initialRead?.ThrowIfCancellationRequested();
        if (!recoveredWrite) initialRead?.ReadBack(result.Receipt!, semantics);
        return result.Receipt!;
    }

    // Called only after the ordinary store read has replayed the full completion,
    // draft and campaign history. These restrictions select the new case; a
    // Finalization via completion uses Priority or Sum-to-Ten. The XML "ai"
    // field describes the character and cannot identify the creation workflow.
    private static void RequireInitialNativeCompletionSources(PersistedWorkspaceRecord record, WorkspaceStoredDocument saved)
    {
        if (record.RetainedRuleSources is not { } retained) return;
        var state = saved.Document.AuxiliaryState;
        // The ordinary read has validated this exact saved history. A legal
        // Career save can advance it without enrolling a current environment;
        // the completion receipt remains frozen at its original revision.
        // Enrollment still recovers only that receipt's retained sources and
        // admits the current XML, equipment and ammunition before publication.
        Conflict(retained is { CurrentEnvironment: null, PrivateClosureBinding: null, ActivatedClosureBinding: null,
                RestoreReceipts: null, RestoreEvidence: null, LifeModuleOriginal: null }
            && saved.LocalHistory is { ImportedThroughRevision: 0, LastRestore: null, LocalAdoption: null }
            && state.CharacterCreationFinalizationReceipts is { Count: 1 } receipts
            && receipts[0].Receipt is { CharacterCreated: true } receipt
            && receipt.BuildMethod is CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen
            && receipt.ContentRevision > 0 && receipt.ContentRevision <= saved.ContentRevision
            && saved.ContentRevision == saved.SavedRevision
            && state.CharacterCreationFinalizationArchive?.CompletionAuthority is { SelectedReplay: not null } authority
            && authority.Schema is CharacterCreationCompletionAuthority.SchemaV3 or CharacterCreationCompletionAuthority.SchemaV4
            && receipt.CompletionAuthorityDigest == authority.AuthorityDigest
            && authority.Proposal.RuleSourceExecutionSchema is not null
            && (authority.Proposal.CampaignAuthority is null) == (retained.CommittedCampaign is null)
            && retained.Uses.Count(use => use.ReceiptDigest == receipt.ReceiptDigest
                && use.CaptureDigest == authority.Proposal.RuleSourceCaptureDigest) == 1,
            "session-initial-retained-source-required");
    }

    private static CharacterCreationRuleSourceCapture CaptureInitialNativePlaySources(WorkspaceStoredDocument saved,
        ICharacterSourceDataResolver sources, RetainedRuleSourceWorkspace? recovery, string? compatibilityProfile = null)
    {
        if (recovery is not null)
        {
            // Select the completion's proven capture, never a draft, an arbitrary
            // historical reference, or today's installed rules. Recapture changes
            // only the character and verifies the exact retained source closure.
            string? digest = saved.Document.AuxiliaryState.CharacterCreationFinalizationArchive?
                .CompletionAuthority?.Proposal.RuleSourceCaptureDigest;
            if (digest is null || !recovery.TryRecoverRuleSourceCapture(digest, out var original) || original is null)
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            string profile = compatibilityProfile ?? original.CompatibilityProfile
                ?? Chummer5aLegacyImportCompatibility.ProfileV2;
            if (original.IntegrityDigest != digest
                || original.CompatibilityProfile is not null && original.CompatibilityProfile != profile)
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            if (original.SourcebookSelection is not null || original.CompatibilityProfile is null)
            {
                // A verified, receipt-bound completion can keep its sourcebook
                // observations in an outer envelope. The original archive stays
                // in history. Build a separate, untrusted current-source candidate
                // and verify the full policy and dependency recipe from its bytes.
                byte[] archive = original.ExportPrivateInputs();
                try
                {
                    var inputs = FileSystemCharacterSourceDataResolver.ImportCaptureInputs(archive, digest);
                    if (!inputs.IsPortable || !original.MatchesOriginalCharacter(inputs.CharacterXml))
                        throw WorkspacePrivateRuleSourceClosure.Rejected();
                    var candidate = original.SourcebookSelection is not null
                        ? inputs.ForNativePlaySourcebookObservation(profile)
                        : inputs.BindLegacyImport(profile);
                    byte[] bytes = candidate.Export();
                    try
                    {
                        if (!FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(bytes,
                                RetainedCharacterRuleSourceInputs.Digest(bytes), out var restored)
                            || restored is null || restored.CompatibilityProfile != profile
                            || restored.EffectivePolicyDigest != original.EffectivePolicyDigest
                            || !restored.MatchesOriginalCharacter(inputs.CharacterXml))
                            throw WorkspacePrivateRuleSourceClosure.Rejected();
                        original = restored;
                    }
                    finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
                }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(archive); }
            }
            if (FileSystemCharacterSourceDataResolver.ObserveCompletedNativePlay(
                original, saved.Document.Content) is not { } current
                || current.CompatibilityProfile != profile || !current.MatchesOriginalCharacter(saved.Document.Content))
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            return current;
        }
        if (compatibilityProfile is not null) return NativeSessionPlayInitialization.Capture(saved, sources, compatibilityProfile);
        try { return NativeSessionPlayInitialization.Capture(saved, sources, Chummer5aLegacyImportCompatibility.ProfileV2); }
        catch (WorkspaceCurrentRuleEnvironmentUnavailableException error)
            when (error.Blockers is ["chummer5a-import.unsupported-xpathfilter"])
        { return NativeSessionPlayInitialization.Capture(saved, sources, Chummer5aLegacyImportCompatibility.ProfileV3); }
    }

    internal SessionPlayAuthority ReadSessionPlay5262(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id, ICharacterSourceDataResolver unboundSources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, SessionPlayAuthority> project)
        => ReadSessionPlayCurrent5699(owners, expected, lease, id, unboundSources,
            (saved, sources, environment, _) => project(saved, sources, environment));

    internal SessionPlayAuthority ReadSessionPlayCurrent5699(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id, ICharacterSourceDataResolver unboundSources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        CancellationToken cancellationToken = default, WorkspaceAmmunitionPreviewRead? preview = null)
        => ReadSessionObservation5485(owners, expected, lease, id, unboundSources,
            (saved, sources, environment, _, context) => project(saved, sources, environment, context),
            cancellationToken: cancellationToken, preview: preview);

    internal SessionConditionTransferBinding ReadSessionContinuation5485(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id, ICharacterSourceDataResolver unboundSources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, SessionPlayAuthority> project)
        => ReadSessionContinuationCurrent5699(owners, expected, lease, id, unboundSources,
            (saved, sources, environment, _) => project(saved, sources, environment));

    internal SessionConditionTransferBinding ReadSessionContinuationCurrent5699(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id, ICharacterSourceDataResolver unboundSources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        bool recoveryDisplay = false, CancellationToken cancellationToken = default, WorkspaceAmmunitionPreviewRead? preview = null)
        => ReadSessionObservation5485(owners, expected, lease, id, unboundSources, (saved, sources, environment, slot, context) =>
        {
            Conflict(saved.LocalHistory is not null && saved.ContentRevision == saved.SavedRevision
                && !string.IsNullOrWhiteSpace(environment) && !string.IsNullOrWhiteSpace(slot), "session-continuation-custody-unavailable");
            var binding = new SessionConditionTransferBinding(project(saved, sources, environment, context), saved.ContentRevision, saved.SavedRevision,
                saved.LocalHistory!.IncarnationId, slot!, saved.Document.AuxiliaryStateDigest, Digest(expected))
                { CurrentWizardReceipts = saved.Document.AuxiliaryState.WorkspaceWizardReceipts ?? [] };
            // Only the recovery display needs this checkpoint; keep existing continuation
            // bindings (including persisted focus reviews) byte-for-byte unchanged.
            if (!recoveryDisplay) return binding;
            if (binding.Authority.AiCondition10904 is not null) SessionAiConditionTransfer10984.ValidateAuthority(binding.Authority);
            else SessionPlayInitialConditionSource5412.Validate(binding.Authority);
            return binding with { PlayCheckpoint5712 = SessionAmmunitionSettlementRules5712.Identity(saved.Document.AuxiliaryState.SessionPlaySettlement5712) };
        }, cancellationToken: cancellationToken, preview: preview);

    internal SessionCalendarContinuation ReadCalendarContinuation(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id, SessionPlayAuthority beforeAuthority, ICharacterSourceDataResolver unboundSources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => ReadSessionObservation5485(owners, expected, lease, id, unboundSources, (saved, sources, environment, slot, current) =>
        {
            // Calendar custody needs the retained context for native runners too.
            // Authority projection still receives a context only for imported
            // profiles, just as the ordinary Play read does.
            SessionPlayAuthority ProjectCalendarAuthority(WorkspaceStoredDocument document,
                ICharacterSourceDataResolver resolver, string? digest, CharacterCurrentRuleEnvironmentContext context)
                => project(document, resolver, digest,
                    CurrentCharacterRuleSourceSemantics.IsImportedPriorityCareerProfile5667(
                        context.SemanticsProfile, context.SemanticsFingerprint) ? context : null);
            Conflict(saved.ContentRevision == saved.SavedRevision && saved.LocalHistory is not null && current is not null
                && !string.IsNullOrWhiteSpace(slot) && !string.IsNullOrWhiteSpace(environment), "calendar-continuation-custody-unavailable");
            var receipts = saved.Document.AuxiliaryState.WorkspaceWizardReceipts ?? [];
            Conflict(WorkspaceWizardTransaction.ValidLedger(id, saved.ContentRevision, receipts), "calendar-continuation-receipt-invalid");
            var matches = receipts.Where(x => x.CommittedRevision == saved.ContentRevision).ToArray();
            Conflict(matches.Length == 1, "calendar-continuation-receipt-missing");
            var receipt = matches[0];
            Conflict(receipt.OwnerId == expected.Owner.NormalizedValue && beforeAuthority.Binding.OwnerId == receipt.OwnerId
                && beforeAuthority.Binding.Version.CharacterId == id.Value
                && beforeAuthority.Binding.Version.VersionId == receipt.PreviousRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "calendar-continuation-predecessor-mismatch");
            string path = TryGetPath(expected.Owner, id)!;
            var record = ReadPrivateRecord(path);
            using var recovery = OpenRecordRuleSources(expected.Owner, id, record);
            Conflict(recovery is not null, "calendar-continuation-original-source-unavailable");
            SessionCalendarContinuation? result = null;
            foreach (var reference in record.RetainedRuleSources!.References)
            {
                if (!recovery!.TryRecoverRuleSourceCapture(reference.CaptureDigest, out var capture) || capture is null) continue;
                var inputs = Chummer.Infrastructure.Xml.RetainedCharacterRuleSourceInputs.Import(capture.ExportPrivateInputs(), capture.IntegrityDigest);
                var original = saved with { ContentRevision = receipt.PreviousRevision, SavedRevision = receipt.PreviousRevision,
                    Document = saved.Document with { State = saved.Document.State with { Payload = inputs.CharacterXml,
                        AuxiliaryState = saved.Document.AuxiliaryState with { WorkspaceWizardReceipts = receipts.Count == 1 ? null : receipts.Where(x => x != receipt).ToArray() } } } };
                if (Digest(original.Document.State) != beforeAuthority.Binding.SourceDigest && receipts.Count == 1)
                    original = original with { Document = original.Document with { State = original.Document.State with {
                        AuxiliaryState = original.Document.AuxiliaryState with { WorkspaceWizardReceipts = [] } } } };
                if (Digest(original.Document.State) != beforeAuthority.Binding.SourceDigest) continue;
                var prior = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(original, capture, _retainedCharacterQueries!);
                Conflict(prior is not null && prior.VerifyRetainedArchive() && prior.SemanticsProfile == current!.SemanticsProfile
                    && prior.SemanticsFingerprint == current.SemanticsFingerprint, "calendar-continuation-original-source-invalid");
                var recaptured = capture.RecaptureCurrentEnvironment(saved.Document.Content, prior!.SemanticsProfile, prior.SemanticsFingerprint);
                Conflict(recaptured?.IntegrityDigest == current!.Capture.IntegrityDigest, "calendar-continuation-source-closure-changed");
                var originalSources = capture.CreateCurrentEnvironmentResolution(prior.SemanticsProfile, prior.SemanticsFingerprint)?.Resolver;
                Conflict(originalSources is not null && WorkspaceWizardTransaction.IsCalendarSuccessor(original, saved,
                    expected.Owner.NormalizedValue, originalSources, receipt), "calendar-continuation-receipt-diverged");
                string originalEnvironment = Digest(new { capture.IntegrityDigest, capture.EffectivePolicyDigest,
                    ExecutionProfile = prior.SemanticsProfile, ExecutionProfileFingerprint = prior.SemanticsFingerprint });
                var observedBefore = ProjectCalendarAuthority(original, originalSources!, originalEnvironment, prior);
                // Preserve historical capability interpretation; only the existing compatibility rule may normalize it.
                Conflict(SessionCalendarContinuationRules.MatchesOriginalAuthority(beforeAuthority, observedBefore)
                    || HasCalendarOriginalAuthority(path, expected.Owner.NormalizedValue, saved, slot!, beforeAuthority, originalEnvironment),
                    "calendar-continuation-original-authority-diverged");
                var binding = new SessionConditionTransferBinding(beforeAuthority, original.ContentRevision, original.SavedRevision,
                    saved.LocalHistory!.IncarnationId, slot!, original.Document.AuxiliaryStateDigest, Digest(expected));
                Conflict(result is null, "calendar-continuation-original-ambiguous");
                result = new(receipt, binding, ProjectCalendarAuthority(saved, sources, environment, current!), "", 0, "", "");
                Conflict(prior.VerifyRetainedArchive(), "calendar-continuation-original-source-changed");
            }
            Conflict(result is not null && recovery!.ValidateRetainedRuleSources(), "calendar-continuation-original-source-unavailable");
            return result!;
        }, includeCurrentContext: true);

    // Imported projections bind invocation metadata as well as the character.
    // Reconcile the journal's original acknowledgement with the repository-owned
    // canonical receipt instead of inventing the historical invocation's digests.
    // The caller already matched exact preimage XML/auxiliary bytes and recaptured
    // the same source closure; the existing acknowledgement rules bind condition,
    // revision, owner, runtime and the retained environment to that original.
    private bool HasCalendarOriginalAuthority(string path, string owner, WorkspaceStoredDocument saved,
        string slot, SessionPlayAuthority authority, string environment)
    {
        var entries = ReadConditionOriginals5472(path, owner, saved.Id).Entries.Where(x =>
            authority.Binding.Version.VersionId == x.Receipt.RecordedRevision.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        if (entries.Length != 1) return false;
        var original = entries[0];
        var canonical = saved.Document.AuxiliaryState.SessionConditionTransfers?.SingleOrDefault(x =>
            x.Intent.Review.OperationId == original.Receipt.Intent.Review.OperationId);
        if (canonical is null || Digest(canonical) != Digest(original.Receipt)
            || canonical.EnvironmentDigest != environment
            || canonical.Intent.Review.Canonical.IncarnationId != saved.LocalHistory!.IncarnationId
            || canonical.Intent.Review.Canonical.SlotGeneration != slot) return false;
        var acknowledgement = new SessionConditionTransferReceipt(canonical, authority, "");
        acknowledgement = acknowledgement with { Digest = Digest(acknowledgement) };
        SessionConditionTransferRules.ValidateAcknowledgement(acknowledgement, canonical.Intent);
        return true;
    }

    private TResult ReadSessionObservation5485<TResult>(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id, ICharacterSourceDataResolver unboundSources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, string?, CharacterCurrentRuleEnvironmentContext?, TResult> project,
        bool includeCurrentContext = false, PlayOperationRead1139? playOperation = null, CancellationToken cancellationToken = default,
        WorkspaceAmmunitionPreviewRead? preview = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        void CheckOwner() => SessionPlayEncoding.Conflict(expected.IsValid && owners.Capture() == expected && lease.Stamp == expected, "session-owner-lease-changed");
        CheckOwner();
        string? path = TryGetPath(expected.Owner, id);
        if (path is null) throw new SessionPlayException(SessionPlayFailures.Unavailable("owner-workspace-unavailable"));
        IDisposable? operation = AcquireWorkspaceOperation(expected.Owner, path, recoverStaleTempFiles: false, cancellationToken: cancellationToken);
        SessionPlayReadScope? sessionRead = null;
        GearCurrentEnvironment? current = null;
        try
        {
            var record = ReadPrivateRecord(path);
            // Do not repair/migrate a record or replace a missing retained current
            // closure with ambient source bytes at this new mechanical read boundary.
            if (!TryMaterializeRecord(record, out _, out _, out _, out bool migration) || migration
                || record.RetainedRuleSources is { CurrentEnvironment: null })
                throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-admission-unavailable"));
            // This synchronous source observation already owns the workspace and
            // original-owner leases. Bind the complete document/history up front so
            // the ordinary store read and final admission share one exact evaluation.
            // The helper still validates the full record, ledger and fresh archives;
            // only an explicit durable operation may retain private issued evidence.
            cancellationToken.ThrowIfCancellationRequested();
            sessionRead = BeginSessionPlayReadScope(owners, expected, lease, id, path, record, playOperation, cancellationToken);
            if (preview is not null && (sessionRead is null || playOperation is not null))
                throw new SessionPlayException(SessionPlayFailures.Conflict("session-equipment-changed"));
            GearCurrentEnvironment? environment;
            var read = sessionRead is null
                ? ReadGearWorkspaceCoreUnderLease(expected.Owner, id, path, owners, lease, expected,
                    deferFreeSpriteReadObservation: false, out _, out environment,
                    completeReadObservation: true, cancellationToken: cancellationToken, playOperation: playOperation)
                : sessionRead.Read(out environment, cancellationToken, preview);
            current = environment;
            cancellationToken.ThrowIfCancellationRequested();
            if (!read.Success || read.Value is not { } saved || HasPendingGearEquipment(saved))
                throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-admission-unavailable"));
            var resolver = current is null ? unboundSources : current.Capture.CreateCurrentEnvironmentResolution(
                current.Execution.ExecutionProfile, current.Execution.ExecutionProfileFingerprint)?.Resolver
                    ?? throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-resolution-unavailable"));
            string? environmentDigest = current is null ? null : SessionPlayEncoding.Digest(new {
                current.Capture.IntegrityDigest, current.Capture.EffectivePolicyDigest,
                current.Execution.ExecutionProfile, current.Execution.ExecutionProfileFingerprint });
            CharacterCurrentRuleEnvironmentContext? context = null;
            if (current is not null && (includeCurrentContext || CurrentCharacterRuleSourceSemantics.IsImportedPriorityCareerProfile5667(
                    current.Execution.ExecutionProfile, current.Execution.ExecutionProfileFingerprint)
                || CurrentCharacterRuleSourceSemantics.IsImportedAiConditionProfile10990(
                    current.Execution.ExecutionProfile, current.Execution.ExecutionProfileFingerprint)))
            {
                context = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(saved,
                    current.Capture, _retainedCharacterQueries!, cancellationToken);
                if (context is null || context.SemanticsProfile != current.Execution.ExecutionProfile
                    || context.SemanticsFingerprint != current.Execution.ExecutionProfileFingerprint
                    || !context.VerifyRetainedArchive())
                    throw new SessionPlayException(SessionPlayFailures.Unavailable("session-imported-current-context-unavailable"));
            }
            cancellationToken.ThrowIfCancellationRequested();
            // Taking a calculation consumes the ticket but must not defeat
            // retirement of its issuing frame while this lease is in flight.
            void CheckPreviewDisplay()
            {
                if (preview is EquipmentCalculation { IsDisplayCurrent: false })
                    throw new SessionPlayException(SessionPlayFailures.Conflict("session-equipment-changed"));
            }
            CheckPreviewDisplay();
            var result = project(saved, resolver, environmentDigest, ReadContinuationSlotUnderLease(path), context);
            cancellationToken.ThrowIfCancellationRequested();
            if (context is not null && !context.VerifyRetainedArchive())
                throw new SessionPlayException(SessionPlayFailures.Unavailable("session-imported-current-context-changed"));
            current?.ValidateCompleteReadObservation(cancellationToken); CheckOwner();
            cancellationToken.ThrowIfCancellationRequested();
            CheckPreviewDisplay();
            if (playOperation is not null && sessionRead is not null && current is not null)
            {
                // Transfer only a fully admitted read using the closed immutable query
                // implementation. The operation retains the exact workspace lock; no
                // snapshot is donated to preview, another command or a later lease.
                playOperation.Retain(new(operation, sessionRead, current, saved, resolver, environmentDigest, context,
                    result as SessionPlayAuthority));
                operation = null; sessionRead = null; current = null;
            }
            return result;
        }
        finally
        {
            try { current?.Dispose(); }
            finally { try { sessionRead?.Dispose(); } finally { operation?.Dispose(); } }
        }
    }
}
