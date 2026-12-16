using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal static class CharacterCreationPhysicalInitiative886
{
    internal const string Blocker = "physical-initiative-graph-unresolved";

    internal static bool Matches(CharacterCreationPhysicalInitiativeAuthority? authority, CharacterCreationPrerequisiteDraft draft)
        => authority is { RulesetId: "sr5", Semantics: CharacterCreationPhysicalInitiativeAuthority.SemanticsV1, Metatype: not null }
            && draft.HeritageSelection is { } heritage
            && CharacterCreationHeritageGraph832.HasValidIdentity(heritage.Kind, heritage.MetatypeSourceId,
                heritage.MetavariantSourceId, heritage.MetatypeName, heritage.MetavariantName)
            && CharacterCreationFinalizationDigest.IsCanonical(authority.ProfileInputsDigest)
            && CharacterCreationFinalizationDigest.IsCanonical(authority.MetatypesInputsDigest)
            && CharacterCreationFinalizationDigest.IsCanonical(authority.MetatypeSourceNodeDigest)
            && !string.IsNullOrEmpty(authority.MetatypeObligationId)
            && authority.PrerequisiteDraftDigest == draft.DraftDigest
            && authority.SettingsProfileId == draft.SettingsProfileId
            && authority.MetatypeSourceId == heritage.MetatypeSourceId
            && authority.MetatypeSourceNodeDigest == heritage.MetatypeSourceNodeDigest
            && authority.Metatype.Minimum >= 0 && authority.Metatype.Minimum <= authority.Metatype.Maximum
            && authority.Metatype.Maximum <= authority.Metatype.AugmentedMaximum
            && authority.Metatype.MinimumDiceFallback is >= 0 and <= 99 && authority.MaximumDice >= 0;

    internal static bool TryInitialize(XElement root, CharacterCreationPrerequisiteDraft draft,
        CharacterCreationPhysicalInitiativeAuthority? authority)
    {
        if (!Matches(authority, draft) || !bool.TryParse(Scalar(root, "created"), out bool created) || created) return false;
        // Creation initializes the persisted base exactly once; a preexisting operative
        // scalar must agree. Never overwrite an imported choice or store improved dice.
        var saved = root.Elements().Where(n => n.Name.LocalName == "initiativedice").ToArray();
        if (saved.Length > 1 || saved.Length == 1 && (saved[0].Name != "initiativedice"
            || Integer(root, "initiativedice") != authority!.BaseDice)) return false;
        if (saved.Length == 0) root.Add(new XElement("initiativedice", authority!.BaseDice));
        return true;
    }

    internal static CharacterPhysicalInitiativeProjection Evaluate(XElement root,
        CharacterCreationPhysicalInitiativeAuthority authority,
        CharacterCreationLoadoutCompletionProjection? loadout = null, string? loadoutInstanceSeed = null,
        IReadOnlyList<XElement>? nonPhysicalEffects1249 = null,
        CharacterCreationOriginalInventory3475? originalLoadout3478 = null,
        CharacterCreationPrerequisiteDraft? racialDraft718 = null)
    {
        if (root.Name != "character" || authority.RulesetId != "sr5" || authority.Semantics != CharacterCreationPhysicalInitiativeAuthority.SemanticsV1
            || !bool.TryParse(Scalar(root, "created"), out bool created)
            || Integer(root, "initiativedice") != authority.BaseDice) throw Invalid();
        var improvements = One(root, "improvements") ?? throw Invalid();
        if (improvements.HasAttributes || improvements.Elements().Any(n => n.Name != "improvement")) throw Invalid();
        if (!CharacterCreationAwakenedLegacyProjector.TryReadPhysicalTalent1279(root, out var talentRows1279)) throw Invalid();
        if (racialDraft718 is not null && !Matches(authority, racialDraft718)) throw Invalid();
        XElement[] racialEffects718 = racialDraft718 is null ? [] : MatchRacialEffects718(root, racialDraft718);
        var matrixEffects = CharacterCreationMatrixInitiative.ConsumedEffects(root, created);
        foreach (var row in improvements.Elements())
        {
            string type = Scalar(row, "improvementttype");
            // Explicit admitted channels only. Attribute/CM/augmentation/suppression
            // shapes need their complete consumer; unknown types never become zero.
            if (type is not ("Initiative" or "InitiativeDice" or "InitiativeDiceAdd"
                    or "Ambidextrous" or "FriendsInHighPlaces" or "Erased" or "Overclocker"
                    or "LifestyleCost" or "BasicLifestyleCost" or "TrustFund"
                    or "StreetCredMultiplier" or "StreetCred" or "Notoriety" or "PublicAwareness")
                && !CharacterCreationSkillKarmaModifierRules.IsSupportedType(type)
                && !matrixEffects.Contains(row)
                && !talentRows1279.Contains(row)
                && !racialEffects718.Any(executed => XNode.DeepEquals(executed, row))
                && nonPhysicalEffects1249?.Any(executed => XNode.DeepEquals(executed, row)) != true) throw Invalid();
        }
        foreach (string name in new[] { "cyberwares", "biowares", "drugs" })
            if (One(root, name)?.HasElements == true) throw Invalid();
        ValidatePlainLoadoutArmor(root, loadout, loadoutInstanceSeed, originalLoadout3478);
        if (!bool.TryParse(Scalar(root, "ai", "False"), out bool ai) || ai) throw Invalid();
        int reaction = Attribute(root, "REA"), intuition = Attribute(root, "INT");
        int physical = Integer(root, "physicalcmfilled", 0), stun = Integer(root, "stuncmfilled", 0);
        if (physical < 0 || stun < 0) throw Invalid();
        // Default unmodified condition monitors. Unsupported threshold/monitor effects
        // are refused above; the source authority refuses encumbrance wound profiles.
        int physicalMaximum = checked(8 + (Attribute(root, "BOD") + 1) / 2);
        int stunMaximum = checked(8 + (Attribute(root, "WIL") + 1) / 2);
        int wound = -Math.Min(physical, physicalMaximum) / 3 - Math.Min(stun, stunMaximum) / 3;
        int initiative = Channel(root, "Initiative", created);
        int dice = Channel(root, "InitiativeDice", created);
        int additive = Channel(root, "InitiativeDiceAdd", created);
        return new(Math.Max(0, checked(reaction + intuition + wound + initiative)),
            Math.Min(authority.MaximumDice, checked(authority.BaseDice + dice + additive)),
            authority.BaseDice, reaction, intuition, wound, initiative, dice, additive, created,
            CharacterCreationFinalizationDigest.Compute(authority),
            CharacterCreationFinalizationDigest.Compute(improvements.ToString(SaveOptions.DisableFormatting)));
    }

    // Re-execute only the selected racial compilers. Reach, natural armor and
    // the supported racial quality effects do not change physical initiative;
    // their type names alone are never evidence that a saved row is harmless.
    internal static XElement[] MatchRacialEffects718(XElement root, CharacterCreationPrerequisiteDraft draft)
    {
        if (draft.BuildMethod is not (CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen)
            || draft.HeritageSelection is not { } heritage
            || !CharacterCreationFinalizationDigest.IsCanonical(draft.DraftDigest)
            || !CharacterCreationFinalizationDigest.IsCanonical(heritage.PriorityChildNodeDigest)
            || !CharacterCreationFinalizationDigest.IsCanonical(heritage.MetatypeSourceNodeDigest)
            || !CharacterCreationHeritageGraph832.HasValidIdentity(heritage.Kind, heritage.MetatypeSourceId,
                heritage.MetavariantSourceId, heritage.MetatypeName, heritage.MetavariantName)
            || !CharacterCreationPriorityRacialQualities.MatchesVariantGrantContext(heritage.RacialGrantMetatype,
                heritage.MetatypeSourceId, heritage.MetavariantSourceId, heritage.MetatypeName, heritage.MetavariantName)
            || heritage.BaseBonuses is { ConditionOverflow5497: not null } or { InnateMagic9115: not null }
                or { CritterTab9115: not null }) throw Invalid();
        foreach (var (field, value) in new[]
        {
            ("metatype", heritage.MetatypeName), ("metavariant", heritage.MetavariantName ?? string.Empty),
            ("metatypeguid", heritage.MetatypeSourceId), ("metatypeid", heritage.MetatypeSourceId),
            ("metavariantguid", heritage.MetavariantSourceId ?? Guid.Empty.ToString("D")),
            ("metavariantid", heritage.MetavariantSourceId ?? Guid.Empty.ToString("D"))
        })
        {
            // Temporary selected-effects graphs predate persisted id aliases.
            // Any alias present must still agree with the exact selected owner.
            var saved = One(root, field);
            if (saved is null && field is not ("metatype" or "metavariant")) continue;
            if (saved is null || !XNode.DeepEquals(saved, new XElement(field, value))) throw Invalid();
        }

        XElement[] qualities = [], qualityEffects = [];
        if (heritage.RacialQualitySources is null)
        {
            if (heritage.MetatypeName != "Human" || heritage.MetavariantSourceId is not null) throw Invalid();
        }
        else if (!CharacterCreationPriorityRacialQualities.TryProjectCurrent(heritage.RacialQualitySources,
            draft.DraftDigest, out qualities, out qualityEffects, heritage.RacialGrantMetatype)) throw Invalid();
        if (qualityEffects.Any(effect => effect.Element("addtorating")?.Value != "0"
            || effect.Element("improvementttype")?.Value is not ("Skill"
                or "PathogenContactResist" or "PathogenIngestionResist" or "PathogenInhalationResist"
                or "PathogenInjectionResist" or "ToxinContactResist" or "ToxinIngestionResist"
                or "ToxinInhalationResist" or "ToxinInjectionResist"))) throw Invalid();

        var expected = new XElement("character");
        int order = 0;
        if (!CharacterCreationMetatypeBaseBonusMaterializer.TryApply(heritage, expected, [], ref order)) throw Invalid();
        var effects = expected.Elements("improvements").Elements("improvement").Concat(qualityEffects).ToArray();
        var savedQualities = One(root, "qualities") ?? throw Invalid();
        var savedEffects = One(root, "improvements") ?? throw Invalid();
        if (savedQualities.HasAttributes || savedQualities.Elements().Any(row => row.Name != "quality")
            || savedEffects.HasAttributes || savedEffects.Elements().Any(row => row.Name != "improvement")) throw Invalid();
        var owners = qualities.Select(row => Scalar(row, "guid")).Append(heritage.MetatypeSourceId)
            .Concat(heritage.MetavariantSourceId is { } variantId ? [variantId] : []).ToHashSet(StringComparer.Ordinal);
        var sourceIds = qualities.Select(row => Scalar(row, "sourceid")).ToHashSet(StringComparer.Ordinal);
        var actualQualities = savedQualities.Elements().Where(row => Scalar(row, "qualitysource") is "Metatype" or "Metavariant"
            || owners.Contains(Scalar(row, "guid")) || sourceIds.Contains(Scalar(row, "sourceid"))).ToArray();
        var actualEffects = savedEffects.Elements().Where(row => Scalar(row, "improvementsource") is "Metatype" or "Metavariant"
            || owners.Contains(Scalar(row, "sourcename"))).ToArray();
        if (actualQualities.Length != qualities.Length || actualEffects.Length != effects.Length
            || qualities.Any(row => actualQualities.Count(saved => XNode.DeepEquals(row, saved)) != 1)
            || effects.Any(row => actualEffects.Count(saved => XNode.DeepEquals(row, saved)) != 1)) throw Invalid();
        return effects;
    }

    private static void ValidatePlainLoadoutArmor(XElement root,
        CharacterCreationLoadoutCompletionProjection? loadout, string? instanceSeed,
        CharacterCreationOriginalInventory3475? originalLoadout3478)
    {
        if (originalLoadout3478 is not null)
        {
            // Validate the entire original graph even when armor was removed.
            // A failed live proof never falls through to the empty-armor path.
            if (!CharacterCreationOriginalLoadout3478.TryEvaluate(root, loadout, originalLoadout3478, out var stock, instanceSeed)
                || stock!.ArmorEncumbrance != 0) throw Invalid();
            return;
        }
        var armor = One(root, "armors");
        if (armor is null) return;
        if (!armor.HasElements)
        {
            if (armor.HasAttributes || armor.Nodes().Any(node => node.GetType() != typeof(XText)
                || !string.IsNullOrWhiteSpace(((XText)node).Value))) throw Invalid();
            return;
        }
        // The existing source projector admits one unmodified numeric base armor.
        // Legacy Armor.GetTotalArmor(forEncumbrance: true) gives this shape zero
        // encumbrance; signed accessory ratings and modifications are unsupported.
        // Match the entire emitted graph, including retained or seeded instance IDs.
        // A shape-only inventory check or a caller's projection digest is insufficient.
        if (loadout is not { Blockers.Count: 0 } || instanceSeed is null
            || loadout.ProjectionDigest != CharacterCreationLoadoutCompletionRules.ComputeProjectionDigest(loadout)
            || !CharacterCreationLoadoutSourceProjector.TryBuildGraph(loadout.Lines, instanceSeed,
                out _, out var expected, loadout.RetainedInstances)
            || !XNode.DeepEquals(armor, new XElement("armors", expected))) throw Invalid();
    }

    private static int Channel(XElement root, string type, bool created)
    {
        decimal value = CharacterCareerReputationProjector.ResolvePhysicalChannel886(root, type, created);
        return decimal.ToInt32(value >= 0 ? decimal.Ceiling(value) : decimal.Floor(value));
    }

    private static int Attribute(XElement root, string name)
    {
        var container = One(root, "attributes") ?? throw Invalid();
        var matches = container.Elements("attribute").Where(n => Scalar(n, "name") == name).ToArray();
        if (matches is not [var row]) throw Invalid();
        int value = Integer(row, "totalvalue");
        if (value < 0 || value > Integer(row, "metatypeaugmax")) throw Invalid();
        return value;
    }

    private static XElement? One(XElement root, string name)
    {
        var nodes = root.Elements().Where(n => n.Name.LocalName == name).ToArray();
        if (nodes.Length > 1 || nodes.Length == 1 && nodes[0].Name != name) throw Invalid();
        return nodes.SingleOrDefault();
    }
    private static string Scalar(XElement root, string name, string? absent = null)
    {
        var node = One(root, name);
        if (node is null) return absent ?? throw Invalid();
        if (node.HasAttributes || node.HasElements || node.Nodes().OfType<XProcessingInstruction>().Any()) throw Invalid();
        return node.Value;
    }
    private static int Integer(XElement root, string name, int? absent = null)
        => int.TryParse(Scalar(root, name, absent?.ToString(CultureInfo.InvariantCulture)), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out int value) ? value : throw Invalid();
    private static InvalidDataException Invalid() => new(Blocker);
}
