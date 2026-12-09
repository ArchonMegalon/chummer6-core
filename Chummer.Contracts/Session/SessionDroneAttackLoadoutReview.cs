using Chummer.Contracts.Characters;

namespace Chummer.Contracts.Session;

public sealed record SessionDroneAttackSelection(Guid DroneId, Guid WeaponId, Guid ProgramId)
{
    // An explicit, per-test declaration. Equipped never implies running.
    public bool RunLocallyAlone { get; init; }
    public string? Range { get; init; }
    // Inspection only until Core supplies RCC sharing/running authority.
    public Guid? ConsoleId { get; init; }
}

public sealed record SessionDroneAttackRange(string Name, int Minimum, int Maximum, int Modifier);
public enum SessionDroneEquipmentState { Unverified, Representable }
public enum SessionDroneAttackPreviewState { Unavailable, Available }
public enum SessionDroneAttackReadiness { Unavailable, EmptyMagazine, UnsupportedFiringMode, Ready }

public sealed record SessionDroneAttackSource(Guid DroneId, Guid WeaponId, int? Pilot, int? Accuracy,
    IReadOnlyList<SessionDroneAttackRange> Ranges, string? Blocker)
{
    // Independent facts, with closed defaults for old or incomplete captures.
    // Blocker is display text and never authorizes a sheet, preview or roll.
    public SessionDroneEquipmentState EquipmentState { get; init; }
    public SessionDroneAttackPreviewState PreviewState { get; init; }
    public SessionDroneAttackReadiness Readiness { get; init; }
    public bool CanPreview => EquipmentState == SessionDroneEquipmentState.Representable
        && PreviewState == SessionDroneAttackPreviewState.Available && Pilot is > 0 and <= 6 && Accuracy is > 0 and <= 100;
    public bool AttackReady => CanPreview && Readiness == SessionDroneAttackReadiness.Ready && Blocker is null;
}

public sealed record SessionDroneAttackLoadoutReview(
    CharacterCareerGearEquipmentBinding Binding, SessionDroneAttackSelection Selection,
    CharacterDroneAutosoftDrone? Drone, CharacterDroneAutosoftWeapon? Weapon,
    CharacterDroneAutosoftCopy? Program, string? LoadoutBlocker)
{
    public bool LoadoutMatches => LoadoutBlocker is null;
    public SessionDroneAttackSource? Source { get; init; }
    public int? DicePool { get; init; }
    public string? AttackBlocker { get; init; }
    public CharacterRccAutosoftReview? RccInspection { get; init; }
    public bool CanRoll => LoadoutMatches && AttackBlocker is null && DicePool is > 0 and <= 100
        && Source?.AttackReady == true && Selection.RunLocallyAlone && Selection.ConsoleId is null;
}
