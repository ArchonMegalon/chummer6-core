using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;

namespace Chummer.Infrastructure.Workspaces;

/// <summary>Public owner-bound Core entry point. Lock order is owner lease, play journal, saved workspace.</summary>
public sealed class WorkspaceSessionRccConfigurationService(IWorkspaceStore workspaces, ICharacterSourceDataResolver sources,
    IOwnerContextAccessor owners, DurableSessionPlayService play, ISessionPlayAuthorityResolver authority) : ISessionRccConfigurationService
{
    private SessionApiResult<T> WithLease<T>(OwnerContextStamp expected,
        Func<DurableSessionPlayService, ISessionRccConfigurationSource, SessionApiResult<T>> action)
    {
        if (!expected.IsValid || owners is not IOwnerContextLeaseAccessor accessor
            || !accessor.TryAcquire(expected, out var lease) || lease is null)
            return SessionApiResult<T>.Failed(SessionPlayFailures.Conflict("session-owner-lease-changed"));
        using (lease)
        {
            if (lease.Stamp != expected || accessor.Capture() != expected)
                return SessionApiResult<T>.Failed(SessionPlayFailures.Conflict("session-owner-lease-changed"));
            if (workspaces is not FileWorkspaceStore files || authority is not WorkspaceSessionPlayAuthorityResolver resolver)
                return SessionApiResult<T>.Failed(SessionPlayFailures.Unavailable("rcc-current-source-store-unavailable"));
            return action(play.WithOwnerLease(accessor, expected, lease), new Source(files, sources, resolver, accessor, expected, lease));
        }
    }

    public SessionApiResult<SessionPlayOperationResult> Apply(OwnerContextStamp owner, string characterId, SessionRccConfigurationCommand command)
        => WithLease(owner, (session, source) => session.ApplyRccConfiguration(owner.Owner, characterId, command, source));
    public SessionApiResult<SessionDashboardProjection> Read(OwnerContextStamp owner, string characterId)
        => WithLease(owner, (session, _) => session.GetCharacterProjection(owner.Owner, characterId));
    public SessionApiResult<SessionPlayOperationResult> Recover(OwnerContextStamp owner, string characterId, string operationId)
        => WithLease(owner, (session, source) => session.RecoverRccConfiguration(owner.Owner, characterId, operationId, source));

    private sealed class Source(FileWorkspaceStore files, ICharacterSourceDataResolver sources,
        WorkspaceSessionPlayAuthorityResolver authority, IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease) : ISessionRccConfigurationSource
    {
        public T WithCurrent<T>(OwnerScope owner, string characterId,
            Func<SessionPlayAuthority, CharacterCareerGearEquipmentCatalog, Action, T> apply)
        {
            if (owner != expected.Owner) throw new SessionPlayException(SessionPlayFailures.Conflict("session-owner-lease-changed"));
            return files.WithSessionRccConfiguration(owners, expected, lease, new(characterId), sources, authority, apply);
        }
    }
}
