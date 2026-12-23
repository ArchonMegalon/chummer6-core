using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(CharacterCreationCampaignState.AuthenticatedAbsence)]
    [DataRow(CharacterCreationCampaignState.AdmittedUnchangedPolicy)]
    public void CalculationRecovery4769_prospective_receipt_preserves_independent_prior_draft_history(
        CharacterCreationCampaignState state)
    {
        using var context = ReputationContext414(preserved: false);
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var draft = PrepareDraft550(context, store, owners);
        var earlierSources = Success425(new OwnerBoundCharacterCreationCompletionReader(
            store, owners, context.Resolver, context.Queries)
            .LoadCompletionInputsWithRuleSourceExecution(owners.Capture(), new(context.WorkspaceId)));
        var earlierCalculation = CharacterCreationCampaignExecutionContext.Capture(
                draft.Authority, CharacterCreationCampaignPhase.Review)
            .CaptureReviewCalculation(owners.Capture().Owner.Value, draft.Original, draft.Authority.Binding, default);
        Assert.IsNotNull(earlierCalculation);
        var draftReceipt = Success425(DraftService550(context, store, owners).ApplyDraftWithCampaign(
            owners.Capture(), draft.Command,
            CharacterCreationCampaignExecutionContext.Capture(draft.Authority, CharacterCreationCampaignPhase.Apply)));
        var committedDraft = Manifest418(context)["CommittedDraftCampaigns"]![0]!
            .Deserialize<CharacterCreationCommittedCampaign>()!;
        Assert.AreEqual(draftReceipt.ReceiptDigest, committedDraft.ReceiptDigest);

        // Preserve the actual earlier receipt and its source execution separately.
        // The new calculation cannot reconstruct either from its own binding.
        var earlierRecovery = CharacterCreationCampaignRecovery.FromCommitted(committedDraft,
            new AdmittedCharacterCreationRuleSources(
                draft.Command.Review.Review.Request.RuleSourceCaptureDigest!, earlierSources.Execution, null));
        byte[] before = File.ReadAllBytes(Record418(context));
        int flushed = writes.Flushed;
        var calculated = PrepareCalculation4769(context, store, state, earlierRecovery);
        Assert.AreEqual(CharacterCreationPolicyRequirement.None, calculated.Prepared.Command.Proposal.PolicyRequirement);

        // Expiring the live grant does not change the already captured arithmetic.
        calculated.Prepared.Authority.State = CharacterCreationCampaignState.Denied;
        calculated.Prepared.Authority.Failure = CharacterCreationCampaignFailure.Denied;
        int reads = calculated.Prepared.Authority.Reads;
        var recovery = calculated.Campaign.CompletionCalculationRecovery(
            calculated.Receipt, calculated.Sources, default);
        var archive = calculated.Replacement.AuxiliaryState.CharacterCreationFinalizationArchive!;
        Assert.IsTrue(CharacterCreationCompletionTransaction.IsValidArchive(
            context.WorkspaceId, archive, calculated.Receipt, recovery));
        Assert.AreEqual(reads, calculated.Prepared.Authority.Reads);

        Assert.IsTrue(recovery.TryRecoverCampaignAuthority(calculated.Prepared.Binding,
            calculated.Receipt.ReceiptDigest, out var prospective));
        Assert.IsNotNull(prospective);
        Assert.IsTrue(prospective.IsCommittedReplay);
        Assert.IsFalse(prospective.IsCalculationOnly);
        Assert.AreEqual(CharacterCreationCampaignPhase.Replay, prospective.Phase);
        Assert.AreEqual(state, prospective.Revalidate(calculated.Prepared.Binding).State);
        Assert.IsTrue(prospective.AuthorizesOriginal(calculated.Prepared.Owners.Capture().Owner.Value,
            calculated.Prepared.Original, calculated.Prepared.Binding, CharacterCreationCampaignPhase.Replay));
        Assert.IsFalse(prospective.AuthorizesApplyBinding(calculated.Prepared.Owners.Capture().Owner.Value,
            calculated.Prepared.Command.Binding, calculated.Prepared.Binding));
        Assert.IsFalse(calculated.Campaign.AuthorizesOriginal(calculated.Prepared.Owners.Capture().Owner.Value,
            calculated.Prepared.Original, calculated.Prepared.Binding, CharacterCreationCampaignPhase.Review));
        Assert.IsFalse(CharacterCreationCompletionTransaction.TryBuild(store,
            calculated.Prepared.Owners.Capture().Owner, calculated.Prepared.Original, context.Resolver, context.Queries,
            calculated.Prepared.Command, default, out _, out _, recovery: recovery, campaign: prospective));

        Assert.IsTrue(recovery.TryRecoverCampaignAuthority(committedDraft.Binding,
            draftReceipt.ReceiptDigest, out var earlier));
        Assert.IsNotNull(earlier);
        Assert.IsTrue(earlier.IsCommittedReplay);
        Assert.AreEqual(committedDraft.Binding, earlier.Binding);
        Assert.AreEqual(committedDraft.State, earlier.Revalidate(committedDraft.Binding).State);
        Assert.IsTrue(earlier.AuthorizesOriginal(owners.Capture().Owner.Value,
            draft.Original, committedDraft.Binding, CharacterCreationCampaignPhase.Replay));
        Assert.IsFalse(recovery.TryRecoverCampaignAuthority(calculated.Prepared.Binding,
            draftReceipt.ReceiptDigest, out var mismatched));
        Assert.IsNull(mismatched);
        Assert.IsFalse(recovery.TryRecoverCampaignAuthority(committedDraft.Binding,
            calculated.Receipt.ReceiptDigest, out mismatched));
        Assert.IsNull(mismatched);

        var withoutEarlierHistory = calculated.Campaign.CompletionCalculationRecovery(calculated.Receipt,
            new AdmittedCharacterCreationRuleSources(calculated.Prepared.Command.Proposal.RuleSourceCaptureDigest!,
                calculated.Prepared.RuleSources, null), default);
        Assert.IsFalse(withoutEarlierHistory.TryRecoverCampaignAuthority(committedDraft.Binding,
            draftReceipt.ReceiptDigest, out var missing));
        Assert.IsNull(missing);
        Assert.IsFalse(CharacterCreationCompletionTransaction.IsValidArchive(
            context.WorkspaceId, archive, calculated.Receipt, withoutEarlierHistory));
        var stale = Assert.ThrowsExactly<InvalidOperationException>(() =>
            earlierCalculation.CompletionCalculationRecovery(calculated.Receipt, calculated.Sources, default));
        Assert.AreEqual(CharacterCreationCampaignExecutionContext.Blocker, stale.Message);

        Assert.AreEqual(flushed, writes.Flushed, "Prospective recovery must not save the finalization.");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Record418(context)));
        var saved = store.Get(context.WorkspaceId);
        Assert.IsTrue(saved.Success);
        Assert.IsNull(saved.Value!.Document.AuxiliaryState.CharacterCreationFinalizationArchive);
        Assert.IsNull(saved.Value.Document.AuxiliaryState.CharacterCreationFinalizationReceipts);
        Assert.IsNull(Manifest418(context)["CommittedCampaign"]);
        Assert.AreEqual(0, owners.ActiveLeases);
        Assert.AreEqual(0, calculated.Prepared.Owners.ActiveLeases);
    }

    [TestMethod]
    public void CalculationRecovery4769_recovery_requires_exact_receipt_binding_and_source_capture()
    {
        using var context = ReputationContext414(preserved: false);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var calculated = PrepareCalculation4769(context, store);
        byte[] before = File.ReadAllBytes(Record418(context));
        var recovery = calculated.Campaign.CompletionCalculationRecovery(
            calculated.Receipt, calculated.Sources, default);
        Assert.IsTrue(recovery.ValidateRetainedRuleSources());
        Assert.IsTrue(recovery.TryRecoverRuleSources(
            calculated.Prepared.Command.Proposal.RuleSourceCaptureDigest!, out var sources));
        Assert.AreSame(calculated.Prepared.RuleSources, sources);
        Assert.IsFalse(recovery.TryRecoverRuleSources(Hash518("calculation4769-other-capture"), out sources));
        Assert.IsNull(sources);
        Assert.IsFalse(recovery.TryRecoverCampaignAuthority(calculated.Prepared.Binding,
            Hash518("calculation4769-other-receipt"), out var campaign));
        Assert.IsNull(campaign);
        Assert.IsFalse(recovery.TryRecoverCampaignAuthority(calculated.Prepared.Binding with
            { TransitionDigest = Hash518("calculation4769-other-transition") },
            calculated.Receipt.ReceiptDigest, out campaign));
        Assert.IsNull(campaign);

        // A self-consistent digest still cannot substitute another receipt for
        // the independently replayed archive's actual completion authority.
        var changed = calculated.Receipt with { CompletionAuthorityDigest = Hash518("calculation4769-other-authority") };
        changed = changed with { ReceiptDigest = CharacterCreationFinalizationDigest.ComputeReceiptDigest(changed) };
        Assert.IsFalse(recovery.TryRecoverCampaignAuthority(calculated.Prepared.Binding,
            changed.ReceiptDigest, out campaign));
        Assert.IsNull(campaign);
        var changedRecovery = calculated.Campaign.CompletionCalculationRecovery(changed, calculated.Sources, default);
        Assert.IsFalse(CharacterCreationCompletionTransaction.IsValidArchive(context.WorkspaceId,
            calculated.Replacement.AuxiliaryState.CharacterCreationFinalizationArchive!, changed, changedRecovery));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Record418(context)));
    }

    [TestMethod]
    [DataRow("workspace")]
    [DataRow("content-revision")]
    [DataRow("saved-revision")]
    [DataRow("raw-character")]
    [DataRow("auxiliary-state")]
    [DataRow("receipt-digest")]
    public void CalculationRecovery4769_mismatched_receipt_is_rejected(string mismatch)
    {
        using var context = ReputationContext414(preserved: false);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var calculated = PrepareCalculation4769(context, store);
        byte[] before = File.ReadAllBytes(Record418(context));
        var receipt = mismatch switch
        {
            "workspace" => calculated.Receipt with { WorkspaceId = new CharacterWorkspaceId("calculation4769-other-workspace") },
            "content-revision" => calculated.Receipt with { PreviousContentRevision = calculated.Receipt.PreviousContentRevision + 1 },
            "saved-revision" => calculated.Receipt with { PreviousSavedRevision = calculated.Receipt.PreviousSavedRevision + 1 },
            "raw-character" => calculated.Receipt with { PreviousRawCharacterXmlDigest = Hash518("calculation4769-other-character") },
            "auxiliary-state" => calculated.Receipt with { PreviousAuxiliaryStateDigest = Hash518("calculation4769-other-state") },
            "receipt-digest" => calculated.Receipt with { ReceiptDigest = Hash518("calculation4769-invalid-receipt") },
            _ => throw new AssertFailedException("Unknown receipt mismatch.")
        };
        if (mismatch != "receipt-digest")
            receipt = receipt with { ReceiptDigest = CharacterCreationFinalizationDigest.ComputeReceiptDigest(receipt) };
        var rejected = Assert.ThrowsExactly<InvalidOperationException>(() =>
            calculated.Campaign.CompletionCalculationRecovery(receipt, calculated.Sources, default));
        Assert.AreEqual(CharacterCreationCampaignExecutionContext.Blocker, rejected.Message);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Record418(context)));
    }

    [TestMethod]
    [DataRow("Preparation")]
    [DataRow("Review")]
    [DataRow("Apply")]
    [DataRow("Replay")]
    [DataRow("committed-replay")]
    public void CalculationRecovery4769_live_phases_and_committed_replay_cannot_supply_calculation_history(string capture)
    {
        using var context = ReputationContext414(preserved: false);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var calculated = PrepareCalculation4769(context, store);
        byte[] before = File.ReadAllBytes(Record418(context));
        CharacterCreationCampaignExecutionContext? campaign;
        if (capture == "committed-replay")
        {
            var recovery = calculated.Campaign.CompletionCalculationRecovery(
                calculated.Receipt, calculated.Sources, default);
            Assert.IsTrue(recovery.TryRecoverCampaignAuthority(calculated.Prepared.Binding,
                calculated.Receipt.ReceiptDigest, out campaign));
        }
        else
            campaign = CharacterCreationCampaignExecutionContext.Capture(calculated.Prepared.Authority,
                Enum.Parse<CharacterCreationCampaignPhase>(capture));
        Assert.IsNotNull(campaign);
        var rejected = Assert.ThrowsExactly<InvalidOperationException>(() =>
            campaign.CompletionCalculationRecovery(calculated.Receipt, calculated.Sources, default));
        Assert.AreEqual(CharacterCreationCampaignExecutionContext.Blocker, rejected.Message);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Record418(context)));
    }

    private static CalculatedCompletion4769 PrepareCalculation4769(ReadyContext context, FileWorkspaceStore store,
        CharacterCreationCampaignState state = CharacterCreationCampaignState.AdmittedUnchangedPolicy,
        ICharacterCreationRuleSourceRecovery? earlier = null)
    {
        // Reuse the genuine source-backed None lifecycle; this does not assert
        // whole-character Complete while unsupported obligations remain.
        var prepared = Prepare518(context, store, state);
        var campaign = CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
                CharacterCreationCampaignPhase.Review)
            .CaptureReviewCalculation(prepared.Owners.Capture().Owner.Value, prepared.Original, prepared.Binding, default);
        Assert.IsNotNull(campaign);
        Assert.IsTrue(campaign.IsCalculationOnly);
        Assert.IsTrue(CharacterCreationCompletionTransaction.TryBuild(store, prepared.Owners.Capture().Owner,
            prepared.Original, context.Resolver, context.Queries, prepared.Command, default,
            out var replacement, out var receipt, recovery: earlier,
            campaign: CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        Assert.IsNotNull(replacement);
        Assert.IsNotNull(receipt);
        var sources = new AdmittedCharacterCreationRuleSources(
            prepared.Command.Proposal.RuleSourceCaptureDigest!, prepared.RuleSources, earlier);
        return new(prepared, campaign, replacement, receipt, sources);
    }

    private sealed record CalculatedCompletion4769(Prepared518 Prepared,
        CharacterCreationCampaignExecutionContext Campaign, WorkspaceDocument Replacement,
        CharacterCreationFinalizationReceipt Receipt, ICharacterCreationRuleSourceRecovery Sources);
}
