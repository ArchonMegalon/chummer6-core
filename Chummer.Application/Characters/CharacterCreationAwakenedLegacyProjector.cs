using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

/// <summary>
/// Interprets the confirmed source payload into legacy saved instances. It runs
/// only inside whole-build projection, never against a durable character directly.
/// Unknown bonuses and unprovided choices reject the entire projection.
/// </summary>
internal static partial class CharacterCreationAwakenedLegacyProjector
{
    internal static bool TryResolvePowerPointPurchase(CharacterCreationMagicResonanceDraft? magic,
        CharacterCreationAttributesDraft attributes, out CharacterCreationMysticAdeptPowerPointAllocation? allocation)
    {
        allocation = null;
        if (magic is null) return true;
        var contribution = magic.FinalizationContribution;
        if (contribution is null || magic.Selections is null) return false;
        if (contribution.MysticAdeptPowerPoints is not { } recorded)
            return magic.Selections.MysticAdeptPowerPoints == 0;
        try
        {
            Require(magic.TalentKind == CharacterCreationMagicResonanceKinds.MysticAdept);
            XElement source = Parse(contribution.Talent.CanonicalSourceXml, "talent");
            Require(int.TryParse(Scalar(source, "spells"), NumberStyles.None, CultureInfo.InvariantCulture, out int spells));
            var mag = attributes.Attributes.Single(item => item.AttributeId == "MAG");
            Require(CharacterCreationMysticAdeptPowerPointRules.TryEvaluate(recorded.Policy, magic.TalentKind,
                mag.Current, spells, magic.Selections.MysticAdeptPowerPoints, out allocation));
            Require(allocation is not null && Equal(CharacterCreationMagicResonanceDigest.Compute(allocation),
                    CharacterCreationMagicResonanceDigest.Compute(recorded))
                && magic.AdeptPowerPointBudget.Total == allocation!.PowerPoints
                && magic.SpellBudget.Total == allocation.SpellBudget
                && magic.Selections.Spells.Count == allocation.SpellBudget);
            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException
            or XmlException or ArgumentException) { allocation = null; return false; }
    }

    internal static bool TryApply(XElement root, CharacterCreationPrerequisiteDraft prerequisite,
        CharacterCreationAttributesDraft attributes, CharacterCreationSkillsDraft skills,
        CharacterCreationMagicResonanceDraft? magic, ICollection<CharacterCreationFinalizationDelta> deltas,
        ref int order)
    {
        try
        {
            var physicalBefore1279 = BeginPhysicalTalent1279(root);
            ApplySkillGrants(root, prerequisite, skills);
            if (magic is null) return CompletePhysicalTalent1279(root, physicalBefore1279,
                CharacterCreationFinalizationProjector.IsMundaneTalent(prerequisite));
            var contribution = magic.FinalizationContribution;
            Require(contribution is not null && !magic.CharacterEffectsApplied
                && contribution.Spells is not null && contribution.AdeptPowers is not null && contribution.ComplexForms is not null
                && magic.Selections is not null && magic.Selections.Spells is not null
                && magic.Selections.AdeptPowers is not null && magic.Selections.ComplexForms is not null
                && Equal(magic.DraftDigest, CharacterCreationMagicResonanceDraftIntegrity.ComputeDigest(magic))
                && Equal(contribution!.ContributionDigest,
                    CharacterCreationMagicResonanceFinalizationRules.ComputeContributionDigest(contribution))
                && contribution.PrerequisiteDraftRevision == prerequisite.DraftRevision
                && Equal(contribution.PrerequisiteDraftDigest, prerequisite.DraftDigest)
                && contribution.AttributesDraftRevision == attributes.DraftRevision
                && Equal(contribution.AttributesDraftDigest, attributes.DraftDigest)
                && Equal(contribution.ExpectedRawCharacterXmlDigest, magic.BaseRawCharacterXmlDigest)
                && contribution.Talent.Identity == magic.TalentIdentity
                && contribution.Talent.Kind == magic.TalentKind
                && Equal(contribution.Talent.ProjectionDigest,
                    CharacterCreationMagicResonanceFinalizationRules.ComputeTalentProjectionDigest(contribution.Talent))
                && Equal(contribution.Talent.CanonicalSourceXmlDigest,
                    CharacterCreationMagicResonanceDigest.ComputeUtf8(contribution.Talent.CanonicalSourceXml))
                && CharacterCreationTalentQualitySourceRules.MatchesTalent(
                    contribution.Talent.CanonicalSourceXml, contribution.Talent.GrantedQualitySources));
            Require(TryResolvePowerPointPurchase(magic, attributes, out var purchasedPowerPoints));
            return CompletePhysicalTalent1279(root, physicalBefore1279, TryApplyEvaluatedGraph(root, prerequisite, attributes.Attributes,
                contribution!.Talent, contribution.Tradition, contribution.Stream,
                contribution.AdeptPowers, contribution.Spells, contribution.ComplexForms,
                magic.Selections, purchasedPowerPoints, magic.DraftDigest, deltas, ref order));
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException
            or XmlException or OverflowException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Projects an evaluated, source-bound proposal without pretending that its
    /// choices have already been saved. This only builds a caller-owned XML tree;
    /// it does not supply a receipt or permission to persist it.
    /// </summary>
    internal static bool TryApply(XElement root, CharacterCreationPrerequisiteDraft prerequisite,
        IReadOnlyList<CharacterCreationAttributeProjection> attributes,
        IReadOnlyList<CharacterCreationSkillProjection> skills,
        IReadOnlyList<CharacterCreationSkillGroupProjection> skillGroups,
        CharacterCreationMagicResonanceCompletionInputs inputs,
        CharacterCreationMagicResonanceCompletionProjection evaluated,
        string instanceSeed, ICollection<CharacterCreationFinalizationDelta> deltas, ref int order)
    {
        try
        {
            var physicalBefore1279 = BeginPhysicalTalent1279(root);
            Require(CharacterCreationMagicResonanceDigest.IsCanonical(instanceSeed)
                && CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(prerequisite, inputs.PrerequisiteDraft)
                && CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(attributes, evaluated.Attributes.Attributes));
            var allocations = attributes.Select(item => new CharacterCreationAttributeAllocation(
                item.AttributeId, item.PriorityPointsSpent, item.KarmaLevels)).ToArray();
            var replay = CharacterCreationMagicResonanceService.PreviewCompletion(inputs, allocations, evaluated.Selections);
            Require(replay.Outcome == CharacterCreationFoundationOutcomes.Success && replay.Value is not null
                && CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(replay.Value, evaluated));
            ApplySkillGrants(root, prerequisite, skills, skillGroups);
            if (CharacterCreationFinalizationProjector.IsMundaneTalent(prerequisite))
                return CompletePhysicalTalent1279(root, physicalBefore1279, true);
            Require(CharacterCreationMagicResonanceFinalizationRules.TryProjectTalent(evaluated.Talent, out var talent));
            var selections = evaluated.Selections;
            var authority = inputs.Authority;
            var tradition = ProjectOption(selections.Tradition, authority.Traditions, 1);
            var stream = ProjectOption(selections.Stream, authority.Streams, 1);
            var powers = selections.AdeptPowers.Select(item => ProjectOption(item.Identity, authority.AdeptPowers, item.Levels)!)
                .OrderBy(item => item.Identity.SourceId, StringComparer.Ordinal).ToArray();
            var spells = selections.Spells.Select(item => ProjectOption(item, authority.Spells, 1)!)
                .OrderBy(item => item.Identity.SourceId, StringComparer.Ordinal).ToArray();
            var forms = selections.ComplexForms.Select(item => ProjectOption(item, authority.ComplexForms, 1)!)
                .OrderBy(item => item.Identity.SourceId, StringComparer.Ordinal).ToArray();
            return CompletePhysicalTalent1279(root, physicalBefore1279, TryApplyEvaluatedGraph(root, prerequisite, attributes, talent!, tradition, stream,
                powers, spells, forms, selections, evaluated.MysticAdeptPowerPoints, instanceSeed, deltas, ref order));
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException
            or XmlException or OverflowException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Replays selected historical Magic against the distinct original/proposed
    /// attribute rows, then uses the ordinary source-effect compiler. The caller
    /// must admit the actual history, attribute/skill projections, current sources
    /// and owner separately. This mutates only its disposable projection tree;
    /// it does not authorize a save. instanceSeed is the admitted original review
    /// identity, not the selected witness digest, preserving existing instance IDs.
    /// </summary>
    internal static bool TryApplySelected(XElement root, CharacterCreationPrerequisiteDraft prerequisite,
        IReadOnlyList<CharacterCreationAttributeProjection> originalAttributes,
        IReadOnlyList<CharacterCreationAttributeProjection> proposedAttributes,
        IReadOnlyList<CharacterCreationSkillProjection> skills,
        IReadOnlyList<CharacterCreationSkillGroupProjection> skillGroups,
        CharacterCreationSelectedMagicAuthority witness,
        string instanceSeed, ICollection<CharacterCreationFinalizationDelta> deltas, ref int order)
    {
        try
        {
            var physicalBefore1279 = BeginPhysicalTalent1279(root);
            Require(CharacterCreationMagicResonanceDigest.IsCanonical(instanceSeed)
                && skills is not null && skillGroups is not null
                && skills.All(item => item is not null) && skillGroups.All(item => item is not null));
            var replay = CharacterCreationMagicResonanceService.EvaluateSelectedMagic(
                witness, prerequisite, originalAttributes, proposedAttributes);
            Require(replay.Outcome == CharacterCreationFoundationOutcomes.Success
                && replay.Value is { Proposed.Blockers.Count: 0 });
            var evaluated = replay.Value!.Proposed;
            ApplySkillGrants(root, prerequisite, skills, skillGroups);
            if (CharacterCreationFinalizationProjector.IsMundaneTalent(prerequisite))
                return CompletePhysicalTalent1279(root, physicalBefore1279, true);
            Require(CharacterCreationMagicResonanceFinalizationRules.TryProjectTalent(witness.Talent, out var talent));
            var selections = evaluated.Selections;
            var tradition = ProjectOption(selections.Tradition, witness.Traditions, 1);
            var stream = ProjectOption(selections.Stream, witness.Streams, 1);
            var powers = selections.AdeptPowers.Select(item => ProjectOption(item.Identity, witness.AdeptPowers, item.Levels)!)
                .OrderBy(item => item.Identity.SourceId, StringComparer.Ordinal).ToArray();
            var spells = selections.Spells.Select(item => ProjectOption(item, witness.Spells, 1)!)
                .OrderBy(item => item.Identity.SourceId, StringComparer.Ordinal).ToArray();
            var forms = selections.ComplexForms.Select(item => ProjectOption(item, witness.ComplexForms, 1)!)
                .OrderBy(item => item.Identity.SourceId, StringComparer.Ordinal).ToArray();
            return CompletePhysicalTalent1279(root, physicalBefore1279, TryApplyEvaluatedGraph(root, prerequisite, proposedAttributes, talent!, tradition, stream,
                powers, spells, forms, selections, evaluated.MysticAdeptPowerPoints, instanceSeed, deltas, ref order));
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException
            or XmlException or OverflowException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    private static CharacterCreationMagicResonanceOptionFinalizationSource? ProjectOption(
        CharacterCreationMagicResonanceOptionIdentity? identity,
        IReadOnlyList<CharacterCreationMagicResonanceCatalogOption> catalog, int levels)
    {
        if (identity is null) return null;
        Require(CharacterCreationMagicResonanceFinalizationRules.TryProjectOption(catalog, identity, levels, out var projected));
        return projected;
    }

    private sealed record CompiledPersonaGrant(XElement Root, string GearDigest);

    internal static bool IsCompiledPersonaGrant(XElement graph, XElement item)
        => item.Annotation<CompiledPersonaGrant>() is { } grant && grant.Root == graph
            && item.Parent == graph.Element("gears")
            && grant.GearDigest == CharacterCreationOwnedGearGraph1233.GraphDigest(item);

    private static bool TryApplyEvaluatedGraph(XElement root, CharacterCreationPrerequisiteDraft prerequisite,
        IReadOnlyList<CharacterCreationAttributeProjection> attributes,
        CharacterCreationMagicResonanceTalentFinalizationSource talent,
        CharacterCreationMagicResonanceOptionFinalizationSource? traditionSource,
        CharacterCreationMagicResonanceOptionFinalizationSource? streamSource,
        IReadOnlyList<CharacterCreationMagicResonanceOptionFinalizationSource> powers,
        IReadOnlyList<CharacterCreationMagicResonanceOptionFinalizationSource> spells,
        IReadOnlyList<CharacterCreationMagicResonanceOptionFinalizationSource> forms,
        CharacterCreationMagicResonanceSelections selections,
        CharacterCreationMysticAdeptPowerPointAllocation? purchasedPowerPoints,
        string instanceSeed, ICollection<CharacterCreationFinalizationDelta> deltas, ref int order)
    {
        if (purchasedPowerPoints is not null)
        {
            Set(root, "magsplitadept", purchasedPowerPoints.PowerPoints.ToString(CultureInfo.InvariantCulture));
            Set(root, "magsplitmagician", "0");
            CharacterCreationFinalizationProjector.AddDelta(deltas, ref order, "mystic-adept:power-points",
                CharacterCreationFinalizationDeltaKinds.MagicResonance, "magsplitadept", "0",
                purchasedPowerPoints.PowerPoints.ToString(CultureInfo.InvariantCulture),
                purchasedPowerPoints.KarmaCost, 0, purchasedPowerPoints.Policy.SourceAnchorIds);
        }
        Require(talent.Identity.TalentSelectionId == prerequisite.TalentSelection!.SelectionId
            && talent.Identity.TalentValue == prerequisite.TalentSelection.Value
            && Equal(talent.SourceNodeDigest, prerequisite.TalentSelection.PriorityChildNodeDigest)
            && talent.GrantedQualitySources!.Select(item => item.Reference)
                .SequenceEqual(prerequisite.TalentSelection.GrantedQualities, StringComparer.Ordinal));
        var flags = new HashSet<string>(StringComparer.Ordinal);
        var projectedQualities = new List<XElement>();
        var improvements = new List<XElement>();
        var projectedGear = new List<(XElement Saved, CharacterCreationTalentGearSource Source)>();
        foreach (var quality in talent.GrantedQualitySources!)
        {
            XElement definition = Parse(quality.CanonicalSourceXml, "quality");
            string id = CharacterCreationFinalizationProjector.StableGuid(
                $"heritage-quality:{quality.SourceId}:{quality.ForcedSelection}:{quality.SourceNodeDigest}:{instanceSeed}").ToString("D");
            string extra = CompileBonus(definition.Element("bonus"), quality.ForcedSelection,
                prerequisite.TalentSelection!.GrantPlan?.SkillGroups.Select(item => item.CanonicalName).ToArray() ?? [],
                quality, id, flags, improvements, projectedGear);
            Require(CharacterCreationLegacySourceProjector.TryBuildHeritageQualityInstance(quality, id, extra, out var saved));
            projectedQualities.Add(saved);
            CharacterCreationFinalizationProjector.AddDelta(deltas, ref order, "talent-quality:" + id,
                CharacterCreationFinalizationDeltaKinds.Quality, quality.SourceId, null, quality.Name,
                0, 0, quality.SourceAnchorIds, quality.Name);
        }
        foreach (var quality in talent.GrantedQualitySources!)
            CheckRestrictions(Parse(quality.CanonicalSourceXml, "quality"), root,
                projectedQualities, flags);
        foreach (var (attribute, flag) in new[] { ("MAG", "magenabled"), ("RES", "resenabled"), ("DEP", "depenabled") })
        {
            var actual = attributes.Where(item => item.AttributeId == attribute).ToArray();
            Require(actual.Length == 1 && actual[0].IsEnabled == flags.Contains(flag));
        }
        Container(root, "qualities").Add(projectedQualities);
        Container(root, "improvements").Add(improvements);
        XElement gears = Container(root, "gears");
        foreach (var (saved, gearSource) in projectedGear)
        {
            bool hasActiveCommlink = gears.Elements("gear").Any(item => Boolean(item, "active", false));
            if (!hasActiveCommlink && Scalar(saved, "canformpersona").Contains("Self", StringComparison.Ordinal))
                saved.Element("active")!.Value = "True";
            gears.Add(saved);
            // The grant is built from authenticated talent sources above. Only the
            // compiler can mark this exact occurrence before the inventory read.
            if (gearSource.SourceId == CharacterSheetOwnerGraph.LivingPersona5082.ToString("D"))
            {
                var definition = XElement.Parse(gearSource.CanonicalSourceXml);
                if (!definition.Elements("capacity").Any() && !definition.Elements("armorcapacity").Any()
                    && definition.Element("canformpersona")?.Value == "Self")
                    saved.AddAnnotation(new CompiledPersonaGrant(root, CharacterCreationOwnedGearGraph1233.GraphDigest(saved)));
            }
            CharacterCreationFinalizationProjector.AddDelta(deltas, ref order,
                "talent-gear:" + saved.Element("guid")!.Value,
                CharacterCreationFinalizationDeltaKinds.Gear, gearSource.SourceId, null, gearSource.Name,
                0, 0, gearSource.SourceAnchorIds, gearSource.Name);
        }
        foreach (string flag in flags)
        {
            Set(root, flag, "True");
            CharacterCreationFinalizationProjector.AddDelta(deltas, ref order, "talent-flag:" + flag,
                CharacterCreationFinalizationDeltaKinds.MagicResonance, flag, "False", "True", 0, 0, talent.SourceAnchorIds);
        }
        Require(traditionSource?.Identity == selections.Tradition
            && streamSource?.Identity == selections.Stream
            && !(traditionSource is not null && streamSource is not null));
        foreach (var tradition in new[] { traditionSource, streamSource }.OfType<CharacterCreationMagicResonanceOptionFinalizationSource>())
        {
            ApplyTradition(root, tradition, instanceSeed, deltas, ref order);
        }
        ApplyOptions(root, "spells", "spell", spells, selections.Spells, instanceSeed, deltas, ref order);
        ApplyOptions(root, "complexforms", "complexform", forms, selections.ComplexForms, instanceSeed, deltas, ref order);
        Require(powers.Count == selections.AdeptPowers.Count
            && powers.All(item => selections.AdeptPowers.Count(choice => choice.Identity == item.Identity
                && choice.Levels == item.Levels) == 1));
        ApplyOptions(root, "powers", "power", powers,
            selections.AdeptPowers.Select(item => item.Identity).ToArray(), instanceSeed, deltas, ref order);
        return true;
    }

    private static void ApplySkillGrants(XElement root, CharacterCreationPrerequisiteDraft prerequisite, CharacterCreationSkillsDraft skills)
    {
        Require(Equal(skills.PrerequisiteDraftDigest, prerequisite.DraftDigest)
            && skills.PrerequisiteDraftRevision == prerequisite.DraftRevision);
        ApplySkillGrants(root, prerequisite, skills.Skills, skills.SkillGroups);
    }

    private static void ApplySkillGrants(XElement root, CharacterCreationPrerequisiteDraft prerequisite,
        IReadOnlyList<CharacterCreationSkillProjection> skills,
        IReadOnlyList<CharacterCreationSkillGroupProjection> skillGroups)
    {
        var plan = prerequisite.TalentSelection!.GrantPlan;
        var active = plan?.ActiveSkills ?? [];
        Require(plan?.SkillGroups.All(item => item.BaseRating >= 0) ?? true);
        IReadOnlyList<CharacterCreationTalentSkillGroupGrantPlanEntry> groups =
            plan?.SkillGroups.Where(item => item.BaseRating > 0).ToArray() ?? [];
        Require((plan is null || Equal(plan.PlanDigest,
                CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(plan with { PlanDigest = string.Empty })))
            && active.Count == skills.Count(item => item.GrantedRating > 0)
            && groups.Count == skillGroups.Count(item => item.GrantedRating > 0));
        foreach (var skill in skills)
        {
            var grants = active.Where(item => item.SourceId == skill.SourceSkillId).ToArray();
            Require(grants.Length <= 1 && skill.GrantedRating == (grants.SingleOrDefault()?.BaseRating ?? 0));
            if (grants.Length == 0) continue;
            var grant = grants[0];
            Require(grant.ImprovementKind == CharacterCreationTalentGrantImprovementKinds.SkillBase
                && grant.CanonicalName == skill.Name && grant.TargetKind == "active-skill"
                && !skill.IsNativeLanguage && skill.Kind == CharacterCreationSkillKinds.Active
                && skill.Rating >= grant.BaseRating && skill.EffectiveRating == skill.Rating
                && skill.GroupRating >= 0 && skill.KarmaLevels >= 0
                && skill.GroupRating == (skillGroups.SingleOrDefault(group =>
                    group.MemberSkillSourceIds.Contains(skill.SourceSkillId, StringComparer.Ordinal))?.Rating ?? 0)
                && skill.PointCost == skill.Rating - grant.BaseRating - skill.GroupRating - skill.KarmaLevels
                    + (skill.SpecializationName is null || skill.KarmaSpecialization ? 0 : 1));
            Container(root, "improvements").Add(Improvement("SkillBase", skill.Name, "", "Heritage", grant.BaseRating));
        }
        foreach (var group in skillGroups)
        {
            var grants = groups.Where(item => item.CanonicalName == group.Name).ToArray();
            Require(grants.Length <= 1 && group.GrantedRating == (grants.SingleOrDefault()?.BaseRating ?? 0));
            if (grants.Length == 0) continue;
            var grant = grants[0];
            Require(grant.ImprovementKind == CharacterCreationTalentGrantImprovementKinds.SkillGroupBase
                && grant.TargetKind == "skill-group" && group.Rating >= grant.BaseRating
                && group.PointCost == group.Rating - grant.BaseRating
                && group.MemberSkillSourceIds.Order(StringComparer.Ordinal).SequenceEqual(grant.MemberSkillSourceIds.Order(StringComparer.Ordinal)));
            Container(root, "improvements").Add(Improvement("SkillGroupBase", group.Name, "", "Heritage", grant.BaseRating));
        }
    }

    private sealed record SpecificSkillGrant(string Name, int Bonus, string Condition, bool AddsToRating);

    // One parser for saved improvements and the bounded completion consumer.
    // A dice-only modifier changes a roll, not purchased ranks or their price.
    private static SpecificSkillGrant ReadSpecificSkillGrant(XElement effect)
    {
        Require(effect.Name == "specificskill" && !effect.HasAttributes
            && effect.Elements().All(item => item.Name.LocalName is "name" or "bonus" or "condition" or "applytorating")
            && !effect.Nodes().OfType<XText>().Any(item => !string.IsNullOrWhiteSpace(item.Value)));
        string skillName = Scalar(effect, "name");
        string condition = Scalar(effect, "condition");
        Require(!string.IsNullOrWhiteSpace(skillName)
            && int.TryParse(Scalar(effect, "bonus"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _));
        return new(skillName, int.Parse(Scalar(effect, "bonus"), CultureInfo.InvariantCulture),
            condition, Boolean(effect, "applytorating", false));
    }

    internal static bool IsDiceOnlySkillGrant(XElement effect)
    {
        try { return !ReadSpecificSkillGrant(effect).AddsToRating; }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException
            or XmlException or OverflowException or FormatException or ArgumentException) { return false; }
    }

    private sealed record DiceOnlyCategoryGrant(string Name, int Bonus, string Condition);

    private static DiceOnlyCategoryGrant ReadDiceOnlySkillCategoryGrant(XElement effect)
    {
        Require(effect.Name == "skillcategory" && !effect.HasAttributes
            && effect.Elements().All(item => item.Name == "name" || item.Name == "bonus"
                || item.Name == "condition" || item.Name == "applytorating")
            && !effect.Nodes().OfType<XText>().Any(item => !string.IsNullOrWhiteSpace(item.Value)));
        string name = Scalar(effect, "name");
        string condition = Scalar(effect, "condition");
        Require(!string.IsNullOrWhiteSpace(name) && name == name.Trim()
            && int.TryParse(Scalar(effect, "bonus"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)
            && !Boolean(effect, "applytorating", false));
        return new(name, int.Parse(Scalar(effect, "bonus"), CultureInfo.InvariantCulture), condition);
    }

    // Admission can recognize this bounded dice-only grammar without accepting
    // rating grants, exclusions, expressions or unknown source parameters.
    internal static bool IsDiceOnlySkillCategoryGrant(XElement effect)
    {
        try { _ = ReadDiceOnlySkillCategoryGrant(effect); return true; }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or XmlException
            or OverflowException or FormatException or ArgumentException)
        { return false; }
    }

    internal static bool IsLiteralDefenseTestPenalty(XElement effect)
        => effect.Name == "defensetest" && !effect.HasAttributes && !effect.HasElements
            && int.TryParse(effect.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value)
            && value < 0;

    // Shared by the ordinary effect compiler and the Contacts/Lifestyles
    // independence proof. This literal operation emits only a spell constraint;
    // it supplies no prompt choice, attribute, contact or lifestyle cost effect.
    internal static bool IsLiteralSpellDescriptorLimit(XElement effect)
        => effect.Name == "limitspelldescriptor" && !effect.HasAttributes
            && !effect.HasElements && !string.IsNullOrWhiteSpace(effect.Value);

    internal static string CompileBonus(XElement? bonus, string forced, IReadOnlyList<string> chosenGroups,
        CharacterCreationTalentQualitySource quality, string id, HashSet<string> flags, List<XElement> improvements,
        List<(XElement Saved, CharacterCreationTalentGearSource Source)> gears,
        CharacterCreationTalentRestrictionPlan? restrictions = null, bool retainUnresolvedDefensePenalty = false)
    {
        string extra = string.Empty;
        // This opt-in retains an unhandled source channel on the saved quality;
        // it must never accept a detached or substituted bonus. The sheet owner
        // graph reports its existing typed unresolved modifier, not a fake row.
        if (retainUnresolvedDefensePenalty)
            Require(CharacterCreationTalentQualitySourceRules.IsValidSource(quality)
                && XElement.DeepEquals(bonus, Parse(quality.CanonicalSourceXml, "quality").Element("bonus")));
        if (restrictions is not null)
            Require(CharacterCreationTalentRestrictionAuthority.HasPairedPrompts(quality)
                && restrictions.QualitySourceId == quality.SourceId
                && restrictions.QualitySourceNodeDigest == quality.SourceNodeDigest
                && XElement.DeepEquals(bonus, Parse(quality.CanonicalSourceXml, "quality").Element("bonus")));
        if (bonus is null) { Require(forced.Length == 0); return extra; }
        Require(bonus.Attributes().All(item => item.Name == "useselected" && bool.TryParse(item.Value, out _)));
        Require(!bonus.Nodes().OfType<XText>().Any(item => !string.IsNullOrWhiteSpace(item.Value)));
        bool useSelected = bonus.Attribute("useselected") is not { } useSelectedAttribute || bool.Parse(useSelectedAttribute.Value);
        bool usedForced = false;
        int gearIndex = 0;
        foreach (XElement effect in bonus.Elements())
        {
            Require(effect.Name.Namespace == XNamespace.None && (!effect.HasAttributes
                || effect.Name == "unlockskills" && effect.Attributes().Count() == 1 && effect.Attribute("name") is not null));
            switch (effect.Name.LocalName)
            {
                case "notoriety":
                    Require(!effect.HasElements && int.TryParse(effect.Value, NumberStyles.AllowLeadingSign,
                        CultureInfo.InvariantCulture, out _));
                    improvements.Add(Improvement("Notoriety", string.Empty, id, "Quality",
                        int.Parse(effect.Value, CultureInfo.InvariantCulture)));
                    break;
                case "blockskillcategorydefaulting":
                    Require(!effect.HasElements && !string.IsNullOrWhiteSpace(effect.Value));
                    improvements.Add(Improvement("BlockSkillCategoryDefault", effect.Value, id, "Quality"));
                    break;
                case "addgear":
                    Require(forced.Length == 0 && quality.GrantedGearSources is not null
                        && gearIndex < quality.GrantedGearSources.Count);
                    var gearSource = quality.GrantedGearSources[gearIndex++];
                    Require(Scalar(effect, "name") == gearSource.Name && Scalar(effect, "category") == gearSource.Category);
                    string gearId = CharacterCreationFinalizationProjector.StableGuid(
                        $"talent-gear:{id}:{gearSource.SourceId}:{gearSource.SourceNodeDigest}:{gearIndex}").ToString("D");
                    Require(CharacterCreationLegacySourceProjector.TryBuildGrantedGearInstance(gearSource, gearId, id, out var gear));
                    gears.Add((gear, gearSource));
                    improvements.Add(Improvement("Gear", gearId, id, "Quality"));
                    break;
                case "specificskill":
                    var parsedSkill = ReadSpecificSkillGrant(effect);
                    XElement skillBonus = Improvement("Skill", parsedSkill.Name, id, "Quality", parsedSkill.Bonus);
                    skillBonus.Element("condition")!.Value = parsedSkill.Condition;
                    skillBonus.Element("addtorating")!.Value = parsedSkill.AddsToRating ? "1" : "0";
                    improvements.Add(skillBonus);
                    break;
                case "skillcategory":
                    var parsedCategory = ReadDiceOnlySkillCategoryGrant(effect);
                    XElement categoryBonus = Improvement("SkillCategory", parsedCategory.Name, id, "Quality", parsedCategory.Bonus);
                    categoryBonus.Element("condition")!.Value = parsedCategory.Condition;
                    improvements.Add(categoryBonus);
                    break;
                case "defensetest":
                    Require(retainUnresolvedDefensePenalty && IsLiteralDefenseTestPenalty(effect));
                    // This legacy source has no DefenseTest improvement type or
                    // dispatcher. Preserve the source bonus on the saved quality:
                    // CharacterSheetOwnerGraph reports its typed unresolved defense
                    // penalty once and blocks defense actions. Never persist an
                    // invented row or turn this penalty into Dodge or a Karma cost.
                    break;
                case "enableattribute":
                    Require(effect.Elements().Count() == 1 && effect.Element("name") is not null);
                    string attribute = Scalar(effect, "name").ToUpperInvariant();
                    string flag = attribute switch { "MAG" => "magenabled", "RES" => "resenabled", "DEP" => "depenabled", _ => "" };
                    Require(flag.Length > 0 && flags.Add(flag));
                    improvements.Add(Improvement("Attribute", attribute, id, "Quality", 0, "enableattribute", 0));
                    break;
                case "enabletab":
                    Require(effect.Elements().Any() && effect.Elements().All(item => item.Name == "name" && !item.HasAttributes && !item.HasElements));
                    foreach (XElement name in effect.Elements())
                    {
                        string tab = name.Value.ToLowerInvariant();
                        string value = tab switch { "magician" => "Magician", "adept" => "Adept", "technomancer" => "Technomancer", _ => "" };
                        Require(value.Length > 0 && flags.Add(tab));
                        improvements.Add(Improvement("SpecialTab", value, id, "Quality", 0, "enabletab", 0));
                    }
                    break;
                case "unlockskills" when effect.Attribute("name") is { } named:
                    Require(effect.Attributes().Count() == 1 && !effect.HasElements && effect.Value == "Name"
                        && !string.IsNullOrWhiteSpace(named.Value) && named.Value == named.Value.Trim());
                    var namedUnlock = Improvement("SpecialSkills", "Name", id, "Quality");
                    namedUnlock.SetElementValue("target", named.Value);
                    improvements.Add(namedUnlock);
                    break;
                case "unlockskills":
                    // Aspected Priority B/C/D pushes the explicit group choice into
                    // the legacy unlock prompt, including D's selection-only rating zero.
                    Require(CharacterCreationSkillsAccessRules.TryChooseUnlock(effect, chosenGroups, forced, out string chosen));
                    if (forced.Length > 0) { Require(forced == chosen); usedForced = true; }
                    improvements.Add(Improvement("SpecialSkills", chosen, id, "Quality"));
                    break;
                case "limitspelldescriptor":
                    // Native literal operation: no prompt transport and no SelectedValue.
                    Require(IsLiteralSpellDescriptorLimit(effect));
                    improvements.Add(Improvement("LimitSpellDescriptor", effect.Value, id, "Quality"));
                    break;
                case "blockspelldescriptor":
                    Require(!effect.HasElements && !string.IsNullOrWhiteSpace(effect.Value));
                    improvements.Add(Improvement("BlockSpellDescriptor", effect.Value, id, "Quality"));
                    if (useSelected) extra = effect.Value;
                    break;
                case "limitspellcategory":
                    Require(!effect.HasElements);
                    if (string.IsNullOrWhiteSpace(effect.Value))
                    {
                        Require(restrictions is not null);
                        improvements.Add(Improvement("LimitSpellCategory", restrictions!.Spell.Value, id, "Quality"));
                        // Legacy's prompted spell category does not set SelectedValue.
                    }
                    else
                    {
                        improvements.Add(Improvement("LimitSpellCategory", effect.Value, id, "Quality"));
                        if (useSelected) extra = effect.Value;
                    }
                    break;
                case "limitspiritcategory":
                    Require(!effect.HasElements && string.IsNullOrWhiteSpace(effect.Value) && restrictions is not null);
                    improvements.Add(Improvement("LimitSpiritCategory", restrictions!.Spirit.Name, id, "Quality"));
                    if (useSelected) extra = extra.Length == 0 ? restrictions.Spirit.Name : extra + ", " + restrictions.Spirit.Name;
                    break;
                case "pathogencontactresist":
                case "pathogeningestionresist":
                case "pathogeninhalationresist":
                case "pathogeninjectionresist":
                case "toxincontactresist":
                case "toxiningestionresist":
                case "toxininhalationresist":
                case "toxininjectionresist":
                    Require(effect.Name.Namespace == XNamespace.None && !effect.HasElements
                        && int.TryParse(effect.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int resistance)
                        && resistance >= 0);
                    string resistanceType = effect.Name.LocalName switch
                    {
                        "pathogencontactresist" => "PathogenContactResist",
                        "pathogeningestionresist" => "PathogenIngestionResist",
                        "pathogeninhalationresist" => "PathogenInhalationResist",
                        "pathogeninjectionresist" => "PathogenInjectionResist",
                        "toxincontactresist" => "ToxinContactResist",
                        "toxiningestionresist" => "ToxinIngestionResist",
                        "toxininhalationresist" => "ToxinInhalationResist",
                        _ => "ToxinInjectionResist"
                    };
                    improvements.Add(Improvement(resistanceType, string.Empty, id, "Quality",
                        int.Parse(effect.Value, CultureInfo.InvariantCulture)));
                    break;
                default:
                    // Ordinary native costs share the selected-quality source grammar and
                    // percentage convention. Bounds/conditions/precedence remain guarded.
                    Require(CharacterCreationLegacySourceProjector.TryCompileCurrentSkillEffects(
                        new XElement("quality", new XElement("bonus", new XElement(effect))), false, out var compiled)
                        && compiled.Count == 1);
                    var cost = compiled[0];
                    Require(CharacterCreationSkillKarmaModifierRules.IsSupportedType(cost.Type)
                        && cost.Minimum == 0 && cost.Maximum == 0 && cost.Condition.Length == 0
                        && string.IsNullOrEmpty(cost.Unique));
                    var native = Improvement(cost.Type, cost.Target, id, "Quality");
                    native.Element("val")!.Value = cost.Value.ToString(CultureInfo.InvariantCulture);
                    improvements.Add(native);
                    break;
            }
        }
        Require((forced.Length == 0 || usedForced) && gearIndex == (quality.GrantedGearSources?.Count ?? 0));
        return extra;
    }

    internal static void CheckRestrictions(XElement definition, XElement root, IReadOnlyList<XElement> granted,
        IReadOnlySet<string> flags, bool checkRequiredQualities = false)
    {
        // A duplicate or namespace lookalike must not hide an unexecuted clause.
        var restrictionNodes = definition.Elements().Where(item => item.Name.LocalName is "required" or "forbidden").ToArray();
        Require(restrictionNodes.All(item => item.Name.Namespace == XNamespace.None)
            && restrictionNodes.GroupBy(item => item.Name).All(group => group.Count() == 1));
        var requirements = definition.Elements("required").ToArray();
        if (requirements.Length != 0)
        {
            // Only the Life Modules reverse check opts into this literal form.
            // Re-evaluate against the current complete graph, including newly
            // granted racial/talent qualities. Never skip a prerequisite merely
            // because an earlier module plan admitted it.
            Require(checkRequiredQualities && requirements.Length == 1);
            XElement required = requirements[0];
            Require(!required.HasAttributes && required.Elements().Count() == 1
                && required.Element("oneof") is not null);
            XElement alternatives = required.Element("oneof")!;
            Require(!alternatives.HasAttributes && alternatives.HasElements
                && alternatives.Elements().All(item => item.Name == "quality"
                    && !item.HasAttributes && !item.HasElements
                    && !string.IsNullOrWhiteSpace(item.Value) && item.Value == item.Value.Trim())
                && required.Nodes().Concat(alternatives.Nodes()).All(item => item is XElement or XComment
                    || item is XText text && string.IsNullOrWhiteSpace(text.Value)));
            Require(alternatives.Elements().Any(condition =>
                (root.Element("qualities")?.Elements("quality") ?? []).Concat(granted).Any(item =>
                    item.Element("name")?.Value == condition.Value || item.Element("sourceid")?.Value == condition.Value)));
        }
        XElement? forbidden = definition.Element("forbidden");
        if (forbidden is null) return;
        Require(!forbidden.HasAttributes && forbidden.Elements().Count() == 1 && forbidden.Element("oneof") is not null);
        XElement oneOf = forbidden.Element("oneof")!;
        Require(!oneOf.HasAttributes && oneOf.HasElements
            && forbidden.Nodes().Concat(oneOf.Nodes()).All(item => item is XElement or XComment
                || item is XText text && string.IsNullOrWhiteSpace(text.Value))
            && oneOf.Elements().Select(item => (item.Name, item.Value)).Distinct().Count() == oneOf.Elements().Count());
        foreach (XElement condition in oneOf.Elements())
        {
            Require(condition.Name.Namespace == XNamespace.None && !condition.HasAttributes && !condition.HasElements);
            if (condition.Name == "quality")
            {
                Require(!string.IsNullOrWhiteSpace(condition.Value) && condition.Value == condition.Value.Trim());
                Require(!(root.Element("qualities")?.Elements("quality") ?? []).Concat(granted).Any(item =>
                    item.Element("name")?.Value == condition.Value || item.Element("sourceid")?.Value == condition.Value));
            }
            else
            {
                Require(condition.Name.LocalName is "magenabled" or "resenabled" or "depenabled"
                    && string.IsNullOrWhiteSpace(condition.Value) && !flags.Contains(condition.Name.LocalName));
            }
        }
    }

    internal static void ApplyTradition(XElement root, CharacterCreationMagicResonanceOptionFinalizationSource tradition,
        string digest, ICollection<CharacterCreationFinalizationDelta> deltas, ref int order)
    {
        Require(!root.Elements("tradition").Any());
        XElement saved = ProjectTradition(tradition, digest, out XElement node);
        root.Add(saved);
        SelectionDelta(deltas, ref order, tradition);
        CharacterCreationCompiledSourceTrace.Observe(tradition, node, saved, digest);
    }

    // Pure native saved-shape projection shared by the writer and read compiler.
    // It creates no receipt, trace observation, character mutation or persistence authority.
    internal static XElement ProjectTradition(CharacterCreationMagicResonanceOptionFinalizationSource tradition,
        string digest, out XElement node)
    {
        node = OptionSource(tradition, "tradition");
        Require(Scalar(node, "drain").Length > 0);
        Require(CharacterTraditionSpiritFormRules.TryRead(node, out string spiritForm));
        string kind = tradition.Identity.Kind == CharacterCreationMagicResonanceKinds.Stream ? "RES" : "MAG";
        var spirits = node.Element("spirits");
        Require(spirits is null || !spirits.HasAttributes && spirits.Elements().All(item =>
            item.Name.LocalName is "spirit" or "spiritcombat" or "spiritdetection" or "spirithealth" or "spiritillusion" or "spiritmanipulation"
            && !item.HasElements && !item.HasAttributes));
        XElement saved = Identity("tradition", tradition, digest);
        saved.Add(new XElement("traditiontype", kind), new XElement("extra"),
            new XElement("spiritform", spiritForm), new XElement("drain", Scalar(node, "drain")),
            new XElement("source", tradition.SourceBook), new XElement("page", tradition.Page));
        foreach (string field in new[] { "spiritcombat", "spiritdetection", "spirithealth", "spiritillusion", "spiritmanipulation" })
            saved.Add(new XElement(field, spirits is null ? string.Empty : Scalar(spirits, field)));
        saved.Add(new XElement("spirits", spirits?.Elements("spirit").Select(item => item.Value)
            .Distinct(StringComparer.Ordinal).Select(value => new XElement("spirit", value))), new XElement("bonus"));
        return saved;
    }

    internal static void ApplyOptions(XElement root, string container, string itemName,
        IReadOnlyList<CharacterCreationMagicResonanceOptionFinalizationSource> sources,
        IReadOnlyList<CharacterCreationMagicResonanceOptionIdentity> selections, string digest,
        ICollection<CharacterCreationFinalizationDelta> deltas, ref int order)
    {
        Require(sources.Count == selections.Count && selections.Distinct().Count() == selections.Count
            && sources.Select(item => item.Identity).OrderBy(item => item.SourceId, StringComparer.Ordinal)
                .SequenceEqual(selections.OrderBy(item => item.SourceId, StringComparer.Ordinal)));
        XElement collection = Container(root, container);
        Require(!collection.HasElements && !collection.HasAttributes && string.IsNullOrWhiteSpace(collection.Value));
        foreach (var source in sources)
        {
            XElement node = OptionSource(source, itemName);
            XElement saved = Identity(itemName, source, digest);
            if (itemName == "spell")
            {
                foreach (string field in new[] { "category", "type", "range", "damage", "duration", "dv", "useskill" })
                    saved.Add(new XElement(field, Scalar(node, field)));
                saved.Add(new XElement("descriptors", Scalar(node, "descriptor")));
                foreach (string field in new[] { "limited", "extended", "customextended", "alchemical", "freebonus", "barehandedadept" })
                    saved.Add(new XElement(field, "False"));
                saved.Add(new XElement("improvementsource", "Spell"), new XElement("grade", 0));
            }
            else if (itemName == "power")
            {
                Require(CharacterCreationAdeptPowerSourceRules.IsUndiscountedPayloadSupported(node, source.AdeptSkillSourceXml)
                    && CharacterCreationAdeptPowerSourceRules.TryReadMaximumLevels(node, out _, out _));
                CharacterCreationAdeptPowerSourceRules.TryReadMaximumLevels(node, out _, out int savedMaximum);
                saved.Add(new XElement("pointsperlevel", Scalar(node, "points")),
                    new XElement("adeptway", Scalar(node, "adeptway", "0")), new XElement("action", Scalar(node, "action")),
                    new XElement("rating", source.Levels), new XElement("extrapointcost", 0),
                    new XElement("levels", Boolean(node, "levels", false) ? "True" : "False"),
                    // Chummer5 Power.Create reads maxlevel(s), not source limit.
                    new XElement("maxlevels", savedMaximum), new XElement("discounted", "False"),
                    new XElement("discountedgeas", "False"), new XElement("bonussource"), new XElement("freepoints", 0),
                    node.Element("bonus") is { } bonus ? new XElement(bonus) : new XElement("bonus"),
                    node.Element("adeptwayrequires") is { } requirements
                        ? new XElement(requirements) : new XElement("adeptwayrequires"), new XElement("enhancements"));
                Require(CharacterCreationAdeptPowerSourceRules.TryCompileUndiscountedEffects(node, source.Levels,
                    out var effects, source.AdeptSkillSourceXml));
                XElement improvements = Container(root, "improvements");
                Require(!improvements.HasAttributes
                    && !improvements.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)));
                foreach (var effect in effects)
                    improvements.Add(Improvement(effect.Type, effect.Target, Scalar(saved, "guid"), "Power", effect.Value));
            }
            else
            {
                foreach (string field in new[] { "useskill", "target", "duration", "fv" }) saved.Add(new XElement(field, Scalar(node, field)));
                saved.Add(new XElement("grade", 0));
            }
            saved.Add(new XElement("extra"), new XElement("source", source.SourceBook), new XElement("page", source.Page),
                new XElement("notes"), new XElement("notesColor", "#000000"));
            collection.Add(saved);
            SelectionDelta(deltas, ref order, source);
            CharacterCreationCompiledSourceTrace.Observe(source, node, saved, digest);
        }
    }

    private static XElement OptionSource(CharacterCreationMagicResonanceOptionFinalizationSource source, string name)
    {
        Require(Equal(source.ProjectionDigest, CharacterCreationMagicResonanceFinalizationRules.ComputeOptionProjectionDigest(source))
            && Equal(source.CanonicalSourceXmlDigest, CharacterCreationMagicResonanceDigest.ComputeUtf8(source.CanonicalSourceXml)));
        XElement node = Parse(source.CanonicalSourceXml, name);
        Require(Guid.TryParseExact(Scalar(node, "id"), "D", out Guid id) && id.ToString("D") == source.Identity.SourceId
            && Scalar(node, "name") == source.Name && Scalar(node, "source") == source.SourceBook && Scalar(node, "page") == source.Page);
        string[] allowed = name switch
        {
            "tradition" => ["id", "name", "drain", "source", "page", "spirits", "spiritform", "bonus"],
            "power" => ["id", "name", "points", "levels", "limit", "source", "page", "action", "adeptway", "adeptwayrequires", "bonus", "maxlevel", "maxlevels"],
            "spell" => ["id", "name", "page", "source", "category", "damage", "descriptor", "duration", "dv", "range", "type", "useskill", "bonus"],
            "complexform" => ["id", "name", "target", "duration", "fv", "source", "page", "bonus"],
            _ => []
        };
        Require(node.Elements().All(item => allowed.Contains(item.Name.LocalName, StringComparer.Ordinal)
            && !item.HasAttributes && (item.Name == "spirits" || name == "power"
                && (item.Name == "adeptwayrequires" || item.Name == "bonus") || !item.HasElements)));
        if (name != "power") Require(Scalar(node, "bonus").Length == 0);
        if (name == "power") Require(CharacterCreationAdeptPowerSourceRules.IsUndiscountedPayloadSupported(node, source.AdeptSkillSourceXml));
        return node;
    }

    private static XElement Parse(string xml, string name)
    {
        using var input = new StringReader(xml);
        using XmlReader reader = XmlReader.Create(input, new XmlReaderSettings
        { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1_048_576 });
        XElement root = XElement.Load(reader);
        Require(root.Name == name && !root.HasAttributes
            && !root.DescendantNodes().OfType<XProcessingInstruction>().Any()
            && root.DescendantsAndSelf().All(item => item.Name.Namespace == XNamespace.None)
            && root.Elements().GroupBy(item => item.Name).All(group => group.Count() == 1));
        return root;
    }

    private static XElement Identity(string name, CharacterCreationMagicResonanceOptionFinalizationSource source, string digest) =>
        new(name, new XElement("sourceid", source.Identity.SourceId),
            new XElement("guid", CharacterCreationFinalizationProjector.StableGuid($"{name}:{source.Identity.SourceId}:{source.SourceNodeDigest}:{digest}")),
            new XElement("name", source.Name));

    private static void SelectionDelta(ICollection<CharacterCreationFinalizationDelta> deltas, ref int order,
        CharacterCreationMagicResonanceOptionFinalizationSource source) =>
        CharacterCreationFinalizationProjector.AddDelta(deltas, ref order, source.Identity.Kind + ":" + source.Identity.SourceId,
            CharacterCreationFinalizationDeltaKinds.MagicResonance, source.Identity.SourceId, null,
            source.Name + (source.Levels > 1 ? " × " + source.Levels.ToString(CultureInfo.InvariantCulture) : string.Empty),
            0, 0, source.SourceAnchorIds, source.Name);

    internal static XElement Improvement(string type, string name, string sourceName, string source,
        int value = 0, string unique = "", int rating = 1) => new("improvement",
        new XElement("target"), unique.Length == 0 ? null : new XElement("unique", unique),
        new XElement("improvedname", name), new XElement("sourcename", sourceName),
        new XElement("min", 0), new XElement("max", 0), new XElement("aug", 0), new XElement("augmax", 0),
        new XElement("val", value), new XElement("rating", rating), new XElement("exclude"), new XElement("condition"),
        new XElement("improvementttype", type), new XElement("improvementsource", source),
        new XElement("custom", "False"), new XElement("customname"), new XElement("customid"), new XElement("customgroup"),
        new XElement("addtorating", "0"), new XElement("enabled", "1"), new XElement("order", "0"),
        new XElement("notes"), new XElement("notesColor", "#000000"));

    private static XElement Container(XElement root, string name)
    {
        XElement[] matches = root.Elements(name).ToArray();
        Require(matches.Length <= 1);
        if (matches.Length == 1) return matches[0];
        XElement created = new(name);
        root.Add(created);
        return created;
    }

    private static void Set(XElement root, string name, string value) => Container(root, name).Value = value;
    private static string Scalar(XElement root, string name, string fallback = "")
    {
        XElement[] matches = root.Elements(name).ToArray();
        Require(matches.Length <= 1 && matches.All(item => !item.HasElements && !item.HasAttributes));
        return matches.SingleOrDefault()?.Value ?? fallback;
    }
    private static bool Boolean(XElement root, string name, bool fallback)
    {
        string text = Scalar(root, name, fallback ? "True" : "False");
        Require(bool.TryParse(text, out bool value));
        return value;
    }
    private static bool Equal(string a, string b) => CharacterCreationMagicResonanceDigest.EqualsFixedTime(a, b);
    private static void Require([DoesNotReturnIf(false)] bool valid)
    {
        if (!valid) throw new InvalidDataException("Awakened saved graph is unresolved or inconsistent.");
    }
}
