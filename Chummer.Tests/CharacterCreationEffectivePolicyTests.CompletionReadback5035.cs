using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow("auxiliary-validation")]
    [DataRow("workspace-open")]
    public void CompletionReadback5035_completed_display_cached_replay_still_checks_sources_after_validation(string stopOperation)
    {
        using var context = ReviewedApplyContext4637();
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = CompleteDisplayReceiptHistory4975(context, store, writes);
        var committed = PersistedBytes925(context);
        string sourcePath = DisplaySource4975(context, prepared);
        byte[] source = File.ReadAllBytes(sourcePath), changed = source.ToArray();
        changed[^1] ^= 1;
        DateTime sourceTime = File.GetLastWriteTimeUtc(sourcePath);
        int replays = 0, validations = 0, tamperWrites = 0;
        Activity? validatedOpen = null;
        void Tamper()
        {
            Assert.AreEqual(0, tamperWrites);
            Assert.AreEqual(1, replays, "The second read must use its observation's detached calculation.");
            Assert.AreEqual(2, validations, "Both owner leases must perform auxiliary validation before tampering.");
            File.WriteAllBytes(sourcePath, changed);
            File.SetLastWriteTimeUtc(sourcePath, sourceTime);
            tamperWrites++;
        }
        using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => validations++, activity =>
        {
            if (validations != 2 || tamperWrites != 0) return;
            if (stopOperation == "auxiliary-validation") Tamper();
            else
            {
                for (Activity? parent = activity.Parent; parent is not null; parent = parent.Parent)
                {
                    if (parent.OperationName != "workspace-open") continue;
                    validatedOpen = parent;
                    break;
                }
            }
        }, activity =>
        {
            if (stopOperation == "workspace-open" && tamperWrites == 0 && ReferenceEquals(activity, validatedOpen)) Tamper();
        });
        using var observation = BeginDisplayReceiptHistory4975(context, store, prepared.Owners);
        var first = DisplayLease4975(prepared.Owners, lease => observation.GetOverview(lease));
        Assert.IsTrue(first.Success, first.Error);
        Assert.AreEqual(1, replays);
        Assert.AreEqual(1, validations);
        try
        {
            var rejected = DisplayLease4975(prepared.Owners, lease => observation.GetWorkspace(lease));
            Assert.AreEqual(1, tamperWrites, $"The second read's {stopOperation} stop must change the retained bytes.");
            Assert.IsFalse(rejected.Success, "A reused calculation must not authorize sources changed after validation.");
            Assert.IsNull(rejected.Value, "The completed document and receipt must remain hidden.");
            Assert.AreEqual(1, replays);
            Assert.AreEqual(2, validations);
            Assert.AreEqual(source.LongLength, new FileInfo(sourcePath).Length);
            Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
            CollectionAssert.AreEqual(changed, File.ReadAllBytes(sourcePath));
        }
        finally
        {
            File.WriteAllBytes(sourcePath, source);
            File.SetLastWriteTimeUtc(sourcePath, sourceTime);
        }
        var stillRejected = DisplayLease4975(prepared.Owners, lease => observation.GetWorkspace(lease));
        Assert.IsFalse(stillRejected.Success, "Restored sources must not revive the refused observation.");
        Assert.IsNull(stillRejected.Value);
        Assert.AreEqual(1, replays);
        Assert.AreEqual(2, validations);
        using var fresh = BeginDisplayReceiptHistory4975(context, store, prepared.Owners);
        var restored = DisplayLease4975(prepared.Owners, lease => fresh.GetWorkspace(lease));
        Assert.IsTrue(restored.Success, restored.Error);
        Assert.AreEqual(JsonSerializer.Serialize(first.Value!.Workspace.Document), JsonSerializer.Serialize(restored.Value!.Document));
        Assert.AreEqual(2, replays);
        Assert.AreEqual(3, validations);
        writes.AssertSingleSaveAttempt(prepared);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    public void CompletionReadback5035_verified_save_acknowledges_without_historical_replay_then_cold_read_replays_once()
    {
        using var verifiedReads = CharacterCreationCompletionCost3340.BeginVerifiedArchiveReads4807();
        using var context = ReviewedApplyContext4637();
        AssertArchiveQueryGate4846(context.Queries, expectedStateless: true);
        var writes = new ArchiveWrites4807(context, () => { });
        bool afterRename = false;
        var boundary = new CompletionReadbackBoundary5035(context, writes, () => afterRename = true);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, boundary);
        var prepared = PrepareReviewedApply4637(context, store, writes.Workspace);
        _ = VerifiedArchive4807_Calculation(prepared);
        Assert.AreEqual(0, verifiedReads.SuccessfulReads, "Reviewed setup is not a verified Apply archive read.");
        int replays = 0, validations = 0;
        using var listener = CompletionReadbackListener5035(() => afterRename,
            () => replays++, () => validations++);

        var receipt = Success425(prepared.Service.ApplyReviewedWithCampaign(prepared.Owners.Capture(),
            prepared.Review, prepared.Command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));

        int verifiedReadsAtCommit = verifiedReads.SuccessfulReads;
        Assert.IsTrue(verifiedReadsAtCommit > 0, "Successful reviewed Apply must read its verified archive projection.");
        Assert.AreEqual(1, boundary.RunnerReplacements);
        Assert.AreEqual(0, replays, "Immediate acknowledgment must not replay the committed Complete archive.");
        Assert.AreEqual(1, validations, "Immediate acknowledgment must perform its ordinary auxiliary validation.");
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        writes.AssertSingleSaveAttempt(prepared);
        var committed = PersistedBytes925(context);
        Assert.AreEqual(JsonSerializer.Serialize(receipt),
            JsonSerializer.Serialize(CompletionReadbackPersistedReceipt5035(File.ReadAllBytes(Record418(context)))));

        int validationsBeforeColdRead = validations;
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var read = cold.Get(context.WorkspaceId);
        Assert.IsTrue(read.Success, read.Error);
        Assert.AreEqual(1, replays,
            "The first cold read must exercise the actual SelectedReplay activity exactly once.");
        Assert.AreEqual(verifiedReadsAtCommit, verifiedReads.SuccessfulReads,
            "Cold archive replay must not count as a verified Apply read.");
        Assert.AreEqual(validationsBeforeColdRead + 1, validations);
        AssertCompletionReadbackReceipt5035(read.Value!, receipt, prepared);
        writes.AssertSingleSaveAttempt(prepared);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    [DataRow("retained", false)]
    [DataRow("runner", false)]
    [DataRow("retained", true)]
    [DataRow("runner", true)]
    public void CompletionReadback5035_post_rename_tamper_cannot_acknowledge_from_memory_or_replay(string target, bool directStore)
    {
        using var context = ReviewedApplyContext4637();
        AssertArchiveQueryGate4846(context.Queries, expectedStateless: true);
        var writes = new ArchiveWrites4807(context, () => { });
        bool afterRename = false;
        string runnerPath = Record418(context);
        string? sourcePath = null, tamperedPath = null;
        byte[]? savedRunner = null, savedSource = null, original = null, changed = null;
        DateTime modified = default;
        int tamperWrites = 0;
        var boundary = new CompletionReadbackBoundary5035(context, writes, () =>
        {
            afterRename = true;
            savedRunner = File.ReadAllBytes(runnerPath);
            savedSource = File.ReadAllBytes(sourcePath!);
            tamperedPath = target == "retained" ? sourcePath! : runnerPath;
            original = target == "retained" ? savedSource : savedRunner;
            changed = original!.ToArray();
            // Change the actual published file, preserving length and timestamp.
            // An invalid JSON opening byte also catches a cached runner readback.
            changed[target == "retained" ? changed.Length - 1 : 0] ^= 1;
            modified = File.GetLastWriteTimeUtc(tamperedPath);
            File.WriteAllBytes(tamperedPath, changed);
            File.SetLastWriteTimeUtc(tamperedPath, modified);
            tamperWrites++;
        });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, boundary);
        var prepared = PrepareReviewedApply4637(context, store, writes.Workspace);
        string digest = prepared.Command.Proposal.RuleSourceCaptureDigest!;
        sourcePath = Path.Combine(context.Directory, "workspaces", ".retained-rule-sources",
            context.WorkspaceId.Value, prepared.Original.LocalHistory!.IncarnationId, digest[7..] + ".bin");
        int replays = 0, validations = 0;
        using var listener = CompletionReadbackListener5035(() => afterRename,
            () => replays++, () => validations++);
        try
        {
            var apply = CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply);
            if (!directStore) _ = VerifiedArchive4807_Calculation(prepared);
            var rejected = directStore
                ? store.CommitCompletion(prepared.Command, context.Resolver, context.Queries, apply)
                : prepared.Service.ApplyReviewedWithCampaign(prepared.Owners.Capture(), prepared.Review, prepared.Command, apply);

            Assert.AreEqual(1, boundary.RunnerReplacements);
            Assert.AreEqual(1, tamperWrites, "The post-rename hook must alter the published test file.");
            Assert.AreNotEqual(CharacterCreationFoundationOutcomes.Success, rejected.Outcome,
                "A remembered receipt must not acknowledge changed persisted bytes.");
            Assert.IsNull(rejected.Value, "An unverified completion receipt must remain hidden.");
            Assert.AreEqual(0, replays, "A denied immediate acknowledgment must not replay completion.");
            Assert.AreEqual(0, prepared.Owners.ActiveLeases);
            Assert.AreEqual(1, writes.Workspace.Flushed);
            Assert.AreEqual(original!.LongLength, new FileInfo(tamperedPath!).Length);
            Assert.AreEqual(modified, File.GetLastWriteTimeUtc(tamperedPath!));
            CollectionAssert.AreEqual(changed!, File.ReadAllBytes(tamperedPath!));
            CollectionAssert.AreEqual(target == "retained" ? savedRunner! : savedSource!,
                File.ReadAllBytes(target == "retained" ? runnerPath : sourcePath!));
        }
        finally
        {
            // Restore only the bytes this hook changed, even when an assertion fails.
            if (tamperedPath is not null && original is not null)
            {
                File.WriteAllBytes(tamperedPath, original);
                File.SetLastWriteTimeUtc(tamperedPath, modified);
            }
        }

        CollectionAssert.AreEqual(savedRunner!, File.ReadAllBytes(runnerPath));
        CollectionAssert.AreEqual(savedSource!, File.ReadAllBytes(sourcePath!));
        var committed = PersistedBytes925(context);
        var receipt = CompletionReadbackPersistedReceipt5035(savedRunner!);
        int validationsBeforeColdRead = validations;
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var restored = cold.Get(context.WorkspaceId);
        Assert.IsTrue(restored.Success, restored.Error);
        Assert.AreEqual(1, replays, "Restored durable bytes must recover through exactly one ordinary cold replay.");
        Assert.AreEqual(validationsBeforeColdRead + 1, validations);
        AssertCompletionReadbackReceipt5035(restored.Value!, receipt, prepared);
        writes.AssertSingleSaveAttempt(prepared);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    [DataRow("auxiliary-validation")]
    [DataRow("workspace-open")]
    public void CompletionReadback5035_retained_source_changed_after_immediate_auxiliary_validation_hides_receipt(string stopOperation)
    {
        using var context = ReviewedApplyContext4637();
        AssertArchiveQueryGate4846(context.Queries, expectedStateless: true);
        var writes = new ArchiveWrites4807(context, () => { });
        bool afterRename = false;
        string runnerPath = Record418(context);
        string? sourcePath = null;
        byte[]? savedRunner = null, savedSource = null, changed = null;
        Dictionary<string, byte[]>? committed = null;
        byte[] lockBytes = File.ReadAllBytes(runnerPath + ".lock");
        DateTime modified = default;
        var boundary = new CompletionReadbackBoundary5035(context, writes, () =>
        {
            afterRename = true;
            savedRunner = File.ReadAllBytes(runnerPath);
            savedSource = File.ReadAllBytes(sourcePath!);
            modified = File.GetLastWriteTimeUtc(sourcePath!);
            committed = CompletionReadbackSnapshot5035(context, lockBytes);
        });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, boundary);
        var prepared = PrepareReviewedApply4637(context, store, writes.Workspace);
        _ = VerifiedArchive4807_Calculation(prepared);
        string digest = prepared.Command.Proposal.RuleSourceCaptureDigest!;
        sourcePath = Path.Combine(context.Directory, "workspaces", ".retained-rule-sources",
            context.WorkspaceId.Value, prepared.Original.LocalHistory!.IncarnationId, digest[7..] + ".bin");
        int replays = 0, validations = 0, tamperWrites = 0, replaysAtTamper = -1;
        int validationStops = 0, matchedWorkspaceOpenStops = 0;
        Activity? validatedWorkspaceOpen = null;

        void TamperRetainedSource()
        {
            if (tamperWrites != 0) return;
            Assert.AreEqual(1, boundary.RunnerReplacements, "Tampering must follow exactly one committed replacement.");
            Assert.AreEqual(1, validations, "Tampering must target the immediate readback after auxiliary validation.");
            Assert.AreEqual(1, validationStops, "Auxiliary validation must have stopped before tampering.");
            replaysAtTamper = replays;
            changed = savedSource!.ToArray();
            changed[^1] ^= 1;
            File.WriteAllBytes(sourcePath, changed);
            File.SetLastWriteTimeUtc(sourcePath, modified);
            tamperWrites++;
        }

        using var listener = CompletionReadbackListener5035(() => afterRename && boundary.RunnerReplacements == 1,
            () => replays++, () => validations++, activity =>
            {
                if (tamperWrites != 0) return;
                validationStops++;
                if (stopOperation == "auxiliary-validation")
                {
                    TamperRetainedSource();
                    return;
                }

                // Match the workspace re-read containing this post-commit validation, never setup or another open.
                for (Activity? parent = activity.Parent; parent is not null; parent = parent.Parent)
                {
                    if (parent.OperationName != "workspace-open") continue;
                    validatedWorkspaceOpen = parent;
                    break;
                }
            }, activity =>
            {
                if (stopOperation != "workspace-open" || tamperWrites != 0
                    || !ReferenceEquals(activity, validatedWorkspaceOpen)) return;
                matchedWorkspaceOpenStops++;
                TamperRetainedSource();
            });
        try
        {
            var rejected = prepared.Service.ApplyReviewedWithCampaign(prepared.Owners.Capture(),
                prepared.Review, prepared.Command,
                CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply));

            Assert.AreEqual(1, boundary.RunnerReplacements);
            Assert.AreEqual(1, validations, "Tampering must follow the immediate readback's auxiliary validation.");
            Assert.AreEqual(1, validationStops);
            Assert.AreEqual(stopOperation == "workspace-open" ? 1 : 0, matchedWorkspaceOpenStops,
                "Only the workspace open containing the immediate auxiliary validation may trigger tampering.");
            Assert.AreEqual(1, tamperWrites, $"The {stopOperation} stop must change the retained test artifact.");
            Assert.AreEqual(0, replaysAtTamper, "The immediate validation must use the writer's verified observation.");
            Assert.AreEqual(0, replays, "Rejected immediate readback must not replay completion.");
            Assert.AreNotEqual(CharacterCreationFoundationOutcomes.Success, rejected.Outcome);
            Assert.IsNull(rejected.Value, "Changed retained inputs must hide the completion receipt.");
            Assert.AreEqual(0, prepared.Owners.ActiveLeases);
            Assert.AreEqual(1, writes.Workspace.Flushed);
            Assert.AreEqual(savedSource!.LongLength, new FileInfo(sourcePath).Length);
            Assert.AreEqual(modified, File.GetLastWriteTimeUtc(sourcePath));
            CollectionAssert.AreEqual(changed!, File.ReadAllBytes(sourcePath));
            CollectionAssert.AreEqual(savedRunner!, File.ReadAllBytes(runnerPath));
        }
        finally
        {
            // Restore only the test artifact changed by the listener.
            if (savedSource is not null)
            {
                File.WriteAllBytes(sourcePath, savedSource);
                File.SetLastWriteTimeUtc(sourcePath, modified);
            }
        }

        Assert.IsNotNull(committed, "The post-rename snapshot must complete before readback.");
        AssertPersistedBytes925(context, committed);
        int validationsBeforeColdRead = validations;
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var restored = cold.Get(context.WorkspaceId);
        Assert.IsTrue(restored.Success, restored.Error);
        Assert.AreEqual(1, replays, "Restored retained inputs must recover through ordinary cold replay.");
        Assert.AreEqual(validationsBeforeColdRead + 1, validations);
        AssertCompletionReadbackReceipt5035(restored.Value!, CompletionReadbackPersistedReceipt5035(savedRunner!), prepared);
        writes.AssertSingleSaveAttempt(prepared);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    public void CompletionReadback5035_equivalent_json_after_rename_reconciles_by_replay_without_republication()
    {
        using var context = ReviewedApplyContext4637();
        AssertArchiveQueryGate4846(context.Queries, expectedStateless: true);
        var writes = new ArchiveWrites4807(context, () => { });
        bool afterRename = false;
        string runnerPath = Record418(context);
        byte[]? original = null, changed = null;
        Dictionary<string, byte[]>? committed = null;
        byte[] lockBytes = File.ReadAllBytes(runnerPath + ".lock");
        DateTime modified = default;
        int tamperWrites = 0;
        var boundary = new CompletionReadbackBoundary5035(context, writes, () =>
        {
            afterRename = true;
            original = File.ReadAllBytes(runnerPath);
            modified = File.GetLastWriteTimeUtc(runnerPath);
            changed = CompletionReadbackEquivalentJson5035(original);
            File.WriteAllBytes(runnerPath, changed);
            File.SetLastWriteTimeUtc(runnerPath, modified);
            tamperWrites++;
            committed = CompletionReadbackSnapshot5035(context, lockBytes);
        });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, boundary);
        var prepared = PrepareReviewedApply4637(context, store, writes.Workspace);
        _ = VerifiedArchive4807_Calculation(prepared);
        int replays = 0, validations = 0;
        using var listener = CompletionReadbackListener5035(() => afterRename,
            () => replays++, () => validations++);
        try
        {
            var receipt = Success425(prepared.Service.ApplyReviewedWithCampaign(prepared.Owners.Capture(),
                prepared.Review, prepared.Command,
                CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));

            Assert.AreEqual(1, tamperWrites, "The post-rename hook must change the actual persisted JSON bytes.");
            Assert.IsTrue(replays > 0, "A byte mismatch must engage ordinary SelectedReplay before acknowledgment.");
            Assert.IsTrue(validations > 0, "Reconciliation must still perform ordinary auxiliary validation.");
            Assert.AreEqual(0, prepared.Owners.ActiveLeases);
            Assert.AreEqual(JsonSerializer.Serialize(CompletionReadbackPersistedReceipt5035(original!)),
                JsonSerializer.Serialize(receipt));
            CollectionAssert.AreEqual(changed!, File.ReadAllBytes(runnerPath));
            Assert.AreEqual(modified, File.GetLastWriteTimeUtc(runnerPath));
            Assert.AreEqual(1, boundary.RunnerReplacements);
            writes.AssertSingleSaveAttempt(prepared);
            Assert.IsNotNull(committed, "The post-rename snapshot must complete before readback.");
            AssertPersistedBytes925(context, committed);

            var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
            var read = cold.Get(context.WorkspaceId);
            Assert.IsTrue(read.Success, read.Error);
            AssertCompletionReadbackReceipt5035(read.Value!, receipt, prepared);
            Assert.AreEqual(1, boundary.RunnerReplacements);
            writes.AssertSingleSaveAttempt(prepared);
            AssertPersistedBytes925(context, committed);
        }
        finally
        {
            if (original is not null)
            {
                File.WriteAllBytes(runnerPath, original);
                File.SetLastWriteTimeUtc(runnerPath, modified);
            }
        }
    }

    // AfterTargetReplaced runs under the writer's exclusive lease. Preserve the pre-write
    // lock bytes as the expectation and compare the entire directory after release and cold read.
    private static Dictionary<string, byte[]> CompletionReadbackSnapshot5035(ReadyContext context, byte[] lockBytes)
    {
        string root = Path.Combine(context.Directory, "workspaces");
        string lockPath = Record418(context) + ".lock";
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(root, path),
                path => path == lockPath ? lockBytes : File.ReadAllBytes(path), StringComparer.Ordinal);
    }

    private static byte[] CompletionReadbackEquivalentJson5035(byte[] original)
    {
        byte[] changed = original.ToArray();
        bool changedEscape = false;
        for (int index = 0; index + 5 < changed.Length && !changedEscape; index++)
        {
            if (changed[index] != (byte)'\\') continue;
            if (changed[index + 1] == (byte)'\\')
            {
                index++; // A literal backslash is not the start of a Unicode escape.
                continue;
            }
            if (changed[index + 1] != (byte)'u') continue;
            for (int digit = index + 2; digit < index + 6; digit++)
            {
                byte value = changed[digit];
                if (value >= 'A' && value <= 'F')
                    changed[digit] = (byte)(value + ('a' - 'A'));
                else if (value >= 'a' && value <= 'f')
                    changed[digit] = (byte)(value - ('a' - 'A'));
                else continue;
                changedEscape = true;
                break;
            }
        }
        // Legal trailing whitespace works independently of serializer formatting or escaping.
        if (!changedEscape) changed = [.. original, (byte)' '];
        else Assert.AreEqual(original.Length, changed.Length, "Changing escape casing must preserve byte length.");
        Assert.IsFalse(original.AsSpan().SequenceEqual(changed));
        using var before = JsonDocument.Parse(original);
        using var after = JsonDocument.Parse(changed);
        CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(before.RootElement),
            JsonSerializer.SerializeToUtf8Bytes(after.RootElement), "Only JSON spelling may change, never its parsed value.");
        return changed;
    }

    private static ActivityListener CompletionReadbackListener5035(
        Func<bool> afterRename, Action replay, Action validation, Action<Activity>? validationStopped = null,
        Action<Activity>? workspaceOpenStopped = null)
    {
        int thread = Environment.CurrentManagedThreadId;
        // Reuse ReceiptHistory4975's existing activity sources and operation names.
        // ProjectSelected enters SelectedReplay; the cold read proves this counter is live.
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910"
                || source.Name == CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (Environment.CurrentManagedThreadId != thread || !afterRename()) return;
                if (activity.OperationName == "SelectedReplay") replay();
                if (activity.OperationName == "auxiliary-validation") validation();
            },
            ActivityStopped = activity =>
            {
                if (Environment.CurrentManagedThreadId != thread || !afterRename()) return;
                if (activity.OperationName == "auxiliary-validation") validationStopped?.Invoke(activity);
                if (activity.OperationName == "workspace-open") workspaceOpenStopped?.Invoke(activity);
            }
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static CharacterCreationFinalizationReceipt CompletionReadbackPersistedReceipt5035(byte[] runner)
    {
        using var json = JsonDocument.Parse(runner);
        var entries = json.RootElement.GetProperty("AuxiliaryState")
            .GetProperty("CharacterCreationFinalizationReceipts").EnumerateArray().ToArray();
        Assert.AreEqual(1, entries.Length, "The actual persisted runner must contain exactly one receipt.");
        var receipt = entries[0].GetProperty("Receipt").Deserialize<CharacterCreationFinalizationReceipt>();
        Assert.IsNotNull(receipt);
        return receipt!;
    }

    private static void AssertCompletionReadbackReceipt5035(WorkspaceStoredDocument observed,
        CharacterCreationFinalizationReceipt receipt, ReviewedApplyPrepared4637 prepared)
    {
        Assert.AreEqual("sr5", observed.Document.RulesetId);
        Assert.IsTrue(bool.Parse(XDocument.Parse(observed.Document.Content).Root!.Element("created")!.Value));
        Assert.IsTrue(receipt.CharacterCreated);
        Assert.AreEqual(prepared.Original.ContentRevision, receipt.PreviousContentRevision);
        Assert.AreEqual(prepared.Original.ContentRevision + 1, receipt.ContentRevision);
        Assert.AreEqual(receipt.ContentRevision, observed.ContentRevision);
        Assert.AreEqual(receipt.SavedRevision, observed.SavedRevision);
        var receipts = observed.Document.AuxiliaryState.CharacterCreationFinalizationReceipts;
        Assert.IsNotNull(receipts);
        Assert.AreEqual(1, receipts!.Count);
        Assert.AreEqual(JsonSerializer.Serialize(receipt), JsonSerializer.Serialize(receipts.Single().Receipt));
    }

    private sealed class CompletionReadbackBoundary5035(
        ReadyContext context, ArchiveWrites4807 writes, Action afterRename) : IFileWorkspaceStoreFaultInjector
    {
        internal int RunnerReplacements { get; private set; }

        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            writes.OnStage(stage, targetPath, tempPath);
            if (stage != FileWorkspaceStoreFaultStage.AfterTargetReplaced || targetPath != Record418(context)) return;
            RunnerReplacements++;
            afterRename();
        }
    }
}
