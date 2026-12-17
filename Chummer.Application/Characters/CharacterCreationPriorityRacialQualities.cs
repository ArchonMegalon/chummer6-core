using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

/// <summary>
/// Compiles source-owned racial qualities for Priority/Sum-to-Ten. No partial
/// write, purchased quality, attribute modifier or unresolved prompt is allowed.
/// Source admission and the complete character transaction remain separate.
/// </summary>
public static class CharacterCreationPriorityRacialQualities
{
    // Retain the source declaration for automatic grants which need the
    // metatype-specific checks shared with Life Modules. An unsupported
    // grant still fails projection even when its parent is recognized.
    public static CharacterCreationMetatypeOptionProjection? VariantGrantContext(
        CharacterCreationMetatypeOptionProjection option)
        => option.ParentMetatypeLabel == "Dwarf"
            || option is { ParentMetatypeLabel: "Troll", Label: "Cyclops" } ? option : null;

    // Read-only projection shared by current observation and Priority admission.
    // Resistance improvements are returned to the caller; only TryApply writes
    // them into the saved character.
    public static bool TryProjectCurrent(IReadOnlyList<CharacterCreationTalentQualitySource>? sources,
        string seed, out XElement[] qualities, out XElement[] improvements,
        CharacterCreationMetatypeOptionProjection? variant = null)
    {
        if (variant is null) return TryProjectCurrent(sources, seed, false, out qualities, out improvements);
        qualities = []; improvements = [];
        if (VariantGrantContext(variant) is null || sources is null
            || sources.Any(source => !CharacterCreationTalentQualitySourceRules.IsValidSource(source))
            || variant.SourceAnchorIds is not { Count: > 0 }
            || variant.GrantedQualities is not { Count: > 0 and <= 32 }
            || variant.GrantedQualities.Any(grant => grant is null || grant.SourceAnchorIds is null)
            || !CharacterCreationLifeModuleRacialGrants8590.TryProject(variant, sources, seed,
                out var saved, out var effects)
            || effects.Any(effect => !SupportsProjectedEffect(effect, variant))) return false;
        // Keep Priority's existing deterministic owners; only the grant grammar
        // is shared with Life Modules. Original quality XML/digests stay intact.
        for (int index = 0; index < sources.Count; index++)
        {
            string oldOwner = saved[index].Element("guid")!.Value;
            string owner = CharacterCreationFinalizationProjector.StableGuid(
                $"priority-racial:{seed}:{sources[index].SourceId}:{sources[index].SourceNodeDigest}").ToString("D");
            saved[index].Element("guid")!.Value = owner;
            foreach (var effect in effects.Where(effect => effect.Element("sourcename")?.Value == oldOwner))
                effect.Element("sourcename")!.Value = owner;
        }
        qualities = saved; improvements = effects;
        return true;
    }

    // Only for recompiled effects. TryValidateRacialDiceOutputs8582 proves the
    // exact Cyclopean Eye pair before the deterministic owner is assigned.
    internal static bool SupportsProjectedEffect(XElement effect, CharacterCreationMetatypeOptionProjection? variant)
        => effect.Element("addtorating")?.Value == "0"
            && (effect.Element("improvementttype")?.Value switch
            {
                "SkillCategory" => variant is { ParentMetatypeLabel: "Troll", Label: "Cyclops" },
                "Skill" or "PathogenContactResist" or "PathogenIngestionResist" or "PathogenInhalationResist"
                    or "PathogenInjectionResist" or "ToxinContactResist" or "ToxinIngestionResist"
                    or "ToxinInhalationResist" or "ToxinInjectionResist" => true,
                _ => false
            });

    // This context is supplied only by the source projector, persisted in the
    // draft, and compared to current authority by prerequisite integrity.
    public static bool MatchesVariantGrantContext(CharacterCreationMetatypeOptionProjection? variant,
        string parentId, string? variantId, string parentName, string? variantName)
        => variant is null || variant is { IsEnabled: true, Blockers.Count: 0, Category: "Metavariant" }
            && VariantGrantContext(variant) is not null && variant.ParentMetatypeLabel == parentName
            && variant.OptionId == variantId && variant.Label == variantName
            && variant.MetatypeIdentity == new CharacterCreationMetatypeSelectionIdentity(parentId, variantId);

    // Native Karma/Life Modules already price and materialize this literal cost
    // closure. Keep it separate from Priority's resistance-only observation.
    // CompileBonus remains the strict source grammar: no prompts, conditions,
    // bounds, unknown effects, generated owners or Career-only costs are admitted.
    public static bool TryProjectCurrentNativeSkillCosts(
        IReadOnlyList<CharacterCreationTalentQualitySource>? sources, string seed,
        out XElement[] qualities, out XElement[] improvements, bool allowLifeModuleRacialDice = false)
        => TryProjectCurrent(sources, seed, true, out qualities, out improvements, allowLifeModuleRacialDice);

    private static bool TryProjectCurrent(IReadOnlyList<CharacterCreationTalentQualitySource>? sources,
        string seed, bool nativeSkillCosts, out XElement[] qualities, out XElement[] improvements, bool allowLifeModuleRacialDice = false)
    {
        qualities = [];
        improvements = [];
        if (sources is not { Count: > 0 and <= 32 }
            || !CharacterCreationFoundationDraftLedgerIntegrity.IsCanonicalDigest(seed)
            || sources.Any(source => !CharacterCreationTalentQualitySourceRules.IsValidSource(source))
            || sources.Select(source => source.SourceId).Distinct(StringComparer.Ordinal).Count() != sources.Count)
            return false;
        try
        {
            var result = new List<XElement>();
            var effects = new List<XElement>();
            var validatedDice = new HashSet<XElement>();
            var flags = new HashSet<string>(StringComparer.Ordinal);
            var gear = new List<(XElement Saved, CharacterCreationTalentGearSource Source)>();
            string[] resistanceTypes = ["PathogenContactResist", "PathogenIngestionResist", "PathogenInhalationResist",
                "PathogenInjectionResist", "ToxinContactResist", "ToxinIngestionResist", "ToxinInhalationResist", "ToxinInjectionResist"];
            foreach (var source in sources)
            {
                if (source.Reference != source.Name || source.ForcedSelection != string.Empty
                    || source.GrantedGearSources is { Count: > 0 }) return false;
                var definition = XElement.Parse(source.CanonicalSourceXml);
                if (nativeSkillCosts && (definition.Elements("bonus").Count() > 1
                    || definition.Elements("firstlevelbonus").Any(node => node.HasElements))) return false;
                string id = CharacterCreationFinalizationProjector.StableGuid(
                    $"priority-racial:{seed}:{source.SourceId}:{source.SourceNodeDigest}").ToString("D");
                string extra = CharacterCreationAwakenedLegacyProjector.CompileBonus(definition.Element("bonus"),
                    string.Empty, [], source, id, flags, effects, gear,
                    retainUnresolvedDefensePenalty: allowLifeModuleRacialDice);
                if (definition.Element("bonus")?.Elements("defensetest").Any() == true)
                {
                    // Defense stays in the exact saved quality source; the portable
                    // owner graph consumes it. Only the two real legacy skill rows
                    // may be persisted, with the complete source/owner check below.
                    if (!allowLifeModuleRacialDice || !TryValidateRacialDiceOutputs8582(definition, id,
                        effects.Where(effect => effect.Element("sourcename")?.Value == id).ToArray(), out var dice)) return false;
                    foreach (var effect in dice) validatedDice.Add(effect);
                }
                if (extra.Length != 0 || flags.Count != 0 || gear.Count != 0
                    || effects.Any(effect => !resistanceTypes.Contains(effect.Element("improvementttype")?.Value, StringComparer.Ordinal)
                        && !(nativeSkillCosts && effect.Element("addtorating")?.Value == "0"
                            && (CharacterCreationSkillKarmaModifierRules.IsSupportedType(effect.Element("improvementttype")?.Value ?? string.Empty)
                                || effect.Element("improvementttype")?.Value is "Notoriety" or "BlockSkillCategoryDefault"
                                || validatedDice.Contains(effect))))
                    || !CharacterCreationLegacySourceProjector.TryBuildGrantedQualityInstance(
                        source, id, extra, "Metatype", out var saved)) return false;
                result.Add(saved);
            }
            foreach (var source in sources)
                CharacterCreationAwakenedLegacyProjector.CheckRestrictions(XElement.Parse(source.CanonicalSourceXml),
                    new XElement("character", new XElement("qualities")), result, flags);
            qualities = result.ToArray();
            improvements = effects.ToArray();
            return true;
        }
        catch (Exception error) when (error is XmlException or ArgumentException or InvalidDataException
            or InvalidOperationException or OverflowException or FormatException) { return false; }
    }

    private enum RacialDiceKind8582 { CombatCategory, Gunnery }
    private sealed record RacialDice8582(RacialDiceKind8582 Kind, int Value);

    private static bool TryValidateRacialDiceOutputs8582(XElement definition, string owner,
        XElement[] output, out XElement[] validated)
    {
        validated = [];
        var bonus = definition.Element("bonus");
        var exact = new XElement("bonus",
            new XElement("skillcategory", new XElement("name", "Combat Active"), new XElement("bonus", -1)),
            new XElement("specificskill", new XElement("name", "Gunnery"), new XElement("bonus", -1)),
            new XElement("defensetest", -1));
        if (definition.Elements("bonus").Count() != 1 || bonus is null || output.Length != 2) return false;
        // Stock Cyclopean Eye includes an explanatory comment inside specificskill.
        // Ignore comments only for this grammar comparison; retain the original
        // source and its exact digest/bonus binding in the caller and compiler.
        var comparableBonus = new XElement(bonus);
        comparableBonus.DescendantNodes().OfType<XComment>().Remove();
        if (!XNode.DeepEquals(comparableBonus, exact)) return false;
        RacialDice8582[] typed = [new(RacialDiceKind8582.CombatCategory, -1),
            new(RacialDiceKind8582.Gunnery, -1)];
        var expected = typed.Select(effect => effect.Kind switch
        {
            RacialDiceKind8582.CombatCategory => CharacterCreationAwakenedLegacyProjector.Improvement("SkillCategory", "Combat Active", owner, "Quality", effect.Value),
            RacialDiceKind8582.Gunnery => CharacterCreationAwakenedLegacyProjector.Improvement("Skill", "Gunnery", owner, "Quality", effect.Value),
            _ => throw new InvalidOperationException()
        }).ToArray();
        // CompileBonus assigns the parsed empty condition on both dice rows.
        // Match that XML content shape without weakening the exact row check.
        foreach (var row in expected) row.Element("condition")!.Value = string.Empty;
        // Also proves owner, enabled flag, addtorating=0, bounds, condition and all
        // remaining output fields; missing/extra/duplicate rows cannot pass.
        if (expected.Any(row => output.Count(actual => XNode.DeepEquals(row, actual)) != 1)) return false;
        validated = output;
        return true;
    }

    public static bool TryProject(IReadOnlyList<CharacterCreationTalentQualitySource>? sources,
        string seed, out XElement[] qualities, CharacterCreationMetatypeOptionProjection? variant = null)
        => TryProjectCurrent(sources, seed, out qualities, out _, variant);

    internal static bool TryApply(XElement root, CharacterCreationPriorityHeritageSelection heritage,
        string seed, ICollection<CharacterCreationFinalizationDelta> deltas, ref int order)
    {
        if (!MatchesVariantGrantContext(heritage.RacialGrantMetatype, heritage.MetatypeSourceId,
            heritage.MetavariantSourceId, heritage.MetatypeName, heritage.MetavariantName)) return false;
        if (heritage.RacialQualitySources is null)
            return heritage.MetatypeName == "Human" && heritage.MetavariantSourceId is null;
        if (!TryProjectCurrent(heritage.RacialQualitySources, seed, out var qualities, out var improvements,
            heritage.RacialGrantMetatype)) return false;
        var container = root.Element("qualities");
        if (container is null || qualities.Any(quality => container.Elements("quality").Any(existing =>
                existing.Element("sourceid")?.Value == quality.Element("sourceid")?.Value))) return false;
        try
        {
            var improvementContainers = root.Elements("improvements").ToArray();
            if (improvements.Length != 0 && improvementContainers.Length > 1) return false;
            foreach (var source in heritage.RacialQualitySources)
                CheckRestrictions(heritage, source, root, qualities, new HashSet<string>(StringComparer.Ordinal));
            container.Add(qualities);
            if (improvements.Length != 0)
            {
                if (improvementContainers.Length == 1) improvementContainers[0].Add(improvements);
                else root.Add(new XElement("improvements", improvements));
            }
            foreach (var source in heritage.RacialQualitySources)
                CharacterCreationFinalizationProjector.AddDelta(deltas, ref order, "racial-quality:" + source.SourceId,
                    CharacterCreationFinalizationDeltaKinds.Quality, source.SourceId, null, source.Name,
                    0, 0, heritage.SourceAnchorIds.Concat(source.SourceAnchorIds).Distinct(StringComparer.Ordinal).ToArray(), source.Name);
            return true;
        }
        catch (Exception error) when (error is XmlException or ArgumentException or InvalidDataException
            or InvalidOperationException or OverflowException or FormatException) { return false; }
    }

    internal static void CheckRestrictions(CharacterCreationPriorityHeritageSelection heritage,
        CharacterCreationTalentQualitySource source, XElement root, IReadOnlyList<XElement> granted,
        IReadOnlySet<string> flags)
    {
        if (!MatchesVariantGrantContext(heritage.RacialGrantMetatype, heritage.MetatypeSourceId,
            heritage.MetavariantSourceId, heritage.MetatypeName, heritage.MetavariantName))
            throw new InvalidDataException("Unbound Priority racial grant.");
        if (heritage.RacialGrantMetatype is { } variant)
            CharacterCreationLifeModuleRacialGrants8590.CheckRestrictions(variant, source, root, granted, flags);
        else CharacterCreationAwakenedLegacyProjector.CheckRestrictions(
            XElement.Parse(source.CanonicalSourceXml), root, granted, flags);
    }
}
