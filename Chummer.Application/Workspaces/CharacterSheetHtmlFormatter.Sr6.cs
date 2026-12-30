using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Workspaces;

internal sealed partial class CharacterSheetHtmlFormatter
{
    private bool IsSr6 => string.Equals(_envelope.RulesetId, "sr6", StringComparison.OrdinalIgnoreCase);
    private Sr6SheetDerivedSection? _sr6Derived;

    private void Sr6SpellDefense()
    {
        IReadOnlyList<CharacterSpellDefenseMetricSummary>? metrics =
            Section<CharacterSpellDefenseSection>("spelldefense")?.Metrics;
        Items("Spell defense", metrics?.Count > 0 ? metrics : null,
            metric => new Entry(metric.Label, Fields(
                ("Baseline dice pool", metric.BaseValue), ("Formula", metric.Formula))));
    }

    private void Sr6Awakening(CharacterAwakeningSection? awakening)
    {
        XElement? character = null;
        if (awakening is not null)
        {
            try
            {
                using var reader = XmlReader.Create(new StringReader(_envelope.Payload),
                    new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                XElement? root = XDocument.Load(reader).Root;
                if (root?.Name == "character") character = root;
            }
            catch (XmlException)
            {
                // A failed observation cannot establish saved awakening facts.
            }
        }
        if (character is null || awakening is null)
        {
            Availability(Unavailable);
            return;
        }

        Availability("Saved SR6 awakening flags; magical effects and derived pools are not evaluated.");
        _html.Append(Fields(
            ("Magic enabled", SavedFlag("magenabled", awakening.MagEnabled)),
            ("Resonance enabled", SavedFlag("resenabled", awakening.ResEnabled)),
            ("Adept", SavedFlag("adept", awakening.Adept)),
            ("Magician", SavedFlag("magician", awakening.Magician)),
            ("Technomancer", SavedFlag("technomancer", awakening.Technomancer))));

        object SavedFlag(string name, bool projected)
        {
            // The shared DTO defaults missing and malformed flags to false. Only
            // print a boolean when one plain saved field proves that DTO value.
            XElement[] fields = character.Elements().Where(e => e.Name.LocalName == name).Take(2).ToArray();
            return fields.Length == 1 && fields[0].Name == name && !fields[0].HasElements
                && !fields[0].HasAttributes && bool.TryParse(fields[0].Value.Trim(), out bool saved)
                && saved == projected ? (object)projected : Unavailable;
        }
    }

    private void Sr6Attributes()
        => Table("Attributes", ["Attribute", "Natural rating", "Permanent bonus", "Effective rating"],
            _sr6Derived?.Attributes.Select(a => new object?[]
            {
                a.AttributeId, Number(a.NaturalRating), Number(a.PermanentBonus), Number(a.EffectiveRating)
            }));

    private void Sr6Derived()
    {
        Start("Derived statistics");
        Availability("Saved SR6 passive values and play counters; situational effects and equipped armor are not resolved here.");
        _html.Append(Fields(
            ("Physical track", Number(_sr6Derived?.PhysicalMonitor)),
            ("Physical damage (filled boxes)", Number(_sr6Derived?.PhysicalDamage)),
            ("Stun track", Number(_sr6Derived?.StunMonitor)),
            ("Stun damage (filled boxes)", Number(_sr6Derived?.StunDamage)),
            ("Overflow capacity (boxes)", Number(_sr6Derived?.OverflowCapacity)),
            ("Overflow damage (boxes)", Number(_sr6Derived?.OverflowDamage)),
            ("Available Edge", Number(_sr6Derived?.AvailableEdge)),
            ("Initiative base", Number(_sr6Derived?.InitiativeBase)),
            ("Initiative dice (D6)", Number(_sr6Derived?.InitiativeDice)),
            ("Unarmored Defense Rating", Number(_sr6Derived?.UnarmoredDefenseRating)),
            ("Defense dice pool", Number(_sr6Derived?.DefenseDicePool)),
            ("Unarmed Attack Rating", Number(_sr6Derived?.UnarmedAttackRating)),
            ("Essence", Unavailable)));
        End();
    }

    private static Entry Sr6SkillEntry(CharacterSkillSummary skill)
    {
        CharacterSr6SkillValues? value = skill.Sr6;
        bool language = !string.IsNullOrWhiteSpace(value?.LanguageLevel);
        string details = Fields(("Category", skill.Category),
            ("Kind", language ? "Language" : skill.IsKnowledge ? "Knowledge" : "Active"),
            ("Rating", language ? "Language level" : value?.Unrated == true ? "Unrated" : Number(value?.Rating)));
        if (language || value?.ComprehensionBonus is not null)
            details += Fields(("Language level", (object?)value?.LanguageLevel ?? Unavailable),
                ("Comprehension bonus", Number(value?.ComprehensionBonus)));
        if (value?.Unrated is not null) details += Fields(("Unrated", value.Unrated));
        if (!language && value?.Unrated != true) details += Fields(("Dice pool", Unavailable));

        // A saved specialization bonus is not an effective skill or test pool.
        var specializations = value?.Specializations ?? skill.Specializations
            .Select(name => new CharacterSr6SkillSpecialization(name, null)).ToArray();
        details += string.Concat(specializations.Select(s => Fields(("Specialization", s.Name),
            ("Specialization dice bonus", Number(s.DicePoolBonus)))));
        return new Entry(Name(skill.Name, skill.CustomName, "Unnamed skill"), details, skill.Notes);
    }

    private static Entry Sr6QualityEntry(CharacterQualitySummary quality)
    {
        CharacterSr6QualityValues? value = quality.Sr6;
        return new Entry(Name(quality.Name, quality.CustomName), Fields(
            ("Source", quality.Source), ("Quality ID", value?.Id), ("Family ID", value?.FamilyId),
            ("Karma cost (positive spends, negative grants)", value?.KarmaCost is { } cost ? Signed(cost) : Unavailable),
            ("Rating", Number(value?.Rating?.Total)), ("Innate rating", Number(value?.Rating?.Innate)),
            ("Purchased rating", Number(value?.Rating?.Purchased))), quality.Notes);
    }

    private static Entry Sr6WeaponEntry(CharacterWeaponSummary weapon)
    {
        string details = Fields(("Category", weapon.Category), ("Cost", weapon.Cost), ("Source", weapon.Source));
        if (weapon.Sr6 is not { } value)
            return new Entry(Name(weapon.Name, weapon.CustomName), details + Fields(("SR6 weapon statistics", Unavailable)), weapon.Notes);

        details += Fields(("Statistics", "Saved catalog values; ammunition, equipped state and attack totals are not resolved."),
            ("Ammunition included", value.AmmunitionIncluded),
            ("Minimum carry Strength", Number(value.Profile.MinimumCarryStrength)),
            ("Included accessories", string.Join(", ", value.Profile.IncludedAccessoryIds)),
            ("Source anchors", string.Join(", ", value.SourceAnchorIds)));
        foreach (Sr6CreationWeaponAttackProfile attack in value.Profile.Attacks)
        {
            details += Fields(("Attack profile", attack.Id), ("Skill", attack.SkillId),
                ("Required weapon specialization", attack.RequiredWeaponSpecialization),
                ("Base damage", Number(attack.DamageValue)), ("Damage kind", attack.DamageKind),
                ("Electrical", attack.Electrical), ("Payload kind", attack.PayloadKind),
                ("Close Attack Rating (base)", Sr6RangeRating(attack.AttackRatings.Close)),
                ("Near Attack Rating (base)", Sr6RangeRating(attack.AttackRatings.Near)),
                ("Medium Attack Rating (base)", Sr6RangeRating(attack.AttackRatings.Medium)),
                ("Far Attack Rating (base)", Sr6RangeRating(attack.AttackRatings.Far)),
                ("Extreme Attack Rating (base)", Sr6RangeRating(attack.AttackRatings.Extreme)),
                ("Attribute added to Attack Rating", attack.AttackRatingAttribute),
                ("Fire modes", string.Join(", ", attack.FireModes)),
                ("Maximum range (m)", Number(attack.MaximumRangeMeters)), ("Attack source", attack.SourceAnchorId));
            if (attack.Magazines.Count > 0)
                details += Fields(("Magazine options", "Alternative capacities and feeds; no loaded ammunition is implied."));
            foreach (Sr6CreationWeaponMagazine magazine in attack.Magazines)
                details += Fields(("Magazine capacity", magazine.Capacity), ("Magazine feed", magazine.FeedType));
        }
        if (value.Profile.Attacks.Count == 0) details += Fields(("Attack profiles", Unavailable));
        details += Sr6Traits(value.Profile.Traits);
        return new Entry(Name(weapon.Name, weapon.CustomName), details, weapon.Notes);
    }

    private static Entry Sr6ArmorEntry(CharacterArmorSummary armor)
    {
        string details = Fields(("Category", armor.Category), ("Cost", armor.Cost), ("Source", armor.Source));
        if (armor.Sr6 is not { } value)
            return new Entry(Name(armor.Name, armor.CustomName), details + Fields(("SR6 armor statistics", Unavailable)), armor.Notes);

        details += Fields(("Statistics", "Saved catalog values; equipped state and stacking are not resolved."),
            ("Defense Rating bonus", value.Profile.DefenseRatingBonus),
            ("Modification capacity", value.Profile.ModificationCapacity),
            ("Source anchors", string.Join(", ", value.SourceAnchorIds))) + Sr6Traits(value.Traits);
        return new Entry(Name(armor.Name, armor.CustomName), details, armor.Notes);
    }

    // A null range in a validated catalog profile is a dash, not a zero rating.
    private static object Sr6RangeRating(int? value) => (object?)value ?? "Not available";

    private static string Sr6Traits(IReadOnlyList<Sr6CreationEquipmentTrait> traits)
        => traits.Count == 0 ? string.Empty
            : Fields(("Traits", "Saved traits; conditional effects are not automatically active."))
                + string.Concat(traits.Select(t => Fields(("Trait", t.Id),
                    ("Trait value", t.Value is { } value ? Signed(value) : "Not specified"), ("Trait source", t.SourceAnchorId))));
}
