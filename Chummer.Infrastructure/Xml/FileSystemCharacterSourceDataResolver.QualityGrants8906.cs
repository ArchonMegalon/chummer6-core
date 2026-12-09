using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class RuleSourceAccounting
    {
        public override IReadOnlyDictionary<string, string> ConsumeGrantedQualitySources8906(
            CharacterCreationQualitiesAuthority authority, CharacterCreationQualitiesCompletionEvaluation evaluated,
            IReadOnlyList<CharacterCreationTalentQualitySource> racial,
            IReadOnlyList<CharacterCreationTalentQualitySource> talent, string execution)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!CapturePurchases || !authority.IsAuthoritative || authority.Blockers.Count != 0 || evaluated.Blockers.Count != 0
                || authority.AuthorityDigest != evaluated.AuthorityDigest
                || !CharacterCreationMagicResonanceDigest.IsCanonical(execution)
                || !purchaseCatalogues.TryGetValue(PurchaseCatalogueTrace.QualityKey(authority.Options, authority.ProfileDigest), out var trace))
                return result;
            using var scope = resolver.CreateOperationScope();
            if (scope.TryCreateContext(inputs.CharacterXml) is not SourceDataContext context
                || !context.MatchesRetainedSelection(inputs)
                || !context.TryResolveCreationEffectivePolicy(out var policy) || policy is null
                || policy.PolicyDigest != inputs.PolicyDigest || !trace.MatchesPolicy(policy)) return result;
            var sources = policy.Sources.Where(row => row.Kind == CharacterCreationPolicySourceKind.Rules
                && row.SourceId == "qualities").ToArray();
            if (sources is not [var source] || source.ContentDigest is null
                || !trace.MatchesGrantedQualities8906(authority, evaluated, racial, talent, source.ContentDigest, out var decisions)) return result;
            result.Add("source:" + source.Kind + ":" + source.Order, CharacterCreationFinalizationDigest.Compute(new
            {
                Schema = "chummer.private-quality-grant-source-execution.v1", Source = source, policy.PolicyDigest,
                trace.ProfileDigest, trace.MetadataDigest, Decisions = decisions, Execution = execution, Evaluated = evaluated
            }));
            return result;
        }
    }

    private sealed partial class PurchaseCatalogueTrace
    {
        internal bool MatchesGrantedQualities8906(CharacterCreationQualitiesAuthority authority,
            CharacterCreationQualitiesCompletionEvaluation evaluated,
            IReadOnlyList<CharacterCreationTalentQualitySource> racial,
            IReadOnlyList<CharacterCreationTalentQualitySource> talent, string sourceDigest, out object decisions)
        {
            decisions = Array.Empty<string>();
            var origins = racial.Select(source => (Origin: "priority-racial", Source: source))
                .Concat(talent.Select(source => (Origin: "priority-talent", Source: source))).ToArray();
            if (!valid || racial.Count > 32 || talent.Count > 32 || origins.Length == 0
                || origins.Length != evaluated.GrantedQualities.Count
                || origins.Select(row => Key(row.Source)).Distinct(StringComparer.Ordinal).Count() != origins.Length
                || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(authority.GrantedQualities, evaluated.GrantedQualities)
                || !MatchesCompletionQualities10965(authority, evaluated.Selections, out var purchased)) return false;
            foreach (var (_, source) in origins)
            {
                if (!CharacterCreationTalentQualitySourceRules.IsValidSource(source)
                    || source.EffectiveSourceDigest != sourceDigest
                    || !Guid.TryParse(source.SourceId, out var id) || !rows.TryGetValue(id, out var row)
                    || XElement.Parse(row.Xml, LoadOptions.None).ToString(SaveOptions.DisableFormatting) != source.CanonicalSourceXml
                    || row.Book != source.SourceBook || !books.Contains(row.Book, StringComparer.OrdinalIgnoreCase)
                    || evaluated.GrantedQualities.Count(grant => grant.SourceId == id && grant.SelectionKey == Key(source)
                        && grant.Name == source.Name && grant.Rating == 1 && grant.Origin == "Heritage"
                        && !grant.CountsAgainstKarma && !grant.CountsAgainstQualityLimit
                        && grant.SourceAnchorIds.SequenceEqual(source.SourceAnchorIds, StringComparer.Ordinal)) != 1) return false;
            }
            // All purchase variants keep their existing selected/unselected
            // decisions. A hidden or tiered row may be granted once; that does
            // not select its paid variants or activate any unrelated row.
            decisions = new
            {
                Purchased = purchased,
                Granted = origins.Select(row => new
                {
                    row.Origin, row.Source,
                    Grant = evaluated.GrantedQualities.Single(grant => grant.SelectionKey == Key(row.Source)),
                    Selection = "origin-grant-executed"
                }).ToArray()
            };
            return true;

            static string Key(CharacterCreationTalentQualitySource source)
                => source.SourceId + (source.ForcedSelection.Length == 0 ? string.Empty : ":" + source.ForcedSelection);
        }
    }
}
