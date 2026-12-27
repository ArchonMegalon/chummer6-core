using System.Text.Json;
using System.Xml;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr5;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterAttributeProjectionTests
{
    [TestMethod]
    [DataRow(false, "")]
    [DataRow(true, "")]
    [DataRow(false, "<gameedition/>")]
    [DataRow(true, "<gameedition/>")]
    [DataRow(false, "<edition>shadowrun 6th edition</edition>")]
    [DataRow(true, "<edition>shadowrun 6th edition</edition>")]
    public void Sr6_codec_and_stored_queries_keep_edition_without_rewriting_payload(bool portable, string editionFields)
    {
        string xml = AttributeXml(editionFields);
        var sections = new XmlCharacterSectionQueries(new CharacterSectionService());
        IRulesetWorkspaceCodec codec = CreateCodec(RulesetDefaults.Sr6, sections);
        WorkspacePayloadEnvelope envelope = codec.WrapImport(RulesetDefaults.Sr6, new(xml, RulesetDefaults.Sr6));
        if (portable)
            envelope = JsonSerializer.Deserialize<WorkspacePayloadEnvelope>(JsonSerializer.Serialize(envelope))!;

        var observation = Observe(envelope);
        string serializedBefore = JsonSerializer.Serialize(observation.Document);
        var summary = ((CharacterAttributesSection)codec.ParseSection("attributes", envelope)).Attributes.Single();
        var detail = ((CharacterAttributeDetailsSection)codec.ParseSection("attributedetails", envelope)).Attributes.Single();
        AssertSr6(summary, detail);

        Assert.AreEqual(summary, ((CharacterAttributesSection)codec.ParseSection("attributes", observation)).Attributes.Single());
        Assert.AreEqual(detail, ((CharacterAttributeDetailsSection)codec.ParseSection("attributedetails", observation)).Attributes.Single());
        Assert.AreEqual(summary, ((CharacterAttributesSection)sections.ParseSection(" ATTRIBUTES ", observation)).Attributes.Single());
        Assert.AreEqual(detail, ((CharacterAttributeDetailsSection)sections.ParseSection(" ATTRIBUTEDETAILS ", observation)).Attributes.Single());
        Assert.AreEqual(summary, codec.BuildExportBundle(envelope).Attributes!.Attributes.Single());

        var document = new CharacterDocument(xml) { ProjectionRulesetId = observation.Document.RulesetId };
        var stats = new XmlCharacterStatsQueries(new CharacterSectionService());
        Assert.AreEqual(summary, stats.ParseAttributes(document).Attributes.Single());
        Assert.AreEqual(detail, stats.ParseAttributeDetails(document).Attributes.Single());
        Assert.AreEqual(xml, document.Content);
        Assert.AreEqual(xml, envelope.Payload);
        Assert.AreEqual(xml, observation.Document.Content);
        Assert.AreEqual(serializedBefore, JsonSerializer.Serialize(observation.Document));
    }

    [TestMethod]
    [DataRow("sr6", "<gameedition>SR5</gameedition>")]
    [DataRow("sr5", "<edition>Sr6</edition>")]
    [DataRow("sr6", "<edition>unknown</edition>")]
    [DataRow("sr5", "<gameedition>SR5</gameedition><gameedition>SR5</gameedition>")]
    [DataRow("sr6", "<edition>SR6</edition><gameedition>SR5</gameedition>")]
    public void Conflicting_or_invalid_xml_editions_cannot_project_advancement(string rulesetId, string editionFields)
    {
        string xml = AttributeXml(editionFields);
        var sections = new XmlCharacterSectionQueries(new CharacterSectionService());
        IRulesetWorkspaceCodec codec = CreateCodec(rulesetId, sections);
        WorkspacePayloadEnvelope envelope = codec.WrapImport(rulesetId, new(xml, rulesetId));
        var observation = Observe(envelope);
        var stats = new XmlCharacterStatsQueries(new CharacterSectionService());
        var document = new CharacterDocument(xml) { ProjectionRulesetId = rulesetId };

        foreach (string section in new[] { "attributes", "attributedetails" })
        {
            Assert.ThrowsExactly<XmlException>(() => codec.ParseSection(section, envelope));
            Assert.ThrowsExactly<XmlException>(() => codec.ParseSection(section, observation));
            Assert.ThrowsExactly<XmlException>(() => sections.ParseSection(section, observation));
        }

        Assert.ThrowsExactly<XmlException>(() => stats.ParseAttributes(document));
        Assert.ThrowsExactly<XmlException>(() => stats.ParseAttributeDetails(document));
        Assert.IsNull(codec.BuildExportBundle(envelope).Attributes);
        Assert.AreEqual(xml, envelope.Payload);
        Assert.AreEqual(xml, observation.Document.Content);
    }

    [TestMethod]
    [DataRow("sr6", "sr5")]
    [DataRow("sr5", "sr6")]
    [DataRow("sr6", "unsupported")]
    [DataRow("sr5", "unsupported")]
    public void Codec_and_envelope_disagreement_cannot_project_advancement(string codecRuleset, string envelopeRuleset)
    {
        IRulesetWorkspaceCodec codec = CreateCodec(codecRuleset);
        WorkspacePayloadEnvelope envelope = codec.WrapImport(codecRuleset, new(AttributeXml(), codecRuleset))
            with { RulesetId = envelopeRuleset };

        Assert.ThrowsExactly<XmlException>(() => codec.ParseSection("attributes", envelope));
        Assert.ThrowsExactly<XmlException>(() => codec.ParseSection("attributedetails", envelope));
        Assert.IsNull(codec.BuildExportBundle(envelope).Attributes);
    }

    [TestMethod]
    public void Stored_unknown_edition_cannot_fall_back_to_sr5()
    {
        var codec = CreateCodec(RulesetDefaults.Sr6);
        var envelope = codec.WrapImport(RulesetDefaults.Sr6, new(AttributeXml(), RulesetDefaults.Sr6))
            with { RulesetId = "unsupported" };
        var observation = Observe(envelope);
        var sections = new XmlCharacterSectionQueries(new CharacterSectionService());

        Assert.ThrowsExactly<XmlException>(() => sections.ParseSection("attributes", observation));
        Assert.ThrowsExactly<XmlException>(() => sections.ParseSection("attributedetails", observation));
    }

    [TestMethod]
    [DataRow(true, 100, 5, 0, false)]
    [DataRow(false, 100, 5, 1, false)]
    [DataRow(true, 29, 5, 2, true)]
    [DataRow(true, 100, 10, 0, false)]
    public void Sr5_export_reuses_live_attribute_values(bool created, int karma, int total, int allocation, bool legacyValue)
    {
        string xml = AttributeXml(baseValue: 3, total: total, allocation: allocation,
            created: created, karma: karma, legacyValue: legacyValue);
        var service = new CharacterSectionService();
        var sections = new XmlCharacterSectionQueries(service);
        IRulesetWorkspaceCodec codec = CreateCodec(RulesetDefaults.Sr5, sections);
        WorkspacePayloadEnvelope envelope = codec.WrapImport(RulesetDefaults.Sr5, new(xml, RulesetDefaults.Sr5));
        CharacterAttributesSection live = (CharacterAttributesSection)codec.ParseSection("attributes", envelope);
        CharacterAttributesSection exported = codec.BuildExportBundle(envelope).Attributes!;
        var expected = new CharacterAttributeSummary("BOD", 3, total)
        {
            KarmaValue = allocation == 0 ? total - 3 : allocation,
            MetatypeMin = 1,
            MetatypeMax = 6,
            MetatypeAugMax = 10,
            PriorityMaximum = 6,
            KarmaMaximum = 7,
            BaseUnlocked = !created,
            Created = created,
            AvailableKarma = karma,
            UpgradeKarmaCost = total == 10 ? -1 : 30,
            CanCareerUpgrade = created && total < 10 && karma >= 30
        };

        Assert.AreEqual(1, live.Count);
        Assert.AreEqual(1, exported.Count);
        Assert.AreEqual(expected, live.Attributes.Single());
        Assert.AreEqual(expected, exported.Attributes.Single());
        Assert.AreEqual(expected, service.ParseAttributes(xml).Attributes.Single());
        Assert.AreEqual(expected, ((CharacterAttributesSection)sections.ParseSection("attributes", Observe(envelope))).Attributes.Single());
        Assert.AreEqual(xml, envelope.Payload);
    }

    [TestMethod]
    public void Projection_edition_is_not_serialized_or_accepted_from_serialized_character_documents()
    {
        var original = new CharacterDocument(AttributeXml());
        var contextual = original with { ProjectionRulesetId = RulesetDefaults.Sr6 };
        string json = JsonSerializer.Serialize(original);
        Assert.AreEqual(json, JsonSerializer.Serialize(contextual));
        var restored = JsonSerializer.Deserialize<CharacterDocument>(json[..^1] + ",\"ProjectionRulesetId\":\"sr6\"}");
        Assert.IsNotNull(restored);
        Assert.IsNull(restored.ProjectionRulesetId);
        Assert.AreEqual(original, restored);
    }

    private static void AssertSr6(CharacterAttributeSummary summary, CharacterAttributeDetailSummary detail)
    {
        Assert.AreEqual(8, summary.TotalValue);
        Assert.AreEqual(8, detail.TotalValue);
        Assert.AreEqual(0, summary.KarmaValue);
        Assert.AreEqual(0, detail.KarmaValue);
        Assert.AreEqual(1, summary.KarmaMaximum);
        Assert.AreEqual(1, detail.KarmaMaximum);
        Assert.AreEqual(-1, summary.UpgradeKarmaCost);
        Assert.AreEqual(-1, detail.UpgradeKarmaCost);
        Assert.IsFalse(summary.CanCareerUpgrade);
        Assert.IsFalse(detail.CanCareerUpgrade);
        Assert.IsTrue(summary.Created);
        Assert.IsTrue(detail.Created);
        Assert.AreEqual(100, summary.AvailableKarma);
        Assert.AreEqual(100, detail.AvailableKarma);
    }

    private static IRulesetWorkspaceCodec CreateCodec(string rulesetId, ICharacterSectionQueries? sections = null)
    {
        var files = new CharacterFileService();
        var fileQueries = new XmlCharacterFileQueries(files);
        var metadata = new XmlCharacterMetadataCommands(files);
        sections ??= new XmlCharacterSectionQueries(new CharacterSectionService());
        return rulesetId == RulesetDefaults.Sr6
            ? new Sr6WorkspaceCodec(fileQueries, sections, metadata)
            : new Sr5WorkspaceCodec(fileQueries, sections, metadata);
    }

    private static WorkspaceStoredDocument Observe(WorkspacePayloadEnvelope envelope)
        => new(new CharacterWorkspaceId("attribute-projection"), new WorkspaceDocument(envelope),
            ContentRevision: 1, SavedRevision: 1, LastUpdatedUtc: DateTimeOffset.UnixEpoch);

    private static string AttributeXml(string editionFields = "", int baseValue = 5, int total = 8,
        int allocation = 0, bool created = true, int karma = 100, bool legacyValue = false)
    {
        string totalElement = legacyValue ? "value" : "totalvalue";
        return $"<character>{editionFields}<created>{created}</created><karma>{karma}</karma>"
            + $"<attributes><attribute><name>BOD</name><base>{baseValue}</base><karma>{allocation}</karma>"
            + $"<{totalElement}>{total}</{totalElement}><metatypemin>1</metatypemin><metatypemax>6</metatypemax>"
            + "<metatypeaugmax>10</metatypeaugmax></attribute></attributes></character>";
    }
}
