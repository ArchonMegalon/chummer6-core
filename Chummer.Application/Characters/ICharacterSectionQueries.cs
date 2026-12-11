using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public interface ICharacterCurrentConditionMonitorQueries
{
    CharacterConditionMonitorSection ParseCurrentConditionMonitor(
        Chummer.Application.Workspaces.WorkspaceStoredDocument observation);
}

public interface ICharacterSectionQueries
{
    CharacterOverviewProjection ParseOverview(CharacterDocument document)
        => new(
            Profile: Require<CharacterProfileSection>("profile", document),
            Progress: Require<CharacterProgressSection>("progress", document),
            Skills: Require<CharacterSkillsSection>("skills", document),
            Rules: Require<CharacterRulesSection>("rules", document),
            Build: Require<CharacterBuildSection>("build", document),
            Movement: Require<CharacterMovementSection>("movement", document),
            Awakening: Require<CharacterAwakeningSection>("awakening", document));

    object ParseSection(string sectionId, CharacterDocument document);

    object ParseSection(string sectionId, Chummer.Application.Workspaces.WorkspaceStoredDocument observation)
        => ParseSection(sectionId, new CharacterDocument(observation.Document.Content));

    private TSection Require<TSection>(string sectionId, CharacterDocument document)
        where TSection : class
        => ParseSection(sectionId, document) as TSection
            ?? throw new InvalidOperationException(
                $"Section '{sectionId}' did not return {typeof(TSection).Name}.");
}
