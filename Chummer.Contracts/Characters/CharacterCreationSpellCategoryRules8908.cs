using System.Xml;
using System.Xml.Linq;

namespace Chummer.Contracts.Characters;

// Contextual source inputs, never a claim that a compiler/consumer has executed.
// Kept outside the saved Magic catalog/projection identity. The source ledger
// binds these to its retained current catalog and an actual compiler observation.
public sealed record CharacterCreationSpellCategorySource8908(
    string CategoryXml, string SpellsDigest, string SkillXml,
    string SkillsDigest, string SkillsCustomDigest);

public sealed record CharacterCreationSpellCategorySelection8908(
    string Category, string Type, string Mode, string Skill,
    string? CategoryAttribute, bool ExplicitOverride);

public static class CharacterCreationSpellCategoryRules8908
{
    // Spell.Skill precedence: explicit spell override, then matching category;
    // an available mode attribute replaces useskill. No name-based defaults.
    public static bool TrySelect(XElement spell, XElement category,
        bool alchemical, bool barehandedAdept,
        out CharacterCreationSpellCategorySelection8908? selection)
    {
        selection = null;
        ArgumentNullException.ThrowIfNull(spell);
        ArgumentNullException.ThrowIfNull(category);
        if (alchemical && barehandedAdept || spell.Name != "spell"
            || !TryScalar(spell, "category", out string name)
            || !TryScalar(spell, "type", out string type) || type is not ("M" or "P")
            || !IsCategory(category) || category.Value != name) return false;

        var overrides = spell.Elements("useskill").ToArray();
        if (overrides.Length > 1 || overrides.Any(e => e.HasAttributes || e.HasElements)) return false;
        string skill = overrides.FirstOrDefault()?.Value ?? string.Empty;
        bool explicitOverride = skill.Length != 0;
        string mode = alchemical ? "alchemical" : barehandedAdept ? "barehanded-adept" : "ordinary";
        string? attribute = null;
        if (!explicitOverride)
        {
            attribute = alchemical && category.Attribute("alchemicalskill") is not null ? "alchemicalskill"
                : barehandedAdept && category.Attribute("barehandedadeptskill") is not null ? "barehandedadeptskill"
                : "useskill";
            skill = (string?)category.Attribute(attribute) ?? string.Empty;
        }
        if (!Literal(skill)) return false;
        selection = new(name, type, mode, skill, attribute, explicitOverride);
        return true;
    }

    public static bool TryResolve(XElement spell, CharacterCreationSpellCategorySource8908? source,
        bool alchemical, bool barehandedAdept,
        out CharacterCreationSpellCategorySelection8908? selection)
    {
        selection = null;
        if (source is null || !CharacterCreationMagicResonanceDigest.IsCanonical(source.SpellsDigest)
            || !CharacterCreationMagicResonanceDigest.IsCanonical(source.SkillsDigest)
            || !CharacterCreationMagicResonanceDigest.IsCanonical(source.SkillsCustomDigest)) return false;
        try
        {
            XElement category = Parse(source.CategoryXml), skill = Parse(source.SkillXml);
            if (!TrySelect(spell, category, alchemical, barehandedAdept, out var selected)
                || skill.Name != "skill" || skill.HasAttributes
                || !TryScalar(skill, "id", out string id) || !Guid.TryParse(id, out var guid) || guid == Guid.Empty
                || !TryScalar(skill, "name", out string name) || name != selected!.Skill
                || !TryScalar(skill, "attribute", out _)
                || !TryScalar(skill, "category", out string skillCategory)
                || !skillCategory.EndsWith(" Active", StringComparison.Ordinal)) return false;
            selection = selected;
            return true;
        }
        catch (XmlException) { return false; }
        catch (ArgumentException) { return false; }
    }

    public static bool IsCategory(XElement row) => row is not null && row.Name == "category" && !row.HasElements
        && Literal(row.Value) && row.Nodes().All(n => n is XText and not XCData)
        && row.Attributes().All(a => a.Name.Namespace == XNamespace.None
            && a.Name.LocalName is "useskill" or "alchemicalskill" or "barehandedadeptskill");

    private static bool Literal(string value) => !string.IsNullOrWhiteSpace(value)
        && value == value.Trim() && !value.Any(char.IsControl);

    private static bool TryScalar(XElement parent, string name, out string value)
    {
        var rows = parent.Elements(name).ToArray();
        value = rows is [var row] && !row.HasAttributes && !row.HasElements ? row.Value : string.Empty;
        return Literal(value);
    }

    private static XElement Parse(string xml)
    {
        using var input = new StringReader(xml);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1048576 });
        return XElement.Load(reader);
    }
}
