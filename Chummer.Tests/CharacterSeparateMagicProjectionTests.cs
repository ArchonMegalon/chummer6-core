using System;
using System.IO;
using System.Linq;
using System.Text;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Api;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public class CharacterSeparateMagicProjectionTests
{
    private const string EnabledProfile = "<settings><mysadeptsecondmagattribute>True</mysadeptsecondmagattribute></settings>";

    [TestMethod]
    [DataRow(true, false, true, true, false, 0)] // Full magician with dormant saved MAGAdept=2.
    [DataRow(true, true, true, false, false, 2)] // Mystic adept, separate attribute disabled.
    [DataRow(true, true, true, true, true, 2)]
    [DataRow(true, true, false, true, false, 0)] // Pure adept.
    [DataRow(false, true, true, true, false, 0)]
    public void Summaries_require_active_mystic_adept_and_selected_profile(
        bool mage, bool adept, bool magician, bool separate, bool visible, int expectedReads)
    {
        string xml = CharacterXml(mage, adept, magician);
        var resolver = new ProfileResolver(EnabledProfile.Replace("True", separate.ToString(), StringComparison.Ordinal));
        var service = new CharacterSectionService(resolver);

        AssertProjection(service, new CharacterDocument(xml) { ProjectionRulesetId = "sr5" }, visible);

        Assert.AreEqual(expectedReads, resolver.ContextReads);
        Assert.AreEqual(expectedReads, resolver.ProfileReads);
        if (expectedReads > 0) Assert.AreEqual(xml, resolver.LastCharacterXml);
    }

    [TestMethod]
    [DataRow(false, true, false)] // Full magician: saved MAGAdept stays dormant even with split enabled.
    [DataRow(true, true, true)]
    [DataRow(true, false, false)]
    public void File_profiles_control_projection_and_reopen_without_changing_original_or_native_download(
        bool adept, bool separate, bool visible)
    {
        const string enabledId = "11111111-1111-4111-8111-111111111111";
        const string disabledId = "22222222-2222-4222-8222-222222222222";
        string root = Path.Combine(Path.GetTempPath(), $"chummer-separate-magic-{Guid.NewGuid():N}");
        try
        {
            string data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
            File.WriteAllText(Path.Combine(data, "settings.xml"), $"""
                <chummer><settings>
                  <setting><id>{disabledId}</id><name>Synthetic SR5 split disabled</name><books><book>SR5</book></books>
                    <mysadeptsecondmagattribute>False</mysadeptsecondmagattribute></setting>
                  <setting><id>{enabledId}</id><name>Synthetic SR5 split enabled</name><books><book>SR5</book></books>
                    <mysadeptsecondmagattribute>True</mysadeptsecondmagattribute></setting>
                </settings></chummer>
                """);
            string selectedId = separate ? enabledId : disabledId;
            string xml = CharacterXml(adept: adept).Replace("selected-profile", selectedId, StringComparison.Ordinal);
            byte[] originalBytes = Encoding.UTF8.GetBytes(xml);
            string originalPath = Path.Combine(root, "original.chum5");
            File.WriteAllBytes(originalPath, originalBytes);

            var resolver = CreateResolver();
            var document = new CharacterDocument(File.ReadAllText(originalPath)) { ProjectionRulesetId = "sr5" };
            var context = resolver.TryCreateContext(document.Content);
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCareerSettingsProfile(out string profileXml, out string authorityState));
            StringAssert.Contains(profileXml, $"<id>{selectedId}</id>");
            StringAssert.Contains(profileXml, $"<mysadeptsecondmagattribute>{separate}</mysadeptsecondmagattribute>");
            Assert.IsFalse(string.IsNullOrWhiteSpace(authorityState));
            AssertProjection(new CharacterSectionService(resolver), document, visible);

            var codec = new Sr5WorkspaceCodec(null!, null!, null!);
            var envelope = codec.WrapImport("sr5", new WorkspaceImportDocument(document.Content, "sr5"));
            var receipt = codec.BuildDownload(new CharacterWorkspaceId("synthetic-separate-magic"), envelope,
                WorkspaceDocumentFormat.NativeXml);
            byte[] downloadBytes = Convert.FromBase64String(receipt.ContentBase64);
            CollectionAssert.AreEqual(originalBytes, downloadBytes);
            Assert.AreEqual(xml, envelope.Payload);
            string downloadPath = Path.Combine(root, "download.chum5");
            File.WriteAllBytes(downloadPath, downloadBytes);

            foreach (string path in new[] { originalPath, downloadPath })
            {
                var reopened = new CharacterDocument(File.ReadAllText(path)) { ProjectionRulesetId = "sr5" };
                Assert.AreEqual(xml, reopened.Content);
                AssertProjection(new CharacterSectionService(CreateResolver()), reopened, visible);
            }
            CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(originalPath));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }

        FileSystemCharacterSourceDataResolver CreateResolver()
            => new(new FileSystemContentOverlayCatalogService(root, root, null));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("<settings />")]
    [DataRow("<settings><mysadeptsecondmagattribute>unknown</mysadeptsecondmagattribute></settings>")]
    [DataRow("<settings><mysadeptsecondmagattribute>True</mysadeptsecondmagattribute><mysadeptsecondmagattribute>False</mysadeptsecondmagattribute></settings>")]
    [DataRow("<settings><mysadeptsecondmagattribute>True</mysadeptsecondmagattribute><mysadeptsecondmagattribute xmlns='urn:other'>True</mysadeptsecondmagattribute></settings>")]
    [DataRow("<settings><mysadeptsecondmagattribute enabled='true'>True</mysadeptsecondmagattribute></settings>")]
    [DataRow("<settings><mysadeptsecondmagattribute><value>True</value></mysadeptsecondmagattribute></settings>")]
    [DataRow("<setting><mysadeptsecondmagattribute>True</mysadeptsecondmagattribute></setting>")]
    [DataRow("<settings>")]
    public void Summaries_fail_closed_for_unavailable_or_ambiguous_policy(string? profile)
    {
        var resolver = new ProfileResolver(profile);
        AssertProjection(new CharacterSectionService(resolver), new CharacterDocument(CharacterXml()), false);
    }

    [TestMethod]
    public void Saved_policy_flag_cannot_replace_missing_source_authority()
    {
        string xml = CharacterXml().Replace("</character>",
            "<mysadeptsecondmagattribute>True</mysadeptsecondmagattribute></character>", StringComparison.Ordinal);
        AssertProjection(new CharacterSectionService(), new CharacterDocument(xml), false);
        AssertProjection(new CharacterSectionService(new ProfileResolver(EnabledProfile) { AuthorityState = "" }),
            new CharacterDocument(xml), false);
        AssertProjection(new CharacterSectionService(new ProfileResolver(EnabledProfile) { ContextAvailable = false }),
            new CharacterDocument(xml), false);
    }

    [TestMethod]
    [DataRow("<settings>selected-profile</settings>", "")]
    [DataRow("<settings>selected-profile</settings>", "<settings>selected-profile</settings><settings>other-profile</settings>")]
    [DataRow("<adept>True</adept>", "<adept>True</adept><adept>False</adept>")]
    [DataRow("<adept>True</adept>", "<adept xmlns='urn:other'>True</adept>")]
    [DataRow("<magician>True</magician>", "<magician>unknown</magician>")]
    public void Missing_or_ambiguous_activation_short_circuits_source_reads(string before, string after)
    {
        var resolver = new ProfileResolver(EnabledProfile);
        string xml = CharacterXml().Replace(before, after, StringComparison.Ordinal);
        AssertProjection(new CharacterSectionService(resolver), new CharacterDocument(xml), false);
        Assert.AreEqual(0, resolver.ContextReads);
    }

    [TestMethod]
    public void Characters_without_separate_rows_do_not_resolve_settings()
    {
        var resolver = new ProfileResolver(EnabledProfile);
        var service = new CharacterSectionService(resolver);
        string xml = CharacterXml().Replace(AttributeXml("MAGAdept", 2), "", StringComparison.Ordinal);
        AssertProjection(service, new CharacterDocument(xml), false);
        Assert.AreEqual(0, resolver.ContextReads);

        Assert.AreEqual(0, service.ParseAttributes("<character />").Count);
        Assert.AreEqual(0, service.ParseAttributeDetails("<character />").Count);
        Assert.AreEqual(0, resolver.ContextReads);
    }

    [TestMethod]
    [DataRow("SR4", "sr4")]
    [DataRow("SR6", "sr6")]
    public void Non_sr5_summaries_keep_existing_rows_without_reading_sr5_policy(string edition, string ruleset)
    {
        var resolver = new ProfileResolver(null);
        var service = new CharacterSectionService(resolver);
        string xml = CharacterXml(mage: true, adept: false, magician: true, edition: edition);
        Assert.AreEqual(2, service.ParseAttributes(xml).Count);
        Assert.AreEqual(2, service.ParseAttributeDetails(xml).Count);
        ICharacterStatsQueries queries = service;
        var document = new CharacterDocument(CharacterXml(edition: null)) { ProjectionRulesetId = ruleset };
        Assert.AreEqual(2, queries.ParseAttributes(document).Count);
        Assert.AreEqual(2, queries.ParseAttributeDetails(document).Count);
        Assert.AreEqual(0, resolver.ContextReads);
    }

    [TestMethod]
    public void String_and_document_entry_points_apply_the_same_sr5_gate()
    {
        var service = new CharacterSectionService(new ProfileResolver(EnabledProfile));
        foreach (bool adept in new[] { false, true })
        {
            string xml = CharacterXml(adept: adept);
            Assert.AreEqual(adept, service.ParseAttributes(xml).Attributes.Any(a => a.Name == "MAGAdept"));
            Assert.AreEqual(adept, service.ParseAttributeDetails(xml).Attributes.Any(a => a.Name == "MAGAdept"));
        }
    }

    [TestMethod]
    [DataRow("sr5", true, "absent", false)]
    [DataRow("sr5", false, "absent", false)]
    [DataRow("sr5", true, "ordinary-magic", false)]
    [DataRow("sr5", false, "ordinary-magic", false)]
    [DataRow("sr5", true, "unavailable", false)]
    [DataRow("sr5", false, "unavailable", false)]
    [DataRow("sr5", true, "duplicate", false)]
    [DataRow("sr5", false, "duplicate", false)]
    [DataRow("sr5", true, "separate-magic", true)]
    [DataRow("sr5", false, "separate-magic", true)]
    [DataRow("sr4", true, "absent", true)]
    [DataRow("sr6", true, "absent", false)]
    public void Html_requires_admitted_derived_separate_magic_even_for_fallback_bundles(
        string ruleset, bool fallback, string authority, bool visible)
    {
        var attributes = new CharacterAttributesSection(2,
            [new CharacterAttributeSummary("MAG", 1, 5), new CharacterAttributeSummary("MAGAdept", 1, 2)]);
        CharacterSheetDerivedSection? derived = authority == "absent" ? null
            : new CharacterSheetDerivedSection(
                authority == "ordinary-magic" ? [new("MAG", 5)]
                    : authority == "duplicate" ? [new("MAG", 5), new("MAGAdept", 2), new("MAGAdept", 2)]
                    : [new("MAG", 5), new("MAGAdept", 2)],
                [], null, null, null, null, null, null, authority == "unavailable" ? "missing-source" : null);
        var codec = new SheetCodec(ruleset, fallback ? null : attributes, derived);
        var envelope = new WorkspacePayloadEnvelope(ruleset, 1, "chum5-xml", CharacterXml());
        var bundle = new DataExportBundle(new CharacterFileSummary("Runner", "", "Human", "Priority", "", "", 100, 0, true),
            null, null, attributes, null, null, null, null);
        string original = envelope.Payload;

        string html = CharacterSheetHtmlFormatter.Format(codec, envelope, bundle, "Runner");

        Assert.AreEqual(visible, html.Contains("<td class=\"text\">MAGAdept</td>", StringComparison.Ordinal));
        // A missing SR6 projection must never print the SR5 fallback
        // bundle's Magic or separate adept rating as native SR6 values.
        if (ruleset == "sr6")
        {
            Assert.IsFalse(html.Contains("<td class=\"text\">MAG</td>", StringComparison.Ordinal));
            StringAssert.Contains(html, "<h2>Attributes</h2><p class=\"availability\">Unavailable");
        }
        else
            StringAssert.Contains(html, "<td class=\"text\">MAG</td>");
        if (visible && ruleset == "sr5")
            StringAssert.Contains(html, "<td class=\"text\">MAGAdept</td><td class=\"text\">1</td><td class=\"text\">2</td>");
        Assert.AreEqual(original, envelope.Payload);
        Assert.AreEqual(2, bundle.Attributes!.Count);
        Assert.AreEqual(2, bundle.Attributes.Attributes.Single(a => a.Name == "MAGAdept").TotalValue);
    }

    private static void AssertProjection(CharacterSectionService service, CharacterDocument document, bool visible)
    {
        string original = document.Content;
        ICharacterStatsQueries queries = service;
        CharacterAttributesSection summary = queries.ParseAttributes(document);
        CharacterAttributeDetailsSection details = queries.ParseAttributeDetails(document);
        Assert.AreEqual(visible ? 2 : 1, summary.Count);
        Assert.AreEqual(summary.Count, details.Count);
        Assert.AreEqual(summary.Count, summary.Attributes.Count);
        Assert.AreEqual(details.Count, details.Attributes.Count);
        Assert.AreEqual(5, summary.Attributes.Single(a => a.Name == "MAG").TotalValue);
        Assert.AreEqual(5, details.Attributes.Single(a => a.Name == "MAG").TotalValue);
        Assert.AreEqual(visible, summary.Attributes.Any(a => a.Name == "MAGAdept"));
        Assert.AreEqual(visible, details.Attributes.Any(a => a.Name == "MAGAdept"));
        if (visible)
        {
            var separate = summary.Attributes.Single(a => a.Name == "MAGAdept");
            var separateDetails = details.Attributes.Single(a => a.Name == "MAGAdept");
            Assert.AreEqual(2, separate.TotalValue);
            Assert.AreEqual(2, separateDetails.TotalValue);
            Assert.IsTrue(separate.CanCareerUpgrade);
            Assert.IsTrue(separateDetails.CanCareerUpgrade);
        }
        Assert.AreEqual(original, document.Content);
    }

    private static string CharacterXml(bool mage = true, bool adept = true, bool magician = true, string? edition = "SR5")
        => $"<character>{(edition is null ? "" : $"<gameedition>{edition}</gameedition>")}"
            + $"<created>True</created><karma>100</karma><magenabled>{mage}</magenabled><adept>{adept}</adept>"
            + $"<magician>{magician}</magician><settings>selected-profile</settings><attributes>"
            + AttributeXml("MAG", 5) + AttributeXml("MAGAdept", 2)
            + "</attributes><!-- retained source --><unknown>keep me</unknown></character>";

    private static string AttributeXml(string name, int total)
        => $"<attribute><name>{name}</name><base>1</base><karma>{total - 1}</karma><totalvalue>{total}</totalvalue>"
            + "<metatypemin>1</metatypemin><metatypemax>6</metatypemax><metatypeaugmax>6</metatypeaugmax></attribute>";

    private sealed class ProfileResolver(string? profile) : ICharacterSourceDataResolver, ICharacterSourceDataContext
    {
        public int ContextReads { get; private set; }
        public int ProfileReads { get; private set; }
        public string? LastCharacterXml { get; private set; }
        public string AuthorityState { get; init; } = "selected-profile-authority";
        public bool ContextAvailable { get; init; } = true;

        public ICharacterSourceDataContext? TryCreateContext(string characterXml)
        {
            ContextReads++;
            LastCharacterXml = characterXml;
            return ContextAvailable ? this : null;
        }

        public bool TryResolveCareerSettingsProfile(out string settingsXml, out string authorityState)
        {
            ProfileReads++;
            settingsXml = profile ?? "";
            authorityState = AuthorityState;
            return profile is not null;
        }

        public bool TryResolveCyberwareGradeDeviceRating(string gradeName, string improvementSource, out int deviceRating)
        {
            deviceRating = 0;
            return false;
        }

        public bool TryResolveVehicleModBonuses(string sourceId, string name, out CharacterVehicleModSourceBonuses bonuses)
        {
            bonuses = default!;
            return false;
        }
    }

    private sealed class SheetCodec(string ruleset, CharacterAttributesSection? attributes, CharacterSheetDerivedSection? derived)
        : IRulesetWorkspaceCodec
    {
        public string RulesetId => ruleset;
        public int SchemaVersion => 1;
        public string PayloadKind => "chum5-xml";
        public object ParseSection(string sectionId, WorkspacePayloadEnvelope envelope) => sectionId switch
        {
            "attributes" when attributes is not null => attributes,
            "sheetderived" when derived is not null => derived,
            _ => throw new NotSupportedException()
        };
        public WorkspacePayloadEnvelope WrapImport(string rulesetId, WorkspaceImportDocument document) => throw new NotSupportedException();
        public CharacterFileSummary ParseSummary(WorkspacePayloadEnvelope envelope) => throw new NotSupportedException();
        public CharacterValidationResult Validate(WorkspacePayloadEnvelope envelope) => throw new NotSupportedException();
        public WorkspacePayloadEnvelope UpdateMetadata(WorkspacePayloadEnvelope envelope, UpdateWorkspaceMetadata command) => throw new NotSupportedException();
        public WorkspaceDownloadReceipt BuildDownload(CharacterWorkspaceId id, WorkspacePayloadEnvelope envelope, WorkspaceDocumentFormat format) => throw new NotSupportedException();
        public DataExportBundle BuildExportBundle(WorkspacePayloadEnvelope envelope) => throw new NotSupportedException();
    }
}
