using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    [TestMethod]
    public void Local_adoption_listing_distinguishes_frozen_rules_without_claiming_or_hiding_fresh_runners()
    {
        // Existing production capture fixture: a real local runner with retained
        // owner-bound rules, not a relabelled portable file or a guessed name.
        using var f = new SavedRunner(false);
        var fresh = f.Store.CreateWorkspaceDocument(new WorkspaceDocument(CreatePriorityImport10101(f.Sources), "sr5"));
        Assert.IsTrue(fresh.Success, fresh.Error);
        var freshId = fresh.Entry!.Value.Id;
        string path = Path.Combine(f.State, "workspaces", f.Id.Value + ".json");
        byte[] before = File.ReadAllBytes(path);
        var account = new OwnerScope("local-adoption-list-test-account");
        f.Owners.Set(account);
        var stamp = f.Owners.Capture();
        var port = (IWorkspaceLocalAdoptionReadCapability)f.Store;
        Assert.IsFalse(((IWorkspaceStoreInventory)f.Store).Inspect().Success,
            "The old strict inventory must demonstrate the pre-review refusal.");
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var result = port.ListLocalAdoptionCandidates(f.Owners, stamp, lease!);
            Assert.IsTrue(result.Success);
            Assert.AreEqual(WorkspaceLocalAdoptionCandidateKind.FrozenRulesUnsupported,
                result.Value!.Single(row => row.Runner.Id == f.Id).Kind);
            Assert.AreEqual(WorkspaceLocalAdoptionCandidateKind.ReviewRequired,
                result.Value!.Single(row => row.Runner.Id == freshId).Kind);
            Assert.IsTrue(result.Value!.All(row => row.Runner.ContentRevision == 0 && row.Runner.SavedRevision == 0),
                "A display row must not confer editing authority.");
            var foreign = port.ListLocalAdoptionCandidates(f.Owners,
                stamp with { Owner = new OwnerScope("another-list-test-account") }, lease!);
            Assert.IsFalse(foreign.Success);
            Assert.IsNull(foreign.Value, "Wrong-owner metadata or refusal reasons escaped.");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            bool canceled = false;
            try { port.ListLocalAdoptionCandidates(f.Owners, stamp, lease!, cancellation.Token); }
            catch (OperationCanceledException) { canceled = true; }
            Assert.IsTrue(canceled);
            using var duringRead = new CancellationTokenSource();
            var cancelingStore = f.CreateFaultingStore(new CancelLocalAdoptionListing(duringRead));
            canceled = false;
            try
            {
                ((IWorkspaceLocalAdoptionReadCapability)cancelingStore)
                    .ListLocalAdoptionCandidates(f.Owners, stamp, lease!, duringRead.Token);
            }
            catch (OperationCanceledException) { canceled = true; }
            Assert.IsTrue(canceled, "Cancellation after reading metadata must suppress its refusal result.");
            using var unavailableFile = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            var unavailable = port.ListLocalAdoptionCandidates(f.Owners, stamp, lease!);
            Assert.IsFalse(unavailable.Success);
            Assert.IsNull(unavailable.Value, "Storage failure must not return a partial unsupported result.");
            Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, unavailable.Outcome);
        }
        var adoption = new WorkspaceLocalAdoptionService(f.Store, f.Owners);
        Assert.IsNull(adoption.Review(stamp, f.Id), "Metadata must not bypass frozen-rule admission.");
        var review = adoption.Review(stamp, freshId);
        Assert.IsNotNull(review, "A fresh ordinary local runner lost the existing adoption path.");
        Assert.AreEqual(WorkspaceLocalAdoptionOutcome.Applied, adoption.Confirm(stamp, review!, true).Outcome);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        Assert.AreEqual(WorkspaceOperationOutcome.Missing, f.Store.Get(account, f.Id).Outcome);
        f.Owners.Set(new OwnerScope("another-list-test-account"));
        f.Owners.Set(account);
        Assert.IsTrue(f.Owners.TryAcquire(f.Owners.Capture(), out var currentLease));
        using (currentLease)
        {
            var stale = port.ListLocalAdoptionCandidates(f.Owners, stamp, currentLease!);
            Assert.IsFalse(stale.Success);
            Assert.IsNull(stale.Value, "An account A-B-A transition revived old refusal data.");
        }
    }

    private sealed class CancelLocalAdoptionListing(CancellationTokenSource cancellation)
        : Chummer.Infrastructure.Workspaces.IFileWorkspaceStoreFaultInjector
    {
        public void OnStage(Chummer.Infrastructure.Workspaces.FileWorkspaceStoreFaultStage stage,
            string targetPath, string tempPath)
        {
            if (stage == Chummer.Infrastructure.Workspaces.FileWorkspaceStoreFaultStage.BeforeLocalRosterPublication)
                cancellation.Cancel();
        }
    }

}
