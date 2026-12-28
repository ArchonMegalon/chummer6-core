using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Application.Workspaces.TypedWizard;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Tx = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void ReviewedRecovery_Complete_Apply_first_Reserve_retains_history_and_original_after_reopen()
    {
        using var context = ReviewedRecoveryStage("fixture", ReviewedApplyContext4637);
        var creationWrites = new CampaignWriteFault512(() => { });
        var creationStore = FileWorkspaceStore.CreateWithRetainedRuleSources(
            context.Directory, context.Queries, creationWrites);
        var prepared = ReviewedRecoveryStage("complete-review",
            () => PrepareReviewedApply4637(context, creationStore, creationWrites));
        var receipt = ReviewedRecoveryReplayStage("apply", () => Success425(
            prepared.Service.ApplyReviewedWithCampaign(prepared.Owners.Capture(), prepared.Review, prepared.Command,
                CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply))),
            singleReplay: false);
        Assert.AreEqual(prepared.Original.ContentRevision + 1, receipt.ContentRevision, "apply: a fresh completion is required.");
        Assert.IsTrue(creationWrites.Flushed > 0, "apply: the real save pipeline must run.");
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);

        // A new store must admit the actual reviewed Complete archive before any
        // recovery setup. Do not seed an archive, reseal a review, or use legacy Confirm.
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var completed = ReviewedRecoveryReplayStage("completed-reopen", () =>
        {
            var read = cold.Get(context.WorkspaceId);
            Assert.IsTrue(read.Success, "completed-reopen: durable admission failed.");
            return read.Value!;
        });
        Assert.AreEqual(receipt.ContentRevision, completed.ContentRevision);
        Assert.AreEqual(receipt.SavedRevision, completed.SavedRevision);
        Assert.IsTrue(completed.Document.Content == prepared.Review.Projection.CharacterXml);
        var root = XElement.Parse(completed.Document.Content);
        Assert.IsTrue(bool.Parse(root.Element("created")!.Value));
        Assert.AreEqual(CharacterCreationBuildMethods.Priority, root.Element("buildmethod")!.Value);
        var quality = root.Element("qualities")!.Elements("quality").Single();
        Assert.AreEqual("Ambidextrous", quality.Element("name")!.Value);
        var sources = context.Resolver.TryCreateContext(completed.Document.Content);
        Assert.IsNotNull(sources);
        Assert.IsTrue(sources!.TryResolveCareerQualitySource(Guid.Parse(quality.Element("sourceid")!.Value), out var source));
        Assert.IsNotNull(source);
        Assert.AreEqual("{arm} - 1", XElement.Parse(source!.RawSourceXml).Element("limit")!.Value);
        var archive = completed.Document.AuxiliaryState.CharacterCreationFinalizationArchive;
        Assert.IsNotNull(archive?.CompletionAuthority, "completed-reopen: modern completion authority is required.");
        Assert.AreEqual(CharacterCreationCompletionAuthority.SchemaV3, archive!.CompletionAuthority!.Schema,
            "The genuine unordered Complete fixture uses V3 authority with V4 source execution.");
        Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4,
            archive!.CompletionAuthority!.Proposal.RuleSourceExecutionSchema);
        Assert.IsTrue(JsonSerializer.Serialize(prepared.Review.Proposal.CampaignAuthority)
            == JsonSerializer.Serialize(archive.CompletionAuthority.Proposal.CampaignAuthority));
        Assert.IsTrue(JsonSerializer.Serialize(receipt) == JsonSerializer.Serialize(
            completed.Document.AuxiliaryState.CharacterCreationFinalizationReceipts!.Single().Receipt));
        string creationHistory = ReviewedRecoveryCreationHistory(completed);

        // Use the existing local capture workflow, as the real natural recovery
        // fixtures do. This retains sources; it never replaces completion history.
        ReviewedRecoveryStage("retain-current-environment", () =>
        {
            var beforeReview = PersistedBytes925(context);
            var bridge = new WorkspaceRoamingRuleEnvironmentBridge(cold, prepared.Owners, context.Resolver, context.Queries);
            static string Reasons(WorkspaceContinuationRestoreResult result)
                => string.Join(", ", (result.Blockers ?? []).Select(x => x switch
                {
                    "private-closure-authority-unavailable" or "private-closure-target-unavailable"
                        or "private-closure-already-current" or "private-closure-local-capture-changed"
                        or "private-closure-common-base-unproven" or "private-closure-target-revision-conflict"
                        or "continuation-timestamp-representation-unsupported" or "private-closure-review-expired"
                        or "private-closure-canceled" or "private-closure-invalid-or-unavailable"
                        or "current-rule-environment-canonical-admission-unavailable"
                        or "current-rule-environment-canonical-consumption-unavailable"
                        or "current-rule-environment-interpretation-mismatch" => x,
                    _ => "other-admission-blocker"
                }));
            using var exported = ReviewedRecoveryStage("local-export",
                () => bridge.Export(prepared.Owners.Capture(), context.WorkspaceId));
            using var review = ReviewedRecoveryStage("local-review",
                () => bridge.ReviewLocalCapture(prepared.Owners.Capture(), exported));
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome,
                "retain-current-environment: local capture review failed. " + Reasons(review.Result));
            AssertPersistedBytes925(context, beforeReview);
            var captured = ReviewedRecoveryStage("local-commit", () => bridge.ConfirmLocalCapture(review));
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, captured.Outcome,
                "retain-current-environment: local capture commit failed. " + Reasons(captured));
            return captured;
        });

        int dice = 0;
        using var publication = new ReviewedRecoveryPublication(Record418(context));
        FileWorkspaceStore Open() => FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(
            context.Directory, context.Queries, publication, () => { ++dice; return 6; });
        var store = Open();
        var owners = prepared.Owners;
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            WorkspaceStoredDocument Read(FileWorkspaceStore reader) => reader.ReadNaturalRecovery(
                owners, lease!, context.WorkspaceId, context.Resolver, (saved, _, _, _) => saved);
            var beforeDamage = ReviewedRecoveryReplayStage("retained-reopen", () => Read(store));
            Assert.IsTrue(creationHistory == ReviewedRecoveryCreationHistory(beforeDamage),
                "retained-reopen: creation history changed during local capture.");
            Assert.IsNull(beforeDamage.Document.AuxiliaryState.Sr5NaturalRecovery);
            var repeatedRead = ReviewedRecoveryReplayStage("retained-repeat", () => Read(store));
            Assert.AreEqual(JsonSerializer.Serialize(beforeDamage.Document), JsonSerializer.Serialize(repeatedRead.Document),
                "A separate read on the same store and owner lease must replay and preserve the document.");
            Assert.AreNotSame(beforeDamage, repeatedRead);

            var monitor = ReviewedRecoveryReplayStage("condition-authority", () => store.ReadNaturalRecovery(
                owners, lease!, context.WorkspaceId, context.Resolver,
                (saved, sources, _, _) => CharacterCurrentConditionMonitorQuery.Project(saved, sources)));
            Assert.IsTrue(monitor.SourceDerivedEditAvailable, "condition-authority: real damage editing must be available.");
            Assert.AreEqual(0, monitor.StunFilled, "condition-authority: use the undamaged bootstrap runner.");
            var damage = new WorkspaceWizardRequest(context.WorkspaceId, beforeDamage.ContentRevision, Guid.NewGuid(),
                new WorkspaceConditionCorrection(false, monitor.StunFilled, monitor.StunTrack, 2,
                    monitor.SourceAuthorityDigest!, true));
            CommitWizard("stun-two", damage);
            var damaged = ReviewedRecoveryReplayStage("damage-readback", () => Read(store));
            Assert.AreEqual(beforeDamage.ContentRevision + 1, damaged.ContentRevision);
            Assert.AreEqual("2", XElement.Parse(damaged.Document.Content).Element("stuncmfilled")!.Value);

            var calendar = CareerCalendarEditorProjector.ProjectCalendarState(damaged.Document.Content);
            Assert.AreEqual(0, calendar.Weeks.Count, "calendar: use the bootstrap runner's empty calendar.");
            var weekId = new CharacterCareerCalendarWeekIdentity(Guid.NewGuid());
            var addWeek = new WorkspaceWizardRequest(context.WorkspaceId, damaged.ContentRevision, Guid.NewGuid(),
                new WorkspaceCalendarAdd(calendar.Revision, calendar.SourceAuthorityDigest, weekId, 2081, 12));
            CommitWizard("calendar-week", addWeek);

            // End setup with a further cold read, rather than borrowing a mutation's
            // in-memory proof for Reserve. Damage and calendar edits have real receipts.
            store = Open();
            var beforeReserve = ReviewedRecoveryReplayStage("campaign-reopen", () => Read(store));
            Assert.AreEqual(damaged.ContentRevision + 1, beforeReserve.ContentRevision);
            Assert.AreEqual(beforeReserve.ContentRevision, beforeReserve.SavedRevision);
            Assert.IsTrue(creationHistory == ReviewedRecoveryCreationHistory(beforeReserve));
            Assert.IsNull(beforeReserve.Document.AuxiliaryState.Sr5NaturalRecovery);
            var wizardReceipts = beforeReserve.Document.AuxiliaryState.WorkspaceWizardReceipts!;
            CollectionAssert.AreEqual(new[] { damage.OperationId, addWeek.OperationId },
                wizardReceipts.Select(entry => entry.OperationId).ToArray(),
                "campaign-reopen: both real mutations must retain their original receipts.");
            var week = CareerCalendarEditorProjector.ProjectCalendarState(beforeReserve.Document.Content).Weeks.Single();
            Assert.AreEqual(weekId, week.Identity);
            Assert.AreEqual(2081, week.Year);
            Assert.AreEqual(12, week.Week);
            Assert.AreEqual("2", XElement.Parse(beforeReserve.Document.Content).Element("stuncmfilled")!.Value);

            var start = new DateTimeOffset(2081, 3, 20, 0, 0, 0, TimeSpan.Zero);
            var request = new Sr5RecoveryRequest(context.WorkspaceId, Guid.NewGuid(), Guid.NewGuid(),
                Sr5RecoveryAction.Reserve, CharacterSr5HealingTrack.Stun, start, start);
            var recoveryReview = ReviewedRecoveryReplayStage("reserve-review", () => store.ReadNaturalRecovery(
                owners, lease!, context.WorkspaceId, context.Resolver, (saved, sources, runtime, binding, current) =>
                    Tx.Review(stamp.Owner, saved, request, sources, runtime, binding, current)));
            Assert.IsTrue(recoveryReview.Activity.Quote.CanPlan, "reserve-review: the real recovery quote must be plannable.");
            Assert.AreEqual(2, recoveryReview.Activity.Quote.DamageBoxesBefore);
            Assert.AreEqual(Sr5RecoveryPhase.Reserved, recoveryReview.Activity.Phase);
            var command = recoveryReview.Command with { ExplicitlyConfirmed = true };
            Assert.IsTrue(Tx.ValidCommand(command));
            Assert.IsFalse(string.IsNullOrEmpty(command.CurrentEnvironmentDigest));
            Assert.AreEqual(beforeReserve.LocalHistory!.IncarnationId, command.LocalIncarnationId);
            Assert.AreEqual(0, dice, "reserve-review must not draw dice.");
            int flushed = publication.Flushed, replaced = publication.Replaced;

            var reserved = ReviewedRecoveryReplayStage("reserve-publish", () =>
            {
                publication.ObservingReserve = true;
                try { return store.ExecuteNaturalRecovery(owners, lease!, command, context.Resolver, CancellationToken.None); }
                finally { publication.ObservingReserve = false; }
            }, singleReplay: false, publication: publication);
            // The fixed exception codes distinguish failed readmission from a
            // dropped proof at the AFTER fence. They are observations, not bypasses.
            string stage = $"reserve-publish: readmission_refusals={publication.ReadmissionRefusals}; "
                + $"after_readmission_fence_refusals={publication.AfterReadmissionFenceRefusals}; "
                + $"flushed={publication.Flushed - flushed}; replaced={publication.Replaced - replaced}; dice={dice}";
            TestContext.WriteLine(stage);
            Assert.AreEqual(0, dice, "reserve-publish must not draw dice, including on refusal.");
            Assert.AreEqual(Sr5RecoveryOutcome.Applied, reserved.Outcome, stage);
            Assert.AreEqual(0, publication.ReadmissionRefusals, stage);
            Assert.AreEqual(0, publication.AfterReadmissionFenceRefusals, stage);
            Assert.AreEqual(flushed + 1, publication.Flushed, stage);
            Assert.AreEqual(replaced + 1, publication.Replaced, stage);
            Assert.IsNotNull(reserved.Operation);
            var original = reserved.Operation!;
            Assert.AreEqual(request.OperationId, original.Command.Request.OperationId);
            Assert.AreEqual(request.ActivityId, original.Activity.Quote.ActivityId);
            Assert.AreEqual(Tx.Digest(command), original.CommandDigest);
            Assert.AreEqual(command.LocalIncarnationId, original.Command.LocalIncarnationId);
            Assert.AreEqual(Sr5RecoveryPhase.Reserved, original.Activity.Phase);
            Assert.IsNull(original.Activity.Started);
            Assert.IsNull(original.Activity.Roll);

            var committedBytes = PersistedBytes925(context);
            var reopened = Open();
            var readback = ReviewedRecoveryReplayStage("reserved-reopen", () => Read(reopened));
            Assert.AreEqual(beforeReserve.ContentRevision, readback.ContentRevision);
            Assert.AreEqual(beforeReserve.SavedRevision, readback.SavedRevision);
            Assert.AreEqual(beforeReserve.LocalHistory.IncarnationId, readback.LocalHistory!.IncarnationId);
            Assert.IsTrue(beforeReserve.Document.Content == readback.Document.Content,
                "Reserve must leave both damage and the complete Calendar week unchanged.");
            Assert.IsTrue(creationHistory == ReviewedRecoveryCreationHistory(readback));
            Assert.IsTrue(JsonSerializer.Serialize(beforeReserve.Document.AuxiliaryState)
                == JsonSerializer.Serialize(readback.Document.AuxiliaryState with { Sr5NaturalRecovery = null }),
                "Reserve must preserve all non-recovery auxiliary history, including both wizard receipts.");
            Assert.IsTrue(Tx.IsValidHistory(readback));
            Assert.IsTrue(JsonSerializer.Serialize(original)
                == JsonSerializer.Serialize(readback.Document.AuxiliaryState.Sr5NaturalRecovery!.Operations.Single()));

            // Original lookup only: never reissue Execute, Start, Roll or Complete
            // to reconcile an acknowledged Reserve after reopening the store.
            var recovered = ReviewedRecoveryReplayStage("original-lookup", () => reopened.LookupNaturalRecovery(
                owners, lease!, context.WorkspaceId, request.OperationId, original.CommandDigest), singleReplay: false);
            Assert.AreEqual(Sr5RecoveryOutcome.Recovered, recovered.Outcome);
            Assert.IsTrue(JsonSerializer.Serialize(original) == JsonSerializer.Serialize(recovered.Operation));
            Assert.AreEqual(flushed + 1, publication.Flushed, "Readback must not automatically replay a write.");
            Assert.AreEqual(replaced + 1, publication.Replaced);
            Assert.AreEqual(0, dice, "Reserve and original readback must never draw recovery dice.");
            AssertPersistedBytes925(context, committedBytes);

            void CommitWizard(string stageName, WorkspaceWizardRequest mutation)
            {
                var beforePreview = PersistedBytes925(context);
                var preview = ReviewedRecoveryReplayStage(stageName + "-preview",
                    () => store.PreviewWizardMutation(owners, stamp, lease!, mutation));
                Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome,
                    stageName + " preview failed during " + WizardFailureStage(preview));
                Assert.IsNotNull(preview.Command);
                var repeated = ReviewedRecoveryReplayStage(stageName + "-preview-repeat",
                    () => store.PreviewWizardMutation(owners, stamp, lease!, mutation));
                Assert.AreEqual(WorkspaceWizardOutcome.Available, repeated.Outcome);
                Assert.AreEqual(JsonSerializer.Serialize(preview.Command), JsonSerializer.Serialize(repeated.Command),
                    "Independent previews must replay even when the owner lease, request and bytes are identical.");
                AssertPersistedBytes925(context, beforePreview);
                var applied = ReviewedRecoveryReplayStage(stageName + "-commit",
                    () => store.CommitWizardMutation(owners, stamp, lease!, preview.Command!), singleReplay: false,
                    publication: publication);
                Assert.AreEqual(WorkspaceWizardOutcome.Applied, applied.Outcome,
                    stageName + " mutation failed during " + WizardFailureStage(applied));
                Assert.AreEqual(mutation.OperationId, applied.Receipt!.OperationId);
            }

            static string WizardFailureStage(WorkspaceWizardResult result) => result.Error switch
            {
                "The resulting runner cannot be admitted by its retained rules." => "proposed record admission",
                "The action was rejected before publication. Reopen the current review." => "prepublication validation",
                "Save or reopen the exact reviewed runner revision before this action." => "revision validation",
                _ => "another wizard check"
            };
        }
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    private static string ReviewedRecoveryCreationHistory(WorkspaceStoredDocument saved)
        => JsonSerializer.Serialize(saved.Document.AuxiliaryState with
        {
            WorkspaceWizardReceipts = null,
            Sr5NaturalRecovery = null
        });

    private T ReviewedRecoveryStage<T>(string stage, Func<T> action)
    {
        // Fixed stage names and elapsed time only: no owner, path, source bytes,
        // XML, digest, exception payload, or authority enters timing output.
        TestContext.WriteLine("ReviewedRecovery stage=" + stage + "; enter");
        var elapsed = Stopwatch.StartNew();
        try { return action(); }
        finally
        {
            TestContext.WriteLine("ReviewedRecovery stage=" + stage + "; elapsed_ms="
                + elapsed.Elapsed.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture));
        }
    }

    private T ReviewedRecoveryReplayStage<T>(string stage, Func<T> action, bool singleReplay = true,
        ReviewedRecoveryPublication? publication = null)
    {
        int replays = 0, validations = 0;
        var atFlush = new List<int>();
        T result;
        using (CompletionReadbackListener5035(() => true, () => replays++, () => validations++))
        {
            if (publication is not null)
            {
                Assert.IsNull(publication.AfterFlush);
                publication.AfterFlush = () => atFlush.Add(replays);
            }
            try { result = ReviewedRecoveryStage(stage, action); }
            finally
            {
                if (publication is not null) publication.AfterFlush = null;
                TestContext.WriteLine("ReviewedRecovery stage=" + stage + "; selected_replays=" + replays
                    + "; auxiliary_validations=" + validations + "; before_publication=" + string.Join(",", atFlush));
            }
        }
        // The listener counts actual ProjectSelected work. A separate call must
        // perform a real replay; neither zero work nor a store/owner-lease cache
        // satisfies the bounded per-operation contract. For retained writes,
        // measure preparation up to the durable temp file. The final publication
        // checks and independent receipt lookups may do additional work.
        if (singleReplay) Assert.AreEqual(1, replays, stage + ": one actual replay per eligible read or preview is required.");
        if (publication is not null)
            CollectionAssert.AreEqual(new[] { 1 }, atFlush, stage + ": expected one replay through preparation and one flush.");
        return result;
    }

    private sealed class ReviewedRecoveryPublication : IFileWorkspaceStoreFaultInjector, IDisposable
    {
        private readonly string path;
        private readonly int thread = Environment.CurrentManagedThreadId;
        internal int Flushed, Replaced, ReadmissionRefusals, AfterReadmissionFenceRefusals;
        internal bool ObservingReserve;
        internal Action? AfterFlush;

        internal ReviewedRecoveryPublication(string path)
        {
            this.path = path;
            AppDomain.CurrentDomain.FirstChanceException += ObserveException;
        }

        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            if (Environment.CurrentManagedThreadId != thread || targetPath != path) return;
            if (stage == FileWorkspaceStoreFaultStage.AfterTempFileFlushed)
            {
                ++Flushed;
                AfterFlush?.Invoke();
            }
            if (stage == FileWorkspaceStoreFaultStage.AfterTargetReplaced) ++Replaced;
        }

        private void ObserveException(object? sender, FirstChanceExceptionEventArgs args)
        {
            if (!ObservingReserve || Environment.CurrentManagedThreadId != thread || args.Exception is not IOException) return;
            if (args.Exception.Message == "recovery_proposed_environment_unavailable") ++ReadmissionRefusals;
            if (args.Exception.Message == "recovery_proposed_environment_changed") ++AfterReadmissionFenceRefusals;
        }

        public void Dispose() => AppDomain.CurrentDomain.FirstChanceException -= ObserveException;
    }
}
