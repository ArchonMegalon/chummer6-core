using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

internal static partial class CharacterCreationMetatypeCatalogProjector
{
    // Read authority for a bounded contribution, deliberately separate from
    // option admission. The caller must be the current Life Modules context.
    internal static bool TryProjectCentaurSource10680(XElement row,
        CharacterCreationMetatypeSourceContextAuthority context,
        out CharacterCreationMetatypeOptionProjection option)
    {
        option = null!;
        if (!context.IsAuthoritative || context.Blockers.Count != 0
            || context.MetatypeKarmaMultiplier is not >= 0 || context.MinimumInitiativeDiceFallback is not >= 0
            || !CharacterCreationFinalizationDigest.IsCanonical(context.AuthorityDigest)
            || row.Name != "metatype" || row.HasAttributes
            || Read(row, "id") != CharacterCreationCentaurNaturalWeapon10680.MetatypeId
            || Read(row, "name") != "Centaur" || Read(row, "category") != "Metasapient"
            || row.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
            || row.Elements().Any(e => !SupportedBaseFields.Contains(e.Name.LocalName) && e.Name != "powers")
            || row.Elements().Any(e => e.Name.LocalName is not ("bonus" or "qualities" or "powers")
                && (e.HasAttributes || e.HasElements))
            || row.Element("metavariants") is not null
            || row.DescendantsAndSelf().Any(e => e.Name.Namespace != XNamespace.None
                || e.Nodes().Any(n => n is not XElement && n is not XComment
                    && (n is not XText text || text.GetType() != typeof(XText)))
                || e.HasElements && e.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
            || !TryReadSingle(row, "source", out var book) || string.IsNullOrWhiteSpace(book)
            || !context.EnabledSourcebooks.Contains(book, StringComparer.OrdinalIgnoreCase)
            || !TryReadPositiveInt(row, "page", out int page)
            || !TryReadNonNegativeInt(row, "karma", out int karma)) return false;

        // These are the actual biological mechanics, not a priority row or an
        // inferred name exception. Unknown/conditional effects remain refused.
        var bonus = new XElement("bonus",
            new XElement("addlimb", new XAttribute("precedence", "0"), new XElement("limbslot", "leg"), new XElement("val", 2)),
            new XElement("enableattribute", new XElement("name", "MAG")),
            new XElement("enabletab", new XElement("name", "critter")), new XElement("lifestylecost", 150));
        if (row.Element("bonus") is not { } sourceBonus
            || !XNode.DeepEquals(XElement.Parse(sourceBonus.ToString(SaveOptions.DisableFormatting)), bonus)
            || row.Element("powers") is not { HasAttributes: false } powers
            || powers.Elements().Count() != 2
            || !XNode.DeepEquals(powers.Elements().First(), new XElement("power", "Search"))
            || powers.Elements().Last() is not { Name.LocalName: "power", HasElements: false } natural
            || natural.Value != "Natural Weapon" || natural.Attributes().Count() != 1
            || natural.Attribute("select") is not { Value.Length: > 0 }) return false;

        var attributes = new List<CharacterCreationMetatypeAttributeProjection>();
        foreach (var (id, prefix) in AttributeFields)
        {
            if (TryReadAttributeRange(row, prefix, out int minimum, out int maximum, out int augmented))
                attributes.Add(new(id, minimum, maximum, augmented));
            else if (id == "RES" && TryReadNonNegativeInt(row, "resmin", out minimum) && minimum == 1
                && TryReadNonNegativeInt(row, "resmax", out maximum) && maximum == 6
                && TryReadNonNegativeInt(row, "resaug", out augmented) && augmented == 0)
                attributes.Add(new(id, minimum, maximum, augmented));
            else return false;
        }
        if (!TryReadAttributeRange(row, "ini", out int imin, out int imax, out int iaug)
            || !TryReadMovement(row, out var movement)
            || !TryReadQualities(row, CharacterCreationCentaurNaturalWeapon10680.MetatypeId, out var qualities, out var qualityBlocker)
            || qualityBlocker is not null
            || !qualities.Select(q => q.Name).SequenceEqual(new[]
                { "Low-Light Vision", "Thermographic Vision", "Natural Weapon: Kick (Centaur)", "Magic Sense" })
            || qualities.Any(q => !string.Equals(q.Polarity, "Positive", StringComparison.OrdinalIgnoreCase))) return false;
        try
        {
            option = new(CharacterCreationCentaurNaturalWeapon10680.MetatypeId, "Centaur", "Metasapient", book, page,
                karma, checked(karma * context.MetatypeKarmaMultiplier.Value), attributes,
                new(imin, imax, iaug, context.MinimumInitiativeDiceFallback.Value), movement, qualities, [], false,
                [CharacterCreationMetatypeCatalogBlockers.SpecialSemanticsUnsupported],
                [$"metatypes.xml#metatype:{CharacterCreationCentaurNaturalWeapon10680.MetatypeId}"])
            { BaseBonuses = new(0, 0, 150) };
            return true;
        }
        catch (OverflowException) { return false; }
    }
}
