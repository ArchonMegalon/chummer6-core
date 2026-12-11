using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;

namespace Chummer.Application.Session;

internal static class SessionPlayMelee
{
    internal static IReadOnlyList<CharacterMeleeWeaponTest>? Project(
        IReadOnlyList<CharacterMeleeWeaponTest>? tests, int wounds, int sustaining)
        => tests?.Select(t => t.UnavailableReason is null && t.UnpenalizedDicePool is { } raw
            ? t with { DicePool = Math.Max(0, checked(raw + wounds + sustaining)) } : t).ToArray();

    // Old journals did not capture melee authority. Preserve their replay shape.
    internal static SessionPlayAuthority AtBoundary(SessionPlayAuthority boundary, SessionPlayAuthority value)
        => boundary.Derived.MeleeWeaponTests is null
            ? value with { Derived = value.Derived with { MeleeWeaponTests = null } } : value;
}
