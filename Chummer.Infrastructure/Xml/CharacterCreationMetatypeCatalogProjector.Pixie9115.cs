using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

internal static partial class CharacterCreationMetatypeCatalogProjector
{
    internal static bool TryProjectPixie9115(XElement row, CharacterCreationMetatypeSourceContextAuthority context,
        string? schema, out CharacterCreationMetatypeOptionProjection option)
    {
        option = null!;
        if (context.MetatypeKarmaMultiplier is not int multiplier || context.MinimumInitiativeDiceFallback is not int dice
            || row.Name != "metatype" || row.HasAttributes
            || row.DescendantsAndSelf().Any(node => node.Name.Namespace != XNamespace.None
                || node.Nodes().Any(item => item is not XElement and not XComment and not XText)
                || node.HasElements && node.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)))
            || row.Elements().Any(field => !SupportedBaseFields.Contains(field.Name.LocalName)
                && field.Name != "powers" && !(schema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                    && field.Name == "initiativedice"))
            || row.Elements().GroupBy(field => field.Name).Any(group => group.Count() != 1)
            || !TryProjectOption(row, PixieId, "Pixie", multiplier, dice, context.EnabledSourcebooks, true,
                out option, schema, pixie9115: true)) return false;
        // Until every grant is bound by the resolver below, this is only source shape.
        var exactPowers = new XElement("powers",
            new XElement("power", new XAttribute("select", "Self-Only"), "Concealment"),
            new XElement("power", new XAttribute("select", "Upon Death"), "Vanishing"));
        return option.BaseBonuses is { InnateMagic9115: true, CritterTab9115: true }
            && PixieSourceShapeEquals9115(row.Element("powers"), exactPowers)
            && option.GrantedQualities.Count == 2
            && option.GrantedQualities[0] is { Name: "Astral Perception", Polarity: "positive", Removable9115: null }
            && option.GrantedQualities[1] is { Name: "Uneducated", Polarity: "negative", Removable9115: true };
    }

    private static bool PixieSourceShapeEquals9115(XElement? source, XElement expected)
    {
        if (source is null) return false;
        // Effective documents loaded through XmlReader retain indentation. Ignore
        // only plain whitespace between child elements, on a detached comparison
        // copy. Keep leaf values, CDATA, comments, attributes and namespaces for
        // the existing comparison; the resolver still binds untouched source
        // bytes and grant owners.
        var comparable = new XElement(source);
        foreach (var text in comparable.DescendantNodes().OfType<XText>()
            .Where(text => text.GetType() == typeof(XText) && text.Parent!.HasElements
                && string.IsNullOrWhiteSpace(text.Value)).ToArray())
            text.Remove();
        return XNode.DeepEquals(comparable, expected);
    }
}
