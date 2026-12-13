using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;

namespace Chummer.Application.Session;

internal static class SessionPlayRanged
{
    internal static IReadOnlyList<CharacterRangedWeaponTest>? Project(
        IReadOnlyList<CharacterRangedWeaponTest>? tests, int wounds, int sustaining)
        => tests?.Select(t => t.UnavailableReason is null && t.UnpenalizedDicePool is not null
            ? t with { WoundModifier = wounds, SustainingModifier = sustaining } : t).ToArray();

    // Resolving today's source must not silently add an attack capability to old journals.
    internal static SessionPlayAuthority AtBoundary(SessionPlayAuthority boundary, SessionPlayAuthority value)
        => boundary.Derived.RangedWeaponTests is null
            ? value with { Derived = value.Derived with { RangedWeaponTests = null } } : value;
}
