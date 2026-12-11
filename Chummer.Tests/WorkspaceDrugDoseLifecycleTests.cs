using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class WorkspaceDrugDoseLifecycleTests
{
    // Deliberately synthetic lifecycle facts. This is NOT a supported SR5 drug,
    // Charmer timing, a real Windows save, or proof of pharmacology coverage.
    internal static readonly Guid Target = Guid.Parse("5731f169-1169-436a-abcd-000000011169");
    internal static WorkspaceDrugDosePlan Plan() => new(Target, 1, new string('a', 64),
        "synthetic-lifecycle-test-only", "synthetic-route", new("synthetic-campaign", 100), 110, 120,
        [new("synthetic-attribute", 1)], WorkspaceDrugDoseAftermath.ResolvedNone);

    [TestMethod]
    public void Admitted_plan_consumes_once_and_expires_after_store_reopen()
    {
        using var c = new Context();
        var original = c.Saved;
        var request = c.ApplyRequest();
        var admission = c.Admit(Plan());
        var preview = c.Store.ObserveAdmittedDrugDose(c.Owners, c.Stamp, c.Lease, request, null, true, admission);
        Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
        Assert.AreEqual(original.Document.AuxiliaryStateDigest, c.Saved.Document.AuxiliaryStateDigest);
        Assert.AreEqual(original.Document.Content, c.Saved.Document.Content);
        var applied = c.Store.ObserveAdmittedDrugDose(c.Owners, c.Stamp, c.Lease, request, preview.Command, false, admission);
        Assert.AreEqual(WorkspaceWizardOutcome.Applied, applied.Outcome, applied.Error);
        c.Reopen();
        Assert.AreEqual(0m, c.Quantity);
        Assert.AreEqual(2L, c.Saved.ContentRevision);
        Assert.AreEqual(c.Saved.ContentRevision, c.Saved.SavedRevision);
        Assert.AreEqual(1, c.Saved.Document.AuxiliaryState.WorkspaceWizardReceipts!.Count);
        Assert.AreEqual(WorkspaceDrugDosePhase.Pending, c.Projection.Phase);
        Assert.AreEqual(0, c.Projection.Contributions.Count);
        Assert.IsTrue(c.Saved.Document.Content.Contains("keep unknown", StringComparison.Ordinal));
        Assert.AreEqual("synthetic-preserved", XDocument.Parse(c.Saved.Document.Content).Root!.Element("drugs")!.Element("drug")!.Element("recipe")!.Value);
        var replay = c.Store.LookupWizardMutation(c.Owners, c.Stamp, c.Lease, request);
        Assert.AreEqual(WorkspaceWizardOutcome.Replayed, replay.Outcome, replay.Error);
        Assert.AreEqual(JsonSerializer.Serialize(applied.Receipt), JsonSerializer.Serialize(replay.Receipt));
        var repeat = c.Store.CommitWizardMutation(c.Owners, c.Stamp, c.Lease, preview.Command!);
        Assert.AreEqual(WorkspaceWizardOutcome.Replayed, repeat.Outcome);
        Assert.AreEqual(0m, c.Quantity);
        c.Advance(110);
        Assert.AreEqual(WorkspaceDrugDosePhase.Active, c.Projection.Phase);
        Assert.AreEqual(1m, c.Projection.Contributions.Single().Delta);
        c.Advance(120);
        c.Reopen();
        Assert.AreEqual(WorkspaceDrugDosePhase.Expired, c.Projection.Phase);
        Assert.AreEqual(0, c.Projection.Contributions.Count);
        Assert.AreEqual(0m, c.Quantity);
        Assert.AreEqual(JsonSerializer.Serialize(applied.Receipt), JsonSerializer.Serialize(
            c.Store.LookupWizardMutation(c.Owners, c.Stamp, c.Lease, request).Receipt));
    }

    [TestMethod]
    public void Ordinary_apply_cannot_turn_plan_digest_into_rule_authority()
    {
        using var c = new Context();
        string before = JsonSerializer.Serialize(c.Saved);
        var request = c.ApplyRequest();
        var preview = c.Store.PreviewWizardMutation(c.Owners, c.Stamp, c.Lease, request);
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected, preview.Outcome);
        Assert.AreEqual(WorkspaceDrugDoseLifecycle.MissingAuthority, preview.Error);
        var forged = c.Store.CommitWizardMutation(c.Owners, c.Stamp, c.Lease, new(request, new string('b', 64)));
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected, forged.Outcome);
        Assert.AreEqual(before, JsonSerializer.Serialize(c.Saved));
        Assert.ThrowsExactly<InvalidOperationException>(() => c.Admit(Plan() with { Aftermath = WorkspaceDrugDoseAftermath.Unresolved }));
        Assert.ThrowsExactly<InvalidOperationException>(() => c.Admit(Plan() with { ExpiresAtSeconds = 110 }));
    }

    [TestMethod]
    public void Admission_binds_exact_owner_payload_auxiliary_revision_and_plan()
    {
        using var c = new Context();
        var saved = c.Saved;
        var plan = Plan();
        var admission = c.Admit(plan);
        var request = c.ApplyRequest();
        void Refuse(WorkspaceStoredDocument changed, WorkspaceWizardRequest action) =>
            Assert.ThrowsExactly<InvalidOperationException>(() => WorkspaceDrugDoseLifecycle.BuildAdmitted(
                c.Owners, c.Stamp, c.Lease, changed, action, admission, out _));
        Refuse(saved with { ContentRevision = 2, SavedRevision = 2 }, request with { ExpectedContentRevision = 2 });
        Refuse(saved with { Document = new(saved.Document.Content.Replace("keep unknown", "edited", StringComparison.Ordinal), "sr5") }, request);
        Refuse(saved with { Document = saved.Document with { State = saved.Document.State with { AuxiliaryState = new() { ExtensionData = new Dictionary<string, JsonElement> { ["unrelated"] = JsonSerializer.SerializeToElement("edited") } } } } }, request);
        Refuse(saved, request with { Action = new WorkspaceDrugDoseApply(Target, new string('b', 64), plan.ConsumedAt) });
        Refuse(saved, request with { Action = new WorkspaceDrugDoseApply(Target, WorkspaceDrugDoseLifecycle.PlanDigest(plan), new("other-campaign", 100)) });
        var foreign = new LocalOwnerContextAccessor();
        Assert.IsTrue(foreign.TryAcquire(foreign.Capture(), out var foreignLease));
        using (foreignLease)
            Assert.ThrowsExactly<InvalidOperationException>(() => WorkspaceDrugDoseLifecycle.BuildAdmitted(
                foreign, foreign.Capture(), foreignLease!, saved, request, admission, out _));
        var mutable = new List<WorkspaceDrugDoseContribution> { new("synthetic-attribute", 1) };
        var frozen = c.Admit(plan with { Contributions = mutable });
        mutable[0] = new("synthetic-attribute", 99);
        var result = WorkspaceDrugDoseLifecycle.BuildAdmitted(c.Owners, c.Stamp, c.Lease, saved, request, frozen, out _);
        var state = WorkspaceDrugDoseLifecycle.Read(saved with { Document = result, ContentRevision = 2, SavedRevision = 2 }, c.Stamp.Owner)!;
        Assert.AreEqual(1m, state.Instances.Single().Plan.Contributions.Single().Delta);
    }

    [TestMethod]
    public void Clock_is_explicit_forward_only_and_operation_identity_cannot_be_reused()
    {
        using var c = new Context();
        var request = c.ApplyRequest();
        c.Apply();
        var current = WorkspaceDrugDoseLifecycle.Read(c.Saved, c.Stamp.Owner)!.Time;
        foreach (var time in new[] { new WorkspaceDrugDoseTime(current.ClockId, 99), current, new("other-campaign", 110) })
        {
            var invalid = new WorkspaceWizardRequest(c.Saved.Id, c.Saved.ContentRevision, Guid.NewGuid(), new WorkspaceDrugDoseAdvanceTime(current, time));
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected, c.Store.PreviewWizardMutation(c.Owners, c.Stamp, c.Lease, invalid).Outcome);
        }
        var conflict = request with { Action = new WorkspaceDrugDoseApply(Target, new string('c', 64), current) };
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected, c.Store.LookupWizardMutation(c.Owners, c.Stamp, c.Lease, conflict).Outcome);
        var a = new WorkspaceWizardRequest(c.Saved.Id, c.Saved.ContentRevision, Guid.NewGuid(),
            new WorkspaceDrugDoseAdvanceTime(current, current with { Seconds = 110 }));
        var preview = c.Store.PreviewWizardMutation(c.Owners, c.Stamp, c.Lease, a);
        c.Advance(105);
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected,
            c.Store.CommitWizardMutation(c.Owners, c.Stamp, c.Lease, preview.Command!).Outcome);
        Assert.AreEqual(105L, WorkspaceDrugDoseLifecycle.Read(c.Saved, c.Stamp.Owner)!.Time.Seconds);
    }

    [TestMethod]
    public void Generic_save_cannot_remove_state_and_tampered_receipts_fail_closed()
    {
        using var c = new Context();
        c.Apply();
        var saved = c.Saved;
        var data = new Dictionary<string, JsonElement>(saved.Document.AuxiliaryState.ExtensionData!);
        data.Remove(WorkspaceDrugDoseLifecycle.StateKey);
        var erased = saved.Document with { State = saved.Document.State with { AuxiliaryState = saved.Document.AuxiliaryState with { ExtensionData = data } } };
        Assert.IsFalse(c.Store.ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(saved.Id, saved.ContentRevision,
            saved.Document.AuxiliaryStateDigest, erased).Success);
        var state = WorkspaceDrugDoseLifecycle.Read(saved, c.Stamp.Owner)!;
        data[WorkspaceDrugDoseLifecycle.StateKey] = JsonSerializer.SerializeToElement(state with { Time = state.Time with { Seconds = 999 } });
        var tampered = saved with { Document = erased with { State = erased.State with { AuxiliaryState = erased.AuxiliaryState with { ExtensionData = data } } } };
        Assert.IsFalse(WorkspaceDrugDoseLifecycle.IsValidState(tampered, c.Stamp.Owner));
        using var unknown = JsonDocument.Parse(JsonSerializer.Serialize(state).Replace("\"Version\":1", "\"Version\":1,\"UnsupportedCrash\":true", StringComparison.Ordinal));
        data[WorkspaceDrugDoseLifecycle.StateKey] = unknown.RootElement.Clone();
        Assert.IsFalse(WorkspaceDrugDoseLifecycle.IsValidState(tampered, c.Stamp.Owner), "Unknown lifecycle facts must not be discarded.");
        var noReceipt = saved with { Document = saved.Document with { State = saved.Document.State with {
            AuxiliaryState = saved.Document.AuxiliaryState with { WorkspaceWizardReceipts = [] } } } };
        Assert.IsFalse(WorkspaceDrugDoseLifecycle.IsValidState(noReceipt, c.Stamp.Owner));
        var imported = saved with { LocalHistory = new("synthetic-import", saved.ContentRevision, new string('f', 64)) };
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected, WorkspaceDrugDoseLifecycle.Lookup(imported, c.Stamp.Owner, c.ApplyRequest(1)).Outcome);
        Assert.AreEqual(saved.Document.AuxiliaryStateDigest, c.Saved.Document.AuxiliaryStateDigest);
    }

    [TestMethod]
    public void Fresh_store_refuses_tampered_lifecycle_bytes()
    {
        using var c = new Context();
        c.Apply();
        string path = Path.Combine(c.DirectoryPath, "workspaces", c.Id.Value + ".json");
        string original = File.ReadAllText(path);
        string tampered = original.Replace("synthetic-attribute", "tampered-attribute", StringComparison.Ordinal);
        Assert.AreNotEqual(original, tampered);
        File.WriteAllText(path, tampered);
        c.Reopen();
        Assert.IsFalse(c.Store.Get(c.Id).Success);
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected,
            c.Store.LookupWizardMutation(c.Owners, c.Stamp, c.Lease, c.ApplyRequest(1)).Outcome);
    }

    [TestMethod]
    public void Insufficient_inventory_and_overlapping_plans_do_not_consume()
    {
        using var c = new Context(quantity: 2);
        var tooMuch = Plan() with { Doses = 3 };
        var request = c.ApplyRequest(plan: tooMuch);
        var rejected = c.Store.ObserveAdmittedDrugDose(c.Owners, c.Stamp, c.Lease, request, null, true, c.Admit(tooMuch));
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected, rejected.Outcome);
        Assert.AreEqual(2m, c.Quantity);
        c.Apply();
        var overlap = c.ApplyRequest(operation: Guid.NewGuid());
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected,
            c.Store.ObserveAdmittedDrugDose(c.Owners, c.Stamp, c.Lease, overlap, null, true, c.Admit(Plan())).Outcome);
        Assert.AreEqual(1m, c.Quantity);
        c.Advance(120);
        var next = Plan() with { ConsumedAt = new("synthetic-campaign", 120), StartsAtSeconds = 125, ExpiresAtSeconds = 130 };
        var nextRequest = c.ApplyRequest(operation: Guid.NewGuid(), plan: next);
        var admission = c.Admit(next);
        var preview = c.Store.ObserveAdmittedDrugDose(c.Owners, c.Stamp, c.Lease, nextRequest, null, true, admission);
        Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
        Assert.AreEqual(WorkspaceWizardOutcome.Applied,
            c.Store.ObserveAdmittedDrugDose(c.Owners, c.Stamp, c.Lease, nextRequest, preview.Command, false, admission).Outcome);
        Assert.AreEqual(0m, c.Quantity);
    }

    [TestMethod]
    public void Foreign_owner_and_cancelled_confirmation_leave_the_original_untouched()
    {
        using var c = new Context();
        var saved = c.Saved;
        var request = c.ApplyRequest();
        var admission = c.Admit(Plan());
        var preview = c.Store.ObserveAdmittedDrugDose(c.Owners, c.Stamp, c.Lease, request, null, true, admission);
        var foreign = new LocalOwnerContextAccessor();
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected, c.Store.ObserveAdmittedDrugDose(
            foreign, c.Stamp, c.Lease, request, preview.Command, false, admission).Outcome);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => c.Store.ObserveAdmittedDrugDose(
            c.Owners, c.Stamp, c.Lease, request, preview.Command, false, admission, cancellation.Token));
        Assert.AreEqual(JsonSerializer.Serialize(saved), JsonSerializer.Serialize(c.Saved));
    }

    [TestMethod]
    public void Interrupted_publication_recovers_the_original_receipt_without_reapplication()
    {
        foreach (var stage in new[] { FileWorkspaceStoreFaultStage.AfterTempFileFlushed, FileWorkspaceStoreFaultStage.AfterTargetReplaced })
        {
            var fault = new Fault(stage);
            using var c = new Context(fault: fault);
            var request = c.ApplyRequest();
            var admission = c.Admit(Plan());
            var preview = c.Store.ObserveAdmittedDrugDose(c.Owners, c.Stamp, c.Lease, request, null, true, admission);
            fault.Armed = true;
            var result = c.Store.ObserveAdmittedDrugDose(c.Owners, c.Stamp, c.Lease, request, preview.Command, false, admission);
            Assert.IsFalse(fault.Armed, "The selected publication fault must actually fire.");
            c.Reopen();
            var lookup = c.Store.LookupWizardMutation(c.Owners, c.Stamp, c.Lease, request);
            if (stage == FileWorkspaceStoreFaultStage.AfterTempFileFlushed)
            {
                Assert.AreEqual(WorkspaceWizardOutcome.NotFound, lookup.Outcome, result.Error);
                Assert.AreEqual(1m, c.Quantity);
                Assert.IsNull(c.Saved.Document.AuxiliaryState.WorkspaceWizardReceipts);
            }
            else
            {
                Assert.IsTrue(result.Outcome is WorkspaceWizardOutcome.Applied or WorkspaceWizardOutcome.Replayed, result.Error);
                Assert.AreEqual(WorkspaceWizardOutcome.Replayed, lookup.Outcome, lookup.Error);
                Assert.AreEqual(JsonSerializer.Serialize(result.Receipt), JsonSerializer.Serialize(lookup.Receipt));
                Assert.AreEqual(0m, c.Quantity);
                Assert.AreEqual(1, c.Saved.Document.AuxiliaryState.WorkspaceWizardReceipts!.Count);
            }
        }
    }

    internal sealed class Fault(FileWorkspaceStoreFaultStage stage) : IFileWorkspaceStoreFaultInjector
    {
        public bool Armed { get; set; }
        public void OnStage(FileWorkspaceStoreFaultStage current, string target, string temp)
        { if (Armed && current == stage) { Armed = false; throw new IOException("Synthetic interruption"); } }
    }

    internal sealed class Context : IDisposable
    {
        internal static readonly Guid ApplicationId = Guid.Parse("c5ce170e-01ef-4bdb-b055-ae2a35a761d6");
        internal readonly string DirectoryPath;
        internal readonly LocalOwnerContextAccessor Owners = new();
        internal readonly OwnerContextStamp Stamp;
        internal readonly IOwnerContextLease Lease;
        internal FileWorkspaceStore Store;
        internal readonly CharacterWorkspaceId Id = new("dose-lifecycle-test");
        private readonly bool cleanup;
        internal Context(decimal quantity = 1, Fault? fault = null, string? directory = null, bool reopen = false,
            string? characterXml = null, string? payloadKind = null)
        {
            DirectoryPath = directory ?? Path.Combine(Path.GetTempPath(), "chummer-dose-lifecycle-" + Guid.NewGuid().ToString("N"));
            cleanup = directory is null;
            Directory.CreateDirectory(DirectoryPath);
            Stamp = Owners.Capture();
            Assert.IsTrue(Owners.TryAcquire(Stamp, out var lease)); Lease = lease!;
            Store = fault is null ? new(DirectoryPath) : new(DirectoryPath, fault);
            if (reopen) return;
            var doc = new WorkspaceDocument(characterXml ?? $"<character><created>True</created><unknown>keep unknown</unknown><drugs><drug><guid>{Target}</guid><quantity>{quantity}</quantity><recipe>synthetic-preserved</recipe></drug></drugs></character>", "sr5");
            if (payloadKind is not null)
                doc = doc with { State = new WorkspaceDocumentState("sr5", 1, payloadKind, doc.Content) };
            var created = Store.CreateWorkspaceDocument(Id, doc);
            Assert.IsTrue(created.Success, created.Error);
            Assert.IsTrue(Store.SaveCheckpoint(Id, 1).Success);
        }
        internal WorkspaceStoredDocument Saved { get { var r = Store.Get(Id); Assert.IsTrue(r.Success, r.Error); return r.Value!; } }
        internal decimal Quantity => decimal.Parse(XDocument.Parse(Saved.Document.Content).Root!.Element("drugs")!.Element("drug")!.Element("quantity")!.Value, System.Globalization.CultureInfo.InvariantCulture);
        internal WorkspaceDrugDoseProjection Projection => WorkspaceDrugDoseLifecycle.Project(Saved, Stamp.Owner).Single();
        internal WorkspaceDrugDoseLifecycle.Admission Admit(WorkspaceDrugDosePlan plan) => WorkspaceDrugDoseLifecycle.AdmitResolvedPlan(Owners, Stamp, Lease, Saved, plan);
        internal WorkspaceWizardRequest ApplyRequest(long? revision = null, Guid? operation = null, WorkspaceDrugDosePlan? plan = null)
        { plan ??= Plan(); return new(Id, revision ?? Saved.ContentRevision, operation ?? ApplicationId, new WorkspaceDrugDoseApply(Target, WorkspaceDrugDoseLifecycle.PlanDigest(plan), plan.ConsumedAt)); }
        internal WorkspaceWizardReceipt Apply()
        {
            var request = ApplyRequest(); var admission = Admit(Plan());
            var p = Store.ObserveAdmittedDrugDose(Owners, Stamp, Lease, request, null, true, admission);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, p.Outcome, p.Error);
            var r = Store.ObserveAdmittedDrugDose(Owners, Stamp, Lease, request, p.Command, false, admission);
            Assert.AreEqual(WorkspaceWizardOutcome.Applied, r.Outcome, r.Error); return r.Receipt!;
        }
        internal void Advance(long seconds)
        {
            var saved = Saved; var time = WorkspaceDrugDoseLifecycle.Read(saved, Stamp.Owner)!.Time;
            var request = new WorkspaceWizardRequest(Id, saved.ContentRevision, Guid.NewGuid(), new WorkspaceDrugDoseAdvanceTime(time, time with { Seconds = seconds }));
            var p = Store.PreviewWizardMutation(Owners, Stamp, Lease, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, p.Outcome, p.Error);
            var r = Store.CommitWizardMutation(Owners, Stamp, Lease, p.Command!);
            Assert.AreEqual(WorkspaceWizardOutcome.Applied, r.Outcome, r.Error);
        }
        internal void Reopen() => Store = new(DirectoryPath);
        public void Dispose() { Lease.Dispose(); if (cleanup) Directory.Delete(DirectoryPath, true); }
    }
}
