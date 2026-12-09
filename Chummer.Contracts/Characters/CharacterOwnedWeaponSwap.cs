namespace Chummer.Contracts.Characters;

// A relocation of two owned records, not a purchase or an equipment preset.
public sealed record CharacterOwnedWeaponSwapSelection(Guid VehicleId, Guid MountId,
    Guid MountedWeaponId, Guid InventoryWeaponId);
public sealed record CharacterOwnedWeaponSwapWeapon(Guid Id, string Name, string Category,
    string Fingerprint, string? Blocker);
public sealed record CharacterOwnedWeaponSwapMount(Guid VehicleId, Guid MountId, string DisplayName,
    string Fingerprint, int Capacity, IReadOnlyList<string> AllowedCategories,
    IReadOnlyList<string> AllowedWeapons, IReadOnlyList<CharacterOwnedWeaponSwapWeapon> Weapons, string? Blocker);
public sealed record CharacterOwnedWeaponSwapCatalog(IReadOnlyList<CharacterOwnedWeaponSwapMount> Mounts,
    IReadOnlyList<CharacterOwnedWeaponSwapWeapon> Inventory);
public sealed record CharacterOwnedWeaponSwapPlan(CharacterOwnedWeaponSwapSelection Selection,
    CharacterOwnedWeaponSwapMount Mount, CharacterOwnedWeaponSwapWeapon Mounted,
    CharacterOwnedWeaponSwapWeapon Inventory);
