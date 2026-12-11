using System.Xml.Linq;
using static Chummer.Application.Characters.CharacterCareerComplexFormLearningTransaction;

namespace Chummer.Application.Characters;

public static partial class CharacterCareerResonanceEvaluator
{
    // Compile only complete, understood effective Echo bonuses. The native
    // matrixinitiativediceadd handler produces MatrixInitiativeDice (not Add).
    // Match the complete effective bonus, not a translated name or a stock GUID.
    internal static bool TryCompileEchoEffects(XElement bonus, Guid instance, out XElement[] effects)
    {
        effects = [];
        if (bonus.Name != "bonus" || bonus.DescendantsAndSelf().Any(e => e.HasAttributes
            || e.Name.Namespace != XNamespace.None
            || e.HasElements && e.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))) return false;
        if (!bonus.HasElements) return string.IsNullOrWhiteSpace(bonus.Value);
        if (bonus.Elements().ToArray() is not [var effect]) return false;
        bool matrix = effect.Name == "matrixinitiativediceadd" && !effect.HasElements && effect.Value == "1";
        bool firewall = effect.Name == "livingpersona"
            && effect.Elements().ToArray() is [var leaf] && leaf.Name == "firewall"
            && !leaf.HasElements && leaf.Value == "1";
        if (!matrix && !firewall) return false;
        effects = [new XElement("improvement",
            new XElement("unique", ""), new XElement("target", ""), new XElement("improvedname", matrix ? "" : "+1"),
            new XElement("sourcename", instance.ToString("D")),
            new XElement("min", 0), new XElement("max", 0), new XElement("aug", 0), new XElement("augmax", 0),
            new XElement("val", matrix ? 1 : 0), new XElement("rating", 1), new XElement("exclude", ""), new XElement("condition", ""),
            new XElement("improvementttype", matrix ? "MatrixInitiativeDice" : "LivingPersonaFirewall"), new XElement("improvementsource", "Echo"),
            new XElement("custom", false), new XElement("customname", ""), new XElement("customid", ""),
            // The shared numeric Matrix channel reads native Improvement.Save flags.
            // Keep the already-issued Firewall representation unchanged.
            new XElement("customgroup", ""), new XElement("addtorating", matrix ? "0" : "false"), new XElement("enabled", matrix ? "1" : "true"),
            new XElement("order", 0), new XElement("notes", ""))];
        return true;
    }

    private static void ValidateEchoEffects(XElement root, IEnumerable<XElement> echoes)
    {
        var expected = new List<XElement>();
        foreach (var echo in echoes)
        {
            Need(TryCompileEchoEffects(Box(echo, "bonus"), Guid.Parse(Scalar(echo, "guid")), out var effects),
                "resonance_owned_echo_effects_unsupported");
            expected.AddRange(effects);
        }
        var actual = Box(root, "improvements").Elements()
            .Where(e => Scalar(e, "improvementsource", "") == "Echo");
        Need(CharacterCareerInitiationProjection.EquivalentMetamagicEffects(actual, expected),
            "resonance_echo_effects_mismatch");
    }
}
