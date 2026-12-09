using System.Text.Json.Serialization;

namespace Chummer.Contracts.Characters;

// Direct ownership assignment only. Running program limits and RCC sharing are separate operations.
public enum CharacterDroneAutosoftAction { Assign, ReturnToInventory, Replace }

public sealed record CharacterDroneAutosoftSelection(Guid VehicleId, Guid GearId)
{
    // Omit defaults so existing assignment commands and receipt digests keep their original bytes.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public CharacterDroneAutosoftAction Action { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ReplacedGearId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? WeaponId { get; init; }
}
public sealed record CharacterDroneAutosoftCopy(Guid Id, Guid SourceId, string Name, string Model,
    int Rating, string Fingerprint, string? Blocker)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Equipped { get; init; }
}
public sealed record CharacterDroneAutosoftWeapon(Guid Id, Guid SourceId, Guid MountId,
    string Name, string Fingerprint, string? Blocker);
public sealed record CharacterDroneAutosoftDrone(Guid Id, Guid SourceId, string Name, string Fingerprint,
    IReadOnlyList<CharacterDroneAutosoftCopy> Assigned, string? Blocker)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CharacterDroneAutosoftWeapon>? Weapons { get; init; }
}
public sealed record CharacterDroneAutosoftCatalog(IReadOnlyList<CharacterDroneAutosoftDrone> Drones,
    IReadOnlyList<CharacterDroneAutosoftCopy> Inventory)
{
    // Source facts and saved ownership only. Program slots are not sharing capacity.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CharacterRccAutosoftConsole>? Consoles { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CharacterRccConfigurationPolicy? RccConfigurationPolicy { get; init; }
    // Read-only catalog evidence, deliberately outside persisted equipment commands/plans.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Chummer.Contracts.Session.SessionDroneAttackSource>? Attacks { get; init; }
}
public sealed record CharacterDroneAutosoftPlan(CharacterDroneAutosoftSelection Selection,
    CharacterDroneAutosoftDrone Drone, CharacterDroneAutosoftCopy Copy);

public sealed record CharacterRccAutosoftConsole(Guid Id, Guid SourceId, string Name, string Fingerprint,
    int? DeviceRating, int? DataProcessing, int? ProgramSlots, bool Equipped,
    IReadOnlyList<CharacterDroneAutosoftCopy> Copies, string? Blocker)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ConfigurationBlocker { get; init; }
}

public sealed record CharacterRccAutosoftSelection(Guid ConsoleId, Guid DroneId, Guid ProgramId, Guid? WeaponId = null);

public sealed record CharacterRccAutosoftReview(CharacterCareerGearEquipmentBinding Binding,
    CharacterRccAutosoftSelection Selection, CharacterRccAutosoftConsole? Console,
    CharacterDroneAutosoftDrone? Drone, CharacterDroneAutosoftCopy? Copy,
    CharacterDroneAutosoftWeapon? Weapon, string? CompatibilityBlocker, string SharingBlocker);
