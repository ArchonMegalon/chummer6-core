using System.Reflection;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCareerSkillCatalogValidationTests
{
    private delegate bool ValidateChoice(ref CharacterCareerSkillSpecializationQuoteBatch batch,
        CharacterCareerSkillSpecializationInput? input);
    private static readonly Lazy<ValidateChoice> Validator = new(() => typeof(CharacterCareerSkillSpecializationQuoteBatch)
        .GetMethod("ValidateCatalogChoice", BindingFlags.Instance | BindingFlags.NonPublic)!
        .CreateDelegate<ValidateChoice>());
    private static readonly Guid Id = Guid.Parse("785e7b5d-b7a5-413f-9113-b833f098be97");
    private static readonly string Digest = new('a', 64);

    [TestMethod]
    public void Every_catalog_choice_matches_complete_quote_validity()
    {
        var batch = new CharacterCareerSkillSpecializationQuoteBatch();
        foreach (var input in Cases()) Compare(ref batch, input);
    }

    [TestMethod]
    public void Mutable_options_and_modifiers_are_rechecked_and_owned_options_are_detached()
    {
        var input = Input(CharacterCareerSkillKind.Active, 1, false);
        var options = input.AvailableOptions.ToArray();
        var modifiers = input.Modifiers.ToArray();
        input = input with { AvailableOptions = options, Modifiers = modifiers };
        var batch = new CharacterCareerSkillSpecializationQuoteBatch();
        Assert.IsTrue(Compare(ref batch, input));
        var ownedType = typeof(CharacterCareerSkillSpecializationRules).Assembly.GetType(
            "Chummer.Contracts.Characters.CharacterCareerSkillSpecializationOptions1642")!;
        var owned = (IReadOnlyList<CharacterCareerSkillSpecializationOption>)Activator.CreateInstance(
            ownedType, BindingFlags.Instance | BindingFlags.NonPublic, null, [options], null)!;
        options[0] = options[0] with { Name = "Changed choice" };
        Assert.IsFalse(Compare(ref batch, input));
        Assert.IsTrue(Compare(ref batch, input with { AvailableOptions = owned }));
        modifiers[0] = modifiers[0] with { ModifierIdentity = "malformed" };
        Assert.IsFalse(Compare(ref batch, input with { AvailableOptions = owned }));
    }

    // Shared with the bounded old/new runner: its complete quote payload digest
    // must match across assemblies, including blocked and malformed choices.
    public static IEnumerable<CharacterCareerSkillSpecializationInput?> Cases()
    {
        foreach (var kind in new[] { CharacterCareerSkillKind.Active, CharacterCareerSkillKind.Knowledge })
        foreach (bool amended in new[] { false, true })
        foreach (int rating in new[] { 0, 1, 2, 6, 1000 })
        {
            var input = Input(kind, rating, amended);
            yield return input;
            yield return input with { Enabled = false };
            yield return input with { KarmaUnlocked = false };
            yield return input with { IsNativeLanguage = true };
            yield return input with { IsExoticSkill = true };
            yield return input with { AllowUpgrade = false };
            yield return input with { SkillSpecializationsBlocked = true };
            yield return input with { SkillCategorySpecializationsBlocked = true };
            yield return input with { AvailableKarma = 999 };
            yield return input with { Selection = new("Custom choice", CharacterCareerSkillSpecializationOptionKind.Custom, null) };
            yield return input with { Modifiers = Enumerable.Range(0, 8).Select(i =>
                new CharacterCareerSkillSpecializationModifier(i.ToString("x64"),
                    CharacterCareerSkillSpecializationModifierKind.SkillCategorySpecializationKarmaCostMultiplier,
                    input.SkillCategory, 0, 9_999_999m)).ToArray() };
            yield return input with { Modifiers = [input.Modifiers[0] with { MinimumRating = rating + 1 }] };
            yield return input with { RawCharacterState = "<skill amended='yes'/>", RawSourceState = "amended source", RawRuleState = "amended rules" };
        }
        var valid = Input(CharacterCareerSkillKind.Active, 2, false);
        yield return null;
        yield return valid with { Created = false };
        yield return valid with { Identity = valid.Identity with { SkillId = Guid.Empty } };
        yield return valid with { Identity = valid.Identity with { SourceSkillId = null } };
        yield return valid with { Identity = valid.Identity with { Kind = (CharacterCareerSkillKind)999 } };
        yield return valid with { SkillName = " " };
        yield return valid with { DictionaryKey = "" };
        yield return valid with { SkillGroup = "", EnabledSkillGroupMemberCount = 1 };
        yield return valid with { TotalBaseRating = -1 };
        yield return valid with { TotalBaseRating = 1001 };
        yield return valid with { ExistingSpecializationCount = -1 };
        yield return valid with { AvailableKarma = -1 };
        yield return valid with { EnabledSkillGroupMemberCount = -1 };
        yield return valid with { Settings = valid.Settings with { KarmaActiveSpecialization = 101 } };
        yield return valid with { Settings = valid.Settings with { KarmaKnowledgeSpecialization = -1 } };
        yield return valid with { Modifiers = [valid.Modifiers[0], valid.Modifiers[0]] };
        yield return valid with { Modifiers = [valid.Modifiers[0] with { TargetSkillCategory = "other" }] };
        yield return valid with { Modifiers = [valid.Modifiers[0] with { Kind = (CharacterCareerSkillSpecializationModifierKind)999 }] };
        yield return valid with { AvailableOptions = [valid.AvailableOptions[0], valid.AvailableOptions[0]] };
        yield return valid with { AvailableOptions = [valid.AvailableOptions[0] with { Name = " " }] };
        yield return valid with { Selection = valid.Selection with { OptionIdentity = new('b', 64) } };
        yield return valid with { Selection = valid.Selection with { Name = "Unlisted" } };
        yield return valid with { Selection = valid.Selection with { Kind = CharacterCareerSkillSpecializationOptionKind.Custom } };
        yield return valid with { RawCharacterState = " " };
        yield return valid with { RawSourceState = "" };
        yield return valid with { RawRuleState = new('x', CharacterCareerSkillSpecializationRules.MaximumRuleTextLength + 1) };
    }

    private static CharacterCareerSkillSpecializationInput Input(CharacterCareerSkillKind kind, int rating, bool amended)
    {
        string category = kind == CharacterCareerSkillKind.Active ? "Combat Active" : "Academic";
        var option = new CharacterCareerSkillSpecializationOption(Digest, "Catalog choice",
            CharacterCareerSkillSpecializationOptionKind.SourceCatalog, "skills.xml#probe");
        return new(new(Id, Id, kind), true, true, false, true, true, false,
            "Catalog skill", category, "Catalog skill", "Group", rating, 0, 0, 0, false, false,
            new(amended ? 9 : 7, amended ? 5 : 7, amended),
            [new(Digest, CharacterCareerSkillSpecializationModifierKind.SkillCategorySpecializationKarmaCost,
                category, amended ? 2 : 0, amended ? -11m : 0m)], [option],
            new(option.Name, option.Kind, option.OptionIdentity), "<skill/>", "source", "settings");
    }

    private static bool Compare(ref CharacterCareerSkillSpecializationQuoteBatch batch,
        CharacterCareerSkillSpecializationInput? input)
    {
        bool expected = CharacterCareerSkillSpecializationRules.TryCreateQuote(input, out var quote)
            && CharacterCareerSkillSpecializationRules.IsCoherent(quote);
        Assert.AreEqual(expected, Validator.Value(ref batch, input));
        var after = new CharacterCareerSkillSpecializationQuoteBatch();
        Assert.AreEqual(CharacterCareerSkillSpecializationRules.TryCreateQuote(input, out var second),
            after.TryCreateQuote(input, out var third));
        Assert.AreEqual(second, third, "Catalog validation must not change complete quote payloads.");
        return expected;
    }
}
