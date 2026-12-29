using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void VerifiedArchive4807_diagnostics_are_thread_local_nested_and_retired()
    {
        using var outer = CharacterCreationCompletionCost3340.BeginVerifiedArchiveReads4807();
        using (var inner = CharacterCreationCompletionCost3340.BeginVerifiedArchiveReads4807())
        {
            CharacterCreationCompletionCost3340.RecordVerifiedArchiveRead4807();
            Assert.AreEqual(0, outer.SuccessfulReads);
            Assert.AreEqual(1, inner.SuccessfulReads);
            int separateInitialReads = -1, separateReads = -1;
            var thread = new Thread(() =>
            {
                CharacterCreationCompletionCost3340.RecordVerifiedArchiveRead4807();
                inner.Dispose(); // Another thread cannot retire this thread's observer.
                using var separate = CharacterCreationCompletionCost3340.BeginVerifiedArchiveReads4807();
                separateInitialReads = separate.SuccessfulReads;
                CharacterCreationCompletionCost3340.RecordVerifiedArchiveRead4807();
                separateReads = separate.SuccessfulReads;
            });
            thread.Start();
            thread.Join();
            Assert.AreEqual(0, separateInitialReads);
            Assert.AreEqual(1, separateReads);
            CharacterCreationCompletionCost3340.RecordVerifiedArchiveRead4807();
            Assert.AreEqual(2, inner.SuccessfulReads);
            outer.Dispose(); // Retire out of order; inner disposal must not restore outer.
        }
        CharacterCreationCompletionCost3340.RecordVerifiedArchiveRead4807();
        Assert.AreEqual(0, outer.SuccessfulReads);
        using var fresh = CharacterCreationCompletionCost3340.BeginVerifiedArchiveReads4807();
        Assert.AreEqual(0, fresh.SuccessfulReads);
        CharacterCreationCompletionCost3340.RecordVerifiedArchiveRead4807();
        fresh.Dispose();
        CharacterCreationCompletionCost3340.RecordVerifiedArchiveRead4807();
        Assert.AreEqual(1, fresh.SuccessfulReads, "Disposed observers cannot receive later reads.");
    }

    [TestMethod]
    [DataRow("store")]
    [DataRow("queries")]
    public void VerifiedArchive4807_verified_calculation_rejects_foreign_identity_and_cannot_retry(string mismatch)
    {
        using var verifiedReads = CharacterCreationCompletionCost3340.BeginVerifiedArchiveReads4807();
        using var context = ReviewedApplyContext4637();
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = PrepareReviewedApply4637(context, store, writes);
        var before = PersistedBytes925(context);
        var stamp = prepared.Owners.Capture();
        var calculation = VerifiedArchive4807_Calculation(prepared);
        var otherStore = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        ICharacterFileQueries otherQueries = new XmlCharacterFileQueries(new CharacterFileService());
        Assert.AreNotSame(store, otherStore);
        Assert.AreNotSame(context.Queries, otherQueries);
        Assert.AreEqual(JsonSerializer.Serialize(prepared.Original),
            JsonSerializer.Serialize(otherStore.Get(context.WorkspaceId).Value));

        // Read the genuinely published private calculation; do not construct or
        // reseal one. The public service would reject a foreign review issuer
        // before reaching these store/query identity checks.
        var create = calculation.GetType().GetMethod("TryCreateApplyContinuation",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(create);
        Assert.IsTrue(prepared.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            object?[] arguments =
            [
                mismatch == "store" ? otherStore : store, lease, stamp,
                mismatch == "queries" ? otherQueries : context.Queries,
                prepared.Command, CancellationToken.None, null
            ];
            Assert.AreEqual(false, create.Invoke(calculation, arguments));
            Assert.IsNull(arguments[6], "A foreign identity must not produce an Apply continuation.");

            // Correcting the identity cannot revive the consumed calculation.
            arguments[0] = store;
            arguments[3] = context.Queries;
            Assert.AreEqual(false, create.Invoke(calculation, arguments));
            Assert.IsNull(arguments[6]);
        }

        for (int attempt = 0; attempt < 2; attempt++)
        {
            AssertReviewedApplyRejected4613(prepared.Service.ApplyReviewedWithCampaign(stamp,
                prepared.Review, prepared.Command,
                CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
            AssertReviewedApplyUnchanged4637(context, store, prepared, writes, before);
        }
        Assert.AreEqual(0, verifiedReads.SuccessfulReads, "Rejected continuation admission cannot count as a verified archive read.");
    }

    [TestMethod]
    [DataRow("revoked-apply", false)]
    [DataRow("campaign-transition", false)]
    [DataRow("source", false)]
    [DataRow("revoked-apply", true)]
    [DataRow("campaign-transition", true)]
    [DataRow("source", true)]
    [DataRow("cancellation", true)]
    public void VerifiedArchive4807_verified_review_rechecks_changes_after_temp_flush_without_commit_or_replay(string change, bool directStore)
    {
        using var context = ReviewedApplyContext4637();
        Action? afterFlush = null;
        var writes = new ArchiveWrites4807(context, () => afterFlush?.Invoke());
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = PrepareReviewedApply4637(context, store, writes.Workspace);
        if (!directStore) _ = VerifiedArchive4807_Calculation(prepared);
        using var cancellation = new CancellationTokenSource();
        var stamp = prepared.Owners.Capture();
        var before = PersistedBytes925(context);
        var binding = prepared.Authority.Binding;
        string sourcePath = Path.Combine(context.Directory, "source", "data", "qualities.xml");
        byte[] sourceBytes = File.ReadAllBytes(sourcePath);
        int readsAtFlush = -1;
        afterFlush = () =>
        {
            readsAtFlush = prepared.Authority.Reads;
            if (change == "cancellation") cancellation.Cancel();
            else if (change == "revoked-apply")
            {
                prepared.Authority.State = CharacterCreationCampaignState.Denied;
                prepared.Authority.Failure = CharacterCreationCampaignFailure.Denied;
            }
            else if (change == "campaign-transition")
                prepared.Authority.Binding = binding with
                { TransitionDigest = Hash518("verified-archive4807-replaced-transition") };
            else
            {
                // Change the real source selected by the Complete fixture while
                // leaving the reviewed command, projection and workspace alone.
                var source = XDocument.Load(sourcePath);
                var quality = source.Descendants("quality").Single(row => row.Element("name")?.Value == "Ambidextrous");
                var karma = quality.Element("karma")!;
                karma.SetValue((int)karma + 1);
                source.Save(sourcePath);
            }
        };

        var apply = CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply);
        Assert.IsTrue(apply.AuthorizesOriginal(stamp.Owner.Value, prepared.Original,
            prepared.Command.Proposal.CampaignAuthority, CharacterCreationCampaignPhase.Apply));
        try
        {
            var rejected = directStore
                ? store.CommitCompletion(prepared.Command, context.Resolver, context.Queries, apply, cancellation.Token)
                : prepared.Service.ApplyReviewedWithCampaign(stamp, prepared.Review, prepared.Command, apply);
            writes.AssertSingleSaveAttempt(prepared, before);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, rejected.Outcome);
            Assert.IsNull(rejected.Value);
            Assert.IsTrue(rejected.Blockers.Count > 0);
            Assert.AreEqual(0, prepared.Owners.ActiveLeases);
            AssertPersistedBytes925(context, before);
            if (change is "revoked-apply" or "campaign-transition")
                Assert.IsTrue(prepared.Authority.Reads > readsAtFlush, "Apply must observe the changed live grant after flush.");
        }
        finally
        {
            afterFlush = null;
            prepared.Authority.Binding = binding;
            prepared.Authority.State = CharacterCreationCampaignState.AdmittedUnchangedPolicy;
            prepared.Authority.Failure = CharacterCreationCampaignFailure.None;
            if (change == "source") File.WriteAllBytes(sourcePath, sourceBytes);
        }

        writes.AssertSingleSaveAttempt(prepared);
        VerifiedArchive4807_Unchanged(context, store, prepared, writes.Workspace, before);
        // Restoring source bytes and the original live grant cannot turn a
        // denied Apply into a committed receipt or reopen the published review.
        if (!directStore)
            AssertReviewedApplyRejected4613(prepared.Service.ApplyReviewedWithCampaign(stamp,
                prepared.Review, prepared.Command,
                CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        writes.AssertSingleSaveAttempt(prepared);
        VerifiedArchive4807_Unchanged(context, store, prepared, writes.Workspace, before);
    }

    // Retaining the source and replacing the runner are separate atomic writes.
    // Inject the race only at the runner boundary, after the source has been published.
    private sealed class ArchiveWrites4807(ReadyContext context, Action afterFlush) : IFileWorkspaceStoreFaultInjector
    {
        internal CampaignWriteFault512 Workspace { get; } = new(afterFlush);
        private readonly List<string> flushed = [];

        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            if (stage != FileWorkspaceStoreFaultStage.AfterTempFileFlushed) return;
            flushed.Add(targetPath);
            if (targetPath == Record418(context)) Workspace.OnStage(stage, targetPath, tempPath);
        }

        internal void AssertNoSaveAttempt() => Assert.AreEqual(0, flushed.Count);

        internal void AssertSingleSaveWrites(string capture)
        {
            CollectionAssert.AreEqual(new[] { capture, Record418(context) }, flushed.ToArray());
            Assert.AreEqual(1, Workspace.Flushed);
        }

        internal void AssertSingleSaveAttempt(ReviewedApplyPrepared4637 prepared,
            Dictionary<string, byte[]>? expectedAfterDenial = null)
        {
            string digest = prepared.Command.Proposal.RuleSourceCaptureDigest!;
            string relative = Path.Combine(".retained-rule-sources", context.WorkspaceId.Value,
                prepared.Original.LocalHistory!.IncarnationId, digest[7..] + ".bin");
            string capture = Path.Combine(context.Directory, "workspaces", relative);
            AssertSingleSaveWrites(capture);
            byte[] bytes = File.ReadAllBytes(capture);
            Assert.AreEqual(digest, RetainedCharacterRuleSourceInputs.Digest(bytes));

            // A denied replacement leaves an unreferenced immutable capture. Require
            // that exact addition and continue checking every original byte and file.
            expectedAfterDenial?.Add(relative, bytes);
        }
    }

    private static object VerifiedArchive4807_Calculation(ReviewedApplyPrepared4637 prepared)
    {
        var table = typeof(OwnerBoundCharacterCreationCompletionService)
            .GetField("verifiedReviews", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(prepared.Service)!;
        object?[] arguments = [prepared.Review, null];
        Assert.AreEqual(true, table.GetType().GetMethod("TryGetValue")!.Invoke(table, arguments));
        var published = arguments[1]!;
        var calculation = published.GetType().GetProperty("Value", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(published)!;
        var state = calculation.GetType().GetField("state", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(calculation)!;
        Assert.AreEqual(true, state.GetType().GetProperty("ArchiveVerified")!.GetValue(state),
            "The genuine Review must independently prove private archive replay; this test supplies no proof.");
        return calculation;
    }

    private static void VerifiedArchive4807_Unchanged(ReadyContext context, FileWorkspaceStore store,
        ReviewedApplyPrepared4637 prepared, CampaignWriteFault512 writes, IReadOnlyDictionary<string, byte[]> before)
    {
        Assert.AreEqual(1, writes.Flushed, "Rejected retries must not reenter the save pipeline.");
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        AssertPersistedBytes925(context, before);
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        foreach (var read in new[] { store.Get(context.WorkspaceId), cold.Get(context.WorkspaceId) })
        {
            Assert.IsTrue(read.Success, read.Error);
            Assert.AreEqual(JsonSerializer.Serialize(prepared.Original), JsonSerializer.Serialize(read.Value));
            Assert.IsNull(read.Value!.Document.AuxiliaryState.CharacterCreationFinalizationArchive);
            Assert.IsNull(read.Value.Document.AuxiliaryState.CharacterCreationFinalizationReceipts);
        }
        AssertPersistedBytes925(context, before);
    }
}
