using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

// The complete biological contribution is independently source-rebuilt. It is
// not permission to select a species or to replace an existing character graph.
public sealed record CharacterCreationCentaurBiologyPlan10691(
    CharacterCreationCentaurNaturalWeaponPlan10680 NaturalWeapon,
    IReadOnlyList<CharacterSheetOwnerSource> QualitySources,
    string ContributionXml, string Digest);

public static class CharacterCreationCentaurBiology10691
{
    public static bool ValidateQuality(CharacterCreationMetatypeOptionProjection metatype,
        CharacterCreationTalentQualitySource source)
    {
        if (metatype.OptionId != CharacterCreationCentaurNaturalWeapon10680.MetatypeId || metatype.Label != "Centaur"
            || metatype.Category != "Metasapient" || metatype.MetatypeIdentity is not null
            || !CharacterCreationTalentQualitySourceRules.IsValidSource(source)
            || source.Reference != source.Name || source.ForcedSelection.Length != 0
            || source.GrantedGearSources is { Count: > 0 }
            || metatype.GrantedQualities.Count(q => q.Name == source.Name && q.Polarity.Equals("positive", StringComparison.OrdinalIgnoreCase)) != 1)
            return false;
        var row = XElement.Parse(source.CanonicalSourceXml);
        var owner = Guid.Parse("2f26ea24-6d27-490d-953c-3ed820c7123e");
        return source.SourceId == CharacterCreationCentaurNaturalWeapon10680.QualityId
            ? CharacterCreationLegacySourceProjector.TryBuildCentaurKickQuality10680(row, owner,
                Guid.Parse("77b3de37-2c3f-4838-b973-9aa92c205ffd"), out _)
            : CharacterCreationLegacySourceProjector.TryBuildCentaurSense10691(row, owner, out _);
    }

    internal static void CheckRestrictions(CharacterCreationMetatypeOptionProjection metatype,
        CharacterCreationTalentQualitySource source, XElement other, IReadOnlyList<XElement> qualities,
        IReadOnlySet<string> flags)
    {
        if (!ValidateQuality(metatype, source)) throw new InvalidDataException("Unbound Centaur racial requirement.");
        var definition = XElement.Parse(source.CanonicalSourceXml);
        // ValidateQuality proves the exact source clause is satisfied by Centaur.
        // Continue checking exclusions against the complete selected graph.
        definition.Elements("required").Remove();
        CharacterCreationAwakenedLegacyProjector.CheckRestrictions(definition, other, qualities, flags);
    }

    internal static bool HasInnateMagic(CharacterCreationLifeModuleMetatypeWritePlan racial)
        => racial.Metatype.OptionId == CharacterCreationCentaurNaturalWeapon10680.MetatypeId
            && racial.Metatype.IsEnabled && racial.Metatype.Blockers.Count == 0
            && racial.Flags.SequenceEqual(new[] { "critter", "magenabled" }, StringComparer.Ordinal)
            && racial.CentaurWeaponXml10691 is { Count: 1 } && racial.CentaurPowerXml10691 is { Count: 2 };

    internal static bool TryReadCurrent(XElement character, ICharacterSourceDataContext context,
        out XElement? contribution)
    {
        contribution = null;
        if (character.Element("metatypeid")?.Value != CharacterCreationCentaurNaturalWeapon10680.MetatypeId
            || character.Element("metatype")?.Value != "Centaur"
            || character.Elements("qualities").Count() != 1 || character.Elements("weapons").Count() != 1
            || character.Elements("critterpowers").Count() != 1
            || context is not ICharacterCreationCentaurSourceContext10680 source
            || !source.TryResolveCentaurSource10680(out var centaur) || centaur is null
            || context is not ICharacterSheetOwnerSourceContext sources) return false;
        var qualities = character.Element("qualities")!.Elements("quality")
            .Where(q => q.Element("qualitysource")?.Value == "Metatype").ToArray();
        if (qualities.Length != 4) return false;
        var qualityIds = qualities.Select(q => q.Element("guid")?.Value).ToHashSet(StringComparer.Ordinal);
        var weapons = character.Element("weapons")!.Elements("weapon")
            .Where(w => qualityIds.Contains(w.Element("parentid")?.Value)).ToArray();
        if (weapons is not [var weapon] || !Guid.TryParseExact(weapon.Element("guid")?.Value, "D", out var weaponId)) return false;
        if (!Guid.TryParseExact(weapon.Element("parentid")?.Value, "D", out var weaponParent)
            || !sources.TryResolveSheetNamedSource("Weapon", "Kick (Centaur)", out var weaponSource) || weaponSource is null
            || !CharacterCreationLoadoutSourceProjector.TryBuildCentaurKick10680(XElement.Parse(weaponSource.SourceXml),
                XElement.Parse(centaur.WeaponCategorySource.SourceXml), weaponId, weaponParent, out var expectedWeapon)
            || !XNode.DeepEquals(weapon, expectedWeapon)) return false;
        foreach (var quality in qualities)
        {
            if (!Guid.TryParseExact(quality.Element("guid")?.Value, "D", out var owner)
                || !sources.TryResolveSheetGrantSource("Quality", quality.Element("name")?.Value ?? "", out var receipt)
                || receipt is null) return false;
            XElement expected;
            bool valid = receipt.SourceId == Guid.Parse(CharacterCreationCentaurNaturalWeapon10680.QualityId)
                ? CharacterCreationLegacySourceProjector.TryBuildCentaurKickQuality10680(XElement.Parse(receipt.SourceXml), owner, weaponId, out expected)
                : CharacterCreationLegacySourceProjector.TryBuildCentaurSense10691(XElement.Parse(receipt.SourceXml), owner, out expected);
            if (!valid || !XNode.DeepEquals(expected, quality)) return false;
        }
        var result = new XElement("centaurcontribution", new XElement("qualities", qualities.Select(q => new XElement(q))),
            new XElement("weapons", new XElement(weapon)), new XElement(character.Element("critterpowers")!));
        if (!CharacterSheetOwnerGraph.TryConsumeCentaurBiology10691(result, context, out var effects)) return false;
        result.Add(new XElement("improvements", effects));
        contribution = result;
        return true;
    }

    public static bool TryBuild(ICharacterSourceDataContext context, string seed,
        out CharacterCreationCentaurBiologyPlan10691? plan)
    {
        plan = null;
        try
        {
            if (!CharacterCreationCentaurNaturalWeapon10680.TryBuild(context, seed, out var kick) || kick is null
                || context is not ICharacterSheetOwnerSourceContext sources) return false;
            var qualitySources = new List<CharacterSheetOwnerSource>();
            var qualities = new List<XElement>();
            foreach (var declaration in kick.Centaur.Metatype.GrantedQualities)
            {
                if (!sources.TryResolveSheetGrantSource("Quality", declaration.Name, out var source) || source is null
                    || source.Kind != "Quality" || source.Name != declaration.Name
                    || source.ProfileDigest != kick.Centaur.Source.ProfileDigest
                    || source.PolicyDigest != kick.Centaur.Source.PolicyDigest) return false;
                qualitySources.Add(source);
                if (source.SourceId == Guid.Parse(CharacterCreationCentaurNaturalWeapon10680.QualityId))
                {
                    if (source != kick.QualitySource) return false;
                    qualities.Add(XElement.Parse(kick.QualityXml));
                }
                else
                {
                    Guid owner = CharacterCreationFinalizationProjector.StableGuid(
                        $"centaur-racial:{seed}:{CharacterCreationFinalizationDigest.Compute(source)}");
                    if (!CharacterCreationLegacySourceProjector.TryBuildCentaurSense10691(
                        XElement.Parse(source.SourceXml), owner, out var saved)) return false;
                    qualities.Add(saved);
                }
            }
            var contribution = new XElement("centaurcontribution", new XElement("qualities", qualities),
                new XElement("weapons", XElement.Parse(kick.WeaponXml)),
                new XElement("critterpowers", kick.PowerXml.Select(XElement.Parse)));
            if (!CharacterSheetOwnerGraph.TryConsumeCentaurBiology10691(contribution, context, out var effects)) return false;
            contribution.Add(new XElement("improvements", effects));
            foreach (string flag in new[] { "magenabled", "critter" }) contribution.Add(new XElement(flag, "True"));
            foreach (var source in qualitySources)
                if (!sources.TryResolveSheetGrantSource("Quality", source.Name, out var current) || current != source) return false;
            if (!CharacterCreationCentaurNaturalWeapon10680.TryBuild(context, seed, out var finalKick)
                || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(kick, finalKick)) return false;
            var result = new CharacterCreationCentaurBiologyPlan10691(kick, qualitySources.AsReadOnly(),
                contribution.ToString(SaveOptions.DisableFormatting), "");
            plan = result with { Digest = CharacterCreationFinalizationDigest.Compute(result) };
            return true;
        }
        catch (Exception e) when (e is XmlException or InvalidDataException or ArgumentException
            or InvalidOperationException or FormatException or OverflowException or IOException or UnauthorizedAccessException)
        { return false; }
    }

    public static bool TryConsume(ICharacterSourceDataContext context, string seed,
        CharacterCreationCentaurBiologyPlan10691 proposed, out XElement? contribution)
    {
        contribution = null;
        if (!TryBuild(context, seed, out var current) || current is null
            || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(current, proposed)) return false;
        contribution = XElement.Parse(current.ContributionXml);
        return true;
    }
}
