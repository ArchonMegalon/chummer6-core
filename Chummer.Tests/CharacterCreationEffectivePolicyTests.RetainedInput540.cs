using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void SourceHistory540_Retained_inputs_reconstruct_without_rewriting_history()
    {
        using var fixture = OpenCompletionHistory("history540", "CHUMMER_V1_HISTORY540_REPLAY");
        var baseline = Read540(fixture, ReplayPin540("BASELINE_DIGEST", BaselineDigest540));
        var original = Original540(baseline["original.json"]);
        var inputs = JsonSerializer.Deserialize<CharacterCreationCompletionReviewInputs>(baseline["inputs.json"])!;
        var request = JsonSerializer.Deserialize<CharacterCreationCompletionReviewRequest>(baseline["request.json"])!;
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
            baseline["sources.bin"], request.RuleSourceCaptureDigest!, out var capture));
        var historical = capture!.CreateExecutionResolution(request.RuleSourceExecutionSchema!);
        Assert.IsNotNull(historical);
        var prerequisite = original.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!;
        Assert.IsTrue(historical.BindRetainedPrerequisite(prerequisite));
        Assert.IsFalse(historical.BindRetainedPrerequisite(prerequisite), "Historical interpretation is selected once.");
        Assert.IsFalse(historical.EnablePrePurchaseInputReconstruction(), "An observed interpretation cannot be switched.");
        Assert.IsFalse(historical.EnableCurrentEnvironmentSourceSemantics(
            CurrentCharacterRuleSourceSemantics.ProfileV1, CurrentCharacterRuleSourceSemantics.FingerprintV1));
        var fresh = capture.CreateExecutionResolution(request.RuleSourceExecutionSchema!);
        Assert.IsNotNull(fresh);
        Assert.IsFalse(fresh.BindRetainedPrerequisite(prerequisite with
        {
            AuthorityDigest = CharacterCreationFinalizationDigest.ComputeUtf8("foreign prerequisite")
        }));
        var execution = new CharacterCreationRuleSourceExecutionContext(capture!,
            new XmlCharacterFileQueries(new CharacterFileService()));

        var loaded = execution.Resolve(original, request, default);
        Assert.IsNotNull(loaded, "Reconstruct the original inputs from the genuine retained source capture.");
        Equal540(JsonSerializer.SerializeToUtf8Bytes(inputs), JsonSerializer.SerializeToUtf8Bytes(loaded.Inputs),
            "reconstructed full inputs");
        Equal540(baseline["original.json"], JsonSerializer.SerializeToUtf8Bytes(original), "original unchanged");
        foreach (var row in baseline) Equal540(row.Value, fixture.Read(row.Key), row.Key + " unchanged");
    }

    [TestMethod]
    public void SourceHistory540_Retained_inputs_reject_changed_source_receipt_workspace_and_revision()
    {
        using var fixture = OpenCompletionHistory("history540", "CHUMMER_V1_HISTORY540_REPLAY");
        var baseline = Read540(fixture, ReplayPin540("BASELINE_DIGEST", BaselineDigest540));
        var original = Original540(baseline["original.json"]);
        var request = JsonSerializer.Deserialize<CharacterCreationCompletionReviewRequest>(baseline["request.json"])!;
        byte[] changedSources = baseline["sources.bin"].ToArray();
        changedSources[changedSources.Length / 2] ^= 1;
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
            changedSources, request.RuleSourceCaptureDigest!, out _), "Changed retained bytes cannot use the pinned capture digest.");
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
            baseline["sources.bin"], request.RuleSourceCaptureDigest!, out var validCapture));
        var digestControl = new CharacterCreationRuleSourceExecutionContext(validCapture!,
            new XmlCharacterFileQueries(new CharacterFileService()));
        Assert.IsNull(digestControl.Resolve(original, request with
        {
            InputsSnapshotDigest = CharacterCreationFinalizationDigest.ComputeUtf8("foreign full inputs")
        }, default), "Neither historical compiler can waive the original full-input digest.");
        var auxiliary = original.Document.AuxiliaryState;
        var receipt = auxiliary.CharacterCreationQualitiesReceipts!.Single();
        var mismatchedReceipt = original with
        {
            Document = original.Document with
            {
                State = original.Document.State with
                {
                    AuxiliaryState = auxiliary with
                    {
                        CharacterCreationQualitiesReceipts = [receipt with
                        {
                            AuthorityDigest = CharacterCreationFinalizationDigest.ComputeUtf8("foreign authority")
                        }]
                    }
                }
            }
        };
        foreach (var (name, changed) in new (string, WorkspaceStoredDocument)[]
        {
            ("mismatched quality receipt", mismatchedReceipt),
            ("foreign workspace", original with { Id = new CharacterWorkspaceId("foreign-history540") }),
            ("rolled-back revision", original with { ContentRevision = receipt.PreviousContentRevision,
                SavedRevision = receipt.PreviousSavedRevision })
        })
        {
            Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
                baseline["sources.bin"], request.RuleSourceCaptureDigest!, out var capture));
            var execution = new CharacterCreationRuleSourceExecutionContext(capture!,
                new XmlCharacterFileQueries(new CharacterFileService()));
            Assert.IsNull(execution.Resolve(changed, request, default), name);
        }
        Equal540(baseline["original.json"], JsonSerializer.SerializeToUtf8Bytes(original), "original unchanged");
        foreach (var row in baseline) Equal540(row.Value, fixture.Read(row.Key), row.Key + " unchanged");
    }
}
