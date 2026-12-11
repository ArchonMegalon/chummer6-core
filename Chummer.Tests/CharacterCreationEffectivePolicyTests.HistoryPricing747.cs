using System.Text.Json;
using System.Text.Json.Nodes;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using AllocationOwners747 = Chummer.Tests.CharacterCreationAttributesServiceTests.AllocationOwners;
using ReadyContext747 = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    // Controller-run acceptance proposals. These use the existing real source,
    // owner-bound Draft/attribute services and private recovery fixture.
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void HistoryPricing747_second_draft_prices_current_attributes_and_preserves_exact_cold_history(bool savedMagic)
        => VerifyHistoryPricing747(savedMagic, currentSchema: false);

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void HistoryPricing747_second_draft_prices_current_attributes_and_preserves_exact_cold_history_V4(bool savedMagic)
        => VerifyHistoryPricing747(savedMagic, currentSchema: true);

    private static void VerifyHistoryPricing747(bool savedMagic, bool currentSchema)
    {
        using var context = PricingContext747(savedMagic, currentSchema);
        var owners = new AllocationOwners747();
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var first = currentSchema ? PrepareDraftInitiative886(context, store, owners)
            : PrepareDraft550(context, store, owners, includeLoadout: true, seedOwnerSelections: !savedMagic);
        var firstReceipt = Success425(DraftService550(context, store, owners).ApplyDraftWithCampaign(
            owners.Capture(), first.Command,
            CharacterCreationCampaignExecutionContext.Capture(first.Authority, CharacterCreationCampaignPhase.Apply)));
        var original = store.Get(context.WorkspaceId).Value!;
        var oldQuality = original.Document.AuxiliaryState.CharacterCreationQualitiesDraft!;
        var oldMagic = original.Document.AuxiliaryState.CharacterCreationMagicResonanceDraft;
        Assert.IsTrue(oldQuality.SelectedOptionIds.Count > 0);
        Assert.AreEqual(savedMagic, oldMagic is not null);
        byte[] firstEntry = JsonSerializer.SerializeToUtf8Bytes(original.Document.AuxiliaryState.CharacterCreationCompletionDrafts![0]);
        byte[] firstSources = File.ReadAllBytes(Artifact418(context));
        string firstCampaign = Manifest418(context)["CommittedDraftCampaigns"]![0]!.ToJsonString();

        byte[] recordBeforeReview = File.ReadAllBytes(Record418(context));
        var factory = new CampaignFactory774(owners);
        var service = Rebase774(context, store, owners, factory);
        var second = PreviewAttributes747(context, store, owners, service, karmaLevels: 1);
        var review = second.Review.Review;
        string schema = currentSchema ? CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
            : CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV2;
        Assert.AreEqual(schema, review.Request.RuleSourceExecutionSchema);
        decimal attributeCost = review.Skills!.Attributes.CreationKarmaBudget.Used;
        decimal oldAttributeCost = first.Command.Review.Review.Skills!.Attributes.CreationKarmaBudget.Used;
        Assert.IsTrue(attributeCost > oldAttributeCost);
        Assert.AreEqual((decimal)first.Command.Review.Review.Balances.RemainingCreationKarma - attributeCost + oldAttributeCost,
            (decimal)review.Balances.RemainingCreationKarma);
        Assert.AreEqual(first.Command.Review.Review.Balances.RemainingNuyen, review.Balances.RemainingNuyen);
        AssertPreserved774(first.Command.Review.Review.Request.Selections, review.Request.Selections);
        CollectionAssert.AreEqual(recordBeforeReview, File.ReadAllBytes(Record418(context)));
        const string secondKey = "history747-paid-rebase";
        var secondReceipt = Success425(service.ConfirmRebase(owners.Capture(), second, secondKey, true));
        var edited = store.Get(context.WorkspaceId).Value!;
        // A rebase appends a completion witness; it never rewrites ordinary stage history.
        Assert.AreEqual(JsonSerializer.Serialize(original.Document.AuxiliaryState.CharacterCreationAttributesDraft),
            JsonSerializer.Serialize(edited.Document.AuxiliaryState.CharacterCreationAttributesDraft));
        Assert.AreNotEqual(oldQuality.AttributesDraftDigest,
            Success425(service.Load(owners.Capture(), new(context.WorkspaceId))).PendingDraft!.DraftDigest);
        Assert.AreEqual(JsonSerializer.Serialize(oldQuality),
            JsonSerializer.Serialize(edited.Document.AuxiliaryState.CharacterCreationQualitiesDraft));
        Assert.AreEqual(JsonSerializer.Serialize(oldMagic),
            JsonSerializer.Serialize(edited.Document.AuxiliaryState.CharacterCreationMagicResonanceDraft));
        var secondEntry = edited.Document.AuxiliaryState.CharacterCreationCompletionDrafts![1];
        Assert.IsTrue(CharacterCreationCompletionReplayCodec.TryDecode(secondEntry.Baseline.SelectedReplay, out _, out var witness));
        Assert.AreEqual(schema, witness!.RuleSourceExecutionSchema);
        byte[] secondBytes = JsonSerializer.SerializeToUtf8Bytes(secondEntry);
        byte[] witnessBytes = JsonSerializer.SerializeToUtf8Bytes(witness);
        var beforeClosure = store.ExportPrivateRuleSourceClosure(owners, owners.Capture(), context.WorkspaceId, WorkspacePrivateRuleSourceClosureBinding.MaximumBytes);
        var sourceArchives = ReadWire654(beforeClosure.ExportPrivateBytes()).Archives;

        // A further review must walk past the second snapshot to the same owning
        // witness. Its saved schema, full review and compressed witness stay exact.
        var third = ReviewPricing747(context, store, owners, schema: schema);
        Assert.AreEqual(schema, third.Command.Review.Review.Request.RuleSourceExecutionSchema);
        var thirdReceipt = Success425(DraftService550(context, store, owners).ApplyDraftWithCampaign(
            owners.Capture(), third.Command,
            CharacterCreationCampaignExecutionContext.Capture(third.Authority, CharacterCreationCampaignPhase.Apply)));
        Assert.AreEqual(review.Balances, third.Command.Review.Review.Balances);
        Directory.Delete(Path.Combine(context.Directory, "source"), recursive: true);
        factory.ForbidObservation = true;
        third.Authority.State = CharacterCreationCampaignState.Unavailable;
        third.Authority.Failure = CharacterCreationCampaignFailure.Unavailable;
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var reopened = cold.Get(context.WorkspaceId);
        Assert.IsTrue(reopened.Success, "stage=history747-cold;outcome=reopen-refused");
        var entries = reopened.Value!.Document.AuxiliaryState.CharacterCreationCompletionDrafts!;
        Assert.AreEqual(3, entries.Count);
        CollectionAssert.AreEqual(new[] { firstReceipt, secondReceipt, thirdReceipt }, entries.Select(row => row.Receipt).ToArray());
        CollectionAssert.AreEqual(firstEntry, JsonSerializer.SerializeToUtf8Bytes(entries[0]));
        CollectionAssert.AreEqual(secondBytes, JsonSerializer.SerializeToUtf8Bytes(entries[1]));
        Assert.IsTrue(CharacterCreationCompletionReplayCodec.TryDecode(entries[1].Baseline.SelectedReplay, out _, out var reopenedWitness));
        CollectionAssert.AreEqual(witnessBytes, JsonSerializer.SerializeToUtf8Bytes(reopenedWitness));
        CollectionAssert.AreEqual(firstSources, File.ReadAllBytes(Artifact418(context)));
        Assert.IsTrue(Manifest418(context)["CommittedDraftCampaigns"]!.AsArray()
            .Any(row => row!.ToJsonString() == firstCampaign));
        var coldClosure = cold.ExportPrivateRuleSourceClosure(owners, owners.Capture(), context.WorkspaceId, WorkspacePrivateRuleSourceClosureBinding.MaximumBytes);
        var coldArchives = ReadWire654(coldClosure.ExportPrivateBytes()).Archives;
        Assert.IsTrue(sourceArchives.Count > 0);
        foreach (byte[] archive in sourceArchives)
            Assert.IsTrue(coldArchives.Any(value => value.AsSpan().SequenceEqual(archive)),
                "stage=history747-cold;outcome=source-archive-changed");
        byte[] record = File.ReadAllBytes(Record418(context));
        var coldService = DraftService550(context, cold, owners);
        Assert.AreEqual(secondReceipt, Success425(coldService.LookupDraft(owners.Capture(), second.ReceiptLookup(secondKey))));
        Assert.AreEqual(secondReceipt, Success425(Rebase774(context, cold, owners, factory)
            .ConfirmRebase(owners.Capture(), second, secondKey, true)));
        Assert.IsNull(coldService.ApplyDraftWithCampaign(owners.Capture(),
            third.Command with { IdempotencyKey = "history747-fresh-without-current-authority" },
            CharacterCreationCampaignExecutionContext.Capture(third.Authority, CharacterCreationCampaignPhase.Apply)).Value);
        CollectionAssert.AreEqual(record, File.ReadAllBytes(Record418(context)));
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    [TestMethod]
    public void HistoryPricing747_altered_references_or_historical_snapshot_refuse_actual_review_and_apply()
    {
        using var context = PricingContext747(savedMagic: true);
        var owners = new AllocationOwners747();
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        // Keep the paid Mystic Adept choice and positive quality inside the canonical
        // 25-Karma budget; this history case does not need the helper's extra purchases.
        var first = PrepareDraft550(context, store, owners, seedOwnerSelections: false);
        Success425(DraftService550(context, store, owners).ApplyDraftWithCampaign(owners.Capture(), first.Command,
            CharacterCreationCampaignExecutionContext.Capture(first.Authority, CharacterCreationCampaignPhase.Apply)));
        EditAttributes747(context, store, owners, karmaLevels: 1);
        var second = ReviewPricing747(context, store, owners);
        var currentAttributes = Success425(new OwnerBoundCharacterCreationAttributesService(store, owners, context.Resolver)
            .Load(owners.Capture(), new(context.WorkspaceId))).PendingDraft!;
        Assert.AreNotEqual(store.Get(context.WorkspaceId).Value!.Document.AuxiliaryState.CharacterCreationAttributesDraft!.DraftDigest,
            currentAttributes.DraftDigest);
        string original = File.ReadAllText(Record418(context));
        Action<JsonNode>[] corruptions =
        [
            state => state["CharacterCreationQualitiesDraft"]!["AttributesDraftDigest"] = Hash518("history747-altered"),
            state => state["CharacterCreationMagicResonanceDraft"]!["AttributesDraftDigest"] = Hash518("history747-altered"),
            state =>
            {
                // Repointing a retained stage to today's valid attributes is also forbidden.
                state["CharacterCreationQualitiesDraft"]!["AttributesDraftRevision"] =
                    currentAttributes.DraftRevision;
                state["CharacterCreationQualitiesDraft"]!["AttributesDraftDigest"] =
                    currentAttributes.DraftDigest;
            },
            state => state["CharacterCreationCompletionDrafts"]![0]!["Baseline"]!["OriginalState"]!["CharacterCreationAttributesDraft"] =
                JsonSerializer.SerializeToNode(currentAttributes),
            state => state["CharacterCreationCompletionDrafts"]![0]!["Baseline"]!["Schema"] = "unknown-history747"
        ];
        foreach (var corrupt in corruptions)
        {
            var record = JsonNode.Parse(original)!;
            corrupt(record["AuxiliaryState"]!);
            File.WriteAllText(Record418(context), record.ToJsonString());
            byte[] tampered = File.ReadAllBytes(Record418(context));
            var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
            Assert.IsFalse(cold.Get(context.WorkspaceId).Success);
            var service = DraftService550(context, cold, owners);
            Assert.IsNull(service.ReviewDraftWithCampaign(owners.Capture(), context.WorkspaceId,
                second.Command.Review.Review.Request,
                CharacterCreationCampaignExecutionContext.Capture(second.Authority, CharacterCreationCampaignPhase.Review)).Value);
            Assert.IsNull(service.ApplyDraftWithCampaign(owners.Capture(), second.Command,
                CharacterCreationCampaignExecutionContext.Capture(second.Authority, CharacterCreationCampaignPhase.Apply)).Value);
            CollectionAssert.AreEqual(tampered, File.ReadAllBytes(Record418(context)));
        }
        File.WriteAllText(Record418(context), original);
        Assert.IsTrue(FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries).Get(context.WorkspaceId).Success);
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    [TestMethod]
    public void HistoryPricing747_history_does_not_authorize_current_campaign_source_owner_or_revision()
    {
        using var context = PricingContext747(savedMagic: false);
        var owners = new AllocationOwners747();
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var first = PrepareDraft550(context, store, owners);
        Success425(DraftService550(context, store, owners).ApplyDraftWithCampaign(owners.Capture(), first.Command,
            CharacterCreationCampaignExecutionContext.Capture(first.Authority, CharacterCreationCampaignPhase.Apply)));
        EditAttributes747(context, store, owners, karmaLevels: 1);
        var second = ReviewPricing747(context, store, owners);
        var service = DraftService550(context, store, owners);
        byte[] record = File.ReadAllBytes(Record418(context));
        void RefuseCurrent()
        {
            Assert.IsNull(service.ReviewDraftWithCampaign(owners.Capture(), context.WorkspaceId,
                second.Command.Review.Review.Request,
                CharacterCreationCampaignExecutionContext.Capture(second.Authority, CharacterCreationCampaignPhase.Review)).Value);
            Assert.IsNull(service.ApplyDraftWithCampaign(owners.Capture(), second.Command,
                CharacterCreationCampaignExecutionContext.Capture(second.Authority, CharacterCreationCampaignPhase.Apply)).Value);
            CollectionAssert.AreEqual(record, File.ReadAllBytes(Record418(context)));
        }
        second.Authority.State = CharacterCreationCampaignState.Denied;
        second.Authority.Failure = CharacterCreationCampaignFailure.Denied;
        RefuseCurrent();
        second.Authority.State = CharacterCreationCampaignState.AdmittedUnchangedPolicy;
        second.Authority.Failure = CharacterCreationCampaignFailure.None;
        Assert.IsNull(service.ReviewDraftWithCampaign(owners.Capture(), context.WorkspaceId,
            second.Command.Review.Review.Request,
            CharacterCreationCampaignExecutionContext.Capture(first.Authority, CharacterCreationCampaignPhase.Review)).Value);
        CollectionAssert.AreEqual(record, File.ReadAllBytes(Record418(context)));

        string sourcePath = Path.Combine(context.Directory, "source", "data", "qualities.xml");
        byte[] source = File.ReadAllBytes(sourcePath);
        File.AppendAllText(sourcePath, "\n<!-- history747 current source drift -->\n");
        RefuseCurrent();
        File.WriteAllBytes(sourcePath, source);
        // Prove the drift check was a current-source refusal, not broken setup.
        second = ReviewPricing747(context, store, owners);
        EditAttributes747(context, store, owners, karmaLevels: 0);
        record = File.ReadAllBytes(Record418(context));
        RefuseCurrent();
        second = ReviewPricing747(context, store, owners);
        var staleOwner = owners.Capture();
        owners.Set(new OwnerScope("history747-other"));
        Assert.IsNull(service.ReviewDraftWithCampaign(owners.Capture(), context.WorkspaceId,
            second.Command.Review.Review.Request,
            CharacterCreationCampaignExecutionContext.Capture(second.Authority, CharacterCreationCampaignPhase.Review)).Value);
        owners.Set(staleOwner.Owner);
        Assert.IsNull(service.ReviewDraftWithCampaign(staleOwner, context.WorkspaceId,
            second.Command.Review.Review.Request,
            CharacterCreationCampaignExecutionContext.Capture(second.Authority, CharacterCreationCampaignPhase.Review)).Value);
        Assert.IsNull(service.ApplyDraftWithCampaign(staleOwner, second.Command,
            CharacterCreationCampaignExecutionContext.Capture(second.Authority, CharacterCreationCampaignPhase.Apply)).Value);
        CollectionAssert.AreEqual(record, File.ReadAllBytes(Record418(context)));
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    private static ReadyContext747 PricingContext747(bool savedMagic, bool currentSchema = false)
        => ReadyContext747.Create(includeGearReview: false, includeNonEmptyPurchases: true,
            talentValue: savedMagic ? "Mystic Adept" : null, mysticPowerPoints: savedMagic ? 1 : 0,
            // Ambidextrous requires a proven arm count, currently bounded to mundane
            // prerequisites. Keep source XML unchanged and buy a supported magic quality.
            qualityName: savedMagic ? "Acrobatic Defender" : "Ambidextrous", prepareSource: _ => { },
            wrapResolver: currentSchema ? V4Sources905 : null);

    private static decimal EditAttributes747(ReadyContext747 context, FileWorkspaceStore store,
        AllocationOwners747 owners, int karmaLevels)
    {
        var service = Rebase774(context, store, owners, new CampaignFactory774(owners));
        var preview = PreviewAttributes747(context, store, owners, service, karmaLevels);
        Success425(service.ConfirmRebase(owners.Capture(), preview,
            "history747-edit-" + preview.Review.Binding.ContentRevision, true));
        return preview.Review.Review.Skills!.Attributes.CreationKarmaBudget.Used;
    }

    private static CharacterCreationAttributesRebasePreview PreviewAttributes747(ReadyContext747 context,
        FileWorkspaceStore store, AllocationOwners747 owners, OwnerBoundCharacterCreationAttributesService service, int karmaLevels)
    {
        var state = Success425(service.Load(owners.Capture(), new(context.WorkspaceId)));
        var allocations = state.Attributes.Select(row => new CharacterCreationAttributeAllocation(row.AttributeId,
            row.PriorityPointsSpent,
            row.AttributeId == "BOD" ? karmaLevels : row.KarmaLevels)).ToArray();
        byte[] before = File.ReadAllBytes(Record418(context));
        // The ordinary page cannot strand dependent budgets. Its refusal is the
        // production contract; the owner/campaign-bound rebase prices the full graph.
        var ordinary = service.Preview(owners.Capture(), new(state.Binding, allocations));
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, ordinary.Outcome);
        CollectionAssert.Contains(ordinary.Blockers.ToArray(), CharacterCreationCompositeBaselineReader.RebaseRequired);
        Assert.IsFalse(ordinary.Value?.CanConfirm == true);
        var preview = Success425(service.PreviewRebase(owners.Capture(), new(state.Binding, allocations)));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Record418(context)));
        return preview;
    }

    private static (CharacterCreationCompletionDraftApplyRequest Command, CampaignAuthority518 Authority) ReviewPricing747(
        ReadyContext747 context, FileWorkspaceStore store, AllocationOwners747 owners,
        int maximumBytes = WorkspacePrivateRuleSourceClosureBinding.MaximumBytes,
        string schema = CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV2)
    {
        var observation = ObservePrivate654(context, store, owners, maximumBytes, schema);
        var review = Success425(DraftService550(context, store, owners).ReviewDraftWithCampaign(owners.Capture(),
            context.WorkspaceId, observation.Proposal,
            CharacterCreationCampaignExecutionContext.Capture(observation.Authority, CharacterCreationCampaignPhase.Review)));
        return (new(CharacterCreationCompletionDraftApplyRequest.SchemaV1, review,
            "history747-draft-" + review.Binding.ContentRevision, true), observation.Authority);
    }
}
