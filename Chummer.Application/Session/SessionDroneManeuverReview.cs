using System.Threading;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;

namespace Chummer.Application.Session;

public sealed record SessionDroneManeuverSelection(CharacterDroneManeuverBasisSelection Basis,
    bool RunLocallyAlone, bool OutsideInitiative);

public sealed record SessionDroneManeuverReview(CharacterCareerGearEquipmentBinding Binding,
    SessionDroneManeuverSelection Selection, CharacterDroneManeuverBasisReview Basis,
    string OverlayId, string Cursor, string? Blocker)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SessionRccConfigurationState? RccConfiguration { get; init; }

    public bool CanRoll => Blocker is null && Basis.CanQuote
        && (Selection.Basis.ConsoleId is null || RccConfiguration is not null);
}

/// <summary>Reads actual owner-bound state; no caller-provided catalog or dice authority.</summary>
public interface ISessionDroneManeuverReader
{
    SessionDroneManeuverReview Review(OwnerContextStamp owner, CharacterCareerGearEquipmentBinding expected,
        SessionDroneManeuverSelection selection, SessionOverlaySnapshot snapshot, CancellationToken token);
}
