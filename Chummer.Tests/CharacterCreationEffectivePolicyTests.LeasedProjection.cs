using System.Diagnostics;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Application.Workspaces.TypedWizard;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;
using Tx = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow("preview")]
    [DataRow("recovery-read")]
    public void LeasedProjection_late_retained_source_drift_refuses_result_and_next_operation_replays(string operation)
    {
        using var context = ReviewedApplyContext4637();
        var prepared = CompleteLeasedProjection(context, context.Queries);
        using var publication = new ReviewedRecoveryPublication(Record418(context));
        int dice = 0;
        var store = FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(
            context.Directory, context.Queries, publication, () => { ++dice; return 6; });
        var owners = prepared.Owners;
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            WorkspaceStoredDocument Read() => store.ReadNaturalRecovery(
                owners, lease!, context.WorkspaceId, context.Resolver, (saved, _, _, _) => saved);
            var original = ReviewedRecoveryReplayStage("late-drift-baseline", Read);
            var request = LeasedProjectionCalendar(original);
            var committed = PersistedBytes925(context);
            string sourcePath = LeasedProjectionSource(context, prepared, current: operation == "recovery-read");
            byte[] source = File.ReadAllBytes(sourcePath), changed = source.ToArray();
            changed[^1] ^= 1;
            DateTime sourceTime = File.GetLastWriteTimeUtc(sourcePath);
            int replays = 0, validations = 0, mutations = 0, replaysAtMutation = -1, projections = 0;
            void ChangeSource()
            {
                if (mutations != 0) return;
                replaysAtMutation = replays;
                File.WriteAllBytes(sourcePath, changed);
                File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                mutations++;
            }
            try
            {
                using var listener = CompletionReadbackListener5035(() => true,
                    () => replays++, () => validations++, _ =>
                    {
                        if (operation == "preview") ChangeSource();
                    });
                if (operation == "preview")
                {
                    var rejected = store.PreviewWizardMutation(owners, stamp, lease!, request);
                    Assert.AreEqual(WorkspaceWizardOutcome.Rejected, rejected.Outcome);
                    Assert.IsNull(rejected.Command);
                    Assert.IsNull(rejected.Receipt);
                }
                else
                {
                    // This is the public synchronous projection seam, after the
                    // current environment has already been admitted and replayed.
                    Assert.Throws<IOException>(() => store.ReadNaturalRecovery(
                        owners, lease!, context.WorkspaceId, context.Resolver, (saved, _, _, _) =>
                        {
                            projections++;
                            ChangeSource();
                            return saved;
                        }));
                    Assert.AreEqual(1, projections);
                }
                Assert.AreEqual(1, mutations);
                Assert.IsTrue(validations > 0);
                Assert.AreEqual(1, replaysAtMutation, "Drift must follow the actual completed archive replay.");
                Assert.AreEqual(1, replays, "A refused observation must not obtain a second completion calculation.");
                Assert.AreEqual(source.LongLength, new FileInfo(sourcePath).Length);
                Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
                CollectionAssert.AreEqual(changed, File.ReadAllBytes(sourcePath));
            }
            finally
            {
                File.WriteAllBytes(sourcePath, source);
                File.SetLastWriteTimeUtc(sourcePath, sourceTime);
            }
            var restored = ReviewedRecoveryReplayStage("late-drift-restored-read", Read);
            Assert.AreEqual(JsonSerializer.Serialize(original.Document), JsonSerializer.Serialize(restored.Document));
            var preview = ReviewedRecoveryReplayStage("late-drift-restored-preview",
                () => store.PreviewWizardMutation(owners, stamp, lease!, request));
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome);
            Assert.IsNotNull(preview.Command);
            Assert.AreEqual(0, publication.Flushed);
            Assert.AreEqual(0, publication.Replaced);
            Assert.AreEqual(0, dice);
            AssertPersistedBytes925(context, committed);
        }
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    [TestMethod]
    [DataRow("cancellation")]
    [DataRow("retained-source")]
    public void LeasedProjection_canceled_previews_and_late_write_faults_cannot_publish_or_reuse_calculation(string fault)
    {
        using var context = ReviewedApplyContext4637();
        var prepared = CompleteLeasedProjection(context, context.Queries);
        using var publication = new ReviewedRecoveryPublication(Record418(context));
        int dice = 0;
        var store = FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(
            context.Directory, context.Queries, publication, () => { ++dice; return 6; });
        var owners = prepared.Owners;
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var original = ReviewedRecoveryReplayStage("cancellation-baseline", () => store.ReadNaturalRecovery(
                owners, lease!, context.WorkspaceId, context.Resolver, (saved, _, _, _) => saved));
            var request = LeasedProjectionCalendar(original);
            var committed = PersistedBytes925(context);
            int replays = 0;
            using (var cancellation = new CancellationTokenSource())
            using (CompletionReadbackListener5035(() => true, () => replays++, () => { }))
            {
                cancellation.Cancel();
                Assert.ThrowsExactly<OperationCanceledException>(() => store.PreviewWizardMutation(
                    owners, stamp, lease!, request, cancellation.Token));
                Assert.AreEqual(0, replays, "Pre-cancellation must precede selected replay.");
            }
            // Interrupt after one successful decode, while the first recovery
            // owns a partial archive set. No admission or write may escape.
            using (var cancellation = new CancellationTokenSource())
            using (var imports = new ConditionReadReuseImports(afterFirstImport: cancellation.Cancel))
            {
                var rejected = store.PreviewWizardMutation(owners, stamp, lease!, request, cancellation.Token);
                Assert.IsTrue(cancellation.IsCancellationRequested);
                Assert.AreEqual(1, imports.TotalImports);
                Assert.AreEqual(1, imports.Imports.Count);
                Assert.AreEqual(WorkspaceWizardOutcome.Rejected, rejected.Outcome);
                Assert.IsNull(rejected.Command);
                Assert.IsNull(rejected.Receipt);
                Assert.AreEqual(0, publication.Flushed);
                AssertPersistedBytes925(context, committed);
            }
            int cancellations = 0;
            using (var cancellation = new CancellationTokenSource())
            using (CompletionReadbackListener5035(() => true, () => replays++, () => { }, _ =>
            {
                if (cancellations != 0) return;
                cancellations++;
                cancellation.Cancel();
            }))
            {
                var rejected = store.PreviewWizardMutation(owners, stamp, lease!, request, cancellation.Token);
                Assert.AreEqual(WorkspaceWizardOutcome.Rejected, rejected.Outcome);
                Assert.IsNull(rejected.Command);
                Assert.IsNull(rejected.Receipt);
            }
            Assert.AreEqual(1, cancellations);
            Assert.AreEqual(1, replays, "Cancellation must follow one real replay and prevent further selected work.");
            Assert.AreEqual(0, publication.Flushed);
            AssertPersistedBytes925(context, committed);

            var fresh = ReviewedRecoveryReplayStage("cancellation-fresh-preview",
                () => store.PreviewWizardMutation(owners, stamp, lease!, request));
            Assert.AreEqual(WorkspaceWizardOutcome.Available, fresh.Outcome);
            Assert.IsNotNull(fresh.Command);
            string sourcePath = LeasedProjectionSource(context, prepared, current: false);
            byte[] source = File.ReadAllBytes(sourcePath), changed = source.ToArray();
            changed[^1] ^= 1;
            DateTime sourceTime = File.GetLastWriteTimeUtc(sourcePath);
            using (var cancellation = new CancellationTokenSource())
            {
                publication.AfterFlush = () =>
                {
                    if (fault == "cancellation") cancellation.Cancel();
                    else
                    {
                        File.WriteAllBytes(sourcePath, changed);
                        File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                    }
                };
                try
                {
                    var rejected = ReviewedRecoveryReplayStage("late-fault-flushed-commit",
                        () => store.CommitWizardMutation(owners, stamp, lease!, fresh.Command!, cancellation.Token),
                        singleReplay: false);
                    Assert.AreEqual(fault == "cancellation", cancellation.IsCancellationRequested);
                    if (fault == "retained-source")
                    {
                        CollectionAssert.AreEqual(changed, File.ReadAllBytes(sourcePath));
                        Assert.AreEqual(source.LongLength, new FileInfo(sourcePath).Length);
                        Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
                    }
                    Assert.AreEqual(WorkspaceWizardOutcome.Unknown, rejected.Outcome);
                    Assert.IsNull(rejected.Receipt);
                }
                finally
                {
                    publication.AfterFlush = null;
                    if (fault == "retained-source")
                    {
                        File.WriteAllBytes(sourcePath, source);
                        File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                    }
                }
            }
            Assert.AreEqual(1, publication.Flushed);
            Assert.AreEqual(0, publication.Replaced);
            // The writer may retain an unreferenced immutable capture before its
            // runner replacement fails. Every pre-existing byte must survive.
            var afterRefusal = PersistedBytes925(context);
            foreach (var pair in committed) CollectionAssert.AreEqual(pair.Value, afterRefusal[pair.Key]);
            var lookup = ReviewedRecoveryReplayStage("cancellation-original-lookup",
                () => store.LookupWizardMutation(owners, stamp, lease!, request));
            Assert.AreEqual(WorkspaceWizardOutcome.NotFound, lookup.Outcome);
            Assert.IsNull(lookup.Receipt);
            var restored = ReviewedRecoveryReplayStage("cancellation-restored-read", () => store.ReadNaturalRecovery(
                owners, lease!, context.WorkspaceId, context.Resolver, (saved, _, _, _) => saved));
            Assert.AreEqual(JsonSerializer.Serialize(original.Document), JsonSerializer.Serialize(restored.Document));
            Assert.AreEqual(original.ContentRevision, restored.ContentRevision);
            Assert.AreEqual(original.SavedRevision, restored.SavedRevision);
            Assert.AreEqual(1, publication.Flushed, "Reconciliation must never retry the refused write.");
            Assert.AreEqual(0, publication.Replaced);
            Assert.AreEqual(0, dice);
            AssertPersistedBytes925(context, afterRefusal);
        }
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    [TestMethod]
    [DataRow("cancellation")]
    [DataRow("retained-source")]
    [DataRow("final-revalidation")]
    public void LeasedProjection_Reserve_late_fault_after_flush_cannot_publish_or_commit(string fault)
    {
        using var context = ReviewedApplyContext4637();
        var prepared = CompleteLeasedProjection(context, context.Queries);
        using var publication = new ReviewedRecoveryPublication(Record418(context));
        var reads = new RecoveryCancellationReads(publication);
        int dice = 0;
        var store = FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(
            context.Directory, context.Queries, reads, () => { ++dice; return 6; });
        var owners = prepared.Owners;
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            WorkspaceStoredDocument Read() => store.ReadNaturalRecovery(
                owners, lease!, context.WorkspaceId, context.Resolver, (saved, _, _, _) => saved);
            var initial = ReviewedRecoveryReplayStage("late-reserve-condition", () => store.ReadNaturalRecovery(
                owners, lease!, context.WorkspaceId, context.Resolver, (saved, sources, _, _) =>
                    (Saved: saved, Monitor: CharacterCurrentConditionMonitorQuery.Project(saved, sources))));
            Assert.IsTrue(initial.Monitor.SourceDerivedEditAvailable);
            CommitSetup(new(context.WorkspaceId, initial.Saved.ContentRevision, Guid.NewGuid(),
                new WorkspaceConditionCorrection(false, initial.Monitor.StunFilled, initial.Monitor.StunTrack, 2,
                    initial.Monitor.SourceAuthorityDigest!, true)));
            var damaged = ReviewedRecoveryReplayStage("late-reserve-damage-read", Read);
            CommitSetup(LeasedProjectionCalendar(damaged));
            var beforeReserve = ReviewedRecoveryReplayStage("late-reserve-baseline", Read);
            Assert.IsNull(beforeReserve.Document.AuxiliaryState.Sr5NaturalRecovery);

            var start = new DateTimeOffset(2081, 3, 20, 0, 0, 0, TimeSpan.Zero);
            var request = new Sr5RecoveryRequest(context.WorkspaceId, Guid.NewGuid(), Guid.NewGuid(),
                Sr5RecoveryAction.Reserve, CharacterSr5HealingTrack.Stun, start, start);
            var review = ReviewedRecoveryReplayStage("late-reserve-review", () => store.ReadNaturalRecovery(
                owners, lease!, context.WorkspaceId, context.Resolver, (saved, sources, runtime, binding, current) =>
                    Tx.Review(stamp.Owner, saved, request, sources, runtime, binding, current)));
            Assert.IsTrue(review.Activity.Quote.CanPlan);
            var command = review.Command with { ExplicitlyConfirmed = true };
            Assert.IsTrue(Tx.ValidCommand(command));
            var committed = PersistedBytes925(context);
            int flushed = publication.Flushed, replaced = publication.Replaced;
            int replays = 0, seamHits = 0, replaysAtFlush = -1;
            string sourcePath = LeasedProjectionSource(context, prepared, current: true);
            byte[] source = File.ReadAllBytes(sourcePath), changed = source.ToArray();
            changed[^1] ^= 1;
            DateTime sourceTime = File.GetLastWriteTimeUtc(sourcePath);
            using (var cancellation = new CancellationTokenSource())
            {
                int thread = Environment.CurrentManagedThreadId;
                int finalFenceReads = 0;
                bool finalFenceArmed = false;
                publication.AfterFlush = () =>
                {
                    seamHits++;
                    replaysAtFlush = replays;
                    if (fault == "cancellation") cancellation.Cancel();
                    else if (fault == "retained-source")
                    {
                        File.WriteAllBytes(sourcePath, changed);
                        File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                    }
                };
                try
                {
                    using var finalFence = new ActivityListener
                    {
                        ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
                        Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                        SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
                        ActivityStopped = activity =>
                        {
                            if (fault != "final-revalidation" || finalFenceArmed || seamHits != 1
                                || Environment.CurrentManagedThreadId != thread
                                || activity.OperationName != "retained-read-revalidation") return;
                            // The post-flush callback has already checked its token.
                            // Review now finishes its read observation, then reads
                            // RecoveryBinding. The next private read belongs to
                            // Current.ValidateFinalFence's live storage validation.
                            finalFenceArmed = true;
                            reads.BeforeRead = () =>
                            {
                                if (Environment.CurrentManagedThreadId != thread || ++finalFenceReads != 2) return;
                                Assert.IsFalse(cancellation.IsCancellationRequested);
                                cancellation.Cancel();
                            };
                        }
                    };
                    ActivitySource.AddActivityListener(finalFence);
                    using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => { });
                    var refused = ReviewedRecoveryStage("late-reserve-flushed-refusal", () =>
                        store.ExecuteNaturalRecovery(owners, lease!, command, context.Resolver, cancellation.Token));
                    Assert.AreEqual(1, seamHits, "The fault must follow the actual runner temp-file flush.");
                    Assert.AreEqual(1, replaysAtFlush, "Reserve preparation must complete one real archive replay before the fault.");
                    Assert.AreEqual(flushed + 1, publication.Flushed);
                    Assert.AreEqual(replaced, publication.Replaced);
                    Assert.AreEqual(fault != "retained-source", cancellation.IsCancellationRequested);
                    if (fault == "final-revalidation")
                    {
                        Assert.IsTrue(finalFenceArmed, "Cancellation must follow the post-flush review observation.");
                        Assert.AreEqual(2, finalFenceReads, "The final admission must observe cancellation during its live record read.");
                    }
                    if (fault == "retained-source")
                    {
                        CollectionAssert.AreEqual(changed, File.ReadAllBytes(sourcePath));
                        Assert.AreEqual(source.LongLength, new FileInfo(sourcePath).Length);
                        Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
                    }
                    Assert.AreEqual(Sr5RecoveryOutcome.Unknown, refused.Outcome);
                    Assert.IsNull(refused.Operation);
                    Assert.AreEqual(0, dice, "A canceled Reserve must not draw dice.");
                }
                finally
                {
                    publication.AfterFlush = null;
                    reads.BeforeRead = null;
                    if (fault == "retained-source")
                    {
                        File.WriteAllBytes(sourcePath, source);
                        File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                    }
                }
            }
            // A refused replacement can leave an unreferenced immutable capture;
            // all files that existed before Reserve must retain their exact bytes.
            var afterRefusal = PersistedBytes925(context);
            foreach (var pair in committed) CollectionAssert.AreEqual(pair.Value, afterRefusal[pair.Key]);
            Assert.IsFalse(afterRefusal.Keys.Any(path => Path.GetFileName(path).Contains(".tmp.", StringComparison.Ordinal)),
                "A refused Reserve must not leave staged publication files.");
            Assert.IsFalse(File.Exists(Record418(context) + ".recovery-continuations.v1.json"),
                "A standalone Reserve refusal must not create a durable continuation plan.");
            var lookup = store.LookupNaturalRecovery(owners, lease!, context.WorkspaceId,
                request.OperationId, Tx.Digest(command));
            Assert.AreEqual(Sr5RecoveryOutcome.NotFound, lookup.Outcome);
            Assert.IsNull(lookup.Operation);
            Assert.AreEqual(0, dice, "Exact lookup must not dispatch recovery or draw new dice.");
            var restored = ReviewedRecoveryReplayStage("late-reserve-restored-read", Read);
            Assert.AreEqual(JsonSerializer.Serialize(beforeReserve.Document), JsonSerializer.Serialize(restored.Document));
            Assert.AreEqual(flushed + 1, publication.Flushed, "Reconciliation must not retry Reserve.");
            Assert.AreEqual(replaced, publication.Replaced);
            Assert.AreEqual(0, dice);
            AssertPersistedBytes925(context, afterRefusal);

            void CommitSetup(WorkspaceWizardRequest mutation)
            {
                var preview = ReviewedRecoveryReplayStage("late-reserve-setup-preview",
                    () => store.PreviewWizardMutation(owners, stamp, lease!, mutation));
                Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome);
                Assert.IsNotNull(preview.Command);
                var applied = ReviewedRecoveryReplayStage("late-reserve-setup-commit",
                    () => store.CommitWizardMutation(owners, stamp, lease!, preview.Command!), singleReplay: false,
                    publication: publication);
                Assert.AreEqual(WorkspaceWizardOutcome.Applied, applied.Outcome);
            }
        }
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    private sealed class RecoveryCancellationReads(IFileWorkspaceStoreFaultInjector publication) : IFileWorkspaceStoreFaultInjector
    {
        internal Action? BeforeRead;
        public void BeforePrivateRecordRead() => BeforeRead?.Invoke();
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
            => publication.OnStage(stage, targetPath, tempPath);
    }

    [TestMethod]
    public void LeasedProjection_mutable_parser_drift_after_validation_cannot_borrow_completed_projection()
    {
        using var context = ReviewedApplyContext4637();
        // Local capture needs canonical custody, which an injected parser can
        // never hold. Complete and save the fixture with production queries.
        var prepared = CompleteLeasedProjection(context, context.Queries);
        var files = new MutableCharacterFileService4846();
        var queries = new XmlCharacterFileQueries(files);
        AssertArchiveQueryGate4846(queries, expectedStateless: false);
        AssertArchiveQueryGate4846(context.Queries, expectedStateless: true);
        using var publication = new ReviewedRecoveryPublication(Record418(context));
        int dice = 0;
        var store = FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(
            context.Directory, queries, publication, () => { ++dice; return 6; });
        var immutable = FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(
            context.Directory, context.Queries, publication, () => { ++dice; return 6; });
        var owners = prepared.Owners;
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var committed = PersistedBytes925(context);
            int replays = 0, projections = 0;
            using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => { });
            WorkspaceStoredDocument Read(FileWorkspaceStore reader) => reader.ReadNaturalRecovery(
                owners, lease!, context.WorkspaceId, context.Resolver, (saved, _, _, _) =>
                {
                    projections++;
                    return saved;
                });
            var original = Read(immutable);
            Assert.AreEqual(1, replays, "The immutable positive control must perform its own selected replay.");
            Assert.AreEqual(1, projections);
            var request = LeasedProjectionCalendar(original);
            RequireMutableRefusal();
            RequireMutablePreviewRefusal();
            RequireMutableRefusal();

            // Mutable admission ends before the nested auxiliary-validation
            // seam. Even its already validated archive cannot lend a calculation
            // to a later operation on the same store, query wrapper and lease.
            int beforeMutation = replays, readsBeforeMutation = files.ChangedSummaryReads;
            files.ReportCreated = true;
            try
            {
                Assert.ThrowsExactly<InvalidDataException>(() => Read(store));
                Assert.IsTrue(replays > beforeMutation, "Changed answers must be observed by a real fallback replay.");
                Assert.IsTrue(files.ChangedSummaryReads > readsBeforeMutation,
                    "The same query wrapper must reobserve the archived original after prior validation.");
                RequireMutablePreviewRefusal();
                AssertPersistedBytes925(context, committed);
            }
            finally { files.ReportCreated = false; }
            RequireMutableRefusal();

            string sourcePath = LeasedProjectionSource(context, prepared, current: false);
            byte[] source = File.ReadAllBytes(sourcePath), changed = source.ToArray();
            changed[^1] ^= 1;
            DateTime sourceTime = File.GetLastWriteTimeUtc(sourcePath);
            int beforeInvalidation = replays;
            try
            {
                File.WriteAllBytes(sourcePath, changed);
                File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                Assert.ThrowsExactly<IOException>(() => Read(store));
                var rejected = store.PreviewWizardMutation(owners, stamp, lease!, request);
                Assert.AreEqual(WorkspaceWizardOutcome.Rejected, rejected.Outcome);
                Assert.IsNull(rejected.Command);
                Assert.IsNull(rejected.Receipt);
                Assert.AreEqual(beforeInvalidation, replays, "Invalid archive bytes must fail before selected replay.");
                Assert.AreEqual(source.LongLength, new FileInfo(sourcePath).Length);
                Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
                CollectionAssert.AreEqual(changed, File.ReadAllBytes(sourcePath));
            }
            finally
            {
                File.WriteAllBytes(sourcePath, source);
                File.SetLastWriteTimeUtc(sourcePath, sourceTime);
            }
            RequireMutableRefusal();
            RequireMutablePreviewRefusal();
            Assert.AreEqual(1, projections, "Refused mutable reads must never expose a canonical projection.");

            int beforeRestore = replays;
            var restored = Read(immutable);
            Assert.AreEqual(beforeRestore + 1, replays, "The next immutable operation must acquire a fresh calculation.");
            Assert.AreEqual(JsonSerializer.Serialize(original.Document), JsonSerializer.Serialize(restored.Document));
            beforeRestore = replays;
            var preview = immutable.PreviewWizardMutation(owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome);
            Assert.IsNotNull(preview.Command);
            Assert.IsNull(preview.Receipt);
            Assert.AreEqual(beforeRestore + 1, replays, "A preview cannot borrow the previous read's calculation.");
            Assert.AreEqual(2, projections);
            Assert.AreEqual(0, publication.Flushed);
            Assert.AreEqual(0, publication.Replaced);
            Assert.AreEqual(0, dice);
            AssertPersistedBytes925(context, committed);

            void RequireMutableRefusal()
            {
                int before = replays;
                var refused = Assert.ThrowsExactly<WorkspaceCurrentRuleEnvironmentUnavailableException>(() => Read(store));
                CollectionAssert.AreEqual(new[] { "current-rule-environment-canonical-consumption-unavailable" },
                    refused.Blockers.ToArray());
                Assert.IsTrue(replays > before, "Matching or restored mutable answers still require an independent fallback replay.");
            }

            void RequireMutablePreviewRefusal()
            {
                int before = replays;
                var refused = store.PreviewWizardMutation(owners, stamp, lease!, request);
                Assert.AreEqual(WorkspaceWizardOutcome.Rejected, refused.Outcome);
                Assert.IsNull(refused.Command);
                Assert.IsNull(refused.Receipt);
                Assert.IsTrue(replays > before, "A mutable preview must replay without acquiring canonical custody.");
            }
        }
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    [TestMethod]
    public void LeasedProjection_legacy_finalization_keeps_retained_read_and_preview_fallback()
    {
        // The small legacy finalization fixture intentionally has no selected
        // completion authority. It must remain supported without acquiring one.
        using var context = ReadyContext.Create(includeGearReview: true);
        var state = context.Finalizer.Load(new(context.WorkspaceId)).Value!;
        var cash = state.StartingCashSource is { } source
            ? new CharacterCreationStartingCashChoice(source.AuthorityDigest, source.Dice) : null;
        var review = context.Finalizer.Review(new(state.Binding) { StartingCash = cash }).Value!;
        Assert.IsTrue(review.CanConfirm);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, context.Finalizer.Confirm(new(state.Binding,
            review.PreviewDigest, review.Plan!.PlanDigest, "leased-projection-legacy", true) { StartingCash = cash }).Outcome);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        RetainLeasedProjection(context, owners, context.Queries);
        using var publication = new ReviewedRecoveryPublication(Record418(context));
        int dice = 0;
        var store = FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(
            context.Directory, context.Queries, publication, () => { ++dice; return 6; });
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var committed = PersistedBytes925(context);
            int replays = 0;
            using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => { });
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var saved = store.ReadNaturalRecovery(owners, lease!, context.WorkspaceId, context.Resolver,
                    (document, _, _, _) => document);
                Assert.IsNotNull(saved.Document.AuxiliaryState.CharacterCreationFinalizationArchive);
                Assert.IsNull(saved.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.CompletionAuthority);
                Assert.AreEqual(1, saved.Document.AuxiliaryState.CharacterCreationFinalizationReceipts!.Count);
                Assert.IsNull(saved.Document.AuxiliaryState.Sr5NaturalRecovery);
                var preview = store.PreviewWizardMutation(owners, stamp, lease!, LeasedProjectionCalendar(saved));
                Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome);
                Assert.IsNotNull(preview.Command);
                Assert.IsNull(preview.Receipt);
                Assert.AreEqual(0, replays, "Legacy fallback must not manufacture selected completion authority.");
            }
            Assert.AreEqual(0, publication.Flushed);
            Assert.AreEqual(0, publication.Replaced);
            Assert.AreEqual(0, dice);
            AssertPersistedBytes925(context, committed);
        }
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    // Local capture publishes a new incarnation. Its historical archive can
    // have the same digest as the original file in a different directory.
    // Interrupt the file the active manifest actually binds.
    private static string LeasedProjectionSource(ReadyContext context,
        ReviewedApplyPrepared4637 prepared, bool current)
    {
        using var record = JsonDocument.Parse(File.ReadAllBytes(Record418(context)));
        var manifest = record.RootElement.GetProperty("RetainedRuleSources");
        string incarnation = manifest.GetProperty("IncarnationId").GetString()!;
        Assert.AreEqual(record.RootElement.GetProperty("LocalHistory").GetProperty("IncarnationId").GetString(),
            incarnation);
        Assert.AreNotEqual(prepared.Original.LocalHistory!.IncarnationId, incarnation);
        string selected = manifest.GetProperty("CurrentEnvironment").GetProperty("CaptureDigest").GetString()!;
        string historical = prepared.Command.Proposal.RuleSourceCaptureDigest!;
        Assert.AreNotEqual(historical, selected);
        string digest = current ? selected : historical;
        var reference = manifest.GetProperty("References").EnumerateArray()
            .Single(candidate => candidate.GetProperty("CaptureDigest").GetString() == digest);
        Assert.AreEqual(incarnation, reference.GetProperty("IncarnationId").GetString());
        string path = Path.Combine(context.Directory, "workspaces", ".retained-rule-sources",
            context.WorkspaceId.Value, incarnation, digest["sha256:".Length..] + ".bin");
        Assert.AreEqual(reference.GetProperty("ByteLength").GetInt64(), new FileInfo(path).Length);
        if (!current)
            CollectionAssert.AreEqual(File.ReadAllBytes(DisplaySource4975(context, prepared)), File.ReadAllBytes(path));
        return path;
    }

    private static ReviewedApplyPrepared4637 CompleteLeasedProjection(ReadyContext context, ICharacterFileQueries queries)
    {
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries, writes);
        var prepared = PrepareMutableQueries4846(context, store, writes, queries);
        var receipt = Success425(prepared.Service.ApplyReviewedWithCampaign(prepared.Owners.Capture(),
            prepared.Review, prepared.Command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        Assert.IsTrue(receipt.CharacterCreated);
        Assert.AreEqual(prepared.Original.ContentRevision + 1, receipt.ContentRevision);
        Assert.IsTrue(writes.Flushed > 0);
        RetainLeasedProjection(context, prepared.Owners, queries);
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        return prepared;
    }

    private static void RetainLeasedProjection(ReadyContext context,
        CharacterCreationAttributesServiceTests.AllocationOwners owners, ICharacterFileQueries queries)
    {
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries);
        var bridge = new WorkspaceRoamingRuleEnvironmentBridge(store, owners, context.Resolver, queries);
        using var exported = bridge.Export(owners.Capture(), context.WorkspaceId);
        using var review = bridge.ReviewLocalCapture(owners.Capture(), exported);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, bridge.ConfirmLocalCapture(review).Outcome);
    }

    private static WorkspaceWizardRequest LeasedProjectionCalendar(WorkspaceStoredDocument saved)
    {
        var calendar = CareerCalendarEditorProjector.ProjectCalendarState(saved.Document.Content);
        Assert.AreEqual(0, calendar.Weeks.Count);
        return new(saved.Id, saved.ContentRevision, Guid.NewGuid(), new WorkspaceCalendarAdd(calendar.Revision,
            calendar.SourceAuthorityDigest, new CharacterCareerCalendarWeekIdentity(Guid.NewGuid()), 2081, 12));
    }
}
