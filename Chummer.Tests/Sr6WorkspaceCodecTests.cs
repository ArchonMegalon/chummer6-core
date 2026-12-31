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
            byte[] downloadedBytes = Convert.FromBase64String(download.ContentBase64);
            Assert.IsGreaterThan(2, downloadedBytes.Length);
            Assert.AreEqual((byte)0xFF, downloadedBytes[0]);
            Assert.AreEqual((byte)0xFE, downloadedBytes[1]);
            using var stream = new MemoryStream(downloadedBytes, writable: false);
            Assert.AreEqual("character", System.Xml.Linq.XDocument.Load(stream).Root!.Name.LocalName);
            stream.Position = 0;
            using (var xmlReader = System.Xml.XmlReader.Create(stream, new System.Xml.XmlReaderSettings
            {
                DtdProcessing = System.Xml.DtdProcessing.Prohibit,
                XmlResolver = null
            }))
            {
                var document = System.Xml.Linq.XDocument.Load(xmlReader);
                Assert.AreEqual("utf-16", document.Declaration!.Encoding);
                Assert.AreEqual("character", document.Root!.Name.LocalName);
                Assert.AreEqual("SR6", document.Root.Element("gameedition")!.Value);
                Assert.AreEqual(method, document.Root.Element("buildmethod")!.Value);
            }
            stream.Position = 0;
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
            string downloaded = reader.ReadToEnd();
            Assert.AreEqual(Encoding.Unicode.CodePage, reader.CurrentEncoding.CodePage);
            Assert.AreEqual(renamed.Payload, downloaded);
            WorkspacePayloadEnvelope reimported = codec.WrapImport(RulesetDefaults.Sr6,
                new WorkspaceImportDocument(downloaded, RulesetDefaults.Sr6));
            Assert.AreEqual(persisted, reimported);
            Assert.IsTrue(codec.Validate(reimported).IsValid);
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
    public void Legacy_sr6_output_projects_sections_and_metadata_without_rewriting_the_payload_kind()
    {
        var codec = CreateCodec();
        string xml = CanonicalXml.Replace("<character>", "<character><gameedition>SR6</gameedition>", StringComparison.Ordinal)
            .Replace("</character>", """
                <sr6creation stage="finalized"><passiveattributes /><derived>
                  <stat id="physical-monitor"><value>10</value></stat>
                </derived></sr6creation></character>
                """, StringComparison.Ordinal);
        var legacy = new WorkspacePayloadEnvelope(RulesetDefaults.Sr6, 1, "workspace", xml);
        var canonical = legacy with { PayloadKind = Sr6WorkspaceCodec.Sr6PayloadKind };

        Assert.AreEqual(codec.ParseSummary(canonical), codec.ParseSummary(legacy));
        Assert.AreEqual(codec.ParseSection("profile", canonical), codec.ParseSection("profile", legacy));
        var derived = (Sr6SheetDerivedSection)codec.ParseSection("sheetderived", legacy);
        Assert.IsNull(derived.UnavailableReason);
        Assert.AreEqual(10, derived.PhysicalMonitor);
        DataExportBundle bundle = codec.BuildExportBundle(legacy);
        Assert.AreEqual("Switchback", bundle.Profile?.Alias);
        Assert.AreEqual(11m, bundle.Progress?.Karma);
        Assert.AreEqual(10, bundle.Sr6Derived?.PhysicalMonitor);
        Assert.IsNotNull(bundle.Weapons);
        Assert.IsNotNull(bundle.Armors);
        WorkspaceDownloadReceipt download = codec.BuildDownload(new("legacy-sr6"), legacy, WorkspaceDocumentFormat.NativeXml);
        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(xml), Convert.FromBase64String(download.ContentBase64));
        Assert.AreEqual("workspace", legacy.PayloadKind);
        Assert.AreEqual(xml, legacy.Payload);

        WorkspacePayloadEnvelope renamed = codec.UpdateMetadata(legacy, new("Renamed", "Same runner", "Notes"));
        Assert.AreEqual("workspace", renamed.PayloadKind);
        Assert.AreEqual("Renamed", ((CharacterProfileSection)codec.ParseSection("profile", renamed)).Name);
    }

    [TestMethod]
    [DataRow("sr5", 1, "sr6/chum6-xml")]
    [DataRow("sr5", 1, "workspace")]
    [DataRow("sr4", 1, "workspace")]
    [DataRow("sr6", 1, "sr4/chum4-xml")]
    [DataRow("sr6", 0, "sr6/chum6-xml")]
    [DataRow("sr6", 2, "sr6/chum6-xml")]
    [DataRow("sr6", 0, "workspace")]
    [DataRow("sr6", 2, "workspace")]
    public void Foreign_envelopes_cannot_be_projected_or_exported_as_sr6(string edition, int version, string kind)
    {
        var codec = CreateCodec();
        string xml = CanonicalXml.Replace("<character>", "<character><gameedition>SR6</gameedition>", StringComparison.Ordinal);
        var envelope = new WorkspacePayloadEnvelope(edition, version, kind, xml);
        foreach (string section in new[] { "build-lab", "skills", "qualities", "weapons", "armors" })
            Assert.ThrowsExactly<System.Xml.XmlException>(() => codec.ParseSection(section, envelope));
        AssertNoOutput(codec, envelope);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("<gameedition />")]
    [DataRow("<gameedition>unknown</gameedition>")]
    [DataRow("<gameedition>SR5</gameedition>")]
    [DataRow("<gameedition>SR6</gameedition><edition>SR5</edition>")]
    [DataRow("<gameedition>SR6</gameedition><gameedition>SR6</gameedition>")]
    [DataRow("<gameedition><edition>SR6</edition></gameedition>")]
    [DataRow("<!-- <gameedition>SR6</gameedition> --><notes><edition>SR6</edition></notes>")]
    public void Legacy_kind_requires_unambiguous_structural_sr6_edition(string fields)
    {
        var codec = CreateCodec();
        string xml = CanonicalXml.Replace("<character>", "<character>" + fields, StringComparison.Ordinal);
        var envelope = new WorkspacePayloadEnvelope(RulesetDefaults.Sr6, 1, "workspace", xml);
        Assert.ThrowsExactly<System.Xml.XmlException>(() => codec.ParseSection("profile", envelope));
        Assert.IsNotNull(((Sr6SheetDerivedSection)codec.ParseSection("sheetderived", envelope)).UnavailableReason);
        AssertNoOutput(codec, envelope);
    }

    [TestMethod]
    [DataRow("<gameedition>SR6</gameedition>")]
    [DataRow("<workspace><character><gameedition>SR6</gameedition></character></workspace>")]
    [DataRow("<character xmlns=\"urn:foreign\"><gameedition>SR6</gameedition></character>")]
    [DataRow("<character><gameedition>SR6</gameedition>")]
    [DataRow("<character><gameedition>SR6</gameedition></character><character />")]
    [DataRow("<!DOCTYPE character><character><gameedition>SR6</gameedition></character>")]
    [DataRow("{\"gameedition\":\"SR6\"}")]
    public void Legacy_output_requires_a_complete_native_character_document(string payload)
    {
        var codec = CreateCodec();
        var envelope = new WorkspacePayloadEnvelope(RulesetDefaults.Sr6, 1, "workspace", payload);
        Assert.ThrowsExactly<System.Xml.XmlException>(() => codec.ParseSection("profile", envelope));
        Assert.IsNotNull(((Sr6SheetDerivedSection)codec.ParseSection("sheetderived", envelope)).UnavailableReason);
        Assert.ThrowsExactly<System.Xml.XmlException>(() => codec.BuildDownload(new("legacy-sr6"), envelope,
            WorkspaceDocumentFormat.NativeXml));
    }

    [TestMethod]
    [DataRow("<gameedition>SR5</gameedition>")]
    [DataRow("<gameedition>SR6</gameedition><edition>SR4</edition>")]
    [DataRow("<gameedition>SR6</gameedition><gameedition>SR6</gameedition>")]
    public void Invalid_native_edition_is_rejected_before_optional_export_sections(string fields)
    {
        var codec = CreateCodec();
        var xml = CanonicalXml.Replace("<character>", "<character>" + fields, StringComparison.Ordinal);
        var envelope = new WorkspacePayloadEnvelope(RulesetDefaults.Sr6, 1, Sr6WorkspaceCodec.Sr6PayloadKind, xml);
        AssertNoOutput(codec, envelope);
    }

    private static void AssertNoOutput(Sr6WorkspaceCodec codec, WorkspacePayloadEnvelope envelope)
    {
        DataExportBundle bundle = codec.BuildExportBundle(envelope);
        Assert.IsNull(bundle.Profile);
        Assert.IsNull(bundle.Progress);
        Assert.IsNull(bundle.Attributes);
        Assert.IsNull(bundle.Skills);
        Assert.IsNull(bundle.Inventory);
        Assert.IsNull(bundle.Qualities);
        Assert.IsNull(bundle.Contacts);
        Assert.IsNull(bundle.Lifestyles);
        Assert.IsNull(bundle.Weapons);
        Assert.IsNull(bundle.Armors);
        Assert.IsNull(bundle.Sr6Derived);
        Assert.IsNull(bundle.NativeWorkspace);
        Assert.ThrowsExactly<System.Xml.XmlException>(() => codec.BuildDownload(
            new CharacterWorkspaceId("mismatched-sr6"), envelope, WorkspaceDocumentFormat.NativeXml));
        Assert.ThrowsExactly<InvalidOperationException>(() => codec.BuildDownload(
            new CharacterWorkspaceId("mismatched-sr6"), envelope, WorkspaceDocumentFormat.Json));
    }

    [TestMethod]
    public void Sr6_attribute_projection_rejects_an_explicit_sr5_character()
    {
        string sr5 = File.ReadAllText(FindTestFilePath("BLUE.chum5"));
        WorkspacePayloadEnvelope wrongEdition = new(RulesetDefaults.Sr6, 1, Sr6WorkspaceCodec.Sr6PayloadKind, sr5);
        Assert.ThrowsExactly<System.Xml.XmlException>(() => CreateCodec().ParseSection("attributes", wrongEdition));
    }

    [TestMethod]
    public void Parse_section_projects_typed_shared_sections_for_representative_workbench_families_with_explicit_attribute_totals()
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
        // This fixture has no persisted SR6 effective-attribute projection.
        Assert.AreEqual(0, spellDefense!.Count);
        Assert.IsGreaterThan(0, lifestyles!.Count);
        Assert.IsGreaterThan(0, improvements!.Count);
        Assert.IsGreaterThanOrEqualTo(0, calendar!.Count);
    }

    [TestMethod]
    public void Parse_section_projects_typed_shared_sections_for_representative_workbench_families()
    {
        // Native field shapes are covered by Sr6CreationCharacterProjectionTests and
        // Sr6SkillQualityOutputTests; none of this XML is relabeled from an SR5 save.
        const string nativeXml = """
            <character>
              <gameedition>SR6</gameedition><name>Native Runner</name><alias>Switchback</alias>
              <metatype>Human</metatype><buildmethod>Priority</buildmethod>
              <createdversion>test</createdversion><appversion>test</appversion><created>false</created>
              <karma>11</karma><nuyen>2750</nuyen>
              <attributes><attribute><name>BOD</name><base>2</base><karma>1</karma>
                <totalvalue>3</totalvalue><metatypemin>1</metatypemin><metatypemax>6</metatypemax>
                <metatypeaugmax>10</metatypeaugmax></attribute></attributes>
              <newskills><skills><skill><name>Athletics</name><base>1</base><karma>1</karma>
                <specs><spec><name>Climbing</name><sr6dicebonus>2</sr6dicebonus></spec></specs>
              </skill></skills></newskills>
              <qualities><quality><name>Dependents</name><sr6id>dependents-2</sr6id>
                <sr6karmacost>-8</sr6karmacost></quality></qualities>
              <armors><armor><name>Lined Coat</name><sr6id>lined-coat</sr6id><qty>2</qty>
                <equipped>false</equipped><sr6totalcost>1800</sr6totalcost></armor></armors>
              <contacts><contact><name>Café</name><role>Fixer</role><type>Contact</type>
                <connection>1</connection><loyalty>1</loyalty><sr6gmreviewrequired>true</sr6gmreviewrequired>
              </contact></contacts>
              <physicalcm>10</physicalcm><physicalcmfilled>2</physicalcmfilled><physicalcmoverflow>0</physicalcmoverflow>
              <stuncm>9</stuncm><stuncmfilled>1</stuncmfilled>
              <lifestyles><lifestyle><name>Low</name><baselifestyle>Low</baselifestyle>
                <cost>2000</cost><months>1</months></lifestyle></lifestyles>
              <calendar><entry><date>2080-01-02</date><name>Meet Café</name>
                <notes>Bring the dossier</notes></entry></calendar>
            </character>
            """;
        Sr6WorkspaceCodec codec = CreateCodec();
        WorkspacePayloadEnvelope envelope = codec.WrapImport(RulesetDefaults.Sr6,
            new WorkspaceImportDocument(nativeXml, RulesetDefaults.Sr6));
        Assert.IsTrue(codec.Validate(envelope).IsValid);

        var attributes = (CharacterAttributesSection)codec.ParseSection("attributes", envelope);
        Assert.AreEqual(1, attributes.Count);
        Assert.AreEqual("BOD", attributes.Attributes[0].Name);
        Assert.AreEqual(2, attributes.Attributes[0].BaseValue);
        Assert.AreEqual(1, attributes.Attributes[0].KarmaValue);
        Assert.AreEqual(3, attributes.Attributes[0].TotalValue);
        Assert.IsFalse(attributes.Attributes[0].CanCareerUpgrade);

        var skills = (CharacterSkillsSection)codec.ParseSection("skills", envelope);
        Assert.AreEqual(1, skills.Count);
        Assert.AreEqual("Athletics", skills.Skills[0].Name);
        Assert.AreEqual(2, skills.Skills[0].Sr6!.Rating);
        Assert.AreEqual(new CharacterSr6SkillSpecialization("Climbing", 2), skills.Skills[0].Sr6!.Specializations[0]);

        var inventory = (CharacterInventorySection)codec.ParseSection("inventory", envelope);
        Assert.AreEqual(1, inventory.ArmorCount);
        CollectionAssert.AreEqual(new[] { "Lined Coat" }, new List<string>(inventory.ArmorNames));
        var qualities = (CharacterQualitiesSection)codec.ParseSection("qualities", envelope);
        Assert.AreEqual(1, qualities.Count);
        Assert.AreEqual("Dependents", qualities.Qualities[0].Name);
        Assert.AreEqual("dependents-2", qualities.Qualities[0].Sr6!.Id);
        Assert.AreEqual(-8, qualities.Qualities[0].Sr6!.KarmaCost);
        Assert.AreEqual(0, qualities.Qualities[0].BP);
        Assert.IsNull(qualities.Qualities[0].LevelSemantics);

        var contacts = (CharacterContactsSection)codec.ParseSection("contacts", envelope);
        Assert.AreEqual(1, contacts.Count);
        Assert.AreEqual("Café", contacts.Contacts[0].Name);
        Assert.AreEqual("Fixer", contacts.Contacts[0].Role);
        var relationships = (CharacterContactsSection)codec.ParseSection("relationships", envelope);
        Assert.AreEqual(1, relationships.Count);
        Assert.AreEqual("Café", relationships.Contacts[0].Name);
        Assert.AreEqual("Fixer", relationships.Contacts[0].Role);
        Assert.AreEqual(0, ((CharacterContactsSection)codec.ParseSection("enemies", envelope)).Count);
        Assert.AreEqual(0, ((CharacterContactsSection)codec.ParseSection("pets", envelope)).Count);

        var karmaSummary = (CharacterProgressSection)codec.ParseSection("karmasummary", envelope);
        Assert.AreEqual(11m, karmaSummary.Karma);
        Assert.AreEqual(2750m, karmaSummary.Nuyen);
        var conditionMonitor = (CharacterConditionMonitorSection)codec.ParseSection("conditionmonitor", envelope);
        Assert.AreEqual(10, conditionMonitor.PhysicalTrack);
        Assert.AreEqual(2, conditionMonitor.PhysicalFilled);
        Assert.AreEqual(0, conditionMonitor.PhysicalOverflow);
        Assert.AreEqual(9, conditionMonitor.StunTrack);
        Assert.AreEqual(1, conditionMonitor.StunFilled);
        var lifestyles = (CharacterLifestylesSection)codec.ParseSection("lifestyles", envelope);
        Assert.AreEqual(1, lifestyles.Count);
        Assert.AreEqual("Low", lifestyles.Lifestyles[0].Name);
        Assert.AreEqual(2000m, lifestyles.Lifestyles[0].Cost);
        Assert.AreEqual(1, lifestyles.Lifestyles[0].Months);
        Assert.AreEqual(0, ((CharacterImprovementsSection)codec.ParseSection("improvements", envelope)).Count);
        var calendar = (CharacterCalendarSection)codec.ParseSection("calendar", envelope);
        Assert.AreEqual(1, calendar.Count);
        Assert.AreEqual(new CharacterCalendarEntrySummary("2080-01-02", "Meet Café", "Bring the dossier"), calendar.Entries[0]);

        var buildLab = (BuildLabConceptIntakeProjection)codec.ParseSection("build-lab", envelope);
        Assert.AreEqual(RulesetDefaults.Sr6, buildLab.RulesetId);
        Assert.AreEqual("Priority", buildLab.BuildMethod);
        Assert.AreEqual("Switchback", buildLab.IntakeFields[0].Value);
        Assert.AreEqual(nativeXml, envelope.Payload);
        // These are stored SR6 values, not computed spell defenses or improvement effects.
        // The 17 SR5 spell-defense metrics remain covered by SharedWorkbenchSectionTests.
    }

    [TestMethod]
    [DataRow("BLUE.chum5")]
    [DataRow("Draught.chum5")]
    [DataRow("Mittens Chargen.chum5")]
    public void Sr5_workbench_files_cannot_be_projected_as_sr6(string fileName)
    {
        string xml = File.ReadAllText(FindTestFilePath(fileName));
        Assert.AreEqual("SR5", System.Xml.Linq.XDocument.Parse(xml).Root!.Element("gameedition")!.Value);
        Sr6WorkspaceCodec codec = CreateCodec();
        WorkspacePayloadEnvelope envelope = new(RulesetDefaults.Sr6, Sr6WorkspaceCodec.SchemaVersion,
            Sr6WorkspaceCodec.Sr6PayloadKind, xml);
        foreach (string section in new[]
        {
            "build-lab", "profile", "progress", "attributes", "attributedetails", "skills", "inventory",
            "qualities", "contacts", "relationships", "enemies", "pets", "karmasummary", "conditionmonitor",
            "spelldefense", "lifestyles", "improvements", "calendar", "weapons", "armors"
        })
            Assert.ThrowsExactly<System.Xml.XmlException>(() => codec.ParseSection(section, envelope), fileName + ": " + section);
        Assert.AreEqual(xml, envelope.Payload);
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

    [TestMethod]
    public void Spell_defense_preserves_sr5_compatibility_metrics_without_projecting_them_as_sr6()
    {
        string sr5 = File.ReadAllText(FindTestFilePath("BLUE.chum5"));
        var document = new CharacterDocument(sr5)
        {
            ProjectionRulesetId = RulesetDefaults.Sr5
        };
        var queries = new XmlCharacterSectionQueries(new CharacterSectionService());
        var spellDefense = queries.ParseSection("spelldefense", document) as CharacterSpellDefenseSection;
        Assert.IsNotNull(spellDefense);
        Assert.AreEqual(17, spellDefense!.Count);

        var envelope = new WorkspacePayloadEnvelope(RulesetDefaults.Sr6, Sr6WorkspaceCodec.SchemaVersion,
            Sr6WorkspaceCodec.Sr6PayloadKind, sr5);
        Assert.ThrowsExactly<System.Xml.XmlException>(() => CreateCodec().ParseSection("spelldefense", envelope));
        Assert.AreEqual(sr5, envelope.Payload);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Build_download_repairs_json_label_without_reprojecting_saved_xml(bool utf16)
    {
        string xml = "<?xml version=\"1.0\" encoding=\"" + (utf16 ? "utf-16" : "utf-8") + "\"?>\n"
            + CanonicalXml.Replace("<character>", "<character><gameedition>SR6</gameedition>", StringComparison.Ordinal)
                .Replace("</character>", "<!-- caller: folder/Case Sensitive.json -->\n"
                    + "<notes>Café &amp; preserved whitespace  </notes></character>", StringComparison.Ordinal);
        var envelope = new WorkspacePayloadEnvelope(RulesetDefaults.Sr6, Sr6WorkspaceCodec.SchemaVersion,
            Sr6WorkspaceCodec.Sr6PayloadKind, xml);
        var original = envelope with { };
        var codec = CreateCodec();
        Assert.IsTrue(codec.Validate(envelope).IsValid);
        var id = new CharacterWorkspaceId("json-labelled-sr6");
        WorkspaceDownloadReceipt native = codec.BuildDownload(id, envelope, WorkspaceDocumentFormat.NativeXml);
        WorkspaceDownloadReceipt repaired = codec.BuildDownload(id, envelope, WorkspaceDocumentFormat.Json);

        Assert.AreEqual(id, repaired.Id);
        Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, repaired.Format);
        Assert.AreEqual("json-labelled-sr6.chum6", repaired.FileName);
        Assert.AreEqual(RulesetDefaults.Sr6, repaired.RulesetId);
        Assert.AreEqual(xml.Length, repaired.DocumentLength);
        Assert.AreEqual(native.ContentBase64, repaired.ContentBase64);
        Encoding encoding = utf16 ? Encoding.Unicode : new UTF8Encoding(false, true);
        byte[] preamble = encoding.GetPreamble();
        byte[] content = encoding.GetBytes(xml);
        byte[] expected = new byte[preamble.Length + content.Length];
        preamble.CopyTo(expected, 0);
        content.CopyTo(expected, preamble.Length);
        byte[] bytes = Convert.FromBase64String(repaired.ContentBase64);
        CollectionAssert.AreEqual(expected, bytes);
        using var stream = new MemoryStream(bytes, writable: false);
        Assert.AreEqual("character", System.Xml.Linq.XDocument.Load(stream).Root!.Name.LocalName);
        stream.Position = 0;
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        Assert.AreEqual(xml, reader.ReadToEnd());
        Assert.AreEqual(encoding.CodePage, reader.CurrentEncoding.CodePage);
        Assert.AreEqual(original, envelope);
    }

    [DataTestMethod]
    [DataRow("SR6", 1, "sr6/chum6-xml")]
    [DataRow("sr6", 1, "workspace")]
    public void Build_download_json_label_repair_requires_exact_canonical_envelope(string rulesetId, int version, string kind)
    {
        string xml = CanonicalXml.Replace("<character>", "<character><gameedition>SR6</gameedition>", StringComparison.Ordinal);
        var envelope = new WorkspacePayloadEnvelope(rulesetId, version, kind, xml);
        var original = envelope with { };
        var codec = CreateCodec();
        var id = new CharacterWorkspaceId("native-compatible-sr6");
        WorkspaceDownloadReceipt native = codec.BuildDownload(id, envelope, WorkspaceDocumentFormat.NativeXml);
        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(xml), Convert.FromBase64String(native.ContentBase64));
        Assert.ThrowsExactly<InvalidOperationException>(() => codec.BuildDownload(id, envelope, WorkspaceDocumentFormat.Json));
        Assert.AreEqual(original, envelope);
    }

    [DataTestMethod]
    [DataRow("{\"game\":\"shadowrun6\",\"name\":\"Caller JSON\"}")]
    [DataRow("[]")]
    public void Build_download_rejects_raw_json_instead_of_reimporting_it(string payload)
    {
        var envelope = new WorkspacePayloadEnvelope(RulesetDefaults.Sr6, Sr6WorkspaceCodec.SchemaVersion,
            Sr6WorkspaceCodec.Sr6PayloadKind, payload);
        var original = envelope with { };
        var codec = CreateCodec();
        var id = new CharacterWorkspaceId("raw-json-sr6");
        Assert.ThrowsExactly<InvalidOperationException>(() => codec.BuildDownload(id, envelope, WorkspaceDocumentFormat.Json));
        Assert.ThrowsExactly<System.Xml.XmlException>(() => codec.BuildDownload(id, envelope, WorkspaceDocumentFormat.NativeXml));
        Assert.AreEqual(original, envelope);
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
