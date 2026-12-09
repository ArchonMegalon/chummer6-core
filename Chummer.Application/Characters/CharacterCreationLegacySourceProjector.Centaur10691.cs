using System.Xml.Linq;

namespace Chummer.Application.Characters;

public static partial class CharacterCreationLegacySourceProjector
{
    internal static bool TryBuildCentaurSense10691(XElement source, Guid owner, out XElement saved)
    {
        saved = new XElement("quality");
        string? expectedId = source.Element("name")?.Value switch
        {
            "Low-Light Vision" => "8ec5c9bb-aeb9-42f2-a436-a60f764adfe4",
            "Thermographic Vision" => "02e76a38-304e-4a0e-93a3-ad2938306afc",
            "Magic Sense" => "912bef16-2f72-45e2-95bb-96ef7eea4811",
            _ => null
        };
        if (owner == Guid.Empty || expectedId is null || source.Name != "quality" || source.HasAttributes
            || source.Element("id")?.Value != expectedId || source.Element("category")?.Value != "Positive"
            || source.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
            || source.Element("bonus") is not { HasAttributes: false, HasElements: false } bonus
            || !string.IsNullOrWhiteSpace(bonus.Value) || source.Element("addweapon") is not null) return false;
        var metadata = new XElement(source);
        if (metadata.Elements("hide").Any(e => e.HasAttributes || e.HasElements || !string.IsNullOrWhiteSpace(e.Value))) return false;
        metadata.Elements("hide").Remove();
        if (source.Element("name")!.Value == "Magic Sense")
        {
            // This requirement is satisfied by the selected Centaur, not waived
            // as a purchase-only SURGE gate. Preserve the real source in the save.
            var required = new XElement("required", new XElement("oneof", new XElement("metatype", "Centaur"),
                new[] { "I", "II", "III" }.Select(level => new XElement("quality", $"Changeling (Class {level} SURGE)"))));
            if (!XNode.DeepEquals(source.Element("required"), required)) return false;
            metadata.Elements("required").Remove();
        }
        else if (source.Element("required") is not null) return false;
        if (ParseBoundedSource(metadata.ToString(SaveOptions.DisableFormatting), "quality", s_QualitySourceChildren) is null
            || !TryReadQualityDefinition(metadata, out var definition)
            || definition.BonusEffects.Count != 0 || definition.FirstLevelEffects.Count != 0) return false;
        saved = BuildSavedQuality(source, definition, owner.ToString("D"));
        saved.SetElementValue("qualitysource", "Metatype");
        saved.SetElementValue("contributetolimit", "False");
        return true;
    }
}
