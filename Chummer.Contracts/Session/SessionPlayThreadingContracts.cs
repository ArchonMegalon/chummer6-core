using Chummer.Contracts.Characters;

namespace Chummer.Contracts.Session;

/// <summary>Source-bound ordinary owned Resonance Spike; never client-issued authority.</summary>
public sealed record SessionPlayThreadingChoice(string CapabilityId, Guid FormId, Guid SourceId,
    string DisplayName, string SourceBook, string SourcePage, string SourceDigest, int Resonance,
    int ThreadingPool, int FadingResistancePool, string FadingExpression);
public sealed record SessionPlayThreadingAuthority(string Digest,
    IReadOnlyList<SessionPlayThreadingChoice> Choices, IReadOnlyList<string> Blockers);
public sealed record SessionPlayThreadingProjection(string AuthorityDigest,
    IReadOnlyList<SessionPlayThreadingChoice> Choices, IReadOnlyList<string> Blockers,
    IReadOnlyList<SessionPlayThreadingOutcome> History);
public sealed record SessionPlayThreadingOutcome(string EventId, Guid FormId, string DisplayName,
    int Level, int Resonance, int ThreadingPool, int ThreadingHits, int LimitedHits,
    int OppositionPool, int OppositionHits, int NetHits, int MatrixDamage,
    int FadingValue, int FadingResistancePool, int FadingResistanceHits, string FadingTrack,
    int FadingDamage, int ConditionBefore, int ConditionAfter);
public sealed record SessionPlayThreadingReview(SessionPatchRequest Request, string PayloadDigest,
    SessionPlayThreadingOutcome Outcome)
{
    public SessionPlayThreadingCondition? Condition { get; init; }
    public int RawThreadingPool { get; init; }
}
public sealed record SessionPlayThreadingCondition(int PhysicalDamage, int StunDamage,
    CharacterSheetConditionValues Rules);
