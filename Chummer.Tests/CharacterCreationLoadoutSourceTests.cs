using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationLoadoutSourceTests
{
    private const string WeaponId = "weapon:676660a2-3320-4b4a-acaf-f645f2ba6cd7";
    private const string ArmorId = "armor:36a4cd30-c32c-44d0-847a-0c15fb51072a";
    private const string KnifeId = "weapon:eb16de72-e646-4880-aa5b-21a5a0a2b342";

    [TestMethod]
    public void Effective_real_catalog_admits_plain_firearm_and_armor_with_distinct_source_types()
    {
        using var context = ReadyContext.Create(true);
        var source = context.Resolver.TryCreateContext(context.Store.Get(context.WorkspaceId).Value!.Document.Content)!;
        Assert.IsTrue(source.TryResolveCreationLoadoutAuthority(out var authority));
        Assert.IsTrue(CharacterCreationLoadoutRules.IsValidAuthority(authority));
        var weapon = authority.Options.Single(option => option.OptionId == WeaponId);
        var armor = authority.Options.Single(option => option.OptionId == ArmorId);
        Assert.IsTrue(weapon.IsSelectable, string.Join(',', weapon.Blockers));
        Assert.IsTrue(armor.IsSelectable, string.Join(',', armor.Blockers));
        Assert.AreEqual(320m, weapon.UnitCost);
        Assert.AreEqual(1000m, armor.UnitCost);
        Assert.AreEqual("gun", (string?)XElement.Parse(weapon.SourceCategoryXml).Attribute("type"));
        Assert.IsTrue(authority.Options.Any(option => !option.IsSelectable
            && option.Blockers.Contains(CharacterCreationLoadoutBlockers.UnsupportedSemantics)));
    }

    [TestMethod]
    public void Effective_stock_sr5_blade_has_authoritative_skill_price_and_availability()
    {
        XElement stock = StockKnife(out XElement category);
        using var context = ReadyContext.Create(true);
        var source = context.Resolver.TryCreateContext(context.Store.Get(context.WorkspaceId).Value!.Document.Content)!;
        Assert.IsTrue(source.TryResolveCreationLoadoutAuthority(out var authority));
        Assert.IsTrue(CharacterCreationLoadoutRules.IsValidAuthority(authority));
        var knife = authority.Options.Single(option => option.OptionId == KnifeId);
        Assert.AreEqual(Guid.Parse(stock.Element("id")!.Value), knife.SourceId);
        Assert.AreEqual("Knife", knife.Name);
        Assert.AreEqual("Blades", knife.Category);
        Assert.AreEqual("SR5", knife.SourceBook);
        Assert.AreEqual("422", knife.Page);
        Assert.IsTrue(knife.IsSelectable, string.Join(',', knife.Blockers));
        Assert.IsTrue(knife.PricingIsExact);
        Assert.IsTrue(knife.AvailabilityIsExact);
        Assert.AreEqual(10m, knife.UnitCost);
        Assert.AreEqual(0, knife.Availability);
        Assert.AreEqual(CharacterCreationGearLegality.Legal, knife.Legality);
        Assert.IsTrue(XNode.DeepEquals(stock, XElement.Parse(knife.SourceNodeXml)));
        Assert.IsTrue(XNode.DeepEquals(category, XElement.Parse(knife.SourceCategoryXml)));
        Assert.IsTrue(CharacterCreationLoadoutRules.IsSourceProjectable(CharacterCreationLoadoutKinds.Weapon,
            knife.SourceNodeXml, knife.SourceCategoryXml));
        Assert.IsTrue(CharacterCreationLoadoutRules.IsValidOption(knife));

        Assert.IsTrue(source.TryResolveCreationSkillsCatalog(out var skills));
        Assert.IsNotNull(skills);
        var blades = skills.ActiveSkills.Single(skill => skill.SourceSkillId == "48763fa5-4b89-48c7-80ff-d0a2761de4c0");
        Assert.AreEqual("Blades", blades.Name);
        Assert.AreEqual(CharacterCreationSkillKinds.Active, blades.Kind);
        Assert.AreEqual("AGI", blades.DefaultAttribute);
        Assert.AreEqual("Close Combat", blades.SkillGroup);
        Assert.IsFalse(blades.IsExotic);
        var specialization = blades.Specializations.Single(option => option.Name == knife.Name
            && option.SourceAnchorId == $"weapons.xml#{KnifeId}");
        Assert.IsFalse(string.IsNullOrWhiteSpace(specialization.OptionId));
    }

    [TestMethod]
    public void Stock_sr5_blade_materializes_source_faithful_weapon_xml_without_ammunition()
    {
        XElement stock = StockKnife(out _);
        using var context = ReadyContext.Create(true);
        var source = context.Resolver.TryCreateContext(context.Store.Get(context.WorkspaceId).Value!.Document.Content)!;
        Assert.IsTrue(source.TryResolveCreationLoadoutAuthority(out var authority));
        var knife = authority.Options.Single(option => option.OptionId == KnifeId);
        Assert.IsTrue(knife.IsSelectable, string.Join(',', knife.Blockers));
        Assert.IsTrue(CharacterCreationLoadoutRules.TryProjectBasket(new([new(KnifeId, 2)], []), authority,
            out var lines, out decimal cost, out var blockers), string.Join(',', blockers));
        Assert.AreEqual(20m, cost);
        var line = lines.Single();
        Assert.AreEqual(KnifeId, line.OptionId);
        Assert.AreEqual(2, line.Quantity);
        Assert.IsTrue(CharacterCreationLoadoutRules.IsValidLine(line));
        string review = CharacterCreationLoadoutRules.Compute("stock-sr5-blade-source");
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryBuildGraph(lines, review, out var weapons, out var armor));
        Assert.AreEqual(2, weapons.Length);
        Assert.AreEqual(0, armor.Length);
        foreach (XElement saved in weapons)
        {
            Assert.AreEqual("weapon", saved.Name.LocalName);
            Assert.AreEqual(stock.Element("id")!.Value, saved.Element("sourceid")!.Value);
            Assert.IsTrue(Guid.TryParse(saved.Element("guid")!.Value, out Guid instanceId) && instanceId != Guid.Empty);
            foreach (string field in new[] { "name", "category", "type", "accuracy", "reach", "damage", "ap",
                         "conceal", "mode", "rc", "ammo", "cost", "avail", "source", "page", "spec" })
                Assert.AreEqual(stock.Element(field)!.Value, saved.Element(field)!.Value, field);
            Assert.AreEqual("({STR}+1)P", saved.Element("damage")!.Value);
            Assert.AreEqual("melee", saved.Element("weapontype")!.Value);
            Assert.AreEqual("0", saved.Element("ammo")!.Value);
            Assert.AreEqual(string.Empty, saved.Element("useskill")!.Value);
            Assert.AreEqual(string.Empty, saved.Element("useskillspec")!.Value);
            Assert.AreEqual(string.Empty, saved.Element("weaponslots")!.Value);
            Assert.IsNull(saved.Element("clips"));
            Assert.IsNull(saved.Element("ammoremaining"));
            Assert.IsNull(saved.Element("accessories"));
            Assert.IsNull(saved.Element("gears"));
            Assert.IsNull(saved.Element("qty"));
        }
        Assert.AreEqual(2, weapons.Select(saved => saved.Element("guid")!.Value).Distinct().Count());
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryBuildGraph(lines, review, out var coldWeapons, out var coldArmor));
        Assert.AreEqual(string.Concat(weapons.Select(saved => saved.ToString())),
            string.Concat(coldWeapons.Select(saved => saved.ToString())));
        Assert.AreEqual(0, coldArmor.Length);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("({STR}+)P")]
    [DataRow("({STR}+1P")]
    [DataRow("({AGI}+1)P")]
    [DataRow("({STR}+Rating)P")]
    [DataRow("({STR}+1)P trailing")]
    [DataRow("({STR}+1)P\n")]
    public void Stock_sr5_blade_rejects_malformed_damage(string damage)
    {
        XElement stock = StockKnife(out XElement category);
        stock.SetElementValue("damage", damage);
        AssertBladeRejected(stock, category);
    }

    [TestMethod]
    [DataRow("type", "Ranged")]
    [DataRow("weapontype", "gun")]
    [DataRow("mode", "SA")]
    [DataRow("ammo", "11(c)")]
    [DataRow("rc", "1")]
    [DataRow("range", "Light Pistols")]
    [DataRow("alternaterange", "Light Pistols")]
    [DataRow("useskill", "Pistols")]
    public void Stock_sr5_blade_rejects_ranged_hybrids(string field, string value)
    {
        XElement stock = StockKnife(out XElement category);
        stock.SetElementValue(field, value);
        AssertBladeRejected(stock, category);
    }

    [TestMethod]
    [DataRow("<accessories><accessory><name>Laser Sight</name></accessory></accessories>")]
    [DataRow("<accessorymounts><mount>Top</mount></accessorymounts>")]
    [DataRow("<gears><gear><name>Extra</name></gear></gears>")]
    [DataRow("<bonus><skill>Blades</skill></bonus>")]
    [DataRow("<wirelessbonus><skill>Blades</skill></wirelessbonus>")]
    [DataRow("<selecttext />")]
    public void Stock_sr5_blade_rejects_attachments_and_extras(string extra)
    {
        XElement stock = StockKnife(out XElement category);
        stock.Add(XElement.Parse(extra));
        AssertBladeRejected(stock, category);
    }

    [TestMethod]
    public void Stock_sr5_blade_rejects_wrong_category_and_rehashed_weapon_identity()
    {
        XElement stock = StockKnife(out XElement category);
        var wrongCategory = new XElement(category);
        wrongCategory.Value = "Clubs";
        AssertBladeRejected(stock, wrongCategory);
        wrongCategory = new XElement(category);
        wrongCategory.SetAttributeValue("type", "gun");
        AssertBladeRejected(stock, wrongCategory);

        using var context = ReadyContext.Create(true);
        var source = context.Resolver.TryCreateContext(context.Store.Get(context.WorkspaceId).Value!.Document.Content)!;
        Assert.IsTrue(source.TryResolveCreationLoadoutAuthority(out var authority));
        var knife = authority.Options.Single(option => option.OptionId == KnifeId);
        var gun = authority.Options.Single(option => option.OptionId == WeaponId);
        Assert.IsTrue(gun.IsSelectable, string.Join(',', gun.Blockers));
        var impostor = knife with { OptionId = gun.OptionId, SourceId = gun.SourceId };
        impostor = impostor with { OptionDigest = CharacterCreationLoadoutRules.ComputeOptionDigest(impostor) };
        Assert.IsFalse(CharacterCreationLoadoutRules.IsValidOption(impostor));
        Assert.IsTrue(CharacterCreationLoadoutRules.TryProjectBasket(new([new(KnifeId)], []), authority,
            out var lines, out _, out var blockers), string.Join(',', blockers));
        var wrongLine = lines.Single() with { OptionId = gun.OptionId, SourceId = gun.SourceId };
        wrongLine = wrongLine with { LineDigest = CharacterCreationLoadoutRules.ComputeLineDigest(wrongLine) };
        Assert.IsFalse(CharacterCreationLoadoutRules.IsValidLine(wrongLine));
        Assert.IsFalse(CharacterCreationLoadoutSourceProjector.TryBuildGraph([wrongLine],
            CharacterCreationLoadoutRules.Compute("stock-blade-wrong-identity"), out var weapons, out var armor));
        Assert.AreEqual(0, weapons.Length);
        Assert.AreEqual(0, armor.Length);
    }

    [TestMethod]
    public void Source_bound_quote_materializes_real_unloaded_weapon_and_armor_graphs_deterministically()
    {
        var authority = Authority();
        var selections = new CharacterCreationLoadoutSelections([new(WeaponId, 2)], [new(ArmorId)]);
        Assert.IsTrue(CharacterCreationLoadoutRules.TryProjectBasket(selections, authority, out var lines,
            out decimal cost, out var blockers), string.Join(',', blockers));
        Assert.AreEqual(1640m, cost);
        string review = CharacterCreationLoadoutRules.Compute("exact-review");
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryBuildGraph(lines, review, out var weapons, out var armor));
        Assert.AreEqual(2, weapons.Length);
        Assert.AreEqual(1, armor.Length);
        Assert.AreEqual("weapon", weapons[0].Name.LocalName);
        Assert.AreEqual("7P", weapons[0].Element("damage")!.Value);
        Assert.AreEqual("-", weapons[0].Element("ap")!.Value);
        Assert.AreEqual("SA", weapons[0].Element("mode")!.Value);
        Assert.AreEqual("11(c)", weapons[0].Element("ammo")!.Value);
        Assert.AreEqual("gun", weapons[0].Element("weapontype")!.Value);
        Assert.AreEqual("Barrel/Top", weapons[0].Element("weaponslots")!.Value);
        Assert.IsNull(weapons[0].Element("clips"), "Buying a firearm must not claim that ammunition was purchased or loaded.");
        Assert.AreEqual("armor", armor[0].Name.LocalName);
        Assert.AreEqual("12", armor[0].Element("armor")!.Value);
        Assert.AreEqual("12", armor[0].Element("armorcapacity")!.Value);
        Assert.IsTrue(weapons.Concat(armor).All(node => node.Element("qty") is null && node.Element("gears") is null));
        Assert.AreEqual(3, weapons.Concat(armor).Select(node => node.Element("guid")!.Value).Distinct().Count());
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryBuildGraph(lines, review, out var coldWeapons, out var coldArmor));
        Assert.AreEqual(string.Concat(weapons.Select(node => node.ToString())), string.Concat(coldWeapons.Select(node => node.ToString())));
        Assert.AreEqual(armor[0].ToString(), coldArmor[0].ToString());
    }

    [TestMethod]
    [DataRow(null, "False")]
    [DataRow("False", "False")]
    [DataRow("True", "True")]
    public void Source_stolen_flag_keeps_armor_creation_default_without_changing_weapon_semantics(
        string? sourceFlag, string expectedWeaponFlag)
    {
        var authority = Authority(sourceFlag);
        Assert.IsTrue(authority.Options.All(option => option.IsSelectable),
            "Armor must remain available; an ignored source flag is not an unsupported purchase choice.");
        var selections = new CharacterCreationLoadoutSelections([new(WeaponId)], [new(ArmorId)]);
        Assert.IsTrue(CharacterCreationLoadoutRules.TryProjectBasket(selections, authority, out var lines,
            out decimal cost, out var blockers), string.Join(',', blockers));
        Assert.AreEqual(1320m, cost);
        string review = CharacterCreationLoadoutRules.Compute("source-stolen-creation-parity");
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryBuildGraph(lines, review, out var weapons, out var armor));
        Assert.AreEqual(expectedWeaponFlag, weapons.Single().Element("stolen")!.Value);
        Assert.AreEqual("False", armor.Single().Element("stolen")!.Value,
            "Armor.Create ignores source stolen and begins with ordinary, non-stolen ownership.");

        Assert.IsTrue(CharacterCreationLoadoutRules.TryCaptureSelectedAuthority(authority,
            CharacterCreationLoadoutSelections.Empty, selections, out var witness));
        var cold = JsonSerializer.Deserialize<CharacterCreationSelectedLoadoutAuthority>(JsonSerializer.Serialize(witness))!;
        Assert.IsTrue(CharacterCreationLoadoutRules.TryProjectSelectedBasket(selections, cold,
            out var coldLines, out decimal coldCost, out _));
        Assert.AreEqual(cost, coldCost);
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryBuildGraph(coldLines, review,
            out var coldWeapons, out var coldArmor));
        Assert.AreEqual(weapons.Single().ToString(), coldWeapons.Single().ToString());
        Assert.AreEqual(armor.Single().ToString(), coldArmor.Single().ToString());
    }

    [TestMethod]
    public void Unsupported_source_children_expressions_category_semantics_and_disabled_books_are_not_buyable()
    {
        foreach (XElement unsupported in new[]
                 {
                     new XElement("accessories", new XElement("accessory", new XElement("name", "Laser Sight"))),
                     new XElement("required", new XElement("quality", "Restricted Gear")),
                     new XElement("bonus", new XElement("skill", "Pistols")),
                     new XElement("selecttext"), new XElement("unknownmechanic", "1")
                 })
        {
            XElement row = Weapon(); row.Add(unsupported);
            Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryCreateOption(CharacterCreationLoadoutKinds.Weapon,
                row, WeaponCategory(), true, 12, out var option));
            Assert.IsFalse(option!.IsSelectable, unsupported.Name.LocalName);
        }
        foreach (string price in new[] { "Variable(100-500)", "Rating * 100", "-1", "1,000" })
        {
            XElement row = Weapon(); row.SetElementValue("cost", price);
            Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryCreateOption(CharacterCreationLoadoutKinds.Weapon,
                row, WeaponCategory(), true, 12, out var option));
            Assert.IsFalse(option!.IsSelectable, price);
        }
        var category = WeaponCategory(); category.SetAttributeValue("type", "energy");
        Assert.IsFalse(CharacterCreationLoadoutRules.IsSourceProjectable(CharacterCreationLoadoutKinds.Weapon,
            Weapon().ToString(), category.ToString()));
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryCreateOption(CharacterCreationLoadoutKinds.Weapon,
            Weapon(), WeaponCategory(), false, 12, out var disabled));
        Assert.IsFalse(disabled!.IsSelectable);
        CollectionAssert.Contains(disabled.Blockers.ToArray(), CharacterCreationLoadoutBlockers.SourceDisabled);
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryCreateOption(CharacterCreationLoadoutKinds.Weapon,
            Weapon(), WeaponCategory(), true, 3, out var unavailable));
        CollectionAssert.Contains(unavailable!.Blockers.ToArray(), CharacterCreationLoadoutBlockers.AvailabilityExceeded);
    }

    [TestMethod]
    [DataRow(3, false)]
    [DataRow(12, true)]
    public void Loadout_scalar_rejects_late_duplicate_and_nested_name_even_on_blocked_rows(
        int maximumAvailability, bool selectable)
    {
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryCreateOption(CharacterCreationLoadoutKinds.Weapon,
            Weapon(), WeaponCategory(), true, maximumAvailability, out var original));
        var option = original!;
        Assert.AreEqual(selectable, option.IsSelectable);
        Assert.IsTrue(CharacterCreationLoadoutRules.IsValidOption(option));

        bool Valid(XElement source)
        {
            string xml = source.ToString(SaveOptions.DisableFormatting);
            var changed = option with
            {
                SourceNodeXml = xml,
                SourceNodeDigest = CharacterCreationLoadoutRules.ComputeSourceNodeDigest(xml)
            };
            return CharacterCreationLoadoutRules.IsValidOption(changed with
                { OptionDigest = CharacterCreationLoadoutRules.ComputeOptionDigest(changed) });
        }

        var row = Weapon();
        row.Add(new XComment("trailing metadata"));
        Assert.IsTrue(Valid(row));
        row.Add(new XElement(row.Element("name")!));
        Assert.IsFalse(Valid(row));
        row = Weapon();
        row.Element("name")!.ReplaceNodes(new XElement("value", option.Name));
        Assert.IsFalse(Valid(row));
    }

    [TestMethod]
    public void Loadout_shape_distinguishes_repeated_mounts_from_duplicate_or_mixed_root_fields()
    {
        bool Projectable(XElement row) => CharacterCreationLoadoutRules.IsSourceProjectable(
            CharacterCreationLoadoutKinds.Weapon, row.ToString(), WeaponCategory().ToString());
        var row = Weapon();
        Assert.IsTrue(Projectable(row));
        row.Add(new XElement(row.Element("spec")!));
        Assert.IsFalse(Projectable(row));
        row = Weapon();
        row.Add(new XCData("unexpected text"));
        Assert.IsFalse(Projectable(row));
        row = Weapon();
        row.Element("spec")!.SetAttributeValue("unexpected", "value");
        Assert.IsFalse(Projectable(row));
    }

    [TestMethod]
    public void Rehashed_price_and_kind_tampering_do_not_substitute_for_the_captured_source()
    {
        var authority = Authority();
        var option = authority.Options.Single(item => item.Kind == CharacterCreationLoadoutKinds.Weapon) with { UnitCost = 1m };
        option = option with { OptionDigest = CharacterCreationLoadoutRules.ComputeOptionDigest(option) };
        Assert.IsFalse(CharacterCreationLoadoutRules.IsValidOption(option));
        var selections = new CharacterCreationLoadoutSelections([new(ArmorId)], []);
        Assert.IsFalse(CharacterCreationLoadoutRules.TryProjectBasket(selections, authority, out _, out _, out _));
        Assert.IsFalse(CharacterCreationLoadoutRules.TryProjectBasket(new([], [new(ArmorId, 2)]), authority, out _, out _, out _));
        Assert.IsFalse(CharacterCreationLoadoutRules.TryProjectBasket(new([new(WeaponId, 21)], []), authority, out _, out _, out _));
        Assert.IsFalse(CharacterCreationLoadoutRules.TryProjectBasket(null, authority, out _, out _, out _));
        Assert.IsFalse(CharacterCreationLoadoutRules.IsSourceProjectable(CharacterCreationLoadoutKinds.Weapon,
            "<!DOCTYPE weapon [<!ENTITY x SYSTEM 'file:///nonexistent'>]><weapon>&x;</weapon>", WeaponCategory().ToString()));
    }

    [TestMethod]
    public void Loadout_batch_rechecks_each_source_price_and_blocker_after_buffer_growth()
    {
        var authority = Authority();
        var rows = new CharacterCreationLoadoutCatalogOption[66];
        for (int i = 0; i < rows.Length; i++)
        {
            var template = authority.Options[i % 2];
            var source = XElement.Parse(template.SourceNodeXml);
            Guid id = Guid.Parse($"00000000-0000-0000-0000-{i + 1:D12}");
            source.SetElementValue("id", id.ToString("D"));
            if (i == 63)
                source.Add(new XComment("Ü <&> " + new string('x', 35000)));
            string xml = source.ToString(SaveOptions.DisableFormatting);
            var row = template with
            {
                OptionId = $"{template.Kind}:{id:D}", SourceId = id,
                SourceNodeXml = xml, SourceNodeDigest = CharacterCreationLoadoutRules.ComputeSourceNodeDigest(xml)
            };
            rows[i] = Sign(row);
            Assert.IsTrue(CharacterCreationLoadoutRules.IsValidOption(rows[i]), $"cold row {i}");
        }

        static CharacterCreationLoadoutCatalogOption Sign(CharacterCreationLoadoutCatalogOption row)
            => row with { OptionDigest = CharacterCreationLoadoutRules.ComputeOptionDigest(row) };

        bool ValidWithLast(CharacterCreationLoadoutCatalogOption row)
        {
            rows[^1] = row;
            var current = authority with { Options = rows };
            return CharacterCreationLoadoutRules.IsValidAuthority(current with
            {
                AuthorityDigest = CharacterCreationLoadoutRules.ComputeAuthorityDigest(current)
            });
        }

        var last = rows[^1];
        Assert.IsTrue(ValidWithLast(last));
        Assert.IsFalse(ValidWithLast(Sign(last with { UnitCost = last.UnitCost + 1m })));
        Assert.IsFalse(ValidWithLast(Sign(last with { SourceNodeXml = last.SourceNodeXml + " " })));
        Assert.IsFalse(ValidWithLast(Sign(last with { SourceCategoryXml = last.SourceCategoryXml + " " })));
        var blocked = last with { IsSelectable = false, Blockers = ["changed"] };
        Assert.IsFalse(ValidWithLast(blocked));
        Assert.IsTrue(ValidWithLast(Sign(blocked)));
        Assert.IsTrue(ValidWithLast(last));
    }

    [TestMethod]
    public void Selected_history_preserves_source_categories_and_reprices_after_json_round_trip()
    {
        var authority = Authority();
        var selected = new CharacterCreationLoadoutSelections([new(WeaponId)], [new(ArmorId)]);
        Assert.IsTrue(CharacterCreationLoadoutRules.TryCaptureSelectedAuthority(authority,
            CharacterCreationLoadoutSelections.Empty, selected, out var witness));
        var cold = JsonSerializer.Deserialize<CharacterCreationSelectedLoadoutAuthority>(JsonSerializer.Serialize(witness))!;
        Assert.IsTrue(CharacterCreationLoadoutRules.IsValidSelectedAuthority(cold));
        Assert.IsTrue(CharacterCreationLoadoutRules.TryProjectSelectedBasket(selected, cold, out _, out decimal cost, out _));
        Assert.AreEqual(1320m, cost);
        var changed = cold.Options[0] with { UnitCost = cold.Options[0].UnitCost + 1m };
        changed = changed with { OptionDigest = CharacterCreationLoadoutRules.ComputeOptionDigest(changed) };
        cold = cold with { Options = [changed, cold.Options[1]] };
        cold = cold with { WitnessDigest = CharacterCreationLoadoutRules.ComputeSelectedAuthorityDigest(cold) };
        Assert.IsFalse(CharacterCreationLoadoutRules.IsValidSelectedAuthority(cold));
    }

    [TestMethod]
    [DataRow("override_weapons.xml", "Light Pistols", "type", "energy")]
    [DataRow("custom_weapons.xml", "Light Pistols", "type", "energy")]
    [DataRow("amend_weapons.xml", "Light Pistols", "type", "energy")]
    [DataRow("override_armor.xml", "Armor", "blackmarket", "Other")]
    [DataRow("custom_armor.xml", "Armor", "blackmarket", "Other")]
    [DataRow("amend_armor.xml", "Armor", "blackmarket", "Other")]
    public void Selected_custom_category_mutations_are_rejected_instead_of_using_stale_base_metadata(
        string fileName, string category, string attribute, string value)
    {
        var custom = new XElement("chummer", new XElement("categories",
            new XElement("category", new XAttribute(attribute, value), category)));
        var authority = ResolveFixture(out bool available, fileName, custom);
        Assert.IsFalse(available);
        Assert.IsFalse(authority.IsAuthoritative);
        Assert.AreEqual(0, authority.Options.Count);

        // An installed but unselected directory does not change this character's policy.
        var unselected = ResolveFixture(out available, fileName, custom, enableCustom: false);
        Assert.IsTrue(available);
        Assert.IsTrue(unselected.Options.All(option => option.IsSelectable));
    }

    [TestMethod]
    public void Empty_category_removal_is_rejected_but_row_only_custom_price_amendment_is_admitted()
    {
        ResolveFixture(out bool available, "amend_weapons.xml", new XElement("chummer",
            new XElement("categories", new XAttribute("amendoperation", "remove"))));
        Assert.IsFalse(available);

        var authority = ResolveFixture(out available, "amend_weapons.xml", new XElement("chummer",
            new XElement("weapons", new XElement("weapon", new XElement("id", WeaponId[7..]),
                new XElement("cost", "325")))));
        Assert.IsTrue(available);
        var weapon = authority.Options.Single(option => option.OptionId == WeaponId);
        Assert.IsTrue(weapon.IsSelectable);
        Assert.AreEqual(325m, weapon.UnitCost);
        Assert.AreEqual("gun", (string?)XElement.Parse(weapon.SourceCategoryXml).Attribute("type"));
    }

    [TestMethod]
    [DataRow(true, false, "4R", true)]
    [DataRow(false, true, "4F", true)]
    [DataRow(true, true, "4", true)]
    [DataRow(false, true, "4R", true)]
    [DataRow(true, false, "4F", true)]
    public void Career_price_switches_keep_base_creation_weapon_and_armor_prices(
        bool multiplyRestricted, bool multiplyForbidden, string weaponAvailability, bool weaponSelectable)
    {
        var baseline = ResolveFixture(out bool baselineAvailable);
        Assert.IsTrue(baselineAvailable);
        var authority = ResolveFixture(out bool available, amendProfile: profile =>
        {
            profile.SetElementValue("multiplyrestrictedcost", multiplyRestricted);
            profile.SetElementValue("multiplyforbiddencost", multiplyForbidden);
            profile.SetElementValue("restrictedcostmultiplier", 2);
            profile.SetElementValue("forbiddencostmultiplier", 3);
        }, weaponAvailability: weaponAvailability, armorAvailability: "4F");
        Assert.IsTrue(available);
        Assert.IsTrue(CharacterCreationLoadoutRules.IsValidAuthority(authority));
        Assert.AreNotEqual(baseline.RulesDigest, authority.RulesDigest);
        var weapon = authority.Options.Single(option => option.OptionId == WeaponId);
        Assert.AreEqual(weaponSelectable, weapon.IsSelectable);
        Assert.AreEqual(weaponSelectable, weapon.PricingIsExact);
        Assert.AreEqual(320m, weapon.UnitCost);
        Assert.AreEqual("320", XElement.Parse(weapon.SourceNodeXml).Element("cost")!.Value);
        var armor = authority.Options.Single(option => option.OptionId == ArmorId);
        Assert.IsTrue(armor.IsSelectable);
        Assert.IsTrue(armor.PricingIsExact);
        Assert.IsTrue(CharacterCreationLoadoutRules.TryProjectBasket(new([], [new(ArmorId)]), authority,
            out _, out decimal cost, out _));
        Assert.AreEqual(1000m, cost);
        Assert.AreEqual("1000", XElement.Parse(armor.SourceNodeXml).Element("cost")!.Value);
        Assert.IsTrue(CharacterCreationLoadoutRules.TryProjectBasket(new([new(WeaponId)], [new(ArmorId)]), authority,
            out var lines, out decimal mixedCost, out _));
        Assert.AreEqual(1320m, mixedCost);
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryBuildGraph(lines,
            CharacterCreationLoadoutRules.Compute("creation-base-prices"), out var nativeWeapons, out var nativeArmor));
        Assert.AreEqual("320", nativeWeapons.Single().Element("cost")!.Value);
        Assert.AreEqual("1000", nativeArmor.Single().Element("cost")!.Value);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Creation_base_price_correction_keeps_availability_and_source_fences(bool availability)
    {
        var authority = ResolveFixture(out bool available, amendProfile: profile =>
        {
            profile.SetElementValue("multiplyrestrictedcost", true);
            profile.SetElementValue("multiplyforbiddencost", true);
            profile.SetElementValue("restrictedcostmultiplier", 2);
            profile.SetElementValue("forbiddencostmultiplier", 3);
            if (availability) profile.SetElementValue("availability", 3);
            else profile.Element("books")!.RemoveNodes();
        }, armorAvailability: "4F");
        Assert.IsTrue(available);
        foreach (var option in authority.Options)
        {
            Assert.IsFalse(option.IsSelectable);
            Assert.IsTrue(option.PricingIsExact);
            CollectionAssert.Contains(option.Blockers.ToArray(), availability
                ? CharacterCreationLoadoutBlockers.AvailabilityExceeded : CharacterCreationLoadoutBlockers.SourceDisabled);
        }
    }

    private static CharacterCreationLoadoutAuthority ResolveFixture(out bool available,
        string? customFileName = null, XElement? customContent = null, bool enableCustom = true,
        Action<XElement>? amendProfile = null, string weaponAvailability = "4R", string armorAvailability = "2")
    {
        string root = Path.Combine(Path.GetTempPath(), $"chummer-loadout-source-{Guid.NewGuid():N}");
        const string profileId = "e7aef934-912f-43d0-a555-50ebc2ffca08";
        const string customName = "Loadout Test Rules";
        Directory.CreateDirectory(Path.Combine(root, "data"));
        try
        {
            var profile = new XElement("setting", new XElement("id", profileId),
                new XElement("buildmethod", "Priority"), new XElement("availability", "12"),
                new XElement("multiplyrestrictedcost", "False"), new XElement("multiplyforbiddencost", "False"),
                new XElement("books", new XElement("book", "SR5")));
            var character = new XElement("character", new XElement("settings", profileId));
            if (customFileName is not null)
            {
                string customRoot = Path.Combine(root, "customdata", customName);
                Directory.CreateDirectory(customRoot);
                customContent!.Save(Path.Combine(customRoot, customFileName));
                if (enableCustom)
                {
                    profile.Add(new XElement("customdatadirectorynames", new XElement("customdatadirectoryname",
                        new XElement("directoryname", customName), new XElement("order", "0"), new XElement("enabled", "True"))));
                    character.Add(new XElement("customdatadirectorynames", new XElement("directoryname", customName)));
                }
            }
            amendProfile?.Invoke(profile);
            new XElement("chummer", new XElement("settings", profile)).Save(Path.Combine(root, "data", "settings.xml"));
            XElement weapon = Weapon(); weapon.SetElementValue("avail", weaponAvailability);
            new XElement("chummer", new XElement("categories", WeaponCategory()), new XElement("weapons", weapon))
                .Save(Path.Combine(root, "data", "weapons.xml"));
            XElement armor = Armor(); armor.SetElementValue("avail", armorAvailability);
            new XElement("chummer", new XElement("categories", new XElement("category",
                    new XAttribute("blackmarket", "Armor"), "Armor")), new XElement("armors", armor))
                .Save(Path.Combine(root, "data", "armor.xml"));
            var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
            var context = resolver.TryCreateContext(character.ToString());
            Assert.IsNotNull(context);
            available = context.TryResolveCreationLoadoutAuthority(out var authority);
            return authority;
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public void Current_stock_armor_accepts_both_empty_scalar_spellings_without_rewriting_the_owner()
    {
        XElement compiled = CompiledArmorForCurrentShape();
        XElement saved = new(compiled);
        Assert.IsFalse(compiled.Element("maxrating")!.IsEmpty);
        foreach (XElement field in saved.Elements().Where(field => !field.HasElements && field.Value.Length == 0))
            field.RemoveNodes();
        Assert.IsTrue(saved.Element("maxrating")!.IsEmpty);
        string before = saved.ToString(SaveOptions.DisableFormatting);

        ValidateCurrentArmorShape(saved, compiled);

        Assert.AreEqual(before, saved.ToString(SaveOptions.DisableFormatting));
    }

    [TestMethod]
    [DataRow("duplicate")]
    [DataRow("attribute")]
    [DataRow("nested")]
    [DataRow("value")]
    public void Current_stock_armor_empty_scalar_equivalence_keeps_shape_and_effect_refusals(string change)
    {
        XElement compiled = CompiledArmorForCurrentShape();
        XElement saved = new(compiled);
        XElement field = saved.Element("maxrating")!;
        field.RemoveNodes();
        switch (change)
        {
            case "duplicate": saved.Add(new XElement(field)); break;
            case "attribute": field.Add(new XAttribute("unexpected", "true")); break;
            case "nested": field.Add(new XElement("unexpected")); break;
            case "value": field.Value = "1"; break;
        }
        string before = saved.ToString(SaveOptions.DisableFormatting);

        var exception = Assert.ThrowsExactly<TargetInvocationException>(() => ValidateCurrentArmorShape(saved, compiled));

        Assert.IsInstanceOfType<InvalidDataException>(exception.InnerException);
        Assert.AreEqual(before, saved.ToString(SaveOptions.DisableFormatting));
    }

    private static XElement CompiledArmorForCurrentShape()
    {
        Assert.IsTrue(CharacterCreationLoadoutRules.TryProjectBasket(new([], [new(ArmorId)]), Authority(),
            out var lines, out _, out var blockers), string.Join(',', blockers));
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryBuildGraph(lines,
            CharacterCreationLoadoutRules.Compute("current-armor-empty-scalar"), out _, out var armor));
        return armor.Single();
    }

    private static void ValidateCurrentArmorShape(XElement saved, XElement compiled)
        => typeof(CharacterCurrentRuleEnvironmentConsumers).GetMethod("ValidateCurrentLoadoutShape1949",
            BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [saved, compiled, false, false]);

    private static XElement StockKnife(out XElement category)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string path = Path.Combine(directory.FullName, "Chummer", "data", "weapons.xml");
            if (!File.Exists(path)) continue;
            XElement root = XDocument.Load(path).Root!;
            XElement stock = root.Element("weapons")!.Elements("weapon")
                .Single(row => $"weapon:{row.Element("id")?.Value}" == KnifeId);
            category = new XElement(root.Element("categories")!.Elements("category")
                .Single(row => row.Value == stock.Element("category")!.Value));
            return new XElement(stock);
        }
        throw new FileNotFoundException("Canonical Chummer/data/weapons.xml is missing.");
    }

    private static void AssertBladeRejected(XElement stock, XElement category)
    {
        Assert.IsFalse(CharacterCreationLoadoutRules.IsSourceProjectable(CharacterCreationLoadoutKinds.Weapon,
            stock.ToString(), category.ToString()));
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryCreateOption(CharacterCreationLoadoutKinds.Weapon,
            stock, category, true, 12, out var option));
        Assert.IsNotNull(option);
        Assert.AreEqual(KnifeId, option.OptionId);
        Assert.IsFalse(option.IsSelectable);
        CollectionAssert.Contains(option.Blockers.ToArray(), CharacterCreationLoadoutBlockers.UnsupportedSemantics);
        var forced = option with { IsSelectable = true, Blockers = [] };
        forced = forced with { OptionDigest = CharacterCreationLoadoutRules.ComputeOptionDigest(forced) };
        Assert.IsFalse(CharacterCreationLoadoutRules.IsValidOption(forced));
    }

    private static CharacterCreationLoadoutAuthority Authority(string? sourceStolen = null)
    {
        XElement weaponSource = Weapon();
        XElement armorSource = Armor();
        if (sourceStolen is not null)
        {
            weaponSource.SetElementValue("stolen", sourceStolen);
            armorSource.SetElementValue("stolen", sourceStolen);
        }
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryCreateOption(CharacterCreationLoadoutKinds.Weapon,
            weaponSource, WeaponCategory(), true, 12, out var weapon));
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryCreateOption(CharacterCreationLoadoutKinds.Armor,
            armorSource, new XElement("category", new XAttribute("blackmarket", "Armor"), "Armor"), true, 12, out var armor));
        string digest = CharacterCreationLoadoutRules.Compute("fixture-source-profile-rules-runtime");
        var authority = new CharacterCreationLoadoutAuthority(CharacterCreationLoadoutSchemas.AuthorityV1,
            "sr5", "fixture-profile", 12, 128, 20, [weapon!, armor!], ["weapons.xml", "armor.xml"], [], true,
            digest, digest, digest, digest, string.Empty);
        return authority with { AuthorityDigest = CharacterCreationLoadoutRules.ComputeAuthorityDigest(authority) };
    }

    // Exact bounded core-rulebook rows; the first test resolves the effective repository source too.
    private static XElement Weapon() => XElement.Parse("""
        <weapon><id>676660a2-3320-4b4a-acaf-f645f2ba6cd7</id><name>Colt America L36</name>
        <category>Light Pistols</category><type>Ranged</type><conceal>-2</conceal><accuracy>7</accuracy>
        <reach>0</reach><damage>7P</damage><ap>-</ap><mode>SA</mode><rc>0</rc><ammo>11(c)</ammo>
        <avail>4R</avail><cost>320</cost><source>SR5</source><page>425</page>
        <accessorymounts><mount>Barrel</mount><mount>Top</mount></accessorymounts><spec>Semi-Automatics</spec></weapon>
        """);
    private static XElement WeaponCategory() => new("category", new XAttribute("blackmarket", "Weapons"),
        new XAttribute("type", "gun"), new XAttribute("gunneryspec", "Ballistic"), "Light Pistols");
    private static XElement Armor() => XElement.Parse("""
        <armor><id>36a4cd30-c32c-44d0-847a-0c15fb51072a</id><name>Armor Jacket</name><category>Armor</category>
        <armor>12</armor><armorcapacity>12</armorcapacity><avail>2</avail><cost>1000</cost><source>SR5</source><page>437</page></armor>
        """);
}
