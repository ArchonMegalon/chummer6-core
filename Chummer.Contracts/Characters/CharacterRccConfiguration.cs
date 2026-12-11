namespace Chummer.Contracts.Characters;

/// <summary>SR5 facts projected from the character's resolved rule environment, not client options.</summary>
public sealed record CharacterRccConfigurationPolicy(string PolicyId, string SettingsDigest,
    string AuthorityDigest, string Book, string Pages);

/// <summary>Whole saved parent, including owned nodes and the retained source environment.</summary>
public sealed record CharacterRccConfigurationParent(CharacterCareerGearEquipmentBinding Binding, string CatalogDigest);

public sealed record CharacterRccRunningAutosoft(Guid ProgramId, Guid? WeaponId = null);

/// <summary>A complete proposed playtime configuration. Empty local roster explicitly stops local programs.
/// This does not assert a live connection or change the saved character. Non-autosoft RCC programs are outside v1.</summary>
public sealed record CharacterRccConfigurationSelection(Guid ConsoleId, Guid DroneId,
    int Sharing, int NoiseReduction, IReadOnlyList<Guid> ConnectedDroneIds,
    IReadOnlyList<CharacterRccRunningAutosoft> RunningAutosofts, IReadOnlyList<Guid> LocalProgramIds);

public sealed record CharacterRccConfigurationRequest(CharacterRccConfigurationParent ExpectedParent,
    CharacterRccConfigurationSelection Selection);

public sealed record CharacterRccConfigurationIssue(string Code, string Message);
public sealed record CharacterRccConfigurationProgram(CharacterDroneAutosoftCopy Copy,
    CharacterDroneAutosoftWeapon? Weapon);

/// <summary>Presentable source-bound quotation only; never a shared attack authorization.</summary>
public sealed record CharacterRccConfigurationReview(CharacterRccConfigurationParent Parent,
    CharacterRccConfigurationSelection Selection, CharacterRccConfigurationPolicy? Policy,
    CharacterRccAutosoftConsole? Console, CharacterDroneAutosoftDrone? Drone,
    IReadOnlyList<CharacterRccConfigurationProgram> Programs,
    int? AllocationRemaining, int? SharingRemaining, int? ProgramSlotsRemaining, int? ConnectionSlotsRemaining,
    IReadOnlyList<CharacterRccConfigurationIssue> Conflicts, IReadOnlyList<CharacterRccConfigurationIssue> Requirements,
    string? QuoteDigest)
{
    public bool CanConfigure => Conflicts.Count == 0 && QuoteDigest is not null;
    public bool CanUseSharedPrograms { get; }
}
