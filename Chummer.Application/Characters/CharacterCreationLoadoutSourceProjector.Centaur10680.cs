using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public static partial class CharacterCreationLoadoutSourceProjector
{
    internal static bool TryBuildCentaurKick10680(XElement source, XElement category, Guid owner, Guid parent, out XElement saved)
    {
        saved = new XElement("weapon");
        // This bounded grant is not a purchase-catalog exception. Reuse the
        // existing native Save fields after validating every source mechanic.
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["id"] = CharacterCreationCentaurNaturalWeapon10680.WeaponId, ["name"] = "Kick (Centaur)",
            ["category"] = "Quality", ["type"] = "Melee", ["conceal"] = "0", ["accuracy"] = "Physical",
            ["reach"] = "1", ["damage"] = "({STR}+2)P", ["ap"] = "+1", ["mode"] = "0", ["rc"] = "0",
            ["ammo"] = "0", ["avail"] = "0", ["cost"] = "0", ["allowaccessory"] = "False",
            ["hide"] = "", ["useskill"] = "Unarmed Combat"
        };
        if (category.Name != "category" || category.HasElements || category.Value != "Quality"
            || category.Attributes().Any(a => a.Name.Namespace != XNamespace.None || a.Name.LocalName is not ("type" or "translate"))
            || owner == Guid.Empty || parent == Guid.Empty || owner == parent
            || source.Name != "weapon" || source.HasAttributes
            || source.Elements().Count() != fields.Count + 2
            || source.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
            || source.Elements().Any(e => e.Name.Namespace != XNamespace.None || e.HasAttributes || e.HasElements)
            || source.DescendantsAndSelf().Any(e => e.Nodes().Any(n => n is not XElement && n is not XComment
                && (n is not XText text || text.GetType() != typeof(XText)))
                || e.HasElements && e.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
            || fields.Any(pair => source.Element(pair.Key)?.Value != pair.Value)
            || string.IsNullOrWhiteSpace(Value(source, "source")) || string.IsNullOrWhiteSpace(Value(source, "page"))) return false;
        var line = new CharacterCreationLoadoutLine("weapon:" + fields["id"], "weapon", Guid.Parse(fields["id"]),
            fields["name"], fields["category"], 1, 0, 0, 0, CharacterCreationGearLegality.Legal,
            Value(source, "source"), Value(source, "page"), [], "", "", "", "", "");
        saved = Common(source, line, owner.ToString("D"));
        AddWeaponFields(saved, source, category);
        saved.SetElementValue("parentid", parent.ToString("D"));
        return true;
    }
}
