#nullable enable annotations

using System;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public class Sr6SpellDefenseProjectionTests
{
    [TestMethod]
    public void Printable_sheet_renders_only_supported_sr6_spell_baselines_with_their_qualifications()
    {
        XElement character = Runner();
        string before = character.ToString();
        CharacterSpellDefenseSection projection = ReadCodec(before);
        XElement printed = PrintSpellDefense(character);

        CollectionAssert.AreEqual(projection.Metrics.Select(metric => metric.Label).ToArray(),
            printed.Descendants("tbody").Elements("tr").Select(row => row.Element("th")!.Value).ToArray());
        CollectionAssert.AreEqual(new[] { "7", "9", "3" },
            printed.Descendants("dt").Where(field => field.Value == "Baseline dice pool")
                .Select(field => ((XElement)field.NextNode!).Value).ToArray());
        foreach (CharacterSpellDefenseMetricSummary metric in projection.Metrics)
        {
            XElement row = printed.Descendants("tr").Single(item => item.Element("th")!.Value == metric.Label);
            StringAssert.Contains(metric.Label, "(baseline)");
            StringAssert.Contains(row.Value, metric.Formula);
            StringAssert.Contains(row.Value, "counterspelling and situational effects not evaluated");
        }
        Assert.IsFalse(printed.Descendants("dt").Any(field => field.Value is "Counterspelling" or "Total"));
        Assert.AreEqual(before, character.ToString());
    }

    [TestMethod]
    public void Real_codec_projects_sr6_effective_combat_pools_without_armor_or_legacy_bonuses()
    {
        XElement character = Runner();
        // Natural ratings differ from the effective REA 4, INT 2, WIL 5, BOD 3.
        // Equipped armor and every legacy saved pool must have no influence.
        CharacterSpellDefenseSection section = ReadCodec(character.ToString());

        AssertBaseline(section, 7, 9, 3);
        StringAssert.Contains(Metric(section, "direct-defense").Formula, "no subsequent soak");
        StringAssert.Contains(Metric(section, "indirect-dodge").Formula, "Reaction + Willpower");
        StringAssert.Contains(Metric(section, "indirect-soak").Formula, "Body only");
        Assert.IsFalse(section.Metrics.Any(row => row.Id.StartsWith("direct-soak", StringComparison.Ordinal)));
        Assert.IsFalse(section.Metrics.Any(row => row.Id.StartsWith("illusion", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void Service_and_both_xml_adapters_use_the_same_sr6_projection()
    {
        string xml = Runner().ToString();
        var service = new CharacterSectionService();
        var document = new CharacterDocument(xml) { ProjectionRulesetId = RulesetDefaults.Sr6 };

        AssertBaseline(service.ParseSpellDefense(xml), 7, 9, 3);
        AssertBaseline(service.ParseSpellDefense(document), 7, 9, 3);
        AssertBaseline(new XmlCharacterOverviewQueries(service).ParseSpellDefense(document), 7, 9, 3);
        AssertBaseline((CharacterSpellDefenseSection)new XmlCharacterSectionQueries(service)
            .ParseSection("spelldefense", document), 7, 9, 3);
    }

    [TestMethod]
    public void Materialized_draft_and_finalized_projection_use_the_same_effective_attributes()
    {
        XElement character = Runner();
        character.Element("created")!.Value = "false";
        XElement projection = character.Element("sr6creation")!;
        projection.Name = "sr6creationprojection";
        projection.SetAttributeValue("stage", "materialized-draft");

        AssertBaseline(ReadCodec(character.ToString()), 7, 9, 3);
    }

    [DataTestMethod]
    [DataRow("missing")]
    [DataRow("malformed")]
    [DataRow("negative")]
    [DataRow("zero")]
    [DataRow("overflow")]
    [DataRow("inconsistent")]
    [DataRow("nested")]
    [DataRow("duplicate-field")]
    [DataRow("duplicate-row")]
    [DataRow("namespaced-row")]
    public void Unavailable_willpower_omits_only_dependent_pools(string fault)
    {
        XElement character = Runner();
        XElement row = Passive(character, "Willpower");
        XElement effective = row.Element("effective")!;
        switch (fault)
        {
            case "missing": effective.Remove(); break;
            case "malformed": effective.Value = "five"; break;
            case "negative": effective.Value = "-1"; break;
            case "zero": effective.Value = "0"; break;
            case "overflow": effective.Value = "2147483648"; break;
            case "inconsistent": effective.Value = "6"; break;
            case "nested": effective.ReplaceNodes(new XElement("value", 5)); break;
            case "duplicate-field": row.Add(new XElement(effective)); break;
            case "duplicate-row": row.Parent!.Add(new XElement(row)); break;
            case "namespaced-row": row.Name = XName.Get("attribute", "urn:untrusted"); break;
            default: Assert.Fail("Unknown fixture fault."); break;
        }

        CharacterSpellDefenseSection section = ReadCodec(character.ToString());

        Assert.AreEqual(1, section.Count);
        Assert.AreEqual("indirect-soak", section.Metrics.Single().Id);
        Assert.AreEqual(3, section.Metrics.Single().TotalValue);
        XElement printed = PrintSpellDefense(character);
        Assert.AreEqual("Indirect Combat Spell Soak (baseline)",
            printed.Descendants("th").Single(field => (string?)field.Attribute("scope") == "row").Value);
        Assert.AreEqual("3", printed.Descendants("dt").Single(field => field.Value == "Baseline dice pool")
            .NextNode is XElement value ? value.Value : null);
    }

    [TestMethod]
    public void Missing_body_does_not_invent_zero_or_use_natural_body_and_armor()
    {
        XElement character = Runner();
        Passive(character, "Body").Remove();

        CharacterSpellDefenseSection section = ReadCodec(character.ToString());

        Assert.AreEqual(2, section.Count);
        Assert.AreEqual(7, Metric(section, "direct-defense").TotalValue);
        Assert.AreEqual(9, Metric(section, "indirect-dodge").TotalValue);
        Assert.IsFalse(section.Metrics.Any(row => row.Id == "indirect-soak"));
    }

    [DataTestMethod]
    [DataRow("missing")]
    [DataRow("duplicate")]
    [DataRow("wrong-stage")]
    [DataRow("wrong-lifecycle")]
    [DataRow("missing-attributes")]
    public void Unavailable_projection_does_not_fall_back_to_sr5_or_natural_values(string fault)
    {
        XElement character = Runner();
        XElement projection = character.Element("sr6creation")!;
        switch (fault)
        {
            case "missing": projection.Remove(); break;
            case "duplicate": character.Add(new XElement(projection)); break;
            case "wrong-stage": projection.SetAttributeValue("stage", "draft"); break;
            case "wrong-lifecycle": character.Element("created")!.Value = "false"; break;
            case "missing-attributes": projection.Element("passiveattributes")!.Remove(); break;
            default: Assert.Fail("Unknown fixture fault."); break;
        }

        CharacterSpellDefenseSection section = ReadCodec(character.ToString());

        Assert.AreEqual(0, section.Count);
        Assert.AreEqual(0, section.Metrics.Count);
        Assert.AreEqual(0, section.CurrentCounterspellingDice);
        XElement printed = PrintSpellDefense(character);
        Assert.IsFalse(printed.Descendants("tr").Any());
        Assert.AreEqual("Unavailable in this character's current projection.", printed.Element("p")!.Value);
    }

    [TestMethod]
    public void Baseline_pools_are_not_clamped_to_an_invented_limit_and_overflow_is_unavailable()
    {
        XElement character = Runner();
        SetEffective(character, "Willpower", 12);
        AssertBaseline(ReadCodec(character.ToString()), 14, 16, 3);

        SetEffective(character, "Willpower", int.MaxValue);
        CharacterSpellDefenseSection section = ReadCodec(character.ToString());
        Assert.AreEqual(1, section.Count);
        Assert.AreEqual("indirect-soak", section.Metrics.Single().Id);
    }

    [DataTestMethod]
    [DataRow("")]
    [DataRow("<character>")]
    [DataRow("<runner />")]
    [DataRow("<!DOCTYPE character [<!ENTITY x '6'>]><character><edition>&x;</edition></character>")]
    public void Codec_rejects_invalid_native_xml(string xml)
        => Assert.ThrowsExactly<XmlException>(() => ReadCodec(xml));

    [DataTestMethod]
    [DataRow("sr5", 1, "sr6/chum6-xml")]
    [DataRow("sr6", 2, "sr6/chum6-xml")]
    [DataRow("sr6", 1, "sr5/chum5-xml")]
    public void Codec_retains_envelope_authority_checks(string ruleset, int schema, string kind)
        => Assert.ThrowsExactly<XmlException>(() => Codec().ParseSection("spelldefense",
            new WorkspacePayloadEnvelope(ruleset, schema, kind, Runner().ToString())));

    [TestMethod]
    public void Typed_service_and_adapter_reject_conflicting_projection_authority()
    {
        var service = new CharacterSectionService();
        var document = new CharacterDocument(Runner().ToString()) { ProjectionRulesetId = RulesetDefaults.Sr5 };
        Assert.ThrowsExactly<XmlException>(() => service.ParseSpellDefense(document));
        Assert.ThrowsExactly<XmlException>(() => new XmlCharacterOverviewQueries(service).ParseSpellDefense(document));
        Assert.ThrowsExactly<XmlException>(() => new XmlCharacterSectionQueries(service).ParseSection("spelldefense", document));

        XElement character = Runner();
        character.Element("edition")!.Value = "5";
        Assert.ThrowsExactly<XmlException>(() => ReadCodec(character.ToString()));
        character.Add(new XElement("gameedition", "SR6"));
        Assert.ThrowsExactly<XmlException>(() => service.ParseSpellDefense(character.ToString()));
    }

    [TestMethod]
    public void Explicit_sr6_authority_with_missing_edition_never_falls_through_to_sr5_metrics()
    {
        XElement character = Runner();
        character.Element("edition")!.Remove();
        var document = new CharacterDocument(character.ToString()) { ProjectionRulesetId = RulesetDefaults.Sr6 };

        Assert.AreEqual(0, ReadCodec(character.ToString()).Count);
        Assert.AreEqual(0, new XmlCharacterOverviewQueries(new CharacterSectionService()).ParseSpellDefense(document).Count);
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Sr5_and_historical_unbound_reads_keep_all_seventeen_metrics(bool explicitEdition)
    {
        XElement character = Runner();
        character.Element("sr6creation")!.Remove();
        if (explicitEdition)
            character.Element("edition")!.Value = "5";
        else
            character.Element("edition")!.Remove();
        character.Element("indirectdefenseresist")!.Remove();
        character.Element("indirectsoakresist")!.Remove();
        // SR5 fallback uses natural REA 3 + INT 1, BOD 2 + armor 6, plus 3 counterspelling.
        var document = new CharacterDocument(character.ToString())
        {
            ProjectionRulesetId = explicitEdition ? RulesetDefaults.Sr5 : null
        };
        var service = new CharacterSectionService();
        CharacterSpellDefenseSection[] sections =
        [
            service.ParseSpellDefense(document.Content),
            service.ParseSpellDefense(document),
            new XmlCharacterOverviewQueries(service).ParseSpellDefense(document),
            (CharacterSpellDefenseSection)new XmlCharacterSectionQueries(service).ParseSection("spelldefense", document)
        ];
        foreach (CharacterSpellDefenseSection section in sections)
        {
            Assert.AreEqual(17, section.Count);
            Assert.AreEqual(17, section.Metrics.Count);
            Assert.AreEqual(3, section.CurrentCounterspellingDice);
            Assert.AreEqual(4, Metric(section, "indirect-dodge").BaseValue);
            Assert.AreEqual(7, Metric(section, "indirect-dodge").TotalValue);
            Assert.AreEqual(8, Metric(section, "indirect-soak").BaseValue);
            Assert.AreEqual(11, Metric(section, "indirect-soak").TotalValue);
            Assert.AreEqual(90, Metric(section, "direct-soak-mana").BaseValue);
            Assert.AreEqual(93, Metric(section, "direct-soak-mana").TotalValue);
            Assert.AreEqual("Willpower", Metric(section, "direct-soak-mana").Formula);
        }
    }

    private static Sr6WorkspaceCodec Codec() => new(
        new XmlCharacterFileQueries(new CharacterFileService()),
        new XmlCharacterSectionQueries(new CharacterSectionService()),
        new XmlCharacterMetadataCommands(new CharacterFileService()));

    private static CharacterSpellDefenseSection ReadCodec(string xml)
        => (CharacterSpellDefenseSection)Codec().ParseSection(" SPELLDEFENSE ",
            new WorkspacePayloadEnvelope(RulesetDefaults.Sr6, Sr6WorkspaceCodec.SchemaVersion,
                Sr6WorkspaceCodec.Sr6PayloadKind, xml));

    private static XElement PrintSpellDefense(XElement character)
    {
        Sr6WorkspaceCodec codec = Codec();
        var envelope = new WorkspacePayloadEnvelope(RulesetDefaults.Sr6, Sr6WorkspaceCodec.SchemaVersion,
            Sr6WorkspaceCodec.Sr6PayloadKind, character.ToString());
        XDocument sheet = XDocument.Parse(CharacterSheetHtmlFormatter.Format(codec, envelope,
            codec.BuildExportBundle(envelope), "SR6 spell defenses"));
        return sheet.Descendants("section").Single(section => section.Element("h2")?.Value == "Spell defense");
    }

    private static CharacterSpellDefenseMetricSummary Metric(CharacterSpellDefenseSection section, string id)
        => section.Metrics.Single(row => row.Id == id);

    private static void AssertBaseline(CharacterSpellDefenseSection section, int direct, int indirect, int soak)
    {
        Assert.AreEqual(3, section.Count);
        Assert.AreEqual(3, section.Metrics.Count);
        Assert.AreEqual(0, section.CurrentCounterspellingDice);
        Assert.AreEqual(direct, Metric(section, "direct-defense").BaseValue);
        Assert.AreEqual(indirect, Metric(section, "indirect-dodge").BaseValue);
        Assert.AreEqual(soak, Metric(section, "indirect-soak").BaseValue);
        foreach (CharacterSpellDefenseMetricSummary metric in section.Metrics)
        {
            Assert.AreEqual(metric.BaseValue, metric.TotalValue);
            Assert.AreEqual(0, metric.CounterspellingDice);
            StringAssert.Contains(metric.Formula, "counterspelling and situational effects not evaluated");
        }
    }

    private static XElement Passive(XElement character, string id)
        => character.Element("sr6creation")!.Element("passiveattributes")!.Elements("attribute")
            .Single(row => (string?)row.Attribute("id") == id);

    private static void SetEffective(XElement character, string id, int value)
    {
        XElement row = Passive(character, id);
        row.Element("natural")!.Value = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        row.Element("bonus")!.Value = "0";
        row.Element("effective")!.Value = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static XElement Runner() => XElement.Parse("""
        <character>
          <edition>SR6</edition><created>true</created>
          <attributes>
            <attribute><name>REA</name><totalvalue>3</totalvalue></attribute>
            <attribute><name>INT</name><totalvalue>1</totalvalue></attribute>
            <attribute><name>WIL</name><totalvalue>4</totalvalue></attribute>
            <attribute><name>BOD</name><totalvalue>2</totalvalue></attribute>
          </attributes>
          <armors><armor><name>Equipped armor</name><equipped>true</equipped><armor>6</armor></armor></armors>
          <currentcounterspellingdice>3</currentcounterspellingdice>
          <indirectdefenseresist>90</indirectdefenseresist><indirectsoakresist>90</indirectsoakresist>
          <directmanaresist>90</directmanaresist><directphysicalresist>90</directphysicalresist>
          <sr6creation stage="finalized">
            <passiveattributes>
              <attribute id="Reaction"><natural>3</natural><bonus>1</bonus><effective>4</effective></attribute>
              <attribute id="Intuition"><natural>1</natural><bonus>1</bonus><effective>2</effective></attribute>
              <attribute id="Willpower"><natural>4</natural><bonus>1</bonus><effective>5</effective></attribute>
              <attribute id="Body"><natural>2</natural><bonus>1</bonus><effective>3</effective></attribute>
            </passiveattributes>
          </sr6creation>
        </character>
        """);
}
