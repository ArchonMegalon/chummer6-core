using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CampaignReview4582_expiry_after_capture_requires_fresh_review_and_consumes_computation(
        bool refreshReview)
    {
        using var context = ReputationContext414(preserved: false);
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = Prepare518(context, store);
        var stamp = prepared.Owners.Capture();
        var proposal = prepared.Command.Proposal;
        var cash = prepared.Command.StartingCash;
        byte[] before = File.ReadAllBytes(Record418(context));

        // As in CampaignDraft550, this is the canonical source-backed None
        // fixture. Publishing its finalization review does not grant Complete.
        Assert.AreEqual(CharacterCreationPolicyRequirement.None, proposal.PolicyRequirement);
        bool expired = false;
        var initialAuthority = new CampaignAuthority512(prepared.Binding,
            CharacterCreationCampaignState.AdmittedUnchangedPolicy);
        initialAuthority.OnRead = _ =>
        {
            if (!expired) return;
            initialAuthority.State = CharacterCreationCampaignState.Unavailable;
            initialAuthority.Failure = CharacterCreationCampaignFailure.Unavailable;
        };
        var initialReview = CharacterCreationCampaignExecutionContext.Capture(initialAuthority,
            CharacterCreationCampaignPhase.Review);
        var resolver = new ReviewSourceAdmission4582(context.Resolver, () =>
        {
            // The real source admission follows the authenticated campaign
            // capture. Expire this live Review before expensive calculation,
            // not after Prepare has already returned a successful result.
            Assert.IsTrue(initialReview.AuthorizesOriginal(stamp.Owner.Value, prepared.Original,
                prepared.Binding, CharacterCreationCampaignPhase.Review));
            expired = true;
            Assert.IsFalse(initialReview.AuthorizesOriginal(stamp.Owner.Value, prepared.Original,
                prepared.Binding, CharacterCreationCampaignPhase.Review));
        });
        var service = new OwnerBoundCharacterCreationCompletionService(store, prepared.Owners,
            resolver, context.Queries);
        var computation = Success425(service.PrepareCompletionReviewWithCampaign(stamp,
            context.WorkspaceId, proposal, cash, initialReview));
        Assert.IsTrue(expired, "The calculation must reach the real source-admission expiry hook.");
        AssertReviewUnchanged4582(context, store, prepared, writes, before);

        var freshReview = CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
            CharacterCreationCampaignPhase.Review);
        int freshReads = prepared.Authority.Reads;
        int expiredReads = initialAuthority.Reads;
        var result = service.CompleteCompletionReviewWithCampaign(stamp, context.WorkspaceId,
            proposal, cash, computation, refreshReview ? freshReview : initialReview);
        if (refreshReview)
        {
            var review = Success425(result);
            Assert.AreEqual(JsonSerializer.Serialize(proposal), JsonSerializer.Serialize(review.Proposal));
            Assert.AreNotSame(proposal, review.Proposal);
            Assert.AreEqual(prepared.Command.ProjectionDigest, review.Projection.ProjectionDigest);
            Assert.IsTrue(prepared.Authority.Reads > freshReads, "Publication must reobserve live authority.");
            Assert.AreEqual(expiredReads, initialAuthority.Reads,
                "The captured calculation must not retain its expired live authority.");
        }
        else
        {
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, result.Outcome);
            Assert.IsNull(result.Value);
            CollectionAssert.AreEqual(new[] { CharacterCreationCampaignExecutionContext.Blocker },
                result.Blockers.ToArray());
            Assert.IsTrue(initialAuthority.Reads > expiredReads);
        }
        AssertReviewUnchanged4582(context, store, prepared, writes, before);

        // Both successful publication and an expired publication attempt consume
        // the opaque computation. Even a fresh live Review cannot replay it.
        var reused = service.CompleteCompletionReviewWithCampaign(stamp, context.WorkspaceId,
            proposal, cash, computation, freshReview);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Conflict, reused.Outcome);
        Assert.IsNull(reused.Value);
        CollectionAssert.AreEqual(new[] { CharacterCreationCompletionReviewSchemas.SnapshotConflict },
            reused.Blockers.ToArray());
        AssertReviewUnchanged4582(context, store, prepared, writes, before);
    }

    [TestMethod]
    [DataRow("owner")]
    [DataRow("proposal")]
    [DataRow("cash")]
    public void CampaignReview4582_owner_proposal_or_cash_drift_refuses_publication_without_saving(string drift)
    {
        using var context = ReputationContext414(preserved: false);
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = Prepare518(context, store);
        var service = new OwnerBoundCharacterCreationCompletionService(store, prepared.Owners,
            context.Resolver, context.Queries);
        var stamp = prepared.Owners.Capture();
        var proposal = prepared.Command.Proposal;
        var cash = prepared.Command.StartingCash;
        byte[] before = File.ReadAllBytes(Record418(context));
        var computation = Success425(service.PrepareCompletionReviewWithCampaign(stamp,
            context.WorkspaceId, proposal, cash,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review)));
        AssertReviewUnchanged4582(context, store, prepared, writes, before);

        var changedProposal = proposal;
        var changedCash = cash;
        switch (drift)
        {
            case "owner":
                // A fresh lease after an owner ABA cannot adopt the earlier
                // computation, even though its owner value is the same again.
                prepared.Owners.Set(new OwnerScope("campaign4582-other-owner"));
                prepared.Owners.Set(stamp.Owner);
                Assert.AreNotEqual(stamp, prepared.Owners.Capture());
                break;
            case "proposal":
                changedProposal = proposal with { PolicyRequirement = CharacterCreationPolicyRequirement.Complete };
                break;
            case "cash":
                changedCash = cash with { DiceTotal = cash.DiceTotal + 1 };
                break;
            default:
                Assert.Fail("Unknown drift case.");
                break;
        }
        var freshReview = CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
            CharacterCreationCampaignPhase.Review);
        var rejected = service.CompleteCompletionReviewWithCampaign(prepared.Owners.Capture(),
            context.WorkspaceId, changedProposal, changedCash, computation, freshReview);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, rejected.Outcome);
        Assert.IsNull(rejected.Value);
        CollectionAssert.AreEqual(new[] { CharacterCreationCompletionReviewSchemas.SnapshotConflict },
            rejected.Blockers.ToArray());
        AssertReviewUnchanged4582(context, store, prepared, writes, before);

        var restored = service.CompleteCompletionReviewWithCampaign(prepared.Owners.Capture(),
            context.WorkspaceId, proposal, cash, computation, freshReview);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Conflict, restored.Outcome);
        Assert.IsNull(restored.Value);
        CollectionAssert.AreEqual(new[] { CharacterCreationCompletionReviewSchemas.SnapshotConflict },
            restored.Blockers.ToArray());
        AssertReviewUnchanged4582(context, store, prepared, writes, before);
    }

    [TestMethod]
    public void CampaignReview4582_revoked_live_review_refuses_publication_without_saving()
    {
        using var context = ReputationContext414(preserved: false);
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = Prepare518(context, store);
        var service = new OwnerBoundCharacterCreationCompletionService(store, prepared.Owners,
            context.Resolver, context.Queries);
        var stamp = prepared.Owners.Capture();
        var proposal = prepared.Command.Proposal;
        var cash = prepared.Command.StartingCash;
        byte[] before = File.ReadAllBytes(Record418(context));
        var computation = Success425(service.PrepareCompletionReviewWithCampaign(stamp,
            context.WorkspaceId, proposal, cash,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review)));
        AssertReviewUnchanged4582(context, store, prepared, writes, before);

        var freshReview = CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
            CharacterCreationCampaignPhase.Review);
        prepared.Authority.State = CharacterCreationCampaignState.Denied;
        prepared.Authority.Failure = CharacterCreationCampaignFailure.Denied;
        int reads = prepared.Authority.Reads;
        var rejected = service.CompleteCompletionReviewWithCampaign(stamp, context.WorkspaceId,
            proposal, cash, computation, freshReview);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, rejected.Outcome);
        Assert.IsNull(rejected.Value);
        CollectionAssert.AreEqual(new[] { CharacterCreationCampaignExecutionContext.Blocker },
            rejected.Blockers.ToArray());
        Assert.IsTrue(prepared.Authority.Reads > reads, "A captured live Review must observe later revocation.");
        AssertReviewUnchanged4582(context, store, prepared, writes, before);
    }

    private static void AssertReviewUnchanged4582(ReadyContext context, FileWorkspaceStore store,
        Prepared518 prepared, CampaignWriteFault512 writes, byte[] before)
    {
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        Assert.AreEqual(0, writes.Flushed, "Review must not enter the save pipeline.");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Record418(context)));
        var current = store.Get(context.WorkspaceId);
        Assert.IsTrue(current.Success);
        Assert.AreEqual(JsonSerializer.Serialize(prepared.Original), JsonSerializer.Serialize(current.Value));
        Assert.IsNull(current.Value!.Document.AuxiliaryState.CharacterCreationFinalizationArchive);
        Assert.IsNull(current.Value.Document.AuxiliaryState.CharacterCreationFinalizationReceipts);
    }

    // Delegate all source work, including native capture and operation scopes,
    // to the existing resolver. The hook changes only the live grant lifetime.
    private sealed class ReviewSourceAdmission4582(ICharacterSourceDataResolver inner, Action onFirstAdmission)
        : ICharacterSourceDataResolver
    {
        private Action? firstAdmission = onFirstAdmission;
        public bool UsesNativeFocusCapture1339 => inner.UsesNativeFocusCapture1339;
        public ICharacterSourceDataContext? TryCreateContext(string characterXml)
            => inner.TryCreateContext(characterXml);

        public ICharacterSourceDataResolver? ForCreationSourceExecution(string? schema)
        {
            var admitted = inner.ForCreationSourceExecution(schema);
            if (admitted is not null)
            {
                var action = firstAdmission;
                firstAdmission = null;
                action?.Invoke();
            }
            return admitted;
        }
    }
}
