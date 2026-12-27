using System.Text.Json;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void LocalCaptureStoreProjection_same_store_confirm_reuses_until_publication_and_reopens_independently(bool orderedHistory)
    {
        using var context = DisplayReceiptHistoryContext4975(orderedHistory);
        var creationWrites = new ArchiveWrites4807(context, () => { });
        var writes = new LocalCaptureStoreProjectionWrites(creationWrites);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = CompleteDisplayReceiptHistory4975(context, store, creationWrites, orderedHistory);
        var completed = store.Get(context.WorkspaceId);
        Assert.IsTrue(completed.Success);
        var original = completed.Value!;
        var before = PersistedBytes925(context);
        var bridge = new WorkspaceRoamingRuleEnvironmentBridge(store, prepared.Owners, context.Resolver, context.Queries);
        using var exported = bridge.Export(prepared.Owners.Capture(), context.WorkspaceId);
        AssertPersistedBytes925(context, before);

        string phase = "review";
        var replayPhases = new List<string>();
        var validationPhases = new List<string>();
        // The existing listener observes actual ProjectSelected entry and store
        // auxiliary validation, on this synchronous test's thread only.
        using var listener = CompletionReadbackListener5035(() => true,
            () => replayPhases.Add(phase), () => validationPhases.Add(phase));
        using var review = bridge.ReviewLocalCapture(prepared.Owners.Capture(), exported);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome);
        Assert.AreEqual(2, replayPhases.Count,
            "Review must calculate its incoming archive and independently validate the existing target.");
        AssertPersistedBytes925(context, before);

        int flushed = 0, replaced = 0, replaysAtFlush = -1, replaysAtReplace = -1;
        writes.Capture = (stage, targetPath, _) =>
        {
            if (targetPath != Record418(context)) return;
            if (stage == FileWorkspaceStoreFaultStage.AfterTempFileFlushed)
            {
                ++flushed;
                replaysAtFlush = replayPhases.Count;
                phase = "publishing";
            }
            if (stage == FileWorkspaceStoreFaultStage.AfterTargetReplaced)
            {
                ++replaced;
                replaysAtReplace = replayPhases.Count;
                phase = "postcommit";
            }
        };
        phase = "confirm";
        var captured = bridge.ConfirmLocalCapture(review);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, captured.Outcome);
        Assert.IsFalse(captured.ReopenRequired, "Confirmation must complete its independent durable readback.");
        Assert.IsNotNull(captured.Receipt);
        Assert.IsNotNull(captured.Target);
        Assert.AreEqual(review.OperationId, captured.Receipt.OperationId);
        Assert.AreEqual(review.AdmissionDigest, captured.Receipt.AdmissionDigest);
        Assert.AreEqual(1, flushed);
        Assert.AreEqual(1, replaced);
        Assert.AreEqual(3, replaysAtFlush,
            "Confirm must earn one new projection, then lend it to the first target read and write validators.");
        Assert.AreEqual(replaysAtFlush, replaysAtReplace,
            "The final target and current-environment checks must not replay while publishing.");
        CollectionAssert.AreEqual(new[] { "review", "review", "confirm", "postcommit" },
            replayPhases.ToArray(), "Postcommit must calculate once independently of Confirm, even with both validators.");
        CollectionAssert.AreEqual(new[] { "review", "confirm", "publishing", "postcommit" },
            validationPhases.ToArray(), "Both target reads must still perform fresh auxiliary validation.");
        Assert.AreEqual(original.ContentRevision, captured.Target.ContentRevision);
        Assert.AreEqual(original.SavedRevision, captured.Target.SavedRevision);
        Assert.AreNotEqual(original.LocalHistory!.IncarnationId, captured.Target.IncarnationId);
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);

        var committed = PersistedBytes925(context);
        phase = "reopen";
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var reopened = cold.InspectPrivateClosureRestoreTarget(prepared.Owners.Current, context.WorkspaceId);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, reopened.Result.Outcome);
        Assert.IsTrue(reopened.HasCurrentEnvironment);
        Assert.AreEqual(captured.Target, reopened.Result.Target);
        Assert.AreEqual(exported.Snapshot.RuleEnvironment.Binding, reopened.Binding);
        Assert.IsNotNull(reopened.Snapshot);
        Assert.AreEqual(JsonSerializer.Serialize(original.Document),
            JsonSerializer.Serialize(reopened.Snapshot.Workspace.Document),
            "Local capture must preserve the real completed character, archive, receipt and campaign authority.");
        Assert.AreEqual(original.LastUpdatedUtc, reopened.Snapshot.Workspace.LastUpdatedUtc);
        CollectionAssert.AreEqual(new[] { "review", "review", "confirm", "postcommit", "reopen" },
            replayPhases.ToArray(), "A fresh store cannot inherit the confirmation's calculation.");
        CollectionAssert.AreEqual(new[] { "review", "confirm", "publishing", "postcommit", "reopen" },
            validationPhases.ToArray());
        Assert.AreEqual(1, flushed);
        Assert.AreEqual(1, replaced);
        creationWrites.AssertSingleSaveAttempt(prepared);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    public void LocalCaptureStoreProjection_late_retained_input_change_refuses_before_target_replacement()
    {
        using var context = DisplayReceiptHistoryContext4975(false);
        var creationWrites = new ArchiveWrites4807(context, () => { });
        var writes = new LocalCaptureStoreProjectionWrites(creationWrites);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = CompleteDisplayReceiptHistory4975(context, store, creationWrites);
        var before = PersistedBytes925(context);
        var bridge = new WorkspaceRoamingRuleEnvironmentBridge(store, prepared.Owners, context.Resolver, context.Queries);
        using var exported = bridge.Export(prepared.Owners.Capture(), context.WorkspaceId);
        using var review = bridge.ReviewLocalCapture(prepared.Owners.Capture(), exported);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome);
        AssertPersistedBytes925(context, before);

        string sourcePath = DisplaySource4975(context, prepared);
        byte[] source = File.ReadAllBytes(sourcePath), changed = source.ToArray();
        changed[^1] ^= 1;
        DateTime sourceTime = File.GetLastWriteTimeUtc(sourcePath);
        int replays = 0, flushed = 0, replaced = 0, changedInputs = 0, replaysAtFlush = -1;
        var stagedCaptures = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var listener = CompletionReadbackListener5035(() => true, () => ++replays, () => { });
        writes.Capture = (stage, targetPath, tempPath) =>
        {
            if (targetPath != Record418(context))
            {
                if (stage == FileWorkspaceStoreFaultStage.AfterTempFileFlushed)
                    stagedCaptures.Add(Path.GetRelativePath(Path.Combine(context.Directory, "workspaces"), targetPath),
                        File.ReadAllBytes(tempPath));
                return;
            }
            if (stage == FileWorkspaceStoreFaultStage.AfterTargetReplaced) ++replaced;
            if (stage != FileWorkspaceStoreFaultStage.AfterTempFileFlushed) return;
            ++flushed;
            replaysAtFlush = replays;
            // The incoming sources have already been copied to the proposed new
            // incarnation. Change the OLD target's real archive after the first
            // target read, preserving length and timestamp to require a byte check.
            File.WriteAllBytes(sourcePath, changed);
            File.SetLastWriteTimeUtc(sourcePath, sourceTime);
            ++changedInputs;
        };

        try
        {
            var refused = bridge.ConfirmLocalCapture(review);
            Assert.AreEqual(1, changedInputs, "The actual runner flush hook must perform the late mutation.");
            Assert.AreEqual(1, flushed);
            Assert.AreEqual(0, replaced, "A projection earned before staging must not authorize the changed target.");
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Conflict, refused.Outcome);
            Assert.IsNull(refused.Receipt);
            CollectionAssert.AreEqual(new[] { "continuation-final-fence-rejected" }, refused.Blockers!.ToArray());
            Assert.AreEqual(1, replaysAtFlush);
            Assert.AreEqual(1, replays, "The changed target must be refused without replaying or publishing.");
            Assert.AreEqual(source.LongLength, new FileInfo(sourcePath).Length);
            Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
            CollectionAssert.AreEqual(changed, File.ReadAllBytes(sourcePath));
        }
        finally
        {
            File.WriteAllBytes(sourcePath, source);
            File.SetLastWriteTimeUtc(sourcePath, sourceTime);
        }

        // Retaining immutable captures precedes record publication. On refusal,
        // allow exactly those observed sidecars; every prior byte must survive.
        Assert.AreEqual(exported.Snapshot.RuleEnvironment.Binding.ArchiveCount, stagedCaptures.Count);
        foreach (var pair in stagedCaptures)
        {
            Assert.IsTrue(pair.Key.EndsWith(".bin", StringComparison.Ordinal));
            Assert.IsFalse(before.ContainsKey(pair.Key));
            before.Add(pair.Key, pair.Value);
        }
        AssertPersistedBytes925(context, before);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.ReviewConsumed, bridge.ConfirmLocalCapture(review).Outcome,
            "Restoring the private bytes cannot revive the consumed confirmation.");
        Assert.AreEqual(1, replays);
        Assert.AreEqual(1, flushed);
        Assert.AreEqual(0, replaced);
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var restored = cold.InspectPrivateClosureRestoreTarget(prepared.Owners.Current, context.WorkspaceId);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, restored.Result.Outcome);
        Assert.AreEqual(review.Result.Target, restored.Result.Target);
        Assert.IsFalse(restored.HasCurrentEnvironment);
        Assert.IsNull(restored.Binding);
        Assert.AreEqual(2, replays, "A new ordinary target read must replay the restored genuine archive.");
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        creationWrites.AssertSingleSaveAttempt(prepared);
        AssertPersistedBytes925(context, before);
    }

    private sealed class LocalCaptureStoreProjectionWrites(ArchiveWrites4807 creation) : IFileWorkspaceStoreFaultInjector
    {
        internal Action<FileWorkspaceStoreFaultStage, string, string>? Capture { get; set; }

        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            if (Capture is { } capture) capture(stage, targetPath, tempPath);
            else creation.OnStage(stage, targetPath, tempPath);
        }
    }
}
