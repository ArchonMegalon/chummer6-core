using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class WorkspaceCharacterCareerGearEquipmentService
{
    // The journal lock precedes the workspace lock, as in ordinary Play. Once a
    // session exists, only its reducer may spend Edge; never change its baseline.
    private static bool IsBeforeFirstSession(ISessionPlayReader journal)
        => journal.ReadOrigin() is null && journal.ReadOperations().Count == 0
            && journal.ReadConditionTransfers().Count == 0 && journal.ReadNaturalRecoveries().Count == 0
            && journal.ReadCalendarContinuations().Count == 0 && journal.ReadFocusContinuations7490().Count == 0;

    public CharacterInitialEdgeReview? ReadInitialEdge(OwnerContextStamp owner, CharacterWorkspaceId workspace,
        long revision, CancellationToken cancellationToken = default)
    {
        if (initialEdgeJournal is null || store is not FileWorkspaceStore files || !Acquire(owner, out var lease)) return null;
        using (lease)
        {
            try
            {
                return initialEdgeJournal.Execute(owner.Owner, workspace.Value, journal => IsBeforeFirstSession(journal)
                    ? files.ReadInitialEdge(owners, owner, lease!, workspace, revision, sources, cancellationToken) : null);
            }
            catch (Exception error) when (InitialEdgeFailure(error)) { return null; }
        }
    }

    private static bool InitialEdgeFailure(Exception error) => error is SessionPlayException or IOException or InvalidDataException or InvalidOperationException
        or UnauthorizedAccessException or ArgumentException or System.Xml.XmlException or OverflowException;
}
