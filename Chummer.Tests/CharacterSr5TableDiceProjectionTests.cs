using System.Text.Json;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterSr5TableDiceProjectionTests
{
    public static readonly Guid WeaponId = Guid.Parse("7c66986e-453f-4fba-9e90-d5fd0d9467ec");

    // Synthetic projection fixture, not a claim that arbitrary XML or a weapon
    // name establishes source authority. Upstream Core already resolved these
    // pools, with -1 wound and -2 sustaining included exactly once.
    public static CharacterSheetDerivedSection CurrentSheet() => new(
        [new("INT", 5), new("AGI", 4)],
        [new("perception-instance", "Perception", "INT", 4, 6, null) { LearnedRating = 3 }],
        null, null, null, null, null, null, null)
    {
        AuthorityDigest = new string('a', 64),
        Condition = new(10, 10, 3, 0, 0, -1, 6, 6, 0),
        SustainedSpellPreparation = new([], [], 1, -2),
        MeleeWeaponTests = [new(WeaponId, "Source-resolved blade", "Blades", null, 0, 10, 7, null)],
        RuleModifiers = [new(WeaponId, CharacterSheetRuleModifierKind.SourceDefenseTestPenalty,
            "", -1) { SourceId = WeaponId, SourceDigest = new string('b', 64) }]
    };

    [TestMethod]
    public void Current_pools_and_why_facts_are_preserved_without_reapplying_modifiers()
    {
        var sheet = CurrentSheet();
        string before = JsonSerializer.Serialize(sheet);
        var result = CharacterSr5TableDiceProjection.Project("sr5", sheet, WeaponId);
        Assert.AreEqual(6, result.Perception.DicePool);
        Assert.AreEqual(7, result.WeaponAttack.DicePool);
        Assert.IsTrue(result.Perception.CanRoll && result.WeaponAttack.CanRoll);
        Assert.IsTrue(ReferenceEquals(sheet, result.Sheet));
        Assert.AreEqual(sheet.Skills[0], result.Perception.Skill);
        Assert.AreEqual(sheet.MeleeWeaponTests![0], result.WeaponAttack.Weapon);
        Assert.AreEqual(-1, result.Sheet.Condition!.WoundModifier);
        Assert.AreEqual(-2, result.Sheet.SustainedSpellPreparation!.DicePoolPenalty);
        Assert.AreEqual(sheet.RuleModifiers, result.Sheet.RuleModifiers);
        Assert.AreEqual(before, JsonSerializer.Serialize(sheet));
        var reopened = JsonSerializer.Deserialize<CharacterSheetDerivedSection>(before)!;
        Assert.AreEqual(JsonSerializer.Serialize(result), JsonSerializer.Serialize(
            CharacterSr5TableDiceProjection.Project("sr5", reopened, WeaponId)));
    }

    [TestMethod]
    public void Missing_ambiguous_conditional_and_zero_perception_are_distinct()
    {
        var sheet = CurrentSheet();
        foreach (var skills in new IReadOnlyList<CharacterSheetSkillValue>[]
        {
            [], [sheet.Skills[0], sheet.Skills[0]],
            [sheet.Skills[0] with { DicePool = null }],
            [sheet.Skills[0] with { DicePool = -1 }],
            [sheet.Skills[0] with { UnavailableReason = "Visual modifier requires action context." }]
        })
        {
            var result = CharacterSr5TableDiceProjection.Project("sr5", sheet with { Skills = skills }, WeaponId);
            Assert.IsFalse(result.Perception.CanRoll);
            Assert.IsTrue(result.Perception.DicePool is null && result.Perception.UnavailableReason is not null);
            Assert.IsTrue(result.WeaponAttack.CanRoll);
        }
        var zero = CharacterSr5TableDiceProjection.Project("sr5", sheet with
        { Skills = [sheet.Skills[0] with { DicePool = 0 }] }, WeaponId);
        Assert.AreEqual(0, zero.Perception.DicePool);
        Assert.IsFalse(zero.Perception.CanRoll);
        Assert.IsTrue(zero.Perception.UnavailableReason is not null);
    }

    [TestMethod]
    public void Weapon_selection_requires_current_supported_equipped_instance_evidence()
    {
        var sheet = CurrentSheet();
        foreach (Guid? selection in new Guid?[] { null, Guid.Empty, Guid.NewGuid() })
            BlockedWeapon(CharacterSr5TableDiceProjection.Project("sr5", sheet, selection));
        var weapon = sheet.MeleeWeaponTests![0];
        foreach (var weapons in new IReadOnlyList<CharacterMeleeWeaponTest>?[]
        {
            null, [], [weapon, weapon],
            [weapon with { UnavailableReason = "Only an equipped, direct owned blade or club is supported." }],
            [weapon with { UnpenalizedDicePool = null }],
            [weapon with { DicePool = null }]
        })
            BlockedWeapon(CharacterSr5TableDiceProjection.Project("sr5", sheet with { MeleeWeaponTests = weapons }, WeaponId));
        var renamed = CharacterSr5TableDiceProjection.Project("sr5", sheet with
        { MeleeWeaponTests = [weapon with { WeaponName = "Any name, including a firearm name" }] }, WeaponId);
        Assert.AreEqual(7, renamed.WeaponAttack.DicePool);
        var zero = CharacterSr5TableDiceProjection.Project("sr5", sheet with
        { MeleeWeaponTests = [weapon with { DicePool = 0 }] }, WeaponId);
        Assert.AreEqual(0, zero.WeaponAttack.DicePool);
        Assert.IsFalse(zero.WeaponAttack.CanRoll);
    }

    [TestMethod]
    public void Edition_and_source_failures_do_not_authorize_rolls()
    {
        foreach (string edition in new[] { "sr6", "sr4", "", "SR5" })
            BothBlocked(CharacterSr5TableDiceProjection.Project(edition, CurrentSheet(), WeaponId));
        BothBlocked(CharacterSr5TableDiceProjection.Project("sr5", CurrentSheet() with { AuthorityDigest = null }, WeaponId));
        BothBlocked(CharacterSr5TableDiceProjection.Project("sr5", CurrentSheet() with
            { UnavailableReason = "Selected amendment source is unavailable." }, WeaponId));
        BothBlocked(CharacterSr5TableDiceProjection.Project("sr5", CharacterSheetDerivedSection.Unavailable("Source unavailable."), WeaponId));
    }

    [TestMethod]
    public void Live_melee_replay_recovers_from_zero_using_the_original_signed_pool()
    {
        var sheet = CurrentSheet();
        var original = sheet.MeleeWeaponTests![0] with { UnpenalizedDicePool = 3 };
        var wounded = SessionPlayMelee.Project([original], wounds: -4, sustaining: -2);
        var blocked = CharacterSr5TableDiceProjection.Project("sr5", sheet with
            { MeleeWeaponTests = wounded }, WeaponId);
        Assert.AreEqual(0, blocked.WeaponAttack.DicePool);
        Assert.IsFalse(blocked.WeaponAttack.CanRoll);
        var recovered = SessionPlayMelee.Project(wounded, wounds: 0, sustaining: -2);
        var current = CharacterSr5TableDiceProjection.Project("sr5", sheet with
            { MeleeWeaponTests = recovered }, WeaponId);
        Assert.AreEqual(1, current.WeaponAttack.DicePool);
        Assert.IsTrue(current.WeaponAttack.CanRoll);
        Assert.AreEqual(3, current.WeaponAttack.Weapon!.UnpenalizedDicePool);
    }

    private static void BlockedWeapon(CharacterSr5TableDiceProjection result)
    {
        Assert.IsFalse(result.WeaponAttack.CanRoll);
        Assert.IsTrue(result.WeaponAttack.DicePool is null && result.WeaponAttack.UnavailableReason is not null);
        Assert.IsTrue(result.Perception.CanRoll);
    }

    private static void BothBlocked(CharacterSr5TableDiceProjection result)
    {
        Assert.IsFalse(result.Perception.CanRoll || result.WeaponAttack.CanRoll);
        Assert.IsTrue(result.Perception.DicePool is null && result.WeaponAttack.DicePool is null);
        Assert.IsTrue(result.Perception.UnavailableReason is not null && result.WeaponAttack.UnavailableReason is not null);
    }
}
