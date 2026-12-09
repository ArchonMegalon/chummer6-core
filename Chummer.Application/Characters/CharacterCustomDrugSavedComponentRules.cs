using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

/// <summary>Exact source-backed canonical and Windows saved-component shapes.</summary>
public static class CharacterCustomDrugSavedComponentRules
{
    public static bool MatchesSavedComponent(string componentXml, CharacterCustomDrugComponentSource source, int level, Guid instanceId)
    {
        if (string.IsNullOrEmpty(componentXml) || componentXml.Length > 1_048_576 || instanceId == Guid.Empty)
            return false;
        try
        {
            XElement saved = XElement.Parse(componentXml, LoadOptions.None);
            XElement expected = CreateSavedComponent(source, level, instanceId);
            if (XNode.DeepEquals(saved, expected))
                return true;
            // Chummer5 DrugComponent.Save writes the complete ordered effects but
            // omits each effect's catalog level. Accept that exact Windows shape
            // without changing the imported component or relaxing any other field.
            foreach (XElement effect in expected.Element("effects")!.Elements("effect"))
                effect.Element("level")!.Remove();
            return XNode.DeepEquals(saved, expected);
        }
        catch (Exception exception) when (exception is System.Xml.XmlException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static XElement CreateSavedComponent(
        CharacterCustomDrugComponentSource source,
        int selectedLevel,
        Guid instanceId)
    {
        var effects = new XElement("effects");
        foreach (CharacterCustomDrugEffectLevel effect in source.Effects.OrderBy(value => value.Level))
        {
            var saved = new XElement("effect", new XElement("level", effect.Level.ToString(CultureInfo.InvariantCulture)));
            foreach (CharacterCustomDrugAttributeEffect value in effect.Attributes)
                saved.Add(new XElement("attribute", new XElement("name", value.Attribute), new XElement("value", value.Value.ToString(CultureInfo.InvariantCulture))));
            foreach (CharacterCustomDrugLimitEffect value in effect.Limits)
                saved.Add(new XElement("limit", new XElement("name", value.Limit), new XElement("value", value.Value.ToString(CultureInfo.InvariantCulture))));
            foreach (CharacterCustomDrugQualityEffect value in effect.Qualities)
            {
                saved.Add(new XElement("quality",
                    value.Rating == 0 ? null : new XAttribute("rating", value.Rating.ToString(CultureInfo.InvariantCulture)),
                    value.Name));
            }
            foreach (string value in effect.Information)
                saved.Add(new XElement("info", value));
            AddNonZero(saved, "initiative", effect.Initiative);
            AddNonZero(saved, "initiativedice", effect.InitiativeDice);
            AddNonZero(saved, "duration", effect.Duration);
            AddNonZero(saved, "speed", effect.Speed);
            AddNonZero(saved, "crashdamage", effect.CrashDamage);
            effects.Add(saved);
        }

        var component = new XElement("drugcomponent",
            new XElement("sourceid", source.Id.Value.ToString("D")),
            new XElement("guid", instanceId.ToString("D")),
            new XElement("name", source.Name),
            new XElement("category", source.Category.ToString()),
            effects,
            new XElement("availability", FormatAvailability(source)),
            new XElement("cost", source.CostPerLevel.ToString(CultureInfo.InvariantCulture)),
            new XElement("level", selectedLevel.ToString(CultureInfo.InvariantCulture)),
            new XElement("limit", source.Limit.ToString(CultureInfo.InvariantCulture)));
        if (source.AddictionRating != 0)
            component.Add(new XElement("rating", source.AddictionRating.ToString(CultureInfo.InvariantCulture)));
        if (source.AddictionThreshold != 0)
            component.Add(new XElement("threshold", source.AddictionThreshold.ToString(CultureInfo.InvariantCulture)));
        component.Add(new XElement("source", source.SourceBook));
        component.Add(new XElement("page", source.Page));
        return component;
    }

    private static string FormatAvailability(CharacterCustomDrugComponentSource source)
        => $"+{source.AvailabilityModifier.ToString(CultureInfo.InvariantCulture)}{source.Legality switch
        {
            CharacterCustomDrugLegality.Restricted => "R",
            CharacterCustomDrugLegality.Forbidden => "F",
            _ => string.Empty
        }}";

    private static void AddNonZero(XElement parent, string name, int value)
    {
        if (value != 0)
            parent.Add(new XElement(name, value.ToString(CultureInfo.InvariantCulture)));
    }

}
