using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Infrastructure.Workspaces;

public sealed class WorkspaceSessionPlaySource(IWorkspaceStore store, ICharacterSourceDataResolver sources) : ISessionPlayWorkspaceAuthoritySource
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
    {
        if (store is not FileWorkspaceStore files)
            throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-store-unavailable"));
        // Retention and its final projection synchronously reimport the same
        // private XML. Share only raw XML parsing on this stack;
        // every archive, policy, owner and workspace admission still runs afresh.
        using var inputs = Chummer.Infrastructure.Xml.RetainedCharacterRuleSourceInputs.BeginNativePlayInputPreparation(
            () => expected.IsValid && owners.Capture() == expected && lease.Stamp == expected);
        var initialRead = new FileWorkspaceStore.InitialNativePlayProjection1414(files, owners, expected, lease,
            new(characterId), project);
        var initialCapture = files.RetainInitialNativePlaySources(owners, expected, lease, new(characterId), sources, initialRead);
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
            });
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
        => store is FileWorkspaceStore files ? files.ReadSessionPlayCurrent5699(owners, expected, lease, new(characterId), sources, project)
            : throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-store-unavailable"));

    public SessionConditionTransferBinding ReadContinuationCurrent5699(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => store is FileWorkspaceStore files ? files.ReadSessionContinuationCurrent5699(owners, expected, lease, new(characterId), sources, project)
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
    {
        CheckInitialPlayOwner(owners, expected, lease);
        string? path = TryGetPath(expected.Owner, id);
        if (path is null) throw new SessionPlayException(SessionPlayFailures.Unavailable("owner-workspace-unavailable"));
        WorkspaceStoredDocument saved;
        using (var operation = AcquireWorkspaceOperation(expected.Owner, path, recoverStaleTempFiles: false))
        {
            var record = ReadPrivateRecord(path);
            // Existing retained environments use the normal fresh admission below.
            // Historical custody is never replaced with the installation's rules.
            if (record.RetainedRuleSources?.CurrentEnvironment is not null) return null;
            Conflict(record.RetainedRuleSources is null, "session-initial-retained-source-required");
            Conflict(TryMaterializeRecord(record, out _, out _, out _, out bool migration) && !migration,
                "session-initial-current-record-required");
            var read = ReadWorkspaceUnderLease(expected.Owner, id, path, out _);
            if (!read.Success || read.Value is not { } value || _retainedCharacterQueries is null)
                throw new SessionPlayException(SessionPlayFailures.Unavailable("session-initial-native-source-unavailable"));
            saved = value;
            Conflict(!HasPendingGearEquipment(saved), "session-initial-pending-workspace-operation");
            NativeSessionPlayInitialization.ValidateNativeSavedRunner(saved);
        }
        // The journal transaction and original owner lease remain held; release
        // the workspace lock before source preparation and canonical activation.
        // Guarding this lease is synchronous and never releases the real lease.
        var receipt = NativeSessionPlayInitialization.Retain(this, owners, expected, lease, saved, sources, _retainedCharacterQueries!, initialRead);
        CheckInitialPlayOwner(owners, expected, lease);
        return receipt;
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
        PrivateClosureRestoreTarget observed;
        PersistedWorkspaceRecord previous;
        using (var operation = AcquireWorkspaceOperation(owner, path, recoverStaleTempFiles: false))
        {
            observed = ReadPrivateClosureTargetUnderLease(owner, saved.Id, path, out var record);
            if (record is null || record.RetainedRuleSources is not null
                || observed.Result is not { Outcome: WorkspaceContinuationRestoreOutcome.Available, Target.Exists: true }
                || observed.Snapshot is not { } snapshot || observed.Binding is not null
                || record.LocalHistory != saved.LocalHistory
                || snapshot.Workspace.ContentRevision != saved.ContentRevision
                || snapshot.Workspace.SavedRevision != saved.SavedRevision
                || snapshot.Workspace.LastUpdatedUtc != saved.LastUpdatedUtc
                || Digest(snapshot.Workspace.Document) != Digest(saved.Document))
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            NativeSessionPlayInitialization.ValidateNativeSavedRunner(saved);
            previous = record;
        }
        using var history = WorkspacePrivateRuleSourceClosureCompletion.BeginHistoryObservation();
        using var semantics = new RestoreSemanticOperation3287(lease, expected, TimeProvider.System, null, default);
        var snapshotToRetain = observed.Snapshot!;
        // This is exactly AdmitRetainedCurrentEnvironment's storage context:
        // same owner/id/revisions/document, mechanics-only timestamp and no ledger.
        // The portable snapshot below retains the actual timestamp and full ledger.
        var storage = new WorkspaceContinuationSnapshot(owner.NormalizedValue,
            new(saved.Id, saved.Document, DateTimeOffset.UnixEpoch, saved.ContentRevision, saved.SavedRevision), []);
        CharacterCreationRuleSourceCapture capture;
        try { capture = NativeSessionPlayInitialization.Capture(saved, sources, Chummer5aLegacyImportCompatibility.ProfileV2); }
        catch (WorkspaceCurrentRuleEnvironmentUnavailableException error)
            when (error.Blockers is ["chummer5a-import.unsupported-xpathfilter"])
        { capture = NativeSessionPlayInitialization.Capture(saved, sources, Chummer5aLegacyImportCompatibility.ProfileV3); }
        var observation = semantics.ObserveNativeStorage(storage, capture, queries);
        var canonical = observation is null
            ? CharacterCurrentRuleEnvironmentAdmission.AdmitCurrentEnvironment(
                new WorkspaceStoredDocument(saved.Id, saved.Document, saved.ContentRevision, saved.SavedRevision,
                    DateTimeOffset.UnixEpoch).WithValidatedCreationReceiptHistory(null), capture, queries, default) : null;
        var execution = observation?.Execution ?? canonical?.Execution;
        var blockers = observation?.Blockers ?? canonical!.Blockers;
        if (execution is null) throw new WorkspaceCurrentRuleEnvironmentUnavailableException(blockers);
        var environment = WorkspacePrivateRuleSourceClosure.DescribeCurrentEnvironment(snapshotToRetain, capture,
            execution.ExecutionProfile, execution.ExecutionProfileFingerprint, blockers);
        if (!PrivateCurrentRuleEnvironmentAdmission.TryAdmit(storage, capture, environment, queries, default,
                out var current, out var rejected, null, semantics, RestoreSemanticRole3287.StoredNewWorkspace)
            || current is null) throw new WorkspaceCurrentRuleEnvironmentUnavailableException(rejected);
        // The canonical codec checks the full closure, frozen history and exact
        // archive bytes once. Its internally owned decode never traverses a wire.
        var candidate = WorkspacePrivateRuleSourceClosure.PrepareForNativeEnrollment(snapshotToRetain,
            capture, environment, previous.AuthenticatedHistory);
        var fresh = NativeSessionPlayInitialization.Capture(saved, sources, capture.CompatibilityProfile);
        if (!PrivateCurrentRuleEnvironmentAdmission.TryAdmit(storage, fresh, environment, queries, default,
                out _, out rejected, null, semantics, RestoreSemanticRole3287.StoredNewWorkspace))
            throw new WorkspaceCurrentRuleEnvironmentUnavailableException(rejected);
        CheckInitialPlayOwner(owners, expected, lease);
        Guid operationId = Guid.NewGuid();
        string admissionDigest = Digest(new { Contract = "chummer.native-local-source-enrollment/v1",
            Operation = operationId, Owner = expected, Target = observed.Result.Target,
            observed.RecordDigest, Binding = candidate.Binding });
        var expires = TimeProvider.System.GetUtcNow() + TimeSpan.FromMinutes(5);
        semantics.BeginPublicationWindow(expires);
        // The durable schema intentionally uses the existing activation receipt.
        // It preserves character/source, portable and authenticated history bytes;
        // it does not introduce a second kind of playable record.
        using var review = new WorkspacePrivateRuleSourceClosureRestoreReview(this, expected, null,
            candidate.Binding, expires, observed.Result, observed.RecordDigest, operationId, admissionDigest)
            { CaptureOnly = true, RoamingBaseDigest = observed.Result.Target!.SnapshotDigest };
        using var admission = new PrivateClosureRestoreAdmission(review, lease, TimeProvider.System, default, current)
            { DeferLocalCaptureReopen = true, NewWorkspaceStorageSemantics = semantics };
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
        if (!recoveredWrite) initialRead?.ReadBack(result.Receipt!, semantics);
        return result.Receipt!;
    }

    internal SessionPlayAuthority ReadSessionPlay5262(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id, ICharacterSourceDataResolver unboundSources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, SessionPlayAuthority> project)
        => ReadSessionPlayCurrent5699(owners, expected, lease, id, unboundSources,
            (saved, sources, environment, _) => project(saved, sources, environment));

    internal SessionPlayAuthority ReadSessionPlayCurrent5699(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id, ICharacterSourceDataResolver unboundSources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => ReadSessionObservation5485(owners, expected, lease, id, unboundSources,
            (saved, sources, environment, _, context) => project(saved, sources, environment, context));

    internal SessionConditionTransferBinding ReadSessionContinuation5485(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id, ICharacterSourceDataResolver unboundSources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, SessionPlayAuthority> project)
        => ReadSessionContinuationCurrent5699(owners, expected, lease, id, unboundSources,
            (saved, sources, environment, _) => project(saved, sources, environment));

    internal SessionConditionTransferBinding ReadSessionContinuationCurrent5699(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id, ICharacterSourceDataResolver unboundSources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        bool recoveryDisplay = false)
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
        });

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
        bool includeCurrentContext = false, PlayOperationRead1139? playOperation = null)
    {
        void CheckOwner() => SessionPlayEncoding.Conflict(expected.IsValid && owners.Capture() == expected && lease.Stamp == expected, "session-owner-lease-changed");
        CheckOwner();
        string? path = TryGetPath(expected.Owner, id);
        if (path is null) throw new SessionPlayException(SessionPlayFailures.Unavailable("owner-workspace-unavailable"));
        IDisposable? operation = AcquireWorkspaceOperation(expected.Owner, path, recoverStaleTempFiles: false);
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
            sessionRead = BeginSessionPlayReadScope(owners, expected, lease, id, path, record, playOperation);
            GearCurrentEnvironment? environment;
            var read = sessionRead is null
                ? ReadGearWorkspaceCoreUnderLease(expected.Owner, id, path, owners, lease, expected,
                    deferFreeSpriteReadObservation: false, out _, out environment,
                    completeReadObservation: true, playOperation: playOperation)
                : sessionRead.Read(out environment);
            current = environment;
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
                    current.Capture, _retainedCharacterQueries!);
                if (context is null || context.SemanticsProfile != current.Execution.ExecutionProfile
                    || context.SemanticsFingerprint != current.Execution.ExecutionProfileFingerprint
                    || !context.VerifyRetainedArchive())
                    throw new SessionPlayException(SessionPlayFailures.Unavailable("session-imported-current-context-unavailable"));
            }
            var result = project(saved, resolver, environmentDigest, ReadContinuationSlotUnderLease(path), context);
            if (context is not null && !context.VerifyRetainedArchive())
                throw new SessionPlayException(SessionPlayFailures.Unavailable("session-imported-current-context-changed"));
            current?.ValidateCompleteReadObservation(); CheckOwner();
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
