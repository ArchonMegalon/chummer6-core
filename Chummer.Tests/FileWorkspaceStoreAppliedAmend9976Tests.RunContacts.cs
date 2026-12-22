using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    private static readonly Guid RunContactA = Guid.Parse("da152016-0000-4000-8000-000000000001");
    private static readonly Guid RunContactB = Guid.Parse("da152016-0000-4000-8000-000000000002");

    private static string RunContactsImport(string sources)
    {
        var root = XElement.Parse(CreatePriorityImport10101(sources));
        var contacts = root.Element("contacts") ?? new XElement("contacts");
        if (contacts.Parent is null) root.Add(contacts);
        foreach (var (id, name) in new[] { (RunContactA, "Contact A"), (RunContactB, "Contact B") })
            contacts.Add(new XElement("contact", new XElement("guid", id), new XElement("name", name),
                new XElement("role", "Fixer"), new XElement("type", "Contact"),
                new XElement("connection", 2), new XElement("loyalty", 3)));
        return root.ToString(SaveOptions.DisableFormatting);
    }

    private static WorkspaceWizardRequest RunContactsRequest(SavedRunner f, Guid reward, params Guid[] selected)
    {
        var saved = f.ReadCurrent();
        var prior = saved.Document.AuxiliaryState.RunContactPlan;
        return new(f.Id, saved.ContentRevision, Guid.NewGuid(), new WorkspaceRunContacts(reward,
            prior?.RewardId, prior?.ContactIds.ToArray() ?? [], selected));
    }

    private static WorkspaceWizardCommand PreviewRunContacts(SavedRunner f, WorkspaceWizardRequest request)
    {
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var read = f.Store.ReadWizardRunContacts(f.Owners, stamp, lease!, f.Id, request.ExpectedContentRevision);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, read.Outcome, read.Error);
            var preview = f.Store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            Assert.IsNotNull(preview.RunContacts);
            CollectionAssert.AreEqual(((WorkspaceRunContacts)request.Action).ContactIds.ToArray(),
                preview.RunContacts.Selected.Select(c => c.ContactId).ToArray());
            return preview.Command!;
        }
    }

    private static WorkspaceWizardResult CommitRunContacts(SavedRunner f, WorkspaceWizardCommand command)
    {
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease) return f.Store.CommitWizardMutation(f.Owners, stamp, lease!, command);
    }

    private static (int Admissions, int Imports, int Revalidations) ObserveRunContactsSourceReads(
        Action read, Action<int>? beforeSecondAdmission = null, Action<int>? duringReadRevalidation = null)
    {
        int thread = Environment.CurrentManagedThreadId;
        int admissions = 0, imports = 0, revalidations = 0;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (Environment.CurrentManagedThreadId != thread) return;
                if (activity.OperationName == "record-capture-import") imports++;
                if (activity.OperationName == "record-rule-sources" && ++admissions == 2)
                    beforeSecondAdmission?.Invoke(imports);
                if (activity.OperationName == "retained-read-revalidation")
                {
                    revalidations++;
                    duringReadRevalidation?.Invoke(revalidations);
                }
            }
        };
        ActivitySource.AddActivityListener(listener);
        read();
        return (admissions, imports, revalidations);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RunContacts2016_read_and_preview_validate_both_sources_but_import_current_capture_once(bool preview)
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: RunContactsImport);
        var request = RunContactsRequest(f, Guid.NewGuid(), RunContactB);
        string record = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(record);
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            // Measure one public operation, excluding fixture setup and request reads.
            var counts = ObserveRunContactsSourceReads(() =>
            {
                if (preview)
                {
                    var result = f.Store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
                    Assert.AreEqual(WorkspaceWizardOutcome.Available, result.Outcome, result.Error);
                    Assert.IsNotNull(result.Command);
                    Assert.IsNull(result.Receipt);
                    Assert.IsNotNull(result.RunContacts);
                    CollectionAssert.AreEqual(new[] { RunContactB },
                        result.RunContacts.Selected.Select(contact => contact.ContactId).ToArray());
                }
                else
                {
                    var result = f.Store.ReadWizardRunContacts(f.Owners, stamp, lease!, f.Id,
                        request.ExpectedContentRevision);
                    Assert.AreEqual(WorkspaceWizardOutcome.Available, result.Outcome, result.Error);
                    Assert.IsNotNull(result.Snapshot);
                    Assert.IsNull(result.Snapshot.Plan);
                    CollectionAssert.AreEqual(new[] { RunContactA, RunContactB },
                        result.Snapshot.Contacts.Select(contact => contact.ContactId).ToArray());
                }
            });
            Assert.AreEqual(2, counts.Admissions, "Both retained source read boundaries must still run.");
            Assert.AreEqual(1, counts.Imports, "The eligible current capture must be decoded once per read or preview.");
        }
        CollectionAssert.AreEqual(before, File.ReadAllBytes(record));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RunContacts2016_read_and_preview_refuse_same_metadata_archive_change_between_admissions(bool preview)
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: RunContactsImport);
        var reward = Guid.NewGuid();
        var prior = CommitRunContacts(f, PreviewRunContacts(f, RunContactsRequest(f, reward, RunContactA)));
        Assert.AreEqual(WorkspaceWizardOutcome.Applied, prior.Outcome, prior.Error);
        Assert.IsNotNull(prior.Receipt);
        var saved = f.ReadCurrent();
        var request = RunContactsRequest(f, reward, RunContactB);
        string record = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(record);
        byte[] receipts = JsonSerializer.SerializeToUtf8Bytes(saved.Document.AuxiliaryState.WorkspaceWizardReceipts);
        using var document = JsonDocument.Parse(before);
        string digest = document.RootElement.GetProperty("RetainedRuleSources")
            .GetProperty("CurrentEnvironment").GetProperty("CaptureDigest").GetString()!;
        string archive = Directory.GetFiles(f.State, digest["sha256:".Length..] + ".bin", SearchOption.AllDirectories).Single();
        byte[] originalArchive = File.ReadAllBytes(archive);
        DateTime timestamp = File.GetLastWriteTimeUtc(archive);
        Assert.IsTrue(originalArchive.Length > 0);
        byte[] changedArchive = originalArchive.ToArray();
        changedArchive[0] ^= 0x40;
        bool changed = false;
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            try
            {
                var counts = ObserveRunContactsSourceReads(() =>
                {
                    if (preview)
                    {
                        var result = f.Store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
                        Assert.AreEqual(WorkspaceWizardOutcome.Rejected, result.Outcome, result.Error);
                        Assert.IsNull(result.Command);
                        Assert.IsNull(result.RunContacts);
                        Assert.IsNull(result.Receipt);
                    }
                    else
                    {
                        var result = f.Store.ReadWizardRunContacts(f.Owners, stamp, lease!, f.Id,
                            request.ExpectedContentRevision);
                        Assert.AreEqual(WorkspaceWizardOutcome.Rejected, result.Outcome, result.Error);
                        Assert.IsNull(result.Snapshot);
                    }
                }, imports =>
                {
                    // The first admission has decoded the original. The nested
                    // admission must compare fresh bytes before borrowing it.
                    Assert.IsTrue(imports > 0, "Change the archive only after the first admission imported it.");
                    File.WriteAllBytes(archive, changedArchive);
                    File.SetLastWriteTimeUtc(archive, timestamp);
                    changed = true;
                    Assert.AreEqual(originalArchive.LongLength, new FileInfo(archive).Length);
                    Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(archive));
                });
                Assert.IsTrue(changed, "The second retained source admission must be exercised.");
                Assert.AreEqual(2, counts.Admissions);
                CollectionAssert.AreEqual(changedArchive, File.ReadAllBytes(archive));
                CollectionAssert.AreEqual(before, File.ReadAllBytes(record));
            }
            finally
            {
                File.WriteAllBytes(archive, originalArchive);
                File.SetLastWriteTimeUtc(archive, timestamp);
            }
            var lookup = f.Store.LookupWizardMutation(f.Owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.NotFound, lookup.Outcome, lookup.Error);
            Assert.IsNull(lookup.Receipt);
        }
        f.Reopen();
        var after = f.ReadCurrent();
        Assert.AreEqual(saved.ContentRevision, after.ContentRevision);
        Assert.AreEqual(saved.SavedRevision, after.SavedRevision);
        Assert.AreEqual(saved.Document.AuxiliaryStateDigest, after.Document.AuxiliaryStateDigest);
        CollectionAssert.AreEqual(new[] { RunContactA }, after.Document.AuxiliaryState.RunContactPlan!.ContactIds.ToArray());
        CollectionAssert.AreEqual(receipts, JsonSerializer.SerializeToUtf8Bytes(after.Document.AuxiliaryState.WorkspaceWizardReceipts));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(record));
    }

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void RunContacts2016_read_and_preview_refuse_storage_drift_during_terminal_read_revalidation(
        bool preview, bool timestampOnly)
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: RunContactsImport);
        var saved = f.ReadCurrent();
        var request = RunContactsRequest(f, Guid.NewGuid(), RunContactB);
        string record = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(record);
        DateTime timestamp = File.GetLastWriteTimeUtc(record);
        // The storage fence hashes the parsed record. Change a covered field,
        // preserving the timestamp so this case requires the final record read.
        var changed = System.Text.Json.Nodes.JsonNode.Parse(before)!;
        Assert.AreEqual(saved.ContentRevision, changed["ContentRevision"]!.GetValue<long>());
        changed["ContentRevision"] = saved.ContentRevision + 1;
        byte[] expectedBytes = timestampOnly ? before : JsonSerializer.SerializeToUtf8Bytes(changed);
        DateTime expectedTimestamp = timestampOnly ? timestamp.AddSeconds(5) : timestamp;
        bool mutated = false;
        int terminalRevalidation = preview ? 2 : 1;
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            try
            {
                CharacterRunContactsReadResult? readResult = null;
                WorkspaceWizardResult? previewResult = null;
                var counts = ObserveRunContactsSourceReads(() =>
                {
                    if (preview)
                        previewResult = f.Store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
                    else
                        readResult = f.Store.ReadWizardRunContacts(f.Owners, stamp, lease!, f.Id,
                            request.ExpectedContentRevision);
                }, duringReadRevalidation: revalidations =>
                {
                    if (revalidations != terminalRevalidation) return;
                    // This activity starts after the opening storage fence. The
                    // public read defers its first observation; preview already
                    // observed once before building the proposed selection.
                    CollectionAssert.AreEqual(before, File.ReadAllBytes(record));
                    Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(record));
                    if (!timestampOnly) File.WriteAllBytes(record, expectedBytes);
                    File.SetLastWriteTimeUtc(record, expectedTimestamp);
                    mutated = true;
                });
                Assert.IsTrue(mutated, "The terminal retained-read revalidation must be reached.");
                Assert.AreEqual(terminalRevalidation, counts.Revalidations);
                Assert.AreEqual(2, counts.Admissions, "Both source admissions must precede the terminal observation.");
                Assert.AreEqual(1, counts.Imports);
                CollectionAssert.AreEqual(expectedBytes, File.ReadAllBytes(record));
                Assert.AreEqual(expectedTimestamp, File.GetLastWriteTimeUtc(record));
                if (preview)
                {
                    Assert.IsNotNull(previewResult);
                    Assert.AreEqual(WorkspaceWizardOutcome.Rejected, previewResult.Outcome, previewResult.Error);
                    Assert.IsNull(previewResult.Command);
                    Assert.IsNull(previewResult.RunContacts);
                    Assert.IsNull(previewResult.Receipt);
                }
                else
                {
                    Assert.IsNotNull(readResult);
                    Assert.AreEqual(WorkspaceWizardOutcome.Rejected, readResult.Outcome, readResult.Error);
                    Assert.IsNull(readResult.Snapshot);
                }
            }
            finally
            {
                File.WriteAllBytes(record, before);
                File.SetLastWriteTimeUtc(record, timestamp);
            }
            var lookup = f.Store.LookupWizardMutation(f.Owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.NotFound, lookup.Outcome, lookup.Error);
            Assert.IsNull(lookup.Command);
            Assert.IsNull(lookup.Receipt);
        }
        f.Reopen();
        var after = f.ReadCurrent();
        Assert.AreEqual(saved.ContentRevision, after.ContentRevision);
        Assert.AreEqual(saved.SavedRevision, after.SavedRevision);
        Assert.AreEqual(saved.Document.AuxiliaryStateDigest, after.Document.AuxiliaryStateDigest);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(record));
    }

    [TestMethod]
    public void RunContacts2016_AB_cancel_remove_clear_and_separate_reload_preserve_source_and_amends()
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: RunContactsImport);
        var original = f.ReadCurrent();
        var reward = Guid.NewGuid();
        var request = RunContactsRequest(f, reward, RunContactA, RunContactB);
        var command = PreviewRunContacts(f, request);
        // Cancel means abandoning this uncommitted review. No reservation or receipt exists.
        Assert.AreEqual(original.Document.AuxiliaryStateDigest, f.ReadCurrent().Document.AuxiliaryStateDigest);
        Assert.AreEqual(original.ContentRevision, f.ReadCurrent().ContentRevision);
        var committed = CommitRunContacts(f, command);
        Assert.AreEqual(WorkspaceWizardOutcome.Applied, committed.Outcome, committed.Error);
        Assert.AreEqual(original.Document.Content, f.ReadCurrent().Document.Content);
        var accepted = f.ReadCurrent();
        var reordered = RunContactsRequest(f, reward, RunContactB, RunContactA);
        var ownerStamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(ownerStamp, out var sameSetLease));
        using (sameSetLease)
        {
            var unchanged = f.Store.PreviewWizardMutation(f.Owners, ownerStamp, sameSetLease!, reordered);
            Assert.IsNull(unchanged.Command);
            Assert.AreNotEqual(WorkspaceWizardOutcome.Available, unchanged.Outcome);
        }
        var removeA = CharacterRunContacts.Review(accepted, new WorkspaceRunContacts(
            reward, reward, [RunContactB, RunContactA], [RunContactB]));
        Assert.AreEqual(RunContactA, removeA.Removed.Single().ContactId);
        Assert.AreEqual(accepted.ContentRevision, f.ReadCurrent().ContentRevision);

        var closure = f.Export();
        var portable = closure.ExportContinuation().Snapshot.Workspace.Document;
        CollectionAssert.AreEqual(new[] { RunContactA, RunContactB }, portable.AuxiliaryState.RunContactPlan!.ContactIds.ToArray());
        Assert.AreEqual(original.Document.Content, portable.Content);

        f.Reopen(); // a separate FileWorkspaceStore, no in-memory selection cache
        var reopened = f.ReadCurrent();
        CollectionAssert.AreEqual(new[] { RunContactA, RunContactB }, reopened.Document.AuxiliaryState.RunContactPlan!.ContactIds.ToArray());
        CollectionAssert.AreEqual(closure.ExportPrivateBytes(), f.Export().ExportPrivateBytes());
        var replay = CommitRunContacts(f, command);
        Assert.AreEqual(WorkspaceWizardOutcome.Replayed, replay.Outcome, replay.Error);
        Assert.AreEqual(committed.Receipt!.ReceiptDigest, replay.Receipt!.ReceiptDigest);
        Assert.AreEqual(reopened.ContentRevision, f.ReadCurrent().ContentRevision);

        // The real retained-source amendment path must carry the complete portable state.
        f.StageAmend();
        using (var amend = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), closure.Binding, f.Resolver()))
        {
            var applied = f.Service.Confirm(amend, true);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, applied.Outcome,
                string.Join(",", applied.Blockers ?? []));
        }
        f.Reopen();
        CollectionAssert.AreEqual(new[] { RunContactA, RunContactB }, f.ReadCurrent().Document.AuxiliaryState.RunContactPlan!.ContactIds.ToArray());

        // A+B -> B removes A explicitly; a canceled clear leaves B selected.
        var remove = PreviewRunContacts(f, RunContactsRequest(f, reward, RunContactB));
        var removed = CommitRunContacts(f, remove);
        Assert.AreEqual(WorkspaceWizardOutcome.Applied, removed.Outcome, removed.Error);
        Assert.IsNotNull(removed.Receipt);
        var clear = PreviewRunContacts(f, RunContactsRequest(f, reward));
        f.Reopen();
        CollectionAssert.AreEqual(new[] { RunContactB }, f.ReadCurrent().Document.AuxiliaryState.RunContactPlan!.ContactIds.ToArray());
        Assert.AreEqual(WorkspaceWizardOutcome.Applied, CommitRunContacts(f, clear).Outcome);
        f.Reopen();
        var cleared = f.ReadCurrent();
        Assert.AreEqual(0, cleared.Document.AuxiliaryState.RunContactPlan!.ContactIds.Count);
        Assert.AreEqual(reward, cleared.Document.AuxiliaryState.RunContactPlan!.RewardId);
        Assert.AreEqual(original.Document.Content, cleared.Document.Content);

        // The amendment restored a new private closure. The original A+B operation
        // remains in its imported history, so it cannot acknowledge a local write.
        Assert.IsNotNull(cleared.LocalHistory);
        Assert.IsTrue(cleared.LocalHistory.IsValid(cleared.ContentRevision));
        Assert.IsTrue(cleared.LocalHistory.IsImportedRevision(committed.Receipt.CommittedRevision));
        // Deserialization may materialize ContactIds as a list instead of the
        // original array. Compare the complete serialized receipt, including order.
        var retained = cleared.Document.AuxiliaryState.WorkspaceWizardReceipts!
            .Single(row => row.OperationId == request.OperationId);
        CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(committed.Receipt),
            JsonSerializer.SerializeToUtf8Bytes(retained));
        var priorHistory = CommitRunContacts(f, command);
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected, priorHistory.Outcome, priorHistory.Error);
        Assert.IsNull(priorHistory.Receipt);

        // The removal was committed locally after the amendment. Recover its exact
        // receipt across the later clear and reopen without reinstating B.
        Assert.IsTrue(cleared.CanReplayReceipt(removed.Receipt.CommittedRevision));
        var localReplay = CommitRunContacts(f, remove);
        Assert.AreEqual(WorkspaceWizardOutcome.Replayed, localReplay.Outcome, localReplay.Error);
        Assert.IsNotNull(localReplay.Receipt);
        CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(removed.Receipt),
            JsonSerializer.SerializeToUtf8Bytes(localReplay.Receipt));
        f.Reopen();
        var after = f.ReadCurrent();
        Assert.AreEqual(cleared.ContentRevision, after.ContentRevision);
        Assert.AreEqual(cleared.SavedRevision, after.SavedRevision);
        Assert.AreEqual(cleared.Document.AuxiliaryStateDigest, after.Document.AuxiliaryStateDigest);
        Assert.AreEqual(0, after.Document.AuxiliaryState.RunContactPlan!.ContactIds.Count);
    }

    [TestMethod]
    public void RunContacts2016_stale_owner_revision_selection_and_cross_run_are_rejected()
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: RunContactsImport);
        var reward = Guid.NewGuid();
        var first = PreviewRunContacts(f, RunContactsRequest(f, reward, RunContactA));
        var competing = PreviewRunContacts(f, RunContactsRequest(f, reward, RunContactB));
        Assert.AreEqual(WorkspaceWizardOutcome.Applied, CommitRunContacts(f, first).Outcome);
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected, CommitRunContacts(f, competing).Outcome);
        var request = RunContactsRequest(f, reward, RunContactA, RunContactB);
        var owner = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(owner, out var lease));
        using (lease)
        {
            var action = (WorkspaceRunContacts)request.Action;
            foreach (var bad in new[] { action with { RewardId = Guid.NewGuid() },
                action with { ExpectedContactIds = [] }, action with { ContactIds = [Guid.NewGuid()] },
                action with { ContactIds = [RunContactA, RunContactA] } })
                Assert.AreEqual(WorkspaceWizardOutcome.Rejected,
                    f.Store.PreviewWizardMutation(f.Owners, owner, lease!, request with { Action = bad }).Outcome);
        }
        var reviewed = PreviewRunContacts(f, request);
        f.Owners.Set(owner.Owner); // same account, different owner stamp
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected, CommitRunContacts(f, reviewed).Outcome);
        f.Owners.Set(new OwnerScope("install-account-v1:" + new string('b', 64)));
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected, CommitRunContacts(f, reviewed).Outcome);
        f.Owners.Set(owner.Owner);
        CollectionAssert.AreEqual(new[] { RunContactA }, f.ReadCurrent().Document.AuxiliaryState.RunContactPlan!.ContactIds.ToArray());
    }

    [TestMethod]
    public void RunContacts2016_AfterRun_consumes_same_reward_identity_then_allows_next_run()
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: RunContactsImport);
        var reward = Guid.NewGuid();
        Assert.AreEqual(WorkspaceWizardOutcome.Applied,
            CommitRunContacts(f, PreviewRunContacts(f, RunContactsRequest(f, reward, RunContactA, RunContactB))).Outcome);
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var request = new CharacterAfterRunRewardPreviewRequest(f.Id, Guid.NewGuid(), reward,
                0, 0, new DateTime(2078, 9, 6, 18, 30, 0), "No award", Kind: CharacterAfterRunRewardKind.NoAward);
            var wrong = f.Store.PreviewAfterRunReward(f.Owners, lease!, request with { RewardId = Guid.NewGuid() });
            Assert.IsNull(wrong.Preview);
            Assert.AreEqual("reward_prepared_run_identity_conflict", wrong.Error);
            var preview = f.Store.PreviewAfterRunReward(f.Owners, lease!, request);
            Assert.AreEqual(CharacterAfterRunRewardOutcome.Available, preview.Outcome, preview.Error);
            var result = f.Store.CommitAfterRunReward(f.Owners, lease!,
                preview.Preview!.Command with { ExplicitlyConfirmed = true }, default);
            Assert.AreEqual(CharacterAfterRunRewardOutcome.Applied, result.Outcome, result.Error);
        }
        f.Reopen();
        Assert.IsTrue(CharacterRunContacts.Read(f.ReadCurrent()).Completed);
        var next = Guid.NewGuid();
        var newRun = (WorkspaceRunContacts)RunContactsRequest(f, next, RunContactB).Action;
        Assert.AreEqual(0, CharacterRunContacts.Review(f.ReadCurrent(), newRun).Removed.Count);
        Assert.AreEqual(WorkspaceWizardOutcome.Applied,
            CommitRunContacts(f, PreviewRunContacts(f, RunContactsRequest(f, next, RunContactB))).Outcome);
        Assert.IsFalse(CharacterRunContacts.Read(f.ReadCurrent()).Completed);
        Assert.AreEqual(next, f.ReadCurrent().Document.AuxiliaryState.RunContactPlan!.RewardId);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RunContacts2016_interrupted_publication_keeps_the_saved_plan_and_receipt_history(bool loseRules)
    {
        using var runner = new SavedRunner(false, authenticatedHistory: true, createImport: RunContactsImport);
        var request = RunContactsRequest(runner, Guid.NewGuid(), RunContactA);
        var command = PreviewRunContacts(runner, request);
        var stamp = runner.Owners.Capture();
        string record = Directory.GetFiles(runner.State, runner.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(record);
        using var document = System.Text.Json.JsonDocument.Parse(before);
        string digest = document.RootElement.GetProperty("RetainedRuleSources")
            .GetProperty("CurrentEnvironment").GetProperty("CaptureDigest").GetString()!;
        string archive = Directory.GetFiles(runner.State, digest["sha256:".Length..] + ".bin", SearchOption.AllDirectories).Single();
        string heldArchive = archive + ".held";
        using var cancelled = new CancellationTokenSource();
        var fault = new StageFault9981(FileWorkspaceStoreFaultStage.AfterTempFileFlushed, (path, _) =>
        {
            if (!string.Equals(path, record, StringComparison.Ordinal)) return;
            if (loseRules) File.Move(archive, heldArchive);
            else cancelled.Cancel();
        }, throwAfter: false);
        var store = runner.CreateFaultingStore(fault);
        Assert.IsTrue(runner.Owners.TryAcquire(stamp, out var lease));
        try
        {
            using (lease)
            {
                var result = store.CommitWizardMutation(runner.Owners, stamp, lease!, command, cancelled.Token);
                Assert.IsTrue(loseRules ? File.Exists(heldArchive) : cancelled.IsCancellationRequested);
                Assert.AreEqual(WorkspaceWizardOutcome.Unknown, result.Outcome);
            }
        }
        finally
        {
            if (File.Exists(heldArchive)) File.Move(heldArchive, archive);
        }
        CollectionAssert.AreEqual(before, File.ReadAllBytes(record));
        runner.Reopen();
        Assert.IsTrue(runner.Owners.TryAcquire(stamp, out var freshLease));
        using (freshLease)
        {
            var lookup = runner.Store.LookupWizardMutation(runner.Owners, stamp, freshLease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.NotFound, lookup.Outcome);
        }
    }
}
