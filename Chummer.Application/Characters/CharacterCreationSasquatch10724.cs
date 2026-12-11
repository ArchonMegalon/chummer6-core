using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

// Receipt recovery must prove a removed racial source without inventing a new
// acquisition offer. Only the live owner-managed catalog implements this seam.
internal interface ICharacterRemovedSasquatchQualitySource10724
{
    bool ValidatesRemovedSource(CharacterCareerQualitySource source, Guid owner);
}

public interface ICharacterCreationSasquatchSourceContext10724
{
    bool TryResolveSasquatchSource10724(out CharacterCreationSasquatchSource10724? source);
}

public sealed record CharacterCreationSasquatchSource10724(
    CharacterCreationMetatypeOptionProjection Metatype, CharacterCreationMetatypeSourceContextAuthority Context,
    CharacterSheetOwnerSource Source, CharacterSheetOwnerSource WeaponCategorySource)
{
    public IReadOnlyList<CharacterCreationCentaurPowerSource10686> Powers { get; init; } = [];
}

public sealed record CharacterCreationSasquatchPlan10724(CharacterCreationSasquatchSource10724 Species,
    CharacterSheetOwnerSource QualitySource, CharacterSheetOwnerSource WeaponSource, string ContributionXml, string Digest);

// Exact biological contribution. Callers still authenticate the whole draft,
// owner, effective sources and budget before committing any character bytes.
public static partial class CharacterCreationSasquatch10724
{
    public const string MetatypeId = "7a096dc7-b1cb-4df8-b17e-9f28bf8f6d99";
    public const string QualityId = "d8362a78-54e9-4dbe-8388-6ba0a7b9df31";
    public const string WeaponId = "30e8dab2-f435-4169-be3c-7e53a7840010";

    public static bool ValidateQuality(CharacterCreationMetatypeOptionProjection metatype, CharacterCreationTalentQualitySource source)
        => metatype.OptionId == MetatypeId && metatype.Label == "Sasquatch" && metatype.Category == "Metasapient"
            && metatype.MetatypeIdentity is null && CharacterCreationTalentQualitySourceRules.IsValidSource(source)
            && source.SourceId == QualityId && source.Name == "Uneducated" && source.Reference == source.Name
            && source.ForcedSelection.Length == 0 && source.GrantedGearSources is not { Count: > 0 }
            && metatype.GrantedQualities is [var grant] && grant.Name == source.Name && grant.Polarity == "Negative"
            && TryBuildQuality(XElement.Parse(source.CanonicalSourceXml), Guid.Parse("2f26ea24-6d27-490d-953c-3ed820c7123e"), out _);

    internal static bool TryBuildQuality(XElement source, Guid owner, out XElement saved)
    {
        saved = new XElement("quality");
        // Use the canonical quality writer and cost/defaulting compiler. Unknown
        // source fields/effects are rejected there, not dropped from this grant.
        if (source.Element("id")?.Value != QualityId || source.Element("name")?.Value != "Uneducated"
            || source.Element("category")?.Value != "Negative" || source.Element("karma")?.Value != "-8"
            || source.Element("firstlevelbonus")?.HasElements == true || source.Element("addweapon") is not null
            || !CharacterCreationLegacySourceProjector.TryBuildCareerQualityInstance(source.ToString(SaveOptions.DisableFormatting),
                Guid.Parse(QualityId), owner, null, false, out _, out saved, out _, importedCareerEffects5698: true)) return false;
        saved.SetElementValue("qualitysource", "MetatypeRemovable");
        saved.SetElementValue("contributetolimit", "False");
        return true;
    }

    internal static bool HasInnateMagic(CharacterCreationLifeModuleMetatypeWritePlan racial)
        => racial.Metatype.OptionId == MetatypeId && racial.Metatype.IsEnabled && racial.Metatype.Blockers.Count == 0
            && racial.Flags.SequenceEqual(new[] { "critter", "magenabled" }, StringComparer.Ordinal)
            && racial.SasquatchWeaponXml10724 is { Count: 1 } && racial.SasquatchPowerXml10724 is { Count: 3 };

    private static bool SameContext(CharacterSheetOwnerSource left, CharacterSheetOwnerSource right)
        => new[] { left.CatalogDigest, left.CustomDataDigest, left.ProfileDigest, left.PolicyDigest,
                right.CatalogDigest, right.CustomDataDigest, right.ProfileDigest, right.PolicyDigest }
            .All(CharacterCreationFinalizationDigest.IsCanonical)
            && left.ProfileDigest == right.ProfileDigest && left.PolicyDigest == right.PolicyDigest;

    public static bool TryBuild(ICharacterSourceDataContext context, string seed, out CharacterCreationSasquatchPlan10724? plan)
    {
        plan = null;
        try
        {
            if (!CharacterCreationFinalizationDigest.IsCanonical(seed)
                || context is not ICharacterCreationSasquatchSourceContext10724 biological
                || context is not ICharacterSheetOwnerSourceContext sources
                || !biological.TryResolveSasquatchSource10724(out var species) || species is null
                || !sources.TryResolveSheetGrantSource("Quality", "Uneducated", out var quality) || quality is null
                || !sources.TryResolveSheetNamedSource("Weapon", "Claws (Sasquatch)", out var weapon) || weapon is null
                || quality.Kind != "Quality" || quality.SourceId != Guid.Parse(QualityId)
                || weapon.Kind != "Weapon" || weapon.SourceId != Guid.Parse(WeaponId)
                || species.Source.Kind != "Metatype" || species.Source.SourceId != Guid.Parse(MetatypeId)
                || species.WeaponCategorySource.Kind != "WeaponCategory" || species.WeaponCategorySource.Name != "Quality"
                || !SameContext(species.Source, quality) || !SameContext(quality, weapon)
                || !SameContext(weapon, species.WeaponCategorySource)
                || weapon.CatalogDigest != species.WeaponCategorySource.CatalogDigest
                || weapon.CustomDataDigest != species.WeaponCategorySource.CustomDataDigest) return false;
            var row = XElement.Parse(species.Source.SourceXml);
            if (species.Metatype.OptionId != MetatypeId || row.Element("id")?.Value != MetatypeId
                || row.Element("addweapon")?.Value != weapon.Name) return false;
            string binding = CharacterCreationFinalizationDigest.Compute(new { seed, species, quality, weapon });
            var qualityOwner = CharacterCreationFinalizationProjector.StableGuid($"sasquatch-quality:{binding}");
            var weaponOwner = CharacterCreationFinalizationProjector.StableGuid($"sasquatch-weapon:{binding}");
            if (!TryBuildQuality(XElement.Parse(quality.SourceXml), qualityOwner, out var savedQuality)
                || !CharacterCreationLoadoutSourceProjector.TryBuildSasquatchClaws10724(XElement.Parse(weapon.SourceXml),
                    XElement.Parse(species.WeaponCategorySource.SourceXml), weaponOwner, Guid.Parse(MetatypeId), out var savedWeapon)
                || !TryBuildPowers(species, binding, "Claws: DV ({STR} + 1)P, AP -, +1 Reach", out var powers)) return false;
            var graph = new XElement("sasquatchcontribution", new XElement("qualities", savedQuality),
                new XElement("weapons", savedWeapon), new XElement("critterpowers", powers.Select(XElement.Parse)));
            if (!CharacterSheetOwnerGraph.TryConsumeSasquatch10724(graph, context, out var effects)) return false;
            graph.Add(new XElement("improvements", effects), new XElement("magenabled", "True"), new XElement("critter", "True"));
            if (!biological.TryResolveSasquatchSource10724(out var finalSpecies)
                || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(species, finalSpecies)
                || !sources.TryResolveSheetGrantSource("Quality", quality.Name, out var finalQuality) || finalQuality != quality
                || !sources.TryResolveSheetNamedSource("Weapon", weapon.Name, out var finalWeapon) || finalWeapon != weapon) return false;
            var result = new CharacterCreationSasquatchPlan10724(species, quality, weapon, graph.ToString(SaveOptions.DisableFormatting), "");
            plan = result with { Digest = CharacterCreationFinalizationDigest.Compute(result) };
            return true;
        }
        catch (Exception e) when (e is XmlException or InvalidDataException or ArgumentException or InvalidOperationException
            or FormatException or OverflowException or IOException or UnauthorizedAccessException) { return false; }
    }

    public static bool TryConsume(ICharacterSourceDataContext context, string seed, CharacterCreationSasquatchPlan10724 proposed,
        out XElement? contribution)
    {
        contribution = null;
        if (!TryBuild(context, seed, out var current) || current is null
            || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(proposed, current)) return false;
        contribution = XElement.Parse(current.ContributionXml);
        return true;
    }

    // Native Career may legitimately have bought off a removable racial quality.
    // Mutation pricing/owner custody remain the Career transaction's responsibility;
    // current source reconstruction requires absence of both owner and effects.
    internal static bool IsRemovedUneducated(XElement character)
        => character.Element("metatypeid")?.Value == MetatypeId
            && character.Element("created")?.Value == "True"
            && !character.Elements("qualities").Elements().Any(q => q.Element("sourceid")?.Value == QualityId);

    internal static bool TryReadCurrent(XElement character, ICharacterSourceDataContext context, out XElement? contribution)
    {
        contribution = null;
        if (character.Elements("metatypeid").ToArray() is not [var identity] || identity.Value != MetatypeId
            || character.Element("metatype")?.Value != "Sasquatch"
            || new[] { "metatypeguid" }.Any(n => character.Element(n) is { } node && node.Value != MetatypeId)
            || new[] { "metavariantid", "metavariantguid" }.Any(n => character.Element(n) is { } node && node.Value != Guid.Empty.ToString("D"))
            || new[] { "qualities", "weapons", "critterpowers" }.Any(n => character.Elements(n).Count() != 1)
            || context is not ICharacterCreationSasquatchSourceContext10724 biological
            || !biological.TryResolveSasquatchSource10724(out var species) || species is null
            || context is not ICharacterSheetOwnerSourceContext sources) return false;
        var qualities = character.Element("qualities")!.Elements().Where(q =>
            q.Element("qualitysource")?.Value.StartsWith("Metatype", StringComparison.Ordinal) == true).ToArray();
        var weapons = character.Element("weapons")!.Elements().Where(w => w.Element("sourceid")?.Value == WeaponId
            || w.Element("parentid")?.Value == MetatypeId).ToArray();
        bool removed = qualities.Length == 0 && character.Elements("created").ToArray() is [var created]
            && created.Value == "True";
        if (!removed)
        {
            if (qualities is not [var quality]
                || !Guid.TryParseExact(quality.Element("guid")?.Value, "D", out var qualityOwner)
                || !sources.TryResolveSheetGrantSource("Quality", "Uneducated", out var qualitySource) || qualitySource is null
                || !TryBuildQuality(XElement.Parse(qualitySource.SourceXml), qualityOwner, out var expectedQuality)
                || !CharacterCurrentRuleEnvironmentConsumers.SameCurrentInstance1960(quality, expectedQuality)) return false;
        }
        if (weapons is not [var weapon]
            || !Guid.TryParseExact(weapon.Element("guid")?.Value, "D", out var weaponOwner)
            || !sources.TryResolveSheetNamedSource("Weapon", "Claws (Sasquatch)", out var weaponSource) || weaponSource is null
            || !CharacterCreationLoadoutSourceProjector.TryBuildSasquatchClaws10724(XElement.Parse(weaponSource.SourceXml),
                XElement.Parse(species.WeaponCategorySource.SourceXml), weaponOwner, Guid.Parse(MetatypeId), out var expectedWeapon)
            || !CharacterCurrentRuleEnvironmentConsumers.SameCurrentInstance1960(weapon, expectedWeapon)) return false;
        var graph = new XElement("sasquatchcontribution", new XElement("qualities", qualities.Select(q => new XElement(q))),
            new XElement("weapons", new XElement(weapon)), new XElement(character.Element("critterpowers")!), removed ? new XElement("created", "True") : null);
        if (!CharacterSheetOwnerGraph.TryConsumeSasquatch10724(graph, context, out var effects)) return false;
        graph.Add(new XElement("improvements", effects)); contribution = graph; return true;
    }
}
