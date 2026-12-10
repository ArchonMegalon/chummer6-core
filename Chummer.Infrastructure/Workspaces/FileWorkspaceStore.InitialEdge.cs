using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    // Only the unopened, candidate-created native runner uses this route. Bound
    // environments, imported runners and existing Play journals retain ordinary
    // admission. There is no ambient-source retry after a retained-source failure.
    internal CharacterInitialEdgeReview? ReadInitialEdge(IOwnerContextAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id, long revision, ICharacterSourceDataResolver sources,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsCurrentSaveOwner(owners, expected, lease) || TryGetPath(expected.Owner, id) is not { } path
            || !File.Exists(path) || !TrySecureExistingWorkspaceDirectory(expected.Owner, allowLegacyMigration: false)) return null;
        using var operation = AcquireWorkspaceOperation(expected.Owner, path, recoverStaleTempFiles: false);
        if (ReadPrivateRecord(path).RetainedRuleSources is not null) return null;
        var read = ReadWorkspaceUnderLease(expected.Owner, id, path, out _);
        if (!read.Success || read.Value is not { } saved || saved.ContentRevision != revision
            || saved.SavedRevision != revision || HasPendingGearEquipment(saved)) return null;
        NativeSessionPlayInitialization.ValidateNativeSavedRunner(saved);
        string before = CharacterCreationFinalizationDigest.Compute(ReadPrivateRecord(path));
        string? slot = ReadContinuationSlotUnderLease(path);
        if (_retainedCharacterQueries is null || sources is not Xml.FileSystemCharacterSourceDataResolver local) return null;
        var edge = local.ReadInitialEdgeSource(saved);
        if (edge is null) return null;
        token.ThrowIfCancellationRequested();
        return IsCurrentSaveOwner(owners, expected, lease)
            && ReadContinuationSlotUnderLease(path) == slot
            && CharacterCreationFinalizationDigest.Compute(ReadPrivateRecord(path)) == before
            ? new(expected, id, revision, edge) : null;
    }

}
