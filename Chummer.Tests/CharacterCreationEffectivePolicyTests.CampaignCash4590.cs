using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using AllocationOwners4590 = Chummer.Tests.CharacterCreationAttributesServiceTests.AllocationOwners;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(CharacterCreationCampaignState.AuthenticatedAbsence)]
    [DataRow(CharacterCreationCampaignState.AdmittedUnchangedPolicy)]
    public void CampaignCash4590_expired_original_and_fresh_second_Review_return_cash_once_without_writes(
        CharacterCreationCampaignState state)
    {
        using var context = ReputationContext414(preserved: false);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var owners = new AllocationOwners4590();
        var prepared = PrepareDraft550(context, store, owners, state);
        var proposal = prepared.Command.Review.Review.Request;
        var stamp = owners.Capture();
        var resolver = new CampaignCashAdmission4590(context.Resolver);
        var service = new OwnerBoundCharacterCreationCompletionService(store, owners, resolver, context.Queries);
        var firstReview = CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
            CharacterCreationCampaignPhase.Review);
        byte[] before = File.ReadAllBytes(Record418(context));
        var expected = Success425(service.LoadStartingCashWithCampaign(stamp, context.WorkspaceId, proposal, firstReview));
        bool expired = false;
        resolver.OnAdmission = () =>
        {
            // Expire the original live adapter after the calculation snapshot is
            // captured, before the real source reads and selected evaluation.
            prepared.Authority.State = CharacterCreationCampaignState.Unavailable;
            prepared.Authority.Failure = CharacterCreationCampaignFailure.Unavailable;
            expired = true;
        };
        var calculation = Success425(service.PrepareStartingCashWithCampaign(stamp, context.WorkspaceId,
            proposal, firstReview));
        Assert.IsTrue(expired);
        Assert.AreEqual(CharacterCreationCampaignState.Unavailable,
            firstReview.Revalidate(proposal.CampaignAuthority).State);
        CampaignCash4590_AssertUnchanged(context, owners, prepared.Original, before);

        int expiredReads = prepared.Authority.Reads;
        var freshAuthority = new CampaignAuthority518(proposal.CampaignAuthority!, state);
        var cash = Success425(service.CompleteStartingCashWithCampaign(stamp, context.WorkspaceId, calculation,
            CharacterCreationCampaignExecutionContext.Capture(freshAuthority, CharacterCreationCampaignPhase.Review)));
        Assert.AreEqual(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(cash));
        Assert.AreEqual(expiredReads, prepared.Authority.Reads);
        Assert.IsTrue(freshAuthority.Reads > 1);
        CampaignCash4590_AssertUnchanged(context, owners, prepared.Original, before);

        CampaignCash4590_AssertRejected(service.CompleteStartingCashWithCampaign(stamp, context.WorkspaceId, calculation,
            CharacterCreationCampaignExecutionContext.Capture(freshAuthority, CharacterCreationCampaignPhase.Review)),
            CharacterCreationFoundationOutcomes.Conflict, CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        CampaignCash4590_AssertUnchanged(context, owners, prepared.Original, before);
    }

    [TestMethod]
    [DataRow("service")]
    [DataRow("owner")]
    [DataRow("owner-stamp")]
    [DataRow("workspace")]
    public void CampaignCash4590_mismatched_completion_consumes_calculation_without_writes(string mismatch)
    {
        using var context = ReputationContext414(preserved: false);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var owners = new AllocationOwners4590();
        var prepared = PrepareDraft550(context, store, owners);
        var proposal = prepared.Command.Review.Review.Request;
        var stamp = owners.Capture();
        var service = new OwnerBoundCharacterCreationCompletionService(store, owners, context.Resolver, context.Queries);
        byte[] before = File.ReadAllBytes(Record418(context));
        var calculation = Success425(service.PrepareStartingCashWithCampaign(stamp, context.WorkspaceId, proposal,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review)));
        Assert.AreEqual(0, owners.ActiveLeases);
        var completingService = mismatch == "service"
            ? new OwnerBoundCharacterCreationCompletionService(store, owners, context.Resolver, context.Queries) : service;
        var completingOwner = mismatch switch
        {
            "owner" => stamp with { Owner = new OwnerScope("campaign-cash4590-other-owner") },
            "owner-stamp" => stamp with { TransitionRevision = stamp.TransitionRevision + 1 },
            _ => stamp
        };
        var completingWorkspace = mismatch == "workspace"
            ? new CharacterWorkspaceId(Guid.NewGuid().ToString("N")) : context.WorkspaceId;
        CampaignCash4590_AssertRejected(completingService.CompleteStartingCashWithCampaign(completingOwner,
            completingWorkspace, calculation, CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
                CharacterCreationCampaignPhase.Review)), CharacterCreationFoundationOutcomes.Conflict,
            CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        // A wrong caller burns the handle; the original valid caller cannot retry it.
        CampaignCash4590_AssertRejected(service.CompleteStartingCashWithCampaign(stamp, context.WorkspaceId, calculation,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review)),
            CharacterCreationFoundationOutcomes.Conflict, CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        CampaignCash4590_AssertUnchanged(context, owners, prepared.Original, before);
    }

    [TestMethod]
    public void CampaignCash4590_source_drift_refuses_cash_and_restoring_source_does_not_restore_handle()
    {
        using var context = ReputationContext414(preserved: false);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var owners = new AllocationOwners4590();
        var prepared = PrepareDraft550(context, store, owners);
        var stamp = owners.Capture();
        var service = new OwnerBoundCharacterCreationCompletionService(store, owners, context.Resolver, context.Queries);
        byte[] before = File.ReadAllBytes(Record418(context));
        var calculation = Success425(service.PrepareStartingCashWithCampaign(stamp, context.WorkspaceId,
            prepared.Command.Review.Review.Request,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review)));
        string path = Path.Combine(context.Directory, "source", "data", "lifestyles.xml");
        byte[] source = File.ReadAllBytes(path);
        File.AppendAllText(path, "\n<!-- campaign-cash4590-source-drift -->\n");
        try
        {
            CampaignCash4590_AssertRejected(service.CompleteStartingCashWithCampaign(stamp, context.WorkspaceId,
                calculation, CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
                    CharacterCreationCampaignPhase.Review)), CharacterCreationFoundationOutcomes.Conflict,
                CharacterCreationCompletionReviewSchemas.SnapshotConflict);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Record418(context)));
            Assert.AreEqual(0, owners.ActiveLeases);
        }
        finally { File.WriteAllBytes(path, source); }

        CampaignCash4590_AssertRejected(service.CompleteStartingCashWithCampaign(stamp, context.WorkspaceId, calculation,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review)),
            CharacterCreationFoundationOutcomes.Conflict, CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        CampaignCash4590_AssertUnchanged(context, owners, prepared.Original, before);
    }

    [TestMethod]
    [DataRow("revoked")]
    [DataRow("unavailable")]
    [DataRow("during-review")]
    [DataRow("transition")]
    [DataRow("state")]
    public void CampaignCash4590_fresh_authority_must_remain_admitted_and_match_calculated_campaign(string change)
    {
        using var context = ReputationContext414(preserved: false);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var owners = new AllocationOwners4590();
        var prepared = PrepareDraft550(context, store, owners);
        var proposal = prepared.Command.Review.Review.Request;
        var stamp = owners.Capture();
        var service = new OwnerBoundCharacterCreationCompletionService(store, owners, context.Resolver, context.Queries);
        byte[] before = File.ReadAllBytes(Record418(context));
        var calculation = Success425(service.PrepareStartingCashWithCampaign(stamp, context.WorkspaceId, proposal,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review)));
        var authority = new CampaignAuthority512(proposal.CampaignAuthority!,
            CharacterCreationCampaignState.AdmittedUnchangedPolicy);
        if (change == "transition") authority.Binding = authority.Binding with { TransitionDigest = Hash512("cash4590-new-transition") };
        if (change == "state") authority.State = CharacterCreationCampaignState.AuthenticatedAbsence;
        var fresh = CharacterCreationCampaignExecutionContext.Capture(authority, CharacterCreationCampaignPhase.Review);
        if (change is "revoked" or "unavailable")
        {
            authority.State = change == "revoked" ? CharacterCreationCampaignState.Denied : CharacterCreationCampaignState.Unavailable;
            authority.Failure = change == "revoked" ? CharacterCreationCampaignFailure.Denied : CharacterCreationCampaignFailure.Unavailable;
        }
        if (change == "during-review") authority.OnRead = count =>
        {
            if (count < 3) return; // Capture and entry admission succeeded.
            authority.State = CharacterCreationCampaignState.Denied;
            authority.Failure = CharacterCreationCampaignFailure.Denied;
        };
        CampaignCash4590_AssertRejected(service.CompleteStartingCashWithCampaign(stamp, context.WorkspaceId, calculation,
            fresh), CharacterCreationFoundationOutcomes.Blocked, CharacterCreationCampaignExecutionContext.Blocker);
        if (change == "during-review") Assert.IsTrue(authority.Reads >= 3);
        CampaignCash4590_AssertRejected(service.CompleteStartingCashWithCampaign(stamp, context.WorkspaceId, calculation,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review)),
            CharacterCreationFoundationOutcomes.Conflict, CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        CampaignCash4590_AssertUnchanged(context, owners, prepared.Original, before);
    }

    [TestMethod]
    [DataRow(CharacterCreationCampaignPhase.Preparation)]
    [DataRow(CharacterCreationCampaignPhase.Apply)]
    [DataRow(CharacterCreationCampaignPhase.Replay)]
    public void CampaignCash4590_only_live_Review_can_prepare_or_complete(CharacterCreationCampaignPhase phase)
    {
        using var context = ReputationContext414(preserved: false);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var owners = new AllocationOwners4590();
        var prepared = PrepareDraft550(context, store, owners);
        var proposal = prepared.Command.Review.Review.Request;
        var stamp = owners.Capture();
        var service = new OwnerBoundCharacterCreationCompletionService(store, owners, context.Resolver, context.Queries);
        byte[] before = File.ReadAllBytes(Record418(context));
        var wrongPhase = CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, phase);
        CampaignCash4590_AssertRejected(service.PrepareStartingCashWithCampaign(stamp, context.WorkspaceId, proposal,
            wrongPhase), CharacterCreationFoundationOutcomes.Blocked, CharacterCreationCampaignExecutionContext.Blocker);
        var calculation = Success425(service.PrepareStartingCashWithCampaign(stamp, context.WorkspaceId, proposal,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review)));
        CampaignCash4590_AssertRejected(service.CompleteStartingCashWithCampaign(stamp, context.WorkspaceId, calculation,
            wrongPhase), CharacterCreationFoundationOutcomes.Blocked, CharacterCreationCampaignExecutionContext.Blocker);
        CampaignCash4590_AssertRejected(service.CompleteStartingCashWithCampaign(stamp, context.WorkspaceId, calculation,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review)),
            CharacterCreationFoundationOutcomes.Conflict, CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        CampaignCash4590_AssertUnchanged(context, owners, prepared.Original, before);
    }

    [TestMethod]
    public void CampaignCash4590_Complete_policy_keeps_existing_blockers_without_diagnostic_fallback()
    {
        using var context = ReputationContext414(preserved: false);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var owners = new AllocationOwners4590();
        // The CampaignDraft550 fixture is V4/None; its unsupported Complete
        // obligations must still prevent a starting-cash computation escaping.
        var prepared = PrepareDraft550(context, store, owners);
        var proposal = prepared.Command.Review.Review.Request with { PolicyRequirement = CharacterCreationPolicyRequirement.Complete };
        var stamp = owners.Capture();
        var service = new OwnerBoundCharacterCreationCompletionService(store, owners, context.Resolver, context.Queries);
        byte[] before = File.ReadAllBytes(Record418(context));
        var direct = service.LoadStartingCashWithCampaign(stamp, context.WorkspaceId, proposal,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review));
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, direct.Outcome);
        Assert.IsNull(direct.Value);
        Assert.IsTrue(direct.Blockers.Count > 0);
        var split = service.PrepareStartingCashWithCampaign(stamp, context.WorkspaceId, proposal,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review));
        Assert.AreEqual(direct.Outcome, split.Outcome);
        Assert.IsNull(split.Value);
        CollectionAssert.AreEqual(direct.Blockers.ToArray(), split.Blockers.ToArray());
        CampaignCash4590_AssertUnchanged(context, owners, prepared.Original, before);
    }

    private static void CampaignCash4590_AssertRejected<T>(CharacterCreationFoundationResult<T> result,
        string outcome, string blocker) where T : class
    {
        Assert.AreEqual(outcome, result.Outcome, string.Join(",", result.Blockers));
        Assert.IsNull(result.Value);
        CollectionAssert.AreEqual(new[] { blocker }, result.Blockers.ToArray());
    }

    private static void CampaignCash4590_AssertUnchanged(ReadyContext context, AllocationOwners4590 owners,
        WorkspaceStoredDocument original, byte[] before)
    {
        Assert.AreEqual(0, owners.ActiveLeases);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Record418(context)));
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries).Get(context.WorkspaceId);
        Assert.IsTrue(cold.Success, cold.Error);
        Assert.AreEqual(JsonSerializer.Serialize(original), JsonSerializer.Serialize(cold.Value));
    }

    // Keep real source admission, capture and operation scopes. The one-shot hook
    // only models expiry of the first campaign observation during calculation.
    private sealed class CampaignCashAdmission4590(ICharacterSourceDataResolver inner) : ICharacterSourceDataResolver
    {
        internal Action? OnAdmission;
        public bool UsesNativeFocusCapture1339 => inner.UsesNativeFocusCapture1339;
        public ICharacterSourceDataContext? TryCreateContext(string characterXml) => inner.TryCreateContext(characterXml);
        public ICharacterSourceDataResolver? ForCreationSourceExecution(string? schema)
        {
            var admitted = inner.ForCreationSourceExecution(schema);
            if (admitted is not null) Interlocked.Exchange(ref OnAdmission, null)?.Invoke();
            return admitted;
        }
    }
}
