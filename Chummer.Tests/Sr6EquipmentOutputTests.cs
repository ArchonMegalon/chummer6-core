using System.Reflection;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class Sr6CreationFoundationTests
{
    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Equipment_output_preserves_real_native_creation_profiles_in_structured_sections(string method)
    {
        using var fixture = new Fixture(method);
        string[] ids = ["combat-knife", "bullwhip", "shock-gloves", "yamaha-raiden", "mossberg-cmdt",
            "ares-super-squirt", "rpk-hmg", "lined-coat", "chameleon-suit"];
        var selection = KarmaSeed(method) with
        {
            Karma = new([], [], 10),
            Gear = new(ids.Select(id => new Sr6CreationGearChoice(Guid.NewGuid(), id, 1)).ToArray())
        };
        var request = fixture.Request(selection);
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, request).Value);
        string before = Sr6CreationFoundationIntegrity.Digest(fixture.Store.Get(fixture.Id).Value!);
        var expected = fixture.Service.Load(fixture.Stamp, fixture.Id).Value!.DraftSummary!.Equipment;
        var projection = fixture.Service.ProjectCharacter(fixture.Stamp, fixture.Binding).Value!;
        var document = new CharacterDocument(projection.Document.Content) { ProjectionRulesetId = RulesetDefaults.Sr6 };
        var service = new CharacterSectionService(new RejectSr5SourceResolver());

        CharacterWeaponsSection weapons = service.ParseWeapons(document);
        CharacterArmorsSection armors = service.ParseArmors(document);
        var inventory = new XmlCharacterInventoryQueries(service);
        var sections = new XmlCharacterSectionQueries(service);
        Assert.AreEqual(JsonSerializer.Serialize(weapons), JsonSerializer.Serialize(inventory.ParseWeapons(document)));
        Assert.AreEqual(JsonSerializer.Serialize(armors), JsonSerializer.Serialize(inventory.ParseArmors(document)));
        Assert.AreEqual(JsonSerializer.Serialize(weapons), JsonSerializer.Serialize(sections.ParseSection("weapons", document)));
        Assert.AreEqual(JsonSerializer.Serialize(armors), JsonSerializer.Serialize(sections.ParseSection("armors", document)));
        Assert.AreEqual(7, weapons.Count);
        Assert.AreEqual(2, armors.Count);
        foreach (var weapon in weapons.Weapons)
        {
            var profile = expected.Single(row => row.ItemId.ToString() == weapon.Guid);
            Assert.IsNotNull(weapon.Sr6, profile.CatalogId);
            Assert.AreEqual(JsonSerializer.Serialize(profile.Weapon), JsonSerializer.Serialize(weapon.Sr6.Profile));
            CollectionAssert.AreEqual(profile.SourceAnchorIds.ToArray(), weapon.Sr6.SourceAnchorIds.ToArray());
            Assert.AreEqual(profile.SourceSha256, weapon.Sr6.SourceSha256);
            Assert.IsFalse(weapon.Sr6.AmmunitionIncluded);
            Assert.IsFalse(weapon.Equipped);
            Assert.IsFalse(weapon.WirelessEnabled);
            Assert.IsFalse(weapon.MatrixConditionMaximumExact);
            Assert.IsNull(weapon.HomeNodeSemantics);
            Assert.IsNull(weapon.ActiveCommlinkSemantics);
            Assert.AreEqual(string.Empty, weapon.AP);
            Assert.AreEqual(string.Empty, weapon.Accuracy);
            Assert.AreEqual(string.Empty, weapon.Damage);
            Assert.AreEqual(string.Empty, weapon.Ammo);
        }
        foreach (var armor in armors.Armors)
        {
            var profile = expected.Single(row => row.ItemId.ToString() == armor.Guid);
            Assert.IsNotNull(armor.Sr6);
            Assert.AreEqual(profile.Armor, armor.Sr6.Profile);
            CollectionAssert.AreEqual(profile.Traits.ToArray(), armor.Sr6.Traits.ToArray());
            CollectionAssert.AreEqual(profile.SourceAnchorIds.ToArray(), armor.Sr6.SourceAnchorIds.ToArray());
            Assert.AreEqual(profile.SourceSha256, armor.Sr6.SourceSha256);
            Assert.IsFalse(armor.Equipped);
            Assert.IsFalse(armor.WirelessEnabled);
            Assert.IsFalse(armor.ArmorDamageMaximumExact);
            Assert.IsFalse(armor.MatrixConditionMaximumExact);
            Assert.AreEqual(string.Empty, armor.ArmorValue);
        }

        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        string weaponsJson = JsonSerializer.Serialize(weapons, jsonOptions);
        string armorsJson = JsonSerializer.Serialize(armors, jsonOptions);
        var restoredWeapons = JsonSerializer.Deserialize<CharacterWeaponsSection>(weaponsJson, jsonOptions)!;
        var restoredArmors = JsonSerializer.Deserialize<CharacterArmorsSection>(armorsJson, jsonOptions)!;
        Assert.AreEqual(weaponsJson, JsonSerializer.Serialize(restoredWeapons, jsonOptions));
        Assert.AreEqual(armorsJson, JsonSerializer.Serialize(restoredArmors, jsonOptions));
        var raiden = restoredWeapons.Weapons.Single(row => row.Guid == expected.Single(p => p.CatalogId == "yamaha-raiden").ItemId.ToString());
        Assert.AreEqual(3, raiden.Sr6!.Profile.Attacks.Count);
        var grenade = raiden.Sr6.Profile.Attacks.Single(row => row.PayloadKind == "grenade");
        Assert.IsNull(grenade.DamageValue);
        Assert.IsNull(grenade.AttackRatings.Extreme);
        var squirt = restoredWeapons.Weapons.Single(row => row.Guid == expected.Single(p => p.CatalogId == "ares-super-squirt").ItemId.ToString());
        Assert.AreEqual(0, squirt.Sr6!.Profile.Attacks.Single().DamageValue);
        Assert.AreEqual("none", squirt.Sr6.Profile.Attacks.Single().DamageKind);
        Assert.AreEqual("contact-toxin", squirt.Sr6.Profile.Attacks.Single().PayloadKind);
        Assert.AreEqual(before, Sr6CreationFoundationIntegrity.Digest(fixture.Store.Get(fixture.Id).Value!));
        Assert.IsTrue(fixture.Service.Confirm(fixture.Stamp, request).Value!.Replayed);
    }

    [TestMethod]
    public void Equipment_output_retains_zero_unavailable_ranges_and_conditional_values_without_activation()
    {
        var service = new CharacterSectionService();
        var document = EquipmentOutputDocument(EquipmentOutputXml());
        var weapon = service.ParseWeapons(document).Weapons.Single();
        var armor = service.ParseArmors(document).Armors.Single();
        Assert.IsNotNull(weapon.Sr6);
        var attack = weapon.Sr6.Profile.Attacks.Single();
        Assert.AreEqual(0, attack.AttackRatings.Close);
        Assert.IsNull(attack.AttackRatings.Extreme);
        Assert.AreEqual(4, attack.DamageValue);
        Assert.AreEqual("physical", attack.DamageKind);
        Assert.AreEqual(new Sr6CreationWeaponMagazine(10, "clip"), attack.Magazines.Single());
        CollectionAssert.AreEqual(new[] { "SA", "BF" }, attack.FireModes.ToArray());
        Assert.AreEqual(-1, weapon.Sr6.Profile.Traits.Single().Value);
        Assert.AreEqual(5, weapon.Sr6.Profile.MinimumCarryStrength);
        Assert.IsFalse(weapon.Sr6.AmmunitionIncluded);
        Assert.IsNotNull(armor.Sr6);
        Assert.AreEqual(new Sr6CreationArmorProfile(3, 7), armor.Sr6.Profile);
        Assert.AreEqual("armor-does-not-stack", armor.Sr6.Traits.Single().Id);
        Assert.IsNull(armor.Sr6.Traits.Single().Value);
        Assert.IsFalse(armor.ArmorDamageMaximumExact);
        Assert.AreEqual(0, armor.ArmorDamageMaximum);
        Assert.IsFalse(armor.MatrixConditionMaximumExact);
        Assert.AreEqual(0, armor.MatrixConditionMaximum);
    }

    [TestMethod]
    [DataRow("<gameedition>SR5</gameedition>", "sr5")]
    [DataRow("<gameedition>SR4</gameedition>", "sr4")]
    [DataRow("", "sr6")]
    [DataRow("<gameedition />", "sr6")]
    [DataRow("<notes><gameedition>SR6</gameedition></notes>", "sr6")]
    [DataRow("<gameedition>SR6</gameedition>", null)]
    [DataRow("", null)]
    public void Equipment_output_requires_structural_and_envelope_sr6_authority(string edition, string? authority)
    {
        var service = new CharacterSectionService();
        var document = EquipmentOutputDocument(EquipmentOutputXml(edition), authority);
        Assert.IsNull(service.ParseWeapons(document).Weapons.Single().Sr6);
        Assert.IsNull(service.ParseArmors(document).Armors.Single().Sr6);
        var inventory = new XmlCharacterInventoryQueries(service);
        Assert.IsNull(inventory.ParseWeapons(document).Weapons.Single().Sr6);
        Assert.IsNull(inventory.ParseArmors(document).Armors.Single().Sr6);
        Assert.IsNull(service.ParseWeapons(EquipmentOutputXml().ToString()).Weapons.Single().Sr6);

        var unboundSr6 = EquipmentOutputDocument(EquipmentOutputXml(), null);
        foreach (CharacterArmorSummary armor in new[]
        {
            service.ParseArmors(unboundSr6.Content).Armors.Single(),
            service.ParseArmors(unboundSr6).Armors.Single(),
            inventory.ParseArmors(unboundSr6).Armors.Single()
        })
        {
            Assert.IsNull(armor.Sr6);
            Assert.IsFalse(armor.ArmorDamageMaximumExact);
            Assert.AreEqual(0, armor.ArmorDamage);
            Assert.AreEqual(0, armor.ArmorDamageMaximum);
            Assert.IsFalse(armor.MatrixConditionMaximumExact);
            Assert.AreEqual(0, armor.MatrixConditionMaximum);
        }
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("sr5")]
    public void Armor_output_preserves_sr5_exact_arithmetic(string? authority)
    {
        var service = new CharacterSectionService();
        var document = EquipmentOutputDocument(EquipmentOutputXml("<gameedition>SR5</gameedition>"), authority);
        var inventory = new XmlCharacterInventoryQueries(service);
        foreach (CharacterArmorSummary armor in new[]
        {
            service.ParseArmors(document.Content).Armors.Single(),
            service.ParseArmors(document).Armors.Single(),
            inventory.ParseArmors(document).Armors.Single()
        })
        {
            Assert.IsNull(armor.Sr6);
            Assert.IsTrue(armor.ArmorDamageMaximumExact);
            Assert.AreEqual(1, armor.ArmorDamage);
            Assert.AreEqual(6, armor.ArmorDamageMaximum);
            Assert.IsTrue(armor.MatrixConditionMaximumExact);
            Assert.AreEqual(9, armor.MatrixConditionMaximum);
        }
    }

    [TestMethod]
    [DataRow("<gameedition>SR5</gameedition>", "sr6")]
    [DataRow("<gameedition>SR6</gameedition>", "sr5")]
    [DataRow("<gameedition>SR6</gameedition>", "sr4")]
    [DataRow("<gameedition>SR6</gameedition>", "sr7")]
    [DataRow("", "sr7")]
    [DataRow("<gameedition>unknown</gameedition>", "sr6")]
    [DataRow("<gameedition>unknown</gameedition>", null)]
    [DataRow("<gameedition>SR6</gameedition><edition>SR5</edition>", "sr6")]
    [DataRow("<gameedition>SR6</gameedition><edition>SR5</edition>", null)]
    [DataRow("<gameedition>SR6</gameedition><gameedition>SR6</gameedition>", "sr6")]
    [DataRow("<gameedition><value>SR6</value></gameedition>", "sr6")]
    public void Equipment_output_rejects_invalid_or_conflicting_editions(string edition, string? authority)
    {
        var service = new CharacterSectionService(new RejectSr5SourceResolver());
        foreach (XElement root in new[] { Sr6ItemOutputXml(edition), XElement.Parse($"<character>{edition}</character>") })
        {
            var document = EquipmentOutputDocument(root, authority);
            foreach (string section in Sr6ItemSectionIds)
            {
                Assert.ThrowsExactly<XmlException>(() => ReadItemSection(service, section, document), section);
                Assert.ThrowsExactly<XmlException>(() => ReadItemAdapterSection(service, section, document), section);
                Assert.ThrowsExactly<XmlException>(() => new XmlCharacterSectionQueries(service).ParseSection(section, document), section);
                if (authority is null)
                    Assert.ThrowsExactly<XmlException>(() => ReadItemStringSection(service, section, document.Content), section);
            }
        }
    }

    [TestMethod]
    public void Equipment_output_rejects_namespaced_character_roots()
    {
        var document = new CharacterDocument("<character xmlns='urn:spoof'><gameedition>SR6</gameedition></character>")
            { ProjectionRulesetId = RulesetDefaults.Sr6 };
        var service = new CharacterSectionService(new RejectSr5SourceResolver());
        foreach (string section in Sr6ItemSectionIds)
        {
            Assert.ThrowsExactly<XmlException>(() => ReadItemSection(service, section, document), section);
            Assert.ThrowsExactly<XmlException>(() => ReadItemAdapterSection(service, section, document), section);
            Assert.ThrowsExactly<XmlException>(() => ReadItemStringSection(service, section, document.Content), section);
        }
    }

    [TestMethod]
    [DataRow("missing-profile")]
    [DataRow("schema")]
    [DataRow("duplicate-profile")]
    [DataRow("source-hash")]
    [DataRow("source-anchor")]
    [DataRow("missing-range")]
    [DataRow("duplicate-range")]
    [DataRow("unavailable-with-base")]
    [DataRow("available-without-base")]
    [DataRow("overflow")]
    [DataRow("negative")]
    [DataRow("boolean")]
    [DataRow("damage-kind")]
    [DataRow("missing-damage")]
    [DataRow("duplicate-attack")]
    [DataRow("no-attacks")]
    [DataRow("ammunition-grant")]
    [DataRow("scope")]
    [DataRow("magazine")]
    [DataRow("nested-scalar")]
    [DataRow("duplicate-optional")]
    [DataRow("mixed-profile")]
    [DataRow("namespaced-attack")]
    public void Equipment_output_omits_malformed_weapon_profiles_without_losing_inventory(string mutation)
    {
        XElement root = EquipmentOutputXml();
        XElement item = root.Element("weapons")!.Element("weapon")!;
        XElement profile = item.Element("sr6equipmentprofile")!;
        XElement weapon = profile.Element("weapon")!;
        XElement attack = weapon.Element("attack")!;
        XElement range = attack.Element("attackratings")!.Elements("range").First();
        switch (mutation)
        {
            case "missing-profile": profile.Remove(); break;
            case "schema": profile.SetAttributeValue("schema", "unknown"); break;
            case "duplicate-profile": item.Add(new XElement(profile)); break;
            case "source-hash": profile.Element("sourcesha256")!.Value = "not-a-hash"; break;
            case "source-anchor": attack.SetAttributeValue("source", "unlisted"); break;
            case "missing-range": range.Remove(); break;
            case "duplicate-range": range.AddAfterSelf(new XElement(range)); break;
            case "unavailable-with-base": range.SetAttributeValue("available", false); break;
            case "available-without-base": range.Attribute("base")!.Remove(); break;
            case "overflow": range.SetAttributeValue("base", "2147483648"); break;
            case "negative": range.SetAttributeValue("base", -1); break;
            case "boolean": range.SetAttributeValue("available", "yes"); break;
            case "damage-kind": attack.Element("damage")!.SetAttributeValue("kind", "SR5"); break;
            case "missing-damage": attack.Element("damage")!.Attribute("base")!.Remove(); break;
            case "duplicate-attack": weapon.Add(new XElement(attack)); break;
            case "no-attacks": attack.Remove(); break;
            case "ammunition-grant": weapon.Element("ammunitionincluded")!.Value = "true"; break;
            case "scope": weapon.SetAttributeValue("scope", "loaded-weapon"); break;
            case "magazine": attack.Element("magazineoptions")!.Element("magazine")!.SetAttributeValue("capacity", 0); break;
            case "nested-scalar": attack.Element("skill")!.ReplaceNodes(new XElement("value", "Firearms")); break;
            case "duplicate-optional": weapon.Add(new XElement(weapon.Element("minimumcarrystrength")!)); break;
            case "mixed-profile": profile.Add(new XElement("armor")); break;
            case "namespaced-attack": attack.Name = XName.Get("attack", "urn:spoof"); break;
        }
        var service = new CharacterSectionService();
        var document = EquipmentOutputDocument(root);
        var summary = service.ParseWeapons(document).Weapons.Single();
        Assert.AreEqual("Saved weapon", summary.Name);
        Assert.IsNull(summary.Sr6, mutation);
        Assert.IsNotNull(service.ParseArmors(document).Armors.Single().Sr6);
        Assert.IsFalse(JsonSerializer.SerializeToElement(summary).TryGetProperty("Sr6", out _));
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("negative")]
    [DataRow("overflow")]
    [DataRow("duplicate")]
    [DataRow("nested")]
    [DataRow("wrong-kind")]
    public void Equipment_output_omits_invalid_armor_statistics(string mutation)
    {
        XElement root = EquipmentOutputXml();
        XElement profile = root.Element("armors")!.Element("armor")!.Element("sr6equipmentprofile")!;
        XElement defense = profile.Element("armor")!.Element("defenseratingbonus")!;
        switch (mutation)
        {
            case "missing": defense.Remove(); break;
            case "negative": defense.Value = "-1"; break;
            case "overflow": defense.Value = "2147483648"; break;
            case "duplicate": defense.AddAfterSelf(new XElement(defense)); break;
            case "nested": defense.ReplaceNodes(new XElement("value", 3)); break;
            case "wrong-kind": profile.Element("armor")!.Name = "weapon"; break;
        }
        var service = new CharacterSectionService();
        var document = EquipmentOutputDocument(root);
        Assert.IsNull(service.ParseArmors(document).Armors.Single().Sr6, mutation);
        Assert.IsNotNull(service.ParseWeapons(document).Weapons.Single().Sr6);
    }

    [TestMethod]
    public void Equipment_output_preserves_legacy_constructor_fields_and_serialized_shape()
    {
        var weapon = new CharacterWeaponSummary("w", "Legacy", "Pistol", "Ranged", "8P", "-2", "6", "SA", "15(c)", "500", false);
        var armor = new CharacterArmorSummary("a", "Legacy armor", "Armor", "12", "0", "1000", false);
        var root = EquipmentOutputXml("<gameedition>SR5</gameedition>");
        XElement savedWeapon = root.Element("weapons")!.Element("weapon")!;
        savedWeapon.SetElementValue("damage", weapon.Damage);
        savedWeapon.SetElementValue("ap", weapon.AP);
        savedWeapon.SetElementValue("accuracy", weapon.Accuracy);
        savedWeapon.SetElementValue("mode", weapon.Mode);
        savedWeapon.SetElementValue("ammo", weapon.Ammo);
        root.Element("armors")!.Element("armor")!.SetElementValue("armor", armor.ArmorValue);
        var service = new CharacterSectionService();
        var document = EquipmentOutputDocument(root, RulesetDefaults.Sr5);
        var parsedWeapon = service.ParseWeapons(document).Weapons.Single();
        var parsedArmor = service.ParseArmors(document).Armors.Single();
        Assert.AreEqual(weapon.Damage, parsedWeapon.Damage);
        Assert.AreEqual(weapon.AP, parsedWeapon.AP);
        Assert.AreEqual(weapon.Accuracy, parsedWeapon.Accuracy);
        Assert.AreEqual(weapon.Mode, parsedWeapon.Mode);
        Assert.AreEqual(weapon.Ammo, parsedWeapon.Ammo);
        Assert.AreEqual(armor.ArmorValue, parsedArmor.ArmorValue);
        CollectionAssert.AreEquivalent(new[]
        {
            "Guid", "Name", "Category", "Type", "Damage", "AP", "Accuracy", "Mode", "Ammo", "Cost", "Equipped",
            "Source", "Notes", "CustomName", "WirelessEnabled", "MatrixDamage", "MatrixConditionMaximum",
            "MatrixConditionMaximumExact", "CareerEditable", "HomeNodeSemantics", "ActiveCommlinkSemantics"
        }, JsonSerializer.SerializeToElement(weapon).EnumerateObject().Select(property => property.Name).ToArray());
        CollectionAssert.AreEquivalent(new[]
        {
            "Guid", "Name", "Category", "ArmorValue", "Rating", "Cost", "Equipped", "Source", "Notes", "CustomName",
            "WirelessEnabled", "MatrixDamage", "MatrixConditionMaximum", "MatrixConditionMaximumExact", "ActiveCommlink",
            "IsCommlink", "HomeNode", "ArmorDamage", "ArmorDamageMaximum", "ArmorDamageMaximumExact", "EquippedExact", "CareerEditable"
        }, JsonSerializer.SerializeToElement(armor).EnumerateObject().Select(property => property.Name).ToArray());
        foreach (var options in new[] { new JsonSerializerOptions(), new JsonSerializerOptions(JsonSerializerDefaults.Web) })
        {
            foreach (object value in new object[] { weapon, armor, parsedWeapon, parsedArmor })
                Assert.IsFalse(JsonSerializer.SerializeToElement(value, value.GetType(), options).EnumerateObject()
                    .Any(property => property.Name.Equals("sr6", StringComparison.OrdinalIgnoreCase)));
        }
    }

    [TestMethod]
    [DataRow("<edition>SR6</edition>", "sr6")]
    [DataRow("<gameedition>SHADOWRUN 6TH EDITION</gameedition>", " SR6 ")]
    [DataRow("<edition>SR6</edition><gameedition>SR6</gameedition>", "sr6")]
    public void Equipment_adapters_accept_consistent_structural_editions(string edition, string authority)
    {
        var document = EquipmentOutputDocument(EquipmentOutputXml(edition), authority);
        var inventory = new XmlCharacterInventoryQueries(new CharacterSectionService(new RejectSr5SourceResolver()));

        Assert.AreEqual(4, inventory.ParseWeapons(document).Weapons.Single().Sr6!.Profile.Attacks.Single().DamageValue);
        Assert.AreEqual(new Sr6CreationArmorProfile(3, 7), inventory.ParseArmors(document).Armors.Single().Sr6!.Profile);
    }

    [TestMethod]
    [DataRow("<gameedition>SR6</gameedition>", "sr6")]
    [DataRow("", "sr6")]
    [DataRow("", "sr5")]
    public void Equipment_adapters_fail_closed_when_bound_read_authority_is_unavailable(string edition, string authority)
    {
        var stringOnly = DispatchProxy.Create<ICharacterSectionService, Sr6OutputStringOnlySectionServiceProxy>();
        var document = EquipmentOutputDocument(Sr6ItemOutputXml(edition), authority);
        foreach (string section in Sr6ItemSectionIds)
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => ReadItemAdapterSection(stringOnly, section, document), section);
            Assert.ThrowsExactly<InvalidOperationException>(() => new XmlCharacterSectionQueries(stringOnly).ParseSection(section, document), section);
        }
        Assert.AreEqual(0, ((Sr6OutputStringOnlySectionServiceProxy)(object)stringOnly).ReadCount);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("<gameedition>SR5</gameedition>")]
    [DataRow("<gameedition>SR6</gameedition>")]
    public void Equipment_adapters_keep_unbound_string_service_behavior(string edition)
    {
        var stringOnly = DispatchProxy.Create<ICharacterSectionService, Sr6OutputStringOnlySectionServiceProxy>();
        var document = EquipmentOutputDocument(Sr6ItemOutputXml(edition), null);
        var expected = new CharacterSectionService();
        foreach (string section in Sr6ItemSectionIds)
            Assert.AreEqual(JsonSerializer.Serialize(ReadItemStringSection(expected, section, document.Content)),
                JsonSerializer.Serialize(ReadItemAdapterSection(stringOnly, section, document)), section);
        Assert.AreEqual(Sr6ItemSectionIds.Length, ((Sr6OutputStringOnlySectionServiceProxy)(object)stringOnly).ReadCount);
    }

    private static CharacterDocument EquipmentOutputDocument(XElement root, string? authority = RulesetDefaults.Sr6)
        => new(root.ToString(SaveOptions.DisableFormatting)) { ProjectionRulesetId = authority };

    [TestMethod]
    [DataRow("<gameedition>SR6</gameedition>", "sr6")]
    [DataRow("<edition>SR6</edition>", null)]
    [DataRow("<edition>SR6</edition><gameedition>SR6</gameedition>", "sr6")]
    [DataRow("<gameedition>SHADOWRUN 6TH EDITION</gameedition>", " SR6 ")]
    public void Sr6_inventory_sections_preserve_saved_facts_without_legacy_sources_or_mutation_semantics(string edition, string? authority)
    {
        var document = EquipmentOutputDocument(Sr6InventoryOutputXml(edition), authority);
        var service = new CharacterSectionService(new RejectSr5SourceResolver());
        AssertSr6InventoryReadOnly(service, document);
        foreach (string section in Sr6InventorySectionIds)
        {
            object expected = ReadInventorySection(service, section, document);
            Assert.AreEqual(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(ReadInventoryStringSection(service, section, document.Content)), section);
            AssertInventoryForwarders(service, section, document, expected);
        }
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("<gameedition />")]
    [DataRow("<notes><gameedition>SR5</gameedition></notes>")]
    [DataRow("<other:gameedition xmlns:other='urn:other'>SR5</other:gameedition>")]
    public void Historical_sr6_inventory_uses_bound_authority_without_inventing_native_profiles(string edition)
    {
        var document = EquipmentOutputDocument(Sr6InventoryOutputXml(edition));
        var service = new CharacterSectionService(new RejectSr5SourceResolver());
        AssertSr6InventoryReadOnly(service, document);
        var codec = SkillQualityCodec();
        var envelope = SkillQualityEnvelope(document.Content);
        foreach (string section in Sr6InventorySectionIds)
        {
            object expected = ReadInventorySection(service, section, document);
            AssertInventoryForwarders(service, section, document, expected);
            Assert.AreEqual(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(codec.ParseSection(section, envelope)), section);
        }
        Assert.AreEqual(document.Content, envelope.Payload);
    }

    [TestMethod]
    [DataRow("<gameedition>SR6</gameedition>")]
    [DataRow("")]
    [DataRow("<gameedition />")]
    public void Empty_sr6_inventory_sections_do_not_open_a_legacy_source_context(string edition)
    {
        var document = EquipmentOutputDocument(XElement.Parse($"<character>{edition}<created>true</created></character>"));
        var codec = SkillQualityCodec();
        var service = new CharacterSectionService(new RejectSr5SourceResolver());
        foreach (string section in Sr6InventorySectionIds)
        {
            object value = ReadInventorySection(service, section, document);
            Assert.AreEqual(0, JsonSerializer.SerializeToElement(value, value.GetType()).GetProperty("Count").GetInt32(), section);
            AssertInventoryForwarders(service, section, document, value);
            Assert.AreEqual(JsonSerializer.Serialize(value), JsonSerializer.Serialize(codec.ParseSection(section, SkillQualityEnvelope(document.Content))), section);
        }
    }

    [TestMethod]
    [DataRow("<gameedition>SR5</gameedition>", "sr6")]
    [DataRow("<gameedition>SR6</gameedition>", "sr5")]
    [DataRow("<gameedition>SR6</gameedition>", "sr4")]
    [DataRow("", "sr7")]
    [DataRow("<gameedition>unknown</gameedition>", null)]
    [DataRow("<edition>SR5</edition><gameedition>SR6</gameedition>", null)]
    [DataRow("<gameedition>SR6</gameedition><gameedition>SR6</gameedition>", "sr6")]
    [DataRow("<gameedition><value>SR6</value></gameedition>", "sr6")]
    public void Inventory_sections_reject_conflicts_before_reading_sources_even_when_empty(string edition, string? authority)
    {
        var service = new CharacterSectionService(new RejectSr5SourceResolver());
        foreach (XElement root in new[] { Sr6InventoryOutputXml(edition), XElement.Parse($"<character>{edition}</character>") })
        {
            var document = EquipmentOutputDocument(root, authority);
            foreach (string section in Sr6InventorySectionIds)
            {
                Assert.ThrowsExactly<XmlException>(() => ReadInventorySection(service, section, document), section);
                Assert.ThrowsExactly<XmlException>(() => ReadInventoryAdapterSection(service, section, document), section);
                Assert.ThrowsExactly<XmlException>(() => new XmlCharacterSectionQueries(service).ParseSection(section, document), section);
                if (authority is null)
                    Assert.ThrowsExactly<XmlException>(() => ReadInventoryStringSection(service, section, document.Content), section);
            }
        }
    }

    [TestMethod]
    public void Inventory_sections_reject_namespaced_character_roots()
    {
        var document = new CharacterDocument("<character xmlns='urn:spoof'><gameedition>SR6</gameedition></character>")
            { ProjectionRulesetId = RulesetDefaults.Sr6 };
        var service = new CharacterSectionService(new RejectSr5SourceResolver());
        foreach (string section in Sr6InventorySectionIds)
        {
            Assert.ThrowsExactly<XmlException>(() => ReadInventorySection(service, section, document), section);
            Assert.ThrowsExactly<XmlException>(() => ReadInventoryAdapterSection(service, section, document), section);
            Assert.ThrowsExactly<XmlException>(() => ReadInventoryStringSection(service, section, document.Content), section);
        }
    }

    [TestMethod]
    [DataRow("sr6")]
    [DataRow("sr5")]
    public void Inventory_forwarders_fail_closed_without_bound_projection_support(string authority)
    {
        var stringOnly = DispatchProxy.Create<ICharacterSectionService, Sr6OutputStringOnlySectionServiceProxy>();
        var document = EquipmentOutputDocument(Sr6InventoryOutputXml(""), authority);
        foreach (string section in Sr6InventorySectionIds)
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => ReadInventoryAdapterSection(stringOnly, section, document), section);
            Assert.ThrowsExactly<InvalidOperationException>(() => new XmlCharacterSectionQueries(stringOnly).ParseSection(section, document), section);
        }
        Assert.AreEqual(0, ((Sr6OutputStringOnlySectionServiceProxy)(object)stringOnly).ReadCount);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("<gameedition>SR5</gameedition>")]
    [DataRow("<gameedition>SR6</gameedition>")]
    public void Inventory_forwarders_preserve_unbound_string_implementations(string edition)
    {
        var stringOnly = DispatchProxy.Create<ICharacterSectionService, Sr6OutputStringOnlySectionServiceProxy>();
        var document = EquipmentOutputDocument(Sr6InventoryOutputXml(edition), null);
        var service = new CharacterSectionService();
        foreach (string section in Sr6InventorySectionIds)
            Assert.AreEqual(JsonSerializer.Serialize(ReadInventoryStringSection(service, section, document.Content)),
                JsonSerializer.Serialize(ReadInventoryAdapterSection(stringOnly, section, document)), section);
        Assert.AreEqual(Sr6InventorySectionIds.Length, ((Sr6OutputStringOnlySectionServiceProxy)(object)stringOnly).ReadCount);
    }

    [TestMethod]
    [DataRow("<gameedition>SR5</gameedition>", "sr5")]
    [DataRow("", null)]
    [DataRow("<notes><gameedition>SR6</gameedition></notes>", null)]
    [DataRow("<other:gameedition xmlns:other='urn:other'>SR6</other:gameedition>", null)]
    public void Inventory_sr5_keeps_legacy_sources_and_exact_calculations(string edition, string? authority)
    {
        var document = EquipmentOutputDocument(XElement.Parse($"""
            <character>{edition}<created>true</created><resenabled>true</resenabled>
            <attributes><attribute><name>RES</name><totalvalue>6</totalvalue></attribute></attributes>
            <gears><gear><name>Commlink</name><devicerating>4</devicerating></gear></gears>
            <cyberwares><cyberware><name>Implant</name><devicerating>4</devicerating></cyberware></cyberwares>
            <vehicles><vehicle><name>Drone</name><category>Drones: Small</category><body>4</body><devicerating>4</devicerating></vehicle></vehicles>
            <spirits><spirit><name>Courier</name><type>Sprite</type><force>4</force></spirit></spirits>
            </character>
            """), authority);
        var resolver = new InventoryRecordingSourceResolver();
        var service = new CharacterSectionService(resolver);
        var gear = service.ParseGear(document).Gear.Single();
        var cyberware = service.ParseCyberwares(document).Cyberwares.Single();
        var vehicle = service.ParseVehicles(document).Vehicles.Single();
        var spirit = service.ParseSpirits(document).Spirits.Single();
        Assert.AreEqual(4, resolver.ReadCount);
        Assert.IsTrue(gear.CareerEditable && gear.MatrixConditionMaximumExact);
        Assert.AreEqual(10, gear.MatrixConditionMaximum);
        Assert.IsTrue(cyberware.CareerEditable && cyberware.MatrixConditionMaximumExact);
        Assert.AreEqual(10, cyberware.MatrixConditionMaximum);
        Assert.IsTrue(vehicle.CareerEditable && vehicle.MatrixConditionMaximumExact && vehicle.PhysicalConditionMaximumExact);
        Assert.AreEqual(10, vehicle.MatrixConditionMaximum);
        Assert.AreEqual(8, vehicle.PhysicalConditionMaximum);
        Assert.IsTrue(spirit.ForceMaximumExact && spirit.ForceEditable && spirit.CritterNameEditableExact);
        Assert.AreEqual(12, spirit.ForceMaximum);
        foreach (string section in Sr6InventorySectionIds)
        {
            object expected = ReadInventoryStringSection(service, section, document.Content);
            Assert.AreEqual(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(ReadInventorySection(service, section, document)), section);
            AssertInventoryForwarders(service, section, document, expected);
        }
    }

    [TestMethod]
    public void Sr6_inventory_survives_the_real_codec_and_html_sheet_without_sr5_sources()
    {
        var document = EquipmentOutputDocument(Sr6InventoryOutputXml());
        var envelope = SkillQualityEnvelope(document.Content);
        var codec = SkillQualityCodec();
        var service = new CharacterSectionService(new RejectSr5SourceResolver());
        foreach (string section in Sr6InventorySectionIds)
            Assert.AreEqual(JsonSerializer.Serialize(ReadInventorySection(service, section, document)),
                JsonSerializer.Serialize(codec.ParseSection(section, envelope)), section);
        var sheet = SkillQualitySheet(codec, envelope);
        StringAssert.Contains(sheet.ToString(), "Saved commlink");
        StringAssert.Contains(sheet.ToString(), "Saved implant");
        StringAssert.Contains(sheet.ToString(), "Saved drone");
        StringAssert.Contains(sheet.ToString(), "Saved sprite");
        var vehicle = SkillQualitySheetRow(sheet, "Vehicles and drones", "Saved drone");
        AssertSkillQualitySheetField(vehicle, "Physical track", SkillQualityUnavailable);
        AssertSkillQualitySheetField(vehicle, "Matrix track", SkillQualityUnavailable);
        Assert.AreEqual(document.Content, envelope.Payload);
    }

    private static readonly string[] Sr6InventorySectionIds = ["gear", "cyberwares", "vehicles", "spirits", "sprites"];

    private static object ReadInventorySection(CharacterSectionService service, string section, CharacterDocument document)
        => section switch
        {
            "gear" => service.ParseGear(document), "cyberwares" => service.ParseCyberwares(document),
            "vehicles" => service.ParseVehicles(document), "spirits" or "sprites" => service.ParseSpirits(document),
            _ => throw new ArgumentOutOfRangeException(nameof(section))
        };

    private static object ReadInventoryStringSection(ICharacterSectionService service, string section, string xml)
        => section switch
        {
            "gear" => service.ParseGear(xml), "cyberwares" => service.ParseCyberwares(xml),
            "vehicles" => service.ParseVehicles(xml), "spirits" or "sprites" => service.ParseSpirits(xml),
            _ => throw new ArgumentOutOfRangeException(nameof(section))
        };

    private static object ReadInventoryAdapterSection(ICharacterSectionService service, string section, CharacterDocument document)
        => section switch
        {
            "gear" => new XmlCharacterInventoryQueries(service).ParseGear(document),
            "cyberwares" => new XmlCharacterInventoryQueries(service).ParseCyberwares(document),
            "vehicles" => new XmlCharacterInventoryQueries(service).ParseVehicles(document),
            "spirits" or "sprites" => new XmlCharacterMagicResonanceQueries(service).ParseSpirits(document),
            _ => throw new ArgumentOutOfRangeException(nameof(section))
        };

    private static void AssertInventoryForwarders(ICharacterSectionService service, string section, CharacterDocument document, object expected)
    {
        Assert.AreEqual(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(ReadInventoryAdapterSection(service, section, document)), section);
        Assert.AreEqual(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(new XmlCharacterSectionQueries(service).ParseSection(section, document)), section);
    }

    private sealed class InventoryRecordingSourceResolver : ICharacterSourceDataResolver
    {
        public int ReadCount { get; private set; }
        public ICharacterSourceDataContext? TryCreateContext(string characterXml) { ReadCount++; return null; }
    }

    private static void AssertSr6InventoryReadOnly(CharacterSectionService service, CharacterDocument document)
    {
        var gear = service.ParseGear(document);
        Assert.AreEqual(2, gear.Count);
        Assert.AreEqual("Saved commlink / Saved module", gear.Gear[1].HierarchyPath);
        Assert.AreEqual("g", gear.Gear[1].ParentGuid);
        Assert.AreEqual(1, gear.Gear[1].Depth);
        Assert.AreEqual(1, gear.Gear[0].ChildCount);
        Assert.AreEqual("3", gear.Gear[0].Quantity);
        Assert.AreEqual("Rating * 100", gear.Gear[0].Cost);
        Assert.AreEqual(2, gear.Gear[0].MatrixDamage);
        Assert.IsTrue(gear.Gear[0].Equipped && gear.Gear[0].WirelessEnabled && gear.Gear[0].HomeNode);
        foreach (var item in gear.Gear) AssertSr6GearReadOnly(item);

        var cyberwares = service.ParseCyberwares(document);
        Assert.AreEqual(4, cyberwares.Count);
        CollectionAssert.AreEqual(new[] { "Saved implant", "Direct child", "Children child", "Cyberwares child" }, cyberwares.Cyberwares.Select(item => item.Name).ToArray());
        Assert.AreEqual(3, cyberwares.Cyberwares[0].ChildCount);
        Assert.AreEqual("c", cyberwares.Cyberwares[1].ParentGuid);
        Assert.AreEqual("Saved implant > Direct child", cyberwares.Cyberwares[1].HierarchyPath);
        Assert.AreEqual("0.5", cyberwares.Cyberwares[0].Essence);
        Assert.AreEqual("alphaware", cyberwares.Cyberwares[0].Grade);
        Assert.AreEqual("sr6-source", cyberwares.Cyberwares[0].Source);
        Assert.AreEqual(2, cyberwares.Cyberwares[0].MatrixDamage);
        foreach (var item in cyberwares.Cyberwares)
        {
            Assert.IsFalse(item.CareerEditable || item.MatrixConditionMaximumExact);
            Assert.AreEqual(0, item.MatrixConditionMaximum);
            Assert.IsNull(item.ActiveCommlinkSemantics);
            Assert.IsNull(item.CommerceSemantics);
            Assert.IsNull(item.PrototypeTranshumanSemantics);
        }

        var vehicle = service.ParseVehicles(document).Vehicles.Single();
        Assert.AreEqual("Saved drone", vehicle.Name);
        Assert.AreEqual("4", vehicle.Body);
        Assert.AreEqual(1, vehicle.ModCount);
        Assert.AreEqual(1, vehicle.WeaponCount);
        Assert.AreEqual("Trunk", vehicle.Locations!.Single().Name);
        Assert.AreEqual(1, vehicle.LocationCount);
        Assert.AreEqual(3, vehicle.PhysicalDamage);
        Assert.AreEqual(2, vehicle.MatrixDamage);
        Assert.IsFalse(vehicle.CareerEditable || vehicle.PhysicalConditionMaximumExact || vehicle.MatrixConditionMaximumExact);
        Assert.AreEqual(0, vehicle.PhysicalConditionMaximum);
        Assert.AreEqual(0, vehicle.MatrixConditionMaximum);
        Assert.IsNull(vehicle.ActiveCommlinkSemantics);
        Assert.IsNotNull(vehicle.OnboardEquipment);
        var equipment = vehicle.OnboardEquipment;
        Assert.AreEqual("v", equipment.OwnerGuid);
        Assert.AreEqual("Vehicle", equipment.OwnerKind);
        Assert.AreEqual("Onboard gear", equipment.Gear.Single().Name);
        Assert.AreEqual("Mounted weapon", equipment.Weapons.Single().Name);
        CollectionAssert.AreEqual(new[] { "Weapon mount", "Vehicle modification", "Weapon contents" }, equipment.Children.Select(child => child.OwnerKind).ToArray());
        CollectionAssert.AreEqual(new[] { "Mount gear", "Mod gear", "Weapon gear" }, equipment.Children.Select(child => child.Gear.Single().Name).ToArray());
        foreach (var owner in equipment.Children.Prepend(equipment))
        {
            foreach (var item in owner.Gear) AssertSr6GearReadOnly(item);
            foreach (var item in owner.Weapons)
            {
                Assert.IsFalse(item.CareerEditable || item.MatrixConditionMaximumExact);
                Assert.AreEqual(0, item.MatrixConditionMaximum);
                Assert.IsNull(item.ActiveCommlinkSemantics);
                Assert.IsNull(item.HomeNodeSemantics);
                Assert.IsNull(item.Sr6);
            }
        }

        var spirits = service.ParseSpirits(document);
        Assert.IsTrue(spirits.Created);
        Assert.AreEqual(3, spirits.Count, "Unnamed structured data must not become a name.");
        var sprite = spirits.Spirits[0];
        Assert.AreEqual("Saved sprite", sprite.Name);
        Assert.AreEqual("Sprite", sprite.EntityType);
        Assert.AreEqual(4, sprite.Force);
        Assert.AreEqual(2, sprite.Services);
        Assert.IsTrue(sprite.Bound);
        Assert.AreEqual("Courier", sprite.CritterName);
        Assert.IsTrue(sprite.LinkedCharacter!.IsLinked && sprite.LinkedCharacter.IdentityResolved);
        Assert.AreEqual("linked.chum6", sprite.LinkedCharacter.FileName);
        Assert.AreEqual("Linked sprite", sprite.LinkedCharacter.DisplayName);
        Assert.AreEqual("Text-only spirit", spirits.Spirits[2].Name);
        foreach (var spirit in spirits.Spirits)
        {
            Assert.IsFalse(spirit.ForceEditable || spirit.ForceMaximumExact || spirit.CritterNameEditableExact);
            Assert.AreEqual(0, spirit.ForceMaximum);
            Assert.IsNull(spirit.FetteringSemantics);
            Assert.IsNull(spirit.NameChoiceSemantics);
        }
    }

    private static void AssertSr6GearReadOnly(CharacterGearSummary gear)
    {
        Assert.IsFalse(gear.CareerEditable || gear.MatrixConditionMaximumExact);
        Assert.AreEqual(0, gear.MatrixConditionMaximum);
        Assert.IsNull(gear.QuantitySemantics);
        Assert.IsNull(gear.ActiveCommlinkSemantics);
    }

    private static XElement Sr6InventoryOutputXml(string edition = "<gameedition>SR6</gameedition>")
        => XElement.Parse($"""
            <character>{edition}<created>true</created><resenabled>true</resenabled><magenabled>true</magenabled>
            <attributes><attribute><name>RES</name><totalvalue>6</totalvalue></attribute>
            <attribute><name>MAG</name><value>6</value><totalvalue>6</totalvalue></attribute></attributes>
            <gears><gear><guid>g</guid><name>Saved commlink</name><rating>4</rating><devicerating>4</devicerating>
              <canformpersona>Self</canformpersona><qty>3</qty><cost>Rating * 100</cost><equipped>true</equipped>
              <wirelesson>true</wirelesson><homenode>true</homenode><matrixcmfilled>2</matrixcmfilled>
              <children><gear><guid>gc</guid><name>Saved module</name><qty>2</qty><devicerating>2</devicerating></gear></children>
            </gear><gear><qty>7</qty></gear></gears>
            <cyberwares><cyberware><guid>c</guid><name>Saved implant</name><ess>0.5</ess><grade>alphaware</grade>
              <devicerating>4</devicerating><matrixcmfilled>2</matrixcmfilled><source>sr6-source</source>
              <cyberware><guid>c1</guid><name>Direct child</name></cyberware>
              <children><cyberware><guid>c2</guid><name>Children child</name></cyberware></children>
              <cyberwares><cyberware><guid>c3</guid><name>Cyberwares child</name></cyberware></cyberwares>
            </cyberware></cyberwares>
            <vehicles><vehicle><guid>v</guid><name>Saved drone</name><category>Drones: Small</category>
              <body>4</body><devicerating>4</devicerating><physicalcmfilled>3</physicalcmfilled><matrixcmfilled>2</matrixcmfilled>
              <locations><location><guid>vl</guid><name>Trunk</name></location></locations>
              <gears><gear><guid>vg</guid><name>Onboard gear</name><devicerating>4</devicerating></gear></gears>
              <weapons><weapon><guid>vw</guid><name>Mounted weapon</name><devicerating>4</devicerating>
                <gears><gear><guid>vwg</guid><name>Weapon gear</name></gear></gears></weapon></weapons>
              <weaponmounts><weaponmount><guid>vm</guid><name>Mount</name>
                <gears><gear><guid>vmg</guid><name>Mount gear</name></gear></gears></weaponmount></weaponmounts>
              <mods><mod><guid>vmod</guid><name>Mod</name><bonus />
                <gears><gear><guid>vmodg</guid><name>Mod gear</name></gear></gears></mod></mods>
            </vehicle></vehicles>
            <spirits><spirit><guid>s</guid><name>Saved sprite</name><type>Sprite</type><force>4</force><services>2</services>
              <bound>true</bound><crittername>Courier</crittername><file>linked.chum6</file>
              <chummercomplete><linkedcharacter><name>Linked identity</name><displayname>Linked sprite</displayname></linkedcharacter></chummercomplete>
            </spirit><spirit><name>Saved spirit</name><type>Spirit</type><force>4</force></spirit>
            <spirit>Text-only spirit</spirit><spirit><force>9</force></spirit></spirits></character>
            """);

    [TestMethod]
    [DataRow("<gameedition>SR6</gameedition>", "sr6", true, true)]
    [DataRow("<edition>SR6</edition>", null, true, false)]
    [DataRow("<gameedition>SHADOWRUN 6TH EDITION</gameedition>", " SR6 ", true, true)]
    [DataRow("", "sr6", false, false)]
    [DataRow("<gameedition />", "sr6", false, false)]
    [DataRow("<notes><gameedition>SR5</gameedition></notes>", "sr6", false, false)]
    [DataRow("<other:gameedition xmlns:other='urn:other'>SR5</other:gameedition>", "sr6", false, false)]
    public void Sr6_items_preserve_saved_output_without_legacy_sources_or_arithmetic(
        string edition, string? authority, bool nativeValues, bool equipmentProfiles)
    {
        var document = EquipmentOutputDocument(Sr6ItemOutputXml(edition), authority);
        var service = new CharacterSectionService(new RejectSr5SourceResolver());
        var weapons = service.ParseWeapons(document);
        var armors = service.ParseArmors(document);
        var qualities = service.ParseQualities(document);
        Assert.AreEqual(1, weapons.Count);
        Assert.AreEqual(1, armors.Count);
        Assert.AreEqual(4, qualities.Count, "Quality rows retain their existing order, including unnamed rows.");
        var weapon = weapons.Weapons.Single();
        var armor = armors.Armors.Single();
        Assert.AreEqual(new CharacterWeaponSummary(
            "w", "Saved weapon", "Pistols", "Ranged", "saved damage", "saved ap", "saved accuracy", "SA", "saved ammo",
            "Rating * 100", true, Source: "saved source", Notes: "weapon note", CustomName: "weapon alias",
            WirelessEnabled: true, MatrixDamage: 4, CareerEditable: true), weapon with { Sr6 = null });
        Assert.AreEqual(new CharacterArmorSummary(
            "a", "Saved armor", "Armor", "12", "0", "Rating * 200", true,
            Source: "saved source", Notes: "armor note", CustomName: "armor alias", WirelessEnabled: true,
            MatrixDamage: 3, ActiveCommlink: true, IsCommlink: true, HomeNode: true, EquippedExact: true,
            CareerEditable: true), armor with { Sr6 = null });
        Assert.AreEqual(equipmentProfiles, weapon.Sr6 is not null);
        Assert.AreEqual(equipmentProfiles, armor.Sr6 is not null);
        if (equipmentProfiles)
        {
            Assert.AreEqual(0, weapon.Sr6!.Profile.Attacks.Single().AttackRatings.Close);
            Assert.IsNull(weapon.Sr6.Profile.Attacks.Single().AttackRatings.Extreme);
            Assert.AreEqual(new Sr6CreationArmorProfile(3, 7), armor.Sr6!.Profile);
        }
        Assert.AreEqual(new CharacterQualitySummary("Partial quality", "saved source", -7, "q", "quality note", "quality alias"),
            qualities.Qualities[0] with { Sr6 = null });
        Assert.AreEqual(11, qualities.Qualities[1].BP);
        Assert.AreEqual("Unknown quality", qualities.Qualities[2].Name);
        Assert.AreEqual("", qualities.Qualities[3].Name);
        foreach (var quality in qualities.Qualities) Assert.IsNull(quality.LevelSemantics);
        Assert.AreEqual(nativeValues, qualities.Qualities[0].Sr6 is not null);
        Assert.AreEqual(nativeValues, qualities.Qualities[1].Sr6 is not null);
        Assert.IsNull(qualities.Qualities[2].Sr6);
        Assert.IsNull(qualities.Qualities[3].Sr6);
        if (nativeValues)
        {
            Assert.AreEqual("partial-quality", qualities.Qualities[0].Sr6!.Id);
            Assert.IsNull(qualities.Qualities[0].Sr6!.FamilyId);
            Assert.IsNull(qualities.Qualities[0].Sr6!.KarmaCost);
            Assert.AreEqual(new CharacterSr6QualityRating(2, null, null), qualities.Qualities[0].Sr6!.Rating);
            Assert.AreEqual(0, qualities.Qualities[1].Sr6!.KarmaCost);
            Assert.IsNull(qualities.Qualities[1].Sr6!.Rating);
        }

        string before = document.Content;
        foreach (string section in Sr6ItemSectionIds)
        {
            object expected = ReadItemSection(service, section, document);
            AssertItemForwarders(service, section, document, expected);
            if (authority is not null)
                Assert.AreEqual(JsonSerializer.Serialize(expected),
                    JsonSerializer.Serialize(SkillQualityCodec().ParseSection(section, SkillQualityEnvelope(document.Content))), section);
            if (nativeValues)
            {
                var unbound = new CharacterDocument(document.Content);
                Assert.AreEqual(JsonSerializer.Serialize(ReadItemSection(service, section, unbound)),
                    JsonSerializer.Serialize(ReadItemStringSection(service, section, document.Content)), section);
            }
        }
        Assert.AreEqual(before, document.Content);
    }

    [TestMethod]
    [DataRow("<gameedition>SR6</gameedition>", null)]
    [DataRow("<gameedition>SR6</gameedition>", "sr6")]
    [DataRow("", "sr6")]
    [DataRow("<gameedition />", "sr6")]
    public void Empty_sr6_item_sections_skip_legacy_sources(string edition, string? authority)
    {
        var document = EquipmentOutputDocument(XElement.Parse($"<character>{edition}<created>true</created></character>"), authority);
        var service = new CharacterSectionService(new RejectSr5SourceResolver());
        foreach (string section in Sr6ItemSectionIds)
        {
            object value = ReadItemSection(service, section, document);
            Assert.AreEqual(0, JsonSerializer.SerializeToElement(value, value.GetType()).GetProperty("Count").GetInt32(), section);
            AssertItemForwarders(service, section, document, value);
        }
    }

    [TestMethod]
    [DataRow("nested-gear", 4)]
    [DataRow("weapon-chain", 4)]
    [DataRow("armor", 3)]
    [DataRow("stale", 1)]
    [DataRow("ambiguous", 1)]
    [DataRow("cycle", 1)]
    public void Sr6_weapon_saved_matrix_damage_preserves_parent_resolution(string parent, int expectedDamage)
    {
        XElement root = Sr6ItemOutputXml("<gameedition>SR6</gameedition>");
        XElement weapon = root.Element("weapons")!.Element("weapon")!;
        switch (parent)
        {
            case "weapon-chain":
            case "cycle":
                weapon.SetElementValue("parentid", "intermediate");
                root.Element("weapons")!.Add(new XElement("weapon", new XElement("guid", "intermediate"),
                    new XElement("parentid", parent == "cycle" ? "w" : "nested-parent")));
                break;
            case "armor": weapon.SetElementValue("parentid", "a"); break;
            case "stale": weapon.SetElementValue("parentid", "missing"); break;
            case "ambiguous":
                root.Element("gears")!.Add(new XElement("gear", new XElement("guid", "nested-parent"), new XElement("matrixcmfilled", 9)));
                break;
        }
        var historical = new XElement(root);
        historical.Element("gameedition")!.Remove();
        var service = new CharacterSectionService(new RejectSr5SourceResolver());
        foreach (var document in new[] { EquipmentOutputDocument(root), EquipmentOutputDocument(root, null), EquipmentOutputDocument(historical) })
        {
            var value = service.ParseWeapons(document);
            var summary = value.Weapons.Single();
            Assert.AreEqual(expectedDamage, summary.MatrixDamage);
            Assert.AreEqual(0, summary.MatrixConditionMaximum);
            Assert.IsFalse(summary.MatrixConditionMaximumExact);
            Assert.IsNull(summary.HomeNodeSemantics);
            Assert.IsNull(summary.ActiveCommlinkSemantics);
            AssertItemForwarders(service, "weapons", document, value);
        }
    }

    [TestMethod]
    [DataRow("<sr6karmacost>invalid</sr6karmacost>")]
    [DataRow("<sr6rating total='2' innate='2' purchased='1' />")]
    [DataRow("<sr6id>one</sr6id><sr6id>two</sr6id>")]
    public void Sr6_quality_validation_requires_native_authority_and_keeps_conflicts(string values)
    {
        var service = new CharacterSectionService(new RejectSr5SourceResolver());
        XElement root = XElement.Parse($"<character><gameedition>SR6</gameedition><qualities><quality><name>Saved quality</name>{values}</quality></qualities></character>");
        foreach (string? authority in new string?[] { null, RulesetDefaults.Sr6 })
        {
            var document = EquipmentOutputDocument(root, authority);
            Assert.ThrowsExactly<XmlException>(() => service.ParseQualities(document));
            Assert.ThrowsExactly<XmlException>(() => ReadItemAdapterSection(service, "qualities", document));
            Assert.ThrowsExactly<XmlException>(() => new XmlCharacterSectionQueries(service).ParseSection("qualities", document));
        }
        Assert.ThrowsExactly<XmlException>(() => service.ParseQualities(root.ToString()));
        root.Element("gameedition")!.Remove();
        var historical = EquipmentOutputDocument(root);
        var value = service.ParseQualities(historical);
        Assert.AreEqual("Saved quality", value.Qualities.Single().Name);
        Assert.IsNull(value.Qualities.Single().Sr6);
        Assert.IsNull(value.Qualities.Single().LevelSemantics);
        AssertItemForwarders(service, "qualities", historical, value);
    }

    [TestMethod]
    [DataRow("<gameedition>SR5</gameedition>", "sr5")]
    [DataRow("<gameedition>SR5</gameedition>", null)]
    [DataRow("", "sr5")]
    [DataRow("", null)]
    [DataRow("<notes><gameedition>SR6</gameedition></notes>", null)]
    [DataRow("<other:gameedition xmlns:other='urn:other'>SR6</other:gameedition>", null)]
    public void Legacy_item_sections_keep_source_reads_and_exact_arithmetic(string edition, string? authority)
    {
        XElement root = Sr6ItemOutputXml(edition);
        root.Element("weapons")!.Element("weapon")!.Element("parentid")!.Remove();
        var document = EquipmentOutputDocument(root, authority);
        var resolver = new InventoryRecordingSourceResolver();
        var service = new CharacterSectionService(resolver);
        var weapon = service.ParseWeapons(document).Weapons.Single();
        var armor = service.ParseArmors(document).Armors.Single();
        var qualities = service.ParseQualities(document);
        Assert.AreEqual(2, resolver.ReadCount, "Weapon and quality source contexts remain part of the legacy path.");
        Assert.AreEqual(10, weapon.MatrixConditionMaximum);
        Assert.IsTrue(weapon.MatrixConditionMaximumExact);
        Assert.AreEqual(9, armor.MatrixConditionMaximum);
        Assert.IsTrue(armor.MatrixConditionMaximumExact);
        Assert.AreEqual(1, armor.ArmorDamage);
        Assert.AreEqual(6, armor.ArmorDamageMaximum);
        Assert.IsTrue(armor.ArmorDamageMaximumExact);
        Assert.IsNull(weapon.Sr6);
        Assert.IsNull(armor.Sr6);
        Assert.AreEqual(-7, qualities.Qualities[0].BP);
        foreach (var quality in qualities.Qualities) Assert.IsNull(quality.Sr6);
        foreach (string section in Sr6ItemSectionIds)
        {
            object expected = ReadItemStringSection(service, section, document.Content);
            Assert.AreEqual(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(ReadItemSection(service, section, document)), section);
            AssertItemForwarders(service, section, document, expected);
        }
    }

    private static readonly string[] Sr6ItemSectionIds = ["weapons", "armors", "qualities"];

    private static object ReadItemSection(CharacterSectionService service, string section, CharacterDocument document)
        => section switch
        {
            "weapons" => service.ParseWeapons(document), "armors" => service.ParseArmors(document),
            "qualities" => service.ParseQualities(document), _ => throw new ArgumentOutOfRangeException(nameof(section))
        };

    private static object ReadItemStringSection(ICharacterSectionService service, string section, string xml)
        => section switch
        {
            "weapons" => service.ParseWeapons(xml), "armors" => service.ParseArmors(xml),
            "qualities" => service.ParseQualities(xml), _ => throw new ArgumentOutOfRangeException(nameof(section))
        };

    private static object ReadItemAdapterSection(ICharacterSectionService service, string section, CharacterDocument document)
        => section switch
        {
            "weapons" => new XmlCharacterInventoryQueries(service).ParseWeapons(document),
            "armors" => new XmlCharacterInventoryQueries(service).ParseArmors(document),
            "qualities" => new XmlCharacterSocialNarrativeQueries(service).ParseQualities(document),
            _ => throw new ArgumentOutOfRangeException(nameof(section))
        };

    private static void AssertItemForwarders(ICharacterSectionService service, string section, CharacterDocument document, object expected)
    {
        Assert.AreEqual(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(ReadItemAdapterSection(service, section, document)), section);
        Assert.AreEqual(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(new XmlCharacterSectionQueries(service).ParseSection(section, document)), section);
    }

    private static XElement Sr6ItemOutputXml(string edition)
    {
        XElement root = EquipmentOutputXml(edition);
        root.Add(new XElement("created", true));
        XElement weapon = root.Element("weapons")!.Element("weapon")!;
        weapon.Add(XElement.Parse("""
            <saved><guid>w</guid><category>Pistols</category><type>Ranged</type><damage>saved damage</damage>
              <ap>saved ap</ap><accuracy>saved accuracy</accuracy><mode>SA</mode><ammo>saved ammo</ammo>
              <cost>Rating * 100</cost><equipped>true</equipped><wirelesson>true</wirelesson>
              <source>saved source</source><notes>weapon note</notes><extra>weapon alias</extra>
              <matrixcmfilled>1</matrixcmfilled><parentid>nested-parent</parentid><devicerating>4</devicerating>
              <underbarrel><weapon><name>Nested weapon</name></weapon></underbarrel></saved>
            """).Elements());
        XElement armor = root.Element("armors")!.Element("armor")!;
        armor.Add(XElement.Parse("""
            <saved><guid>a</guid><category>Armor</category><cost>Rating * 200</cost><equipped>true</equipped>
              <wirelesson>true</wirelesson><source>saved source</source><notes>armor note</notes><extra>armor alias</extra>
              <matrixcmfilled>3</matrixcmfilled><active>true</active><homenode>true</homenode>
              <gears><gear><name>Persona module</name><canformpersona>Parent</canformpersona></gear></gears></saved>
            """).Elements());
        root.Element("weapons")!.Add(new XElement("weapon", new XElement("name", " ")));
        root.Element("armors")!.Add(new XElement("armor", new XElement("name", " ")));
        root.Add(XElement.Parse("""
            <gears><gear><guid>outer</guid><name>Outer</name><children>
              <gear><guid>nested-parent</guid><name>Parent</name><matrixcmfilled>4</matrixcmfilled><devicerating>4</devicerating></gear>
            </children></gear></gears>
            """));
        root.Add(XElement.Parse("""
            <qualities>
              <quality><name>Partial quality</name><guid>q</guid><source>saved source</source><bp>-7</bp>
                <notes>quality note</notes><extra>quality alias</extra><sr6id>partial-quality</sr6id><sr6rating total="2" /></quality>
              <quality><name>Free quality</name><bp>11</bp><sr6karmacost>0</sr6karmacost></quality>
              <quality><name>Unknown quality</name></quality><quality><bp>3</bp></quality>
            </qualities>
            """));
        return root;
    }

    private static XElement EquipmentOutputXml(string edition = "<gameedition>SR6</gameedition>")
        => XElement.Parse($"""
            <character>{edition}<weapons><weapon><name>Saved weapon</name>
              <sr6equipmentprofile schema="chummer.sr6.equipment-profile.v1">
                <sourcesha256>{new string('a', 64)}</sourcesha256>
                <sources><anchor>sr6_core_de_2024:p256</anchor></sources>
                <weapon scope="catalog-statistics"><ammunitionincluded>false</ammunitionincluded>
                  <minimumcarrystrength>5</minimumcarrystrength>
                  <includedaccessories><accessory id="smartgun" /></includedaccessories>
                  <attack id="primary" source="sr6_core_de_2024:p256"><skill>Firearms</skill>
                    <damage kind="physical" electrical="false" base="4" />
                    <attackratings><range id="close" available="true" base="0" />
                      <range id="near" available="true" base="11" /><range id="medium" available="true" base="7" />
                      <range id="far" available="true" base="1" /><range id="extreme" available="false" /></attackratings>
                    <firemodes><mode>SA</mode><mode>BF</mode></firemodes>
                    <magazineoptions><magazine capacity="10" feed="clip" /></magazineoptions>
                  </attack>
                </weapon><traits><trait id="concealability" value="-1" source="sr6_core_de_2024:p256" /></traits>
              </sr6equipmentprofile>
            </weapon></weapons><armors><armor><name>Saved armor</name>
              <armor>12</armor><rating>0</rating><damage>1</damage><matrixcmbonus>0</matrixcmbonus>
              <sr6equipmentprofile schema="chummer.sr6.equipment-profile.v1">
                <sourcesha256>{new string('b', 64)}</sourcesha256><sources><anchor>sr6_core_de_2024:p266</anchor></sources>
                <armor><defenseratingbonus>3</defenseratingbonus><modificationcapacity>7</modificationcapacity></armor>
                <traits><trait id="armor-does-not-stack" source="sr6_core_de_2024:p266" /></traits>
              </sr6equipmentprofile>
            </armor></armors></character>
            """);
}
