using System.Globalization;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Rulesets.Sr6;

namespace Chummer.Infrastructure.Xml;

internal interface ICharacterSpellDefenseQueries
{
    CharacterSpellDefenseSection ParseSpellDefense(CharacterDocument document);
}

public sealed partial class CharacterSectionService : ICharacterSpellDefenseQueries
{
    public CharacterSpellDefenseSection ParseSpellDefense(CharacterDocument document)
    {
        XElement character = LoadCharacterRoot(document.Content);
        return IsSr6(character, document.ProjectionRulesetId)
            ? Sr6SpellDefenseProjection.Parse(document)
            : ParseLegacySpellDefense(character);
    }

    private static (string? Edition, string? Authority) ProjectionEditions(XElement character, string? rulesetId)
    {
        string? edition = CharacterXmlEditionResolver.Resolve(character, allowEmptyEdition: true);
        string? authority = RulesetDefaults.NormalizeOptional(rulesetId);
        if (authority is not (null or RulesetDefaults.Sr4 or RulesetDefaults.Sr5 or RulesetDefaults.Sr6)
            || (authority is not null && edition is not null && authority != edition))
            throw new System.Xml.XmlException("Character edition conflicts with the section projection ruleset.");

        return (edition, authority);
    }

    private static bool IsNativeSr6(XElement character, string? rulesetId)
        => ProjectionEditions(character, rulesetId).Edition == RulesetDefaults.Sr6;

    private static bool IsAuthorizedSr6Equipment(XElement character, string? rulesetId)
    {
        // Preserve the string API: equipment catalog profiles require workspace authority.
        return ProjectionEditions(character, rulesetId) == (RulesetDefaults.Sr6, RulesetDefaults.Sr6);
    }

    private static CharacterSr6WeaponSummary? ReadSr6WeaponSummary(XElement item)
    {
        try
        {
            XElement? profile = ReadSr6EquipmentProfile(item, "weapon");
            if (profile is null)
                return null;
            (string hash, string[] sources, Sr6CreationEquipmentTrait[] traits) = ReadSr6EquipmentProvenance(profile);
            XElement weapon = EquipmentElement(profile, "weapon")!;
            EquipmentMembers(weapon, "ammunitionincluded", "minimumcarrystrength", "includedaccessories", "attack");
            if (EquipmentAttribute(weapon, "scope") != "catalog-statistics"
                || EquipmentBoolean(EquipmentText(weapon, "ammunitionincluded")))
                return null;

            Sr6CreationWeaponAttackProfile[] attacks = weapon.Elements("attack")
                .Select(attack => ReadSr6EquipmentAttack(attack, sources)).ToArray();
            if (attacks.Length == 0 || attacks.Select(attack => attack.Id).Distinct(StringComparer.Ordinal).Count() != attacks.Length)
                return null;
            string[] accessories = EquipmentRows(EquipmentElement(weapon, "includedaccessories")!, "accessory")
                .Select(accessory => EquipmentAttribute(accessory, "id")!).ToArray();
            if (accessories.Distinct(StringComparer.Ordinal).Count() != accessories.Length)
                return null;

            return new(new(attacks, accessories,
                EquipmentOptionalNumber(EquipmentText(weapon, "minimumcarrystrength", optional: true), minimum: 1), traits),
                AmmunitionIncluded: false, sources, hash);
        }
        catch (FormatException)
        {
            // Malformed or incomplete catalog statistics are unavailable, never zero-filled.
            return null;
        }
    }

    private static CharacterSr6ArmorSummary? ReadSr6ArmorSummary(XElement item)
    {
        try
        {
            XElement? profile = ReadSr6EquipmentProfile(item, "armor");
            if (profile is null)
                return null;
            (string hash, string[] sources, Sr6CreationEquipmentTrait[] traits) = ReadSr6EquipmentProvenance(profile);
            XElement armor = EquipmentElement(profile, "armor")!;
            EquipmentMembers(armor, "defenseratingbonus", "modificationcapacity");
            return new(new(EquipmentNumber(EquipmentText(armor, "defenseratingbonus")),
                EquipmentNumber(EquipmentText(armor, "modificationcapacity"))), traits, sources, hash);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static XElement? ReadSr6EquipmentProfile(XElement item, string kind)
    {
        XElement? profile = EquipmentElement(item, "sr6equipmentprofile", optional: true);
        if (profile is null || EquipmentAttribute(profile, "schema") != "chummer.sr6.equipment-profile.v1")
            return null;
        EquipmentMembers(profile, "sourcesha256", "sources", "traits", kind);
        _ = EquipmentElement(profile, kind);
        return profile;
    }

    private static (string Hash, string[] Sources, Sr6CreationEquipmentTrait[] Traits) ReadSr6EquipmentProvenance(XElement profile)
    {
        string hash = EquipmentText(profile, "sourcesha256")!;
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit))
            throw new FormatException("Invalid SR6 equipment source digest.");
        string[] sources = EquipmentRows(EquipmentElement(profile, "sources")!, "anchor")
            .Select(EquipmentLeafText).ToArray();
        if (sources.Length == 0 || sources.Distinct(StringComparer.Ordinal).Count() != sources.Length)
            throw new FormatException("Invalid SR6 equipment source anchors.");
        Sr6CreationEquipmentTrait[] traits = EquipmentRows(EquipmentElement(profile, "traits")!, "trait")
            .Select(trait => new Sr6CreationEquipmentTrait(EquipmentAttribute(trait, "id")!,
                EquipmentOptionalNumber(EquipmentAttribute(trait, "value", optional: true), int.MinValue),
                EquipmentSource(trait, sources))).ToArray();
        if (traits.Select(trait => trait.Id).Distinct(StringComparer.Ordinal).Count() != traits.Length)
            throw new FormatException("Duplicate SR6 equipment trait.");
        return (hash, sources, traits);
    }

    private static Sr6CreationWeaponAttackProfile ReadSr6EquipmentAttack(XElement attack, string[] sources)
    {
        EquipmentMembers(attack, "skill", "requiredweaponspecialization", "damage", "attackratings",
            "firemodes", "magazineoptions", "maximumrangemeters");
        XElement damage = EquipmentElement(attack, "damage")!;
        EquipmentMembers(damage);
        string kind = EquipmentAttribute(damage, "kind")!;
        int? damageValue = EquipmentOptionalNumber(EquipmentAttribute(damage, "base", optional: true));
        string? payload = EquipmentAttribute(damage, "payload", optional: true);
        if (kind is not ("physical" or "stun" or "payload" or "none")
            || (kind == "payload" ? payload is null || damageValue is not null : damageValue is null)
            || (kind == "none" && (damageValue != 0 || payload is null)))
            throw new FormatException("Invalid SR6 weapon damage.");
        XElement ratings = EquipmentElement(attack, "attackratings")!;
        XElement[] ranges = EquipmentRows(ratings, "range");
        string[] rangeIds = ["close", "near", "medium", "far", "extreme"];
        Dictionary<string, int?> values = new(StringComparer.Ordinal);
        foreach (XElement range in ranges)
        {
            EquipmentMembers(range);
            string id = EquipmentAttribute(range, "id")!;
            bool available = EquipmentBoolean(EquipmentAttribute(range, "available"));
            int? value = EquipmentOptionalNumber(EquipmentAttribute(range, "base", optional: true));
            if (!rangeIds.Contains(id, StringComparer.Ordinal) || available != value.HasValue || !values.TryAdd(id, value))
                throw new FormatException("Invalid SR6 weapon range rating.");
        }
        if (values.Count != rangeIds.Length)
            throw new FormatException("Incomplete SR6 weapon range ratings.");

        string[] modes = EquipmentRows(EquipmentElement(attack, "firemodes")!, "mode").Select(EquipmentLeafText).ToArray();
        if (modes.Distinct(StringComparer.Ordinal).Count() != modes.Length)
            throw new FormatException("Duplicate SR6 weapon fire mode.");
        Sr6CreationWeaponMagazine[] magazines = EquipmentRows(EquipmentElement(attack, "magazineoptions")!, "magazine")
            .Select(magazine => new Sr6CreationWeaponMagazine(EquipmentNumber(EquipmentAttribute(magazine, "capacity"), 1),
                EquipmentAttribute(magazine, "feed")!)).ToArray();
        if (magazines.Distinct().Count() != magazines.Length)
            throw new FormatException("Duplicate SR6 weapon magazine option.");

        return new(EquipmentAttribute(attack, "id")!, EquipmentText(attack, "skill")!,
            EquipmentText(attack, "requiredweaponspecialization", optional: true), damageValue, kind,
            EquipmentBoolean(EquipmentAttribute(damage, "electrical")), payload,
            new(values["close"], values["near"], values["medium"], values["far"], values["extreme"]),
            EquipmentAttribute(ratings, "addattribute", optional: true), modes, magazines,
            EquipmentOptionalNumber(EquipmentText(attack, "maximumrangemeters", optional: true), 1), EquipmentSource(attack, sources));
    }

    private static XElement? EquipmentElement(XElement parent, string name, bool optional = false)
    {
        XElement[] matches = parent.Elements().Where(child => child.Name.LocalName == name).Take(2).ToArray();
        if (matches.Length == 0 && optional)
            return null;
        if (matches.Length != 1 || matches[0].Name != name)
            throw new FormatException($"Missing or ambiguous SR6 equipment field '{name}'.");
        return matches[0];
    }

    private static XElement[] EquipmentRows(XElement parent, string name)
    {
        EquipmentMembers(parent, name);
        return parent.Elements().ToArray();
    }

    private static void EquipmentMembers(XElement parent, params string[] names)
    {
        if (parent.Elements().Any(child => !names.Any(name => child.Name == name))
            || parent.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)))
            throw new FormatException("Unexpected SR6 equipment content.");
    }

    private static string EquipmentLeafText(XElement element)
    {
        if (element.HasElements || string.IsNullOrWhiteSpace(element.Value))
            throw new FormatException("Invalid SR6 equipment text.");
        return element.Value.Trim();
    }

    private static string? EquipmentText(XElement parent, string name, bool optional = false)
        => EquipmentElement(parent, name, optional) is { } element ? EquipmentLeafText(element) : null;

    private static string? EquipmentAttribute(XElement element, string name, bool optional = false)
    {
        XAttribute[] attributes = element.Attributes().Where(attribute => attribute.Name.LocalName == name).Take(2).ToArray();
        if (attributes.Length == 0 && optional)
            return null;
        if (attributes.Length != 1 || attributes[0].Name != name || string.IsNullOrWhiteSpace(attributes[0].Value))
            throw new FormatException($"Missing or ambiguous SR6 equipment attribute '{name}'.");
        return attributes[0].Value.Trim();
    }

    private static int EquipmentNumber(string? text, int minimum = 0)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < minimum)
            throw new FormatException("Invalid SR6 equipment integer.");
        return value;
    }

    private static int? EquipmentOptionalNumber(string? text, int minimum = 0)
        => text is null ? null : EquipmentNumber(text, minimum);

    private static bool EquipmentBoolean(string? text)
        => bool.TryParse(text, out bool value) ? value : throw new FormatException("Invalid SR6 equipment flag.");

    private static string EquipmentSource(XElement element, string[] sources)
    {
        string source = EquipmentAttribute(element, "source")!;
        return sources.Contains(source, StringComparer.Ordinal) ? source : throw new FormatException("Unlisted SR6 equipment source.");
    }

    private static CharacterSr6SkillValues? ReadSr6SkillValues(XElement skill)
    {
        string? level = ReadSr6OptionalText(skill, "sr6level");
        int? comprehensionBonus = ReadSr6OptionalInt(skill, "sr6comprehensionbonus");
        string? unratedText = ReadSr6OptionalText(skill, "sr6unrated");
        bool? unrated = null;
        if (unratedText is not null)
        {
            if (!bool.TryParse(unratedText, out bool value))
                throw new System.Xml.XmlException("Invalid SR6 unrated skill flag.");
            unrated = value;
        }

        int? rating = null;
        // Native active ratings store the pool rating and purchased increase separately.
        // Language levels and unrated knowledge must never become SR5 numeric ratings.
        if (!ParseBool(ReadValue(skill, "isknowledge")) && level is null && unrated != true)
        {
            int? pool = ReadSr6OptionalInt(skill, "base", nonNegative: true);
            int? karma = ReadSr6OptionalInt(skill, "karma", nonNegative: true);
            if (pool.HasValue && karma.HasValue)
            {
                long total = (long)pool.Value + karma.Value;
                if (total > int.MaxValue)
                    throw new System.Xml.XmlException("Invalid SR6 skill rating.");
                // Empty classification metadata is unknown, not permission to display an active rating.
                // Still validate saved numeric components before suppressing that display value.
                if (skill.Element("sr6level") is null
                    && (unrated.HasValue || skill.Element("sr6unrated") is null))
                    rating = (int)total;
            }
        }

        CharacterSr6SkillSpecialization[] specializations = skill.Element("specs")?.Elements("spec")
            .Select(spec => new CharacterSr6SkillSpecialization(
                ReadValue(spec, "name"), ReadSr6OptionalInt(spec, "sr6dicebonus")))
            .Where(spec => !string.IsNullOrWhiteSpace(spec.Name))
            .ToArray() ?? [];
        return rating is null && level is null && comprehensionBonus is null && unrated is null
            && specializations.Length == 0
            ? null
            : new(rating, level, comprehensionBonus, unrated, specializations);
    }

    private static CharacterSr6QualityValues? ReadSr6QualityValues(XElement quality)
    {
        string? id = ReadSr6OptionalText(quality, "sr6id");
        string? family = ReadSr6OptionalText(quality, "sr6family");
        int? cost = ReadSr6OptionalInt(quality, "sr6karmacost");
        XElement? savedRating = ReadSr6OptionalElement(quality, "sr6rating");
        CharacterSr6QualityRating? rating = null;
        if (savedRating is not null)
        {
            if (savedRating.HasElements || !string.IsNullOrWhiteSpace(savedRating.Value))
                throw new System.Xml.XmlException("Invalid SR6 quality rating structure.");
            int? total = ReadSr6OptionalInteger(savedRating.Attribute("total")?.Value, "sr6rating/@total", true);
            int? innate = ReadSr6OptionalInteger(savedRating.Attribute("innate")?.Value, "sr6rating/@innate", true);
            int? purchased = ReadSr6OptionalInteger(savedRating.Attribute("purchased")?.Value, "sr6rating/@purchased", true);
            if (total.HasValue && innate.HasValue && purchased.HasValue
                && (long)innate.Value + purchased.Value != total.Value)
                throw new System.Xml.XmlException("Conflicting SR6 quality rating components.");
            rating = new(total, innate, purchased);
        }

        return id is null && family is null && cost is null && rating is null
            ? null
            : new(id, family, cost, rating);
    }

    private static XElement? ReadSr6OptionalElement(XElement parent, string name)
    {
        XElement[] elements = parent.Elements(name).Take(2).ToArray();
        if (elements.Length > 1)
            throw new System.Xml.XmlException($"Duplicate SR6 field '{name}'.");
        return elements.FirstOrDefault();
    }

    private static string? ReadSr6OptionalText(XElement parent, string name)
    {
        XElement? element = ReadSr6OptionalElement(parent, name);
        if (element is null)
            return null;
        if (element.HasElements)
            throw new System.Xml.XmlException($"Invalid SR6 field '{name}'.");
        // Optional display metadata can be explicitly empty in a saved runner.
        return string.IsNullOrWhiteSpace(element.Value) ? null : element.Value.Trim();
    }

    private static int? ReadSr6OptionalInt(XElement parent, string name, bool nonNegative = false)
        => ReadSr6OptionalInteger(ReadSr6OptionalText(parent, name), name, nonNegative);

    private static int? ReadSr6OptionalInteger(string? text, string name, bool nonNegative)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            || (nonNegative && value < 0))
            throw new System.Xml.XmlException($"Invalid SR6 integer '{name}'.");
        return value;
    }
}
