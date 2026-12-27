using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed class XmlCharacterStatsQueries : ICharacterStatsQueries, ICharacterSheetDerivedQueries
{
    private readonly ICharacterSectionService _characterSectionService;

    public XmlCharacterStatsQueries(ICharacterSectionService characterSectionService)
    {
        _characterSectionService = characterSectionService;
    }

    public CharacterSheetDerivedSection ParseSheetDerived(Chummer.Application.Workspaces.WorkspaceStoredDocument observation) =>
        (_characterSectionService as ICharacterSheetDerivedQueries)?.ParseSheetDerived(observation)
        ?? CharacterSheetDerivedSection.Unavailable("The workspace-bound sheet read authority is unavailable.");

    public CharacterAttributesSection ParseAttributes(CharacterDocument document)
    {
        if (_characterSectionService is ICharacterStatsQueries queries)
            return queries.ParseAttributes(document);

        RequireUnboundProjection(document);
        return _characterSectionService.ParseAttributes(document.Content);
    }

    public CharacterAttributeDetailsSection ParseAttributeDetails(CharacterDocument document)
    {
        if (_characterSectionService is ICharacterStatsQueries queries)
            return queries.ParseAttributeDetails(document);

        RequireUnboundProjection(document);
        return _characterSectionService.ParseAttributeDetails(document.Content);
    }

    private static void RequireUnboundProjection(CharacterDocument document)
    {
        if (document.ProjectionRulesetId is not null)
            throw new InvalidOperationException("The edition-aware attribute projection is unavailable.");
    }

    public CharacterLimitModifiersSection ParseLimitModifiers(CharacterDocument document) => _characterSectionService.ParseLimitModifiers(document.Content);

    public CharacterSheetDerivedSection ParseSheetDerived(CharacterDocument document) =>
        (_characterSectionService as ICharacterSheetDerivedQueries)?.ParseSheetDerived(document)
        ?? CharacterSheetDerivedSection.Unavailable("The source-bound sheet read authority is unavailable.");
}
