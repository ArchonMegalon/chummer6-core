using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Session;
using Tx = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    private void ValidateNaturalRecoveryMutation(string path, PersistedWorkspaceRecord? original,
        PersistedWorkspaceRecord proposed)
    {
        if (NaturalRecoveryAdmissionFor(path) is { } recovery)
        {
            recovery.ValidateRecord(proposed);
            return;
        }

        if (!HasPendingNaturalRecoveryMutation(path, original, out bool pendingPlan)) return;

        // All editors pass here under the workspace lease. A same-document,
        // same-revision capture can still replace custody and local incarnation.
        // Recovery plans bind the complete persisted record, so compare that
        // record rather than materializing documents that discard those fields.
        // Ordinary edits without recovery never need this serialization work.
        // Generic checkpoints omit authenticated history; the writer inherits
        // it from the original after this gate. A supplied history must match.
        if (original is not null)
        {
            // Legacy active ledgers can predate publication plans. Allow a
            // checkpoint to mark the existing revision saved only when no
            // unresolved proof binds the exact SavedRevision on disk.
            var checkpoint = !pendingPlan && proposed.SavedRevision == original.ContentRevision
                ? original with { SavedRevision = original.ContentRevision }
                : original;
            if (CharacterCareerGearEquipmentTransaction.Same(checkpoint,
                    proposed with { AuthenticatedHistory = proposed.AuthenticatedHistory ?? original.AuthenticatedHistory }))
                return;
        }

        // Exact publication bytes/time and the existing authority/final fences
        // remain the writer's responsibility even for an unchanged checkpoint.
        throw new IOException("Finish or cancel natural recovery before editing this runner; recover an unresolved roll first.");
    }

    // A Reserve plan precedes the runner write. Conversely, Complete/Cancel
    // can leave a terminal ledger with an unacknowledged exact postimage.
    // Check both before an edit publishes a new retained rules capture.
    private bool HasPendingNaturalRecoveryMutation(string path, PersistedWorkspaceRecord? original)
        => HasPendingNaturalRecoveryMutation(path, original, out _);

    private bool HasPendingNaturalRecoveryMutation(string path, PersistedWorkspaceRecord? original,
        out bool pendingPlan)
    {
        EnsurePathContained(_stateDirectory, path + RecoveryContinuationSuffix5472, "Recovery mutation proof");
        // A standalone Reserve may have only a flushed runner temporary. Bind
        // it like a plan so even a checkpoint cannot change its exact preimage.
        pendingPlan = HasUnresolvedRecoveryMutationPlan(path, original)
            || HasPendingRecoveryTempRecord(path, original?.AuxiliaryState?.Sr5NaturalRecovery);
        return pendingPlan
            || Tx.Activities(original?.AuxiliaryState?.Sr5NaturalRecovery)
                .Any(activity => !Tx.Terminal(activity));
    }

    private static bool HasStagedRecoveryPlan(string archivePath)
    {
        ThrowIfLinkOrReparsePoint(archivePath, "Recovery mutation proof");
        // A crash may leave only a staged plan/acknowledgement. Inspect names
        // without consuming or cleaning evidence, including directory entries.
        return Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(archivePath)!,
            Path.GetFileName(archivePath) + TempFileMarker + "*").Any();
    }

    private static void RequireNoStagedRecoveryPlan(string archivePath)
    {
        if (HasStagedRecoveryPlan(archivePath))
            throw new IOException("recovery_workspace_publication_unresolved");
    }

    private static bool HasUnresolvedRecoveryMutationPlan(string path, PersistedWorkspaceRecord? original,
        RecoveryContinuationArchive5472? observed = null)
    {
        string archivePath = path + RecoveryContinuationSuffix5472;
        RequireNoStagedRecoveryPlan(archivePath);
        try
        {
            if ((File.GetAttributes(archivePath) & FileAttributes.Directory) != 0)
                throw new IOException("recovery_original_corrupt");
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }

        try
        {
            var archive = observed ?? ReadRecoveryContinuationFile5472(archivePath);
            var acknowledged = new HashSet<string>(StringComparer.Ordinal);
            foreach (var plan in archive.Entries.Where(x => x.JournalAcknowledged))
            {
                var operation = plan.Receipt.Operation;
                var live = original?.AuxiliaryState?.Sr5NaturalRecovery?.Operations.SingleOrDefault(x =>
                    x.Command.Request.OperationId == operation.Command.Request.OperationId);
                // A verified local capture may change incarnation while preserving
                // the entire terminal ledger. Never use an unrelated terminal row.
                if (!Tx.Terminal(operation.Activity) || live?.Digest != operation.Digest
                    || (plan.Receipt.Intent.Review.Canonical.IncarnationId == original?.LocalHistory?.IncarnationId
                        && plan.Receipt.Intent.Review.Canonical.SlotGeneration != ReadContinuationSlotUnderLease(path)))
                    throw new IOException("recovery_acknowledgement_unproven");
                acknowledged.Add(RecoveryMutationActivity(plan));
            }
            foreach (var plan in archive.Entries)
            {
                if (plan.NoEffect is not null)
                {
                    if (original?.AuxiliaryState?.Sr5NaturalRecovery?.Operations.Any(x =>
                        x.Command.Request.OperationId == plan.Receipt.Operation.Command.Request.OperationId) == true)
                        throw new IOException("recovery_no_effect_divergence");
                    continue;
                }
                // Only terminal acknowledgements are copied to the archive.
                // Earlier Reserve/Start/Roll rows intentionally remain unmarked.
                // Bind their retirement to the same owner, slot and reservation;
                // a completed older activity cannot release a newer pending plan.
                if (Tx.Terminal(plan.Receipt.Operation.Activity) && !plan.JournalAcknowledged
                    || !acknowledged.Contains(RecoveryMutationActivity(plan))) return true;
            }
            return false;
        }
        catch (Exception error) when (error is JsonException or SessionPlayException
            or InvalidOperationException or ArgumentException or NullReferenceException)
        {
            throw new IOException("recovery_mutation_proof_unavailable", error);
        }
    }

    private static string RecoveryMutationActivity(RecoveryContinuationOriginal5472 plan)
    {
        var receipt = plan.Receipt;
        var canonical = receipt.Intent.Review.Canonical;
        var activity = receipt.Operation.Activity;
        // No journal read under the workspace lease: the established order is
        // journal -> workspace. These markers are published only after journal
        // readback. A missing journal never implies acknowledgement or no-effect.
        return SessionPlayEncoding.Digest(new { receipt.Intent.Review.OwnerId,
            receipt.Operation.Command.Request.WorkspaceId, canonical.IncarnationId, canonical.SlotGeneration,
            activity.Quote.ActivityId, activity.Quote.QuoteDigest, activity.Reservation });
    }
}
