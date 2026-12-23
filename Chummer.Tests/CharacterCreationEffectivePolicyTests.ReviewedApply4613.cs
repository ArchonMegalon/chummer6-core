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
    // Prepare518 is a real source-backed, owner-bound campaign fixture, but its
    // proposal is diagnostic None/V1. These refusals do not claim coverage of
    // successful Complete/V4 consumption or its downstream Apply admission.
    [TestMethod]
    [DataRow(CharacterCreationCampaignState.AuthenticatedAbsence)]
    [DataRow(CharacterCreationCampaignState.AdmittedUnchangedPolicy)]
    public void ReviewedApply4613_published_None_review_and_copies_never_authorize_apply(
        CharacterCreationCampaignState state)
    {
        using var context = ReputationContext414(preserved: false);
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = Prepare518(context, store, state);
        var service = new OwnerBoundCharacterCreationCompletionService(store, prepared.Owners,
            context.Resolver, context.Queries);
        var stamp = prepared.Owners.Capture();
        byte[] before = File.ReadAllBytes(Record418(context));
        var review = PublishDiagnosticReview4613(context, service, prepared);
        AssertReviewedApplyUnchanged4613(context, store, prepared, writes, before);

        var copy = review with { };
        var wireCopy = JsonSerializer.Deserialize<CharacterCreationCompletionApplyReview>(
            JsonSerializer.Serialize(review));
        Assert.IsNotNull(wireCopy);
        foreach (var candidate in new[] { copy, wireCopy! })
        {
            Assert.AreNotSame(review, candidate);
            Assert.AreEqual(JsonSerializer.Serialize(review), JsonSerializer.Serialize(candidate));
            AssertReviewedApplyRejected4613(service.ApplyReviewedWithCampaign(stamp, candidate, Command(candidate),
                CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
            AssertReviewedApplyUnchanged4613(context, store, prepared, writes, before);
        }

        // Even the original published display cannot be adopted by a different
        // service instance over the same store, owner, resolver and queries.
        var otherService = new OwnerBoundCharacterCreationCompletionService(store, prepared.Owners,
            context.Resolver, context.Queries);
        AssertReviewedApplyRejected4613(otherService.ApplyReviewedWithCampaign(stamp, review, Command(review),
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        AssertReviewedApplyUnchanged4613(context, store, prepared, writes, before);

        var command = Command(review);
        Assert.IsTrue(CharacterCreationCompletionTransaction.IsConfirmed(command));
        AssertReviewedApplyRejected4613(service.ApplyReviewedWithCampaign(stamp, review, command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        AssertReviewedApplyUnchanged4613(context, store, prepared, writes, before);
        AssertReviewedApplyRejected4613(service.ApplyReviewedWithCampaign(stamp, review, command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        AssertReviewedApplyUnchanged4613(context, store, prepared, writes, before);

        // Changing public request fields cannot turn this diagnostic publication
        // into a privately admitted Complete/V4 review. No witness is resealed.
        var promoted = command with
        {
            Proposal = command.Proposal with
            {
                PolicyRequirement = CharacterCreationPolicyRequirement.Complete,
                RuleSourceExecutionSchema = CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
            }
        };
        AssertReviewedApplyRejected4613(service.ApplyReviewedWithCampaign(stamp, review, promoted,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        AssertReviewedApplyUnchanged4613(context, store, prepared, writes, before);
    }

    [TestMethod]
    [DataRow("owner")]
    [DataRow("grant")]
    public void ReviewedApply4613_published_None_review_stays_non_authorizing_after_owner_or_grant_denial(
        string denial)
    {
        using var context = ReputationContext414(preserved: false);
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = Prepare518(context, store);
        var service = new OwnerBoundCharacterCreationCompletionService(store, prepared.Owners,
            context.Resolver, context.Queries);
        var stamp = prepared.Owners.Capture();
        byte[] before = File.ReadAllBytes(Record418(context));
        var review = PublishDiagnosticReview4613(context, service, prepared);
        var command = Command(review);
        var apply = CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
            CharacterCreationCampaignPhase.Apply);
        Assert.IsTrue(apply.AuthorizesOriginal(stamp.Owner.Value, prepared.Original,
            prepared.Binding, CharacterCreationCampaignPhase.Apply));

        if (denial == "owner")
        {
            prepared.Owners.Set(new OwnerScope("reviewed-apply4613-other-owner"));
            Assert.AreNotEqual(stamp, prepared.Owners.Capture());
            AssertReviewedApplyRejected4613(service.ApplyReviewedWithCampaign(prepared.Owners.Capture(),
                review, command, apply));
            AssertReviewedApplyUnchanged4613(context, store, prepared, writes, before);
        }
        else
        {
            prepared.Authority.State = CharacterCreationCampaignState.Denied;
            prepared.Authority.Failure = CharacterCreationCampaignFailure.Denied;
            Assert.IsFalse(apply.AuthorizesOriginal(stamp.Owner.Value, prepared.Original,
                prepared.Binding, CharacterCreationCampaignPhase.Apply));
        }

        // This is a diagnostic review rejection, not proof that a registered
        // Complete review reached the owner or live-grant checks in ApplyCore.
        AssertReviewedApplyRejected4613(service.ApplyReviewedWithCampaign(stamp, review, command, apply));
        AssertReviewedApplyUnchanged4613(context, store, prepared, writes, before);

        if (denial == "owner") prepared.Owners.Set(stamp.Owner);
        else
        {
            prepared.Authority.State = CharacterCreationCampaignState.AdmittedUnchangedPolicy;
            prepared.Authority.Failure = CharacterCreationCampaignFailure.None;
        }
        AssertReviewedApplyRejected4613(service.ApplyReviewedWithCampaign(prepared.Owners.Capture(), review, command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        AssertReviewedApplyUnchanged4613(context, store, prepared, writes, before);
    }

    [TestMethod]
    public void ReviewedApply4613_unsupported_Complete_cannot_prepare_an_apply_review()
    {
        using var context = ReputationContext414(preserved: false);
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = Prepare518(context, store);
        var service = new OwnerBoundCharacterCreationCompletionService(store, prepared.Owners,
            context.Resolver, context.Queries);
        var stamp = prepared.Owners.Capture();
        byte[] before = File.ReadAllBytes(Record418(context));
        var strict = prepared.Command.Proposal with { PolicyRequirement = CharacterCreationPolicyRequirement.Complete };

        // Preserve the fixture's real source schema and unsupported obligations;
        // changing only the policy requirement must not create a capability.
        var ordinary = service.ReviewWithCampaign(stamp, context.WorkspaceId, strict, prepared.Command.StartingCash,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review));
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, ordinary.Outcome);
        Assert.IsNull(ordinary.Value);
        Assert.IsTrue(ordinary.Blockers.Count > 0);
        var split = service.PrepareCompletionReviewWithCampaign(stamp, context.WorkspaceId, strict,
            prepared.Command.StartingCash,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review));
        Assert.AreEqual(ordinary.Outcome, split.Outcome);
        Assert.IsNull(split.Value);
        CollectionAssert.AreEquivalent(ordinary.Blockers.ToArray(), split.Blockers.ToArray());
        AssertReviewedApplyUnchanged4613(context, store, prepared, writes, before);
    }

    private static CharacterCreationCompletionApplyReview PublishDiagnosticReview4613(ReadyContext context,
        OwnerBoundCharacterCreationCompletionService service, Prepared518 prepared)
    {
        var stamp = prepared.Owners.Capture();
        var proposal = prepared.Command.Proposal;
        var cash = prepared.Command.StartingCash;
        Assert.AreEqual(CharacterCreationPolicyRequirement.None, proposal.PolicyRequirement);
        Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV1, proposal.RuleSourceExecutionSchema);
        var calculation = Success425(service.PrepareCompletionReviewWithCampaign(stamp,
            context.WorkspaceId, proposal, cash,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review)));
        var review = Success425(service.CompleteCompletionReviewWithCampaign(stamp,
            context.WorkspaceId, proposal, cash, calculation,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review)));
        Assert.AreNotSame(proposal, review.Proposal);
        Assert.AreEqual(JsonSerializer.Serialize(proposal), JsonSerializer.Serialize(review.Proposal));
        Assert.AreEqual(cash, review.Projection.StartingCash.Choice);
        Assert.AreEqual(prepared.Command.CompletionReviewDigest, review.Projection.ReviewDigest);
        Assert.AreEqual(prepared.Command.ProjectionDigest, review.Projection.ProjectionDigest);
        return review;
    }

    private static void AssertReviewedApplyRejected4613(
        CharacterCreationFoundationResult<CharacterCreationFinalizationReceipt> result)
    {
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, result.Outcome);
        Assert.IsNull(result.Value);
        CollectionAssert.AreEqual(new[] { CharacterCreationCompletionReviewSchemas.SnapshotConflict },
            result.Blockers.ToArray());
    }

    private static void AssertReviewedApplyUnchanged4613(ReadyContext context, FileWorkspaceStore store,
        Prepared518 prepared, CampaignWriteFault512 writes, byte[] before)
    {
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        Assert.AreEqual(0, writes.Flushed, "Rejected reviewed Apply must not enter the save pipeline.");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Record418(context)));
        var current = store.Get(context.WorkspaceId);
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries).Get(context.WorkspaceId);
        Assert.IsTrue(current.Success, current.Error);
        Assert.IsTrue(cold.Success, cold.Error);
        foreach (var value in new[] { current.Value!, cold.Value! })
        {
            Assert.AreEqual(JsonSerializer.Serialize(prepared.Original), JsonSerializer.Serialize(value));
            Assert.IsNull(value.Document.AuxiliaryState.CharacterCreationFinalizationArchive);
            Assert.IsNull(value.Document.AuxiliaryState.CharacterCreationFinalizationReceipts);
        }
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Record418(context)));
    }
}
