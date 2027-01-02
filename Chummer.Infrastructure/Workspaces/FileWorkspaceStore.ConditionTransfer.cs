using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Xml;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    private static void CheckConditionOwner(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected, IOwnerContextLease lease)
        => SessionPlayEncoding.Conflict(expected.IsValid && owners.Capture() == expected && lease.Stamp == expected, "session-owner-lease-changed");

    private SessionConditionTransferCanonicalReceipt? LookupConditionOriginalUnderLease(string path, CharacterWorkspaceId id,
        string owner, string operationId)
    {
        // No current rules, Get(), migration, archive repair or source admission is needed to inspect an original.
        var archived = ArchivedConditionOriginal5472(path, id, owner, operationId);
        if (archived is { Committed: true }) return archived.Receipt; // Exact retired original precedes today's incarnation/source.
        PersistedWorkspaceRecord record;
        try { record = ReadPrivateRecord(path); }
        catch (FileNotFoundException)
        {
            if (archived is { Committed: true }) return archived.Receipt;
            if (archived is not null) throw new IOException("condition_original_requires_reconciliation");
            return null;
        }
        var state = record.AuxiliaryState ?? WorkspaceDocumentAuxiliaryState.Empty;
        SessionPlayEncoding.Conflict(SessionConditionTransferRules.IsValidLedger(id, record.ContentRevision ?? 0, state), "condition-transfer-ledger-corrupt");
        var original = state.SessionConditionTransfers?.SingleOrDefault(r => r.Intent.Review.OperationId == operationId);
        if (original is not null)
            SessionPlayEncoding.Conflict(original.Intent.Review.OwnerId == owner && original.Intent.Review.CharacterId == id.Value
                && original.Intent.Review.Canonical.IncarnationId == record.LocalHistory?.IncarnationId,
                "condition-transfer-original-owner-or-incarnation-changed");
        if (archived is not null)
        {
            if (original is null && archived.Committed) return archived.Receipt;
            if (original is null || original.Digest != archived.Receipt.Digest)
                throw new IOException("condition_original_requires_reconciliation");
        }
        return original;
    }

    internal SessionConditionTransferCanonicalReceipt? LookupConditionTransfer5460(IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, CharacterWorkspaceId id, string operationId)
    {
        CheckConditionOwner(owners, expected, lease); SessionPlayEncoding.Identity(operationId, "operation-id-required");
        string? path = TryGetPath(expected.Owner, id);
        if (path is null) throw new SessionPlayException(SessionPlayFailures.Unavailable("owner-workspace-unavailable"));
        using var operation = AcquireWorkspaceOperation(expected.Owner, path, recoverStaleTempFiles: false);
        var original = LookupConditionOriginalUnderLease(path, id, expected.Owner.NormalizedValue, operationId);
        CheckConditionOwner(owners, expected, lease); return original;
    }

    private static string ConditionEnvironmentDigest(GearCurrentEnvironment current) => SessionPlayEncoding.Digest(new {
        current.Capture.IntegrityDigest, current.Capture.EffectivePolicyDigest,
        current.Execution.ExecutionProfile, current.Execution.ExecutionProfileFingerprint });

    private SessionConditionTransferBinding ConditionBinding(string path, WorkspaceStoredDocument saved, GearCurrentEnvironment current, string ownerAuthorityDigest,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        bool inspectActiveRecovery = false)
    {
        SessionPlayEncoding.Conflict(saved.ContentRevision == saved.SavedRevision && !HasPendingGearEquipment(saved), "condition-transfer-unsaved-or-pending");
        if (!inspectActiveRecovery && saved.Document.AuxiliaryState.Sr5NaturalRecovery?.Operations.LastOrDefault()?.Activity.Phase is
            Chummer.Contracts.Characters.Sr5RecoveryPhase.Reserved or Chummer.Contracts.Characters.Sr5RecoveryPhase.Started
            or Chummer.Contracts.Characters.Sr5RecoveryPhase.RollUnresolved or Chummer.Contracts.Characters.Sr5RecoveryPhase.Rolled)
            throw new SessionPlayException(SessionPlayFailures.Conflict("condition-transfer-recovery-activity-pending"));
        var sources = current.Capture.CreateCurrentEnvironmentResolution(current.Execution.ExecutionProfile,
            current.Execution.ExecutionProfileFingerprint)?.Resolver
            ?? throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-resolution-unavailable"));
        var authority = ProjectConditionCurrent(saved, sources, ConditionEnvironmentDigest(current), current.Capture,
            current.Execution.ExecutionProfile, current.Execution.ExecutionProfileFingerprint, project);
        if (authority.AiCondition10904 is not null) SessionAiConditionTransfer10984.ValidateAuthority(authority);
        else SessionPlayInitialConditionSource5412.Validate(authority);
        return new(authority, saved.ContentRevision, saved.SavedRevision, saved.LocalHistory!.IncarnationId,
            ReadContinuationSlotUnderLease(path) ?? throw new SessionPlayException(SessionPlayFailures.Unavailable("condition-transfer-slot-missing")),
            saved.Document.AuxiliaryStateDigest, ownerAuthorityDigest) {
                PlayCheckpoint5712 = SessionAmmunitionSettlementRules5712.Identity(saved.Document.AuxiliaryState.SessionPlaySettlement5712)
            };
    }

    // Use the same admitted imported owner/grant context as Play. Resolving only
    // its source files loses the imported semantics at preview and after save.
    private SessionPlayAuthority ProjectConditionCurrent(WorkspaceStoredDocument saved,
        ICharacterSourceDataResolver sources, string environment, CharacterCreationRuleSourceCapture capture,
        string profile, string fingerprint,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
    {
        CharacterCurrentRuleEnvironmentContext? imported = null;
        if (CurrentCharacterRuleSourceSemantics.IsImportedPriorityCareerProfile5667(profile, fingerprint))
        {
            imported = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(saved, capture, _retainedCharacterQueries!);
            SessionPlayEncoding.Conflict(imported is not null && imported.SemanticsProfile == profile
                && imported.SemanticsFingerprint == fingerprint && imported.VerifyRetainedArchive(),
                "condition-transfer-imported-context-unavailable");
        }
        var result = project(saved, sources, environment, imported);
        SessionPlayEncoding.Conflict(imported is null || imported.VerifyRetainedArchive(), "condition-transfer-imported-context-changed");
        return result;
    }

    private FileStream OpenConditionInspection(string path)
    {
        // Do not create a lock, promote a temporary or clean up possible evidence.
        string lockPath = Path.GetFullPath(path + LockFileSuffix);
        EnsurePathContained(_stateDirectory, lockPath, "Condition inspection lock");
        ThrowIfLinkOrReparsePoint(lockPath, "Condition inspection lock");
        return new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.None);
    }

    private void CheckUnpublishedCondition(string path, OwnerScope owner, WorkspaceStoredDocument saved, string id)
    {
        var archive = ReadConditionOriginals5472(path, owner.NormalizedValue, saved.Id, strictInspection: true);
        var receipts = saved.Document.AuxiliaryState.SessionConditionTransfers ?? [];
        var incarnation = saved.LocalHistory?.IncarnationId;
        // A reservation can predate journal publication. An earlier unretired
        // reservation must also correspond to an actual saved checkpoint.
        SessionPlayEncoding.Conflict(!string.IsNullOrEmpty(incarnation)
            && archive.Retired.All(x => x.IncarnationId != incarnation)
            && receipts.All(r => r.Intent.Review.OperationId != id)
            && archive.Entries.All(e => e.Receipt.Intent.Review.OperationId != id
                && (e.Committed || e.Receipt.Intent.Review.Canonical.IncarnationId == incarnation
                    && saved.CanReplayReceipt(e.Receipt.RecordedRevision)
                    && receipts.Any(r => r.Digest == e.Receipt.Digest))),
            "condition-transfer-original-needs-inspection");
    }

    internal SessionConditionTransferBinding ReadConditionTransfer5460(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        SessionConditionTransferCanonicalReceipt? committed = null, bool inspectActiveRecovery = false,
        string? unpublishedOperation = null)
    {
        CheckConditionOwner(owners, expected, lease);
        string? path = TryGetPath(expected.Owner, id);
        if (path is null) throw new SessionPlayException(SessionPlayFailures.Unavailable("owner-workspace-unavailable"));
        using IDisposable operation = unpublishedOperation is null
            ? AcquireWorkspaceOperation(expected.Owner, path, recoverStaleTempFiles: false)
            : OpenConditionInspection(path);
        if (unpublishedOperation is not null)
        {
            SessionPlayEncoding.Conflict(committed is null && !inspectActiveRecovery, "condition-transfer-inspection-required");
            ThrowIfLinkOrReparsePoint(path + LockFileSuffix, "Condition inspection lock");
            RequireRecoveryPublicationAbsent(path);
        }
        if (committed is not null)
            SessionPlayEncoding.Conflict(SessionPlayEncoding.Digest(LookupConditionOriginalUnderLease(path, id, expected.Owner.NormalizedValue, committed.Intent.Review.OperationId))
                == SessionPlayEncoding.Digest(committed), "condition-transfer-original-divergence");
        if (committed is not null && (!File.Exists(path)
            || ReadPrivateRecord(path).LocalHistory?.IncarnationId != committed.Intent.Review.Canonical.IncarnationId))
        {
            var retired = ReadRetiredConditionBinding5472(path, id, expected.Owner.NormalizedValue, committed)
                ?? throw new IOException("condition_original_authority_unavailable");
            CheckConditionOwner(owners, expected, lease); return retired;
        }
        // Lend bounded portable history within this synchronous read's nested admission.
        // Its exact CurrentReadEvaluation retires before projection/readback; the
        // escaping recovery and the condition observation fences stay independent.
        using var completionProjection = new LeasedCompletionProjection(this, owners, expected, lease, id, path);
        var read = ReadGearWorkspaceCoreUnderLease(expected.Owner, id, path, owners, lease, expected,
            deferFreeSpriteReadObservation: false, out _, out var environment,
            completeReadObservation: true, lendCurrentRecoveryCapture: true, completionProjection: completionProjection);
        using var current = environment;
        if (!read.Success || read.Value is not { } saved || current is null)
            throw new SessionPlayException(SessionPlayFailures.Unavailable("condition-transfer-retained-source-required"));
        if (committed is not null)
            SessionPlayEncoding.Conflict(saved.ContentRevision == committed.RecordedRevision && saved.SavedRevision == committed.RecordedRevision
                && saved.LocalHistory?.IncarnationId == committed.Intent.Review.Canonical.IncarnationId
                && ReadContinuationSlotUnderLease(path) == committed.Intent.Review.Canonical.SlotGeneration
                && SessionConditionTransferRules.PostimageDigest(saved.Document) == committed.PostimageDigest
                && ConditionEnvironmentDigest(current) == committed.EnvironmentDigest
                && saved.Document.AuxiliaryState.SessionConditionTransfers?.LastOrDefault()?.Digest == committed.Digest,
                "condition-transfer-committed-state-changed");
        var binding = ConditionBinding(path, saved, current, SessionPlayEncoding.Digest(expected), project, inspectActiveRecovery);
        current.ValidateReadObservation();
        if (unpublishedOperation is not null)
        {
            CheckUnpublishedCondition(path, expected.Owner, saved, unpublishedOperation);
            RequireRecoveryPublicationAbsent(path);
        }
        CheckConditionOwner(owners, expected, lease);
        return binding;
    }

    internal SessionConditionTransferCanonicalReceipt CommitConditionTransfer5460(IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, CharacterWorkspaceId id, SessionConditionTransferCommit admissionToken,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => CommitConditionTransferUnderLease(owners, expected, lease, id, admissionToken, null, project);

    internal SessionConditionTransferCanonicalReceipt CommitConditionTransfer5460(IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, CharacterWorkspaceId id, SessionConditionTransferPreflight preflight,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => CommitConditionTransferUnderLease(owners, expected, lease, id, null, preflight, project);

    private SessionConditionTransferCanonicalReceipt CommitConditionTransferUnderLease(IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, CharacterWorkspaceId id, SessionConditionTransferCommit? admissionToken,
        SessionConditionTransferPreflight? preflight,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
    {
        CheckConditionOwner(owners, expected, lease);
        var intent = admissionToken?.Intent;
        if (intent is not null)
            SessionConditionTransferRules.ValidateReview(intent.Review, expected.Owner, id.Value);
        string operationId = intent?.Review.OperationId ?? preflight!.OperationId;
        string? path = TryGetPath(expected.Owner, id);
        if (path is null) throw new SessionPlayException(SessionPlayFailures.Unavailable("owner-workspace-unavailable"));
        if (ConditionTransferAdmissionFor(path) is not null)
            throw new IOException("condition_transfer_write_admission_not_owned");
        using var operation = AcquireWorkspaceOperation(expected.Owner, path, recoverStaleTempFiles: false);
        var original = LookupConditionOriginalUnderLease(path, id, expected.Owner.NormalizedValue, operationId);
        // A new publication grant cannot adopt an unrelated previously committed identity.
        // Recovery uses Lookup and never reaches this mutation entry point.
        SessionPlayEncoding.Conflict(original is null, "condition-transfer-original-needs-recovery");
        // The borrowed input retires on return, before Apply or any write admission.
        // The core reader keeps unproved query/archive shapes on their ordinary path.
        // Only the detached completion calculation spans this commit's validators;
        // each borrower still authenticates its own sources and current authority.
        using var completionProjection = new LeasedCompletionProjection(this, owners, expected, lease, id, path);
        var read = ReadGearWorkspaceCoreUnderLease(expected.Owner, id, path, owners, lease, expected,
            deferFreeSpriteReadObservation: false, out var delegated, out var environment,
            completeReadObservation: true, lendCurrentRecoveryCapture: true, completionProjection: completionProjection);
        using var current = environment;
        if (!read.Success || read.Value is not { } saved || current is null)
            throw new SessionPlayException(SessionPlayFailures.Unavailable("condition-transfer-retained-source-required"));
        var binding = ConditionBinding(path, saved, current, SessionPlayEncoding.Digest(expected), project);
        if (preflight is not null)
        {
            // Complete the same observation and owner checks as ReadConditionTransfer5460
            // before journal validation. No intent has been published at this point.
            current.ValidateReadObservation();
            CheckConditionOwner(owners, expected, lease);
            admissionToken = preflight.Admit(binding);
            intent = admissionToken.Intent;
            SessionConditionTransferRules.ValidateReview(intent.Review, expected.Owner, id.Value);
            CheckConditionOwner(owners, expected, lease);
        }
        if (intent is null || admissionToken is null)
            throw new SessionPlayException(SessionPlayFailures.Conflict("condition-transfer-preflight-inactive"));
        SessionPlayEncoding.Conflict(intent.Review.OperationId == operationId
            && SessionPlayEncoding.Digest(binding) == SessionPlayEncoding.Digest(intent.Review.Canonical),
            "condition-transfer-canonical-review-stale");
        var (document, receipt) = SessionConditionTransferRules.Apply(saved, intent, admissionToken.Continuation5712);
        // Capture identity depends on complete XML and retained rules, not on the receipt that will contain it.
        var proposedCapture = current.Capture.RecaptureCurrentEnvironment(document.Content,
            current.Execution.ExecutionProfile, current.Execution.ExecutionProfileFingerprint)
            ?? throw new SessionPlayException(SessionPlayFailures.Unavailable("condition-transfer-after-capture-unavailable"));
        receipt = receipt with { EnvironmentDigest = SessionPlayEncoding.Digest(new {
            IntegrityDigest = proposedCapture.IntegrityDigest, EffectivePolicyDigest = proposedCapture.EffectivePolicyDigest,
            current.Execution.ExecutionProfile, current.Execution.ExecutionProfileFingerprint }), Digest = "" };
        receipt = receipt with { Digest = SessionPlayEncoding.Digest(receipt) };
        document = document with { State = document.State with { AuxiliaryState = document.AuxiliaryState with {
            SessionConditionTransfers = (saved.Document.AuxiliaryState.SessionConditionTransfers ?? []).Append(receipt).ToArray() } } };
        var after = saved with { Document = document, ContentRevision = receipt.RecordedRevision, SavedRevision = receipt.RecordedRevision };
        // A with-expression cannot inherit the saved observation's creation proof.
        // Validate the proposed history against this workspace's retained sources
        // before the condition projection consumes its creation grants.
        using (var projection = completionProjection.Bind(current.Record, after.Document, current.Recovery, default))
            after = after.WithValidatedCreationReceiptHistory((ICharacterCreationRuleSourceRecovery?)projection ?? current.Recovery);
        // The current execution belongs to this leased transaction. Only native
        // Priority ammunition changes with immutable queries may ask its concrete
        // issuer to reauthenticate frozen BEFORE reports; AFTER remains fresh.
        bool reuseBefore = intent.Review.Ammunition is { Operations.Count: > 0 }
            && !string.Equals(saved.Document.Content, after.Document.Content, StringComparison.Ordinal)
            && saved.Document.RulesetId == RulesetDefaults.Sr5
            && _retainedCharacterQueries is XmlCharacterFileQueries { HasImmutableEvaluationQueries2764: true }
            && CurrentCharacterRuleSourceSemantics.IsNativeExecutionProfile(
                current.Execution.ExecutionProfile, current.Execution.ExecutionProfileFingerprint)
            && System.Xml.Linq.XElement.Parse(saved.Document.Content).Element("buildmethod")?.Value
                == CharacterCreationBuildMethods.Priority;
        var admitted = reuseBefore
            ? current.Execution.ReadmitProposedCurrentEnvironmentForTransaction(saved, current.Capture, _retainedCharacterQueries!, after)
            : current.Execution.ReadmitProposedCurrentEnvironment(saved, current.Capture, _retainedCharacterQueries!, after);
        if (admitted.AfterCapture is not { } capture || admitted.AfterExecution is not { } execution || admitted.Blockers.Count != 0)
            throw new SessionPlayException(SessionPlayFailures.Unavailable("condition-transfer-after-admission-unavailable"));
        SessionPlayEncoding.Conflict(receipt.EnvironmentDigest == SessionPlayEncoding.Digest(new { capture.IntegrityDigest, capture.EffectivePolicyDigest,
            execution.ExecutionProfile, execution.ExecutionProfileFingerprint }), "condition-transfer-after-environment-changed");
        current.RetainEditCapture(capture);
        var snapshot = new WorkspaceContinuationSnapshot(expected.Owner.NormalizedValue,
            new(saved.Id, document, saved.LastUpdatedUtc, receipt.RecordedRevision, receipt.RecordedRevision), []);
        var environmentAfter = WorkspacePrivateRuleSourceClosure.DescribeCurrentEnvironment(snapshot, capture,
            execution.ExecutionProfile, execution.ExecutionProfileFingerprint, []);
        var record = BuildPersistedRecord(document, receipt.RecordedRevision, receipt.RecordedRevision,
            saved.LocalHistory!, delegated, saved.DelegatedGmHistorySegmentStarts) with {
            RecordSchemaVersion = RetainedWorkspaceRecordSchemaVersion,
            RetainedRuleSources = current.Record.RetainedRuleSources! with {
                References = current.Recovery.SnapshotReferences(), CurrentEnvironment = environmentAfter } };
        using var admission = new ConditionTransferWriteAdmission(this, path, record, current, after, admitted, receipt,
            owners, expected, lease);
        admission.ValidateInitialFence(record);
        ReserveConditionOriginal5472(path, receipt, after, record, admitted, project);
        admissionToken.PublishIntent();
        WriteRecordAtomically(path, record, WorkspaceWriteDisposition.ReplaceExisting, beforeTargetReplace: () => {
            CheckConditionOwner(owners, expected, lease);
            SessionPlayEncoding.Conflict(SessionPlayEncoding.Digest(ConditionBinding(path, saved, current, SessionPlayEncoding.Digest(expected), project)) == SessionPlayEncoding.Digest(intent.Review.Canonical),
                "condition-transfer-source-changed-before-replace");
        }, completionProjection: completionProjection, conditionTransferAdmission: admission);
        // Lost acknowledgement deliberately escapes. The caller must reconcile this exact receipt, never repeat Commit.
        return receipt;
    }

    [ThreadStatic] private static ConditionTransferWriteAdmission? _conditionTransferAdmission;
    private sealed class ConditionTransferWriteAdmission : IDisposable
    {
        private readonly ConditionTransferWriteAdmission? _previous;
        internal FileWorkspaceStore Store { get; }
        internal string Path { get; }
        internal SessionConditionTransferCanonicalReceipt Receipt { get; }
        private readonly string _recordDigest;
        private readonly GearCurrentEnvironment _current;
        private readonly WorkspaceStoredDocument _after;
        private readonly CharacterCurrentRuleEnvironmentReadmissionResult _readmission;
        private readonly bool _reusePreparation;
        private readonly IOwnerContextLeaseAccessor _owners;
        private readonly OwnerContextStamp _owner;
        private readonly IOwnerContextLease _lease;
        private readonly byte[] _storedBytes;
        private readonly CharacterCreationRetainedRuleSourceReference[] _references;
        private bool _prepared, _claimed, _fenced, _publicationFenced, _disposed;
        internal ConditionTransferWriteAdmission(FileWorkspaceStore store, string path, PersistedWorkspaceRecord record,
            GearCurrentEnvironment current, WorkspaceStoredDocument after, CharacterCurrentRuleEnvironmentReadmissionResult readmission,
            SessionConditionTransferCanonicalReceipt receipt, IOwnerContextLeaseAccessor owners, OwnerContextStamp owner,
            IOwnerContextLease lease)
        {
            _previous = _conditionTransferAdmission; Store = store; Path = System.IO.Path.GetFullPath(path);
            _recordDigest = CharacterCreationFinalizationDigest.Compute(record); _current = current; _after = after;
            _readmission = readmission; Receipt = receipt; _owners = owners; _owner = owner; _lease = lease;
            _storedBytes = ReadFenceBytes(Path, MaximumRetainedWorkspaceRecordBytes);
            try
            {
                // Bind the raw bytes to the already authenticated admitted record,
                // including its history. A later semantic reserialization is insufficient.
                if (CharacterCreationFinalizationDigest.Compute(JsonSerializer.Deserialize(_storedBytes,
                        WorkspaceRecordJsonContext.Default.PersistedWorkspaceRecord))
                    != CharacterCreationFinalizationDigest.Compute(current.Record))
                    throw new IOException("condition_transfer_stored_record_changed");
            }
            catch (JsonException) { throw new IOException("condition_transfer_stored_record_changed"); }
            _references = current.Recovery.SnapshotReferences();
            _reusePreparation = after.Document.RulesetId == RulesetDefaults.Sr5
                && store._retainedCharacterQueries is XmlCharacterFileQueries { HasImmutableEvaluationQueries2764: true };
            _conditionTransferAdmission = this;
        }
        private void ValidateRecord(PersistedWorkspaceRecord record)
        {
            if (CharacterCreationFinalizationDigest.Compute(record) != _recordDigest
                || _after.Id.Value != Receipt.Intent.Review.CharacterId
                || record.RetainedRuleSources?.OwnerId != Receipt.Intent.Review.OwnerId
                || record.RetainedRuleSources?.WorkspaceId != _after.Id.Value
                || record.LocalHistory?.IncarnationId != Receipt.Intent.Review.Canonical.IncarnationId)
                throw new IOException("condition_transfer_record_changed");
        }
        internal void ValidateInitialFence(PersistedWorkspaceRecord record)
        {
            if (_prepared || _claimed || _disposed || !ReferenceEquals(_conditionTransferAdmission, this))
                throw new IOException("condition_transfer_write_admission_not_owned");
            ValidateRecord(record);
            ValidateEnvironmentPair();
            _prepared = true;
        }
        internal void Claim(FileWorkspaceStore store, string path, PersistedWorkspaceRecord record,
            WorkspaceWriteDisposition disposition, bool hasOwnerFence)
        {
            if (!_prepared || _claimed || _disposed || !hasOwnerFence || disposition != WorkspaceWriteDisposition.ReplaceExisting
                || !ReferenceEquals(Store, store) || !ReferenceEquals(_conditionTransferAdmission, this)
                || !PathComparer.Equals(Path, System.IO.Path.GetFullPath(path)))
                throw new IOException("condition_transfer_write_admission_not_owned");
            ValidateRecord(record);
            _claimed = true;
        }
        private void ValidateClaimedPreparation(FileWorkspaceStore store, string path, PersistedWorkspaceRecord record)
        {
            if (!_claimed || _fenced || _disposed || !ReferenceEquals(Store, store)
                || !ReferenceEquals(_conditionTransferAdmission, this)
                || !PathComparer.Equals(Path, System.IO.Path.GetFullPath(path)))
                throw new IOException("condition_transfer_write_admission_not_owned");
            ValidateRecord(record);
        }
        internal void ValidatePreparation(FileWorkspaceStore store, string path, PersistedWorkspaceRecord record)
        {
            ValidateClaimedPreparation(store, path, record);
            // Only immutable SR5 queries can avoid repeating the already complete
            // pair during preparation. Generic after admission and writer imports
            // remain independent; this claim never authorizes publication alone.
            if (!_reusePreparation) ValidateEnvironmentPair();
        }
        internal void ValidateFinalFence(PersistedWorkspaceRecord record)
        {
            ValidateClaimedPreparation(Store, Path, record);
            _fenced = true;
            // Always fresh after the owner/ConditionBinding and staging callbacks.
            ValidateEnvironmentPair();
        }
        internal void ValidatePublicationFence(PersistedWorkspaceRecord record)
        {
            if (!_claimed || !_fenced || _publicationFenced || _disposed || !ReferenceEquals(_conditionTransferAdmission, this))
                throw new IOException("condition_transfer_write_admission_not_owned");
            _publicationFenced = true;
            // Capture and Stamp are callbacks too: both must return before any
            // terminal storage check, even when they return the expected owner.
            CheckConditionOwner(_owners, _owner, _lease);
            ValidateRecord(record);
            // All evaluation, projection, observation and owner callbacks have returned.
            // Reopen the original files without queries/imports or diagnostic hooks.
            // The references also include the retained proposed capture.
            Store.RequireRetainedRuleSourceStorage();
            string workspaceDirectory = Store.GetWorkspaceDirectory(_owner.Owner);
            string directory = workspaceDirectory;
            ValidateStaticAncestorChain(directory);
            foreach (string component in new[] { ".retained-rule-sources", _after.Id.Value, Receipt.Intent.Review.Canonical.IncarnationId })
            {
                directory = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, component));
                EnsurePathContained(workspaceDirectory, directory, "retained rule source directory");
                if (!TrySecureExistingDirectory(directory, "retained rule source directory")) throw RetainedRuleSourceRejected();
            }
            foreach (var reference in _references)
            {
                string source = System.IO.Path.Combine(directory, reference.CaptureDigest[7..] + ".bin");
                EnsurePathContained(directory, source, "retained rule source");
                byte[] bytes = ReadFenceBytes(source, reference.ByteLength);
                if (bytes.LongLength != reference.ByteLength || RetainedCharacterRuleSourceInputs.Digest(bytes) != reference.CaptureDigest)
                    throw new IOException("condition_transfer_retained_source_changed");
            }
            if (!ReadFenceBytes(Path, MaximumRetainedWorkspaceRecordBytes).AsSpan().SequenceEqual(_storedBytes)
                || File.GetLastWriteTimeUtc(Path) != _current.Stored.LastUpdatedUtc.UtcDateTime
                || ReadContinuationSlotUnderLease(Path) != Receipt.Intent.Review.Canonical.SlotGeneration
                || !PathComparer.Equals(Store.TryGetPath(_owner.Owner, _after.Id), Path))
                throw new IOException("condition_transfer_stored_record_changed");
        }
        private static byte[] ReadFenceBytes(string path, long maximum)
        {
            ThrowIfLinkOrReparsePoint(path, "condition transfer fence");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = stream.Length;
            if (length <= 0 || length > maximum) throw RetainedRuleSourceRejected();
            byte[] bytes = new byte[checked((int)length)];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1 || stream.Length != length) throw RetainedRuleSourceRejected();
            ThrowIfLinkOrReparsePoint(path, "condition transfer fence");
            return bytes;
        }
        private void ValidateEnvironmentPair()
        {
            _current.ValidateFinalFence();
            if (_readmission.AfterCapture is not { } capture || _readmission.AfterExecution is not { } execution
                || !execution.Revalidate(_after, capture, Store._retainedCharacterQueries!))
                throw new IOException("condition_transfer_environment_changed");
        }
        internal RetainedRuleSourceWorkspace BorrowBefore(PersistedWorkspaceRecord record)
        {
            ValidateClaimedPreparation(Store, Path, record);
            return _current.Recovery;
        }
        public void Dispose() { _disposed = true; _conditionTransferAdmission = _previous; }
    }
    private ConditionTransferWriteAdmission? ConditionTransferAdmissionFor(string path)
        => _conditionTransferAdmission is { } admission && ReferenceEquals(admission.Store, this)
            && PathComparer.Equals(admission.Path, Path.GetFullPath(path)) ? admission : null;

    private void ValidateConditionTransferWrite(string path, PersistedWorkspaceRecord record, WorkspaceWriteDisposition disposition,
        ConditionTransferWriteAdmission? conditionTransferAdmission = null)
    {
        var previous = disposition == WorkspaceWriteDisposition.ReplaceExisting ? ReadPrivateRecord(path) : null;
        var before = previous?.AuxiliaryState ?? WorkspaceDocumentAuxiliaryState.Empty;
        var after = record.AuxiliaryState ?? WorkspaceDocumentAuxiliaryState.Empty;
        if (conditionTransferAdmission is { } admitted)
        {
            if (previous is null || !SessionConditionTransferRules.IsValidLedger(new(admitted.Receipt.Intent.Review.CharacterId), record.ContentRevision ?? 0, after)
                || !CharacterCareerGearEquipmentTransaction.Same(after.SessionConditionTransfers,
                    (before.SessionConditionTransfers ?? []).Append(admitted.Receipt).ToArray())
                || !CharacterCareerGearEquipmentTransaction.Same(after with { SessionConditionTransfers = before.SessionConditionTransfers,
                    SessionCondition = before.SessionCondition, SessionPlaySettlement5712 = before.SessionPlaySettlement5712 }, before)) throw new IOException("condition_transfer_history_changed");
            admitted.ValidatePreparation(this, path, record); return;
        }
        if (ConditionHealingAdmissionFor5460(path) is { } healing)
        {
            healing.Validate(record); return;
        }
        // Imported history is preserved as history. It cannot become a locally replayable original.
        if (previous is null && (after.SessionConditionTransfers is not null || after.SessionCondition is not null))
        {
            if (record.LocalHistory is not { } history
                || (after.SessionConditionTransfers ?? []).Any(r => !history.IsImportedRevision(r.RecordedRevision))
                || (after.SessionCondition is { } imported && !history.IsImportedRevision(imported.RecordedRevision))
                || !SessionConditionTransferRules.IsValidLedger(new(after.SessionConditionTransfers?.LastOrDefault()?.Intent.Review.CharacterId ?? ""),
                    record.ContentRevision ?? 0, after)
                || (after.SessionCondition is { } biological
                    ? !SessionConditionTransferRules.MatchesCanonicalDamage(record.Envelope!.Payload, biological.State)
                    : !SessionAiConditionTransfer10984.MatchesHistory(record.Envelope!.Payload, after.SessionConditionTransfers)))
                throw new IOException("condition_transfer_import_not_history");
            return;
        }
        // All writers converge here, including typed lanes and checkpoint/import. No generic caller can forge a receipt.
        if (!CharacterCareerGearEquipmentTransaction.Same(before.SessionConditionTransfers, after.SessionConditionTransfers)
            || !CharacterCareerGearEquipmentTransaction.Same(before.SessionCondition, after.SessionCondition)
            || !CharacterCareerGearEquipmentTransaction.Same(before.SessionPlaySettlement5712, after.SessionPlaySettlement5712))
            throw new IOException("condition_transfer_requires_typed_admission");
        if (after.SessionConditionTransfers?.LastOrDefault()?.Intent.Review.AiCondition is not null
            && !SessionAiConditionTransfer10984.MatchesHistory(record.Envelope!.Payload, after.SessionConditionTransfers))
            throw new IOException("ai_condition_canonical_facts_require_typed_transition");
        if (after.SessionCondition is { } condition)
        {
            if (!SessionConditionTransferRules.MatchesCanonicalDamage(record.Envelope!.Payload, condition.State))
                throw new IOException("condition_transfer_canonical_facts_require_typed_transition");
        }
    }
}
