namespace Chummer.Contracts.Characters;

/// <summary>Current source/instance-bound ordinary firearm facts. No ammunition,
/// firing, damage, Edge or action-economy authority is granted by this read.</summary>
public sealed record CharacterRangedWeaponTest(
    Guid WeaponId, Guid SourceId, string WeaponName, string SourceDigest,
    string SkillId, string Skill, string Attribute, int? UnpenalizedDicePool,
    int WoundModifier, int SustainingModifier, IReadOnlyList<string> FireModes,
    IReadOnlyList<string> Specializations, CharacterRangedWeaponRange? Range,
    string? UnavailableReason)
{
    public string? SkillSourceId { get; init; }
    public string? SkillSourceDigest { get; init; }
    public string? LoadoutAuthorityDigest { get; init; }
}

/// <summary>Effective ranges.xml evidence, including selected custom inputs and
/// profile. Band choice is explicit; this read does not measure a target.</summary>
public sealed record CharacterRangedWeaponRange(string Name, string SourceDigest,
    string CatalogDigest, string CustomDataDigest, string ProfileDigest, string PolicyDigest,
    int MinimumMeters, IReadOnlyList<CharacterRangedWeaponRangeBand> Bands);

public sealed record CharacterRangedWeaponRangeBand(string Name, int MaximumMeters, int Modifier);

/// <summary>Explicit ordinary-shot context. Only one SS/SA round, no prior recoil,
/// no ammunition test modifiers (including range), and no other situational modifiers are supported.
/// Specialization is null for an unresolved choice, empty for explicitly none,
/// or the exact source-supported specialization name. RangeBand is short,
/// medium, long or extreme from the weapon's effective range evidence.</summary>
public sealed record CharacterSr5RangedAttackChoice(string FireMode, string RangeBand,
    string? Specialization, bool NoPriorRecoil, bool NoAmmunitionTestModifiers,
    bool NoOtherSituationalModifiers);
