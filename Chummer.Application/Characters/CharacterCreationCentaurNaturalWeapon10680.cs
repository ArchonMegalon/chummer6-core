using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

// A source-only contribution seam. This does not admit Centaur to the wizard or
// authorize a partial character write. The whole-character planner must consume
// the remaining biological effects before advertising the option.
public interface ICharacterCreationCentaurSourceContext10680
{
    bool TryResolveCentaurSource10680(out CharacterCreationCentaurSource10680? source);
}

public sealed record CharacterCreationCentaurSource10680(
    CharacterCreationMetatypeOptionProjection Metatype,
    CharacterCreationMetatypeSourceContextAuthority Context,
    CharacterSheetOwnerSource Source, CharacterSheetOwnerSource WeaponCategorySource)
{
    public IReadOnlyList<CharacterCreationCentaurPowerSource10686> Powers { get; init; } = [];
}

public sealed record CharacterCreationCentaurNaturalWeaponPlan10680(
    string QualityXml, string WeaponXml, string ForcedPowerSelection,
    CharacterCreationCentaurSource10680 Centaur,
    CharacterSheetOwnerSource QualitySource, CharacterSheetOwnerSource WeaponSource,
    string Digest)
{
    public IReadOnlyList<string> PowerXml { get; init; } = [];
}

public static partial class CharacterCreationCentaurNaturalWeapon10680
{
    public const string MetatypeId = "8768ec05-4fbb-43ae-b3ba-94ba57610069";
    public const string QualityId = "f9cdcb14-7181-4105-b59a-3628663f3be7";
    public const string WeaponId = "e4124dde-69f2-4322-884a-620ba7792b82";

    public static bool TryBuild(ICharacterSourceDataContext context, string seed,
        out CharacterCreationCentaurNaturalWeaponPlan10680? plan)
    {
        plan = null;
        try
        {
            if (!CharacterCreationFinalizationDigest.IsCanonical(seed)
                || context is not ICharacterCreationCentaurSourceContext10680 biological
                || context is not ICharacterSheetOwnerSourceContext sources
                || !biological.TryResolveCentaurSource10680(out var centaur) || centaur is null
                || !sources.TryResolveSheetGrantSource("Quality", "Natural Weapon: Kick (Centaur)", out var quality)
                || quality is null || quality.Kind != "Quality" || quality.SourceId != Guid.Parse(QualityId)
                || !sources.TryResolveSheetNamedSource("Weapon", "Kick (Centaur)", out var weapon)
                || weapon is null || weapon.Kind != "Weapon" || weapon.SourceId != Guid.Parse(WeaponId)
                || centaur.WeaponCategorySource.Kind != "WeaponCategory" || centaur.WeaponCategorySource.Name != "Quality"
                || !SameContext(centaur.Source, quality) || !SameContext(quality, weapon) || !SameContext(weapon, centaur.WeaponCategorySource)
                || weapon.CatalogDigest != centaur.WeaponCategorySource.CatalogDigest
                || weapon.CustomDataDigest != centaur.WeaponCategorySource.CustomDataDigest) return false;

            var row = XElement.Parse(centaur.Source.SourceXml);
            var q = XElement.Parse(quality.SourceXml);
            var w = XElement.Parse(weapon.SourceXml);
            if (centaur.Source.Kind != "Metatype" || centaur.Source.SourceId != Guid.Parse(MetatypeId)
                || centaur.Metatype.OptionId != MetatypeId
                || row.Element("id")?.Value != MetatypeId
                || row.Element("qualities")?.Element("positive")?.Elements("quality")
                    .Count(e => !e.HasAttributes && !e.HasElements && e.Value == quality.Name) != 1
                || q.Element("addweapon")?.Value != weapon.Name) return false;

            // The quality creates the weapon. The power's selecttext describes
            // that same weapon and must never create a second copy.
            var power = row.Element("powers")?.Elements("power")
                .Where(e => e.Value == "Natural Weapon").ToArray();
            if (power is not [var declaration] || declaration.HasElements
                || declaration.Attributes().Count() != 1 || declaration.Attribute("select") is not { } forced)
                return false;
            string selection = forced.Value;
            string expected = $"Kick: DV {w.Element("damage")?.Value}, AP {w.Element("ap")?.Value}, +{w.Element("reach")?.Value} Reach";
            static string Compact(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c)));
            if (Compact(selection) != Compact(expected)) return false;

            string binding = CharacterCreationFinalizationDigest.Compute(new { seed, centaur, quality, weapon });
            Guid qualityOwner = CharacterCreationFinalizationProjector.StableGuid($"centaur-quality:{binding}");
            Guid weaponOwner = CharacterCreationFinalizationProjector.StableGuid($"centaur-weapon:{binding}");
            if (!CharacterCreationLegacySourceProjector.TryBuildCentaurKickQuality10680(q, qualityOwner, weaponOwner, out var savedQuality)
                || !CharacterCreationLoadoutSourceProjector.TryBuildCentaurKick10680(w, XElement.Parse(centaur.WeaponCategorySource.SourceXml), weaponOwner, qualityOwner, out var savedWeapon)
                || !CharacterTraitWeaponOwnership10680.IsBound(savedQuality, [savedWeapon], weapon.SourceId, 0)) return false;

            if (!TryBuildPowers10686(centaur, binding, selection, out var savedPowers)) return false;

            // Re-enter the same current readers after planning; no cached row or
            // profile receipt may survive a changed effective source context.
            if (!biological.TryResolveCentaurSource10680(out var finalCentaur)
                || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(centaur, finalCentaur)
                || !sources.TryResolveSheetGrantSource("Quality", quality.Name, out var finalQuality) || finalQuality != quality
                || !sources.TryResolveSheetNamedSource("Weapon", weapon.Name, out var finalWeapon) || finalWeapon != weapon)
                return false;
            var result = new CharacterCreationCentaurNaturalWeaponPlan10680(
                savedQuality.ToString(SaveOptions.DisableFormatting), savedWeapon.ToString(SaveOptions.DisableFormatting),
                selection, centaur, quality, weapon, "") { PowerXml = savedPowers };
            plan = result with { Digest = CharacterCreationFinalizationDigest.Compute(result) };
            return true;
        }
        catch (Exception error) when (error is XmlException or InvalidDataException or ArgumentException
            or InvalidOperationException or FormatException or OverflowException or IOException or UnauthorizedAccessException)
        { return false; }
    }

    private static bool SameContext(CharacterSheetOwnerSource left, CharacterSheetOwnerSource right)
        => new[] { left.CatalogDigest, left.CustomDataDigest, left.ProfileDigest, left.PolicyDigest,
                right.CatalogDigest, right.CustomDataDigest, right.ProfileDigest, right.PolicyDigest }
            .All(CharacterCreationFinalizationDigest.IsCanonical)
            && left.ProfileDigest == right.ProfileDigest && left.PolicyDigest == right.PolicyDigest;
}

// Shared with the canonical sheet owner reader. All siblings with the parent ID
// are counted, so a duplicate cannot hide behind an otherwise valid first child.
internal static class CharacterTraitWeaponOwnership10680
{
    internal static bool IsBound(XElement quality, IEnumerable<XElement> weapons, Guid sourceId, int rating)
    {
        string Scalar(XElement node, string name)
        {
            var rows = node.Elements(name).ToArray();
            return rows is [var row] && !row.HasAttributes && !row.HasElements ? row.Value : "";
        }
        bool Id(XElement node, string name, out Guid id) => Guid.TryParse(Scalar(node, name), out id) && id != Guid.Empty;
        if (!Id(quality, "guid", out var parent) || !Id(quality, "weaponguid", out var linked)) return false;
        var children = weapons.Where(w => Scalar(w, "parentid") == parent.ToString("D")).ToArray();
        return children is [var child] && child.Name == "weapon" && !child.HasAttributes
            && Id(child, "guid", out var owner) && owner == linked && owner != parent
            && Id(child, "sourceid", out var actualSource) && actualSource == sourceId
            && int.TryParse(child.Element("rating") is null ? "0" : Scalar(child, "rating"),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out int actualRating)
            && actualRating == rating
            && decimal.TryParse(Scalar(child, "cost"), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal cost) && cost == 0;
    }
}
