using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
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
    public void ReceiptHistory4975_completed_stateless_SR5_cold_reads_each_validate_archive_once()
    {
        using var context = ReviewedApplyContext4637();
        AssertArchiveQueryGate4846(context.Queries, expectedStateless: true);
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var receipt = CompleteReceiptHistory4975(context, store, writes, context.Queries);
        var committed = PersistedBytes925(context);
        int thread = Environment.CurrentManagedThreadId;
        int replays = 0, validations = 0;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910"
                || source.Name == CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (Environment.CurrentManagedThreadId != thread) return;
                if (activity.OperationName == "SelectedReplay") replays++;
                if (activity.OperationName == "auxiliary-validation") validations++;
            }
        };
        ActivitySource.AddActivityListener(listener);

        WorkspaceStoredDocument? previous = null;
        for (int readNumber = 1; readNumber <= 2; readNumber++)
        {
            // Each store starts cold against the same committed bytes and parser.
            var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
            var read = cold.Get(context.WorkspaceId);
            Assert.IsTrue(read.Success, read.Error);
            var observed = read.Value!;
            Assert.AreEqual("sr5", observed.Document.RulesetId);
            Assert.IsTrue(bool.Parse(XDocument.Parse(observed.Document.Content).Root!.Element("created")!.Value));
            Assert.AreEqual(receipt.ContentRevision, observed.ContentRevision);
            Assert.AreEqual(JsonSerializer.Serialize(receipt), JsonSerializer.Serialize(observed.Document.AuxiliaryState
                .CharacterCreationFinalizationReceipts!.Single().Receipt));
            Assert.AreEqual(readNumber, validations, "Each cold read must perform its ordinary auxiliary validation.");
            Assert.AreEqual(readNumber, replays, "Receipt attachment must reuse only this read's completed archive validation.");

            var proof = observed.CreationReceiptHistory3659;
            Assert.IsNotNull(proof);
            Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(
                observed, out var history, out long revision));
            var archived = observed.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.State;
            Assert.AreEqual(receipt.PreviousContentRevision, revision);
            Assert.AreEqual(JsonSerializer.Serialize(archived), JsonSerializer.Serialize(history));
            Assert.AreNotSame(archived, history);
            Assert.IsTrue(proof.TryRead(observed, out var second, out long secondRevision));
            Assert.AreEqual(revision, secondRevision);
            Assert.AreEqual(JsonSerializer.Serialize(history), JsonSerializer.Serialize(second));
            Assert.AreNotSame(history, second);
            Assert.AreEqual(readNumber, replays, "Reading attached history must not replay the archive again.");
            if (previous is not null)
            {
                Assert.AreNotSame(previous, observed);
                Assert.AreNotSame(previous.CreationReceiptHistory3659, proof);
            }
            previous = observed;
        }
        Assert.AreEqual(1, writes.Workspace.Flushed);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    public void ReceiptHistory4975_retained_source_changed_after_auxiliary_validation_hides_completed_read()
    {
        using var context = ReviewedApplyContext4637();
        AssertArchiveQueryGate4846(context.Queries, expectedStateless: true);
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var receipt = CompleteReceiptHistory4975(context, store, writes, context.Queries);
        var committed = PersistedBytes925(context);
        string recordPath = Record418(context);
        byte[] savedRunner = File.ReadAllBytes(recordPath);
        string artifactPath = Artifact418(context);
        byte[] original = File.ReadAllBytes(artifactPath);
        byte[] changed = original.ToArray();
        changed[^1] ^= 1;
        DateTime modified = File.GetLastWriteTimeUtc(artifactPath);
        int thread = Environment.CurrentManagedThreadId;
        int validations = 0, callbacks = 0, replays = 0, replaysAtTamper = -1;
        try
        {
            using var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910"
                    || source.Name == CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion.ActivitySourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity =>
                {
                    if (Environment.CurrentManagedThreadId == thread && activity.OperationName == "auxiliary-validation")
                        validations++;
                },
                ActivityStopped = activity =>
                {
                    if (Environment.CurrentManagedThreadId != thread) return;
                    if (activity.OperationName == "SelectedReplay") replays++;
                    if (activity.OperationName != "auxiliary-validation") return;
                    callbacks++;
                    replaysAtTamper = replays;
                    // Change live retained bytes only after ordinary archive validation has finished.
                    File.WriteAllBytes(artifactPath, changed);
                    File.SetLastWriteTimeUtc(artifactPath, modified);
                }
            };
            ActivitySource.AddActivityListener(listener);
            var fresh = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
            var rejected = fresh.Get(context.WorkspaceId);
            Assert.AreEqual(1, validations);
            Assert.AreEqual(1, callbacks, "Exactly one auxiliary-validation stop must change the retained artifact.");
            Assert.AreEqual(1, replaysAtTamper, "The callback must run after the completed archive replay.");
            Assert.AreEqual(1, replays, "The rejected read must not replay completion again.");
            Assert.IsFalse(rejected.Success, "A completed history proof must not authorize changed retained bytes.");
            Assert.IsNull(rejected.Value, "The completed document and its receipts must remain hidden.");
            Assert.AreEqual(original.LongLength, new FileInfo(artifactPath).Length);
            Assert.AreEqual(modified, File.GetLastWriteTimeUtc(artifactPath));
            CollectionAssert.AreEqual(changed, File.ReadAllBytes(artifactPath));
            CollectionAssert.AreEqual(savedRunner, File.ReadAllBytes(recordPath));
        }
        finally
        {
            File.WriteAllBytes(artifactPath, original);
            File.SetLastWriteTimeUtc(artifactPath, modified);
        }

        var restored = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries)
            .Get(context.WorkspaceId);
        Assert.IsTrue(restored.Success, restored.Error);
        Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(
            restored.Value!, out _, out long revision));
        Assert.AreEqual(receipt.PreviousContentRevision, revision);
        Assert.AreEqual(1, writes.Workspace.Flushed);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    public void ReceiptHistory4975_equal_copy_sharing_mutated_archive_data_cannot_reuse_history()
    {
        using var context = ReviewedApplyContext4637();
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        CompleteReceiptHistory4975(context, store, writes, context.Queries);
        var committed = PersistedBytes925(context);
        var read = store.Get(context.WorkspaceId);
        Assert.IsTrue(read.Success, read.Error);
        var observed = read.Value!;
        var proof = observed.CreationReceiptHistory3659;
        Assert.IsNotNull(proof);
        var equal = observed with { };
        Assert.AreNotSame(observed, equal);
        Assert.AreEqual(observed, equal);
        Assert.IsNull(equal.CreationReceiptHistory3659);
        Assert.IsFalse(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(equal, out _, out _));
        Assert.ThrowsExactly<InvalidDataException>(() => equal.WithValidatedCreationReceiptHistory(null));

        // Both records still compare equal after a shared, mutable history graph
        // changes. Record equality cannot stand in for the validated content.
        const string marker = "receipt_history4975";
        observed.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.State.ExtensionData =
            new Dictionary<string, JsonElement> { [marker] = JsonSerializer.SerializeToElement("changed") };
        Assert.AreEqual(observed, equal);
        Assert.IsFalse(proof.TryRead(observed, out _, out _));
        Assert.IsFalse(proof.TryRead(equal, out _, out _));
        Assert.IsFalse(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(observed, out _, out _));
        Assert.ThrowsExactly<InvalidDataException>(() => observed.WithValidatedCreationReceiptHistory(null));

        var fresh = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries)
            .Get(context.WorkspaceId);
        Assert.IsTrue(fresh.Success, fresh.Error);
        Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(
            fresh.Value!, out var history, out _));
        Assert.IsFalse(history.ExtensionData?.ContainsKey(marker) == true);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    [DataRow("content")]
    [DataRow("campaign-owner")]
    [DataRow("local-history")]
    public void ReceiptHistory4975_replaced_content_owner_or_history_cannot_inherit_receipt_proof(string change)
    {
        using var context = ReviewedApplyContext4637();
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        CompleteReceiptHistory4975(context, store, writes, context.Queries);
        var read = store.Get(context.WorkspaceId);
        Assert.IsTrue(read.Success, read.Error);
        var observed = read.Value!;
        var proof = observed.CreationReceiptHistory3659;
        Assert.IsNotNull(proof);
        var replacement = observed with { };
        Assert.AreEqual(observed, replacement);

        if (change == "content")
        {
            var xml = XDocument.Parse(observed.Document.Content);
            var name = xml.Root!.Element("name");
            Assert.IsNotNull(name);
            name.Value += " receipt-history4975";
            replacement = replacement with { Document = observed.Document with
                { State = observed.Document.State with { Payload = xml.ToString(SaveOptions.DisableFormatting) } } };
        }
        else if (change == "campaign-owner")
        {
            var auxiliary = observed.Document.AuxiliaryState;
            var archive = auxiliary.CharacterCreationFinalizationArchive!;
            var authority = archive.CompletionAuthority!;
            var campaign = authority.Proposal.CampaignAuthority;
            Assert.IsNotNull(campaign);
            var changedCampaign = campaign with
            {
                RetainedIdentity = campaign.RetainedIdentity with { OwnerId = "receipt-history4975-other-owner" }
            };
            replacement = replacement with { Document = observed.Document with
            {
                State = observed.Document.State with { AuxiliaryState = auxiliary with
                {
                    CharacterCreationFinalizationArchive = archive with { CompletionAuthority = authority with
                        { Proposal = authority.Proposal with { CampaignAuthority = changedCampaign } } }
                } }
            } };
        }
        else
        {
            Assert.AreEqual("local-history", change);
            Assert.IsNotNull(observed.LocalHistory);
            replacement = replacement with
                { LocalHistory = observed.LocalHistory with { IncarnationId = Guid.NewGuid().ToString("N") } };
        }

        Assert.AreNotEqual(JsonSerializer.Serialize(observed), JsonSerializer.Serialize(replacement));
        Assert.IsNull(replacement.CreationReceiptHistory3659);
        Assert.IsFalse(proof.TryRead(replacement, out _, out _));
        Assert.IsFalse(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(replacement, out _, out _));
        Assert.ThrowsExactly<InvalidDataException>(() => replacement.WithValidatedCreationReceiptHistory(null));
        Assert.IsTrue(proof.TryRead(observed, out _, out _), "A detached replacement must leave the original proof usable.");
    }

    [TestMethod]
    public void ReceiptHistory4975_mutable_parser_changed_answers_do_not_reuse_prior_read_history()
    {
        using var context = ReviewedApplyContext4637();
        var files = new MutableCharacterFileService4846();
        var queries = new XmlCharacterFileQueries(files);
        AssertArchiveQueryGate4846(queries, expectedStateless: false);
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries, writes);
        CompleteReceiptHistory4975(context, store, writes, queries);
        var committed = PersistedBytes925(context);
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries);
        var original = cold.Get(context.WorkspaceId);
        Assert.IsTrue(original.Success, original.Error);
        Assert.IsNotNull(original.Value!.CreationReceiptHistory3659);

        files.ReportCreated = true;
        try
        {
            foreach (var reader in new[] { cold, FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries) })
            {
                var rejected = reader.Get(context.WorkspaceId);
                Assert.IsFalse(rejected.Success, "An unchanged query wrapper must observe changed archived-original answers.");
                Assert.IsNull(rejected.Value, "An unvalidated archive and its receipts must remain hidden.");
            }
            Assert.IsTrue(files.ChangedSummaryReads > 0);
        }
        finally { files.ReportCreated = false; }
        var restored = cold.Get(context.WorkspaceId);
        Assert.IsTrue(restored.Success, restored.Error);
        Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(restored.Value!, out _, out _));
        Assert.AreEqual(1, writes.Workspace.Flushed);
        AssertPersistedBytes925(context, committed);
    }

    private static CharacterCreationFinalizationReceipt CompleteReceiptHistory4975(ReadyContext context,
        FileWorkspaceStore store, ArchiveWrites4807 writes, ICharacterFileQueries queries)
    {
        var prepared = PrepareMutableQueries4846(context, store, writes.Workspace, queries);
        _ = VerifiedArchive4807_Calculation(prepared);
        var receipt = Success425(prepared.Service.ApplyReviewedWithCampaign(prepared.Owners.Capture(),
            prepared.Review, prepared.Command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        Assert.IsTrue(receipt.CharacterCreated);
        Assert.AreEqual(prepared.Original.ContentRevision + 1, receipt.ContentRevision);
        writes.AssertSingleSaveAttempt(prepared);
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        return receipt;
    }
}
