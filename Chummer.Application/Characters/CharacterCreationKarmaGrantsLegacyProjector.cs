using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

/// <summary>
/// Pure racial/talent contribution to Karma finalization. It compiles complete
/// admitted source payloads, not Priority grants, and never persists or marks a
/// character created. Fresh source admission and whole-build legality remain
/// the finalizer's responsibility. Returned containers must be composed with
/// purchases, not used to overwrite them.
/// </summary>
public static class CharacterCreationKarmaGrantsLegacyProjector
{
    public static bool TryProject(CharacterCreationKarmaMetatypeQuote quote,
        IReadOnlyList<CharacterCreationTalentQualitySource> racialSources,
        CharacterCreationTalentQualitySource? talentSource,
        out XElement[] elements, out CharacterCreationFinalizationDelta[] deltas)
    {
        elements = [];
        deltas = [];
        try
        {
            if (quote is not { Schema: CharacterCreationKarmaMetatypeSchemas.QuoteV1, CanSelect: true, Blockers.Count: 0,
                    Metatype: { IsEnabled: true, Blockers.Count: 0, GrantedQualities.Count: <= 32 },
                    Talent: not null, Attributes: not null, Skills: not null,
                    Qualities.Selections.Count: <= CharacterCreationKarmaQualitiesRules.MaximumSelections }
                || racialSources is null
                || quote.Metatype.GrantedQualities.Any(item => item is null)
                || quote.Qualities.Selections.Any(item => item is null)
                || quote.QuoteDigest != CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(
                    quote with { QuoteDigest = string.Empty })
                || !CharacterCreationKarmaAttributesRules.IsValid(quote.Attributes, quote.Metatype, quote.Talent, quote.Attributes.Allocations)
                || !CharacterCreationKarmaSkillsRules.IsValid(quote.Skills, quote.Metatype, quote.Talent,
                    quote.Attributes, quote.Skills.Selection)
                || !CharacterCreationKarmaQualitiesRules.IsValid(quote.Qualities, quote.Metatype, quote.Talent,
                    quote.Qualities.Selections.Select(item => item.OptionId).ToArray(),
                    CharacterCreationKarmaQualityPrompts.RetainedValues(quote.Qualities))
                || racialSources.Count != quote.Metatype.GrantedQualities.Count
                || racialSources.Any(source => !CharacterCreationTalentQualitySourceRules.IsValidSource(source)))
                return false;

            bool mundane = quote.Talent.OptionId == CharacterCreationKarmaTalentCatalog.MundaneOptionId;
            if (mundane)
            {
                if (talentSource is not null || quote.Talent.KarmaCost != 0 || quote.Talent.EnabledAttribute is not null
                    || quote.Talent.SourceNodeXml != string.Empty || quote.Talent.SourceNodeDigest !=
                        CharacterCreationQualitiesRules.ComputeSourceNodeDigest(string.Empty)) return false;
            }
            else
            {
                if (!CharacterCreationTalentQualitySourceRules.IsValidSource(talentSource)
                    || talentSource!.SourceId != quote.Talent.OptionId || talentSource.ForcedSelection != string.Empty
                    || quote.Talent.SourceNodeDigest != CharacterCreationQualitiesRules.ComputeSourceNodeDigest(quote.Talent.SourceNodeXml))
                    return false;
                var talentRow = XElement.Parse(quote.Talent.SourceNodeXml, LoadOptions.None);
                if (talentRow.ToString(SaveOptions.DisableFormatting) != talentSource.CanonicalSourceXml
                    || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(quote.Talent,
                        CharacterCreationKarmaTalentAuthority.Project(XElement.Parse(quote.Talent.SourceNodeXml, LoadOptions.PreserveWhitespace),
                            quote.Qualities.Policy.Costs.KarmaMultiplier, bookEnabled: true)))
                    return false;
            }

            if (!CharacterCreationKarmaSkillsRules.MatchesSources2568(quote.Skills, quote.Metatype,
                    quote.Talent, quote.Attributes, quote.Qualities, new(racialSources, talentSource))) return false;

            var qualities = new List<XElement>();
            var improvements = new List<XElement>();
            var gears = new List<(XElement Saved, CharacterCreationTalentGearSource Source)>();
            var flags = new HashSet<string>(StringComparer.Ordinal);
            var changes = new List<CharacterCreationFinalizationDelta>();
            if (quote.Metatype.BaseBonuses is { } bonuses)
            {
                if (bonuses.Armor < 0 || bonuses.Reach < 0 || bonuses.LifestyleCostPercent < 0) return false;
                foreach (var (type, value, unique, sourceField) in new[]
                {
                    ("Armor", bonuses.Armor, "group0", "armor"),
                    ("Reach", bonuses.Reach, string.Empty, "reach"),
                    ("LifestyleCost", bonuses.LifestyleCostPercent, string.Empty, "lifestylecost")
                })
                {
                    if (value == 0) continue;
                    improvements.Add(CharacterCreationAwakenedLegacyProjector.Improvement(type, string.Empty,
                        quote.Metatype.OptionId, "Metatype", value, unique));
                    changes.Add(new(changes.Count, "karma-metatype-bonus:" + type,
                        CharacterCreationFinalizationDeltaKinds.Metatype, quote.Metatype.OptionId, "0",
                        value.ToString(System.Globalization.CultureInfo.InvariantCulture), 0, 0,
                        [$"metatypes.xml#metatype:{quote.Metatype.OptionId}/bonus/{sourceField}"]) { TargetName = quote.Metatype.Label });
                }
            }
            var allSources = racialSources.Concat(talentSource is null ? [] : new[] { talentSource }).ToArray();
            if (allSources.Select(source => source.SourceId).Distinct(StringComparer.Ordinal).Count() != allSources.Length)
                return false;
            for (int index = 0; index < allSources.Length; index++)
            {
                var source = allSources[index];
                bool racial = index < racialSources.Count;
                var row = XElement.Parse(source.CanonicalSourceXml);
                if (racial && (source.Name != quote.Metatype.GrantedQualities[index].Name
                    || source.Reference != source.Name || source.ForcedSelection != string.Empty
                    || !string.Equals(row.Element("category")?.Value, quote.Metatype.GrantedQualities[index].Polarity,
                        StringComparison.OrdinalIgnoreCase))) return false;
                string id = CharacterCreationFinalizationProjector.StableGuid(
                    $"karma-grant:{source.SourceId}:{source.SourceNodeDigest}:{quote.QuoteDigest}").ToString("D");
                string extra = CharacterCreationAwakenedLegacyProjector.CompileBonus(row.Element("bonus"), string.Empty,
                    quote.Skills.Selection.TalentUnlock is { } unlock ? new[] { unlock } : [],
                    source, id, flags, improvements, gears);
                if (!CharacterCreationLegacySourceProjector.TryBuildGrantedQualityInstance(source, id, extra,
                    racial ? "Metatype" : "Selected", out var saved)) return false;
                qualities.Add(saved);
                changes.Add(new(changes.Count, $"karma-grant:{source.SourceId}", CharacterCreationFinalizationDeltaKinds.Quality,
                    source.SourceId, null, source.Name, racial ? 0 : quote.Talent.KarmaCost, 0,
                    source.SourceAnchorIds.Concat(racial ? quote.Metatype.GrantedQualities[index].SourceAnchorIds
                        : quote.Talent.SourceAnchorIds).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray())
                { TargetName = source.Name });
            }
            // Check restrictions against both automatic grants and purchases.
            var purchased = new XElement("character", new XElement("qualities", quote.Qualities.Selections.Select(item =>
                new XElement("quality", new XElement("name", item.Name), new XElement("sourceid", item.SourceId)))));
            foreach (var source in allSources)
                CharacterCreationAwakenedLegacyProjector.CheckRestrictions(XElement.Parse(source.CanonicalSourceXml), purchased, qualities, flags);
            foreach (var (attribute, flag) in new[] { ("MAG", "magenabled"), ("RES", "resenabled"), ("DEP", "depenabled") })
                if (quote.Attributes.Attributes.Single(item => item.AttributeId == attribute).IsEnabled != flags.Contains(flag))
                    return false;

            var gearContainer = new XElement("gears");
            foreach (var (saved, source) in gears)
            {
                // Active-commlink selection belongs to whole-build composition,
                // where these free instances are combined with purchased gear.
                gearContainer.Add(saved);
                changes.Add(new(changes.Count, "karma-grant-gear:" + saved.Element("guid")!.Value,
                    CharacterCreationFinalizationDeltaKinds.Gear, source.SourceId, null, source.Name, 0, 0, source.SourceAnchorIds)
                { TargetName = source.Name });
            }
            var flagNodes = new[] { "magenabled", "resenabled", "depenabled", "adept", "magician", "technomancer", "ai" }
                .Select(flag => new XElement(flag, flags.Contains(flag) ? "True" : "False")).ToArray();
            foreach (string flag in flags.Order(StringComparer.Ordinal))
                changes.Add(new(changes.Count, "karma-talent-flag:" + flag, CharacterCreationFinalizationDeltaKinds.MagicResonance,
                    flag, "False", "True", 0, 0, quote.Talent.SourceAnchorIds));
            XElement[] result = [new("qualities", qualities), new("improvements", improvements), gearContainer, .. flagNodes];
            foreach (var element in result) _ = element.ToString(SaveOptions.DisableFormatting);
            if (changes.Sum(change => change.KarmaCost) != quote.Talent.KarmaCost) return false;
            elements = result;
            deltas = changes.ToArray();
            return true;
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or InvalidOperationException
            or XmlException or OverflowException or FormatException)
        {
            return false;
        }
    }

    internal static bool TryCompileSkillCosts2568(CharacterCreationMetatypeOptionProjection metatype,
        CharacterCreationKarmaTalentOption? talent, string? unlock, CharacterCreationNativeSkillCostSources sources,
        out IReadOnlyList<CharacterCreationLegacySourceProjector.SourceQualityEffect> costs,
        CharacterCreationTalentRestrictionSelection? talentRestrictions = null,
        bool allowLifeModuleRacialDice = false)
    {
        costs = [];
        try
        {
            if (sources.RacialSources is not { Count: <= 32 } || metatype.GrantedQualities is null
                || sources.RacialSources.Count != metatype.GrantedQualities.Count) return false;
            bool mundane = talent is null || talent.OptionId == CharacterCreationKarmaTalentCatalog.MundaneOptionId;
            if (mundane ? sources.TalentSource is not null : sources.TalentSource is null) return false;
            var all = sources.RacialSources.Concat(sources.TalentSource is null ? [] : new[] { sources.TalentSource }).ToArray();
            if (all.Any(source => !CharacterCreationTalentQualitySourceRules.IsValidSource(source))
                || all.Select(source => source.SourceId).Distinct(StringComparer.Ordinal).Count() != all.Length) return false;
            var result = new List<CharacterCreationLegacySourceProjector.SourceQualityEffect>();
            var flags = new HashSet<string>(StringComparer.Ordinal);
            var gear = new List<(XElement Saved, CharacterCreationTalentGearSource Source)>();
            for (int index = 0; index < all.Length; index++)
            {
                var source = all[index];
                var row = XElement.Parse(source.CanonicalSourceXml);
                bool racial = index < sources.RacialSources.Count;
                if (source.ForcedSelection.Length != 0 || racial && source.Reference != source.Name
                    // The acquisition compiler has no first-level/generated/suppressed owner contract.
                    // Do not price a graph that finalization cannot materialize.
                    || row.Elements("bonus").Count() > 1 || row.Elements("firstlevelbonus").Any(e => e.HasElements)
                    || racial && (source.Name != metatype.GrantedQualities[index].Name
                        || !string.Equals(row.Element("category")?.Value, metatype.GrantedQualities[index].Polarity,
                            StringComparison.OrdinalIgnoreCase))
                    || !racial && (source.SourceId != talent!.OptionId
                        || !XNode.DeepEquals(row, XElement.Parse(talent!.SourceNodeXml)))) return false;
                string owner = "native:" + metatype.OptionId + ":" + source.SourceId;
                var compiled = new List<XElement>();
                CharacterCreationTalentRestrictionPlan? restrictions = null;
                if (!racial && talent!.Restrictions is { } restrictionCatalog
                    && !CharacterCreationTalentRestrictionAuthority.TryChoose(source, restrictionCatalog,
                        talentRestrictions, out restrictions)) return false;
                if (!racial && talent!.Restrictions is null && talentRestrictions is not null) return false;
                if (allowLifeModuleRacialDice && racial && (metatype.MetatypeIdentity is not null || CharacterCreationLifeModulePixie9115.IsPixie(metatype)))
                {
                    // Price the same complete source grammar used by the Life
                    // Modules writer. Pool/armor/resistance rows are not costs.
                    string nativeOwner = CharacterCreationFinalizationProjector.StableGuid(owner).ToString("D");
                    if (!CharacterCreationLifeModuleRacialGrants8590.TryCompile(metatype, source, nativeOwner,
                        out _, out var racialEffects)) return false;
                    compiled.AddRange(racialEffects);
                }
                else CharacterCreationAwakenedLegacyProjector.CompileBonus(row.Element("bonus"), string.Empty,
                    unlock is null ? [] : new[] { unlock }, source, owner, flags, compiled, gear, restrictions);
                for (int position = 0; position < compiled.Count; position++)
                {
                    var effect = compiled[position];
                    string type = effect.Element("improvementttype")!.Value;
                    if (effect.Element("addtorating")?.Value != "0") return false;
                    if (!CharacterCreationSkillKarmaModifierRules.IsSupportedType(type)) continue;
                    result.Add(new(type, effect.Element("improvedname")!.Value,
                        decimal.Parse(effect.Element("val")!.Value, System.Globalization.CultureInfo.InvariantCulture),
                        0, 0, string.Empty, Guid.Parse(source.SourceId), source.SourceNodeDigest, owner, 1, "bonus", position,
                        source.SourceAnchorIds));
                }
            }
            costs = result.ToArray();
            return true;
        }
        catch (Exception error) when (error is XmlException or ArgumentException or InvalidDataException
            or InvalidOperationException or OverflowException or FormatException) { return false; }
    }

}
