using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed class XmlCharacterOverviewQueries : ICharacterOverviewQueries, ICharacterCurrentConditionMonitorQueries
{
    private readonly ICharacterSectionService _characterSectionService;

    public XmlCharacterOverviewQueries(ICharacterSectionService characterSectionService)
    {
        _characterSectionService = characterSectionService;
    }

    public CharacterOverviewProjection ParseOverview(CharacterDocument document)
    {
        if (_characterSectionService is ICharacterEditionSectionQueries queries)
            return queries.ParseOverview(document);

        CharacterEditionSectionQueryGuard.RequireUnboundProjection(document);
        return _characterSectionService.ParseOverview(document.Content);
    }

    public CharacterProfileSection ParseProfile(CharacterDocument document) => _characterSectionService.ParseProfile(document.Content);

    public CharacterProgressSection ParseProgress(CharacterDocument document) => _characterSectionService.ParseProgress(document.Content);

    public CharacterProgressSection ParseKarmaSummary(CharacterDocument document) => _characterSectionService.ParseKarmaSummary(document.Content);

    public CharacterRulesSection ParseRules(CharacterDocument document) => _characterSectionService.ParseRules(document.Content);

    public CharacterBuildSection ParseBuild(CharacterDocument document) => _characterSectionService.ParseBuild(document.Content);

    public CharacterMovementSection ParseMovement(CharacterDocument document) => _characterSectionService.ParseMovement(document.Content);

    public CharacterConditionMonitorSection ParseConditionMonitor(CharacterDocument document) => _characterSectionService.ParseConditionMonitor(document.Content);

    public CharacterConditionMonitorSection ParseCurrentConditionMonitor(Chummer.Application.Workspaces.WorkspaceStoredDocument observation)
        => (_characterSectionService as ICharacterCurrentConditionMonitorQueries)?.ParseCurrentConditionMonitor(observation)
            ?? throw new InvalidOperationException("Current condition sources are unavailable.");

    public CharacterAwakeningSection ParseAwakening(CharacterDocument document) => _characterSectionService.ParseAwakening(document.Content);

    public CharacterSpellDefenseSection ParseSpellDefense(CharacterDocument document)
    {
        if (_characterSectionService is ICharacterSpellDefenseQueries queries)
            return queries.ParseSpellDefense(document);

        CharacterEditionSectionQueryGuard.RequireUnboundProjection(document);
        return _characterSectionService.ParseSpellDefense(document.Content);
    }

    public CharacterSkillsSection ParseSkills(CharacterDocument document)
    {
        if (_characterSectionService is ICharacterEditionSectionQueries queries)
            return queries.ParseSkills(document);

        CharacterEditionSectionQueryGuard.RequireUnboundProjection(document);
        return _characterSectionService.ParseSkills(document.Content);
    }
}
