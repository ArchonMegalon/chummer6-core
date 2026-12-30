using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

// Keeps workspace read authority intact across the legacy string-service adapters.
internal interface ICharacterEditionSectionQueries
{
    CharacterOverviewProjection ParseOverview(CharacterDocument document);
    CharacterSkillsSection ParseSkills(CharacterDocument document);
    CharacterQualitiesSection ParseQualities(CharacterDocument document);
    CharacterWeaponsSection ParseWeapons(CharacterDocument document);
    CharacterArmorsSection ParseArmors(CharacterDocument document);
}

internal static class CharacterEditionSectionQueryGuard
{
    internal static void RequireUnboundProjection(CharacterDocument document)
    {
        if (document.ProjectionRulesetId is not null)
            throw new InvalidOperationException("The edition-aware section projection is unavailable.");
    }
}
