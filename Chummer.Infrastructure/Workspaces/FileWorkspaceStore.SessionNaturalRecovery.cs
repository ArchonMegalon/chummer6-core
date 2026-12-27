using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Tx = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    internal SessionNaturalRecoveryCanonicalReview InspectUncommittedSessionNaturalRecoveryReservation(
        IOwnerContextLeaseAccessor owners, IOwnerContextLease lease, Sr5RecoveryCommand command,
        ICharacterSourceDataResolver sources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
    {
        var stamp = lease.Stamp;
        RecoveryOwner(owners, lease, stamp);
        if (!Tx.ValidCommand(command) || command.OwnerId != stamp.Owner.NormalizedValue
            || command.Request.Action != Sr5RecoveryAction.Reserve)
            throw new IOException("recovery_absence_command_invalid");
        var id = command.Request.WorkspaceId;
        string path = TryGetPath(stamp.Owner, id) ?? throw new IOException("recovery_workspace_unavailable");
        // The existing lock excludes writers without creating/chmodding a lock or
        // invoking temporary-file / Windows publication recovery during inspection.
        string lockPath = Path.GetFullPath(path + LockFileSuffix);
        EnsurePathContained(_stateDirectory, lockPath, "Recovery inspection lock");
        ThrowIfLinkOrReparsePoint(lockPath, "Recovery inspection lock");
        using var operation = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.None);
        ThrowIfLinkOrReparsePoint(lockPath, "Recovery inspection lock");
        RequireRecoveryPublicationAbsent(path);
        // File.Exists in the ordinary archive reader is not an absence witness
        // for an inaccessible path or a directory occupying the archive slot.
        try
        {
            if ((File.GetAttributes(path + RecoveryContinuationSuffix5472) & FileAttributes.Directory) != 0)
                throw new IOException("recovery_original_corrupt");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        var archive = ReadRecoveryContinuationArchive5472(path);
        SessionPlayEncoding.Conflict(archive.Entries.All(x =>
            x.Receipt.Operation.Command.Request.OperationId != command.Request.OperationId),
            "recovery-canonical-original-needs-inspection");
        var saved = ReadRecoveryUnderLease(path, id, owners, lease, stamp, out _, out var environment,
            completeReadObservation: true);
        using var current = environment;
        SessionPlayEncoding.Conflict(Tx.Lookup(stamp.Owner, saved, command.Request.OperationId, Tx.Digest(command)).Outcome
            == Sr5RecoveryOutcome.NotFound, "recovery-canonical-original-needs-inspection");
        // An unrelated interrupted plan can also predate its journal intent. Do
        // not let a new operation identity hide that unresolved canonical evidence.
        foreach (var plan in archive.Entries)
        {
            var live = saved.Document.AuxiliaryState.Sr5NaturalRecovery?.Operations.SingleOrDefault(x =>
                x.Command.Request.OperationId == plan.Receipt.Operation.Command.Request.OperationId);
            if (plan.NoEffect is not null)
            {
                if (live is not null) throw new IOException("recovery_no_effect_divergence");
                continue;
            }
            if (live is null || live.Digest != plan.Receipt.Operation.Digest
                || live.Activity.Phase == Sr5RecoveryPhase.RollUnresolved
                || live.Activity.Phase is (Sr5RecoveryPhase.Completed or Sr5RecoveryPhase.Cancelled) && !plan.JournalAcknowledged)
                throw new IOException("recovery_other_original_unresolved");
        }
        var binding = RecoverySessionBinding(path, saved, current, stamp, project);
        var review = Tx.Review(stamp.Owner, saved, command.Request, RecoverySources(current, sources), RecoveryRuntime(current),
            RecoveryBinding(path, stamp, saved, current), LearningContext5703(current, saved));
        // Owner admission and runtime quote change on reopen; the command's
        // durable source binding must still describe this exact saved observation.
        SessionPlayEncoding.Conflict(command.WorkspaceRevision == review.Command.WorkspaceRevision
            && command.AuxiliaryDigest == review.Command.AuxiliaryDigest && command.LedgerDigest == review.Command.LedgerDigest
            && command.LocalIncarnationId == review.Command.LocalIncarnationId && command.ActivityDigest == review.Command.ActivityDigest,
            "recovery-canonical-review-stale");
        current!.ValidateReadObservation();
        RequireRecoveryPublicationAbsent(path);
        RecoveryOwner(owners, lease, stamp);
        return new(review, binding);
    }

    internal void ResolveSessionNaturalRecoveryReservation(IOwnerContextLeaseAccessor owners, IOwnerContextLease lease,
        CharacterWorkspaceId id, SessionNaturalRecoveryNoEffectCommit resolution)
    {
        var stamp = lease.Stamp; RecoveryOwner(owners, lease, stamp);
        var original = resolution.Original; var intent = original.Intent; var command = intent.Command;
        SessionNaturalRecoveryRules.ValidateReview(intent.Review, stamp.Owner, id.Value);
        if (command.Request.Action != Sr5RecoveryAction.Reserve || command.Request.WorkspaceId != id
            || original.Receipt is not null || original.Unresolved is not null)
            throw new IOException("recovery_no_effect_original_invalid");
        string path = TryGetPath(stamp.Owner, id) ?? throw new IOException("recovery_workspace_unavailable");
        // Lock order remains owner -> journal -> workspace. This acquisition must not repair or publish a runner.
        using var operation = AcquireWorkspaceOperation(stamp.Owner, path, recoverStaleTempFiles: false,
            recoverWindowsPublication: false);
        var archive = ReadRecoveryContinuationArchive5472(path);
        var plans = archive.Entries.Where(x => x.Receipt.Operation.Command.Request.OperationId == command.Request.OperationId).ToArray();
        if (plans.Length != 1) throw new IOException("recovery_no_effect_plan_unavailable");
        var plan = plans[0];
        if (plan.JournalAcknowledged || plan.OriginalRecordDigest is null
            || SessionPlayEncoding.Digest(plan.Receipt.Intent) != SessionPlayEncoding.Digest(intent))
            throw new IOException("recovery_no_effect_preimage_unavailable");
        var result = new SessionNaturalRecoveryNoEffect(command.Request.OperationId, SessionPlayEncoding.Digest(intent),
            plan.OriginalRecordDigest, plan.RecordDigest, "");
        result = result with { Digest = SessionPlayEncoding.Digest(result) };
        SessionNaturalRecoveryRules.ValidateNoEffect(result, intent);
        if (original.NoEffect is { } resolved)
        {
            // A durable journal witness allows subsequent local work, but never overrides
            // conflicting canonical evidence or a replacement of the reviewed lineage.
            if (SessionPlayEncoding.Digest(resolved) != SessionPlayEncoding.Digest(result))
                throw new IOException("recovery_no_effect_divergence");
        }
        else
        {
            if (plan.NoEffect is not null) throw new IOException("recovery_no_effect_journal_missing");
        }
        var record = ReadPrivateRecord(path);
        var canonical = intent.Review.Canonical;
        if (!TryMaterializeRecord(record, out var document, out long revision, out long savedRevision, out bool migration)
            || migration || revision != savedRevision || revision < canonical.ContentRevision || revision < command.WorkspaceRevision
            || record.LocalHistory is not { } local || !local.IsValid(revision)
            || local.LocalAdoption is { } adoption && (adoption.OwnerId != stamp.Owner.NormalizedValue || adoption.WorkspaceId != id)
            || local.IncarnationId != canonical.IncarnationId || local.IncarnationId != command.LocalIncarnationId
            || local.ImportedThroughRevision > command.WorkspaceRevision
            || string.IsNullOrWhiteSpace(canonical.SlotGeneration) || ReadContinuationSlotUnderLease(path) != canonical.SlotGeneration)
            throw new IOException("recovery_no_effect_preimage_changed");
        // Only a journal witness permits unrelated changes, including auxiliary-only work
        // at the same content revision. That revision must still have its original payload.
        if (revision == command.WorkspaceRevision && Tx.Hash(document.Content) != plan.Receipt.Operation.PayloadDigest)
            throw new IOException("recovery_no_effect_preimage_changed");
        if (original.NoEffect is null
            && (RecoveryReservationPreimageDigest(path) != plan.OriginalRecordDigest
                || revision != canonical.ContentRevision || savedRevision != canonical.SavedRevision
                || revision != command.WorkspaceRevision || document.AuxiliaryStateDigest != canonical.AuxiliaryDigest
                || document.AuxiliaryStateDigest != command.AuxiliaryDigest
                || Tx.LedgerDigest(document.AuxiliaryState.Sr5NaturalRecovery) != command.LedgerDigest))
            throw new IOException("recovery_no_effect_preimage_changed");
        var saved = new WorkspaceStoredDocument(id, document, revision, savedRevision,
            new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero)) { LocalHistory = local };
        if (CharacterCreationFinalizationDigest.Compute(record) == plan.RecordDigest || !Tx.IsValidHistory(saved)
            || Tx.Lookup(stamp.Owner, saved, command.Request.OperationId, Tx.Digest(command)).Outcome != Sr5RecoveryOutcome.NotFound)
            throw new IOException("recovery_no_effect_canonical_original_present");
        foreach (var other in archive.Entries.Where(x => !ReferenceEquals(x, plan)
            && x.Receipt.Intent.Review.Canonical.IncarnationId == local.IncarnationId))
        {
            var live = document.AuxiliaryState.Sr5NaturalRecovery?.Operations.SingleOrDefault(x =>
                x.Command.Request.OperationId == other.Receipt.Operation.Command.Request.OperationId);
            if (other.NoEffect is not null)
            {
                if (live is not null) throw new IOException("recovery_no_effect_divergence");
                continue;
            }
            if (live is null || live.Digest != other.Receipt.Operation.Digest || live.Activity.Phase == Sr5RecoveryPhase.RollUnresolved
                || live.Activity.Phase is (Sr5RecoveryPhase.Completed or Sr5RecoveryPhase.Cancelled) && !other.JournalAcknowledged)
                throw new IOException("recovery_other_original_unresolved");
        }
        if (plan.NoEffect is { } prior && SessionPlayEncoding.Digest(prior) != SessionPlayEncoding.Digest(result))
            throw new IOException("recovery_no_effect_divergence");
        var next = plan.NoEffect is not null ? archive : SealRecoveryContinuations5472(archive.Entries.Select(x => ReferenceEquals(x, plan)
            ? x with { NoEffect = result } : x).ToArray());
        byte[] nextBytes = EncodeOriginalArchive5472(next, 16 * 1024 * 1024);
        byte[]? resumableBytes = original.NoEffect is not null && plan.NoEffect is null ? nextBytes : null;
        string? retained = RequireRecoveryPublicationAbsent(path, resumableBytes);
        RecoveryOwner(owners, lease, stamp);
        resolution.Resolve(result); // Publish/read back the terminal journal record while writers remain excluded.
        RecoveryOwner(owners, lease, stamp);
        if (plan.NoEffect is null)
        {
            ConsumeRecoveryAcknowledgementTemporary(path, archive, resumableBytes, retained);
            WriteEncodedOriginalArchive5472(path + RecoveryContinuationSuffix5472, nextBytes);
            if (ReadRecoveryContinuationArchive5472(path).Digest != next.Digest)
                throw new IOException("recovery_no_effect_readback_changed");
        }
        RecoveryOwner(owners, lease, stamp);
    }

    private void ConsumeRecoveryAcknowledgementTemporary(string path, RecoveryContinuationArchive5472 before,
        byte[]? expected, string? retained)
    {
        // Under both leases, consume only the one verified, recoverable copy.
        // A crash before replacement leaves the original and durable journal
        // intact. The normal writer always serializes the trusted next state.
        if (ReadRecoveryContinuationArchive5472(path).Digest != before.Digest
            || RequireRecoveryPublicationAbsent(path, expected) != retained)
            throw new IOException("recovery_acknowledgement_divergence");
        if (retained is not null)
            DeleteRegularFileIfPresent(retained, "Recovery acknowledgement temporary");
        RequireRecoveryPublicationAbsent(path);
    }

    private string? RequireRecoveryPublicationAbsent(string path, byte[]? expectedAcknowledgement = null)
    {
        string directory = Path.GetDirectoryName(path)!;
        // Only a durable journal result may identify one exact archive acknowledgement.
        // Every other temporary/sidecar and rule-update publication remains evidence.
        var temporaries = Directory.EnumerateFileSystemEntries(directory, Path.GetFileName(path) + "*")
            .Where(x => Path.GetFileName(x).Contains(TempFileMarker, StringComparison.Ordinal)).ToArray();
        string? retained = null;
        if (temporaries.Length != 0)
        {
            string prefix = path + RecoveryContinuationSuffix5472 + TempFileMarker;
            if (expectedAcknowledgement is null || temporaries.Length != 1
                || !temporaries[0].StartsWith(prefix, StringComparison.Ordinal))
                throw new IOException("recovery_workspace_publication_unresolved");
            retained = temporaries[0];
            string suffix = retained[prefix.Length..];
            if (!Guid.TryParseExact(suffix, "N", out var publication) || publication == Guid.Empty || publication.ToString("N") != suffix)
                throw new IOException("recovery_workspace_publication_unresolved");
            ThrowIfLinkOrReparsePoint(retained, "Recovery acknowledgement temporary");
            if ((File.GetAttributes(retained) & (FileAttributes.Directory | FileAttributes.ReadOnly)) != 0
                || new FileInfo(retained).Length != expectedAcknowledgement.Length)
                throw new IOException("recovery_workspace_publication_unresolved");
            if (!OperatingSystem.IsWindows() && File.GetUnixFileMode(retained) != SecureFileMode)
                throw new IOException("recovery_workspace_publication_unresolved");
            using var stream = new FileStream(retained, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length != expectedAcknowledgement.Length)
                throw new IOException("recovery_workspace_publication_unresolved");
            byte[] bytes = new byte[expectedAcknowledgement.Length];
            stream.ReadExactly(bytes);
            if (!bytes.AsSpan().SequenceEqual(expectedAcknowledgement) || stream.ReadByte() != -1)
                throw new IOException("recovery_workspace_publication_unresolved");
        }
        string branches = Path.Combine(directory, ".rule-update-branches", Path.GetFileNameWithoutExtension(path));
        ThrowIfLinkOrReparsePoint(Path.GetDirectoryName(branches)!, "Recovery rule publication root");
        ThrowIfLinkOrReparsePoint(branches, "Recovery rule publication");
        bool exists = true;
        try { _ = File.GetAttributes(branches); }
        catch (FileNotFoundException) { exists = false; }
        catch (DirectoryNotFoundException) { exists = false; }
        // Exists APIs also return false for access failures; those are not absence proof.
        if (exists) throw new IOException("recovery_workspace_publication_unresolved");
        return retained;
    }

    private static string RecoveryReservationPreimageDigest(string path)
    {
        ThrowIfLinkOrReparsePoint(path, "Recovery reservation preimage");
        using var stream = File.OpenRead(path);
        return CharacterCreationFinalizationDigest.Compute(new {
            Schema = "sr5-recovery-reserve-preimage/v1",
            BytesDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)),
            TimestampUtc = File.GetLastWriteTimeUtc(path)
        });
    }

    private SessionConditionTransferBinding RecoverySessionBinding(string path, WorkspaceStoredDocument saved,
        GearCurrentEnvironment? current, OwnerContextStamp stamp,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        bool readObservationValidated = false)
    {
        if (current is null || saved.ContentRevision != saved.SavedRevision || HasPendingGearEquipment(saved))
            throw new IOException("recovery_session_retained_source_required");
        // Only a complete, immutable read can supply the opening observation.
        // Sourcebook selection, writes and absence checks still validate afresh.
        var sources = RecoverySources(current, null!, readObservationValidated && CanReuseRecoveryObservation);
        var authority = project(saved, sources, ConditionEnvironmentDigest(current),
            LearningContext5703(current, saved));
        SessionPlayInitialConditionSource5412.Validate(authority);
        return new(authority, saved.ContentRevision, saved.SavedRevision, saved.LocalHistory!.IncarnationId,
            ReadContinuationSlotUnderLease(path) ?? throw new IOException("recovery_session_slot_required"),
            saved.Document.AuxiliaryStateDigest, SessionPlayEncoding.Digest(stamp));
    }
    internal SessionNaturalRecoveryCanonicalReview ReviewSessionNaturalRecovery5472(IOwnerContextLeaseAccessor owners,
        IOwnerContextLease lease, Sr5RecoveryRequest request, ICharacterSourceDataResolver sources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
    {
        var stamp = lease.Stamp; RecoveryOwner(owners, lease, stamp);
        string path = TryGetPath(stamp.Owner, request.WorkspaceId) ?? throw new IOException("recovery_workspace_unavailable");
        using var operation = AcquireWorkspaceOperation(stamp.Owner, path, recoverStaleTempFiles: false);
        // The review can share one immutable rule evaluation with the private
        // read of this exact document. A later commit reads its own record.
        var saved = ReadRecoveryUnderLease(path, request.WorkspaceId, owners, lease, stamp, out _, out var environment,
            completeReadObservation: true);
        using var current = environment;
        var binding = RecoverySessionBinding(path, saved, current, stamp, project,
            readObservationValidated: true);
        // The authority callback can change the owner or the saved files. Check both
        // before quoting, even when the opening read already validated immutable rules.
        bool reuse = current is { Capture.SourcebookSelection: null } && CanReuseRecoveryObservation;
        if (reuse) current!.ValidateStorageFence();
        var resolution = current is null ? null : RecoveryResolution(current, readObservationValidated: reuse);
        string runtime = RecoveryRuntime(current);
        string sourceBinding = RecoveryBinding(path, stamp, saved, current);
        var imported = LearningContext5703(current, saved);
        Sr5RecoveryReview review;
        // Only this synchronous quote may share its native sheet. Retire the
        // carrier before the final live observation; commits admit their own reads.
        using (var observation = NativeRecoveryReadObservation(saved, current, imported, resolution))
            review = Tx.Review(stamp.Owner, saved, request, observation ?? resolution?.Resolver ?? sources,
                runtime, sourceBinding, imported);
        current!.ValidateReadObservation(); RecoveryOwner(owners, lease, stamp);
        return new(review, binding);
    }
    // Original lookup does not require today's rules, source resolver, or quote. No repair/migration.
    private Sr5RecoveryResult LookupRecoveryOriginal5472(string path, CharacterWorkspaceId id, string owner, Guid operationId, string digest)
    {
        if (ReadRecoveryContinuationArchive5472(path).Entries.Any(x => x.Receipt.Operation.Command.Request.OperationId == operationId
            && x.NoEffect is not null)) return new(Sr5RecoveryOutcome.Conflict);
        var record = ReadPrivateRecord(path);
        if (!TryMaterializeRecord(record, out var document, out long revision, out long savedRevision, out bool migration)
            || migration || record.LocalHistory is not { } local || !local.IsValid(revision)) return new(Sr5RecoveryOutcome.Unknown);
        var saved = new WorkspaceStoredDocument(id, document, revision, savedRevision,
            new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero)) { LocalHistory = local };
        var scope = owner == Chummer.Contracts.Owners.OwnerScope.LocalSingleUser.NormalizedValue
            ? Chummer.Contracts.Owners.OwnerScope.LocalSingleUser : new Chummer.Contracts.Owners.OwnerScope(owner);
        return Tx.Lookup(scope, saved, operationId, digest);
    }
    internal Sr5RecoveryResult LookupSessionNaturalRecovery5472(IOwnerContextLeaseAccessor owners, IOwnerContextLease lease,
        CharacterWorkspaceId id, Guid operationId, string digest)
    {
        try
        {
            var stamp = lease.Stamp; RecoveryOwner(owners, lease, stamp);
            string path = TryGetPath(stamp.Owner, id) ?? throw new IOException("recovery_workspace_unavailable");
            using var operation = AcquireWorkspaceOperation(stamp.Owner, path, recoverStaleTempFiles: false);
            var result = LookupRecoveryOriginal5472(path, id, stamp.Owner.NormalizedValue, operationId, digest);
            RecoveryOwner(owners, lease, stamp); return result;
        }
        catch (Exception ex) when (RecoveryExpected(ex)) { return new(Sr5RecoveryOutcome.Unknown); }
    }
    internal SessionNaturalRecoveryReceipt ReadSessionNaturalRecovery5472(IOwnerContextLeaseAccessor owners,
        IOwnerContextLease lease, CharacterWorkspaceId id, SessionNaturalRecoveryIntent intent, Sr5RecoveryOperation original,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
    {
        var stamp = lease.Stamp; RecoveryOwner(owners, lease, stamp);
        string path = TryGetPath(stamp.Owner, id) ?? throw new IOException("recovery_workspace_unavailable");
        using var operation = AcquireWorkspaceOperation(stamp.Owner, path, recoverStaleTempFiles: false);
        return ReadRecoveryContinuationUnderLease5472(path, owners, lease, intent, original, project);
    }
    private SessionNaturalRecoveryReceipt ReadRecoveryContinuationUnderLease5472(string path, IOwnerContextLeaseAccessor owners,
        IOwnerContextLease lease, SessionNaturalRecoveryIntent intent, Sr5RecoveryOperation original,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
    {
        var stamp = lease.Stamp; var id = intent.Command.Request.WorkspaceId;
        var lookup = LookupRecoveryOriginal5472(path, id, stamp.Owner.NormalizedValue, intent.Command.Request.OperationId, Tx.Digest(intent.Command));
        if (lookup.Operation?.Digest != original.Digest) throw new IOException("recovery_original_changed");
        var plan = RequireRecoveryContinuationOriginal5472(path, intent, original);
        // Reopen the published record independently of the write. Share the
        // evaluation only inside this read, then verify the receipt and live
        // observation against the original plan before acknowledging it.
        var saved = ReadRecoveryUnderLease(path, id, owners, lease, stamp, out _, out var environment,
            completeReadObservation: true);
        using var current = environment;
        if (saved.Document.AuxiliaryState.Sr5NaturalRecovery?.Operations.LastOrDefault()?.Digest != original.Digest
            || saved.ContentRevision != original.RecordedRevision || Tx.Hash(saved.Document.Content) != original.PayloadDigest
            || saved.LocalHistory?.IncarnationId != intent.Review.Canonical.IncarnationId
            || ReadContinuationSlotUnderLease(path) != intent.Review.Canonical.SlotGeneration)
            throw new IOException("recovery_committed_state_changed");
        var binding = RecoverySessionBinding(path, saved, current, stamp, project,
            readObservationValidated: true);
        var receipt = new SessionNaturalRecoveryReceipt(intent, original, binding.Authority,
            SessionNaturalRecoveryRules.CanonicalCondition(binding.Authority), "");
        receipt = receipt with { Digest = SessionPlayEncoding.Digest(receipt) };
        SessionNaturalRecoveryRules.ValidateReceipt(receipt, intent);
        if (receipt.Digest != plan.Receipt.Digest) throw new IOException("recovery_continued_authority_changed");
        current!.ValidateReadObservation(); RecoveryOwner(owners, lease, stamp);
        return receipt;
    }
}
