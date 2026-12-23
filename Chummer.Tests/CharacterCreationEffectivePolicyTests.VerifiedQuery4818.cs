using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void VerifiedQuery4818_reviewed_Complete_V4_consumer_V5_rejects_store_query_identity_without_commit_or_replay()
    {
        using var context = ReviewedApplyContext4637();
        var storeQueries = new XmlCharacterFileQueries(new CharacterFileService());
        Assert.AreNotSame(context.Queries, storeQueries);
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, storeQueries, writes);
        // The helper publishes a genuine Complete V4/V5 review through a fresh
        // service using context.Queries (A); this actual store retains with B.
        var prepared = PrepareReviewedApply4637(context, store, writes);
        _ = VerifiedArchive4807_Calculation(prepared);
        var stamp = prepared.Owners.Capture();
        var before = PersistedBytes925(context);
        var entries = WorkspaceEntries();
        var apply = CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply);
        Assert.IsTrue(apply.AuthorizesOriginal(stamp.Owner.Value, prepared.Original,
            prepared.Command.Proposal.CampaignAuthority, CharacterCreationCampaignPhase.Apply));

        var rejected = prepared.Service.ApplyReviewedWithCampaign(stamp, prepared.Review, prepared.Command, apply);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, rejected.Outcome);
        Assert.IsNull(rejected.Value);
        CollectionAssert.AreEqual(new[] { CharacterCreationFinalizationBlockers.AtomicPersistenceRejected },
            rejected.Blockers.ToArray());
        AssertUnchanged();

        // A denied application consumes the published review and cannot replay
        // a receipt or reopen the save pipeline on a second application.
        AssertReviewedApplyRejected4613(prepared.Service.ApplyReviewedWithCampaign(stamp,
            prepared.Review, prepared.Command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        AssertUnchanged();

        string[] WorkspaceEntries()
        {
            string root = Path.Combine(context.Directory, "workspaces");
            return Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path)).OrderBy(path => path, StringComparer.Ordinal).ToArray();
        }

        void AssertUnchanged()
        {
            AssertReviewedApplyUnchanged4637(context, store, prepared, writes, before);
            var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, storeQueries);
            var read = cold.Get(context.WorkspaceId);
            Assert.IsTrue(read.Success, read.Error);
            Assert.AreEqual(JsonSerializer.Serialize(prepared.Original), JsonSerializer.Serialize(read.Value));
            AssertPersistedBytes925(context, before);
            // File-byte checks alone would miss newly created empty private
            // retained-source directories, so compare every workspace entry.
            CollectionAssert.AreEqual(entries, WorkspaceEntries(), "Denied Apply must not create private retained entries.");
        }
    }
}
