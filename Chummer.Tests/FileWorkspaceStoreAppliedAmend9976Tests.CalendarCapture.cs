using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    private static SavedRunner CalendarCapture9049_CreateRunner()
        => new(false, authenticatedHistory: true, createImport: sources =>
        {
            var character = XElement.Parse(CreatePriorityImport10101(sources));
            character.Element("calendar")?.Remove();
            character.Add(new XElement("calendar", new XElement("week",
                new XElement("guid", "90490000-0000-0000-0000-000000000001"),
                new XElement("year", 2076), new XElement("week", 10),
                new XElement("notes", "Keep this original week"),
                new XElement("notesColor", CharacterCareerCalendarRules.DefaultNotesColor))));
            return character.ToString(SaveOptions.DisableFormatting);
        });

    private static WorkspaceWizardRequest CalendarCapture9049_Request(SavedRunner f, WorkspaceStoredDocument saved)
    {
        var weeks = XElement.Parse(saved.Document.Content).Element("calendar")!.Elements("week")
            .Select(week => week.ToString(SaveOptions.DisableFormatting)).ToArray();
        Assert.IsTrue(CharacterCareerCalendarRules.TryCreateCalendar(true,
            CharacterCareerCalendarRules.PinnedSourceAuthority, weeks, out var calendar));
        var action = new WorkspaceCalendarAdd(calendar.Revision, calendar.SourceAuthorityDigest,
            new CharacterCareerCalendarWeekIdentity(Guid.Parse("90490000-0000-0000-0000-000000000002")), 0, 0);
        return new(f.Id, saved.ContentRevision,
            WorkspaceWizardTransaction.OperationIdentity(f.Id, saved.ContentRevision, action), action);
    }

    private static Dictionary<string, byte[]> CalendarCapture9049_State(SavedRunner f)
        => Directory.GetFiles(f.State, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes, StringComparer.Ordinal);

    private static void CalendarCapture9049_AssertState(SavedRunner f, IReadOnlyDictionary<string, byte[]> expected)
    {
        CollectionAssert.AreEquivalent(expected.Keys.ToArray(), Directory.GetFiles(f.State, "*", SearchOption.AllDirectories));
        foreach (var (path, bytes) in expected)
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path), Path.GetFileName(path));
    }

    private static void CalendarCapture9049_AssertNestedRead(Action operation)
    {
        int thread = Environment.CurrentManagedThreadId;
        int admissions = 0, imports = 0;
        bool observed = false;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (Environment.CurrentManagedThreadId != thread || observed) return;
                if (activity.OperationName == "record-rule-sources") admissions++;
                if (activity.OperationName == "record-capture-import") imports++;
                // Snapshot the initial nested read, before any independent writer admission.
                if (activity.OperationName == "retained-read-revalidation") observed = true;
            }
        };
        ActivitySource.AddActivityListener(listener);
        operation();
        Assert.IsTrue(observed, "The complete nested read must reach its observation fence.");
        Assert.AreEqual(2, admissions, "Both retained source admissions must still run.");
        Assert.AreEqual(1, imports, "Each invocation must decode its current capture once, then lend it only to its nested read.");
    }

    [TestMethod]
    public void CalendarCapture9049_add_preview_and_commit_share_only_the_same_invocation_capture()
    {
        using var f = CalendarCapture9049_CreateRunner();
        var saved = f.ReadCurrent();
        var request = CalendarCapture9049_Request(f, saved);
        Directory.Delete(f.Sources, true);
        var before = CalendarCapture9049_State(f);
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        WorkspaceWizardReceipt receipt;
        using (lease)
        {
            WorkspaceWizardCommand? command = null;
            // Repeating the same review must still import once on each call.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                CalendarCapture9049_AssertNestedRead(() =>
                {
                    var preview = f.Store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
                    Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
                    Assert.IsNotNull(preview.Command);
                    Assert.IsNull(preview.Receipt);
                    command = preview.Command;
                });
                CalendarCapture9049_AssertState(f, before);
            }
            WorkspaceWizardResult? committed = null;
            CalendarCapture9049_AssertNestedRead(() =>
                committed = f.Store.CommitWizardMutation(f.Owners, stamp, lease!, command!));
            Assert.IsNotNull(committed);
            Assert.AreEqual(WorkspaceWizardOutcome.Applied, committed.Outcome, committed.Error);
            Assert.IsNotNull(committed.Receipt);
            receipt = committed.Receipt;
        }
        var after = f.ReadCurrent();
        Assert.AreEqual(saved.ContentRevision + 1, after.ContentRevision);
        Assert.AreEqual(after.ContentRevision, after.SavedRevision);
        var weeks = XElement.Parse(after.Document.Content).Element("calendar")!.Elements("week").ToArray();
        Assert.AreEqual(2, weeks.Length);
        var added = weeks.Single(week => Guid.Parse(week.Element("guid")!.Value)
            == ((WorkspaceCalendarAdd)request.Action).NewIdentity.WeekId);
        Assert.AreEqual("2076", added.Element("year")!.Value);
        Assert.AreEqual("11", added.Element("week")!.Value);
        Assert.AreEqual(WorkspaceWizardTransaction.RequestDigest(request), receipt.CommandDigest);
        Assert.AreEqual(receipt, after.Document.AuxiliaryState.WorkspaceWizardReceipts!.Single());
        var published = CalendarCapture9049_State(f);
        f.Reopen();
        Assert.AreEqual(after.Document.Content, f.ReadCurrent().Document.Content);
        CalendarCapture9049_AssertState(f, published);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CalendarCapture9049_add_refuses_same_metadata_archive_drift_between_admissions(bool commit)
    {
        using var f = CalendarCapture9049_CreateRunner();
        var request = CalendarCapture9049_Request(f, f.ReadCurrent());
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var preview = f.Store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            Assert.IsNotNull(preview.Command);
            var before = CalendarCapture9049_State(f);
            string record = before.Keys.Single(path => Path.GetFileName(path) == f.Id.Value + ".json");
            using var document = JsonDocument.Parse(before[record]);
            string digest = document.RootElement.GetProperty("RetainedRuleSources")
                .GetProperty("CurrentEnvironment").GetProperty("CaptureDigest").GetString()!;
            string archive = before.Keys.Single(path => Path.GetFileName(path) == digest["sha256:".Length..] + ".bin");
            DateTime timestamp = File.GetLastWriteTimeUtc(archive);
            byte[] changed = before[archive].ToArray();
            Assert.IsTrue(changed.Length > 0);
            changed[0] ^= 0x40;
            bool mutated = false;
            try
            {
                var counts = ObserveRunContactsSourceReads(() =>
                {
                    var result = commit
                        ? f.Store.CommitWizardMutation(f.Owners, stamp, lease!, preview.Command!)
                        : f.Store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
                    Assert.AreEqual(WorkspaceWizardOutcome.Rejected, result.Outcome, result.Error);
                    Assert.IsNull(result.Command);
                    Assert.IsNull(result.Receipt);
                }, beforeSecondAdmission: imports =>
                {
                    Assert.AreEqual(1, imports, "Change bytes only after the outer admission has decoded the capture.");
                    File.WriteAllBytes(archive, changed);
                    File.SetLastWriteTimeUtc(archive, timestamp);
                    Assert.AreEqual(before[archive].LongLength, new FileInfo(archive).Length);
                    Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(archive));
                    mutated = true;
                });
                Assert.IsTrue(mutated);
                Assert.AreEqual(2, counts.Admissions);
                Assert.AreEqual(1, counts.Imports);
                Assert.AreEqual(0, counts.Revalidations, "Fresh byte drift must refuse the nested admission.");
                CalendarCapture9049_AssertState(f, new Dictionary<string, byte[]>(before) { [archive] = changed });
            }
            finally
            {
                File.WriteAllBytes(archive, before[archive]);
                File.SetLastWriteTimeUtc(archive, timestamp);
            }
            var lookup = f.Store.LookupWizardMutation(f.Owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.NotFound, lookup.Outcome, lookup.Error);
            Assert.IsNull(lookup.Receipt);
            CalendarCapture9049_AssertState(f, before);
        }
    }

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void CalendarCapture9049_add_cancellation_refuses_without_publication(bool commit, bool betweenAdmissions)
    {
        using var f = CalendarCapture9049_CreateRunner();
        var request = CalendarCapture9049_Request(f, f.ReadCurrent());
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var preview = f.Store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            Assert.IsNotNull(preview.Command);
            var before = CalendarCapture9049_State(f);
            using var cancellation = new CancellationTokenSource();
            var counts = ObserveRunContactsSourceReads(() =>
            {
                var result = commit
                    ? f.Store.CommitWizardMutation(f.Owners, stamp, lease!, preview.Command!, cancellation.Token)
                    : f.Store.PreviewWizardMutation(f.Owners, stamp, lease!, request, cancellation.Token);
                Assert.AreEqual(WorkspaceWizardOutcome.Rejected, result.Outcome, result.Error);
                Assert.IsNull(result.Command);
                Assert.IsNull(result.Receipt);
            }, beforeSecondAdmission: imports =>
            {
                Assert.AreEqual(1, imports);
                if (betweenAdmissions) cancellation.Cancel();
            }, duringReadRevalidation: revalidations =>
            {
                Assert.AreEqual(1, revalidations);
                if (!betweenAdmissions) cancellation.Cancel();
            });
            Assert.IsTrue(cancellation.IsCancellationRequested);
            Assert.AreEqual(2, counts.Admissions);
            Assert.AreEqual(1, counts.Imports);
            Assert.AreEqual(betweenAdmissions ? 0 : 1, counts.Revalidations);
            CalendarCapture9049_AssertState(f, before);
            var lookup = f.Store.LookupWizardMutation(f.Owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.NotFound, lookup.Outcome, lookup.Error);
            Assert.IsNull(lookup.Receipt);
            CalendarCapture9049_AssertState(f, before);
        }
    }
}
