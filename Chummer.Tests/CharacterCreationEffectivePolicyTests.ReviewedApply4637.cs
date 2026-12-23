using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void ReviewedApply4637_published_Complete_V4_consumer_V5_commits_fresh_once()
    {
        using var context = ReviewedApplyContext4637();
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = PrepareReviewedApply4637(context, store, writes);
        var stamp = prepared.Owners.Capture();
        var before = PersistedBytes925(context);
        AssertReviewedApplyUnchanged4637(context, store, prepared, writes, before);

        var receipt = Success425(prepared.Service.ApplyReviewedWithCampaign(stamp, prepared.Review, prepared.Command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        Assert.AreEqual(prepared.Original.ContentRevision, receipt.PreviousContentRevision);
        Assert.AreEqual(prepared.Original.ContentRevision + 1, receipt.ContentRevision);
        Assert.IsTrue(writes.Flushed > 0, "Fresh reviewed Apply must reach the real save pipeline.");
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);

        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        foreach (var read in new[] { store.Get(context.WorkspaceId), cold.Get(context.WorkspaceId) })
        {
            Assert.IsTrue(read.Success, read.Error);
            var saved = read.Value!;
            Assert.AreEqual(receipt.ContentRevision, saved.ContentRevision);
            Assert.AreEqual(receipt.ContentRevision, saved.SavedRevision);
            Assert.AreEqual(prepared.Review.Projection.CharacterXml, saved.Document.Content);
            Assert.IsTrue(bool.Parse(XDocument.Parse(saved.Document.Content).Root!.Element("created")!.Value));
            Assert.AreEqual(JsonSerializer.Serialize(receipt), JsonSerializer.Serialize(saved.Document.AuxiliaryState
                .CharacterCreationFinalizationReceipts!.Single().Receipt));
            var authority = saved.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.CompletionAuthority!;
            Assert.AreEqual(prepared.Original.Document.Content, authority.RawCharacterXml);
            Assert.AreEqual(JsonSerializer.Serialize(prepared.Review.Proposal), JsonSerializer.Serialize(authority.Proposal));
        }

        // This is the one-use published-review entry point, not committed-command recovery.
        var committed = PersistedBytes925(context);
        int flushed = writes.Flushed;
        AssertReviewedApplyRejected4613(prepared.Service.ApplyReviewedWithCampaign(stamp,
            prepared.Review, prepared.Command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        Assert.AreEqual(flushed, writes.Flushed);
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    [DataRow("null-retained-identity")]
    [DataRow("revoked-grant")]
    public void ReviewedApply4637_denial_consumes_genuine_Complete_review_without_mutation(string denial)
    {
        using var context = ReviewedApplyContext4637();
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = PrepareReviewedApply4637(context, store, writes);
        var stamp = prepared.Owners.Capture();
        var before = PersistedBytes925(context);
        var command = prepared.Command;
        var apply = CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply);
        Assert.IsTrue(apply.AuthorizesOriginal(stamp.Owner.Value, prepared.Original,
            prepared.Review.Proposal.CampaignAuthority, CharacterCreationCampaignPhase.Apply));

        if (denial == "null-retained-identity")
        {
            // Corrupt only the incoming command. Keep the actual service-published
            // Complete review and its live Apply authority intact; never reseal it.
            command = command with { Proposal = command.Proposal with
            {
                CampaignAuthority = command.Proposal.CampaignAuthority! with { RetainedIdentity = null! }
            } };
            Assert.IsTrue(CharacterCreationCompletionTransaction.IsConfirmed(command));
            Assert.IsNull(command.Proposal.CampaignAuthority!.RetainedIdentity);
        }
        else
        {
            prepared.Authority.State = CharacterCreationCampaignState.Denied;
            prepared.Authority.Failure = CharacterCreationCampaignFailure.Denied;
        }

        var rejected = prepared.Service.ApplyReviewedWithCampaign(stamp, prepared.Review, command, apply);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, rejected.Outcome);
        Assert.IsNull(rejected.Value);
        Assert.IsTrue(rejected.Blockers.Count > 0);
        if (denial == "null-retained-identity")
            AssertReviewedApplyRejected4613(rejected);
        AssertReviewedApplyUnchanged4637(context, store, prepared, writes, before);

        // Restoring both the original command and live grant cannot reuse a denied review.
        prepared.Authority.State = CharacterCreationCampaignState.AdmittedUnchangedPolicy;
        prepared.Authority.Failure = CharacterCreationCampaignFailure.None;
        AssertReviewedApplyRejected4613(prepared.Service.ApplyReviewedWithCampaign(stamp,
            prepared.Review, prepared.Command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        AssertReviewedApplyUnchanged4637(context, store, prepared, writes, before);
    }

    private static ReadyContext ReviewedApplyContext4637()
        // Copy the real source files without changing their rules. This preserves
        // Initiative925's V4 setup while allowing independent retained-store reads.
        => ReadyContext.Create(includeGearReview: true, wrapResolver: V4Sources905, amendSettings: _ => { });

    private static ReviewedApplyPrepared4637 PrepareReviewedApply4637(ReadyContext context,
        FileWorkspaceStore store, CampaignWriteFault512 writes)
    {
        using var validation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var stamp = owners.Capture();
        var reader = new OwnerBoundCharacterCreationCompletionReader(store, owners, context.Resolver, context.Queries);
        var loaded = Success425(reader.LoadCompletionInputsWithInitiativeSourceExecution(stamp,
            new(context.WorkspaceId), includeLoadout: true, includeSourcebooks: true));
        var inputs = loaded.Inputs;
        Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4, inputs.RuleSourceExecutionSchema);
        Assert.AreEqual(CharacterCreationCompletionConsumerPolicy.SchemaV5, inputs.EffectivePolicy!.Consumers!.Schema);
        var original = Read839(store, owners, context.WorkspaceId);
        Assert.IsFalse(bool.Parse(XDocument.Parse(original.Document.Content).Root!.Element("created")!.Value));
        Assert.IsNull(original.Document.AuxiliaryState.CharacterCreationFinalizationArchive);
        Assert.IsNull(original.Document.AuxiliaryState.CharacterCreationFinalizationReceipts);
        var before = PersistedBytes925(context);
        var binding = new CharacterCreationCampaignBinding(CharacterCreationCampaignBinding.SchemaV1,
            new(stamp.Owner.Value, original.Id, original.ContentRevision, original.SavedRevision,
                Hash518("reviewed-apply4637-continuation")[7..], inputs.RuleSourceCaptureDigest!,
                inputs.Skills.Binding.RawCharacterXmlDigest, original.Document.AuxiliaryStateDigest,
                inputs.SnapshotDigest, inputs.EffectivePolicy.PolicyDigest, Hash518("reviewed-apply4637-observation")),
            Hash518("reviewed-apply4637-transition"));
        var authority = new CampaignAuthority518(binding, CharacterCreationCampaignState.AdmittedUnchangedPolicy);
        var campaign = CharacterCreationCampaignExecutionContext.Capture(authority, CharacterCreationCampaignPhase.Review);
        var quality = inputs.Lifestyles.Qualities.Authority.Options.Single(row => row.IsSelectable && row.Name == "Ambidextrous");
        var proposal = SourcebookRequest800(inputs);
        proposal = proposal with
        {
            Selections = proposal.Selections with { QualityOptionIds = [quality.OptionId] },
            CampaignAuthority = binding,
            ProfileSettingsExecutionSchema = CharacterCreationCompletionReviewSchemas.ProfileSettingsExecutionV1,
            LifecycleResultSchema = CharacterCreationCompletionReviewSchemas.LifecycleResultV1,
            EssenceResultSchema = CharacterCreationCompletionReviewSchemas.EssenceResultV1,
            AugmentationEvaluationSchema = CharacterCreationAugmentationEvaluation.SchemaV1,
            EquipmentReviewSchema = CharacterCreationAmmunitionEvaluation.ChoicesV1
        };
        Assert.AreEqual(CharacterCreationPolicyRequirement.Complete, proposal.PolicyRequirement);
        Assert.AreEqual(CharacterCreationCompleteAssessment.SchemaV4, proposal.CompleteAssessmentSchema);
        Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4, proposal.RuleSourceExecutionSchema);
        var evaluated = CharacterCreationCompletionReviewService.Review(inputs, proposal,
            ruleSources: loaded.Execution, campaign: campaign);
        Assert.IsNotNull(evaluated.Value?.CompleteAssessment, string.Join(",", evaluated.Blockers));
        string diagnostic = "Genuine Complete setup required; no reviewed-Apply coverage: "
            + string.Join(",", evaluated.Blockers) + "; "
            + CompleteDiagnostic788(inputs, evaluated.Value!.CompleteAssessment!);
        Assert.IsTrue(evaluated.Value.CompleteAssessment!.SatisfiesComplete, diagnostic);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, evaluated.Outcome, diagnostic);
        Assert.AreEqual(0, evaluated.Blockers.Count);

        Assert.IsNotNull(evaluated.Value.Lifestyles);
        Assert.IsNull(evaluated.Value.Lifestyles!.StartingLifestyleId);
        Assert.AreEqual(0, evaluated.Value.Lifestyles.Lifestyles.Count);
        var source = context.Resolver.TryCreateContext(original.Document.Content);
        Assert.IsNotNull(source);
        Assert.IsTrue(source!.TryResolveCreationDefaultStartingNuyen(out var cash));
        Assert.IsNotNull(cash);
        Assert.IsTrue(CharacterCreationFinalizationStartingCashRules.SourcesMatch(cash!, evaluated.Value.Lifestyles.Authority));
        var choice = new CharacterCreationStartingCashChoice(cash!.AuthorityDigest, cash.Dice * 3);
        var service = new OwnerBoundCharacterCreationCompletionService(store, owners, context.Resolver, context.Queries);
        var calculation = Success425(service.PrepareCompletionReviewWithCampaign(stamp, context.WorkspaceId,
            proposal, choice, campaign));
        var review = Success425(service.CompleteCompletionReviewWithCampaign(stamp, context.WorkspaceId,
            proposal, choice, calculation,
            CharacterCreationCampaignExecutionContext.Capture(authority, CharacterCreationCampaignPhase.Review)));
        Assert.AreNotSame(proposal, review.Proposal);
        Assert.AreEqual(JsonSerializer.Serialize(proposal), JsonSerializer.Serialize(review.Proposal));
        Assert.AreEqual(choice, review.Projection.StartingCash.Choice);
        var command = Command(review) with { IdempotencyKey = "reviewed-apply4637-fresh-complete" };
        Assert.IsTrue(CharacterCreationCompletionTransaction.IsConfirmed(command));
        var prepared = new ReviewedApplyPrepared4637(owners, original, authority, service, review, command);
        AssertReviewedApplyUnchanged4637(context, store, prepared, writes, before);
        return prepared;
    }

    private static void AssertReviewedApplyUnchanged4637(ReadyContext context, FileWorkspaceStore store,
        ReviewedApplyPrepared4637 prepared, CampaignWriteFault512 writes, IReadOnlyDictionary<string, byte[]> before)
    {
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        Assert.AreEqual(0, writes.Flushed, "Review and denied Apply must not enter the save pipeline.");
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

    private sealed record ReviewedApplyPrepared4637(
        CharacterCreationAttributesServiceTests.AllocationOwners Owners, WorkspaceStoredDocument Original,
        CampaignAuthority518 Authority, OwnerBoundCharacterCreationCompletionService Service,
        CharacterCreationCompletionApplyReview Review, CharacterCreationCompletionApplyRequest Command);
}
