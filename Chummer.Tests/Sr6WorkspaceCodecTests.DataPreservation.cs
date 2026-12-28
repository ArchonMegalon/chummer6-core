#nullable enable annotations

using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public partial class Sr6WorkspaceCodecTests
{
    private const string DecimalHloJson = """
        {"metadata":{"gameCode":"SR6","gameName":"Shadowrun Sixth World",
          "hloVersion":"6.5.0","exportVersion":"2026.07"},
         "actors":{"actor_1":{"name":"Decimal Runner","gameValues":{
          "metatype":"Human","buildMethod":"Priority","karma":12.0,
          "nuyen":3400.50,"essence":"5.70125"},"items":{}}}}
        """;

    [DataTestMethod]
    [DataRow("de-AT", "en-US", false)]
    [DataRow("de-AT", "en-US", true)]
    [DataRow("en-US", "de-AT", false)]
    [DataRow("en-US", "de-AT", true)]
    public void Hlo_decimal_import_survives_validation_download_and_fresh_save_reopen(
        string importCulture, string reopenCulture, bool stringValue)
    {
        string directory = Path.Combine(Path.GetTempPath(), "sr6-hlo-decimal-" + Guid.NewGuid().ToString("N"));
        CultureInfo original = CultureInfo.CurrentCulture;
        OwnerScope owner = new("hlo-decimal-test@example.com");
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(importCulture);
            WorkspaceService service = CreateHloPreservationService(directory);
            string json = stringValue
                ? DecimalHloJson.Replace("3400.50", "\"3400.50\"", StringComparison.Ordinal)
                : DecimalHloJson;
            WorkspaceImportResult imported = service.Import(owner, new(json, RulesetDefaults.Sr6, WorkspaceDocumentFormat.Json));
            AssertHloDecimalProjection(service, owner, imported.Id);
            WorkspaceDocument source = service.GetWorkspace(owner, imported.Id).Value!.Document;
            Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, source.Format);
            StringAssert.Contains(source.Content, "<nuyen>3400.50</nuyen>");
            Assert.IsTrue(service.Save(owner, imported.Id, imported.ContentRevision).Success);

            WorkspaceDownloadReceipt download = service.Download(owner, imported.Id).Value!;
            Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, download.Format);
            Assert.AreEqual(RulesetDefaults.Sr6, download.RulesetId);
            StringAssert.EndsWith(download.FileName, ".chum6");
            CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(source.Content), Convert.FromBase64String(download.ContentBase64));

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(reopenCulture);
            WorkspaceService fresh = CreateHloPreservationService(directory);
            AssertHloDecimalProjection(fresh, owner, imported.Id);
            Assert.AreEqual(source, fresh.GetWorkspace(owner, imported.Id).Value!.Document);
            Assert.IsFalse(fresh.GetWorkspace(new OwnerScope("other-hlo-test@example.com"), imported.Id).Success);

            WorkspaceImportResult received = fresh.Import(owner, new(
                Encoding.UTF8.GetString(Convert.FromBase64String(download.ContentBase64)), null, download.Format));
            AssertHloDecimalProjection(fresh, owner, received.Id);
            Assert.IsTrue(fresh.Save(owner, received.Id, received.ContentRevision).Success);
            WorkspaceService reopened = CreateHloPreservationService(directory);
            AssertHloDecimalProjection(reopened, owner, received.Id);
            Assert.AreEqual(source.Content, reopened.GetWorkspace(owner, received.Id).Value!.Document.Content);
            CollectionAssert.AreEqual(Convert.FromBase64String(download.ContentBase64),
                Convert.FromBase64String(reopened.Download(owner, received.Id).Value!.ContentBase64));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [DataTestMethod]
    [DataRow("metatype", "{}")]
    [DataRow("metatype", "[]")]
    [DataRow("exportVersion", "true")]
    [DataRow("hloVersion", "{}")]
    [DataRow("buildMethod", "[]")]
    [DataRow("name", "{}")]
    [DataRow("alias", "[]")]
    [DataRow("metatype", "missing")]
    [DataRow("metatype", "\"\"")]
    [DataRow("exportVersion", "missing")]
    [DataRow("exportVersion", "\" \"")]
    [DataRow("hloVersion", "missing")]
    [DataRow("hloVersion", "null")]
    [DataRow("karma", "12.5")]
    [DataRow("karma", "\"12.5\"")]
    [DataRow("karma", "\"bad\"")]
    [DataRow("karma", "2147483648")]
    [DataRow("nuyen", "\"3400,50\"")]
    [DataRow("nuyen", "null")]
    [DataRow("nuyen", "true")]
    [DataRow("nuyen", "1e100")]
    [DataRow("essence", "\"bad\"")]
    public void Hlo_refusal_names_field_and_leaves_existing_saved_workspace_unchanged(string field, string token)
    {
        string directory = Path.Combine(Path.GetTempPath(), "sr6-hlo-refusal-" + Guid.NewGuid().ToString("N"));
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            WorkspaceService service = CreateHloPreservationService(directory);
            WorkspaceImportResult existing = service.Import(new(DecimalHloJson, RulesetDefaults.Sr6, WorkspaceDocumentFormat.Json));
            Assert.IsTrue(service.Save(existing.Id, existing.ContentRevision).Success);
            WorkspaceStoredDocument before = new FileWorkspaceStore(directory).Get(existing.Id).Value!;
            byte[] beforeDownload = Convert.FromBase64String(service.Download(existing.Id).Value!.ContentBase64);
            JsonNode json = JsonNode.Parse(DecimalHloJson)!;
            JsonObject target = field is "exportVersion" or "hloVersion"
                ? json["metadata"]!.AsObject()
                : field == "name" ? json["actors"]!["actor_1"]!.AsObject()
                : json["actors"]!["actor_1"]!["gameValues"]!.AsObject();
            if (token == "missing")
                Assert.IsTrue(target.Remove(field));
            else
                target[field] = JsonNode.Parse(token);

            foreach (string culture in new[] { "de-AT", "en-US" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() =>
                    service.Import(new(json.ToJsonString(), RulesetDefaults.Sr6, WorkspaceDocumentFormat.Json)));
                StringAssert.Contains(error.Message, field);
                if (field is "metatype" or "exportVersion" or "hloVersion")
                    StringAssert.Contains(error.Message, "incomplete imports are not supported");
                var store = new FileWorkspaceStore(directory);
                Assert.AreEqual(1, store.List().Count);
                WorkspaceStoredDocument after = store.Get(existing.Id).Value!;
                Assert.AreEqual(before.Document, after.Document);
                Assert.AreEqual(before.ContentRevision, after.ContentRevision);
                Assert.AreEqual(before.SavedRevision, after.SavedRevision);
                CollectionAssert.AreEqual(beforeDownload,
                    Convert.FromBase64String(CreateHloPreservationService(directory).Download(existing.Id).Value!.ContentBase64));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static WorkspaceService CreateHloPreservationService(string directory)
        => new(new FileWorkspaceStore(directory), new RulesetWorkspaceCodecResolver([CreateCodec()]), new WorkspaceImportRulesetDetector());

    private static void AssertHloDecimalProjection(WorkspaceService service, OwnerScope owner, CharacterWorkspaceId id)
    {
        Assert.IsTrue(service.Validate(owner, id)!.IsValid);
        CharacterFileSummary summary = service.GetSummary(owner, id)!;
        Assert.AreEqual(3400.50m, summary.Nuyen);
        Assert.AreEqual(12m, summary.Karma);
        Assert.AreEqual("Human", summary.Metatype);
        Assert.AreEqual("2026.07", summary.CreatedVersion);
        Assert.AreEqual("6.5.0", summary.AppVersion);
        Assert.IsTrue(summary.Created);
        CharacterProgressSection progress = (CharacterProgressSection)service.GetSection(owner, id, "progress")!;
        Assert.AreEqual(3400.50m, progress.Nuyen);
        Assert.AreEqual(12m, progress.Karma);
        Assert.AreEqual(5.70125m, progress.TotalEssence);
    }

    [DataTestMethod]
    [DataRow("de-AT")]
    [DataRow("en-US")]
    public void Legacy_json_label_preserves_invariant_decimal_xml_and_progress(string culture)
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            Sr6WorkspaceCodec codec = CreateCodec();
            string xml = CanonicalXml.Replace("<nuyen>2750</nuyen>", "<nuyen>3400.50</nuyen>", StringComparison.Ordinal)
                .Replace("</character>", "<gameedition>SR6</gameedition><startingnuyen>100.25</startingnuyen><totaless>5.70125</totaless></character>", StringComparison.Ordinal);
            WorkspacePayloadEnvelope envelope = new("sr6", 1, Sr6WorkspaceCodec.Sr6PayloadKind, xml);
            Assert.IsTrue(codec.Validate(envelope).IsValid);
            Assert.AreEqual(3400.50m, codec.ParseSummary(envelope).Nuyen);
            CharacterProgressSection progress = (CharacterProgressSection)codec.ParseSection("progress", envelope);
            Assert.AreEqual(3400.50m, progress.Nuyen);
            Assert.AreEqual(100.25m, progress.StartingNuyen);
            Assert.AreEqual(5.70125m, progress.TotalEssence);
            Assert.AreEqual(progress, (CharacterProgressSection)codec.ParseSection("karmasummary", envelope));
            Assert.AreEqual(progress, codec.BuildExportBundle(envelope).Progress);
            WorkspaceDownloadReceipt download = codec.BuildDownload(new("legacy-decimal"), envelope, WorkspaceDocumentFormat.Json);
            Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, download.Format);
            CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(xml), Convert.FromBase64String(download.ContentBase64));
            Assert.AreEqual(xml, envelope.Payload);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [DataTestMethod]
    [DataRow("12.5")]
    [DataRow("2147483648")]
    public void Native_unsupported_karma_has_a_specific_validation_diagnostic(string karma)
    {
        string xml = CanonicalXml.Replace("<karma>11</karma>", $"<karma>{karma}</karma>", StringComparison.Ordinal);
        WorkspacePayloadEnvelope envelope = new("sr6", 1, Sr6WorkspaceCodec.Sr6PayloadKind, xml);
        CharacterValidationResult result = CreateCodec().Validate(envelope);
        Assert.IsFalse(result.IsValid);
        Assert.AreEqual("UnsupportedKarma", result.Issues[0].Code);
        Assert.AreEqual("/character/karma", result.Issues[0].Path);
        StringAssert.Contains(result.Issues[0].Message, "whole number");
        Assert.AreEqual(xml, envelope.Payload);
    }

    [DataTestMethod]
    [DataRow("totaless", "bad")]
    [DataRow("startingnuyen", "")]
    [DataRow("totaless", "1e-100")]
    [DataRow("startingnuyen", "1.123456789012345678901234567891")]
    public void Native_invalid_progress_is_refused_before_export(string field, string value)
    {
        string xml = CanonicalXml.Replace("</character>", $"<{field}>{value}</{field}></character>", StringComparison.Ordinal);
        WorkspacePayloadEnvelope envelope = new("sr6", 1, Sr6WorkspaceCodec.Sr6PayloadKind, xml);
        Sr6WorkspaceCodec codec = CreateCodec();
        CharacterValidationResult result = codec.Validate(envelope);
        Assert.IsFalse(result.IsValid);
        Assert.AreEqual($"/character/{field}", result.Issues[0].Path);
        foreach (string section in new[] { "progress", "karmasummary" })
            Assert.ThrowsExactly<System.Xml.XmlException>(() => codec.ParseSection(section, envelope));
    }

    [DataTestMethod]
    [DataRow("1e-100")]
    [DataRow("1.123456789012345678901234567891")]
    [DataRow("3400,50")]
    [DataRow("bad")]
    [DataRow("")]
    [DataRow(" ")]
    public void Native_malformed_nuyen_is_diagnosed_instead_of_projected_as_zero(string nuyen)
    {
        string xml = CanonicalXml.Replace("<nuyen>2750</nuyen>", $"<nuyen>{nuyen}</nuyen>", StringComparison.Ordinal);
        WorkspacePayloadEnvelope envelope = new("sr6", 1, Sr6WorkspaceCodec.Sr6PayloadKind, xml);
        Sr6WorkspaceCodec codec = CreateCodec();
        Assert.IsFalse(codec.Validate(envelope).IsValid);
        System.Xml.XmlException error = Assert.ThrowsExactly<System.Xml.XmlException>(() => codec.ParseSection("progress", envelope));
        StringAssert.Contains(error.Message, "/character/nuyen");
    }

    [TestMethod]
    public void Legacy_json_label_recovers_only_valid_explicit_sr6_xml_as_native_download()
    {
        Sr6WorkspaceCodec codec = CreateCodec();
        string xml = CanonicalXml.Replace("</character>",
            "<gameedition>SR6</gameedition><extension>Keep this</extension></character>", StringComparison.Ordinal);
        WorkspacePayloadEnvelope envelope = new("sr6", 1, Sr6WorkspaceCodec.Sr6PayloadKind, xml);

        WorkspaceDownloadReceipt download = codec.BuildDownload(new("legacy-sr6"), envelope, WorkspaceDocumentFormat.Json);

        Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, download.Format);
        Assert.AreEqual("legacy-sr6.chum6", download.FileName);
        Assert.AreEqual("sr6", download.RulesetId);
        Assert.AreEqual(xml.Length, download.DocumentLength);
        Assert.AreEqual(xml, Encoding.UTF8.GetString(Convert.FromBase64String(download.ContentBase64)));
        Assert.IsTrue(codec.Validate(envelope).IsValid);
    }

    [DataTestMethod]
    [DataRow("malformed-xml")]
    [DataRow("raw-json")]
    [DataRow("missing-metatype")]
    [DataRow("missing-version")]
    [DataRow("fractional-karma")]
    [DataRow("malformed-nuyen")]
    [DataRow("missing-edition")]
    [DataRow("sr4-edition")]
    [DataRow("sr5-edition")]
    [DataRow("unsupported-edition")]
    [DataRow("duplicate-edition")]
    [DataRow("conflicting-edition")]
    [DataRow("nested-edition")]
    [DataRow("namespaced-root")]
    [DataRow("wrong-root")]
    [DataRow("dtd")]
    [DataRow("wrong-envelope-edition")]
    [DataRow("wrong-payload-kind")]
    [DataRow("wrong-schema")]
    public void Legacy_json_label_rejects_noncanonical_payloads_and_envelopes(string fault)
    {
        Sr6WorkspaceCodec codec = CreateCodec();
        const string edition = "<gameedition>SR6</gameedition>";
        string xml = CanonicalXml.Replace("</character>", edition + "</character>", StringComparison.Ordinal);
        WorkspacePayloadEnvelope envelope = new("sr6", 1, Sr6WorkspaceCodec.Sr6PayloadKind, xml);
        envelope = fault switch
        {
            "malformed-xml" => envelope with { Payload = "<character>" },
            "raw-json" => envelope with { Payload = """
                {"metadata":{"gameCode":"SR6","gameName":"Shadowrun Sixth World"},
                 "actors":{"actor_1":{"name":"JSON Runner","gameValues":{"metatype":"Human","buildMethod":"Priority"},"items":{}}}}
                """ },
            "missing-metatype" => envelope with { Payload = xml.Replace("<metatype>Human</metatype>", "", StringComparison.Ordinal) },
            "missing-version" => envelope with { Payload = xml.Replace("<createdversion>1.0</createdversion>", "", StringComparison.Ordinal) },
            "fractional-karma" => envelope with { Payload = xml.Replace("<karma>11</karma>", "<karma>11.5</karma>", StringComparison.Ordinal) },
            "malformed-nuyen" => envelope with { Payload = xml.Replace("<nuyen>2750</nuyen>", "<nuyen>3400,50</nuyen>", StringComparison.Ordinal) },
            "missing-edition" => envelope with { Payload = CanonicalXml },
            "sr4-edition" => envelope with { Payload = xml.Replace(edition, "<gameedition>SR4</gameedition>", StringComparison.Ordinal) },
            "sr5-edition" => envelope with { Payload = xml.Replace(edition, "<gameedition>SR5</gameedition>", StringComparison.Ordinal) },
            "unsupported-edition" => envelope with { Payload = xml.Replace(edition, "<gameedition>unknown</gameedition>", StringComparison.Ordinal) },
            "duplicate-edition" => envelope with { Payload = xml.Replace(edition, edition + edition, StringComparison.Ordinal) },
            "conflicting-edition" => envelope with { Payload = xml.Replace(edition, edition + "<edition>SR5</edition>", StringComparison.Ordinal) },
            "nested-edition" => envelope with { Payload = xml.Replace(edition, "<gameedition><value>SR6</value></gameedition>", StringComparison.Ordinal) },
            "namespaced-root" => envelope with { Payload = xml.Replace("<character>", "<character xmlns=\"urn:foreign\">", StringComparison.Ordinal) },
            "wrong-root" => envelope with { Payload = xml.Replace("character>", "not-character>", StringComparison.Ordinal) },
            "dtd" => envelope with { Payload = "<!DOCTYPE character [<!ENTITY edition 'SR6'>]>" + xml },
            "wrong-envelope-edition" => envelope with { RulesetId = RulesetDefaults.Sr5 },
            "wrong-payload-kind" => envelope with { PayloadKind = "sr5/chum5-xml" },
            "wrong-schema" => envelope with { SchemaVersion = 2 },
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            codec.BuildDownload(new("refused-legacy"), envelope, WorkspaceDocumentFormat.Json));
    }
}
