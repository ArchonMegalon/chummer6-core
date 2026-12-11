using Chummer.Application.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class RuleSourceAccounting
    {
        private CharacterCurrentRuleCatalogValidation? ValidateImportedAiCatalog10990(
            CharacterCurrentRuleEnvironmentContext current, CharacterCurrentRuleCatalogInput input,
            CancellationToken cancellationToken)
        {
            using var scope = resolver.CreateOperationScope();
            if (scope.TryCreateContext(current.CharacterXml) is not SourceDataContext source
                || !source.MatchesRetainedSelection(inputs)
                || source.ReadCurrentCatalog(current, input.Domain, cancellationToken)?.ContentDigest != input.ContentDigest)
                return null;
            var result = CharacterCurrentRuleEnvironmentConsumers.ValidateImportedAiCatalog10990(current, input, source, cancellationToken);
            return source.MatchesRetainedSelection(inputs) ? result : null;
        }

        private CharacterCurrentRuleDomainExecution? ExecuteImportedAiDomain10990(
            CharacterCurrentRuleEnvironmentContext current, CharacterCurrentRuleCatalogValidation catalog,
            CancellationToken cancellationToken)
        {
            using var scope = resolver.CreateOperationScope();
            if (scope.TryCreateContext(current.CharacterXml) is not SourceDataContext source
                || !source.MatchesRetainedSelection(inputs)
                || source.ReadCurrentCatalog(current, catalog.Domain, cancellationToken)?.ContentDigest != catalog.Input.ContentDigest)
                return null;
            var result = CharacterCurrentRuleEnvironmentConsumers.ExecuteImportedAiDomain10990(current, catalog, source, cancellationToken);
            return source.MatchesRetainedSelection(inputs) ? result : null;
        }
    }
}
