#nullable enable
using System;
using System.IO;
using System.Text;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Rulesets.Sr4;
using Chummer.Rulesets.Sr5;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class Sr5WorkspaceCodecTests
{
    [TestMethod]
    [DataRow("none")]
    [DataRow("unspecified")]
    [DataRow("utf-8")]
    [DataRow("UTF-8")]
    [DataRow("utf-16")]
    [DataRow("utf-16BE")]
    [DataRow("utf-32")]
    public void Build_download_reopens_unicode_xml_without_changing_payload(string declaration)
    {
        string prefix = declaration switch
        {
            "none" => string.Empty,
            "unspecified" => "<?xml version='1.0'?>\r\n",
            _ => $"<?xml version='1.0' encoding='{declaration}' standalone='yes'?>\r\n"
        };
        AssertDownloadRoundTrip(prefix + """
            <?xml-stylesheet type="text/xsl" href="sheet.xsl"?>
            <!-- Preserve comments, spacing, unknown extensions and source metadata. -->
            <character custom="retained">
              <name>Grüße 東京 🐉</name>
              <notes><![CDATA[Literal utf-8 and utf-16; <tags> & accents é]]></notes>
              <retainedsources><source fingerprint="synthetic-identity" enabled="true" /></retainedsources>
              <extension xml:space="preserve">  α &amp; β  </extension>
            </character>
            """);
    }

    [TestMethod]
    [DataRow("iso-8859-1")]
    [DataRow("us-ascii")]
    public void Build_download_preserves_supported_alternate_declarations(string declaration)
    {
        string name = declaration == "iso-8859-1" ? "Grüße café" : "Runner";
        AssertDownloadRoundTrip(
            $"<?xml version=\"1.0\" encoding=\"{declaration}\"?><character><name>{name}</name></character>");
    }

    [TestMethod]
    public void Build_download_does_not_replace_unrepresentable_characters()
    {
        const string xml = "<?xml version='1.0' encoding='us-ascii'?><character><name>東京</name></character>";
        foreach (var (codec, _) in NativeCodecs())
        {
            var envelope = codec.WrapImport(codec.RulesetId, new WorkspaceImportDocument(xml, codec.RulesetId));
            Assert.ThrowsExactly<EncoderFallbackException>(() => codec.BuildDownload(
                new CharacterWorkspaceId("encoding-regression"), envelope, WorkspaceDocumentFormat.NativeXml));
        }
    }

    [TestMethod]
    public void Build_download_preserves_utf8_bom_import_semantics()
    {
        AssertDownloadRoundTrip("\uFEFF<?xml version='1.0' encoding='utf-16'?><character><name>é</name></character>");
    }

    private static void AssertDownloadRoundTrip(string input)
    {
        foreach (var (codec, suffix) in NativeCodecs())
            AssertDownloadRoundTrip(codec, suffix, input);
    }

    private static (IRulesetWorkspaceCodec Codec, string Suffix)[] NativeCodecs() =>
    [
        (new Sr5WorkspaceCodec(null!, null!, null!), ".chum5"),
        (new Sr4WorkspaceCodec(null!, null!, null!), ".chum4"),
        (new Sr6WorkspaceCodec(null!, null!, null!), ".chum6")
    ];

    private static void AssertDownloadRoundTrip(IRulesetWorkspaceCodec codec, string suffix, string input)
    {
        WorkspacePayloadEnvelope envelope = codec.WrapImport(
            codec.RulesetId, new WorkspaceImportDocument(input, codec.RulesetId));
        string expected = input.TrimStart('\uFEFF');
        CharacterWorkspaceId id = new("encoding-regression");
        WorkspaceDownloadReceipt receipt = codec.BuildDownload(id, envelope, WorkspaceDocumentFormat.NativeXml);
        byte[] bytes = Convert.FromBase64String(receipt.ContentBase64);
        string path = Path.Combine(Path.GetTempPath(), $"native-download-{Guid.NewGuid():N}{suffix}");
        try
        {
            File.WriteAllBytes(path, bytes);
            using (FileStream stream = File.OpenRead(path))
            {
                XDocument reopened = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
                Assert.IsTrue(XNode.DeepEquals(XDocument.Parse(expected, LoadOptions.PreserveWhitespace), reopened));
            }

            string encodingName = XDocument.Parse(expected).Declaration?.Encoding ?? "utf-8";
            string reopenedText;
            using (StreamReader reader = new(path, Encoding.GetEncoding(encodingName), detectEncodingFromByteOrderMarks: true))
            {
                reopenedText = reader.ReadToEnd();
            }

            WorkspacePayloadEnvelope imported = codec.WrapImport(
                codec.RulesetId, new WorkspaceImportDocument(reopenedText, codec.RulesetId));
            Assert.AreEqual(expected, imported.Payload);
            Assert.AreEqual(expected, envelope.Payload);
            Assert.AreEqual(expected.Length, receipt.DocumentLength);
            Assert.AreEqual("encoding-regression" + suffix, receipt.FileName);
            Assert.AreEqual(codec.RulesetId, receipt.RulesetId);
            Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, receipt.Format);
            Assert.AreEqual(id, receipt.Id);

            if (Encoding.GetEncoding(encodingName).CodePage == Encoding.UTF8.CodePage)
            {
                CollectionAssert.AreEqual(new UTF8Encoding(false, true).GetBytes(expected), bytes);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

}
