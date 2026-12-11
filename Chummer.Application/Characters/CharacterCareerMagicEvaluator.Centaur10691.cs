using System.Xml.Linq;

namespace Chummer.Application.Characters;

public static partial class CharacterCareerMagicEvaluator
{
    // Legacy numerical editors consume the authenticated neutral marker through
    // Core. They retain the unmodified graph in their revision/rule binding.
    public static bool TryGetCentaurAttributeEnable10691(XElement character, XElement settings,
        ICharacterSourceDataContext? source, out XElement? marker)
        => TryGetBiologicalAttributeEnable10724(character, settings, source, true, out marker);

    // Staged attribute mutation has changed paid points but has not refreshed
    // totalvalue yet. Authenticate the same biology and numeric inputs without
    // that obsolete display cache; normal reads still require an exact cache.
    public static bool TryGetBiologicalAttributeEnable10724(XElement character, XElement settings,
        ICharacterSourceDataContext? source, bool requireSavedTotalValueMatch, out XElement? marker)
    {
        marker = null;
        XElement evaluation = character;
        if (!requireSavedTotalValueMatch)
        {
            evaluation = new XElement(character);
            foreach (var attribute in evaluation.Elements("attributes").Elements("attribute")
                .Where(a => a.Element("name")?.Value is "MAG" or "MAGAdept"))
                attribute.Elements("totalvalue").Remove();
        }
        if (source is null || !CharacterCreationBiologicalMetatype10724.IsSupported(character.Element("metatypeid")?.Value)
            || !EvaluateCentaurAttribute10691(evaluation, settings, source).IsSupported) return false;
        marker = character.Element("improvements")!.Elements().SingleOrDefault(effect =>
            effect.Element("improvementttype")?.Value == "Attribute"
            && effect.Element("improvedname")?.Value == "MAG"
            && effect.Element("improvementsource")?.Value == "Metatype"
            && effect.Element("sourcename")?.Value == character.Element("metatypeid")?.Value
            && effect.Element("unique")?.Value == "enableattribute");
        return marker is not null;
    }

    // Only the current-rules attribute consumer calls this after authenticating
    // the complete finalized owner graph. Innate MAG does not confer a talent,
    // spell-learning or initiation authority through the general evaluator.
    internal static CharacterCareerMagicEvaluation EvaluateCentaurAttribute10691(
        XElement character, XElement settings, ICharacterSourceDataContext source)
    {
        try
        {
            if (!CharacterCreationBiologicalMetatype10724.TryReadCurrent(character, source, out var biology)
                || biology is null || !Flag(character, "critter", false)
                || Flag(character, "resenabled", false)) return Failed("magic_centaur_biology_unresolved");
            var expected = biology.Element("improvements")!.Elements().ToArray();
            var owners = expected.Select(e => Text(e, "sourcename")).ToHashSet(StringComparer.Ordinal);
            if (!CharacterCurrentRuleEnvironmentConsumers.SameCurrentEffects1960(
                    Effects(character).Where(e => owners.Contains(Text(e, "sourcename"))), expected))
                return Failed("magic_centaur_effects_unresolved");
            return EvaluateCore10691(character, settings, null, source, centaurAttribute: true);
        }
        catch (Exception e) when (e is InvalidDataException or FormatException or OverflowException
            or InvalidOperationException or ArgumentException or System.Xml.XmlException)
        { return Failed("magic_centaur_state_invalid"); }
    }
}
