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
        CharacterSheetDerivedSection sheet, Guid? selectedWeaponId = null,
        CharacterSr5RangedAttackChoice? rangedChoice = null)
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
            var ranged = sheet.RangedWeaponTests?.Where(weapon => weapon.WeaponId == selectedWeaponId).ToArray() ?? [];
            if (weapons.Length == 0 && ranged.Length == 1)
                attack = RangedPool(sheet, ranged[0], rangedChoice);
            else if (weapons.Length != 1 || ranged.Length != 0)
                attack = Unavailable("Weapon attack",
                    "The selected owned weapon has no unique supported current equipped attack test.");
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

    private static CharacterSr5TableDicePool RangedPool(CharacterSheetDerivedSection sheet,
        CharacterRangedWeaponTest weapon, CharacterSr5RangedAttackChoice? choice)
    {
        var skills = sheet.Skills.Where(s => s.Guid == weapon.SkillId).ToArray();
        var skill = skills.Length == 1 ? skills[0] : null;
        CharacterSr5TableDicePool Result(int? pool, string? reason,
            CharacterRangedWeaponRangeBand? band = null, CharacterSheetSpecializationValue? specialization = null)
            => Pool(weapon.WeaponName, pool, reason) with { RangedWeapon = weapon,
                RangedChoice = choice, Skill = skill, RangeBand = band, Specialization = specialization };
        if (weapon.UnavailableReason is not null) return Result(null, weapon.UnavailableReason);
        if (weapon.UnpenalizedDicePool is null || weapon.Range is null
            || !Guid.TryParse(weapon.SkillSourceId, out var skillSourceId) || skillSourceId == Guid.Empty
            || !CharacterCreationFinalizationDigest.IsCanonical(weapon.SkillSourceDigest)
            || !CharacterCreationFinalizationDigest.IsCanonical(weapon.LoadoutAuthorityDigest)
            || skill is null || skill.Name != weapon.Skill || skill.Attribute != weapon.Attribute
            || skill.EffectiveRating is not > 0 || skill.DicePool is null || skill.UnavailableReason is not null)
            return Result(null, "The selected weapon lacks current governed skill and source evidence.");
        if (choice is null || choice.Specialization is null)
            return Result(null, "Choose fire mode, range, specialization (or none), and ordinary-shot conditions.");
        if (choice.FireMode is not ("SS" or "SA") || !weapon.FireModes.Contains(choice.FireMode, StringComparer.Ordinal)
            || !choice.NoPriorRecoil || !choice.NoAmmunitionTestModifiers || !choice.NoOtherSituationalModifiers)
            return Result(null, "Only one source-supported SS/SA shot without prior recoil, ammunition test modifiers or other situational modifiers is supported.");
        var bands = weapon.Range.Bands.Where(b => b.Name == choice.RangeBand).ToArray();
        if (bands.Length != 1 || bands[0].Modifier > 0)
            return Result(null, "Choose a supported source-resolved range band; out-of-range attacks are unavailable.");
        CharacterSheetSpecializationValue? spec = null;
        if (choice.Specialization.Length > 0)
        {
            var specs = skill.Specializations.Where(s => s.Name == choice.Specialization).ToArray();
            if (specs.Length != 1 || specs[0].Bonus < 0
                || !weapon.Specializations.Contains(choice.Specialization, StringComparer.Ordinal))
                return Result(null, "The chosen specialization is not uniquely learned and supported by this weapon's current source.");
            spec = specs[0];
        }
        try
        {
            // Apply all terms to the retained signed basis, then clamp once. Neither
            // the already-penalized skill pool nor a clamped specialization pool is a basis.
            int current = checked(weapon.UnpenalizedDicePool.Value + weapon.WoundModifier + weapon.SustainingModifier);
            if (Math.Max(0, current) != skill.DicePool)
                return Result(null, "The weapon and skill do not share the same current condition and sustaining projection.");
            return Result(Math.Max(0, checked(current + (spec?.Bonus ?? 0) + bands[0].Modifier)), null, bands[0], spec);
        }
        catch (OverflowException) { return Result(null, "The current attack modifiers exceed the supported numerical range."); }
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
    public CharacterRangedWeaponTest? RangedWeapon { get; init; }
    public CharacterSr5RangedAttackChoice? RangedChoice { get; init; }
    public CharacterRangedWeaponRangeBand? RangeBand { get; init; }
    public CharacterSheetSpecializationValue? Specialization { get; init; }
}
