using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    private WorkspaceStoreReadResult ReadWorkspaceWithSharedLease(
        OwnerScope owner, CharacterWorkspaceId id, string path)
    {
        try
        {
            using WorkspaceOperationLease operation = AcquireWorkspaceOperation(
                owner, path, recoverStaleTempFiles: false, sharedRead: true);
            return ReadWorkspaceUnderLease(owner, id, path, out _,
                reuseReadValidation: true, sharedRead: true);
        }
        catch (WorkspaceReadRequiresExclusiveLeaseException)
        {
            // Dispose the reader first. All owner, revision, source and semantic
            // checks run again against the current record under exclusive access.
        }

        using WorkspaceOperationLease exclusive = AcquireWorkspaceOperation(
            owner, path, recoverStaleTempFiles: false);
        return ReadWorkspaceUnderLease(owner, id, path, out _, reuseReadValidation: true);
    }

    private void RefuseSharedWindowsRuleUpdateRecovery(string path)
    {
        // Windows recovery can repair record/slot bytes and seal journal markers.
        // Conservatively retain exclusive recovery for every journal-bearing read,
        // including committed journals; absence is observed while writers are excluded.
        if (_retainedCharacterQueries is null || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return;
        string directory = Path.Combine(Path.GetDirectoryName(path)!, ".rule-update-branches",
            Path.GetFileNameWithoutExtension(path));
        ThrowIfLinkOrReparsePoint(directory, "Windows rule journal directory");
        if (Directory.Exists(directory))
            throw new WorkspaceReadRequiresExclusiveLeaseException();
    }

    private sealed class WorkspaceReadRequiresExclusiveLeaseException : Exception;
}
