using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;

namespace Chummer.Application.Session;

internal static class SessionPlaySpiritFocus11098
{
    // The sheet has already selected one focus per skill/type and excluded competing Power
    // Focus dice. Join to the admitted raw skill basis, never restore a clamped sheet pool.
    internal static CharacterSheetDerivedSection Capture(CharacterSheetDerivedSection sheet,
        IReadOnlyList<SessionPlaySustainingSkillBasis>? skillBases)
    {
        if (sheet.SpiritFocusTests is not { } tests) return sheet;
        if (skillBases is null)
            return sheet with { SpiritFocusTests = tests.Select(test => test with { UnpenalizedDicePool = null }).ToArray() };
        return sheet with { SpiritFocusTests = tests.Select(test =>
        {
            var skills = sheet.Skills.Where(s => s.Name == test.Skill).ToArray();
            var raw = skills.Length == 1
                ? skillBases.Where(s => s.Id == skills[0].Guid).ToArray() : [];
            bool available = sheet.UnavailableReason is null && test.UnavailableReason is null
                && test.DicePool is not null && test.GearId != Guid.Empty
                && test.Skill is "Summoning" or "Binding"
                && CharacterSpiritFocusRules10937.IsSpiritType(test.SpiritType)
                && test.Force > 0 && test.AdditionalDice >= 0 && test.AdditionalDice <= test.Force
                && tests.Count(t => t.Skill == test.Skill && t.SpiritType == test.SpiritType) == 1
                && skills.Length == 1 && skills[0].Attribute == "MAG" && skills[0].EffectiveRating > 0
                && skills[0].DicePool is not null && skills[0].UnavailableReason is null
                && raw.Length == 1 && raw[0].CanRoll;
            return test with { UnpenalizedDicePool = available
                ? checked(raw[0].RawPool + test.AdditionalDice) : null };
        }).ToArray() };
    }

    internal static IReadOnlyList<CharacterSpiritFocusTest10937>? Project(
        IReadOnlyList<CharacterSpiritFocusTest10937>? tests, int wounds, int sustaining)
        => tests?.Select(test => test.UnpenalizedDicePool is { } raw
            && test.DicePool is not null && test.UnavailableReason is null
            ? test with { DicePool = Math.Max(0, checked(raw + wounds + sustaining)) } : test).ToArray();

    // Old receipts predate this captured basis. Retain their exact projection and digest;
    // merely resolving today's sheet cannot upgrade a historical origin or adoption event.
    internal static SessionPlayAuthority AtBoundary(SessionPlayAuthority boundary, SessionPlayAuthority value)
    {
        value = SessionPlayMelee.AtBoundary(boundary, value);
        value = SessionPlayRanged.AtBoundary(boundary, value);
        var before = boundary.Derived.SpiritFocusTests;
        if (before is null)
        {
            // Old sessions did not persist scoped focus rows. Only compare their old shape
            // against the same saved character version and source.
            if (value.Derived.SpiritFocusTests is null ||
                (boundary.Binding with { AuthorityDigest = "" }) != (value.Binding with { AuthorityDigest = "" }))
                return value;
            return value with { Derived = value.Derived with { SpiritFocusTests = null } };
        }
        return value with { Derived = value.Derived with { SpiritFocusTests = value.Derived.SpiritFocusTests?.Select(test => before.Any(old => old.GearId == test.GearId
                && old.Skill == test.Skill && old.SpiritType == test.SpiritType && old.UnpenalizedDicePool is null)
                ? test with { UnpenalizedDicePool = null } : test).ToArray() } };
    }

    internal static IReadOnlyList<CharacterSpiritFocusTest10937>? Adopt(
        CharacterSheetDerivedSection prior, CharacterSheetDerivedSection current)
        => prior.SpiritFocusTests?.Any(t => t.UnpenalizedDicePool is not null) == true
            || current.SpiritFocusTests?.Any(t => t.UnpenalizedDicePool is not null) == true
            // A newly bonded Banishing focus has a source-checked selection but no
            // numerical authority. Carry its explicit unavailable row into Play,
            // and remove it again on unbond; never turn it into a captured pool.
            || prior.SpiritFocusTests?.Any(IsUnavailableBanishing) == true
            || current.SpiritFocusTests?.Any(IsUnavailableBanishing) == true
            ? current.SpiritFocusTests : prior.SpiritFocusTests;

    private static bool IsUnavailableBanishing(CharacterSpiritFocusTest10937 test)
        => test.Skill == "Banishing" && test.UnavailableReason == CharacterSpiritFocusRules10937.BanishingEffectUnavailable
            && test.DicePool is null && test.UnpenalizedDicePool is null && test.AdditionalDice == 0;
}
