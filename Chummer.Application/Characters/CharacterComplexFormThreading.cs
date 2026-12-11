using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

/// <summary>The selected, amended standard stream source; no hardcoded resistance formula.</summary>
public interface ICharacterComplexFormThreadingSourceContext
{
    bool TryResolveDefaultThreadingStream(out string sourceXml, out string sourceDigest);
}

/// <summary>Read-only ordinary action setup. This is never a command or permission to apply Fading.</summary>
public sealed record CharacterComplexFormThreadingChoice(
    Guid OwnerId, Guid SourceId, string Name, string SourceDigest, string SourceBook, string SourcePage,
    int Resonance, int ThreadingPool, int FadingResistancePool, string FadingExpression);

public sealed record CharacterComplexFormThreadingCatalog(
    IReadOnlyList<CharacterComplexFormThreadingChoice> Choices, IReadOnlyList<string> Blockers)
{
    public bool IsApplicable { get; init; } = true;
}

public sealed record CharacterComplexFormThreadingSetup(
    CharacterComplexFormThreadingChoice Choice, int Level, int Pool, int Limit, int FadingValue,
    int FadingResistancePool, string FadingTrackRule);

public static class CharacterComplexFormThreadingRules
{
    // Reuses the existing ordinary TechnomancerForm action semantics (SR5 251–253).
    // No opposed result, random roll, condition transition or durable event is produced.
    public static bool TryPrepare(CharacterComplexFormThreadingChoice choice, int level, bool ordinaryConditions,
        out CharacterComplexFormThreadingSetup? setup)
    {
        setup = null;
        if (!ordinaryConditions || choice.Resonance is <= 0 or > 100 || level < 1 || level > 3 * choice.Resonance
            || choice.ThreadingPool is <= 0 or > 200 || choice.FadingResistancePool is < 0 or > 200
            || !CharacterCreationMatrixRoutineRules3470.TryFadingValue(choice.FadingExpression, level, out int fading))
            return false;
        setup = new(choice, level, choice.ThreadingPool, level, fading, choice.FadingResistancePool,
            level <= choice.Resonance ? "Stun under the ordinary Level limit."
                : "Physical only when actual limited threading hits exceed Resonance; otherwise Stun.");
        return true;
    }
}
