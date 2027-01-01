#nullable enable annotations

using System;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Rulesets;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public class HeroLabShadowrunImporterTests
{
    internal const string PopulatedOnlineJson = """
        {"metadata":{"gameCode":"SR6","gameName":"Shadowrun Sixth World",
          "hloVersion":"6.5.0","exportVersion":"2026.07"},
         "actors":{"actor_1":{"name":"Section Runner","gameValues":{
          "metatype":"Human","buildMethod":"Priority","karma":12,"nuyen":"3400.50"},
          "items":{
            "as_body":{"name":"Body","compset":"ability","baseValue":2,"totalValue":4,
              "minimum":1,"naturalMaximum":6,"augmentedMaximum":10,"category":"Standard"},
            "sk_athletics":{"name":"Athletics","compset":"skill","baseValue":3,"totalValue":3},
            "con_fixer":{"name":"Mara & Co","compset":"contact","role":"Fixer","connection":4,"loyalty":2},
            "gr_medkit":{"name":"Medkit","compset":"gear","quantity":2,"rating":3,"wireless":true},
            "wp_pistol":{"name":"Pistol","compset":"weapon"},
            "ar_coat":{"name":"Coat","compset":"armor","rating":2},
            "cw_eye":{"name":"Cybereyes","compset":"cyberware","rating":1},
            "ve_bike":{"name":"Bike","compset":"vehicle"}
          }}}}
        """;

    [TestMethod]
    public void Online_native_sections_preserve_saved_values_and_exact_original()
    {
        string xml = HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(PopulatedOnlineJson, "sections.json");
        XElement root = XElement.Parse(xml);
        Assert.AreEqual(PopulatedOnlineJson, root.Element("herolabsource")!.Element("originaljson")!.Value);
        var sections = new CharacterSectionService();
        var body = sections.ParseAttributes(xml).Attributes.Single();
        Assert.AreEqual("BOD", body.Name);
        Assert.AreEqual(2, body.BaseValue);
        Assert.AreEqual(4, body.TotalValue);
        Assert.AreEqual(0, body.KarmaValue); // Modified total is not purchased karma.
        var detail = sections.ParseAttributeDetails(xml).Attributes.Single();
        Assert.AreEqual(1, detail.MetatypeMin);
        Assert.AreEqual(6, detail.MetatypeMax);
        Assert.AreEqual(10, detail.MetatypeAugMax);
        var skill = sections.ParseSkills(xml).Skills.Single();
        Assert.AreEqual("Athletics", skill.Name);
        Assert.AreEqual(3, skill.Sr6!.Rating);
        var contact = sections.ParseContacts(xml).Contacts.Single();
        Assert.AreEqual("Mara & Co", contact.Name);
        Assert.AreEqual("Fixer", contact.Role);
        Assert.AreEqual(4, contact.Connection);
        Assert.AreEqual(2, contact.Loyalty);
        var gear = sections.ParseGear(xml).Gear.Single();
        Assert.AreEqual("Medkit", gear.Name);
        Assert.AreEqual("2", gear.Quantity);
        Assert.AreEqual("3", gear.Rating);
        Assert.IsTrue(gear.WirelessEnabled);
        Assert.AreEqual("Pistol", sections.ParseWeapons(xml).Weapons.Single().Name);
        Assert.AreEqual("2", sections.ParseArmors(xml).Armors.Single().Rating);
        Assert.AreEqual("1", sections.ParseCyberwares(xml).Cyberwares.Single().Rating);
        Assert.AreEqual("Bike", sections.ParseVehicles(xml).Vehicles.Single().Name);
    }

    [DataTestMethod]
    [DataRow("spell")]
    [DataRow("armor")]
    [DataRow("gear")]
    [DataRow("ability")]
    [DataRow("skill")]
    [DataRow("quality")]
    [DataRow("contact")]
    [DataRow("augmentation")]
    [DataRow("bioware")]
    [DataRow("vehicle")]
    [DataRow("power")]
    [DataRow("complexform")]
    [DataRow("weapon spell")]
    public void Online_conflicting_recognized_item_classifications_are_refused(string compset)
    {
        string json = PopulatedOnlineJson.Replace("\"compset\":\"weapon\"",
            "\"compset\":\"" + compset + "\"", StringComparison.Ordinal);
        var snapshotError = Assert.ThrowsExactly<InvalidOperationException>(() =>
            HeroLabShadowrunImporter.ImportOnlineJson(json, "classification.json"));
        StringAssert.Contains(snapshotError.Message, "conflicting item classification");
        StringAssert.Contains(snapshotError.Message, "wp_pistol");
        var nativeError = Assert.ThrowsExactly<InvalidOperationException>(() =>
            HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "classification.json"));
        StringAssert.Contains(nativeError.Message, snapshotError.Message);
        StringAssert.Contains(nativeError.Message, "Keep the original Hero Lab Online export");
    }

    [DataTestMethod]
    [DataRow("\"compset\":\"weapon\"", "\"compset\":\"\"")]
    [DataRow("\"compset\":\"weapon\"", "\"compset\":\"unclassified\"")]
    [DataRow("\"compset\":\"weapon\"", "\"comp_set\":\"WEAPON\"")]
    [DataRow("\"wp_pistol\"", "\"entry_42\"")]
    [DataRow("\"compset\":\"cyberware\"", "\"compset\":\"augmentation\"")]
    [DataRow("\"compset\":\"cyberware\"", "\"compset\":\"bioware\"")]
    [DataRow("\"name\":\"Pistol\"", "\"name\":\"Pistol\",\"item_id\":\"wp_pistol\"")]
    [DataRow("\"name\":\"Pistol\",\"compset\":\"weapon\"", "\"name\":\"Pistol\"")]
    public void Online_consistent_item_classifications_preserve_all_populated_sections(string before, string after)
    {
        string json = PopulatedOnlineJson.Replace(before, after, StringComparison.Ordinal);
        XElement root = XElement.Parse(HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "classification.json"));
        Assert.AreEqual(json, root.Element("herolabsource")!.Element("originaljson")!.Value);
        HeroLabImportSnapshot snapshot = HeroLabShadowrunImporter.ImportOnlineJson(json, "classification.json");
        Assert.AreEqual(1, snapshot.Weapons.Count);
        Assert.AreEqual(1, snapshot.Armors.Count);
        Assert.AreEqual(1, snapshot.Cyberwares.Count);
        Assert.AreEqual(1, snapshot.Vehicles.Count);
        Assert.AreEqual(1, snapshot.Attributes.Attributes.Count);
    }

    [DataTestMethod]
    [DataRow("{\"wp_pistol\":{\"name\":\"Pistol\"},\"wp_pistol\":{\"name\":\"Pistol\"}}")]
    [DataRow("{\"wp_pistol\":{\"name\":\"Pistol\"},\"wp_pistol\":{\"name\":\"Different pistol\"}}")]
    [DataRow("{\"first\":{\"id\":\"wp_pistol\",\"name\":\"Pistol\",\"compset\":\"weapon\"},\"second\":{\"item_id\":\"wp_pistol\",\"name\":\"Pistol\",\"compset\":\"weapon\"}}")]
    [DataRow("[{\"id\":\"wp_pistol\",\"name\":\"Pistol\"},{\"item_id\":\"wp_pistol\",\"name\":\"Pistol\"}]")]
    [DataRow("{\"gr_bag\":{\"name\":\"Bag\",\"items\":{\"wp_pistol\":{\"name\":\"Pistol\"},\"wp_pistol\":{\"name\":\"Pistol\"}}}}")]
    [DataRow("[{\"id\":\"gr_bag\",\"name\":\"Bag\",\"items\":[{\"id\":\"wp_pistol\",\"name\":\"Pistol\"},{\"itemId\":\"wp_pistol\",\"name\":\"Pistol\"}]}]")]
    [DataRow("{\"wp_pistol\":{\"name\":\"Pistol\",\"items\":[{\"id\":\"wp_pistol\",\"name\":\"Pistol\"}]}}")]
    [DataRow("[{\"id\":\"gr_bag\",\"name\":\"Bag\",\"items\":[{\"id\":\"wp_pistol\",\"name\":\"Pistol\"}]},{\"id\":\"wp_pistol\",\"name\":\"Pistol\"}]")]
    public void Online_duplicate_item_identities_are_refused_in_object_array_and_nested_items(string items)
    {
        string json = OnlineIdentityItemsJson(items);
        var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
            HeroLabShadowrunImporter.ImportOnlineJson(json, "identity.json"));
        StringAssert.Contains(error.Message, "duplicate item identity 'wp_pistol'");
        var nativeError = Assert.ThrowsExactly<InvalidOperationException>(() =>
            HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "identity.json"));
        StringAssert.Contains(nativeError.Message, "Keep the original Hero Lab Online export");
    }

    [DataTestMethod]
    [DataRow("[{\"id\":\"wp_first\",\"name\":\"Pistol\"},{\"item_id\":\"wp_second\",\"name\":\"Pistol\"}]")]
    [DataRow("[{\"name\":\"Pistol\",\"compset\":\"weapon\"},{\"name\":\"Pistol\",\"compset\":\"weapon\"}]")]
    public void Online_distinct_and_anonymous_array_items_remain_separate_possessions(string items)
    {
        string json = OnlineIdentityItemsJson(items);
        Assert.AreEqual(2, HeroLabShadowrunImporter.ImportOnlineJson(json, "identity.json").Weapons.Count);
        XElement root = XElement.Parse(HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "identity.json"));
        Assert.AreEqual(2, root.Element("weapons")!.Elements("weapon").Count());
        Assert.AreEqual(json, root.Element("herolabsource")!.Element("originaljson")!.Value);
    }

    [TestMethod]
    public void Online_anonymous_nested_items_keep_the_existing_unclassified_fallback()
    {
        string json = OnlineIdentityItemsJson("[{\"name\":\"Bag\",\"items\":[{\"name\":\"First\"}]},{\"name\":\"Box\",\"items\":[{\"name\":\"Second\"}]}]");
        HeroLabImportSnapshot snapshot = HeroLabShadowrunImporter.ImportOnlineJson(json, "anonymous.json");
        CollectionAssert.AreEqual(new[] { "Bag", "First", "Box", "Second" },
            snapshot.Gear.Gear.Select(item => item.Name).ToArray());
    }

    private static string OnlineIdentityItemsJson(string items) => $$"""
        {"metadata":{"gameCode":"SR6","hloVersion":"6.5.0","exportVersion":"2026.07"},
         "actors":{"actor_1":{"name":"Identity Runner","gameValues":{"metatype":"Human","buildMethod":"Priority"},
         "items":{{items}} } } }
        """;

    [DataTestMethod]
    [DataRow("\"totalValue\":3", "\"totalValue\":5", "skill")]
    [DataRow("\"compset\":\"skill\"", "\"compset\":\"skill\",\"isKnowledge\":true", "skill")]
    [DataRow("\"loyalty\":2", "\"loyalty\":0", "contact")]
    [DataRow("\"quantity\":2", "\"quantity\":0", "inventory")]
    [DataRow("\"compset\":\"weapon\"", "\"compset\":\"weapon\",\"quantity\":2", "inventory")]
    [DataRow("\"naturalMaximum\":6", "\"naturalMaximum\":12", "attribute")]
    [DataRow("\"compset\":\"gear\"", "\"compset\":\"gear\",\"items\":[{\"name\":\"Child\"}]", "inventory")]
    [DataRow("\"compset\":\"weapon\"", "\"compset\":\"weapon\",\"damage\":\"3P\"", "inventory")]
    [DataRow("\"compset\":\"skill\"", "\"compset\":\"skill\",\"dicePool\":9", "skill")]
    [DataRow("\"sk_athletics\":{\"name\":\"Athletics\",\"compset\":\"skill\"", "\"qu_test\":{\"name\":\"Quality\",\"compset\":\"quality\"", "quality")]
    public void Online_native_conversion_refuses_lossy_sections_with_original_export_advice(string before, string after, string section)
    {
        string json = PopulatedOnlineJson.Replace(before, after, StringComparison.Ordinal);
        var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
            HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "lossy.json"));
        StringAssert.Contains(error.Message, section);
        StringAssert.Contains(error.Message, "Keep the original Hero Lab Online export");
        StringAssert.Contains(error.Message, "lossy.json");
    }

    [TestMethod]
    public void Online_explicit_zero_total_is_preserved_instead_of_replaced_by_base()
    {
        string json = PopulatedOnlineJson.Replace("\"totalValue\":4", "\"totalValue\":0", StringComparison.Ordinal);
        Assert.AreEqual(0, HeroLabShadowrunImporter.ImportOnlineJson(json, "zero.json").Attributes.Attributes.Single().TotalValue);
        string xml = HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "zero.json");
        Assert.AreEqual(0, new CharacterSectionService().ParseAttributes(xml).Attributes.Single().TotalValue);
    }

    [DataTestMethod]
    [DataRow("{}")]
    [DataRow("[]")]
    [DataRow("null")]
    [DataRow("\"\"")]
    [DataRow("\"maybe\"")]
    [DataRow("2")]
    [DataRow("0.5")]
    public void Online_malformed_booleans_are_never_defaulted_to_false(string token)
    {
        foreach (string field in new[] { "isKnowledge", "fromGroup", "wireless" })
        {
            string json = field == "wireless"
                ? PopulatedOnlineJson.Replace("\"wireless\":true", "\"wireless\":" + token, StringComparison.Ordinal)
                : PopulatedOnlineJson.Replace("\"compset\":\"skill\"", "\"compset\":\"skill\",\"" + field + "\":" + token, StringComparison.Ordinal);
            var snapshotError = Assert.ThrowsExactly<InvalidOperationException>(() =>
                HeroLabShadowrunImporter.ImportOnlineJson(json, "boolean.json"));
            StringAssert.Contains(snapshotError.Message, field);
            var nativeError = Assert.ThrowsExactly<InvalidOperationException>(() =>
                HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "boolean.json"));
            StringAssert.Contains(nativeError.Message, field);
            StringAssert.Contains(nativeError.Message, "boolean");
            StringAssert.Contains(nativeError.Message, "Keep the original Hero Lab Online export");
        }
    }

    [DataTestMethod]
    [DataRow("false", false)]
    [DataRow("true", true)]
    [DataRow("\"No\"", false)]
    [DataRow("\"YES\"", true)]
    [DataRow("\"false\"", false)]
    [DataRow("\"true\"", true)]
    [DataRow("0", false)]
    [DataRow("1", true)]
    [DataRow("\"0\"", false)]
    [DataRow("\"1\"", true)]
    public void Online_supported_booleans_preserve_their_value(string token, bool expected)
    {
        string json = PopulatedOnlineJson.Replace("\"wireless\":true", "\"wireless\":" + token, StringComparison.Ordinal)
            .Replace("\"compset\":\"skill\"", "\"compset\":\"skill\",\"isKnowledge\":false,\"fromGroup\":\"no\"", StringComparison.Ordinal);
        string xml = HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "boolean.json");
        Assert.AreEqual(expected, new CharacterSectionService().ParseGear(xml).Gear.Single().WirelessEnabled);
    }

    [DataTestMethod]
    [DataRow("\"totalValue\":4", "\"totalValue\":4,\"total_value\":4", "total")]
    [DataRow("\"totalValue\":4", "\"totalValue\":4,\"total_value\":5", "total")]
    [DataRow("\"totalValue\":4", "\"totalValue\":4,\"totalValue\":4", "total")]
    [DataRow("\"totalValue\":4", "\"totalValue\":4,\"TOTAL-VALUE\":5", "TOTAL-VALUE")]
    [DataRow("\"totalValue\":4", "\"totalValue\":4,\"modified\":4", "modified")]
    [DataRow("\"baseValue\":2", "\"baseValue\":2,\"scoreBase\":3", "scoreBase")]
    [DataRow("\"quantity\":2", "\"quantity\":2,\"qty\":2", "qty")]
    [DataRow("\"quantity\":2", "\"quantity\":2,\"qty\":3", "qty")]
    [DataRow("\"minimum\":1", "\"minimum\":1,\"min\":1", "min")]
    public void Online_duplicate_aliases_are_rejected_even_when_values_agree(string before, string after, string field)
    {
        string json = PopulatedOnlineJson.Replace(before, after, StringComparison.Ordinal);
        Assert.ThrowsExactly<InvalidOperationException>(() => HeroLabShadowrunImporter.ImportOnlineJson(json, "aliases.json"));
        var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
            HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "aliases.json"));
        StringAssert.Contains(error.Message, "duplicate");
        StringAssert.Contains(error.Message, field);
        StringAssert.Contains(error.Message, "Keep the original Hero Lab Online export");
    }

    [DataTestMethod]
    [DataRow("\"totalValue\"", "\"total_value\"")]
    [DataRow("\"baseValue\"", "\"base_value\"")]
    [DataRow("\"quantity\"", "\"qty\"")]
    [DataRow("\"naturalMaximum\"", "\"max\"")]
    [DataRow("\"augmentedMaximum\"", "\"aug_max\"")]
    public void Online_single_supported_alias_preserves_populated_sections(string before, string after)
    {
        string json = PopulatedOnlineJson.Replace(before, after, StringComparison.Ordinal);
        string xml = HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "single-alias.json");
        var sections = new CharacterSectionService();
        Assert.AreEqual(4, sections.ParseAttributes(xml).Attributes.Single().TotalValue);
        Assert.AreEqual(6, sections.ParseAttributeDetails(xml).Attributes.Single().MetatypeMax);
        Assert.AreEqual(10, sections.ParseAttributeDetails(xml).Attributes.Single().MetatypeAugMax);
        Assert.AreEqual("2", sections.ParseGear(xml).Gear.Single().Quantity);
    }

    [TestMethod]
    public void Online_native_conversion_rejects_conflicting_item_identity_aliases()
    {
        string json = PopulatedOnlineJson.Replace("\"name\":\"Body\"",
            "\"name\":\"Body\",\"id\":\"as_body\",\"itemid\":\"as_other\"", StringComparison.Ordinal);
        var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
            HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "identity.json"));
        StringAssert.Contains(error.Message, "duplicate aliases 'id' and 'itemid'");
        StringAssert.Contains(error.Message, "Keep the original Hero Lab Online export");
    }

    [DataTestMethod]
    [DataRow("\"minimum\":1,", "", "partial limits")]
    [DataRow("\"naturalMaximum\":6,", "", "partial limits")]
    [DataRow("\"augmentedMaximum\":10,", "", "partial limits")]
    [DataRow("\"minimum\":1", "\"minimum\":null", "minimum")]
    [DataRow("\"naturalMaximum\":6", "\"naturalMaximum\":{}", "naturalMaximum")]
    [DataRow("\"augmentedMaximum\":10", "\"augmentedMaximum\":1.5", "augmentedMaximum")]
    [DataRow("\"minimum\":1", "\"minimum\":-1", "inconsistent limits")]
    [DataRow("\"minimum\":1", "\"minimum\":3", "inconsistent limits")]
    [DataRow("\"baseValue\":2", "\"baseValue\":7", "inconsistent limits")]
    [DataRow("\"totalValue\":4", "\"totalValue\":11", "inconsistent limits")]
    [DataRow("\"augmentedMaximum\":10", "\"augmentedMaximum\":5", "inconsistent limits")]
    [DataRow("\"role\":\"Fixer\"", "\"role\":\"Fixer\",\"type\":\"Enemy\"", "classification")]
    [DataRow("\"role\":\"Fixer\"", "\"type\":\"Enemy\"", "classification")]
    [DataRow("\"role\":\"Fixer\"", "\"role\":\"Enemy\",\"type\":\"Contact\"", "classification")]
    [DataRow("\"role\":\"Fixer\"", "\"role\":\"Fixer\",\"type\":\"Fixer\"", "classification")]
    [DataRow("\"role\":\"Fixer\"", "\"role\":\"Fixer\",\"type\":null", "classification")]
    [DataRow("\"role\":\"Fixer\"", "\"role\":\"Fixer\",\"type\":[]", "type")]
    public void Online_invalid_limits_and_contact_classifications_are_refused(string before, string after, string diagnostic)
    {
        string json = PopulatedOnlineJson.Replace(before, after, StringComparison.Ordinal);
        var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
            HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "unsupported.json"));
        StringAssert.Contains(error.Message, diagnostic);
        StringAssert.Contains(error.Message, "Keep the original Hero Lab Online export");
    }

    [DataTestMethod]
    [DataRow("\"role\":\"Fixer\",\"type\":\"Contact\"", "Fixer")]
    [DataRow("\"type\":\"contact\"", "")]
    public void Online_explicit_contact_classification_preserves_the_role(string fields, string expectedRole)
    {
        string json = PopulatedOnlineJson.Replace("\"role\":\"Fixer\"", fields, StringComparison.Ordinal);
        XElement root = XElement.Parse(HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "contact.json"));
        XElement contact = root.Element("contacts")!.Element("contact")!;
        Assert.AreEqual(expectedRole, contact.Element("role")!.Value);
        Assert.AreEqual("Contact", contact.Element("type")!.Value);
    }

    [TestMethod]
    public void Detect_ruleset_from_online_json_accepts_snake_case_metadata_aliases()
    {
        const string json = """
{
  "metadata": {
    "game_code": "SR6",
    "game_name": "Shadowrun Sixth World"
  }
}
""";

        string? rulesetId = HeroLabShadowrunImporter.DetectRulesetFromOnlineJson(json);

        Assert.AreEqual(RulesetDefaults.Sr6, rulesetId);
    }

    [TestMethod]
    public void Import_online_json_accepts_case_and_separator_drift_for_actor_and_game_values_keys()
    {
        const string json = """
{
  "Metadata": {
    "game_code": "SR6",
    "game_name": "Shadowrun Sixth World",
    "hlo_version": "6.2.0",
    "export_version": "2026.04"
  },
  "Actors": {
    "actor_1": {
      "Name": "Case Runner",
      "Player": "Alice",
      "Game_Values": {
        "Alias": "Ghost",
        "Metatype": "Human",
        "build_method": "Priority",
        "karma": "11",
        "nuyen": "2500",
        "essence": "5.7",
        "walk": "10",
        "run": "15",
        "sprint": "20",
        "adept": true,
        "magician": false
      },
      "Items": {
        "as_body": {
          "name": "Body",
          "compset": "ability",
          "base_value": 2,
          "total_value": 4
        }
      }
    }
  }
}
""";

        HeroLabImportSnapshot snapshot = HeroLabShadowrunImporter.ImportOnlineJson(json, "alias-drift.json");

        Assert.AreEqual(RulesetDefaults.Sr6, snapshot.RulesetId);
        Assert.AreEqual("Case Runner", snapshot.Profile.Name);
        Assert.AreEqual("Ghost", snapshot.Profile.Alias);
        Assert.AreEqual("Priority", snapshot.Profile.BuildMethod);
        Assert.AreEqual(11m, snapshot.Progress.Karma);
        Assert.AreEqual(2500m, snapshot.Progress.Nuyen);
        Assert.AreEqual(5.7m, snapshot.Progress.TotalEssence);
        Assert.AreEqual("Shadowrun Sixth World", snapshot.Rules.GameplayOption);
        Assert.AreEqual(1, snapshot.Attributes.Count);
        Assert.AreEqual("BOD", snapshot.Attributes.Attributes[0].Name);
        Assert.AreEqual(4, snapshot.Attributes.Attributes[0].TotalValue);
        string xml = HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "alias-drift.json");
        XElement attribute = XElement.Parse(xml).Element("attributes")!.Element("attribute")!;
        Assert.AreEqual("4", attribute.Element("totalvalue")!.Value);
        Assert.IsNull(attribute.Element("metatypemin"));
        Assert.IsNull(attribute.Element("metatypemax"));
        Assert.IsNull(attribute.Element("metatypeaugmax"));
        Assert.AreEqual(4, new CharacterSectionService().ParseAttributes(xml).Attributes.Single().TotalValue);
    }

    [TestMethod]
    public void Import_online_json_accepts_actor_arrays_and_nested_items()
    {
        const string json = """
{
  "metadata": {
    "gameCode": "SR6",
    "gameName": "Shadowrun Sixth World"
  },
  "actors": [
    {
      "isLead": true,
      "name": "Array Runner",
      "player": "Bob",
      "gameValues": {
        "alias": "Array Ghost",
        "buildMethod": "Karma",
        "karma": 9,
        "nuyen": 1200,
        "essence": 5.3
      },
      "items": [
        {
          "id": "as_body",
          "name": "Body",
          "compset": "ability",
          "baseValue": 3,
          "totalValue": 5
        },
        {
          "id": "wp_katana",
          "name": "Katana",
          "compset": "weapon",
          "items": [
            {
              "id": "ar_linedcoat",
              "name": "Lined Coat",
              "compset": "armor"
            }
          ]
        }
      ]
    }
  ]
}
""";

        HeroLabImportSnapshot snapshot = HeroLabShadowrunImporter.ImportOnlineJson(json, "array-shape.json");

        Assert.AreEqual(RulesetDefaults.Sr6, snapshot.RulesetId);
        Assert.AreEqual("Array Runner", snapshot.Profile.Name);
        Assert.AreEqual("Array Ghost", snapshot.Profile.Alias);
        Assert.AreEqual("Karma", snapshot.Profile.BuildMethod);
        Assert.AreEqual(9m, snapshot.Progress.Karma);
        Assert.AreEqual(1200m, snapshot.Progress.Nuyen);
        Assert.AreEqual(5.3m, snapshot.Progress.TotalEssence);
        Assert.AreEqual(1, snapshot.Weapons.Count);
        Assert.AreEqual(1, snapshot.Armors.Count);
        Assert.AreEqual(5, snapshot.Attributes.Attributes[0].TotalValue);
    }

    [TestMethod]
    public void Import_online_json_projects_root_level_metadata_aliases()
    {
        const string json = """
{
  "gameCode": "SR6",
  "gameName": "Shadowrun Sixth World",
  "hloVersion": "6.3.1",
  "exportVersion": "2026.05",
  "actors": {
    "actor_1": {
      "name": "Root Metadata Runner",
      "player": "Delta",
      "gameValues": {
        "alias": "Root Ghost",
        "buildMethod": "Priority"
      },
      "items": {}
    }
  }
}
""";

        HeroLabImportSnapshot snapshot = HeroLabShadowrunImporter.ImportOnlineJson(json, "root-level-metadata.json");

        Assert.AreEqual("Shadowrun Sixth World", snapshot.Rules.GameplayOption);
        Assert.AreEqual("6.3.1", snapshot.Profile.AppVersion);
        Assert.AreEqual("2026.05", snapshot.Profile.CreatedVersion);
        Assert.AreEqual("Root Ghost", snapshot.Profile.Alias);
    }

    [TestMethod]
    public void Import_online_json_projects_nested_game_metadata_aliases()
    {
        const string json = """
{
  "game": {
    "code": "SR6",
    "name": "Shadowrun Sixth World",
    "hloVersion": "6.4.0",
    "exportVersion": "2026.06"
  },
  "actors": {
    "actor_1": {
      "name": "Nested Metadata Runner",
      "player": "Echo",
      "gameValues": {
        "alias": "Nested Ghost",
        "buildMethod": "Karma"
      },
      "items": {}
    }
  }
}
""";

        HeroLabImportSnapshot snapshot = HeroLabShadowrunImporter.ImportOnlineJson(json, "nested-metadata.json");

        Assert.AreEqual("Shadowrun Sixth World", snapshot.Rules.GameplayOption);
        Assert.AreEqual("6.4.0", snapshot.Profile.AppVersion);
        Assert.AreEqual("2026.06", snapshot.Profile.CreatedVersion);
        Assert.AreEqual("Nested Ghost", snapshot.Profile.Alias);
    }

    [TestMethod]
    public void Import_online_json_rejects_payloads_without_actors_collection()
    {
        const string json = """
{
  "metadata": {
    "gameCode": "SR6",
    "gameName": "Shadowrun Sixth World"
  }
}
""";

        try
        {
            HeroLabShadowrunImporter.ImportOnlineJson(json, "missing-actors.json");
            Assert.Fail("Expected import without actors collection to throw.");
        }
        catch (System.InvalidOperationException exception)
        {
            StringAssert.Contains(exception.Message, "must keep a Hero Lab Online actors collection");
        }
    }

    [TestMethod]
    public void Convert_online_json_to_native_xml_projects_expected_core_fields()
    {
        const string json = """
{
  "metadata": {
    "gameCode": "SR6",
    "gameName": "Shadowrun Sixth World",
    "hloVersion": "6.5.0",
    "exportVersion": "2026.07"
  },
  "actors": {
    "actor_1": {
      "name": "Xml Runner",
      "player": "Foxtrot",
      "gameValues": {
        "alias": "Xml Ghost",
        "metatype": "Human",
        "buildMethod": "Priority",
        "karma": "12",
        "nuyen": "3400",
        "walk": "10",
        "run": "15",
        "sprint": "20",
        "adept": true,
        "tradition": "Hermetic"
      },
      "items": {}
    }
  }
}
""";

        string xml = HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "native-xml.json");

        StringAssert.Contains(xml, "<name>Xml Runner</name>");
        StringAssert.Contains(xml, "<alias>Xml Ghost</alias>");
        StringAssert.Contains(xml, "<buildmethod>Priority</buildmethod>");
        StringAssert.Contains(xml, "<createdversion>2026.07</createdversion>");
        StringAssert.Contains(xml, "<appversion>6.5.0</appversion>");
        StringAssert.Contains(xml, "<karma>12</karma>");
        StringAssert.Contains(xml, "<nuyen>3400</nuyen>");
        StringAssert.Contains(xml, "<adept>True</adept>");
        StringAssert.Contains(xml, "<tradition>Hermetic</tradition>");
    }

    [DataTestMethod]
    [DataRow("de-AT", "3400.50", "3400.50")]
    [DataRow("en-US", "3400.50", "3400.50")]
    [DataRow("de-AT", "\"3400.50\"", "3400.50")]
    [DataRow("en-US", "\"3400.50\"", "3400.50")]
    [DataRow("de-AT", "3400.50125", "3400.50125")]
    [DataRow("de-AT", "\"3.40050e3\"", "3400.50")]
    public void Online_decimal_values_use_invariant_text_without_rounding(string culture, string token, string expected)
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            string json = NumericOnlineJson(token);
            HeroLabImportSnapshot snapshot = HeroLabShadowrunImporter.ImportOnlineJson(json, "decimal.json");
            Assert.AreEqual(decimal.Parse(expected, CultureInfo.InvariantCulture), snapshot.Progress.Nuyen);
            Assert.AreEqual(5.70125m, snapshot.Progress.TotalEssence);
            XElement root = XElement.Parse(HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "decimal.json"));
            Assert.AreEqual(expected, root.Element("nuyen")!.Value);
            Assert.AreEqual("12", root.Element("karma")!.Value);
            Assert.AreEqual("5.70125", root.Element("totaless")!.Value);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [DataTestMethod]
    [DataRow("\"not-a-number\"")]
    [DataRow("\"3400,50\"")]
    [DataRow("\"3,400.50\"")]
    [DataRow("\"\"")]
    [DataRow("null")]
    [DataRow("true")]
    [DataRow("{}")]
    [DataRow("1e100")]
    [DataRow("1e-100")]
    [DataRow("\"3400.50000000000000000000000001\"")]
    [DataRow("3400.50000000000000000000000001")]
    public void Online_present_invalid_decimal_is_refused_in_both_cultures(string token)
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            foreach (string culture in new[] { "de-AT", "en-US" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() =>
                    HeroLabShadowrunImporter.ImportOnlineJson(NumericOnlineJson(token), "malformed.json"));
                StringAssert.Contains(error.Message, "nuyen");
                StringAssert.Contains(error.Message, "invariant decimal");
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [DataTestMethod]
    [DataRow("12.5")]
    [DataRow("\"12.5\"")]
    [DataRow("2147483648")]
    public void Online_unsupported_karma_is_refused_explicitly(string token)
    {
        string json = NumericOnlineJson("3400.50").Replace("\"karma\":12.0", "\"karma\":" + token, StringComparison.Ordinal);
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() =>
            HeroLabShadowrunImporter.ImportOnlineJson(json, "karma.json"));
        StringAssert.Contains(error.Message, "karma");
        StringAssert.Contains(error.Message, "whole number");
    }

    [DataTestMethod]
    [DataRow("\"bad\"")]
    [DataRow("\"1,5\"")]
    [DataRow("null")]
    [DataRow("1.5")]
    [DataRow("2147483648")]
    public void Online_present_invalid_integer_is_refused_explicitly(string token)
    {
        string json = NumericOnlineJson("3400.50").Replace("\"karma\":12.0", "\"karma\":12.0,\"initiateGrade\":" + token, StringComparison.Ordinal);
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() =>
            HeroLabShadowrunImporter.ImportOnlineJson(json, "integer.json"));
        StringAssert.Contains(error.Message, "initiateGrade");
    }

    [DataTestMethod]
    [DataRow("1", 1)]
    [DataRow("\"1.0\"", 1)]
    [DataRow("\"N\"", 1)]
    public void Online_supported_integer_representations_remain_supported(string token, int expected)
    {
        string json = NumericOnlineJson("3400.50").Replace("\"karma\":12.0", "\"karma\":12.0,\"initiateGrade\":" + token, StringComparison.Ordinal);
        Assert.AreEqual(expected, HeroLabShadowrunImporter.ImportOnlineJson(json, "integer.json").Progress.InitiateGrade);
    }

    [TestMethod]
    public void Online_sr6_conversion_does_not_accept_sr5_metadata()
    {
        string json = NumericOnlineJson("3400.50")
            .Replace("SR6", "SR5", StringComparison.Ordinal)
            .Replace("Shadowrun Sixth World", "Shadowrun 5", StringComparison.Ordinal);
        Assert.AreEqual(RulesetDefaults.Sr5, HeroLabShadowrunImporter.DetectRulesetFromOnlineJson(json));
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "sr5.json"));
    }

    private static string NumericOnlineJson(string nuyenToken) => $$"""
        {"metadata":{"gameCode":"SR6","gameName":"Shadowrun Sixth World",
          "hloVersion":"6.5.0","exportVersion":"2026.07"},
         "actors":{"actor_1":{"name":"Decimal Runner","gameValues":{
          "metatype":"Human","buildMethod":"Priority","karma":12.0,
          "nuyen":{{nuyenToken}},"essence":"5.70125"},"items":{} } } }
        """;
}
