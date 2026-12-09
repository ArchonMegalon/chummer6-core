using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;

namespace Chummer.Application.Session;

public interface ISessionRccConfigurationService
{
    SessionApiResult<SessionPlayOperationResult> Apply(OwnerContextStamp owner, string characterId, SessionRccConfigurationCommand command);
    SessionApiResult<SessionDashboardProjection> Read(OwnerContextStamp owner, string characterId);
    SessionApiResult<SessionPlayOperationResult> Recover(OwnerContextStamp owner, string characterId, string operationId);
}

/// <summary>Runs synchronously under the saved workspace lease, inside the existing play journal lock.
/// validate must check retained sources and owner immediately before the durable result is written.</summary>
public interface ISessionRccConfigurationSource
{
    T WithCurrent<T>(OwnerScope owner, string characterId,
        Func<SessionPlayAuthority, CharacterCareerGearEquipmentCatalog, Action, T> apply);
}
