namespace Chummer.Contracts.Characters;

/// <summary>Read-only ordinary SR5 test selection from a current Core sheet or
/// replayed Play projection. Carries the existing source/effect facts unchanged;
/// it is not permission to fire, spend Edge, apply damage or mutate a character.</summary>
public sealed record CharacterSr5TableDiceProjection(
    CharacterSheetDerivedSection Sheet,
    CharacterSr5TableDicePool Perception,
    CharacterSr5TableDicePool WeaponAttack)
{
    /// <summary>Use CharacterSheetDerivedQuery.Parse(observation, currentResolver)
    /// for a saved workspace, or SessionPlayProjection.Derived for an active
    /// session. Never pass the uninjured SessionPlayAuthority.Derived baseline.
    /// The weapon ID is an explicit owned-instance selection, never a name match.
    /// The sheet already includes wounds, sustaining and admitted rule amendments.</summary>
    public static CharacterSr5TableDiceProjection Project(string rulesetId,
        CharacterSheetDerivedSection sheet, Guid? selectedWeaponId = null)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        string? blocked = rulesetId != "sr5"
            ? "This table dice projection supports SR5 only."
            : sheet.UnavailableReason;
        if (blocked is null && string.IsNullOrWhiteSpace(sheet.AuthorityDigest))
            blocked = "The current source-backed sheet is unavailable.";
        if (blocked is not null)
            return new(sheet, Unavailable("Perception", blocked), Unavailable("Weapon attack", blocked));

        var skills = sheet.Skills.Where(skill => skill.Name == "Perception").ToArray();
        CharacterSr5TableDicePool perception;
        if (skills.Length != 1)
            perception = Unavailable("Perception", "A unique current source-resolved Perception skill is required.");
        else
        {
            var skill = skills[0];
            perception = Pool("Perception", skill.DicePool, skill.UnavailableReason) with { Skill = skill };
        }

        CharacterSr5TableDicePool attack;
        if (selectedWeaponId is null || selectedWeaponId == Guid.Empty)
            attack = Unavailable("Weapon attack", "Select an equipped owned weapon instance.");
        else
        {
            var weapons = sheet.MeleeWeaponTests?.Where(weapon => weapon.WeaponId == selectedWeaponId).ToArray() ?? [];
            if (weapons.Length != 1)
                attack = Unavailable("Weapon attack",
                    "The selected weapon has no supported current equipped melee test. Ranged or contextual attacks require a separate Core action evaluator.");
            else
            {
                var weapon = weapons[0];
                attack = Pool(weapon.WeaponName, weapon.DicePool, weapon.UnavailableReason
                    ?? (weapon.UnpenalizedDicePool is null ? "The selected weapon lacks current attack-pool evidence." : null))
                    with { Weapon = weapon };
            }
        }
        return new(sheet, perception, attack);
    }

    private static CharacterSr5TableDicePool Pool(string label, int? dicePool, string? reason)
        => reason is not null ? Unavailable(label, reason)
            : dicePool is null or < 0 ? Unavailable(label, "The current source-resolved dice pool is unavailable.")
            : new(label, dicePool, dicePool == 0 ? "The current test has no dice to roll." : null);

    private static CharacterSr5TableDicePool Unavailable(string label, string reason) => new(label, null, reason);
}

/// <summary>DicePool is null for unknown/unsupported facts; an actual zero pool
/// is retained but cannot roll. Skill/Weapon and the parent Sheet explain the
/// result without inventing a numeric breakdown or applying penalties twice.</summary>
public sealed record CharacterSr5TableDicePool(string Label, int? DicePool, string? UnavailableReason)
{
    public bool CanRoll => UnavailableReason is null && DicePool is > 0;
    public CharacterSheetSkillValue? Skill { get; init; }
    public CharacterMeleeWeaponTest? Weapon { get; init; }
}
