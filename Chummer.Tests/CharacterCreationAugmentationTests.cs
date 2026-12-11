using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationAugmentationTests
{
    [TestMethod]
    [DataRow(CharacterAugmentationKind.Cyberware)]
    [DataRow(CharacterAugmentationKind.Bioware)]
    public void Create_purchase_reserves_shared_cash_once_then_finalizes_and_cold_reopens(CharacterAugmentationKind kind)
    {
        using var context = ReadyContext.Create(true);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var owner = owners.Capture();
        var authority = Authority(context);
        var service = new CharacterCreationAugmentationService(context.Store, owners, context.Resolver, authority);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var state = Success(service.Load(owner, context.WorkspaceId, kind));
        Assert.IsTrue(state.Catalog.Exact, string.Join("; ", state.Catalog.Blockers));
        var preview = LegalPreview(service, owner, state);
        Assert.IsTrue(CharacterCyberwarePurchaseRules.IsCanonicalDigest(preview.Draft.Lines.Single().CatalogDigest));
        Assert.IsTrue(CharacterCyberwarePurchaseRules.IsCanonicalDigest(preview.Quote.QuoteDigest));
        Assert.IsTrue(CharacterCreationAugmentationRules.IsValidDraft(preview.Draft),
            "The exact authority quote must remain valid inside the Create reservation ledger.");
        var line = preview.Draft.Lines.Single();
        foreach (var wrongDomain in new[]
        {
            line with { CatalogDigest = "sha256:" + line.CatalogDigest },
            line with { Quote = line.Quote with { QuoteDigest = "sha256:" + line.Quote.QuoteDigest } }
        })
        {
            var invalid = preview.Draft with { Lines = [wrongDomain] };
            invalid = invalid with { DraftDigest = CharacterCreationAugmentationRules.DraftDigest(invalid) };
            Assert.IsFalse(CharacterCreationAugmentationRules.IsValidDraft(invalid),
                "An enclosing Create hash must not admit an invalid augmentation authority digest.");
        }
        var originalXml = before.Document.Content;
        var receipt = Success(service.Confirm(owner, new(preview, true)));
        Assert.AreEqual(receipt.ReceiptDigest, Success(service.Confirm(owner, new(preview, true))).ReceiptDigest);
        Assert.AreEqual(originalXml, context.Store.Get(context.WorkspaceId).Value!.Document.Content,
            "A Create reservation must not replace the source XML or reset another draft.");
        using var cold = context.Restart();
        service = new(cold.Store, owners, cold.Resolver, authority);
        Assert.AreEqual(receipt.ReceiptDigest, Success(service.Recover(owner, context.WorkspaceId, receipt.OperationId)).ReceiptDigest);
        var reopened = Success(service.Load(owner, context.WorkspaceId, kind));
        Assert.AreEqual(state.RemainingNuyen - preview.Quote.ChargedCost, reopened.RemainingNuyen);
        Assert.AreEqual(preview.Quote.NewEssence, reopened.Catalog.CurrentEssence);
        Assert.IsNull(reopened.PendingOperationId, "An applied receipt must not remain unknown after restart.");
        Assert.AreEqual(1, reopened.Draft!.Lines.Count);
        var secondPreview = LegalPreview(service, owner, reopened);
        Assert.IsNull(service.Confirm(owner, new(secondPreview, false)).Value);
        Assert.AreEqual(receipt.ContentRevision, cold.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        var secondReceipt = Success(service.Confirm(owner, new(secondPreview, true)));
        var twice = Success(service.Load(owner, context.WorkspaceId, kind));
        Assert.AreEqual(2, twice.Draft!.Lines.Count);
        Assert.AreEqual(preview.Quote.ChargedCost + secondPreview.Quote.ChargedCost, twice.Draft.PurchaseCost);
        Assert.AreEqual(state.RemainingNuyen - twice.Draft.PurchaseCost, twice.RemainingNuyen);
        Assert.AreEqual(receipt.ReceiptDigest, secondReceipt.PreviousReceiptDigest);
        var unknown = XElement.Parse(state.Catalog.CharacterXml);
        unknown.Add(new XElement("vendor-extension", new XAttribute("version", "future"), "preserve me"));
        Assert.IsTrue(CharacterCreationAugmentationRules.TryApply(cold.Store.Get(context.WorkspaceId).Value!,
            unknown.ToString(), out string preserved));
        Assert.IsTrue(XNode.DeepEquals(unknown.Element("vendor-extension"), XElement.Parse(preserved).Element("vendor-extension")));
        var final = cold.Finalizer.Load(new(context.WorkspaceId)).Value!;
        var cash = final.StartingCashSource!;
        var review = cold.Finalizer.Review(new(final.Binding) { StartingCash = new(cash.AuthorityDigest, cash.Dice) }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join("; ", review.Blockers));
        Assert.AreEqual(twice.RemainingNuyen.ToString(CultureInfo.InvariantCulture),
            review.OrderedDeltas.Single(row => row.DeltaId == "resources:remaining-nuyen").AfterValue);
        var command = new CharacterCreationFinalizationConfirmRequest(final.Binding, review.PreviewDigest, review.Plan!.PlanDigest,
            "augmentation-finalize", true) { StartingCash = review.Plan.StartingCash };
        var finished = cold.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, finished.Outcome, string.Join("; ", finished.Blockers));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, cold.Finalizer.Confirm(command).Outcome);
        using var finalized = context.Restart();
        var saved = finalized.Store.Get(context.WorkspaceId).Value!;
        var root = XElement.Parse(saved.Document.Content);
        var wares = root.Element("cyberwares")!.Elements("cyberware").ToArray();
        Assert.AreEqual(2, wares.Length);
        var ware = wares.Single(row => row.Element("guid")!.Value == preview.Request.InstanceId.ToString("D"));
        Assert.AreEqual(1, wares.Count(row => row.Element("guid")!.Value == secondPreview.Request.InstanceId.ToString("D")));
        Assert.AreEqual(review.Plan.NuyenRemaining, decimal.Parse(root.Element("nuyen")!.Value, CultureInfo.InvariantCulture));
        Assert.AreEqual("True", root.Element("created")!.Value);
        Assert.AreEqual(preview.Request.InstanceId.ToString("D"), ware.Element("guid")!.Value);
        Assert.AreEqual(preview.Request.Selection.SourceId.ToString("D"), ware.Element("sourceid")!.Value);
        Assert.AreEqual(preview.Quote.GradeName, ware.Element("grade")!.Value);
        Assert.AreEqual(preview.Request.Selection.Rating.ToString(), ware.Element("rating")!.Value);
        var recovery = new CharacterCreationAugmentationService(finalized.Store, owners, finalized.Resolver, authority);
        Assert.AreEqual(receipt.ReceiptDigest, Success(recovery.Recover(owner, context.WorkspaceId, receipt.OperationId)).ReceiptDigest);
        Assert.AreEqual(secondReceipt.ReceiptDigest, Success(recovery.Recover(owner, context.WorkspaceId, secondReceipt.OperationId)).ReceiptDigest);
        Assert.IsFalse(recovery.Load(owner, context.WorkspaceId, kind).Value?.Catalog.Exact == true);
    }

    [TestMethod]
    public void Retained_augmentations_share_funds_with_Gear_corrected_loadout_lifestyle_and_selected_replay()
    {
        using var context = ReadyContext.Create(true);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var owner = owners.Capture();
        var augmentation = new CharacterCreationAugmentationService(context.Store, owners, context.Resolver, Authority(context));
        var initial = Success(augmentation.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Cyberware));
        var first = Success(augmentation.Confirm(owner, new(LegalPreview(augmentation, owner, initial), true)));
        var reloaded = Success(augmentation.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Cyberware));
        var second = Success(augmentation.Confirm(owner, new(LegalPreview(augmentation, owner, reloaded), true)));
        using var cold = context.Restart();

        var gear = new CharacterCreationGearService(cold.Store, cold.Resolver);
        var gearState = gear.Load(new(context.WorkspaceId)).Value!;
        Assert.IsNotNull(gearState);
        var supplies = gearState.Authority.Options.Single(row => row.IsSelectable
            && row.SourceId == Guid.Parse("76aca45d-0d4f-45a3-a532-c47ac0b26b89"));
        CharacterCreationGearSelection[] basket = [new(supplies.OptionId, 1)];
        var gearPreview = gear.Preview(new(gearState.Binding, basket)).Value!;
        Assert.IsTrue(gearPreview.CanConfirm, string.Join("; ", gearPreview.Blockers));
        var gearSaved = gear.Confirm(new(gearState.Binding, basket, gearPreview.PreviewDigest, "augmentation-shared-gear", true));
        Assert.IsTrue(gearSaved.Success, string.Join("; ", gearSaved.Blockers));

        var loadout = new CharacterCreationLoadoutService(cold.Store, cold.Resolver);
        var state = Success(loadout.Prepare(context.WorkspaceId));
        var weapon = CheapestLoadout(state, CharacterCreationLoadoutKinds.Weapon);
        var weaponReceipt = BuyLoadout(loadout, state, new([new(weapon.OptionId, 2)], []), "augmentation-weapons");
        state = Success(loadout.Prepare(context.WorkspaceId));
        var armor = CheapestLoadout(state, CharacterCreationLoadoutKinds.Armor);
        var armorReceipt = BuyLoadout(loadout, state, new(state.Inputs.OriginalSelections.Weapons, [new(armor.OptionId)]), "augmentation-armor");
        state = Success(loadout.Prepare(context.WorkspaceId));
        Assert.IsNotNull(state.Correction);
        var corrected = BuyLoadout(loadout, state, new([new(weapon.OptionId)], state.Inputs.OriginalSelections.Armor),
            "augmentation-loadout-correction", correction: true);
        Assert.AreEqual(weapon.UnitCost + armor.UnitCost, corrected.Draft.PurchaseCost);
        Assert.AreEqual(armorReceipt.ReceiptDigest, corrected.PreviousReceiptDigest);
        Assert.IsTrue(weaponReceipt.Draft.Instances.Single().InstanceIds.Contains(
            corrected.Draft.Instances.Single(row => row.OptionId == weapon.OptionId).InstanceIds.Single()));

        var lifestyles = new CharacterCreationLifestylesService(cold.Store, cold.Resolver);
        var lifestyleState = lifestyles.Load(new(context.WorkspaceId)).Value!;
        Assert.IsNotNull(lifestyleState);
        decimal beforeLifestyle = initial.RemainingNuyen - second.Draft.PurchaseCost - supplies.PackageCost - corrected.Draft.PurchaseCost;
        Assert.AreEqual(beforeLifestyle, lifestyleState.Budget.Total);
        var low = lifestyleState.Authority.LifestyleOptions.Single(row => row.Name == "Low");
        var home = new CharacterCreationLifestyleConfiguration(Guid.NewGuid(), low.OptionId, "Reserved apartment",
            CharacterCreationLifestyleStyleIds.Standard, low.DefaultIncrementId, 1, 100m, 0,
            false, false, 0, 0, 0, 0, "Seattle", "", "", []);
        var mutation = new CharacterCreationLifestyleMutation(CharacterCreationLifestyleMutationKinds.Create, home.LifestyleId, home);
        var lifestylePreview = lifestyles.Preview(new(lifestyleState.Binding, mutation)).Value!;
        Assert.IsTrue(lifestylePreview.CanConfirm, string.Join("; ", lifestylePreview.Blockers));
        var lifestyleSaved = lifestyles.Confirm(new(lifestyleState.Binding, mutation, lifestylePreview.PreviewDigest,
            "augmentation-shared-lifestyle", true));
        Assert.IsTrue(lifestyleSaved.Success, string.Join("; ", lifestyleSaved.Blockers));

        using var reopened = context.Restart();
        var original = reopened.Store.Get(context.WorkspaceId).Value!;
        var reader = new OwnerBoundCharacterCreationCompletionReader(reopened.Store, owners, reopened.Resolver, reopened.Queries);
        var inputs = Success(reader.LoadCompletionInputsWithLoadout(owner, new(context.WorkspaceId)));
        var funding = inputs.Lifestyles.Gear.Resources;
        decimal expectedCost = second.Draft.PurchaseCost + supplies.PackageCost + corrected.Draft.PurchaseCost + lifestylePreview.BudgetAfter.Used;
        Assert.AreEqual(expectedCost, funding.KnownPurchaseCost);
        Assert.AreEqual(3, funding.LoadoutReceipts!.Count);
        Assert.AreEqual(JsonSerializer.Serialize(second.Draft), JsonSerializer.Serialize(funding.AugmentationDraft));
        Assert.AreEqual(first.ReceiptDigest, funding.AugmentationReceipts![0].ReceiptDigest);
        var choices = CharacterCreationCompletionReviewServiceTests.BaselineSelections(inputs) with { Loadout = inputs.Loadout!.OriginalSelections };
        Assert.IsTrue(inputs.Skills.Attributes.IsAugmentationContextLocked);
        var attributeSession = CharacterCreationAttributesService.CreateDraftSession(inputs.Skills.Attributes);
        Assert.IsNotNull(attributeSession);
        var editProbe = attributeSession.Preview(choices.AttributeAllocations);
        Assert.IsNull(editProbe.Value, "Even an unchanged public edit probe must retain augmentation admission.");
        CollectionAssert.Contains(editProbe.Blockers.ToArray(), CharacterCreationDraftEditBlockers.AugmentationContextLocked);
        var retainedAttributes = Success(attributeSession.PreviewCompletion(choices.AttributeAllocations));
        Assert.IsFalse(retainedAttributes.CanConfirm);
        CollectionAssert.AreEqual(new[] { CharacterCreationAttributesBlockers.DraftDuplicate }, retainedAttributes.Blockers.ToArray());
        var request = new CharacterCreationCompletionReviewRequest(inputs.SnapshotDigest, choices);
        var fullResult = CharacterCreationCompletionReviewService.Review(inputs, request);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, fullResult.Outcome,
            "Retained shared-funds review: " + string.Join("; ", fullResult.Blockers));
        var full = Success(fullResult);
        Assert.AreEqual((decimal?)(initial.RemainingNuyen - expectedCost), full.Balances.RemainingNuyen);
        var changedAttributes = choices.AttributeAllocations.Select(row => row.AttributeId == "BOD"
            ? row with { PriorityPoints = row.PriorityPoints + 1 } : row).ToArray();
        var changedResult = CharacterCreationCompletionReviewService.Review(inputs,
            request with { Selections = choices with { AttributeAllocations = changedAttributes } });
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, changedResult.Outcome);
        CollectionAssert.Contains(changedResult.Blockers.ToArray(), CharacterCreationDraftEditBlockers.AugmentationContextLocked);
        var addedQuality = inputs.Lifestyles.Qualities.Authority.Options.First(row => row.IsSelectable
            && !choices.QualityOptionIds.Contains(row.OptionId, StringComparer.Ordinal));
        var qualityChanges = choices with { QualityOptionIds = choices.QualityOptionIds.Append(addedQuality.OptionId).ToArray() };
        CollectionAssert.Contains(CharacterCreationCompletionPreservationRules.Check(inputs, qualityChanges).ToArray(),
            CharacterCreationDraftEditBlockers.AugmentationContextLocked);
        var pistols = inputs.Skills.Authority.ActiveSkills.Single(row => row.Name == "Pistols");
        var skillChanges = choices with
        {
            SkillAllocations = choices.SkillAllocations.Append(new(pistols.SourceSkillId,
                CharacterCreationSkillKinds.Active, 1, null, false)).ToArray(),
            ChangeableSkillTargets = [new(CharacterCreationSkillKinds.Active, pistols.SourceSkillId)]
        };
        CollectionAssert.Contains(CharacterCreationCompletionPreservationRules.Check(inputs, skillChanges).ToArray(),
            CharacterCreationDraftEditBlockers.AugmentationContextLocked);
        var source = reopened.Resolver.TryCreateContext(original.Document.Content)!;
        Assert.IsTrue(CharacterCreationCompletionBootstrapSnapshot.TryCapture(source, original.Document.Content, out var bootstrap));
        var witness = Success(CharacterCreationSelectedCompletionEvaluator.Capture(original, bootstrap, inputs, request));
        Assert.IsTrue(CharacterCreationCompletionReplayCodec.TryEncode(bootstrap, witness, out var encoded));
        Assert.IsTrue(CharacterCreationCompletionReplayCodec.TryDecode(encoded, out var coldBootstrap, out var coldWitness));
        var replay = Success(CharacterCreationSelectedCompletionEvaluator.Replay(original, coldBootstrap, coldWitness, request));
        Assert.AreEqual(expectedCost, replay.Resources.Budget.KnownPurchaseCost);
        Assert.AreEqual(beforeLifestyle, replay.Lifestyles.Budget.Total);
        Assert.AreEqual(JsonSerializer.Serialize(full.Balances), JsonSerializer.Serialize(replay.Balances));

        var understated = funding.AugmentationDraft! with { PurchaseCost = second.Draft.PurchaseCost - 1m };
        understated = understated with { DraftDigest = CharacterCreationAugmentationRules.DraftDigest(understated) };
        foreach (var forgedResources in new[]
        {
            funding with { KnownPurchaseCost = expectedCost - 1m },
            funding with { KnownPurchaseCost = expectedCost - 1m, AugmentationDraft = understated },
            funding with { KnownPurchaseCost = expectedCost - second.Draft.PurchaseCost, AugmentationDraft = null, AugmentationReceipts = null },
            funding with { KnownPurchaseCost = expectedCost - second.Draft.PurchaseCost + first.Draft.PurchaseCost,
                AugmentationDraft = first.Draft, AugmentationReceipts = [first] }
        })
        {
            var resealed = forgedResources with { SnapshotDigest = CharacterCreationResourcesCompletionRules.ComputeInputsDigest(forgedResources) };
            var forged = witness with { Resources = resealed };
            forged = forged with { WitnessDigest = CharacterCreationSelectedCompletionEvaluator.ComputeWitnessDigest(forged) };
            Assert.IsNull(CharacterCreationSelectedCompletionEvaluator.Replay(original, bootstrap, forged, request).Value,
                "Resealing must not understate, omit or roll back the retained augmentation ledger.");
        }
        foreach (var forgedResources in new[] { funding with { KnownPurchaseCost = expectedCost - 1m },
            funding with { KnownPurchaseCost = expectedCost - 1m, AugmentationDraft = understated } })
        {
            var resealed = forgedResources with { SnapshotDigest = CharacterCreationResourcesCompletionRules.ComputeInputsDigest(forgedResources) };
            var forged = inputs.Lifestyles.Gear with { Resources = resealed };
            forged = forged with { SnapshotDigest = CharacterCreationGearCompletionRules.ComputeInputsDigest(forged) };
            Assert.IsNull(CharacterCreationGearService.PreviewCompletion(forged, inputs.Magic, inputs.Lifestyles.Qualities,
                choices.AttributeAllocations, choices.MagicSelections, choices.QualityOptionIds, choices.TotalKarmaInvestment, choices.Gear).Value);
        }

        var final = reopened.Finalizer.Load(new(context.WorkspaceId)).Value!;
        var cash = final.StartingCashSource!;
        var review = reopened.Finalizer.Review(new(final.Binding) { StartingCash = new(cash.AuthorityDigest, cash.Dice) }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join("; ", review.Blockers));
        Assert.AreEqual((initial.RemainingNuyen - expectedCost).ToString(CultureInfo.InvariantCulture),
            review.OrderedDeltas.Single(row => row.DeltaId == "resources:remaining-nuyen").AfterValue);
        var command = new CharacterCreationFinalizationConfirmRequest(final.Binding, review.PreviewDigest, review.Plan!.PlanDigest,
            "augmentation-all-purchases-finalize", true) { StartingCash = review.Plan.StartingCash };
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, reopened.Finalizer.Confirm(command).Outcome);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, reopened.Finalizer.Confirm(command).Outcome);
        var finalized = new FileWorkspaceStore(context.Directory).Get(context.WorkspaceId).Value!;
        Assert.AreEqual(original.ContentRevision + 1, finalized.ContentRevision);
        Assert.AreEqual(JsonSerializer.Serialize(original.Document.AuxiliaryState),
            JsonSerializer.Serialize(finalized.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.State));
        var xml = XElement.Parse(finalized.Document.Content);
        Assert.AreEqual(2, xml.Element("cyberwares")!.Elements("cyberware").Count());
        Assert.AreEqual(1, xml.Element("weapons")!.Elements("weapon").Count());
        Assert.AreEqual(1, xml.Element("armors")!.Elements("armor").Count());
        Assert.AreEqual(review.Plan.NuyenRemaining, decimal.Parse(xml.Element("nuyen")!.Value, CultureInfo.InvariantCulture));
    }

    private static CharacterCreationLoadoutCatalogOption CheapestLoadout(CharacterCreationLoadoutState state, string kind)
        => state.Inputs.Authority.Options.Where(row => row.Kind == kind && row.IsSelectable && row.PricingIsExact
            && row.AvailabilityIsExact && row.Blockers.Count == 0 && row.UnitCost > 0).OrderBy(row => row.UnitCost).First();

    private static CharacterCreationLoadoutReceipt BuyLoadout(CharacterCreationLoadoutService service,
        CharacterCreationLoadoutState state, CharacterCreationLoadoutSelections selections, string key, bool correction = false)
    {
        var request = new CharacterCreationLoadoutPreviewRequest(state.Inputs.Binding, state.Inputs.SnapshotDigest, selections)
            { Correction = correction ? state.Correction : null };
        var preview = Success(service.Preview(request));
        return Success(service.Confirm(new(request, preview.PreviewDigest, key, true)));
    }

    [TestMethod]
    public void Invalid_rating_grade_shared_budget_and_nonpositive_Essence_never_produce_a_confirmable_quote()
    {
        using var context = ReadyContext.Create(true);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var authority = Authority(context);
        var service = new CharacterCreationAugmentationService(context.Store, owners, context.Resolver, authority);
        var state = Success(service.Load(owners.Capture(), context.WorkspaceId, CharacterAugmentationKind.Cyberware));
        var legal = LegalPreview(service, owners.Capture(), state);
        var selection = legal.Request.Selection;
        var entry = state.Catalog.Entries.Single(e => e.SourceId == selection.SourceId);
        foreach (var invalid in new[] { selection with { GradeId = Guid.NewGuid() }, selection with { Rating = entry.MaximumRating + 1 },
                     selection with { FreeCost = true }, selection with { Quantity = 2 } })
            Assert.IsFalse(authority.QuoteCreationAugmentation(state.Catalog, invalid, Guid.NewGuid()).Allowed);
        Assert.IsFalse(authority.QuoteCreationAugmentation(state.Catalog with { AvailableNuyen = 0 }, selection, Guid.NewGuid()).Allowed);
        Assert.IsFalse(authority.QuoteCreationAugmentation(state.Catalog with { CurrentEssence = 0 }, selection, Guid.NewGuid()).Allowed);
        var source = XElement.Parse(state.Catalog.SettingsXml);
        source.SetElementValue("availability", "0");
        Assert.IsFalse(authority.QuoteCreationAugmentation(state.Catalog with { SettingsXml = source.ToString() }, selection, Guid.NewGuid()).Allowed);
        Assert.IsFalse(authority.PrepareAugmentation(state.Catalog.CharacterXml, state.Binding.ContentRevision,
            CharacterAugmentationKind.Cyberware).Exact, "The new Create path must not grant Career purchase authorization.");
    }

    [TestMethod]
    public void Stale_revision_owner_ABA_and_forged_receipt_do_not_checkpoint()
    {
        using var context = ReadyContext.Create(true);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var owner = owners.Capture();
        var service = new CharacterCreationAugmentationService(context.Store, owners, context.Resolver, Authority(context));
        var state = Success(service.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Cyberware));
        var preview = LegalPreview(service, owner, state);
        Assert.IsNull(service.Confirm(owner, new(preview, false)).Value);
        var forged = preview with { RemainingNuyen = preview.RemainingNuyen + 1 };
        Assert.IsNull(service.Confirm(owner, new(forged, true)).Value);
        var receipt = Success(service.Confirm(owner, new(preview, true)));
        var after = context.Store.Get(context.WorkspaceId).Value!;
        Assert.IsNull(service.Confirm(owner, new(preview with { Request = preview.Request with { OperationId = Guid.NewGuid() } }, true)).Value);
        owners.Set(new OwnerScope("augmentation-other-owner"));
        Assert.IsNull(service.Confirm(owner, new(preview, true)).Value);
        owners.Set(OwnerScope.LocalSingleUser);
        Assert.IsNull(service.Recover(owner, context.WorkspaceId, receipt.OperationId).Value, "ABA owner stamps cannot recover into a different session.");
        Assert.AreEqual(after.ContentRevision, context.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        var corrupted = receipt.Draft with { PurchaseCost = 0 };
        corrupted = corrupted with { DraftDigest = CharacterCreationAugmentationRules.DraftDigest(corrupted) };
        Assert.IsFalse(CharacterCreationAugmentationRules.IsValidLedger(context.WorkspaceId, receipt.ContentRevision,
            corrupted, [receipt with { Draft = corrupted }]));
    }

    [TestMethod]
    public void Uncertain_write_survives_restart_and_does_not_dispatch_a_second_charge()
    {
        using var context = ReadyContext.Create(true);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var owner = owners.Capture();
        var fault = new BeforeReplaceFault();
        var store = new FileWorkspaceStore(context.Directory, fault);
        var authority = Authority(context);
        var service = new CharacterCreationAugmentationService(store, owners, context.Resolver, authority);
        var state = Success(service.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Cyberware));
        var preview = LegalPreview(service, owner, state);
        Assert.IsNull(service.Confirm(owner, new(preview, true)).Value);
        var cold = new FileWorkspaceStore(context.Directory);
        service = new(cold, owners, context.Resolver, authority);
        Assert.AreEqual(preview.Request.OperationId, Success(service.Load(owner, context.WorkspaceId, state.Catalog.Kind)).PendingOperationId);
        Assert.IsNull(service.Confirm(owner, new(preview, true)).Value);
        Assert.AreEqual(state.Binding.ContentRevision, cold.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(1, fault.Attempts);
    }

    [TestMethod]
    public void A_saved_augmentation_prevents_Gear_from_spending_the_same_cash()
    {
        using var context = ReadyContext.Create(true);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var service = new CharacterCreationAugmentationService(context.Store, owners, context.Resolver, Authority(context));
        var state = Success(service.Load(owners.Capture(), context.WorkspaceId, CharacterAugmentationKind.Cyberware));
        var preview = LegalPreview(service, owners.Capture(), state);
        Success(service.Confirm(owners.Capture(), new(preview, true)));
        var gear = new CharacterCreationGearService(context.Store, context.Resolver);
        var gearState = gear.Load(new(context.WorkspaceId)).Value!;
        var stock = gearState.Authority.Options.Single(row => row.IsSelectable
            && row.SourceId == Guid.Parse("76aca45d-0d4f-45a3-a532-c47ac0b26b89"));
        int quantity = checked((int)decimal.Floor(state.RemainingNuyen / stock.PackageCost));
        Assert.IsTrue(quantity > 0 && quantity <= gearState.Authority.MaximumQuantityPerLine);
        var basket = new[] { new CharacterCreationGearSelection(stock.OptionId, quantity) };
        var rejected = gear.Preview(new(gearState.Binding, basket));
        Assert.IsFalse(rejected.Value?.CanConfirm == true, "Gear used cash already reserved for the augmentation.");
    }

    [TestMethod]
    public void Ordinary_magician_review_uses_native_Create_EssenceLossChargen_effects()
    {
        using var context = ReadyContext.Create(true, talentValue: "Magician", talentRank: "B");
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var service = new CharacterCreationAugmentationService(context.Store, owners, context.Resolver, Authority(context));
        CharacterCreationAugmentationPreview? preview = null;
        for (int i = 0; i < 3; i++)
        {
            var state = Success(service.Load(owners.Capture(), context.WorkspaceId, CharacterAugmentationKind.Cyberware));
            Assert.IsTrue(state.Catalog.Exact, string.Join("; ", state.Catalog.Blockers));
            var simrig = state.Catalog.Entries.Single(e => e.Name == "Simrig");
            var standard = simrig.Grades.Single(g => g.Name == "Standard");
            preview = Success(service.Preview(owners.Capture(), new(state.Binding,
                new(CharacterAugmentationKind.Cyberware, simrig.SourceId, standard.Id, 0, 1, 0, false, 0, false),
                Guid.NewGuid(), Guid.NewGuid())));
            Success(service.Confirm(owners.Capture(), new(preview, true)));
        }
        var loss = preview!.Quote.Effects.Single(e => e.ImprovementSource == "EssenceLossChargen" && e.ImprovedName == "MAG");
        Assert.AreEqual(-1, loss.Minimum);
        Assert.AreEqual(-1, loss.Maximum);
        Assert.IsTrue(preview.Quote.Effects.All(e => e.ImprovementSource != "EssenceLoss"), "Career loss was substituted for Create loss.");
    }

    [TestMethod]
    [DataRow("Magician", "MAG")]
    [DataRow("Technomancer", "RES")]
    public void Native_ordinary_talent_grants_are_passive_only_in_their_Create_owner_context(string talent, string attribute)
    {
        using var context = ReadyContext.Create(true, talentValue: talent, talentRank: "B");
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var authority = Authority(context);
        var service = new CharacterCreationAugmentationService(context.Store, owners, context.Resolver, authority);
        var state = Success(service.Load(owners.Capture(), context.WorkspaceId, CharacterAugmentationKind.Cyberware));
        Assert.IsTrue(state.Catalog.Exact, string.Join("; ", state.Catalog.Blockers));
        Assert.AreEqual(6m, state.Catalog.CurrentEssence);
        var native = XElement.Parse(state.Catalog.CharacterXml);
        var bioware = authority.PrepareCreationAugmentation(state.Catalog.CharacterXml, state.Catalog.ContentRevision,
            CharacterAugmentationKind.Bioware, state.RemainingNuyen);
        Assert.IsTrue(bioware.Exact, string.Join("; ", bioware.Blockers));
        Assert.AreEqual(state.Catalog.CurrentEssence, bioware.CurrentEssence);
        var unlock = native.Element("improvements")!.Elements("improvement")
            .Single(i => i.Element("improvementttype")!.Value == "SpecialSkills");
        Assert.AreEqual("Quality", unlock.Element("improvementsource")!.Value);
        Assert.AreEqual(talent, unlock.Element("improvedname")!.Value);
        var quality = native.Element("qualities")!.Elements("quality")
            .Single(q => q.Element("guid")!.Value == unlock.Element("sourcename")!.Value);
        Assert.AreEqual("Heritage", quality.Element("qualitysource")!.Value);
        Assert.AreEqual(talent, quality.Element("bonus")!.Element("unlockskills")!.Value);
        Assert.IsTrue(native.Element("improvements")!.Elements("improvement").Any(i =>
            i.Element("improvementsource")!.Value == "Heritage" && i.Element("improvementttype")!.Value == "SkillBase"));

        var preview = LegalPreview(service, owners.Capture(), state);
        Assert.AreEqual(Guid.Parse("ed88f785-7d61-43ec-b4ed-0ebb94736f5e"), preview.Request.Selection.SourceId);
        Assert.AreEqual(0.2m, preview.Quote.InstalledEssence);
        var loss = preview.Quote.Effects.Single(e => e.ImprovementSource == "EssenceLossChargen" && e.ImprovedName == attribute);
        Assert.AreEqual(-1, loss.Minimum); // Native StandardRound rounds every positive fraction up, including 0.2.
        Assert.AreEqual(-1, loss.Maximum);
        Success(service.Confirm(owners.Capture(), new(preview, true)));
        using var cold = context.Restart();
        var reopened = Success(new CharacterCreationAugmentationService(cold.Store, owners, cold.Resolver, Authority(cold))
            .Load(owners.Capture(), context.WorkspaceId, CharacterAugmentationKind.Cyberware));
        Assert.IsTrue(reopened.Catalog.Exact, string.Join("; ", reopened.Catalog.Blockers));
        Assert.AreEqual(preview.Quote.NewEssence, reopened.Catalog.CurrentEssence);
        var saved = XElement.Parse(reopened.Catalog.CharacterXml);
        Assert.IsTrue(XNode.DeepEquals(native.Element("qualities"), saved.Element("qualities")));
        Assert.IsTrue(XNode.DeepEquals(native.Element("gears"), saved.Element("gears")));
        foreach (var grant in native.Element("improvements")!.Elements("improvement"))
            Assert.IsTrue(saved.Element("improvements")!.Elements("improvement").Any(i => XNode.DeepEquals(i, grant)),
                "Purchasing an augmentation must retain the complete native talent improvement.");

        void Reject(Action<XElement, XElement> change, string rejectedType = "SpecialSkills")
        {
            var altered = new XElement(native);
            var row = altered.Element("improvements")!.Elements("improvement")
                .Single(i => i.Element("improvementttype")!.Value == "SpecialSkills");
            change(altered, row);
            var denied = authority.PrepareCreationAugmentation(altered.ToString(), state.Catalog.ContentRevision,
                CharacterAugmentationKind.Cyberware, state.RemainingNuyen);
            Assert.IsFalse(denied.Exact);
            Assert.IsTrue(denied.Blockers.Any(b => b.Contains($"Active improvement '{rejectedType}'", StringComparison.Ordinal)),
                string.Join("; ", denied.Blockers));
        }
        Reject((_, row) => row.SetElementValue("improvementsource", "Heritage"));
        Reject((_, row) => row.SetElementValue("sourcename", Guid.NewGuid().ToString("D")));
        Reject((_, row) => row.SetElementValue("improvedname", "Depth"));
        Reject((_, row) => row.SetElementValue("val", "1"));
        Reject((root, _) => root.Element("improvements")!.Elements("improvement")
            .First(i => i.Element("improvementttype")!.Value == "SkillBase")
            .SetElementValue("improvementsource", "Quality"), "SkillBase");
        Reject((root, _) => root.Element("qualities")!.Elements("quality")
            .Single(q => q.Element("guid")!.Value == unlock.Element("sourcename")!.Value)
            .SetElementValue("qualitysource", "Selected"), talent == "Technomancer" ? "Gear" : "SpecialSkills");
        Reject((root, _) => root.Element("qualities")!.Elements("quality")
            .Single(q => q.Element("guid")!.Value == unlock.Element("sourcename")!.Value)
            .SetElementValue("sourceid", Guid.NewGuid().ToString("D")), talent == "Technomancer" ? "Gear" : "SpecialSkills");
        foreach (string active in new[] { "CyberwareEssCost", "BiowareEssCost", "GenetechCostMultiplier",
            "DisableCyberwareGrade", "SpecialAttBurn", "SpecialAttTotalBurnMultiplier", "UnknownTalentEffect" })
            Reject((_, row) => row.SetElementValue("improvementttype", active), active);

        foreach (string unsupported in new[] { "adept", "depenabled" })
        {
            var altered = new XElement(native);
            altered.SetElementValue(unsupported, "True");
            var denied = authority.PrepareCreationAugmentation(altered.ToString(), state.Catalog.ContentRevision,
                CharacterAugmentationKind.Cyberware, state.RemainingNuyen);
            Assert.IsFalse(denied.Exact);
            Assert.IsTrue(denied.Blockers.Any(b => b.Contains("additional Essence-loss authority", StringComparison.Ordinal)),
                string.Join("; ", denied.Blockers));
        }

        if (talent == "Technomancer")
        {
            var gearGrant = native.Element("improvements")!.Elements("improvement")
                .Single(i => i.Element("improvementttype")!.Value == "Gear");
            var persona = native.Element("gears")!.Elements("gear")
                .Single(g => g.Element("guid")!.Value == gearGrant.Element("improvedname")!.Value);
            Assert.AreEqual("Living Persona", persona.Element("name")!.Value);
            Assert.AreEqual(unlock.Element("sourcename")!.Value, persona.Element("parentid")!.Value);
            Reject((root, _) => root.Element("improvements")!.Elements("improvement")
                .Single(i => i.Element("improvementttype")!.Value == "Gear")
                .SetElementValue("improvementsource", "Heritage"), "Gear");
            Reject((root, _) => root.Element("gears")!.Elements("gear")
                .Single(g => g.Element("guid")!.Value == persona.Element("guid")!.Value)
                .SetElementValue("parentid", Guid.NewGuid().ToString("D")), "Gear");
            Reject((root, _) => root.Element("gears")!.Elements("gear")
                .Single(g => g.Element("guid")!.Value == persona.Element("guid")!.Value)
                .Element("bonus")!.Add(new XElement("cyberwareessmultiplier", "50")), "Gear");
        }

        // Isolate the new passive row from the pre-existing Heritage/Career guard.
        var career = new XElement(native);
        career.SetElementValue("created", "True");
        career.Element("improvements")!.ReplaceNodes(new XElement(unlock));
        var careerDenied = authority.PrepareAugmentation(career.ToString(), state.Catalog.ContentRevision, CharacterAugmentationKind.Bioware);
        Assert.IsFalse(careerDenied.Exact);
        Assert.IsTrue(careerDenied.Blockers.Any(b => b.Contains("Active improvement 'SpecialSkills'", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow(12, false)]
    [DataRow(16, true)]
    public void Adapsin_Create_obeys_availability_then_reserves_saves_and_reopens_without_regrading(int availability, bool allowed)
    {
        using var context = ReadyContext.Create(true, amendSettings: profile =>
        {
            if (!profile.Element("books")!.Elements("book").Any(b => b.Value == "CF"))
                profile.Element("books")!.Add(new XElement("book", "CF"));
            profile.SetElementValue("availability", availability.ToString(CultureInfo.InvariantCulture));
        });
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var owner = owners.Capture();
        var service = new CharacterCreationAugmentationService(context.Store, owners, context.Resolver, Authority(context));
        var first = Success(service.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Cyberware));
        var oldPreview = LegalPreview(service, owner, first);
        var oldReceipt = Success(service.Confirm(owner, new(oldPreview, true)));
        var bio = Success(service.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Bioware));
        Assert.IsTrue(bio.Catalog.Exact, string.Join("; ", bio.Catalog.Blockers));
        var entry = bio.Catalog.Entries.Single(e => e.Name == "Adapsin");
        Assert.AreEqual("None", entry.ForcedGrade);
        var selection = new CharacterAugmentationPurchaseSelection(CharacterAugmentationKind.Bioware,
            entry.SourceId, entry.Grades.Single(g => g.Name == "None").Id, 0, 1, 0, false, 0, false);
        var request = new CharacterCreationAugmentationRequest(bio.Binding, selection, Guid.NewGuid(), Guid.NewGuid());
        var previewResult = service.Preview(owner, request);
        if (!allowed)
        {
            Assert.IsNull(previewResult.Value, "Availability 16 treatment must not be admitted by the ordinary availability 12 profile.");
            Assert.AreEqual(oldReceipt.ContentRevision, context.Store.Get(context.WorkspaceId).Value!.ContentRevision);
            return;
        }
        var preview = Success(previewResult);
        Assert.AreEqual(30_000m, preview.Quote.ChargedCost);
        Assert.AreEqual(.2m, preview.Quote.InstalledEssence);
        Assert.AreEqual(bio.Catalog.CurrentEssence - .2m, preview.Quote.NewEssence);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        Assert.IsNull(service.Confirm(owner, new(preview, false)).Value);
        Assert.AreEqual(before.ContentRevision, context.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(before.Document.Content, context.Store.Get(context.WorkspaceId).Value!.Document.Content);
        var receipt = Success(service.Confirm(owner, new(preview, true)));
        using var cold = context.Restart();
        var resumed = new CharacterCreationAugmentationService(cold.Store, owners, cold.Resolver, Authority(cold));
        var state = Success(resumed.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Cyberware));
        Assert.IsTrue(state.Catalog.Exact, string.Join("; ", state.Catalog.Blockers));
        Assert.AreEqual(preview.Quote.NewEssence, state.Catalog.CurrentEssence);
        Assert.AreEqual(bio.RemainingNuyen - 30_000m, state.RemainingNuyen);
        Assert.AreEqual(oldPreview.Draft.Lines.Single().InstalledXml, state.Draft!.Lines[0].InstalledXml);
        Assert.AreEqual(receipt.ReceiptDigest, Success(resumed.Recover(owner, context.WorkspaceId, receipt.OperationId)).ReceiptDigest);
        Assert.IsNull(resumed.Confirm(owner, new(preview with { Request = request with { OperationId = Guid.NewGuid() } }, true)).Value);
        var cyberware = state.Catalog.Entries.Single(e => e.Name == "Simrig");
        var discounted = new CharacterAugmentationPurchaseSelection(CharacterAugmentationKind.Cyberware,
            cyberware.SourceId, cyberware.Grades.Single(g => g.Name == "Alphaware (Adapsin)").Id, 0, 1, 0, false, 0, false);
        var next = Success(resumed.Preview(owner, new(state.Binding, discounted, Guid.NewGuid(), Guid.NewGuid())));
        Assert.AreEqual(.14m, next.Quote.InstalledEssence);
        var nextReceipt = Success(resumed.Confirm(owner, new(next, true)));
        using var reopened = context.Restart();
        var loaded = Success(new CharacterCreationAugmentationService(reopened.Store, owners, reopened.Resolver, Authority(reopened))
            .Load(owner, context.WorkspaceId, CharacterAugmentationKind.Bioware));
        Assert.AreEqual(next.Quote.NewEssence, loaded.Catalog.CurrentEssence);
        Assert.AreEqual(3, loaded.Draft!.Lines.Count);
        Assert.AreEqual(nextReceipt.Draft.PurchaseCost, loaded.Draft.PurchaseCost);
        Assert.AreEqual("Adapsin", XElement.Parse(loaded.Draft.Lines[1].InstalledXml).Element("improvements")!
            .Elements("improvement").Single().Element("improvementttype")!.Value);
    }

    internal static CharacterCreationAugmentationPreview LegalPreview(CharacterCreationAugmentationService service,
        Chummer.Application.Owners.OwnerContextStamp owner, CharacterCreationAugmentationState state)
    {
        var candidates = state.Catalog.Entries.OrderBy(e => e.Name == "Simrig" ? 0 : 1);
        foreach (var entry in candidates)
        foreach (var grade in entry.Grades.Where(g => g.Name == "Standard"))
        {
            var selection = new CharacterAugmentationPurchaseSelection(state.Catalog.Kind, entry.SourceId, grade.Id,
                entry.MinimumRating, 1, 0, false, 0, false);
            var result = service.Preview(owner, new(state.Binding, selection, Guid.NewGuid(), Guid.NewGuid()));
            if (result.Value is { Quote.ChargedCost: > 0, Quote.InstalledEssence: > 0 } preview) return preview;
        }
        Assert.Fail("No supported positive-cost Create augmentation quote was available: " + string.Join("; ", state.Catalog.Blockers));
        return null!;
    }

    private static FileSystemCharacterCyberwarePurchaseAuthority Authority(ReadyContext context)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Chummer", "data", "cyberware.xml"))) root = root.Parent;
        Assert.IsNotNull(root);
        return new(new FileSystemContentOverlayCatalogService(root.FullName, root.FullName, null), context.Resolver);
    }
    private static T Success<T>(CharacterCreationFoundationResult<T> result) where T : class
    { Assert.IsNotNull(result.Value, string.Join("; ", result.Blockers)); return result.Value; }
    private sealed class BeforeReplaceFault : IFileWorkspaceStoreFaultInjector
    {
        public int Attempts { get; private set; }
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        { if (stage == FileWorkspaceStoreFaultStage.AfterTempFileFlushed) { Attempts++; throw new IOException("Test-only write interruption."); } }
    }
}
