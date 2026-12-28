using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    [TestMethod]
    public void ConditionPreview9234_saved_bound_runner_rejects_invalidated_reviews_and_commits_once()
    {
        // Keep the expensive retained-source import to one synthetic runner. Each
        // failure gets its own preview; an uncertain commit is never retried.
        using var f = ConditionCapture9234_CreateRunner();
        var before = f.ReadCurrent();
        var monitor = ConditionCapture9234_Monitor(f);
        var request = ConditionCapture9234_Request(f, before, monitor, 2);
        var successfulRequest = ConditionCapture9234_Request(f, before, monitor, 3);
        var files = new CharacterFileService();
        var codecs = new Chummer.Rulesets.Hosting.RulesetWorkspaceCodecResolver(
            [new Chummer.Rulesets.Sr5.Sr5WorkspaceCodec(f.Queries,
                new XmlCharacterSectionQueries(new CharacterSectionService()), new XmlCharacterMetadataCommands(files))]);
        IWorkspaceConditionPreviewCapability capability = new WorkspaceService(f.Store, codecs, null!);
        Directory.Delete(f.Sources, true);
        var unchanged = CalendarCapture9049_State(f);
        string record = unchanged.Keys.Single(path => Path.GetFileName(path) == f.Id.Value + ".json");
        DateTime recordTimestamp = File.GetLastWriteTimeUtc(record);
        var source = ConditionCapture9234_CurrentArchive(f, record);
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var refusedAction = ((WorkspaceConditionCorrection)request.Action) with
            { SourceAuthorityDigest = new string('0', 64) };
            var refusedRequest = request with
            {
                Action = refusedAction,
                OperationId = WorkspaceWizardTransaction.OperationIdentity(f.Id, before.ContentRevision, refusedAction)
            };
            using (var refused = capability.BeginConditionPreview(f.Owners, stamp, lease!, refusedRequest))
            {
                // Admission may refuse without allocating a preview at all.
                if (refused is not null)
                {
                    ConditionPreview9234_AssertRefused(refused.Preview());
                    ConditionPreview9234_AssertStopped(() =>
                        refused.Commit(new(refusedRequest, new string('0', 64))), disposed: true);
                }
            }
            CalendarCapture9049_AssertState(f, unchanged);

            // Both a changed binding and a different, otherwise valid correction
            // must fail against the exact request that this preview admitted.
            foreach (bool changeAction in new[] { false, true })
            {
                using var preview = capability.BeginConditionPreview(f.Owners, stamp, lease!, request);
                Assert.IsNotNull(preview);
                var reviewed = preview.Preview();
                Assert.AreEqual(WorkspaceWizardOutcome.Available, reviewed.Outcome, reviewed.Error);
                Assert.IsNotNull(reviewed.Command);
                Assert.IsNull(reviewed.Receipt);
                var changed = changeAction
                    ? reviewed.Command with { Request = successfulRequest }
                    : reviewed.Command with { BindingDigest = new string('0', 64) };
                ConditionPreview9234_AssertRefused(preview.Commit(changed));
                ConditionPreview9234_AssertStopped(() => preview.Commit(reviewed.Command), disposed: true);
                CalendarCapture9049_AssertState(f, unchanged);
            }

            using (var preview = capability.BeginConditionPreview(f.Owners, stamp, lease!, request))
            {
                Assert.IsNotNull(preview);
                var reviewed = preview.Preview();
                Assert.AreEqual(WorkspaceWizardOutcome.Available, reviewed.Outcome, reviewed.Error);
                Assert.IsNotNull(reviewed.Command);
                using var cancellation = new CancellationTokenSource();
                cancellation.Cancel();
                ConditionPreview9234_AssertStopped(() => preview.Commit(reviewed.Command, cancellation.Token),
                    cancellation.Token);
                ConditionPreview9234_AssertStopped(() => preview.Commit(reviewed.Command), disposed: true);
            }
            CalendarCapture9049_AssertState(f, unchanged);

            using (var preview = capability.BeginConditionPreview(f.Owners, stamp, lease!, request))
            {
                Assert.IsNotNull(preview);
                var reviewed = preview.Preview();
                Assert.AreEqual(WorkspaceWizardOutcome.Available, reviewed.Outcome, reviewed.Error);
                Assert.IsNotNull(reviewed.Command);
                byte[] original = unchanged[record];
                byte[] changed = ConditionPreview9234_ReorderRecord(original);
                try
                {
                    // Only wire order changes: the decoded record, length and
                    // timestamp still match the successful preview.
                    File.WriteAllBytes(record, changed);
                    File.SetLastWriteTimeUtc(record, recordTimestamp);
                    Assert.AreEqual(original.LongLength, new FileInfo(record).Length);
                    Assert.AreEqual(recordTimestamp, File.GetLastWriteTimeUtc(record));
                    ConditionPreview9234_AssertRefused(preview.Commit(reviewed.Command));
                    var drifted = new Dictionary<string, byte[]>(unchanged, StringComparer.Ordinal)
                    { [record] = changed };
                    CalendarCapture9049_AssertState(f, drifted);
                }
                finally
                {
                    File.WriteAllBytes(record, original);
                    File.SetLastWriteTimeUtc(record, recordTimestamp);
                }
                // Rejected is definitive. Restoring test-owned bytes cannot
                // revive this pair or dispatch the issued command a second time.
                ConditionPreview9234_AssertNoSourceDispatch(() =>
                    ConditionPreview9234_AssertStopped(() => preview.Commit(reviewed.Command), disposed: true));
                CalendarCapture9049_AssertState(f, unchanged);
                Assert.AreEqual(recordTimestamp, File.GetLastWriteTimeUtc(record));
                Assert.IsFalse(Directory.Exists(f.Sources));
            }

            using (var preview = capability.BeginConditionPreview(f.Owners, stamp, lease!, request))
            {
                Assert.IsNotNull(preview);
                var reviewed = preview.Preview();
                Assert.AreEqual(WorkspaceWizardOutcome.Available, reviewed.Outcome, reviewed.Error);
                Assert.IsNotNull(reviewed.Command);
                preview.Dispose();
                ConditionPreview9234_AssertStopped(() => preview.Commit(reviewed.Command), disposed: true);
            }
            CalendarCapture9049_AssertState(f, unchanged);

            using (var preview = capability.BeginConditionPreview(f.Owners, stamp, lease!, request))
            {
                Assert.IsNotNull(preview);
                var reviewed = preview.Preview();
                Assert.AreEqual(WorkspaceWizardOutcome.Available, reviewed.Outcome, reviewed.Error);
                Assert.IsNotNull(reviewed.Command);
                byte[] original = unchanged[source.Archive];
                byte[] changed = original.ToArray();
                changed[0] ^= 0x40;
                DateTime timestamp = File.GetLastWriteTimeUtc(source.Archive);
                try
                {
                    File.WriteAllBytes(source.Archive, changed);
                    File.SetLastWriteTimeUtc(source.Archive, timestamp);
                    Assert.AreEqual(original.LongLength, new FileInfo(source.Archive).Length);
                    Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(source.Archive));
                    ConditionPreview9234_AssertRefused(preview.Commit(reviewed.Command), allowUnknown: true);
                    var drifted = new Dictionary<string, byte[]>(unchanged, StringComparer.Ordinal)
                    { [source.Archive] = changed };
                    CalendarCapture9049_AssertState(f, drifted);
                }
                finally
                {
                    File.WriteAllBytes(source.Archive, original);
                    File.SetLastWriteTimeUtc(source.Archive, timestamp);
                }
                // Resolve by lookup after restoring test-owned bytes, never by
                // committing the uncertain command again.
            }
            var lookup = f.Store.LookupWizardMutation(f.Owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.NotFound, lookup.Outcome, lookup.Error);
            Assert.IsNull(lookup.Command);
            Assert.IsNull(lookup.Receipt);
            CalendarCapture9049_AssertState(f, unchanged);
        }

        foreach (bool disposeBeforePreview in new[] { false, true })
        {
            Assert.IsTrue(f.Owners.TryAcquire(stamp, out var disposedLease));
            using (disposedLease)
            using (var preview = capability.BeginConditionPreview(f.Owners, stamp, disposedLease!, request))
            {
                Assert.IsNotNull(preview);
                WorkspaceWizardCommand command = new(request, new string('0', 64));
                if (!disposeBeforePreview)
                {
                    var reviewed = preview.Preview();
                    Assert.AreEqual(WorkspaceWizardOutcome.Available, reviewed.Outcome, reviewed.Error);
                    Assert.IsNotNull(reviewed.Command);
                    command = reviewed.Command;
                }
                disposedLease!.Dispose();
                Assert.AreEqual(stamp, f.Owners.Capture(), "Only the original lease was disposed; the owner is unchanged.");
                ConditionPreview9234_AssertNoSourceDispatch(() =>
                {
                    if (disposeBeforePreview) ConditionPreview9234_AssertRefused(preview.Preview());
                    // These calls must return Rejected, without leaking an
                    // ObjectDisposedException from the caller's original lease.
                    ConditionPreview9234_AssertRefused(preview.Commit(command));
                    ConditionPreview9234_AssertRefused(preview.Preview());
                    ConditionPreview9234_AssertRefused(preview.Commit(command));
                });
                CalendarCapture9049_AssertState(f, unchanged);
                Assert.AreEqual(recordTimestamp, File.GetLastWriteTimeUtc(record));
                Assert.IsFalse(Directory.Exists(f.Sources));
            }
            Assert.AreEqual(0, f.Owners.ActiveLeases);
        }

        // Returning to the same owner value cannot revive the old stamp/lease.
        var staleRequest = ConditionCapture9234_Request(f, before, monitor, 1);
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var staleLease));
        using (staleLease)
        using (var stale = capability.BeginConditionPreview(f.Owners, stamp, staleLease!, staleRequest))
        {
            Assert.IsNotNull(stale);
            var reviewed = stale.Preview();
            Assert.AreEqual(WorkspaceWizardOutcome.Available, reviewed.Outcome, reviewed.Error);
            Assert.IsNotNull(reviewed.Command);
            staleLease!.Dispose();
            f.Owners.Set(new OwnerScope("condition-preview-other"));
            f.Owners.Set(stamp.Owner);
            Assert.AreNotEqual(stamp, f.Owners.Capture());
            ConditionPreview9234_AssertStopped(() => stale.Commit(reviewed.Command), disposed: true);
        }
        Assert.AreEqual(0, f.Owners.ActiveLeases);
        CalendarCapture9049_AssertState(f, unchanged);

        stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out lease));
        WorkspaceWizardReceipt receipt;
        Dictionary<string, byte[]> published;
        using (lease)
        using (var preview = capability.BeginConditionPreview(f.Owners, stamp, lease!, successfulRequest))
        {
            Assert.IsNotNull(preview);
            var reviewed = preview.Preview();
            Assert.AreEqual(WorkspaceWizardOutcome.Available, reviewed.Outcome, reviewed.Error);
            Assert.IsNotNull(reviewed.Command);
            Assert.AreEqual(successfulRequest, reviewed.Command.Request);
            Assert.IsNull(reviewed.Receipt);
            CalendarCapture9049_AssertState(f, unchanged);
            var committed = preview.Commit(reviewed.Command);
            Assert.AreEqual(WorkspaceWizardOutcome.Applied, committed.Outcome, committed.Error);
            Assert.IsNotNull(committed.Receipt);
            receipt = committed.Receipt;
            published = CalendarCapture9049_State(f);
            // This response is definitively Applied. The consumed handle must
            // neither apply a second time nor turn into receipt replay authority.
            ConditionPreview9234_AssertStopped(() => preview.Commit(reviewed.Command), disposed: true);
            CalendarCapture9049_AssertState(f, published);
        }
        Assert.AreEqual(0, f.Owners.ActiveLeases);

        f.Reopen();
        var after = f.ReadCurrent();
        var current = ConditionCapture9234_Monitor(f);
        Assert.AreEqual(before.ContentRevision + 1, after.ContentRevision);
        Assert.AreEqual(after.ContentRevision, after.SavedRevision);
        Assert.AreEqual(3, current.PhysicalFilled);
        Assert.AreEqual(monitor.StunFilled, current.StunFilled);
        Assert.AreEqual(monitor.PhysicalTrack, current.PhysicalTrack);
        Assert.AreEqual(monitor.PhysicalOverflow, current.PhysicalOverflow);
        Assert.AreEqual(before.ContentRevision, receipt.PreviousRevision);
        Assert.AreEqual(after.ContentRevision, receipt.CommittedRevision);
        Assert.AreEqual(WorkspaceWizardTransaction.RequestDigest(successfulRequest), receipt.CommandDigest);
        Assert.AreEqual(WorkspaceWizardTransaction.Hash(after.Document.Content), receipt.PayloadDigest);
        Assert.AreEqual(receipt, after.Document.AuxiliaryState.WorkspaceWizardReceipts!.Single());
        Assert.AreEqual(source.References + 1, ConditionCapture9234_CurrentArchive(f, record).References);
        CalendarCapture9049_AssertState(f, published);
    }

    private static byte[] ConditionPreview9234_ReorderRecord(byte[] original)
    {
        // Token offsets let us swap adjacent properties without reserializing
        // any values, escaping, separators or surrounding wire whitespace.
        var reader = new Utf8JsonReader(original);
        Assert.IsTrue(reader.Read() && reader.TokenType == JsonTokenType.StartObject);
        Assert.IsTrue(reader.Read() && reader.TokenType == JsonTokenType.PropertyName);
        int first = checked((int)reader.TokenStartIndex);
        Assert.IsTrue(reader.Read());
        reader.Skip();
        int firstEnd = checked((int)reader.BytesConsumed);
        Assert.IsTrue(reader.Read() && reader.TokenType == JsonTokenType.PropertyName);
        int second = checked((int)reader.TokenStartIndex);
        Assert.IsTrue(reader.Read());
        reader.Skip();
        int secondEnd = checked((int)reader.BytesConsumed);
        byte[] changed = original.ToArray();
        original.AsSpan(second, secondEnd - second).CopyTo(changed.AsSpan(first));
        original.AsSpan(firstEnd, second - firstEnd).CopyTo(changed.AsSpan(first + secondEnd - second));
        original.AsSpan(first, firstEnd - first).CopyTo(changed.AsSpan(secondEnd - (firstEnd - first)));
        Assert.IsFalse(original.SequenceEqual(changed));
        using var before = JsonDocument.Parse(original);
        using var after = JsonDocument.Parse(changed);
        Assert.AreEqual(before.RootElement.EnumerateObject().Count(), after.RootElement.EnumerateObject().Count());
        foreach (var property in before.RootElement.EnumerateObject())
            Assert.AreEqual(property.Value.GetRawText(), after.RootElement.GetProperty(property.Name).GetRawText(), property.Name);
        return changed;
    }

    private static void ConditionPreview9234_AssertNoSourceDispatch(Action operation)
    {
        int thread = Environment.CurrentManagedThreadId;
        int sourceOperations = 0;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (Environment.CurrentManagedThreadId == thread
                    && activity.OperationName is "record-rule-sources" or "record-capture-import") sourceOperations++;
            }
        };
        ActivitySource.AddActivityListener(listener);
        operation();
        Assert.AreEqual(0, sourceOperations, "A refused pair must not dispatch another source observation or import.");
    }

    private static void ConditionPreview9234_AssertRefused(WorkspaceWizardResult result, bool allowUnknown = false)
    {
        Assert.IsFalse(result.Applied, "An invalidated preview must not apply or replay a receipt.");
        Assert.IsTrue(result.Outcome == WorkspaceWizardOutcome.Rejected
            || allowUnknown && result.Outcome == WorkspaceWizardOutcome.Unknown, result.Error);
        Assert.IsNull(result.Command);
        Assert.IsNull(result.Receipt);
    }

    private static void ConditionPreview9234_AssertStopped(Func<WorkspaceWizardResult> operation,
        CancellationToken cancellation = default, bool disposed = false)
    {
        try { ConditionPreview9234_AssertRefused(operation()); }
        catch (OperationCanceledException error) when (cancellation.IsCancellationRequested)
        { Assert.AreEqual(cancellation, error.CancellationToken); }
        catch (ObjectDisposedException) when (disposed) { }
    }

    private static SavedRunner ConditionCapture9234_CreateRunner()
        => new(false, authenticatedHistory: true, createImport: sources =>
        {
            var character = XElement.Parse(CreatePriorityImport10101(sources));
            character.SetElementValue("physicalcmfilled", 0);
            character.SetElementValue("stuncmfilled", 1);
            return character.ToString(SaveOptions.DisableFormatting);
        });

    private static CharacterConditionMonitorSection ConditionCapture9234_Monitor(SavedRunner f)
    {
        var files = new CharacterFileService();
        var codecs = new Chummer.Rulesets.Hosting.RulesetWorkspaceCodecResolver(
            [new Chummer.Rulesets.Sr5.Sr5WorkspaceCodec(new XmlCharacterFileQueries(files),
                new XmlCharacterSectionQueries(new CharacterSectionService()), new XmlCharacterMetadataCommands(files))]);
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var result = f.Store.GetCurrentDisplayConditionMonitor(f.Owners, stamp, lease!, f.Id, codecs);
            Assert.IsTrue(result.Success, result.Error);
            Assert.IsNotNull(result.Value);
            Assert.IsTrue(result.Value.SourceDerivedEditAvailable);
            return result.Value;
        }
    }

    private static WorkspaceWizardRequest ConditionCapture9234_Request(SavedRunner f, WorkspaceStoredDocument saved,
        CharacterConditionMonitorSection monitor, int physical)
    {
        var action = new WorkspaceConditionCorrection(true, monitor.PhysicalFilled,
            monitor.PhysicalTrack + monitor.PhysicalOverflow, physical, monitor.SourceAuthorityDigest!, Confirmed: true);
        return new(f.Id, saved.ContentRevision,
            WorkspaceWizardTransaction.OperationIdentity(f.Id, saved.ContentRevision, action), action);
    }

    private static (string Digest, string Archive, int References) ConditionCapture9234_CurrentArchive(SavedRunner f, string record)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(record));
        var manifest = document.RootElement.GetProperty("RetainedRuleSources");
        string digest = manifest.GetProperty("CurrentEnvironment").GetProperty("CaptureDigest").GetString()!;
        string archive = Directory.GetFiles(f.State, digest["sha256:".Length..] + ".bin", SearchOption.AllDirectories).Single();
        return (digest, archive, manifest.GetProperty("References").GetArrayLength());
    }

    private static (int Admissions, int WriterImports, int NestedImports) ConditionCapture9234_ObserveWriter(Action operation,
        Action? beforeWriterAdmission = null)
    {
        int thread = Environment.CurrentManagedThreadId;
        int admissions = 0, imports = 0, nestedImports = 0;
        Activity? nested = null;
        bool nestedStopped = false;
        Activity? writer = null;
        bool writerStopped = false;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (Environment.CurrentManagedThreadId != thread) return;
                // The first two admissions are the outer observation and its nested read.
                // Observe their imports separately from the independent writer.
                if (activity.OperationName == "record-rule-sources")
                {
                    admissions++;
                    if (admissions == 2) nested = activity;
                    if (admissions == 3)
                    {
                        writer = activity;
                        beforeWriterAdmission?.Invoke();
                    }
                }
                if (activity.OperationName == "record-capture-import" && nested is not null && !nestedStopped)
                    nestedImports++;
                if (activity.OperationName == "record-capture-import" && writer is not null && !writerStopped)
                    imports++;
            },
            ActivityStopped = activity =>
            {
                if (Environment.CurrentManagedThreadId == thread && ReferenceEquals(activity, nested))
                    nestedStopped = true;
                if (Environment.CurrentManagedThreadId == thread && ReferenceEquals(activity, writer))
                    writerStopped = true;
            }
        };
        ActivitySource.AddActivityListener(listener);
        operation();
        Assert.IsNotNull(writer, "The commit must reach its independent writer source admission.");
        Assert.IsTrue(writerStopped);
        return (admissions, imports, nestedImports);
    }

    [TestMethod]
    public void ConditionCapture9234_commit_borrows_only_before_and_accepts_fresh_matching_bytes_after_staging()
    {
        using var f = ConditionCapture9234_CreateRunner();
        Directory.Delete(f.Sources, true);
        string record = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        foreach (int physical in new[] { 3, 2 })
        {
            var before = f.ReadCurrent();
            var monitor = ConditionCapture9234_Monitor(f);
            Assert.AreEqual(1, monitor.StunFilled);
            Assert.AreNotEqual(physical, monitor.PhysicalFilled, "Each correction must really change the condition.");
            var request = ConditionCapture9234_Request(f, before, monitor, physical);
            var source = ConditionCapture9234_CurrentArchive(f, record);
            Assert.AreEqual(physical == 3 ? 1 : 2, source.References);
            byte[] original = File.ReadAllBytes(source.Archive);
            DateTime timestamp = File.GetLastWriteTimeUtc(source.Archive);
            byte[] unchanged = File.ReadAllBytes(record);
            bool staged = false;
            var fault = new StageFault9981(FileWorkspaceStoreFaultStage.AfterTempFileFlushed, (path, _) =>
            {
                if (!string.Equals(path, record, StringComparison.Ordinal)) return;
                // Matching-input control for the drift test: the writer must reopen
                // and compare these bytes even after it has already admitted BEFORE.
                File.WriteAllBytes(source.Archive, original);
                File.SetLastWriteTimeUtc(source.Archive, timestamp);
                staged = true;
            }, throwAfter: false);
            var store = f.CreateFaultingStore(fault);
            var stamp = f.Owners.Capture();
            Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
            WorkspaceWizardReceipt receipt;
            using (lease)
            {
                var preview = store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
                Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
                Assert.IsNotNull(preview.Command);
                Assert.IsNull(preview.Receipt);
                CollectionAssert.AreEqual(unchanged, File.ReadAllBytes(record));
                WorkspaceWizardResult? result = null;
                var counts = ConditionCapture9234_ObserveWriter(() =>
                    result = store.CommitWizardMutation(f.Owners, stamp, lease!, preview.Command!));
                Assert.IsTrue(staged);
                Assert.IsNotNull(result);
                Assert.AreEqual(WorkspaceWizardOutcome.Applied, result.Outcome, result.Error);
                Assert.IsNotNull(result.Receipt);
                receipt = result.Receipt;
                Assert.AreEqual(3, counts.Admissions, "The independent writer must retain its own admission.");
                Assert.AreEqual(0, counts.NestedImports,
                    "The active nested read must still borrow selected BEFORE and bounded genuine prior history.");
                Assert.AreEqual(source.References, counts.WriterImports,
                    "Only selected BEFORE may be borrowed; AFTER and unrelated historical captures must still import.");
            }
            CollectionAssert.AreEqual(original, File.ReadAllBytes(source.Archive));
            Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(source.Archive));
            byte[] published = File.ReadAllBytes(record);
            f.Reopen();
            var after = f.ReadCurrent();
            Assert.AreEqual(before.ContentRevision + 1, after.ContentRevision);
            Assert.AreEqual(after.ContentRevision, after.SavedRevision);
            var current = ConditionCapture9234_Monitor(f);
            Assert.AreEqual(physical, current.PhysicalFilled);
            Assert.AreEqual(monitor.StunFilled, current.StunFilled);
            Assert.AreEqual(monitor.PhysicalTrack, current.PhysicalTrack);
            Assert.AreEqual(monitor.PhysicalOverflow, current.PhysicalOverflow);
            var retained = ConditionCapture9234_CurrentArchive(f, record);
            Assert.AreNotEqual(source.Digest, retained.Digest, "A real correction must select a distinct AFTER capture.");
            Assert.AreEqual(source.References + 1, retained.References);
            Assert.AreEqual(before.ContentRevision, receipt.PreviousRevision);
            Assert.AreEqual(after.ContentRevision, receipt.CommittedRevision);
            Assert.AreEqual(WorkspaceWizardTransaction.RequestDigest(request), receipt.CommandDigest);
            Assert.AreEqual(WorkspaceWizardTransaction.Hash(after.Document.Content), receipt.PayloadDigest);
            Assert.AreEqual(receipt, after.Document.AuxiliaryState.WorkspaceWizardReceipts!
                .Single(value => value.OperationId == request.OperationId));
            CollectionAssert.AreEqual(published, File.ReadAllBytes(record));
        }
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ConditionCapture9234_commit_refuses_before_archive_drift_with_same_metadata(bool afterStaging)
    {
        using var f = ConditionCapture9234_CreateRunner();
        var before = f.ReadCurrent();
        var monitor = ConditionCapture9234_Monitor(f);
        var request = ConditionCapture9234_Request(f, before, monitor, 3);
        Directory.Delete(f.Sources, true);
        string record = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        var source = ConditionCapture9234_CurrentArchive(f, record);
        byte[] unchanged = File.ReadAllBytes(record);
        byte[] original = File.ReadAllBytes(source.Archive);
        DateTime timestamp = File.GetLastWriteTimeUtc(source.Archive);
        byte[] changed = original.ToArray();
        Assert.IsTrue(changed.Length > 0);
        changed[0] ^= 0x40;
        bool mutated = false;
        void ChangeArchive()
        {
            File.WriteAllBytes(source.Archive, changed);
            File.SetLastWriteTimeUtc(source.Archive, timestamp);
            Assert.AreEqual(original.LongLength, new FileInfo(source.Archive).Length);
            Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(source.Archive));
            mutated = true;
        }
        var fault = new StageFault9981(FileWorkspaceStoreFaultStage.AfterTempFileFlushed, (path, _) =>
        {
            if (afterStaging && string.Equals(path, record, StringComparison.Ordinal)) ChangeArchive();
        }, throwAfter: false);
        var store = f.CreateFaultingStore(fault);
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var preview = store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            Assert.IsNotNull(preview.Command);
            try
            {
                var counts = ConditionCapture9234_ObserveWriter(() =>
                {
                    var result = store.CommitWizardMutation(f.Owners, stamp, lease!, preview.Command!);
                    Assert.AreEqual(WorkspaceWizardOutcome.Unknown, result.Outcome, result.Error);
                    Assert.IsNull(result.Command);
                    Assert.IsNull(result.Receipt);
                }, beforeWriterAdmission: () =>
                {
                    if (!afterStaging) ChangeArchive();
                });
                Assert.IsTrue(mutated, "Change only after the commit's outer and nested observations succeeded.");
                Assert.IsTrue(counts.Admissions >= 3);
                CollectionAssert.AreEqual(changed, File.ReadAllBytes(source.Archive));
                CollectionAssert.AreEqual(unchanged, File.ReadAllBytes(record));
            }
            finally
            {
                File.WriteAllBytes(source.Archive, original);
                File.SetLastWriteTimeUtc(source.Archive, timestamp);
            }
        }
        // Resolve the uncertain response by lookup only; never retry the command.
        f.Reopen();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lookupLease));
        using (lookupLease)
        {
            var lookup = f.Store.LookupWizardMutation(f.Owners, stamp, lookupLease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.NotFound, lookup.Outcome, lookup.Error);
            Assert.IsNull(lookup.Command);
            Assert.IsNull(lookup.Receipt);
        }
        var recovered = f.ReadCurrent();
        Assert.AreEqual(before.ContentRevision, recovered.ContentRevision);
        Assert.AreEqual(before.SavedRevision, recovered.SavedRevision);
        Assert.AreEqual(before.Document.Content, recovered.Document.Content);
        var current = ConditionCapture9234_Monitor(f);
        Assert.AreEqual(monitor.PhysicalFilled, current.PhysicalFilled);
        Assert.AreEqual(monitor.StunFilled, current.StunFilled);
        CollectionAssert.AreEqual(unchanged, File.ReadAllBytes(record));
    }
}
