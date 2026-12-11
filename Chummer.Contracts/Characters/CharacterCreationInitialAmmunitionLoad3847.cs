namespace Chummer.Contracts.Characters;

/// <summary>A finalization instruction to review an initial ordinary-round load, not to fire,
/// purchase ammunition, replace a loaded type, or change equipment. Null instance IDs
/// select exactly one final top-level owner of that source; ambiguity refuses.
/// Source digests are expectations, never authority. Live source and round custody
/// are reconstructed by the existing finalization execution before any allocation.</summary>
public sealed record CharacterCreationInitialAmmunitionLoad3847(
    Guid WeaponSourceId, string WeaponSourceDigest,
    Guid AmmunitionSourceId, string AmmunitionSourceDigest,
    Guid? WeaponId = null, Guid? AmmunitionId = null)
{
    /// <summary>Null retains the historical one-round instruction. Zero explicitly
    /// keeps an empty weapon unloaded; it never unloads a retained clip. Positive
    /// values are checked against live feed capacity and shared round custody.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? Rounds { get; init; }
}
