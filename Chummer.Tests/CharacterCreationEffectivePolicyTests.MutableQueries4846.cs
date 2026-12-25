using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MutableQueries4846_immutable_and_injected_parsers_commit_once_and_revalidate_archive(bool injected)
    {
        using var context = ReviewedApplyContext4637();
        var files = injected ? new MutableCharacterFileService4846() : null;
        ICharacterFileQueries queries = files is null ? context.Queries : new XmlCharacterFileQueries(files);
        AssertArchiveQueryGate4846(queries, expectedStateless: !injected);
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries, writes);
        var prepared = PrepareMutableQueries4846(context, store, writes.Workspace, queries);
        _ = VerifiedArchive4807_Calculation(prepared);
        var stamp = prepared.Owners.Capture();

        var receipt = Success425(prepared.Service.ApplyReviewedWithCampaign(stamp, prepared.Review, prepared.Command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        Assert.AreEqual(prepared.Original.ContentRevision + 1, receipt.ContentRevision);
        writes.AssertSingleSaveAttempt(prepared);
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries);
        foreach (var read in new[] { store.Get(context.WorkspaceId), cold.Get(context.WorkspaceId) })
        {
            Assert.IsTrue(read.Success, read.Error);
            Assert.AreEqual(prepared.Review.Projection.CharacterXml, read.Value!.Document.Content);
            Assert.AreEqual(JsonSerializer.Serialize(receipt), JsonSerializer.Serialize(read.Value.Document.AuxiliaryState
                .CharacterCreationFinalizationReceipts!.Single().Receipt));
        }

        var committed = PersistedBytes925(context);
        if (files is not null)
        {
            // Career XML already reports Created=true. Only the archived original
            // changes its parsed answer, so retained replay must refuse the prior
            // projection even though every persisted byte and query identity match.
            files.ReportCreated = true;
            try
            {
                var changedCold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries);
                foreach (var read in new[] { store.Get(context.WorkspaceId), changedCold.Get(context.WorkspaceId) })
                {
                    Assert.IsFalse(read.Success, "Mutable query answers must be observed during archive reconstruction.");
                    Assert.IsNull(read.Value, "An unvalidated archive must remain hidden.");
                }
                AssertPersistedBytes925(context, committed);
            }
            finally { files.ReportCreated = false; }
            var restored = cold.Get(context.WorkspaceId);
            Assert.IsTrue(restored.Success, restored.Error);
            Assert.AreEqual(prepared.Review.Projection.CharacterXml, restored.Value!.Document.Content);
        }
        AssertReviewedApplyRejected4613(prepared.Service.ApplyReviewedWithCampaign(stamp, prepared.Review, prepared.Command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        writes.AssertSingleSaveAttempt(prepared);
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MutableQueries4846_same_wrapper_changed_answers_reject_prior_projection_without_commit_or_retry(bool afterFlush)
    {
        using var context = ReviewedApplyContext4637();
        var files = new MutableCharacterFileService4846();
        var queries = new XmlCharacterFileQueries(files);
        AssertArchiveQueryGate4846(queries, expectedStateless: false);
        Action? onFlush = null;
        var writes = new ArchiveWrites4807(context, () => onFlush?.Invoke());
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries, writes);
        var prepared = PrepareMutableQueries4846(context, store, writes.Workspace, queries);
        _ = VerifiedArchive4807_Calculation(prepared);
        var stamp = prepared.Owners.Capture();
        var before = PersistedBytes925(context);
        var document = new CharacterDocument(prepared.Original.Document.Content);
        var originalSummary = queries.ParseSummary(document);
        Assert.IsFalse(originalSummary.Created);
        int readsAtChange = -1;

        void ChangeAnswer()
        {
            // The very same sealed adapter and exact XML now produce a different
            // answer. Neither source files nor the published projection are edited.
            files.ReportCreated = true;
            Assert.AreEqual(originalSummary with { Created = true }, queries.ParseSummary(document));
            readsAtChange = files.ChangedSummaryReads;
        }

        if (afterFlush) onFlush = ChangeAnswer;
        else ChangeAnswer();
        try
        {
            var rejected = prepared.Service.ApplyReviewedWithCampaign(stamp, prepared.Review, prepared.Command,
                CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply));
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, rejected.Outcome);
            Assert.IsNull(rejected.Value, "A previously verified projection cannot authorize changed query results.");
            Assert.IsTrue(rejected.Blockers.Count > 0);
            Assert.IsTrue(readsAtChange >= 0);
            Assert.IsTrue(files.ChangedSummaryReads > readsAtChange, "Apply must observe the injected parser again.");
            if (afterFlush) writes.AssertSingleSaveAttempt(prepared, before);
            else writes.AssertNoSaveAttempt();
            Assert.AreEqual(0, prepared.Owners.ActiveLeases);
            AssertPersistedBytes925(context, before);
        }
        finally
        {
            onFlush = null;
            files.ReportCreated = false;
        }

        AssertUnchanged();
        // Restoring the answer cannot revive a consumed review or issue a receipt.
        AssertReviewedApplyRejected4613(prepared.Service.ApplyReviewedWithCampaign(stamp, prepared.Review, prepared.Command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        AssertUnchanged();

        void AssertUnchanged()
        {
            if (afterFlush)
            {
                writes.AssertSingleSaveAttempt(prepared);
                VerifiedArchive4807_Unchanged(context, store, prepared, writes.Workspace, before);
            }
            else
            {
                writes.AssertNoSaveAttempt();
                AssertReviewedApplyUnchanged4637(context, store, prepared, writes.Workspace, before);
            }
            var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries);
            var read = cold.Get(context.WorkspaceId);
            Assert.IsTrue(read.Success, read.Error);
            Assert.AreEqual(JsonSerializer.Serialize(prepared.Original), JsonSerializer.Serialize(read.Value));
            AssertPersistedBytes925(context, before);
        }
    }

    [TestMethod]
    public void MutableQueries4846_parser_drift_after_selected_capture_refuses_projection_before_archive_issue()
    {
        using var context = ReviewedApplyContext4637();
        var files = new MutableCharacterFileService4846();
        var queries = new XmlCharacterFileQueries(files);
        AssertArchiveQueryGate4846(queries, expectedStateless: false);
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries, writes);
        var prepared = PrepareMutableQueries4846(context, store, writes, queries);
        var stamp = prepared.Owners.Capture();
        var proposal = prepared.Review.Proposal;
        var cash = prepared.Command.StartingCash;
        var before = PersistedBytes925(context);
        Assert.IsFalse(queries.ParseSummary(new CharacterDocument(prepared.Original.Document.Content)).Created);
        Assert.IsTrue(prepared.Original.Document.AuxiliaryState.CharacterCreationCompletionDrafts is null or { Count: 0 },
            "This boundary fixture must not replay an earlier selected draft.");

        int thread = Environment.CurrentManagedThreadId;
        bool reviewed = false, changed = false;
        int readsAtChange = -1, archives = 0;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name
                == CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (Environment.CurrentManagedThreadId == thread && activity.OperationName == "ReplayArchive")
                    archives++;
            },
            ActivityStopped = activity =>
            {
                if (Environment.CurrentManagedThreadId != thread) return;
                if (activity.OperationName == "Review"
                    && Equals(CharacterCreationFoundationOutcomes.Success, activity.GetTagItem("completion.outcome")))
                    reviewed = true;
                if (!reviewed || changed || activity.OperationName != "SelectedReplay") return;
                // CaptureReviewed's real selected evaluation has finished. Change
                // only the existing parser before admission projects that capture.
                files.ReportCreated = true;
                readsAtChange = files.ChangedSummaryReads;
                changed = true;
            }
        };
        ActivitySource.AddActivityListener(listener);

        try
        {
            var rejected = prepared.Service.PrepareCompletionReviewWithCampaign(stamp, context.WorkspaceId,
                proposal, cash, CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
                    CharacterCreationCampaignPhase.Review));
            Assert.IsTrue(changed, "The mutation must follow the actual selected capture replay.");
            Assert.IsTrue(files.ChangedSummaryReads > readsAtChange,
                "Projection must reobserve the same provider after selected capture.");
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, rejected.Outcome);
            Assert.IsNull(rejected.Value, "A changed provider cannot issue a publishable calculation.");
            Assert.IsTrue(rejected.Blockers.Count > 0);
            Assert.AreEqual(0, archives,
                "Refusal must precede archive encoding, not rely on the later independent archive proof.");
            Assert.AreEqual(0, writes.Flushed);
            Assert.AreEqual(0, prepared.Owners.ActiveLeases);
            AssertPersistedBytes925(context, before);
        }
        finally { files.ReportCreated = false; }

        AssertReviewedApplyUnchanged4637(context, store, prepared, writes, before);
        var calculation = Success425(prepared.Service.PrepareCompletionReviewWithCampaign(stamp,
            context.WorkspaceId, proposal, cash, CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
                CharacterCreationCampaignPhase.Review)));
        Assert.IsTrue(archives > 0, "The restored calculation must exercise the real archive issuer counter.");
        var review = Success425(prepared.Service.CompleteCompletionReviewWithCampaign(stamp,
            context.WorkspaceId, proposal, cash, calculation,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review)));
        Assert.AreEqual(prepared.Review.Projection.ProjectionDigest, review.Projection.ProjectionDigest);
        Assert.AreEqual(JsonSerializer.Serialize(proposal), JsonSerializer.Serialize(review.Proposal));
        AssertReviewedApplyUnchanged4637(context, store, prepared, writes, before);
    }

    private static ReviewedApplyPrepared4637 PrepareMutableQueries4846(ReadyContext context, FileWorkspaceStore store,
        CampaignWriteFault512 writes, ICharacterFileQueries queries)
    {
        var prepared = PrepareReviewedApply4637(context, store, writes);
        if (ReferenceEquals(queries, context.Queries)) return prepared;

        // Reuse the genuine Complete proposal, but publish its calculation through
        // the actual injected adapter shared by the service and retained store.
        var service = new OwnerBoundCharacterCreationCompletionService(store, prepared.Owners, context.Resolver, queries);
        var stamp = prepared.Owners.Capture();
        var proposal = prepared.Review.Proposal;
        var cash = prepared.Command.StartingCash;
        var calculation = Success425(service.PrepareCompletionReviewWithCampaign(stamp, context.WorkspaceId, proposal, cash,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review)));
        var review = Success425(service.CompleteCompletionReviewWithCampaign(stamp, context.WorkspaceId, proposal, cash,
            calculation, CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review)));
        return prepared with { Service = service, Review = review,
            Command = Command(review) with { IdempotencyKey = prepared.Command.IdempotencyKey } };
    }

    private static void AssertArchiveQueryGate4846(ICharacterFileQueries queries, bool expectedStateless)
    {
        // Inspect the internal attestation without granting it to a test provider.
        var gate = typeof(CharacterCreationCompletionTransaction).Assembly
            .GetType("Chummer.Application.Characters.ICompletionArchiveQueries", throwOnError: true)!;
        Assert.IsTrue(gate.IsInstanceOfType(queries));
        Assert.AreEqual(expectedStateless, gate.GetProperty("IsStatelessParser", BindingFlags.Instance | BindingFlags.Public)!
            .GetValue(queries));
    }

    private sealed class MutableCharacterFileService4846 : ICharacterFileService
    {
        private readonly CharacterFileService inner = new();
        internal bool ReportCreated;
        internal int ChangedSummaryReads;

        public CharacterFileSummary ParseSummaryFromXml(string xml)
        {
            var summary = inner.ParseSummaryFromXml(xml);
            if (!ReportCreated) return summary;
            ChangedSummaryReads++;
            return summary with { Created = true };
        }

        public CharacterValidationResult ValidateXml(string xml) => inner.ValidateXml(xml);
        public string ApplyMetadataUpdate(string xml, CharacterMetadataUpdate update) => inner.ApplyMetadataUpdate(xml, update);
    }
}
