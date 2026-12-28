#nullable enable annotations

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Chummer.Application.BuildLab;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Api;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Infrastructure.Workspaces;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public partial class Sr6WorkspaceCodecTests
{
    private const string CanonicalXml = """
        <character>
          <name>Codec Runner</name>
          <alias>Switchback</alias>
          <metatype>Human</metatype>
          <buildmethod>Priority</buildmethod>
          <createdversion>1.0</createdversion>
          <appversion>6.1</appversion>
          <karma>11</karma>
          <nuyen>2750</nuyen>
          <created>true</created>
        </character>
        """;

    [TestMethod]
    public void Wrap_import_strips_utf8_bom_for_native_xml()
    {
        Sr6WorkspaceCodec codec = CreateCodec();

        WorkspacePayloadEnvelope envelope = codec.WrapImport(
            RulesetDefaults.Sr6,
            new WorkspaceImportDocument("\uFEFF<character><name>Ghost</name></character>", RulesetDefaults.Sr6));

        Assert.AreEqual("<character><name>Ghost</name></character>", envelope.Payload);
        Assert.AreEqual(Sr6WorkspaceCodec.SchemaVersion, envelope.SchemaVersion);
        Assert.AreEqual(Sr6WorkspaceCodec.Sr6PayloadKind, envelope.PayloadKind);
    }

    [TestMethod]
    public void Parse_section_returns_fallback_dictionary_for_unknown_section()
    {
        Sr6WorkspaceCodec codec = CreateCodec();
        WorkspacePayloadEnvelope envelope = new(RulesetDefaults.Sr6, 1, Sr6WorkspaceCodec.Sr6PayloadKind, CanonicalXml);

        object section = codec.ParseSection("mystery-section", envelope);

        Dictionary<string, object?>? fallback = section as Dictionary<string, object?>;
        Assert.IsNotNull(fallback);
        Assert.AreEqual("mystery-section", fallback["sectionId"]);
        Assert.AreEqual(RulesetDefaults.Sr6, fallback["rulesetId"]);
    }

    [TestMethod]
    public void Parse_section_build_lab_projects_sr6_ruleset_context()
    {
        Sr6WorkspaceCodec codec = CreateCodec();
        WorkspacePayloadEnvelope envelope = new(RulesetDefaults.Sr6, 1, Sr6WorkspaceCodec.Sr6PayloadKind, CanonicalXml);

        BuildLabConceptIntakeProjection? projection = codec.ParseSection("build-lab", envelope) as BuildLabConceptIntakeProjection;

        Assert.IsNotNull(projection);
        Assert.AreEqual(RulesetDefaults.Sr6, projection.RulesetId);
        Assert.AreEqual("workflow.build-lab", projection.WorkflowId);
        Assert.AreEqual("Priority", projection.BuildMethod);
        StringAssert.Contains(projection.Title, "Codec Runner");
        Assert.AreEqual("Switchback", projection.IntakeFields[0].Value);
        Assert.IsTrue(projection.CanContinue);
    }

    [TestMethod]
    public void Validate_returns_invalid_xml_issue_for_malformed_payload()
    {
        Sr6WorkspaceCodec codec = CreateCodec();
        WorkspacePayloadEnvelope envelope = new(RulesetDefaults.Sr6, 1, Sr6WorkspaceCodec.Sr6PayloadKind, "<character>");

        CharacterValidationResult result = codec.Validate(envelope);

        Assert.IsFalse(result.IsValid);
        Assert.HasCount(1, result.Issues);
        Assert.AreEqual("InvalidXml", result.Issues[0].Code);
        Assert.AreEqual("/", result.Issues[0].Path);
    }

    [TestMethod]
    public void Update_metadata_repairs_missing_contract_fields_and_creates_elements()
    {
        Sr6WorkspaceCodec codec = CreateCodec();
        WorkspacePayloadEnvelope envelope = new(
            RulesetDefaults.Sr6,
            SchemaVersion: 0,
            PayloadKind: string.Empty,
            Payload: "<character><alias>Existing Alias</alias></character>");

        WorkspacePayloadEnvelope updated = codec.UpdateMetadata(
            envelope,
            new UpdateWorkspaceMetadata("  Updated Name  ", null, "  Notes Here  ")
            {
                GameNotes = "  Game Notes  ",
                GroupNotes = "  Group Notes  "
            });

        Assert.AreEqual(Sr6WorkspaceCodec.SchemaVersion, updated.SchemaVersion);
        Assert.AreEqual(Sr6WorkspaceCodec.Sr6PayloadKind, updated.PayloadKind);
        StringAssert.Contains(updated.Payload, "<name>Updated Name</name>");
        StringAssert.Contains(updated.Payload, "<alias></alias>");
        StringAssert.Contains(updated.Payload, "<notes>Notes Here</notes>");
        StringAssert.Contains(updated.Payload, "<gamenotes>Game Notes</gamenotes>");
        StringAssert.Contains(updated.Payload, "<groupnotes>Group Notes</groupnotes>");
    }

    [DataTestMethod]
    [DataRow(Sr6CharacterCreationBuildMethods.Priority)]
    [DataRow(Sr6CharacterCreationBuildMethods.SumToTen)]
    [DataRow(Sr6CharacterCreationBuildMethods.PointBuy)]
    [DataRow(Sr6CharacterCreationBuildMethods.LifePath)]
    [DataRow(Sr6CharacterCreationBuildMethods.Karma)]
    public void Pending_sr6_method_survives_rename_disk_reopen_and_download_without_a_human_default(string method)
    {
        string directory = Path.Combine(Path.GetTempPath(), "chummer-sr6-method-" + Guid.NewGuid().ToString("N"));
        try
        {
            Sr6WorkspaceCodec codec = CreateCodec();
            string xml = $"""
                <character><gameedition>SR6</gameedition><name>Pending</name>
                <alias>Runner</alias><buildmethod>{method}</buildmethod>
                <createdversion>test</createdversion><appversion>test</appversion>
                <karma>0</karma><nuyen>0</nuyen><created>False</created></character>
                """;
            WorkspacePayloadEnvelope envelope = codec.WrapImport(RulesetDefaults.Sr6,
                new WorkspaceImportDocument(xml, RulesetDefaults.Sr6));
            Assert.IsTrue(codec.Validate(envelope).IsValid);

            WorkspacePayloadEnvelope renamed = codec.UpdateMetadata(envelope,
                new UpdateWorkspaceMetadata("Renamed", "Same Runner", "Saved notes"));
            Assert.IsTrue(codec.Validate(renamed).IsValid);
            Assert.IsFalse(renamed.Payload.Contains("<metatype", StringComparison.Ordinal));

            var store = new FileWorkspaceStore(directory);
            WorkspaceStoreMutationResult created = store.CreateWorkspaceDocument(new WorkspaceDocument(
                renamed, WorkspaceDocumentFormat.NativeXml));
            Assert.IsTrue(created.Success);
            CharacterWorkspaceId id = created.Entry!.Value.Id;
            WorkspaceStoreReadResult reopened = new FileWorkspaceStore(directory).Get(id);
            Assert.IsTrue(reopened.Success);
            WorkspacePayloadEnvelope persisted = reopened.Value!.Document.PayloadEnvelope;
            Assert.AreEqual(renamed, persisted);
            Assert.IsTrue(codec.Validate(persisted).IsValid);
            Assert.AreEqual(method, codec.ParseSummary(persisted).BuildMethod);
            Assert.IsFalse(codec.ParseSummary(persisted).Created);

            WorkspaceDownloadReceipt download = codec.BuildDownload(id, persisted, WorkspaceDocumentFormat.NativeXml);
            Assert.AreEqual(RulesetDefaults.Sr6, download.RulesetId);
            StringAssert.EndsWith(download.FileName, ".chum6");
            // The metadata writer can declare UTF-16. Verify that XML readers
            // can consume the actual bytes, then compare without dropping the declaration.
            byte[] bytes = Convert.FromBase64String(download.ContentBase64);
            using var stream = new MemoryStream(bytes);
            Assert.AreEqual("character", System.Xml.Linq.XDocument.Load(stream).Root!.Name.LocalName);
            stream.Position = 0;
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
            string downloaded = reader.ReadToEnd();
            Assert.AreEqual(renamed.Payload, downloaded);
            Assert.IsTrue(codec.Validate(codec.WrapImport(RulesetDefaults.Sr6,
                new WorkspaceImportDocument(downloaded, RulesetDefaults.Sr6))).IsValid);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void Pending_sr6_rename_does_not_erase_an_invalid_explicit_empty_metatype()
    {
        Sr6WorkspaceCodec codec = CreateCodec();
        WorkspacePayloadEnvelope invalid = codec.WrapImport(RulesetDefaults.Sr6,
            new WorkspaceImportDocument("""
                <character><gameedition>SR6</gameedition><name>Pending</name><metatype />
                <buildmethod>LifePath</buildmethod><createdversion>test</createdversion>
                <appversion>test</appversion><karma>0</karma><nuyen>0</nuyen><created>False</created></character>
                """, RulesetDefaults.Sr6));
        Assert.IsFalse(codec.Validate(invalid).IsValid);
        WorkspacePayloadEnvelope renamed = codec.UpdateMetadata(invalid,
            new UpdateWorkspaceMetadata("Renamed", null, null));
        Assert.IsFalse(codec.Validate(renamed).IsValid);
        StringAssert.Contains(renamed.Payload, "<metatype");
    }

    [TestMethod]
    public void Build_download_throws_for_unsupported_format()
    {
        Sr6WorkspaceCodec codec = CreateCodec();
        WorkspacePayloadEnvelope envelope = new(RulesetDefaults.Sr6, 1, Sr6WorkspaceCodec.Sr6PayloadKind, CanonicalXml);

        InvalidOperationException ex = Assert.ThrowsExactly<InvalidOperationException>(() =>
            codec.BuildDownload(
                new CharacterWorkspaceId("ws-sr6"),
                envelope,
                (WorkspaceDocumentFormat)999));

        StringAssert.Contains(ex.Message, "not supported");
    }

    [TestMethod]
    public void Build_export_bundle_projects_summary_and_known_sections()
    {
        Sr6WorkspaceCodec codec = CreateCodec();
        WorkspacePayloadEnvelope envelope = new(RulesetDefaults.Sr6, 1, Sr6WorkspaceCodec.Sr6PayloadKind, CanonicalXml);

        DataExportBundle bundle = codec.BuildExportBundle(envelope);

        Assert.AreEqual("Codec Runner", bundle.Summary.Name);
        Assert.AreEqual("Switchback", bundle.Profile?.Alias);
        Assert.AreEqual(11m, bundle.Progress?.Karma);
        Assert.AreEqual(2750m, bundle.Progress?.Nuyen);
        Assert.IsNotNull(bundle.Inventory);
        Assert.IsNotNull(bundle.Qualities);
        Assert.IsNotNull(bundle.Contacts);
        Assert.IsNotNull(bundle.Lifestyles);
    }

    [TestMethod]
    public void Sr6_attribute_projection_rejects_an_explicit_sr5_character()
    {
        string sr5 = File.ReadAllText(FindTestFilePath("BLUE.chum5"));
        WorkspacePayloadEnvelope wrongEdition = new(RulesetDefaults.Sr6, 1, Sr6WorkspaceCodec.Sr6PayloadKind, sr5);
        Assert.ThrowsExactly<System.Xml.XmlException>(() => CreateCodec().ParseSection("attributes", wrongEdition));
    }

    [TestMethod]
    public void Parse_section_projects_typed_shared_sections_for_representative_workbench_families()
    {
        const string overviewXml = """
            <character>
              <gameedition>SR6</gameedition><name>Sixth World</name><alias>Switchback</alias>
              <metatype>Human</metatype><created>True</created><buildmethod>Priority</buildmethod>
              <createdversion>1.0</createdversion><appversion>6.1</appversion>
              <karma>11</karma><nuyen>2750</nuyen>
              <attributes><attribute><name>BOD</name><base>3</base><totalvalue>5</totalvalue>
                <metatypemin>1</metatypemin><metatypemax>6</metatypemax></attribute></attributes>
              <newskills><skills><skill><name>Athletics</name><base>2</base></skill></skills></newskills>
              <qualities><quality><name>Quick Healer</name></quality></qualities>
              <contacts><contact><name>Fixer</name><type>Contact</type></contact></contacts>
              <lifestyles><lifestyle><name>Flat</name><baselifestyle>Low</baselifestyle></lifestyle></lifestyles>
              <improvements><improvement><improvedname>BOD</improvedname><val>2</val></improvement></improvements>
            </character>
            """;
        Sr6WorkspaceCodec codec = CreateCodec();
        WorkspacePayloadEnvelope overviewEnvelope = codec.WrapImport(
            RulesetDefaults.Sr6, new WorkspaceImportDocument(overviewXml, RulesetDefaults.Sr6));
        Assert.IsTrue(codec.Validate(overviewEnvelope).IsValid);

        CharacterAttributesSection? attributes = codec.ParseSection("attributes", overviewEnvelope) as CharacterAttributesSection;
        CharacterSkillsSection? skills = codec.ParseSection("skills", overviewEnvelope) as CharacterSkillsSection;
        CharacterInventorySection? inventory = codec.ParseSection("inventory", overviewEnvelope) as CharacterInventorySection;
        CharacterQualitiesSection? qualities = codec.ParseSection("qualities", overviewEnvelope) as CharacterQualitiesSection;
        CharacterContactsSection? contacts = codec.ParseSection("contacts", overviewEnvelope) as CharacterContactsSection;
        CharacterContactsSection? relationships = codec.ParseSection("relationships", overviewEnvelope) as CharacterContactsSection;
        CharacterContactsSection? enemies = codec.ParseSection("enemies", overviewEnvelope) as CharacterContactsSection;
        CharacterContactsSection? pets = codec.ParseSection("pets", overviewEnvelope) as CharacterContactsSection;
        CharacterProgressSection? karmaSummary = codec.ParseSection("karmasummary", overviewEnvelope) as CharacterProgressSection;
        CharacterConditionMonitorSection? conditionMonitor = codec.ParseSection("conditionmonitor", overviewEnvelope) as CharacterConditionMonitorSection;
        CharacterSpellDefenseSection? spellDefense = codec.ParseSection("spelldefense", overviewEnvelope) as CharacterSpellDefenseSection;
        CharacterLifestylesSection? lifestyles = codec.ParseSection("lifestyles", overviewEnvelope) as CharacterLifestylesSection;
        CharacterImprovementsSection? improvements = codec.ParseSection("improvements", overviewEnvelope) as CharacterImprovementsSection;
        CharacterCalendarSection? calendar = codec.ParseSection("calendar", overviewEnvelope) as CharacterCalendarSection;

        Assert.IsNotNull(attributes);
        Assert.IsNotNull(skills);
        Assert.IsNotNull(inventory);
        Assert.IsNotNull(qualities);
        Assert.IsNotNull(contacts);
        Assert.IsNotNull(relationships);
        Assert.IsNotNull(enemies);
        Assert.IsNotNull(pets);
        Assert.IsNotNull(karmaSummary);
        Assert.IsNotNull(conditionMonitor);
        Assert.IsNotNull(spellDefense);
        Assert.IsNotNull(lifestyles);
        Assert.IsNotNull(improvements);
        Assert.IsNotNull(calendar);

        Assert.IsGreaterThan(0, attributes!.Count);
        Assert.AreEqual(5, attributes.Attributes[0].TotalValue);
        Assert.AreEqual(0, attributes.Attributes[0].KarmaValue);
        Assert.AreEqual(-1, attributes.Attributes[0].UpgradeKarmaCost);
        Assert.IsGreaterThan(0, skills!.Count);
        Assert.IsGreaterThanOrEqualTo(0, inventory!.GearCount);
        Assert.IsGreaterThan(0, qualities!.Count);
        Assert.IsGreaterThan(0, contacts!.Count);
        Assert.IsGreaterThanOrEqualTo(0, relationships!.Count);
        Assert.IsGreaterThanOrEqualTo(0, enemies!.Count);
        Assert.IsGreaterThanOrEqualTo(0, pets!.Count);
        Assert.IsGreaterThanOrEqualTo(0m, karmaSummary!.Karma);
        Assert.IsGreaterThanOrEqualTo(0, conditionMonitor!.PhysicalTrack);
        Assert.AreEqual(17, spellDefense!.Count);
        Assert.IsGreaterThan(0, lifestyles!.Count);
        Assert.IsGreaterThan(0, improvements!.Count);
        Assert.IsGreaterThanOrEqualTo(0, calendar!.Count);
    }

    [TestMethod]
    public void Build_download_emits_native_xml_receipt()
    {
        Sr6WorkspaceCodec codec = CreateCodec();
        WorkspacePayloadEnvelope envelope = new(RulesetDefaults.Sr6, 1, Sr6WorkspaceCodec.Sr6PayloadKind, CanonicalXml);

        WorkspaceDownloadReceipt receipt = codec.BuildDownload(
            new CharacterWorkspaceId("ws-sr6"),
            envelope,
            WorkspaceDocumentFormat.NativeXml);

        Assert.AreEqual("ws-sr6.chum6", receipt.FileName);
        Assert.AreEqual(RulesetDefaults.Sr6, receipt.RulesetId);
        Assert.AreEqual(CanonicalXml, Encoding.UTF8.GetString(Convert.FromBase64String(receipt.ContentBase64)));
    }

    private static string FindTestFilePath(string fileName)
    {
        DirectoryInfo current = new(AppDomain.CurrentDomain.BaseDirectory);
        while (true)
        {
            string candidate = Path.Combine(current.FullName, "Chummer.Tests", "TestFiles", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            if (current.Parent == null)
            {
                break;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException("Could not locate test character file.", fileName);
    }

    private static Sr6WorkspaceCodec CreateCodec()
        => new(
            new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService()),
            new XmlCharacterMetadataCommands(new CharacterFileService()));
}
