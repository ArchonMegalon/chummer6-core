using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private readonly Dictionary<string, (int Pool, string SourceId, string SourceDigest)> rangedSkillPools = new(StringComparer.Ordinal);

    internal void RecordRangedSkill(string id, int rawPool, bool admitted, string sourceId, string sourceXml)
    {
        if (admitted) rangedSkillPools[id] = (rawPool, sourceId, CharacterCreationFinalizationDigest.ComputeUtf8(sourceXml));
    }

    internal IReadOnlyList<CharacterRangedWeaponTest>? RangedWeaponTests(
        IReadOnlyList<CharacterSheetSkillValue> skills, int wounds)
    {
        var weapons = owners.Where(o => o.Kind == "Weapon" && Text(o.Source, "type") == "Ranged").ToArray();
        if (weapons.Length == 0) return null;
        // These skill rows are already materialized for this calculation. Keep
        // every exact-name match so duplicate rows still refuse ranged authority.
        var skillsByName = skills.ToLookup(s => s.Name, StringComparer.Ordinal);
        var result = new List<CharacterRangedWeaponTest>();
        foreach (var weapon in weapons)
        {
            string name = Text(weapon.Source, "name"), category = Text(weapon.Source, "category");
            string skillName = Text(weapon.Source, "useskill", "");
            if (skillName.Length == 0) skillName = CharacterWeaponSkillRules3828.DictionaryKeyForCategory(category, "");
            var rows = skillsByName[skillName];
            var skill = rows.Count() == 1 ? rows.First() : null;
            string? blocked = null;
            void Require(bool ok, string reason) { if (!ok) blocked ??= reason; }
            CharacterRangedWeaponRange? range = null;
            string? loadoutDigest = null;
            string[] modes = [], specializations = [];
            try
            {
                Require(weapon.Enabled && Flag(weapon.Saved, "equipped", false) && !suppressedOwners.Contains(weapon.Id)
                    && weapon.Saved.Parent == Node(root, "weapons") && Text(weapon.Saved, "type") == "Ranged"
                    && category is "Tasers" or "Holdouts" or "Light Pistols" or "Heavy Pistols" or "Machine Pistols"
                        or "Submachine Guns" or "Assault Rifles" or "Carbines" or "Shotguns" or "Sniper Rifles" or "Sporting Rifles",
                    "Only a direct, equipped ordinary firearm instance is supported.");
                // Probe this optional dependency before loadout reads. Older
                // retained snapshots and contexts can decline ranged support
                // without invalidating existing Perception/melee authority.
                string rangeName = Text(weapon.Source, "range", category);
                if (sources?.TryResolveSheetWeaponRange(rangeName, out var evidence) == true && evidence is not null)
                {
                    range = ReadRangedRange(evidence, rangeName);
                    checks.Add(() => sources.TryResolveSheetWeaponRange(rangeName, out var current) && current == evidence);
                }
                Require(range is not null, "The current effective firearm range table or modifiers are unavailable.");
                if (range is null) throw new InvalidDataException();
                // Admit each weapon afresh. The filesystem context already owns
                // a validated snapshot. Never fall back after it reports drift.
                var catalog = context is IRangedLoadoutSource owned
                    ? owned.ResolveRangedCatalog()?.Evaluation
                    : context.TryResolveCreationLoadoutAuthority(out var loadout)
                        ? CharacterCreationLoadoutRules.ValidatedLoadoutEvaluation6218.Create(loadout) : null;
                if (catalog is null)
                {
                    Require(false, "Current firearm category/loadout source evidence is unavailable.");
                    throw new InvalidDataException();
                }
                var options = catalog.Authority.Options.Where(o => o.Kind == "weapon" && o.SourceId == weapon.SourceId).ToArray();
                var option = options.Length == 1 ? options[0] : null;
                XElement? canonical = null;
                if (option is not null)
                {
                    var sourceCategory = Parse(option.SourceCategoryXml);
                    Require(CharacterCreationLoadoutRules.IsValidOption(option)
                        && XNode.DeepEquals(Parse(option.SourceNodeXml), weapon.Source)
                        && sourceCategory.Name == "category" && !sourceCategory.HasElements
                        && sourceCategory.Value == category && (string?)sourceCategory.Attribute("type") == "gun",
                        "The selected firearm and its category no longer agree with current loadout sources.");
                    if (catalog.TryProjectBasket(new([new(option.OptionId)], []), out var lines, out _, out _)
                        && CharacterCreationLoadoutSourceProjector.TryBuildGraph(lines,
                            CharacterCreationFinalizationDigest.ComputeUtf8("ordinary-ranged-read"), out var saved, out _))
                        canonical = saved.Single();
                    loadoutDigest = catalog.Authority.AuthorityDigest;
                    checks.Add(() => HasCurrentRangedLoadout(context, catalog));
                }
                else Require(false, "The selected weapon lacks a unique current loadout source.");

                const string sourceFields = "id name category type conceal accuracy reach damage ap mode rc ammo avail cost source page accessorymounts spec spec2 useskill useskillspec range alternaterange ammocategory weapontype requireammo";
                const string savedFields = "guid sourceid name category type conceal accuracy reach damage ap mode rc ammo avail cost source page accessorymounts spec spec2 useskill useskillspec equipped weapontype activeammoslot ammoslots clips allowsingleshot allowshortburst allowlongburst allowfullburst allowsuppressive singleshot shortburst longburst fullburst suppressive cyberware wirelesson parentid rating notes notesColor location stolen discountcost sortorder range alternaterange ammocategory requireammo";
                Require(RangedShape(weapon.Source, sourceFields) && RangedShape(weapon.Saved, savedFields, canonical),
                    "The firearm contains unsupported or ambiguous local mechanics.");
                foreach (var node in new[] { weapon.Source, weapon.Saved })
                {
                    Require(!Flag(node, "cyberware", false) && !Flag(node, "wirelesson", false)
                        && Text(node, "parentid", "") is "" or "00000000-0000-0000-0000-000000000000"
                        && Text(node, "useskillspec", "") == "" && Text(node, "rating", "0") == "0"
                        && !node.Descendants().Any(n => n.Name.LocalName is "accessory" or "weapon" or "gear")
                        && Node(node, "bonus")?.HasElements != true && Node(node, "wirelessbonus")?.HasElements != true,
                        "Attachments, wireless, implants, rated and exotic weapons require a separate attack adapter.");
                }
                // Saved mechanically relevant overrides cannot silently replace the source.
                foreach (string field in new[] { "category", "type", "mode", "useskill", "useskillspec", "spec", "spec2", "range", "alternaterange" })
                    Require(Node(weapon.Saved, field) is null || Text(weapon.Saved, field, "") == Text(weapon.Source, field, ""),
                        "A saved weapon override disagrees with the current source.");
                foreach (string field in new[] { "allowsingleshot", "singleshot", "weapontype", "requireammo" })
                    Require(Node(weapon.Saved, field) is null || canonical?.Element(field) is { } known
                        && XNode.DeepEquals(Node(weapon.Saved, field), known),
                        "The saved firing configuration needs a separate attack adapter.");
                Require(Text(weapon.Source, "alternaterange", "") == "", "Alternate ammunition/range selection requires a separate attack adapter.");
                modes = Text(weapon.Source, "mode").Split('/', StringSplitOptions.TrimEntries);
                Require(modes.Length > 0 && modes.Distinct(StringComparer.Ordinal).Count() == modes.Length
                    && modes.All(m => m is "SS" or "SA" or "BF" or "FA"), "The current firearm mode semantics are unsupported.");
                Require(skill is { EffectiveRating: > 0, DicePool: not null, UnavailableReason: null }
                    && rangedSkillPools.ContainsKey(skill.Guid), "A unique current trained source-governed skill is required; defaulting is unsupported.");
                foreach (var effect in Effects.Where(Active))
                {
                    string type = Text(effect, "improvementttype");
                    Require(Text(effect, "condition") == "", "A conditional effect requires its actual attack context.");
                    Require(type is "Attribute" or "Skill" or "SkillGroup" or "SkillCategory" or "SkillAttribute"
                        or "Initiative" or "InitiativeDice" or "InitiativeDiceAdd" or "DisableQuality"
                        or "EnableAttribute" or "SpecialTab" or "SpecialSkills" or "Text"
                        || HasPhysicalNonAttackConsumer5701(type), "An active effect has no supported ordinary ranged-test consumer.");
                }
                Require(!root.Elements().Any(n => n.Name.LocalName == "drugs" && n.HasElements),
                    "Drug effects require a separate attack adapter.");
                specializations = new[] { name, category, Text(weapon.Source, "spec", ""), Text(weapon.Source, "spec2", "") }
                    .Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
            }
            catch (Exception error) when (error is InvalidDataException or InvalidOperationException or FormatException
                or OverflowException or System.Xml.XmlException or ArgumentException)
            { blocked ??= "The current firearm source or configuration cannot be consumed safely."; }
            result.Add(new(weapon.Id, weapon.SourceId, name,
                CharacterCreationFinalizationDigest.ComputeUtf8(weapon.Source.ToString(SaveOptions.DisableFormatting)),
                skill?.Guid ?? "", skillName, skill?.Attribute ?? "", blocked is null ? rangedSkillPools[skill!.Guid].Pool : null,
                wounds, SustainingPenalty5064, modes, specializations, range, blocked)
            {
                SkillSourceId = skill is not null && rangedSkillPools.TryGetValue(skill.Guid, out var basis) ? basis.SourceId : null,
                SkillSourceDigest = skill is not null && rangedSkillPools.TryGetValue(skill.Guid, out basis) ? basis.SourceDigest : null,
                LoadoutAuthorityDigest = loadoutDigest
            });
        }
        return result;
    }

    internal static bool HasCurrentRangedLoadout(ICharacterSourceDataContext context,
        CharacterCreationLoadoutRules.ValidatedLoadoutEvaluation6218 admitted)
    {
        string expected = admitted.Authority.AuthorityDigest;
        // Ask the original source again on every check. Its private catalog is
        // validated over a deep, read-only copy. A refusal must remain a refusal.
        if (context is IRangedLoadoutSource owned)
            return owned.ResolveRangedCatalog() is { } current
                && current.Authority.AuthorityDigest == expected;

        // Public resolvers can retain and mutate the lists behind a record.
        return context.TryResolveCreationLoadoutAuthority(out var detached)
            && detached.AuthorityDigest == expected
            && CharacterCreationLoadoutRules.ComputeAuthorityDigest(detached) == expected;
    }

    private static bool RangedShape(XElement node, string fields, XElement? canonical = null)
    {
        var allowed = fields.Split(' ').ToHashSet(StringComparer.Ordinal);
        return node.Name == "weapon" && !node.HasAttributes
            && node.Elements().GroupBy(e => e.Name).All(g => g.Count() == 1)
            && node.Elements().All(e => e.Name.NamespaceName.Length == 0 && (allowed.Contains(e.Name.LocalName)
                || canonical?.Element(e.Name) is { } known && XNode.DeepEquals(e, known)));
    }

    private static CharacterRangedWeaponRange? ReadRangedRange(CharacterSheetOwnerSource evidence, string name)
    {
        if (evidence.Kind != "WeaponRange" || evidence.Name != name
            || !new[] { evidence.CatalogDigest, evidence.CustomDataDigest, evidence.ProfileDigest, evidence.PolicyDigest }
                .All(CharacterCreationFinalizationDigest.IsCanonical)) return null;
        var root = Parse(evidence.SourceXml);
        var range = root.Element("range");
        var modifiers = root.Element("modifiers");
        if (root.Name != "weaponrange" || root.HasAttributes || root.Elements().Count() != 2
            || range is null || modifiers is null || range.HasAttributes || modifiers.HasAttributes
            || range.Elements().Count() != 6 || modifiers.Elements().Count() != 4
            || Text(range, "name") != name) return null;
        int previous = Int(range, "min");
        if (previous < 0) return null;
        var bands = new List<CharacterRangedWeaponRangeBand>();
        foreach (string band in new[] { "short", "medium", "long", "extreme" })
        {
            int maximum = Int(range, band), modifier = Int(modifiers, band);
            if (maximum < previous || modifier > 0) return null;
            bands.Add(new(band, maximum, modifier)); previous = maximum;
        }
        return new(name, CharacterCreationFinalizationDigest.ComputeUtf8(evidence.SourceXml), evidence.CatalogDigest,
            evidence.CustomDataDigest, evidence.ProfileDigest, evidence.PolicyDigest, Int(range, "min"), bands);
    }
}
