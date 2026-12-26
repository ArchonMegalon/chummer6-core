using System.Text.Json;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Tx = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    // Like the recovery capability hooks, the canonical root supplies the
    // implementation. Source shims do not opt into canonical cleanup implicitly.
    static partial void GuardPendingRecoveryTempCleanup(string path);

    private static void RequirePendingRecoveryTempCleanup(string path)
    {
        // Sidecar writers share the runner lease. Recover the runner name, never
        // mistake an archive or slot marker for the runner's committed record.
        string name = Path.GetFileName(path);
        int end = name.IndexOf(".json", StringComparison.Ordinal);
        if (end <= 0 || name[..end].Any(c => !char.IsLetterOrDigit(c) && c is not '-' and not '_')) return;
        string runner = Path.Combine(Path.GetDirectoryName(path)!, name[..(end + 5)]);
        try
        {
            // Read only: no journal acquisition under a workspace lease and no
            // migration, acknowledgement, replay or attempted repair of evidence.
            var original = ReadTempCleanupRecord(runner);
            if (original is not null && !TryMaterializeRecord(original, out _, out _, out _, out _))
                throw new IOException("recovery_cleanup_record_unavailable");
            var ledger = original?.AuxiliaryState?.Sr5NaturalRecovery;
            if (Tx.Activities(ledger).Any(activity => !Tx.Terminal(activity))
                || HasUnresolvedRecoveryMutationPlan(runner, original)
                || HasPendingRecoveryTempRecord(runner, ledger))
                throw new IOException("recovery_workspace_publication_unresolved");
        }
        catch (Exception error) when (error is JsonException or SessionPlayException
            or InvalidOperationException or ArgumentException or NullReferenceException or OverflowException)
        {
            throw new IOException("recovery_cleanup_proof_unavailable", error);
        }
    }

    private static bool HasPendingRecoveryTempRecord(string runner, Sr5RecoveryLedger? committed)
    {
        try
        {
            // An unretained Reserve has neither a committed activity nor a plan.
            // Its actual flushed record must still survive. Also retain a changed
            // recovery ledger after a terminal publication. An identical terminal
            // ledger alone does not turn an ordinary abandoned edit into recovery.
            // Defer serialization until a temporary contains recovery evidence.
            string? before = null;
            foreach (string temporary in Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(runner)!,
                         Path.GetFileName(runner) + TempFileMarker + "*"))
            {
                PersistedWorkspaceRecord? candidate;
                try { candidate = ReadTempCleanupRecord(temporary, requireRecord: false); }
                catch (JsonException) { continue; } // Ordinary stale, non-record files remain cleanable.
                var recovery = candidate?.AuxiliaryState?.Sr5NaturalRecovery;
                if (recovery?.Operations.Count > 0)
                {
                    before ??= JsonSerializer.Serialize(committed);
                    if (JsonSerializer.Serialize(recovery) != before) return true;
                }
            }
            return false;
        }
        catch (Exception error) when (error is JsonException or SessionPlayException
            or InvalidOperationException or ArgumentException or NullReferenceException or OverflowException)
        {
            throw new IOException("recovery_temporary_proof_unavailable", error);
        }
    }

    private static PersistedWorkspaceRecord? ReadTempCleanupRecord(string path, bool requireRecord = true)
    {
        ThrowIfLinkOrReparsePoint(path, "Recovery cleanup record");
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaximumRetainedWorkspaceRecordBytes)
                throw new IOException("recovery_cleanup_record_capacity");
            var record = JsonSerializer.Deserialize(stream, WorkspaceRecordJsonContext.Default.PersistedWorkspaceRecord);
            if (record is null && requireRecord) throw new IOException("recovery_cleanup_record_unavailable");
            return record;
        }
        catch (FileNotFoundException) { return null; }
    }
}
