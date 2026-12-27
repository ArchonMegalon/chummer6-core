using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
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
