namespace Chummer.Contracts.Characters;

public enum CharacterDroneManeuverTerrain { Open, Light, Restricted, Tight }
public enum CharacterDroneManeuverControl { Autonomous, Manual, Remote, JumpedIn }
public enum CharacterDroneManeuverLimit { Handling, Speed }

/// <summary>Scene choices for a read-only, ordinary Vehicle Test basis. No command or roll.</summary>
public sealed record CharacterDroneManeuverBasisSelection(
    Guid DroneId, Guid ProgramId, Guid? ConsoleId,
    CharacterDroneManeuverControl Control, CharacterDroneManeuverLimit Limit,
    int BaseThreshold, CharacterDroneManeuverTerrain Terrain,
    bool PilotAware, bool UncontestedControl, bool RoutineCommand, bool ClearConditions);

/// <summary>Conditional source arithmetic, never proof of current play state or permission to roll.</summary>
public sealed record CharacterDroneManeuverBasisReview(
    CharacterDroneManeuverBasisSelection Selection, string PolicyId,
    string CharacterDigest, string? SettingsDigest, string? AuthorityDigest,
    string? DroneFingerprint, string? ProgramFingerprint, string? ChassisSourceDigest,
    int? Pilot, int? Maneuvering, int? DicePool, int? Handling, int? Threshold,
    string? Blocker, string? QuoteDigest)
{
    public bool CanQuote => Blocker is null && QuoteDigest is not null;
    public bool CanRoll { get; }
    public bool CanUseSharedPrograms { get; }
    public string Book { get; } = "SR5";
    public string Pages { get; } = "199,201,265,267,269-270";
}
