using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    public CharacterRunContactsReadResult ReadWizardRunContacts(IOwnerContextAccessor owners,
        OwnerContextStamp expectedOwner, IOwnerContextLease lease, CharacterWorkspaceId id, long revision,
        CancellationToken cancellationToken = default)
    {
        CharacterRunContactsReadResult Refused() => new(WorkspaceWizardOutcome.Rejected,
            Error: "Reopen the saved SR5 runner with its current owner and complete rules.");
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (!IsCurrentSaveOwner(owners, expectedOwner, lease) || TryGetPath(expectedOwner.Owner, id) is not { } path
                || !File.Exists(path) || !TrySecureExistingWorkspaceDirectory(expectedOwner.Owner, allowLegacyMigration: false))
                return Refused();
            using var operation = AcquireWorkspaceOperation(expectedOwner.Owner, path, recoverStaleTempFiles: false);
            var record = ReadPrivateRecord(path);
            // The retained contact projection is observed once, after its choices
            // have been read and before any data is returned to the caller.
            var read = ReadGearWorkspaceCoreUnderLease(expectedOwner.Owner, id, path, owners, lease, expectedOwner,
                deferFreeSpriteReadObservation: true, out _, out var environment,
                completeReadObservation: true, cancellationToken: cancellationToken,
                lendCurrentRecoveryCapture: true);
            using var current = environment;
            if (!read.Success || read.Value is not { } saved || saved.ContentRevision != revision
                || HasPendingGearEquipment(saved)) return Refused();
            var snapshot = CharacterRunContacts.Read(saved);
            if (current is null)
            {
                // Ordinary imported runners can enter After Run without preparing
                // contacts. Only an admitted, wholly unbound, empty-plan read may
                // take that route; missing/damaged retained rules never authorize it.
                if (record.RetainedRuleSources is not null || snapshot.Plan is not null
                    || CharacterCreationFinalizationDigest.Compute(record)
                        != CharacterCreationFinalizationDigest.Compute(ReadPrivateRecord(path))
                    || saved.LastUpdatedUtc != new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero))
                    return Refused();
                cancellationToken.ThrowIfCancellationRequested();
                return IsCurrentSaveOwner(owners, expectedOwner, lease)
                    ? new(WorkspaceWizardOutcome.Legacy, snapshot) : Refused();
            }
            current.ValidateCompleteReadObservation(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return IsCurrentSaveOwner(owners, expectedOwner, lease)
                ? new(WorkspaceWizardOutcome.Available, snapshot) : Refused();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException
            or ArgumentException or System.Xml.XmlException or OverflowException)
        { return Refused(); }
    }
}
