using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

/// <summary>Exact source-backed comparisons for already confirmed quality drafts.</summary>
internal static class CharacterCreationQualityAuthorityCompatibility
{
    internal static bool TryResolve(CharacterCreationPrerequisiteDraft prerequisite,
        CharacterCreationQualitiesDraft pending, ICharacterSourceDataContext context,
        out CharacterCreationQualitiesAuthority authority)
    {
        authority = CharacterCreationQualitiesAuthority.Unavailable;
        if (context.TryResolveCreationQualitiesAuthority(out var legacy)
            && Matches(legacy, out authority)) return true;
        return context.TryResolveCreationQualitiesPre1008Authority(prerequisite, out var historical)
            && Matches(historical, out authority);

        bool Matches(CharacterCreationQualitiesAuthority candidate,
            out CharacterCreationQualitiesAuthority matched)
        {
            matched = CharacterCreationQualitiesAuthority.Unavailable;
            if (!candidate.IsAuthoritative || candidate.Blockers.Count != 0
                || !CharacterCreationTalentQualityGrants.TryBind(prerequisite, context, candidate, out candidate)
                || !CharacterCreationQualitiesRules.DigestsEqual(candidate.AuthorityDigest, pending.AuthorityDigest))
                return false;
            matched = candidate;
            return true;
        }
    }
}
