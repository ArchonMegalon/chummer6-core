using System.Globalization;
using System.Xml.Linq;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    internal sealed record ZeroCapacityWare10551(Guid InstanceId, Guid SourceId, Guid GradeSourceId);

    // This is a calculation witness from the existing reconciled owner compiler,
    // never permission to acquire ware or trust a saved capacity/Essence total.
    internal bool TryEvaluateZeroCapacityWare10551(XElement calculation, XElement node,
        out ZeroCapacityWare10551? capacity)
    {
        capacity = null;
        if (node.Name != "cyberware" || node.Parent?.Name != "cyberwares"
            || !ReferenceEquals(node.Parent.Parent, calculation)
            || !MatchesAmmunitionGraph5701(calculation)) return false;

        // Native storage uses cyberwares/cyberware for both catalogs. ReadContainer
        // has already resolved this discriminator against the actual source receipt.
        string kind = Text(node, "improvementsource", "Cyberware");
        var matches = ware.Where(item => item.Owner.Kind == kind && kind is ("Cyberware" or "Bioware")
            && item.Owner.Id == Id(node, "guid")).ToArray();
        if (matches is not [var matched]) return false;
        var owner = matched.Owner;
        if (!ReferenceEquals(owner.Saved.Parent?.Parent, root)
            || CharacterCreationOwnedGearGraph1233.GraphDigest(owner.Saved)
                != CharacterCreationOwnedGearGraph1233.GraphDigest(node)
            || Id(node, "sourceid") != owner.SourceId
            || Flag(node, "addtoparentcapacity", false) || Flag(node, "inheritattributes", false)
            || Text(node, "limbslot", "").Length != 0 || Text(node, "limbslotcount", "").Length != 0
            || Text(node, "hasmodularmount", "").Length != 0 || Text(node, "plugsintomodularmount", "").Length != 0
            || Text(node, "parentid", "") is not ("" or "00000000-0000-0000-0000-000000000000")) return false;

        // Reuse the reconciled source/grade/effect compiler, then bound only this
        // flat reservoir witness. Ordinary rating, grade and Bioware bonus metadata
        // are not capacity consumers. Unknown nested/source mechanics remain closed.
        if (!OrdinaryWareSource10559(owner)
            || Text(owner.Source, "capacity") != "0" || Text(node, "capacity") != "0") return false;
        foreach (string field in new[] { "children", "gears", "gear", "addgears", "weapons", "addweapon",
            "mods", "armormods", "accessories", "cyberwares", "biowares", "pairbonus", "wirelessbonus", "wirelesspairbonus" })
            if (!Empty3474(node, field) || !Empty3474(owner.Source, field)) return false;

        if (!MatchesAmmunitionGraph5701(calculation)) return false;
        capacity = new(owner.Id, owner.SourceId, Id(matched.Grade, "id"));
        return true;
    }

    private static bool OrdinaryWareSource10559(Owner owner)
    {
        // These are the existing ordinary purchase source fields, plus retained
        // scalar display fields. Bonus is consumed by CompileContainer and exact
        // improvement reconciliation; banned/forced grades are checked by ReadWare.
        foreach (var field in owner.Source.Elements())
        {
            if (field.Name.Namespace != XNamespace.None) return false;
            string name = field.Name.LocalName;
            if (name == "bannedgrades")
            {
                if (!Container10559(field) || field.Elements().Any(grade => grade.Name != "grade"
                    || grade.HasAttributes || grade.HasElements)) return false;
            }
            else if (owner.Kind == "Bioware" && name == "bonus") continue;
            else if (owner.Kind == "Bioware" && name is ("required" or "forbidden"))
            {
                // Same bounded predicate grammar as BiowareCharacterAdmission.
                // This checks source shape, not acquisition permission; the private
                // archived Create history still proves the original admission.
                if (!Container10559(field) || field.Elements().Any(group =>
                    group.Name.LocalName is not ("oneof" or "allof") || !Container10559(group)
                    || !group.HasElements || group.Elements().Any(condition =>
                        condition.Name.LocalName is not ("bioware" or "cyberware" or "quality" or "metatype")
                        || condition.HasAttributes || condition.HasElements))) return false;
            }
            else if (field.HasAttributes || field.HasElements
                || !(new[] { "id", "name", "translate", "category", "ess", "capacity", "avail", "cost",
                    "source", "page", "altpage", "rating", "minrating", "forcegrade" }.Contains(name)
                    || owner.Kind == "Bioware" && name is ("limit" or "isgeneware" or "notes"))) return false;
        }

        // SelectCyberware/ordinary purchase uses one, not zero, as the omitted
        // minimum for a rated source. Do not admit a saved zero rating through the
        // general owner compiler's legacy default minimum.
        if (!int.TryParse(Text(owner.Source, "rating", "0"), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int maximum) || maximum < 0
            || Node(owner.Source, "rating") is null && Node(owner.Source, "minrating") is not null
            || !int.TryParse(Text(owner.Source, "minrating", maximum == 0 ? "0" : "1"), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int minimum) || minimum < 0 || minimum > maximum)
            return false;
        return owner.Rating >= minimum && owner.Rating <= maximum;
    }

    private static bool Container10559(XElement node) => !node.HasAttributes
        && node.Nodes().All(child => child is XElement
            || child is XText text && string.IsNullOrWhiteSpace(text.Value));
}
