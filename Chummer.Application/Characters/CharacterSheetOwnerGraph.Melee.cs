using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private readonly Dictionary<string, int> meleeSkillPools = new(StringComparer.Ordinal);

    internal void RecordMeleeSkill(string name, int rawPool, bool admitted)
    {
        if (admitted && name is "Blades" or "Clubs") meleeSkillPools[name] = rawPool;
    }

    internal IReadOnlyList<CharacterMeleeWeaponTest>? MeleeWeaponTests(
        IReadOnlyList<CharacterSheetSkillValue> skills, int wounds)
    {
        var weapons = owners.Where(o => o.Kind == "Weapon" && o.Saved.Parent == Node(root, "weapons")
            && Text(o.Source, "type") == "Melee").ToArray();
        if (weapons.Length == 0) return null;
        var result = new List<CharacterMeleeWeaponTest>();
        foreach (var weapon in weapons)
        {
            string name = Text(weapon.Source, "name"), category = Text(weapon.Source, "category");
            string skill = CharacterWeaponSkillRules3828.DictionaryKeyForCategory(category, "");
            string? blocked = null;
            void Require(bool ok, string reason) { if (!ok) blocked ??= reason; }
            Require(weapon.Enabled && !suppressedOwners.Contains(weapon.Id)
                && category is "Blades" or "Clubs" && Text(weapon.Saved, "type") == "Melee",
                "Only an equipped, direct owned blade or club is supported.");
            // Ownership alone does not consume weapon-local mechanics.
            foreach (var node in new[] { weapon.Source, weapon.Saved })
            {
                Require(!Flag(node, "cyberware", false) && !Flag(node, "wirelesson", false)
                    && Text(node, "parentid", "") is "" or "00000000-0000-0000-0000-000000000000"
                    && Text(node, "useskill", "") == "" && Text(node, "useskillspec", "") == ""
                    && Text(node, "dicepool", "") is "" or "0"
                    && !node.Descendants().Any(n => n.Name.LocalName is "accessory" or "weapon" or "gear")
                    && Node(node, "bonus")?.HasElements != true && Node(node, "wirelessbonus")?.HasElements != true,
                    "This weapon's additional mechanics need a contextual test.");
            }
            var rows = skills.Where(s => s.Name == skill).ToArray();
            Require(rows.Length == 1 && rows[0].Attribute == "AGI" && rows[0].EffectiveRating > 0
                && rows[0].UnavailableReason is null && rows[0].Specializations.Count == 0
                && meleeSkillPools.ContainsKey(skill),
                "A resolved trained skill without specialization is required for this ordinary test.");
            var focusRows = retainedFocusEffects6511.Values.SelectMany(r => r)
                .Where(e => Text(e, "improvementttype") == "WeaponSpecificDice").ToArray();
            foreach (var effect in Effects.Where(Active))
            {
                string type = Text(effect, "improvementttype");
                Require(Text(effect, "condition") == "", "A conditional effect needs its actual test context.");
                // Attribute/Skill channels are already in the sheet skill pool. Add only
                // the canonical weapon-specific focus row, never a second skill bonus.
                Require(type is "Attribute" or "Skill" or "SkillGroup" or "SkillCategory" or "SkillAttribute"
                    or "Initiative" or "InitiativeDice" or "InitiativeDiceAdd" or "DisableQuality"
                    or "EnableAttribute" or "SpecialTab" or "SpecialSkills" or "Text"
                    || HasPhysicalNonAttackConsumer5701(type)
                    || type == "WeaponSpecificDice" && focusRows.Any(f => XNode.DeepEquals(f, effect)),
                    "An active effect has no supported melee-test consumer.");
            }
            // One focus contributes to a test (SR5 p.318). The amount is read from
            // the source-compiled and reconciled effect; it is not a UI constant.
            bool magical = SpecialAttributes.Any(a => a.Name == "MAG" && a.Total > 0);
            var chosen = magical ? focusRows.Where(e => Active(e)
                    && Text(e, "improvedname") == weapon.Id.ToString("D"))
                .OrderByDescending(e => Dec(e, "val")).ThenBy(e => Text(e, "sourcename"), StringComparer.Ordinal)
                .FirstOrDefault() : null;
            int bonus = chosen is null ? 0 : CharacterCreationEssenceRules1222.Round(Dec(chosen, "val"));
            Guid? focusId = chosen is null ? null : Id(chosen, "sourcename");
            Require(bonus >= 0, "The retained focus amount is unavailable.");
            int? raw = blocked is null ? checked(meleeSkillPools[skill] + bonus) : null;
            result.Add(new(weapon.Id, name, skill, focusId, bonus, raw,
                raw is { } value ? Math.Max(0, checked(value + wounds + SustainingPenalty5064)) : null, blocked));
        }
        return result;
    }
}
