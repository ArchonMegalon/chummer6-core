#nullable enable annotations

using System;
using System.Text;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public partial class Sr6WorkspaceCodecTests
{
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
