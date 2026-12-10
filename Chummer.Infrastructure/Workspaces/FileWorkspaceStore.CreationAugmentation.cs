using System.Text;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore : ICharacterCreationAugmentationCommitCapability
{
    private sealed record CreationAugmentationIntent(Guid OperationId, string CommandDigest);
    private static string CreationAugmentationIntentPath(string path) => path + ".creation-augmentation-pending";

    private static CreationAugmentationIntent? ReadCreationAugmentationIntent(string path)
    {
        string marker = CreationAugmentationIntentPath(path);
        ThrowIfLinkOrReparsePoint(marker, "Create augmentation intent");
        if (!File.Exists(marker)) return null;
        if (new FileInfo(marker).Length > 4096) throw new IOException("Invalid Create augmentation intent.");
        var intent = JsonSerializer.Deserialize<CreationAugmentationIntent>(File.ReadAllText(marker));
        if (intent is null || intent.OperationId == Guid.Empty || !CharacterCreationFinalizationDigest.IsCanonical(intent.CommandDigest))
            throw new IOException("Invalid Create augmentation intent.");
        return intent;
    }

    public Guid? FindPendingCreationAugmentation(OwnerScope owner, CharacterWorkspaceId workspaceId)
    {
        if (!owner.IsLocalSingleUser && IsInvalidScopedOwner(owner)) throw new IOException("Invalid Create owner.");
        string path = TryGetPath(owner, workspaceId) ?? throw new IOException("Saved runner unavailable.");
        using var operation = AcquireWorkspaceOperation(owner, path);
        var intent = ReadCreationAugmentationIntent(path);
        if (intent is null) return null;
        var read = ReadWorkspaceUnderLease(owner, workspaceId, path, out _);
        return read.Success && read.Value is { } saved
            && CharacterCreationAugmentationService.Lookup(saved, owner.NormalizedValue, intent.OperationId, intent.CommandDigest)?.Value is not null
                ? null : intent.OperationId;
    }

    public CharacterCreationFoundationResult<CharacterCreationAugmentationReceipt> CommitCreationAugmentation(
        OwnerScope owner, CharacterCreationAugmentationConfirmation confirmation,
        ICharacterSourceDataResolver sources, ICharacterCreationAugmentationAuthority authority,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        confirmation = CharacterCreationAugmentationService.Freeze(confirmation);
        var request = confirmation.Preview.Request;
        var id = request.Binding.WorkspaceId;
        string command = CharacterCreationFinalizationDigest.Compute(confirmation);
        if (!confirmation.ExplicitlyConfirmed || request.Binding.OwnerId != owner.NormalizedValue
            || !owner.IsLocalSingleUser && IsInvalidScopedOwner(owner))
            return CharacterCreationAugmentationService.Reject<CharacterCreationAugmentationReceipt>("Explicit confirmation by the original owner is required.");
        string? path = TryGetPath(owner, id);
        if (path is null) return CharacterCreationAugmentationService.Reject<CharacterCreationAugmentationReceipt>("Saved runner unavailable.");
        try
        {
            if (!TrySecureExistingWorkspaceDirectory(owner, allowLegacyMigration: false))
                return CharacterCreationAugmentationService.Reject<CharacterCreationAugmentationReceipt>("Saved runner unavailable.");
            using var operation = AcquireWorkspaceOperation(owner, path);
            var read = ReadWorkspaceUnderLease(owner, id, path, out var delegatedLedger);
            if (!read.Success || read.Value is not { } saved)
                return CharacterCreationAugmentationService.Reject<CharacterCreationAugmentationReceipt>("Saved runner unavailable.");
            var replay = CharacterCreationAugmentationService.Lookup(saved, owner.NormalizedValue, request.OperationId, command);
            if (replay is not null) return replay;
            var pending = ReadCreationAugmentationIntent(path);
            if (pending is not null)
            {
                var resolved = CharacterCreationAugmentationService.Lookup(saved, owner.NormalizedValue, pending.OperationId, pending.CommandDigest);
                if (resolved?.Value is null)
                    return CharacterCreationAugmentationService.Unknown("A previous purchase has an unknown outcome. Recover its saved status; do not repeat it.");
                File.Delete(CreationAugmentationIntentPath(path));
            }
            if (!CharacterCreationAugmentationService.TryBuild(saved, owner.NormalizedValue, sources, authority, confirmation,
                    out var replacement, out var receipt))
                return CharacterCreationAugmentationService.Reject<CharacterCreationAugmentationReceipt>("The Create quote changed. Review the current runner again.");
            cancellationToken.ThrowIfCancellationRequested();
            // Durable no-replay fence precedes the one target replacement. An uncertain
            // write remains pending across process death; only a matching receipt clears it.
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new CreationAugmentationIntent(request.OperationId, command)));
            using (var marker = new FileStream(CreationAugmentationIntentPath(path), FileMode.CreateNew,
                       FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { marker.Write(bytes); marker.Flush(flushToDisk: true); }
            var record = BuildPersistedRecord(replacement!, receipt!.ContentRevision, receipt.ContentRevision,
                saved.LocalHistory!, delegatedLedger, saved.DelegatedGmHistorySegmentStarts);
            WriteRecordAtomically(path, record, WorkspaceWriteDisposition.ReplaceExisting,
                beforeTargetReplace: () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!CharacterCreationAugmentationService.TryBuild(saved, owner.NormalizedValue, sources, authority,
                            confirmation, out var current, out var currentReceipt)
                        || currentReceipt!.ReceiptDigest != receipt.ReceiptDigest
                        || current!.AuxiliaryStateDigest != replacement!.AuxiliaryStateDigest)
                        throw new IOException("Create augmentation source changed before replacement.");
                }, admittedCreationAugmentationReceipt: receipt);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or JsonException)
        { /* A returned candidate is not durable success. Reopen and lookup below. */ }
        var observed = owner.IsLocalSingleUser ? Get(id) : Get(owner, id);
        return observed.Success && observed.Value is { } after
            ? CharacterCreationAugmentationService.Lookup(after, owner.NormalizedValue, request.OperationId, command)
                ?? CharacterCreationAugmentationService.Unknown("Purchase outcome unknown. Check its saved status before continuing.")
            : CharacterCreationAugmentationService.Unknown("Purchase outcome unknown. Reopen this runner to check its saved status.");
    }

    private void ValidateCreationAugmentationWrite(string path, PersistedWorkspaceRecord record,
        WorkspaceWriteDisposition disposition, CharacterCreationAugmentationReceipt? admitted,
        DateTimeOffset? restoredTimestamp, WorkspaceContinuationRestoreAdmission? continuationAdmission,
        PrivateClosureRestoreAdmission? closureAdmission)
    {
        var previous = disposition == WorkspaceWriteDisposition.ReplaceExisting ? ReadPrivateRecord(path) : null;
        static WorkspaceDocumentAuxiliaryState? History(PersistedWorkspaceRecord? value)
            => value?.AuxiliaryState?.CharacterCreationFinalizationArchive?.State ?? value?.AuxiliaryState;
        var before = History(previous);
        var after = History(record);
        var oldRows = before?.CharacterCreationAugmentationReceipts ?? [];
        var newRows = after?.CharacterCreationAugmentationReceipts ?? [];
        if (oldRows.Count == 0 && newRows.Count == 0 && before?.CharacterCreationAugmentationDraft is null
            && after?.CharacterCreationAugmentationDraft is null) return;
        if (newRows.Count == 0 && oldRows.Count == 0) throw new IOException("Create augmentation receipts are missing.");
        var id = admitted?.WorkspaceId ?? newRows.FirstOrDefault()?.WorkspaceId ?? oldRows[0].WorkspaceId;
        if (!CharacterCreationAugmentationRules.IsValidLedger(id, record.ContentRevision ?? 0,
                after?.CharacterCreationAugmentationDraft, after?.CharacterCreationAugmentationReceipts)
            || oldRows.Count > newRows.Count || !CharacterCreationAugmentationRules.Same(oldRows,
                (IReadOnlyList<CharacterCreationAugmentationReceipt>)newRows.Take(oldRows.Count).ToArray()))
            throw new IOException("The durable Create augmentation history changed.");
        // Only the existing typed restore may import purchases. The exact portable
        // snapshot and store-created replay boundary must still match its receipt;
        // archive presence or an ImportedThroughRevision alone grants nothing.
        bool restoring = IsAdmittedCreationAugmentationRestore(path, record, disposition,
            restoredTimestamp, continuationAdmission, closureAdmission);
        if (restoring && admitted is not null)
            throw new IOException("A restore cannot also admit a local Create purchase.");
        if (admitted is null && !restoring)
        {
            if (!CharacterCreationAugmentationRules.Same(before?.CharacterCreationAugmentationDraft, after?.CharacterCreationAugmentationDraft)
                || oldRows.Count != newRows.Count)
                throw new IOException("Create augmentation purchases require the typed transaction.");
        }
        else if (admitted is not null && (previous is null || record.AuxiliaryState?.CharacterCreationFinalizationArchive is not null
            || newRows.Count != oldRows.Count + 1 || !CharacterCreationAugmentationRules.Same(newRows[^1], admitted)))
            throw new IOException("The Create purchase must append exactly one admitted receipt.");
        if (record.AuxiliaryState?.CharacterCreationAugmentationDraft is { } active)
        {
            if (!TryMaterializeRecord(record, out var document, out long revision, out long savedRevision, out _)
                || active.ContextDigest != CharacterCreationAugmentationRules.ContextDigest(
                    new WorkspaceStoredDocument(id, document, revision, savedRevision, default)))
                throw new IOException("Confirmed Create augmentations lock their prerequisite, attributes, skills, qualities and Magic context. No draft was reset.");
        }
        // An imported archive is historical evidence, not a new local finalization.
        // Its admitted Career state may already contain later implant changes.
        if (!restoring && previous?.AuxiliaryState?.CharacterCreationAugmentationDraft is { } completing
            && record.AuxiliaryState?.CharacterCreationFinalizationArchive is not null
            && !CharacterCreationAugmentationRules.ContainsMaterialization(ResolveContent(record) ?? string.Empty, completing))
            throw new IOException("Finalization must retain every confirmed Create augmentation and its effects. Use the manual final review.");
    }

    private bool IsAdmittedCreationAugmentationRestore(string path, PersistedWorkspaceRecord record,
        WorkspaceWriteDisposition disposition, DateTimeOffset? timestamp,
        WorkspaceContinuationRestoreAdmission? continuation, PrivateClosureRestoreAdmission? closure)
    {
        if (continuation is null && closure is null) return false;
        if (continuation is not null && closure is not null)
            throw new IOException("Ambiguous Create history restore admission.");
        var owner = continuation?.Owner.Owner ?? closure!.Owner.Owner;
        var target = continuation?.Target ?? closure!.Target;
        var receipt = continuation?.Receipt ?? closure!.Receipt;
        if (!ValidRestoreOwner(owner) || target.OwnerId != owner.NormalizedValue
            || !PathComparer.Equals(TryGetPath(owner, target.WorkspaceId), path)
            || target.Exists != (disposition == WorkspaceWriteDisposition.ReplaceExisting)
            || timestamp is null || timestamp.Value.Offset != TimeSpan.Zero
            || !TryMaterializeRecord(record, out var document, out long revision, out long savedRevision, out bool migrated)
            || migrated || receipt.ContentRevision != revision || receipt.SavedRevision != savedRevision
            || !CharacterCreationAugmentationRules.Same(record.LocalHistory,
                new WorkspaceLocalHistory(receipt.IncarnationId, revision, receipt.SnapshotDigest) { LastRestore = receipt }))
            throw new IOException("Create history does not match its restore admission.");
        var snapshot = new WorkspaceContinuationSnapshot(owner.NormalizedValue,
            new(target.WorkspaceId, document, timestamp.Value, revision, savedRevision),
            (record.DelegatedGmCharacterEdits ?? []).Select(entry => entry.Receipt).ToArray())
            { DelegatedGmHistorySegmentStarts = record.DelegatedGmHistorySegmentStarts ?? [] };
        var history = document.AuxiliaryState.CharacterCreationFinalizationArchive?.State ?? document.AuxiliaryState;
        if (WorkspaceContinuationSnapshotDigest.Compute(snapshot) != receipt.SnapshotDigest
            || (history.CharacterCreationAugmentationReceipts ?? []).Any(row => row.OwnerId != owner.NormalizedValue))
            throw new IOException("Create history differs from the admitted portable snapshot.");
        continuation?.ValidateFinalFence();
        closure?.ValidateFinalFence();
        // The restore caller also retains its target/source/origin fence immediately
        // before atomic replacement. This check cannot create or consume admission.
        return true;
    }
}
