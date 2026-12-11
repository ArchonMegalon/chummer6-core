using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

internal static partial class CharacterCreationMetatypeCatalogProjector
{
    // Read authority for a bounded contribution, deliberately separate from
    // option admission. The caller must be the current Life Modules context.
    internal static bool TryProjectSasquatchSource10724(XElement row,
        CharacterCreationMetatypeSourceContextAuthority context,
        out CharacterCreationMetatypeOptionProjection option)
    {
        option = null!;
        if (!context.IsAuthoritative || context.Blockers.Count != 0
            || context.MetatypeKarmaMultiplier is not >= 0 || context.MinimumInitiativeDiceFallback is not >= 0
            || !CharacterCreationFinalizationDigest.IsCanonical(context.AuthorityDigest)
            || row.Name != "metatype" || row.HasAttributes
            || Read(row, "id") != CharacterCreationSasquatch10724.MetatypeId
            || Read(row, "name") != "Sasquatch" || Read(row, "category") != "Metasapient"
            || row.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
            || row.Elements().Any(e => !SupportedBaseFields.Contains(e.Name.LocalName) && e.Name != "powers" && e.Name != "addweapon")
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
            new XElement("enableattribute", new XElement("name", "MAG")),
            new XElement("enabletab", new XElement("name", "critter")), new XElement("lifestylecost", 100));
        if (row.Element("bonus") is not { } sourceBonus
            || !XNode.DeepEquals(XElement.Parse(sourceBonus.ToString(SaveOptions.DisableFormatting)), bonus)
            || row.Element("powers") is not { HasAttributes: false } powers
            || powers.Elements().Count() != 3
            || !XNode.DeepEquals(powers.Elements().ElementAt(0), new XElement("power", "Dual Natured"))
            || !XNode.DeepEquals(powers.Elements().ElementAt(1), new XElement("power", "Mimicry"))
            || !XNode.DeepEquals(powers.Elements().ElementAt(2), new XElement("power",
                new XAttribute("select", "Claws: DV ({STR} + 1)P, AP -, +1 Reach"), "Natural Weapon"))
            || Read(row, "addweapon") != "Claws (Sasquatch)"
            || !XNode.DeepEquals(row.Element("qualities") is { } qs ? XElement.Parse(qs.ToString(SaveOptions.DisableFormatting)) : null, new XElement("qualities", new XElement("negative",
                new XElement("quality", new XAttribute("removable", "True"), "Uneducated"))))) return false;

        var attributes = new List<CharacterCreationMetatypeAttributeProjection>();
        foreach (var (id, prefix) in AttributeFields)
        {
            if (TryReadAttributeRange(row, prefix, out int minimum, out int maximum, out int augmented))
                attributes.Add(new(id, minimum, maximum, augmented));
            else return false;
        }
        if (!TryReadAttributeRange(row, "ini", out int imin, out int imax, out int iaug)
            || !TryReadMovement(row, out var movement)) return false;
        try
        {
            option = new(CharacterCreationSasquatch10724.MetatypeId, "Sasquatch", "Metasapient", book, page,
                karma, checked(karma * context.MetatypeKarmaMultiplier.Value), attributes,
                new(imin, imax, iaug, context.MinimumInitiativeDiceFallback.Value), movement, [new("Uneducated", "Negative", [$"metatypes.xml#metatype:{CharacterCreationSasquatch10724.MetatypeId}/qualities/negative/quality:Uneducated"])], [], false,
                [CharacterCreationMetatypeCatalogBlockers.SpecialSemanticsUnsupported],
                [$"metatypes.xml#metatype:{CharacterCreationSasquatch10724.MetatypeId}"])
            { BaseBonuses = new(0, 0, 100) };
            return true;
        }
        catch (OverflowException) { return false; }
    }
}
