using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public abstract partial class CharacterCreationRuleSourceResolution
{
    // Called only after the original-source grant compiler and the canonical
    // Quality budget agree. Older source adapters retain their refusal.
    public virtual IReadOnlyDictionary<string, string> ConsumeGrantedQualitySources8906(
        CharacterCreationQualitiesAuthority authority, CharacterCreationQualitiesCompletionEvaluation evaluated,
        IReadOnlyList<CharacterCreationTalentQualitySource> racial,
        IReadOnlyList<CharacterCreationTalentQualitySource> talent, string execution)
        => new Dictionary<string, string>(StringComparer.Ordinal);
}

internal sealed partial class CharacterCreationCompleteRuleSourceExecution
{
    private IReadOnlyDictionary<string, string> ExecuteGrantedQualitySources8906(
        CharacterCreationCompleteAssessment authority, CharacterCreationQualitiesCompletionEvaluation evaluated,
        XElement graph, IReadOnlyList<CharacterCreationFinalizationDelta> deltas)
    {
        var empty = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var prerequisite = Inputs.Skills.PrerequisiteDraft;
            if (!CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(
                    prerequisite, Inputs.Lifestyles.Qualities.PrerequisiteDraft)
                || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(
                    prerequisite, Inputs.Magic.PrerequisiteDraft)) return empty;
            using var scope = (resolution.Resolver as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
            var context = (scope ?? resolution.Resolver).TryCreateContext(Inputs.OriginalCharacter!.RawCharacterXml);
            string seed = CharacterCreationFinalizationDigest.Compute(new
                { authority.Schema, authority.InputsSnapshotDigest, authority.SelectionsDigest });
            if (context is null || !CharacterCreationQualityGrantExecution8906.TryMatch(context, prerequisite,
                    Inputs.Magic.SelectedTalent, evaluated, seed, graph, deltas, out var execution)) return empty;
            return resolution.ConsumeGrantedQualitySources8906(Inputs.Lifestyles.Qualities.Authority, evaluated,
                prerequisite.HeritageSelection!.RacialQualitySources ?? [],
                Inputs.Magic.SelectedTalent.GrantedQualitySources!, execution!);
        }
        catch (Exception error) when (error is IOException or XmlException or InvalidOperationException
            or ArgumentException or OverflowException or FormatException)
        { return empty; }
    }
}

// This joins sources and actual instances; mechanical success or an input digest
// cannot call it completed. It writes only disposable compiler output.
internal static class CharacterCreationQualityGrantExecution8906
{
    internal static bool TryMatch(ICharacterSourceDataContext context,
        CharacterCreationPrerequisiteDraft prerequisite, CharacterCreationMagicResonanceTalentOption capturedTalent,
        CharacterCreationQualitiesCompletionEvaluation evaluated, string seed, XElement graph,
        IReadOnlyList<CharacterCreationFinalizationDelta> deltas, out string? execution)
    {
        execution = null;
        try
        {
            if (!CharacterCreationMagicResonanceDigest.IsCanonical(seed)
                || evaluated.Blockers.Count != 0 || prerequisite.HeritageSelection is not { } heritage
                || !context.TryResolveCreationPrerequisiteAuthority(out var current)
                || !current.IsAuthoritative || current.Blockers.Count != 0
                || current.AuthorityDigest != prerequisite.AuthorityDigest
                || !CharacterCreationTalentQualityGrants.TryResolveTalent(prerequisite, context, out _, out var talent)
                || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(talent, capturedTalent)) return false;
            var matches = current.Options.SelectMany(option => option.HeritageOptions)
                .Where(option => option.SelectionId == heritage.SelectionId).Take(2).ToArray();
            if (matches is not [var originalHeritage] || !originalHeritage.IsEnabled || originalHeritage.Blockers.Count != 0
                || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(
                    originalHeritage.RacialQualitySources, heritage.RacialQualitySources)
                || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(
                    originalHeritage.RacialGrantMetatype, heritage.RacialGrantMetatype)
                || heritage.RacialQualitySources is null && (heritage.MetatypeName != "Human" || heritage.MetavariantSourceId is not null))
                return false;
            var racial = heritage.RacialQualitySources ?? [];
            var granted = talent.GrantedQualitySources!;
            if (racial.Count > 32 || granted.Count > 32 || racial.Count + granted.Count == 0) return false;

            // Use the same grant projection as the real budget. A racial grant's
            // budget origin is Heritage even though its saved origin is Metatype.
            // Do not zero its source price, buy a tier, or charge it a second time.
            var expectedGrants = new List<CharacterCreationGrantedQuality>();
            foreach (var source in racial)
            {
                if (!CharacterCreationTalentQualityGrants.TryProject(source, prerequisite.DraftDigest, out var projected)) return false;
                var grant = projected with { GrantId = "priority-racial:" + projected.GrantId, GrantDigest = string.Empty };
                expectedGrants.Add(grant with { GrantDigest = CharacterCreationQualitiesRules.ComputeGrantDigest(grant) });
            }
            foreach (var source in granted)
            {
                if (!CharacterCreationTalentQualityGrants.TryProject(source, prerequisite.DraftDigest, out var grant)) return false;
                expectedGrants.Add(grant);
            }
            if (expectedGrants.Select(row => row.SelectionKey).Distinct(StringComparer.Ordinal).Count() != expectedGrants.Count
                || expectedGrants.Select(row => row.GrantId).Distinct(StringComparer.Ordinal).Count() != expectedGrants.Count
                || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(
                    expectedGrants.OrderBy(row => row.GrantId, StringComparer.Ordinal).ToArray(), evaluated.GrantedQualities)
                || evaluated.Selections.Any(purchase => expectedGrants.Any(grant => grant.SelectionKey == purchase.SelectionKey)))
                return false;

            var expectedQualities = new List<XElement>();
            var expectedEffects = new List<XElement>();
            foreach (var purchase in evaluated.Selections.OrderBy(row => row.OptionId, StringComparer.Ordinal))
            {
                if (!CharacterCreationLegacySourceProjector.TryBuildQualityGraph(purchase, seed, out var nodes, out var effects,
                        purchase.ResolvedArmCount, purchase.SourceExecutionSchema)) return false;
                expectedQualities.AddRange(nodes);
                expectedEffects.AddRange(effects);
            }
            if (racial.Count != 0)
            {
                if (!CharacterCreationPriorityRacialQualities.TryProjectCurrent(racial, prerequisite.DraftDigest,
                    out var nodes, out var racialEffects, heritage.RacialGrantMetatype)) return false;
                expectedQualities.AddRange(nodes);
                expectedEffects.AddRange(racialEffects);
            }
            var qualityDeltas = deltas.Where(row => row.Kind == CharacterCreationFinalizationDeltaKinds.Quality).ToArray();
            if (qualityDeltas.Length != evaluated.Selections.Count + racial.Count + granted.Count
                || qualityDeltas.Select(row => row.DeltaId).Distinct(StringComparer.Ordinal).Count() != qualityDeltas.Length) return false;
            foreach (var source in racial)
                if (!MatchesDelta("racial-quality:" + source.SourceId, source,
                        heritage.SourceAnchorIds.Concat(source.SourceAnchorIds))) return false;

            var flags = new HashSet<string>(StringComparer.Ordinal);
            var gear = new List<(XElement Saved, CharacterCreationTalentGearSource Source)>();
            foreach (var source in granted)
            {
                string id = CharacterCreationFinalizationProjector.StableGuid(
                    $"heritage-quality:{source.SourceId}:{source.ForcedSelection}:{source.SourceNodeDigest}:{seed}").ToString("D");
                var definition = XElement.Parse(source.CanonicalSourceXml);
                string extra = CharacterCreationAwakenedLegacyProjector.CompileBonus(definition.Element("bonus"),
                    source.ForcedSelection, prerequisite.TalentSelection!.GrantPlan?.SkillGroups.Select(row => row.CanonicalName).ToArray() ?? [],
                    source, id, flags, expectedEffects, gear);
                if (!CharacterCreationLegacySourceProjector.TryBuildHeritageQualityInstance(source, id, extra, out var saved)
                    || !MatchesDelta("talent-quality:" + id, source, source.SourceAnchorIds)) return false;
                expectedQualities.Add(saved);
            }
            if (graph.Elements("qualities").ToArray() is not [var container]
                || container.Elements().Count() != expectedQualities.Count
                || expectedQualities.Select(row => row.Element("guid")?.Value).Distinct(StringComparer.Ordinal).Count() != expectedQualities.Count
                || expectedQualities.Any(expected => container.Elements("quality").Count(actual => XNode.DeepEquals(actual, expected)) != 1)) return false;
            var owners = expectedQualities.Select(row => row.Element("guid")!.Value).ToHashSet(StringComparer.Ordinal);
            var improvements = graph.Elements("improvements").ToArray();
            if (improvements.Length > 1) return false;
            var actualEffects = improvements.SelectMany(container => container.Elements("improvement"))
                .Where(row => owners.Contains(row.Element("sourcename")?.Value ?? string.Empty)).ToArray();
            if (actualEffects.Length != expectedEffects.Count
                || !actualEffects.Select((row, index) => XNode.DeepEquals(row, expectedEffects[index])).All(same => same)
                || flags.Any(flag => graph.Elements(flag).ToArray() is not [var value]
                    || !bool.TryParse(value.Value, out bool enabled) || !enabled)) return false;
            // Addgear is a separate owned source. The existing gear consumer
            // still checks its deltas/catalogue. Here bind the exact child of
            // each granted quality, allowing only the compiler's active choice.
            foreach (var item in gear)
            {
                var saved = graph.Element("gears")?.Elements("gear")
                    .Where(row => row.Element("guid")?.Value == item.Saved.Element("guid")?.Value).ToArray() ?? [];
                if (saved is not [var actual]) return false;
                var expected = new XElement(item.Saved);
                if (expected.Element("canformpersona")?.Value.Contains("Self", StringComparison.Ordinal) == true
                    && actual.Element("active")?.Value == "True") expected.Element("active")!.Value = "True";
                if (!XNode.DeepEquals(expected, actual)) return false;
            }
            execution = CharacterCreationFinalizationDigest.Compute(new
            {
                Schema = "chummer.private-quality-grant-effects.v1", prerequisite.DraftDigest,
                Heritage = heritage, Talent = talent, Grants = expectedGrants,
                Qualities = expectedQualities.Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray(),
                Effects = expectedEffects.Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray(),
                Deltas = qualityDeltas, Flags = flags.Order(StringComparer.Ordinal).ToArray(),
                // These are the real preview balances, already compared with the
                // full/cold result by ExecutePurchases; no parallel cost formula.
                evaluated.PositiveQualityBudget, evaluated.NegativeQualityBudget,
                evaluated.MetagenicPositiveKarma, evaluated.MetagenicNegativeKarma, evaluated.KarmaRemaining
            });
            return true;

            // AddDelta stores distinct, ordinally sorted anchors for both origins.
            // Normalize only the expected references. The stored sequence must match exactly.
            bool MatchesDelta(string id, CharacterCreationTalentQualitySource source, IEnumerable<string> anchors)
                => qualityDeltas.Count(row => row.DeltaId == id && row.TargetId == source.SourceId
                    && row.TargetName == source.Name && row.KarmaCost == 0 && row.NuyenCost == 0
                    && row.BeforeValue is null && row.AfterValue == source.Name
                    && row.SourceAnchorIds.SequenceEqual(
                        anchors.Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal),
                        StringComparer.Ordinal)) == 1;
        }
        catch (Exception error) when (error is IOException or XmlException or InvalidOperationException
            or ArgumentException or OverflowException or FormatException)
        { return false; }
    }
}
