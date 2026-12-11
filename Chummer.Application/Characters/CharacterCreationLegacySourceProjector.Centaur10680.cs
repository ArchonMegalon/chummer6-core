using System.Xml.Linq;

namespace Chummer.Application.Characters;

public static partial class CharacterCreationLegacySourceProjector
{
    internal static bool TryBuildCentaurKickQuality10680(XElement source, Guid owner, Guid weapon, out XElement saved)
    {
        saved = new XElement("quality");
        var required = new XElement("required", new XElement("allof", new XElement("metatype", "Centaur")));
        if (owner == Guid.Empty || weapon == Guid.Empty || owner == weapon
            || source.Name != "quality" || source.HasAttributes
            || source.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
            || source.Element("id")?.Value != CharacterCreationCentaurNaturalWeapon10680.QualityId
            || source.Element("name")?.Value != "Natural Weapon: Kick (Centaur)"
            || source.Element("category")?.Value != "Positive" || source.Element("karma")?.Value != "0"
            || !XNode.DeepEquals(source.Element("required"), required)
            || !XNode.DeepEquals(source.Element("addweapon"), new XElement("addweapon", "Kick (Centaur)"))) return false;
        var metadata = new XElement(source);
        metadata.Elements("required").Remove();
        metadata.Elements("addweapon").Remove();
        if (ParseBoundedSource(metadata.ToString(SaveOptions.DisableFormatting), "quality", s_QualitySourceChildren) is null
            || !TryReadQualityDefinition(metadata, out var definition)
            || definition.BonusEffects.Count != 0 || definition.FirstLevelEffects.Count != 0) return false;
        saved = BuildSavedQuality(source, definition, owner.ToString("D"));
        saved.SetElementValue("qualitysource", "Metatype");
        saved.SetElementValue("contributetolimit", "False");
        saved.SetElementValue("weaponguid", weapon.ToString("D"));
        return true;
    }
}
