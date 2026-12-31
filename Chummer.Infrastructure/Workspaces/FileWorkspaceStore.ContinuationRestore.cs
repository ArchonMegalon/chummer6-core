using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Rulesets.Sr6;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore : IWorkspaceContinuationRestoreCapability
{
    public bool SupportsWorkspaceContinuationRestore => true;

    // This permit is private to the ordinary restore writer. A portable receipt,
    // generic save or imported command cannot create one or grant local replay.
    private Sr6ContinuationWriteAdmission? AdmitSr6ContinuationWrite(string path,
        PersistedWorkspaceRecord? previous, PersistedWorkspaceRecord replacement,
        WorkspaceWriteDisposition disposition, DateTimeOffset? timestamp,
        WorkspaceContinuationRestoreAdmission? admission)
    {
        if (admission is null || !TryMaterializeRecord(replacement, out var document,
                out long revision, out long savedRevision, out bool migration)
            || document.RulesetId != RulesetDefaults.Sr6)
            return null;

        var owner = admission.Owner.Owner;
        var target = admission.Target;
        var receipt = admission.Receipt;
        var expectedHistory = new WorkspaceLocalHistory(receipt.IncarnationId, revision, receipt.SnapshotDigest)
            { LastRestore = receipt };
        if (migration || !ValidRestoreOwner(owner) || target.OwnerId != owner.NormalizedValue
            || TryGetPath(owner, target.WorkspaceId) is not { } expectedPath || !PathComparer.Equals(path, expectedPath)
            || timestamp is null || timestamp.Value.Offset != TimeSpan.Zero
            || timestamp.Value == default || receipt.ContentRevision != revision || receipt.SavedRevision != savedRevision
            || replacement.LocalHistory != expectedHistory || !expectedHistory.IsValid(revision)
            || replacement.RetainedRuleSources is not null || replacement.AuthenticatedHistory is not null
            || previous?.RetainedRuleSources is not null || previous?.AuthenticatedHistory is not null
            || target.Exists != (previous is not null)
            || target.Exists != (disposition == WorkspaceWriteDisposition.ReplaceExisting)
            || target.Exists && revision <= target.ContentRevision)
            throw new IOException("SR6 continuation does not match its restore admission.");

        var logicalTimestamp = timestamp.Value;
        var candidate = new WorkspaceStoredDocument(target.WorkspaceId, document, revision, savedRevision, logicalTimestamp)
        {
            HasDelegatedGmHistory = replacement.DelegatedGmCharacterEdits is { Length: > 0 },
            DelegatedGmHistorySegmentStarts = replacement.DelegatedGmHistorySegmentStarts ?? []
        };
        var snapshot = new WorkspaceContinuationSnapshot(owner.NormalizedValue,
            new(candidate.Id, document, logicalTimestamp, revision, savedRevision),
            (replacement.DelegatedGmCharacterEdits ?? []).Select(entry => entry.Receipt).ToArray())
            { DelegatedGmHistorySegmentStarts = replacement.DelegatedGmHistorySegmentStarts ?? [] };
        if (WorkspaceContinuationSnapshotDigest.Compute(snapshot) != receipt.SnapshotDigest
            || !WorkspaceContinuationCandidateEvaluator.TryCaptureSr6Authority(
                candidate, owner, new Sr6WorkspaceContinuationValidator(), out var authorityDigest)
            || authorityDigest != receipt.SourceDigest)
            throw new IOException("SR6 continuation snapshot is not admitted.");

        RequirePreservedSr6ContinuationHistory(previous, replacement);
        var observed = ReadRestoreTargetUnderLease(owner, target.WorkspaceId, path, out _, out _);
        if (observed.Outcome != WorkspaceContinuationRestoreOutcome.Available || observed.Target != target)
            throw new IOException("SR6 continuation target changed.");
        return new(this, path, admission, candidate, replacement, previous, authorityDigest!);
    }

    private static void RequirePreservedSr6ContinuationHistory(
        PersistedWorkspaceRecord? previous, PersistedWorkspaceRecord replacement)
    {
        RequirePreservedSr6CareerAttributeHistory(previous, replacement);
        if (previous is null) return;
        if (!TryMaterializeRecord(previous, out var document, out long revision, out _, out _)
            || document.RulesetId != RulesetDefaults.Sr6)
            throw new IOException("SR6 continuation cannot replace another ruleset.");
        var prior = document.AuxiliaryState;
        var next = replacement.AuxiliaryState!;
        if (prior.Sr6CreationFinalizationArchive is not null
            && Sr6PlayIntegrity.Digest(prior.Sr6CreationFinalizationArchive)
                    != Sr6PlayIntegrity.Digest(next.Sr6CreationFinalizationArchive))
            throw new IOException("SR6 continuation cannot replace archived finalization.");

        // Separate ledger prefixes alone would permit an insertion behind the
        // other ledger's last action. Every imported suffix must follow the
        // entire destination revision, including the interleaved action order.
        if ((next.Sr6PlayReceipts ?? []).Skip(prior.Sr6PlayReceipts?.Count ?? 0)
                .Any(entry => entry.CommittedRevision <= revision)
            || (next.Sr6CareerAttributeReceipts ?? []).Skip(prior.Sr6CareerAttributeReceipts?.Count ?? 0)
                .Any(entry => entry.CommittedRevision <= revision))
            throw new IOException("SR6 continuation cannot insert actions into existing history.");
    }

    private sealed class Sr6ContinuationWriteAdmission
    {
        private readonly FileWorkspaceStore _store;
        private readonly string _path;
        private readonly WorkspaceContinuationRestoreAdmission _admission;
        private readonly WorkspaceStoredDocument _candidate;
        private readonly string _replacementDigest;
        private readonly string _previousDigest;
        private readonly string _authorityDigest;

        public Sr6ContinuationWriteAdmission(FileWorkspaceStore store, string path,
            WorkspaceContinuationRestoreAdmission admission, WorkspaceStoredDocument candidate,
            PersistedWorkspaceRecord replacement, PersistedWorkspaceRecord? previous, string authorityDigest)
        {
            _store = store; _path = path; _admission = admission; _candidate = candidate;
            _replacementDigest = Sr6PlayIntegrity.Digest(replacement);
            _previousDigest = Sr6PlayIntegrity.Digest(previous);
            _authorityDigest = authorityDigest;
        }

        public void ValidateFinalFence(PersistedWorkspaceRecord publication, DateTimeOffset timestamp,
            string stagedPath, byte[] serialized)
        {
            if (timestamp != _candidate.LastUpdatedUtc || Sr6PlayIntegrity.Digest(publication) != _replacementDigest
                || !WorkspaceContinuationCandidateEvaluator.TryCaptureSr6Authority(
                    _candidate, _admission.Owner.Owner, new Sr6WorkspaceContinuationValidator(), out var authority)
                || authority != _authorityDigest)
                throw new IOException("SR6 continuation publication changed.");
            var observed = _store.ReadRestoreTargetUnderLease(_admission.Owner.Owner, _candidate.Id, _path, out _, out _);
            // Ordinary restore itself rotates the ABA slot under this lease.
            // All other target facts, including the timestamp-bound snapshot,
            // and the exact private provenance must still be the reviewed ones.
            if (observed.Outcome != WorkspaceContinuationRestoreOutcome.Available || observed.Target is null
                || (observed.Target with { SlotGeneration = _admission.Target.SlotGeneration }) != _admission.Target
                || Sr6PlayIntegrity.Digest(observed.Target.Exists ? _store.ReadPrivateRecord(_path) : null) != _previousDigest)
                throw new IOException("SR6 continuation target changed before publication.");
            ThrowIfLinkOrReparsePoint(stagedPath, "SR6 continuation staging file");
            using (var stream = new FileStream(stagedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length != serialized.Length || File.GetLastWriteTimeUtc(stagedPath) != timestamp.UtcDateTime)
                    throw new IOException("SR6 continuation staging changed.");
                Span<byte> buffer = stackalloc byte[4096];
                int offset = 0;
                while (offset < serialized.Length)
                {
                    int count = stream.Read(buffer[..Math.Min(buffer.Length, serialized.Length - offset)]);
                    if (count == 0 || !buffer[..count].SequenceEqual(serialized.AsSpan(offset, count)))
                        throw new IOException("SR6 continuation staging changed.");
                    offset += count;
                }
            }
            _admission.ValidateFinalFence();
        }
    }

    public WorkspaceContinuationRestoreResult InspectRestoreTarget(OwnerScope owner, CharacterWorkspaceId id)
    {
        if (!ValidRestoreOwner(owner) || TryGetPath(owner, id) is not { } path)
            return RestoreUnavailable();
        try
        {
            if (!TrySecureExistingWorkspaceDirectory(owner, allowLegacyMigration: false))
                return IsConfirmedMissingInventoryDirectory(GetWorkspaceDirectory(owner))
                    ? MissingRestoreTarget(owner, id) : RestoreUnavailable();
            using var operation = AcquireWorkspaceOperation(owner, path, recoverStaleTempFiles: false);
            return ReadRestoreTargetUnderLease(owner, id, path, out _, out _);
        }
        catch (Exception e) when (RestoreStorageFailure(e)) { return RestoreUnavailable(); }
    }

    public WorkspaceContinuationRestoreResult RestoreContinuation(WorkspaceContinuationRestoreAdmission admission)
    {
        ArgumentNullException.ThrowIfNull(admission);
        try
        {
            if (!admission.TryOpenSnapshot(out var candidate) || candidate is null)
                return RestoreUnavailable();
            OwnerScope owner = admission.Owner.Owner;
            CharacterWorkspaceId id = candidate.Workspace.Id;
            if (!ValidRestoreOwner(owner) || TryGetPath(owner, id) is not { } path
                || admission.Target.OwnerId != owner.NormalizedValue
                || admission.Target.WorkspaceId != id
                || candidate.Workspace.LastUpdatedUtc.Offset != TimeSpan.Zero)
                return RestoreUnavailable();

            // Never migrate a legacy owner or record as an incidental restore effect.
            EnsureRestoreWorkspaceDirectory(owner);
            using var operation = AcquireWorkspaceOperation(owner, path, recoverStaleTempFiles: false);
            var observed = ReadRestoreTargetUnderLease(owner, id, path, out _, out _);
            if (observed.Outcome != WorkspaceContinuationRestoreOutcome.Available || observed.Target is null)
                return observed;
            if (observed.Target != admission.Target)
                return observed with { Outcome = WorkspaceContinuationRestoreOutcome.Conflict,
                    Blockers = ["continuation-target-changed"] };
            if (observed.Target.Exists && candidate.Workspace.ContentRevision <= observed.Target.ContentRevision)
                return observed with { Outcome = WorkspaceContinuationRestoreOutcome.Conflict,
                    Blockers = ["continuation-target-revision-conflict"] };

            // Reconstruct private fields only from the complete admitted receipts.
            // They remain imported/unverified and may never authorize a local replay.
            var ledger = candidate.DelegatedGmCharacterEdits.Select(receipt =>
                new DelegatedGmCharacterEditLedgerEntry(receipt.IdempotencyKeySha256,
                    receipt.CommandSha256, receipt)).ToArray();
            if (ledger.Length > MaximumDelegatedEditAuditEntries
                || !DelegatedGmCharacterEditLedgerValidator.IsValidSegmentedLedger(owner, id,
                    candidate.Workspace.ContentRevision, ledger, candidate.DelegatedGmHistorySegmentStarts)
                || !IsValidAuxiliaryState(id, candidate.Workspace.ContentRevision, candidate.Workspace.Document.AuxiliaryState)
                || WorkspaceContinuationSnapshotDigest.Compute(candidate) != admission.Receipt.SnapshotDigest)
                return new(WorkspaceContinuationRestoreOutcome.Rejected, Blockers: ["continuation-state-invalid"]);

            var history = new WorkspaceLocalHistory(admission.Receipt.IncarnationId,
                candidate.Workspace.ContentRevision, admission.Receipt.SnapshotDigest)
                { LastRestore = admission.Receipt };
            var record = BuildPersistedRecord(candidate.Workspace.Document,
                candidate.Workspace.ContentRevision, candidate.Workspace.SavedRevision, history,
                ledger, candidate.DelegatedGmHistorySegmentStarts);
            DateTimeOffset expectedTimestamp = candidate.Workspace.LastUpdatedUtc;
            _ = WriteRecordAtomically(path, record, observed.Target.Exists
                    ? WorkspaceWriteDisposition.ReplaceExisting : WorkspaceWriteDisposition.CreateNew,
                expectedTimestamp, beforeTargetReplace: () =>
                {
                    var finalTarget = ReadRestoreTargetUnderLease(owner, id, path, out _, out _);
                    if (finalTarget.Outcome != WorkspaceContinuationRestoreOutcome.Available
                        || finalTarget.Target != admission.Target)
                        throw new InvalidOperationException("continuation-target-changed");
                    RotateContinuationSlotUnderLease(path);
                    // Keep lifetime/source admission after all intervening reads
                    // and durable slot I/O. Slow storage must not carry an
                    // expired or canceled permit through the runner replacement.
                    // A rejected attempt may conservatively rotate only the slot.
                    admission.ValidateFinalFence();
                }, continuationAdmission: admission);

            // The rename is already a known commit. Reopen trouble must not be
            // reported as permission to repeat the write. Keep the local receipt.
            try
            {
                var reopened = ReadRestoreTargetUnderLease(owner, id, path, out var stored, out _);
                if (reopened.Target?.SnapshotDigest == admission.Receipt.SnapshotDigest
                    && stored?.LocalHistory?.LastRestore == admission.Receipt)
                    return new(WorkspaceContinuationRestoreOutcome.Applied, admission.Receipt, reopened.Target);
            }
            catch (Exception e) when (RestoreStorageFailure(e) || e is InvalidOperationException) { }
            return new(WorkspaceContinuationRestoreOutcome.Applied, admission.Receipt,
                Blockers: ["continuation-postcommit-reopen-required"], ReopenRequired: true);
        }
        catch (OperationCanceledException) { return new(WorkspaceContinuationRestoreOutcome.Canceled); }
        catch (InvalidOperationException)
        {
            return new(WorkspaceContinuationRestoreOutcome.Conflict, Blockers: ["continuation-final-fence-rejected"]);
        }
        catch (Exception e) when (RestoreStorageFailure(e)) { return RestoreUnavailable(); }
    }

    public WorkspaceContinuationRestoreResult RecoverContinuationRestore(OwnerScope owner, CharacterWorkspaceId id,
        Guid operationId, string admissionDigest)
    {
        if (!ValidRestoreOwner(owner) || operationId == Guid.Empty
            || !DelegatedGmCharacterEditLedgerValidator.IsSha256(admissionDigest)
            || TryGetPath(owner, id) is not { } path)
            return RestoreUnavailable();
        try
        {
            if (!TrySecureExistingWorkspaceDirectory(owner, allowLegacyMigration: false))
                return IsConfirmedMissingInventoryDirectory(GetWorkspaceDirectory(owner))
                    ? new(WorkspaceContinuationRestoreOutcome.RecoveryProofMissing) : RestoreUnavailable();
            using var operation = AcquireWorkspaceOperation(owner, path, recoverStaleTempFiles: false);
            var observed = ReadRestoreTargetUnderLease(owner, id, path, out var stored, out _);
            if (observed.Outcome != WorkspaceContinuationRestoreOutcome.Available) return observed;
            var receipt = stored?.LocalHistory?.LastRestore;
            if (receipt is null || receipt.OperationId != operationId || receipt.AdmissionDigest != admissionDigest)
                return new(WorkspaceContinuationRestoreOutcome.RecoveryProofMissing, Target: observed.Target);
            return new(WorkspaceContinuationRestoreOutcome.Recovered, receipt, observed.Target);
        }
        catch (Exception e) when (RestoreStorageFailure(e)) { return RestoreUnavailable(); }
    }

    private WorkspaceContinuationRestoreResult ReadRestoreTargetUnderLease(OwnerScope owner,
        CharacterWorkspaceId id, string path, out WorkspaceStoredDocument? stored,
        out WorkspaceContinuationSnapshot? snapshot)
    {
        stored = null; snapshot = null;
        var read = ReadWorkspaceUnderLease(owner, id, path, out var ledger, continuationRead: true);
        string? slotGeneration = ReadContinuationSlotUnderLease(path);
        if (read.Outcome == WorkspaceOperationOutcome.Missing)
            return MissingRestoreTarget(owner, id, slotGeneration);
        if (!read.Success || read.Value?.LocalHistory is null) return RestoreUnavailable();
        stored = read.Value;
        snapshot = new(owner.NormalizedValue, new(id, stored.Document, stored.LastUpdatedUtc,
            stored.ContentRevision, stored.SavedRevision), ledger.Select(entry => entry.Receipt).ToArray())
            { DelegatedGmHistorySegmentStarts = stored.DelegatedGmHistorySegmentStarts.ToArray() };
        return new(WorkspaceContinuationRestoreOutcome.Available, Target: new(owner.NormalizedValue,
            id, true, stored.LocalHistory.IncarnationId, stored.ContentRevision, stored.SavedRevision,
            WorkspaceContinuationSnapshotDigest.Compute(snapshot), slotGeneration));
    }

    private void EnsureRestoreWorkspaceDirectory(OwnerScope owner)
    {
        ValidateStaticAncestorChain(_stateDirectory);
        EnsureSecureDirectory(_stateDirectory, "workspace state root");
        VerifyPrivateStateRoot(_stateDirectory);
        string ownerDirectory = OwnerScopedStatePath.ResolveWorkspaceOwnerDirectory(_stateDirectory, owner);
        if (!PathComparer.Equals(ownerDirectory, _stateDirectory))
        {
            string ownersDirectory = Path.Combine(_stateDirectory, "owners");
            EnsurePathContained(_stateDirectory, ownersDirectory, "workspace owners directory");
            EnsureSecureDirectory(ownersDirectory, "workspace owners directory");
            using var migration = AcquireOwnerMigrationOperation(owner, ownerDirectory, recoverStaleTempFiles: false);
            RefuseLegacyContinuationDirectory(owner, ownerDirectory);
            EnsureSecureDirectory(ownerDirectory, "workspace owner directory");
        }
        EnsureSecureDirectory(Path.Combine(ownerDirectory, "workspaces"), "workspace directory");
    }

    private static bool ValidRestoreOwner(OwnerScope owner) => owner.IsLocalSingleUser
        || (!owner.UsesLocalSingleUserValue && !string.IsNullOrWhiteSpace(owner.NormalizedValue));

    private static WorkspaceContinuationRestoreResult MissingRestoreTarget(OwnerScope owner, CharacterWorkspaceId id,
        string? slotGeneration = null)
        => new(WorkspaceContinuationRestoreOutcome.Available,
            Target: new(owner.NormalizedValue, id, false, null, 0, 0, null, slotGeneration));

    private static WorkspaceContinuationRestoreResult RestoreUnavailable()
        => new(WorkspaceContinuationRestoreOutcome.Unavailable, Blockers: ["continuation-storage-unavailable"]);

    private static bool RestoreStorageFailure(Exception e) => e is IOException or UnauthorizedAccessException
        or JsonException or ArgumentException or NotSupportedException;
}
