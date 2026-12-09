namespace Chummer.Contracts.Characters;

/// <summary>Ordinary owned melee dice only. Defense, limits, damage and situational modifiers are separate.</summary>
public sealed record CharacterMeleeWeaponTest(Guid WeaponId, string WeaponName, string Skill,
    Guid? FocusId, int FocusDice, int? UnpenalizedDicePool, int? DicePool, string? UnavailableReason);
