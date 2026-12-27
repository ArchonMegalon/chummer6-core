using System.Runtime.ExceptionServices;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Tx = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow("preview")]
    [DataRow("attributes")]
    [DataRow("skills")]
    public void Wizard_cancellation_while_queued_does_not_publish(string operation)
    {
        using var context = ReviewedApplyContext4637();
        var prepared = CompleteLeasedProjection(context, context.Queries);
        var writes = new WizardCancellationWrites();
        int dice = 0;
        var store = FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(
            context.Directory, context.Queries, writes, () => { Interlocked.Increment(ref dice); return 6; });
        var owners = prepared.Owners;
        var stamp = owners.Capture();
        WorkspaceStoredDocument before;
        WorkspaceWizardRequest request;
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            before = store.ReadNaturalRecovery(owners, lease!, context.WorkspaceId, context.Resolver,
                (saved, _, _, _) => saved);
            request = LeasedProjectionCalendar(before);
            // Prove the same authorized call is available before introducing contention.
            if (operation == "preview")
            {
                var preview = store.PreviewWizardMutation(owners, stamp, lease!, request);
                Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome);
                Assert.IsNotNull(preview.Command);
            }
            else
            {
                var catalog = store.ReadWizardAdvancement(owners, stamp, lease!, context.WorkspaceId,
                    before.ContentRevision, attributes: operation == "attributes");
                Assert.AreEqual(WorkspaceWizardOutcome.Available, catalog.Outcome);
            }
        }
        var committed = PersistedBytes925(context);

        // A separate owner accessor for the same owner avoids queuing on the
        // fixture's owner monitor instead of the actual workspace operation.
        var holder = new CharacterCreationAttributesServiceTests.AllocationOwners();
        Assert.IsTrue(holder.TryAcquire(holder.Capture(), out var heldLease));
        using (heldLease)
        {
            store.ReadNaturalRecovery(holder, heldLease!, context.WorkspaceId, context.Resolver,
                (saved, _, _, _) =>
                {
                    CancelQueuedWorkspaceOperation(owners, (expected, queuedLease, token) =>
                    {
                        if (operation == "preview")
                        {
                            var rejected = store.PreviewWizardMutation(owners, expected, queuedLease, request, token);
                            Assert.AreEqual(WorkspaceWizardOutcome.Rejected, rejected.Outcome);
                            Assert.IsNull(rejected.Command);
                            Assert.IsNull(rejected.Receipt);
                        }
                        else
                        {
                            var canceled = Assert.ThrowsExactly<OperationCanceledException>(() =>
                                store.ReadWizardAdvancement(owners, expected, queuedLease, context.WorkspaceId,
                                    before.ContentRevision, attributes: operation == "attributes", cancellationToken: token));
                            Assert.AreEqual(token, canceled.CancellationToken);
                        }
                    });
                    Assert.AreEqual(0, writes.Stages);
                    Assert.AreEqual(0, dice);
                    return saved;
                });
        }

        // The holder owns the exclusive workspace .lock until the read exits.
        // Compare every file immediately after release and before any new read.
        AssertPersistedBytes925(context, committed);

        Assert.IsTrue(owners.TryAcquire(stamp, out lease));
        using (lease)
        {
            var after = store.ReadNaturalRecovery(owners, lease!, context.WorkspaceId, context.Resolver,
                (saved, _, _, _) => saved);
            Assert.AreEqual(JsonSerializer.Serialize(before), JsonSerializer.Serialize(after));
        }
        Assert.AreEqual(0, owners.ActiveLeases);
        Assert.AreEqual(0, holder.ActiveLeases);
        Assert.AreEqual(0, writes.Stages);
        Assert.AreEqual(0, dice);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    public void Retained_natural_recovery_cancellation_while_queued_returns_unknown_without_publication()
    {
        using var context = ReviewedApplyContext4637();
        var prepared = CompleteLeasedProjection(context, context.Queries);
        int dice = 0;
        var store = FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(
            context.Directory, context.Queries, FileWorkspaceStoreFaultInjector.None,
            () => { Interlocked.Increment(ref dice); return 6; });
        var owners = prepared.Owners;
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var setupLease));
        using (setupLease)
        {
            // Reuse the recovery fixture's real damage and calendar workflow so
            // the contender carries a plannable retained command, not a stub.
            WorkspaceStoredDocument Read() => store.ReadNaturalRecovery(owners, setupLease!, context.WorkspaceId,
                context.Resolver, (saved, _, _, _) => saved);
            void Commit(WorkspaceWizardRequest mutation)
            {
                var preview = store.PreviewWizardMutation(owners, stamp, setupLease!, mutation);
                Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome);
                Assert.IsNotNull(preview.Command);
                var applied = store.CommitWizardMutation(owners, stamp, setupLease!, preview.Command!);
                Assert.AreEqual(WorkspaceWizardOutcome.Applied, applied.Outcome);
                Assert.AreEqual(mutation.OperationId, applied.Receipt!.OperationId);
            }
            var original = Read();
            var monitor = store.ReadNaturalRecovery(owners, setupLease!, context.WorkspaceId, context.Resolver,
                (saved, sources, _, _) => CharacterCurrentConditionMonitorQuery.Project(saved, sources));
            Assert.IsTrue(monitor.SourceDerivedEditAvailable);
            Assert.AreEqual(0, monitor.StunFilled);
            Commit(new(context.WorkspaceId, original.ContentRevision, Guid.NewGuid(),
                new WorkspaceConditionCorrection(false, monitor.StunFilled, monitor.StunTrack, 2,
                    monitor.SourceAuthorityDigest!, true)));
            Commit(LeasedProjectionCalendar(Read()));
        }
        var writes = new WizardCancellationWrites();
        store = FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(
            context.Directory, context.Queries, writes, () => { Interlocked.Increment(ref dice); return 6; });
        var start = new DateTimeOffset(2081, 3, 20, 0, 0, 0, TimeSpan.Zero);
        var request = new Sr5RecoveryRequest(context.WorkspaceId, Guid.NewGuid(), Guid.NewGuid(),
            Sr5RecoveryAction.Reserve, CharacterSr5HealingTrack.Stun, start, start);
        WorkspaceStoredDocument before;
        Sr5RecoveryCommand command;
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            before = store.ReadNaturalRecovery(owners, lease!, context.WorkspaceId, context.Resolver,
                (saved, _, _, _) => saved);
            var review = store.ReadNaturalRecovery(owners, lease!, context.WorkspaceId, context.Resolver,
                (saved, sources, runtime, binding, current) =>
                    Tx.Review(stamp.Owner, saved, request, sources, runtime, binding, current));
            Assert.IsTrue(review.Activity.Quote.CanPlan);
            Assert.AreEqual(2, review.Activity.Quote.DamageBoxesBefore);
            command = review.Command with { ExplicitlyConfirmed = true };
            Assert.IsTrue(Tx.ValidCommand(command));
            Assert.IsFalse(string.IsNullOrEmpty(command.CurrentEnvironmentDigest));
        }
        var committed = PersistedBytes925(context);
        var holder = new CharacterCreationAttributesServiceTests.AllocationOwners();
        Assert.IsTrue(holder.TryAcquire(holder.Capture(), out var heldLease));
        using (heldLease)
        {
            store.ReadNaturalRecovery(holder, heldLease!, context.WorkspaceId, context.Resolver,
                (saved, _, _, _) =>
                {
                    CancelQueuedWorkspaceOperation(owners, (_, queuedLease, token) =>
                    {
                        var result = store.ExecuteNaturalRecovery(owners, queuedLease, command, context.Resolver, token);
                        Assert.AreEqual(Sr5RecoveryOutcome.Unknown, result.Outcome);
                        Assert.IsNull(result.Operation);
                    });
                    Assert.AreEqual(0, writes.Stages);
                    Assert.AreEqual(0, dice);
                    return saved;
                });
        }

        // The holder owns the exclusive workspace .lock until the read exits.
        // Compare every file immediately after release and before any new read.
        AssertPersistedBytes925(context, committed);
        Assert.IsTrue(owners.TryAcquire(stamp, out lease));
        using (lease)
        {
            var after = store.ReadNaturalRecovery(owners, lease!, context.WorkspaceId, context.Resolver,
                (saved, _, _, _) => saved);
            Assert.AreEqual(JsonSerializer.Serialize(before), JsonSerializer.Serialize(after));
            Assert.AreEqual(Sr5RecoveryOutcome.NotFound,
                Tx.Lookup(stamp.Owner, after, request.OperationId, Tx.Digest(command)).Outcome);
        }
        Assert.AreEqual(0, owners.ActiveLeases);
        Assert.AreEqual(0, holder.ActiveLeases);
        Assert.AreEqual(0, writes.Stages);
        Assert.AreEqual(0, dice);
        AssertPersistedBytes925(context, committed);
    }

    private static void CancelQueuedWorkspaceOperation(
        CharacterCreationAttributesServiceTests.AllocationOwners owners,
        Action<OwnerContextStamp, IOwnerContextLease, CancellationToken> operation)
    {
        using var entered = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        ExceptionDispatchInfo? failure = null;
        int cancellations = 0;
        var worker = new Thread(() =>
        {
            int thread = Environment.CurrentManagedThreadId;
            void ObserveCancellation(object? sender, FirstChanceExceptionEventArgs args)
            {
                if (Environment.CurrentManagedThreadId == thread
                    && args.Exception is OperationCanceledException canceled
                    && canceled.CancellationToken == cancellation.Token)
                    Interlocked.Increment(ref cancellations);
            }
            AppDomain.CurrentDomain.FirstChanceException += ObserveCancellation;
            try
            {
                var expected = owners.Capture();
                Assert.IsTrue(owners.TryAcquire(expected, out var lease));
                using (lease)
                {
                    entered.Set();
                    operation(expected, lease!, cancellation.Token);
                }
            }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally
            {
                AppDomain.CurrentDomain.FirstChanceException -= ObserveCancellation;
                finished.Set();
            }
        }) { IsBackground = true };
        worker.Start();
        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)), "The authorized contender must start.");
            Assert.IsTrue(SpinWait.SpinUntil(() => finished.IsSet
                || (worker.ThreadState & ThreadState.WaitSleepJoin) != 0, TimeSpan.FromSeconds(10)),
                "The contender must block while the synchronous read holds the workspace operation.");
            failure?.Throw();
            Assert.IsFalse(finished.IsSet, "Cancellation must follow actual contention, not a completed refusal.");
            cancellation.Cancel();
            // Keep the holder's projection open until the contender has returned.
            // Observing the exact token also distinguishes cancellation from the
            // store's ordinary lease timeout without a short timing assertion.
            Assert.IsTrue(finished.Wait(TimeSpan.FromSeconds(10)), "Cancellation must finish without releasing the holder.");
            failure?.Throw();
            Assert.IsTrue(Volatile.Read(ref cancellations) > 0, "The queued operation must observe the canceled token.");
        }
        finally
        {
            cancellation.Cancel();
            Assert.IsTrue(worker.Join(TimeSpan.FromSeconds(10)), "The contender must release its owner lease before cleanup.");
        }
    }

    private sealed class WizardCancellationWrites : IFileWorkspaceStoreFaultInjector
    {
        internal int Stages;
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
            => Interlocked.Increment(ref Stages);
    }
}
