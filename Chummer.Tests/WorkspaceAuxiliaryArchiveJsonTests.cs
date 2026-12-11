using System.Text.Json;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class WorkspaceAuxiliaryArchiveJsonTests
{
    [TestMethod]
    public void Present_archives_preserve_default_wire_bytes_for_all_nested_sections()
    {
        // These are wire-contract fixtures, not accepted character histories.
        // Store validation remains responsible for rejecting nested archives and
        // incomplete receipts; the converter must preserve them for that check.
        string[] children =
        [
            "{}",
            """{"CharacterCreationFoundationDraft":null,"future":{"text":"Zoë 東京 😀 <>&","n":1.0,"nil":null}}""",
            """{"CharacterCareerReputationReceipts":[{"Command":null,"Quote":null,"CommandDigest":"command","CommittedWorkspaceRevision":7,"CharacterPayloadDigestAfter":"after","PreviousReceiptDigest":"previous","ReceiptDigest":"receipt"}]}""",
            """{"Sr6CreationFoundationDecisions":[{"Schema":"fixture","Command":null,"Preview":null,"CommittedContentRevision":7,"DecisionDigest":"decision"}]}""",
            """{"CharacterCreationFinalizationArchive":{"State":{"future":[true,null,"preserved"]}}}""",
            """{"Sr6CreationFinalizationArchive":{"OriginalDocument":{"Content":"<character/>"},"OriginalState":{"future":"nested"},"Review":null,"Receipt":null}}"""
        ];
        foreach (string child in children)
        {
            var state = JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>(child)!;
            WorkspaceDocumentAuxiliaryState[] roots =
            [
                new(CharacterCreationFinalizationArchive: new(state)),
                new(Sr6CreationFinalizationArchive: new(new("<character/>"), state, null!, null!))
            ];
            foreach (var root in roots)
            {
                string expected = JsonSerializer.Serialize(root);
                var captured = WorkspaceDocumentAuxiliaryStateJsonConverter.CaptureAuxiliaryState(root);
                Assert.AreEqual(expected, captured.GetRawText());
                var restored = WorkspaceDocumentAuxiliaryStateJsonConverter.RestoreAuxiliaryState(captured);
                Assert.AreEqual(expected, JsonSerializer.Serialize(restored));
                Assert.AreEqual(expected, WorkspaceDocumentAuxiliaryStateJsonConverter.CaptureAuxiliaryState(restored).GetRawText());
            }
        }
    }

    [TestMethod]
    public void Archive_metadata_reuse_never_reuses_mutable_saved_values()
    {
        var state = JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>("""{"future":{"value":"before"}}""")!;
        var root = new WorkspaceDocumentAuxiliaryState(CharacterCreationFinalizationArchive: new(state));
        var before = WorkspaceDocumentAuxiliaryStateJsonConverter.CaptureAuxiliaryState(root);
        var first = WorkspaceDocumentAuxiliaryStateJsonConverter.RestoreAuxiliaryState(before);
        var second = WorkspaceDocumentAuxiliaryStateJsonConverter.RestoreAuxiliaryState(before);
        Assert.AreNotSame(first.CharacterCreationFinalizationArchive!.State.ExtensionData,
            second.CharacterCreationFinalizationArchive!.State.ExtensionData);
        using var changed = JsonDocument.Parse("""{"value":"after"}""");
        first.CharacterCreationFinalizationArchive.State.ExtensionData!["future"] = changed.RootElement.Clone();
        Assert.AreNotEqual(before.GetRawText(), WorkspaceDocumentAuxiliaryStateJsonConverter.CaptureAuxiliaryState(first).GetRawText());
        Assert.AreEqual(before.GetRawText(), WorkspaceDocumentAuxiliaryStateJsonConverter.CaptureAuxiliaryState(second).GetRawText());
        Parallel.For(0, 4, _ =>
        {
            Assert.AreEqual(JsonSerializer.Serialize(first),
                WorkspaceDocumentAuxiliaryStateJsonConverter.CaptureAuxiliaryState(first).GetRawText());
            Assert.AreEqual(JsonSerializer.Serialize(second),
                WorkspaceDocumentAuxiliaryStateJsonConverter.CaptureAuxiliaryState(second).GetRawText());
        });
    }

    [TestMethod]
    public void Present_malformed_archive_children_are_still_read_and_rejected()
    {
        foreach (string json in new[]
        {
            """{"CharacterCreationFinalizationArchive":{"State":[]}}""",
            """{"CharacterCreationFinalizationArchive":{"State":{"CharacterCareerReputationReceipts":{}}}}""",
            """{"CharacterCreationFinalizationArchive":{"State":{"Sr6CreationFoundationDecisions":"invalid"}}}""",
            """{"Sr6CreationFinalizationArchive":{"OriginalState":{"WorkspaceWizardReceipts":{}}}}"""
        })
        {
            using var input = JsonDocument.Parse(json);
            Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>(json));
            Assert.ThrowsExactly<JsonException>(() => WorkspaceDocumentAuxiliaryStateJsonConverter.RestoreAuxiliaryState(input.RootElement));
        }
    }
}
