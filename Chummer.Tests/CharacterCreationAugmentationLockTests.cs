using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationAugmentationLockTests
{
    [TestMethod]
    [DataRow(null)]
    [DataRow("Magician")]
    public void Purchased_augmentation_exposes_read_only_admission_without_losing_saved_drafts_or_finalization(string? talent)
    {
        using var context = ReadyContext.Create(true, talentValue: talent, includeSkillPurchase: true);
        var attributesService = new CharacterCreationAttributesService(context.Store, context.Resolver);
        var beforeAttributes = Success(attributesService.Load(new(context.WorkspaceId)));
        Assert.IsFalse(beforeAttributes.IsAugmentationContextLocked);
        var edit = LegalAttributeEdit(attributesService, beforeAttributes);

        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var owner = owners.Capture();
        var purchaseService = new CharacterCreationAugmentationService(context.Store, owners, context.Resolver, Authority(context));
        var catalog = Success(purchaseService.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Cyberware));
        var purchase = LegalPurchasePreview(purchaseService, owner, catalog);
        var purchaseReceipt = Success(purchaseService.Confirm(owner, new(purchase, true)));
        var purchased = context.Store.Get(context.WorkspaceId).Value!;

        // An unchanged read is still authoritative. The new flag governs edits,
        // not the retained draft's validity for downstream steps/finalization.
        var attributes = Success(attributesService.Load(new(context.WorkspaceId)));
        Assert.IsTrue(attributes.IsAugmentationContextLocked);
        Assert.IsTrue(attributes.CanEdit);
        Assert.AreEqual(0, attributes.Blockers.Count);
        Assert.AreEqual(beforeAttributes.PendingDraft!.DraftDigest, attributes.PendingDraft!.DraftDigest);
        Assert.AreEqual(CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(beforeAttributes.Attributes),
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(attributes.Attributes));
        Locked(attributesService.Preview(new(attributes.Binding, edit.Allocations)));
        Locked(attributesService.Confirm(new(attributes.Binding, edit.Allocations, edit.Preview.PreviewDigest, true)));
        // Prepared native sliders use the same early admission as direct callers.
        var attributeSession = CharacterCreationAttributesService.CreateDraftSession(attributes);
        Assert.IsNotNull(attributeSession);
        Locked(attributeSession.Preview(edit.Allocations));
        Locked(attributeSession.Preview(edit.Allocations, attributes.PendingDraft.PlayerChosenAttributeIds));

        var skillsService = new CharacterCreationSkillsService(context.Store, context.Resolver);
        var skills = Success(skillsService.Load(new(context.WorkspaceId)));
        Assert.IsTrue(skills.IsAugmentationContextLocked);
        Assert.IsTrue(skills.CanEdit);
        Assert.AreEqual(0, skills.Blockers.Count);
        var changedSkills = skills.PendingDraft!.Allocations.ToArray();
        int activeIndex = Array.FindIndex(changedSkills, row => row.Kind == CharacterCreationSkillKinds.Active && row.Rating > 0);
        Assert.IsTrue(activeIndex >= 0);
        changedSkills[activeIndex] = changedSkills[activeIndex] with { Rating = changedSkills[activeIndex].Rating - 1 };
        var groups = skills.PendingDraft.GroupAllocations;
        Locked(skillsService.Preview(new(skills.Binding, changedSkills, groups)));
        Locked(skillsService.Confirm(new(skills.Binding, changedSkills, groups,
            edit.Preview.PreviewDigest, "locked-skills", true)));
        var skillsSession = CharacterCreationSkillsService.CreateDraftSession(skills);
        Assert.IsNotNull(skillsSession);
        Locked(skillsSession.Preview(changedSkills, groups));

        var qualitiesService = new CharacterCreationQualitiesService(context.Store, context.Resolver,
            new CharacterCreationPrerequisiteService(context.Store, new XmlCharacterFileQueries(new CharacterFileService()), context.Resolver),
            attributesService);
        var qualities = Success(qualitiesService.Load(new(context.WorkspaceId)));
        Assert.IsTrue(qualities.IsAugmentationContextLocked);
        Assert.IsTrue(qualities.CanEdit);
        Assert.AreEqual(0, qualities.Blockers.Count);
        // Even a direct caller proposing a different option cannot reach storage.
        var nextQuality = qualities.Authority.Options.First(option => option.IsSelectable
            && !qualities.PendingDraft!.SelectedOptionIds.Contains(option.OptionId, StringComparer.Ordinal));
        var changedQualities = qualities.PendingDraft!.SelectedOptionIds.Append(nextQuality.OptionId).ToArray();
        Locked(qualitiesService.Preview(new(qualities.Binding, changedQualities)));
        Locked(qualitiesService.Confirm(new(qualities.Binding, changedQualities,
            edit.Preview.PreviewDigest, "locked-qualities", Guid.NewGuid(), true)));

        if (talent is not null)
        {
            var magicService = new CharacterCreationMagicResonanceService(context.Store, context.Resolver);
            var magic = Success(magicService.Load(new(context.WorkspaceId)));
            Assert.IsTrue(magic.IsAugmentationContextLocked);
            Assert.IsTrue(magic.CanEdit);
            Assert.AreEqual(0, magic.Blockers.Count);
            var selections = magic.PendingDraft!.Selections;
            Assert.IsTrue(selections.Spells.Count > 0);
            var changedMagic = selections with { Spells = selections.Spells.Skip(1).ToArray() };
            Locked(magicService.Preview(new(magic.Binding, changedMagic)));
            Locked(magicService.Confirm(new(magic.Binding, changedMagic,
                edit.Preview.PreviewDigest, "locked-magic", true)));
        }

        Unchanged(purchased, context.Store.Get(context.WorkspaceId).Value!);
        using var cold = context.Restart();
        var reopened = cold.Store.Get(context.WorkspaceId).Value!;
        Unchanged(purchased, reopened);
        Assert.AreEqual(purchaseReceipt.ReceiptDigest,
            reopened.Document.AuxiliaryState.CharacterCreationAugmentationReceipts!.Single().ReceiptDigest);
        Assert.IsTrue(Success(new CharacterCreationAttributesService(cold.Store, cold.Resolver)
            .Load(new(context.WorkspaceId))).IsAugmentationContextLocked);

        // This needs the sibling R1 purchase-accounting repair in Root's combined
        // candidate; a context lock must never block unrelated Gear admission.
        var gearService = new CharacterCreationGearService(cold.Store, cold.Resolver);
        var gear = gearService.Load(new(context.WorkspaceId)).Value;
        Assert.IsNotNull(gear);
        Assert.IsTrue(gear.CanEdit, string.Join("; ", gear.Blockers));
        CharacterCreationGearPreview? gearPreview = null;
        CharacterCreationGearSelection[]? gearBasket = null;
        foreach (var option in gear.Authority.Options.Where(option => option.IsSelectable))
        {
            CharacterCreationGearSelection[] basket = [new(option.OptionId, 1)];
            var candidate = gearService.Preview(new(gear.Binding, basket));
            if (candidate.Value is { CanConfirm: true } preview) { gearPreview = preview; gearBasket = basket; break; }
        }
        Assert.IsNotNull(gearPreview, "An ordinary affordable Gear purchase remains usable after locked edit attempts.");
        Assert.IsNotNull(gearBasket);
        var boughtGear = gearService.Confirm(new(gear.Binding, gearBasket,
            gearPreview.PreviewDigest, "gear-after-lock", true));
        Assert.AreEqual(CharacterCreationGearOutcomes.Applied, boughtGear.Outcome, string.Join("; ", boughtGear.Blockers));

        var final = cold.Finalizer.Load(new(context.WorkspaceId)).Value!;
        var cash = final.StartingCashSource!;
        var review = cold.Finalizer.Review(new(final.Binding) { StartingCash = new(cash.AuthorityDigest, cash.Dice) }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join("; ", review.Blockers));
        var finished = cold.Finalizer.Confirm(new(final.Binding, review.PreviewDigest, review.Plan!.PlanDigest,
            "finalize-locked-context", true) { StartingCash = review.Plan.StartingCash });
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, finished.Outcome, string.Join("; ", finished.Blockers));
        using var finalized = context.Restart();
        var saved = finalized.Store.Get(context.WorkspaceId).Value!;
        var archive = saved.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.State;
        Assert.AreEqual(purchaseReceipt.ReceiptDigest, archive.CharacterCreationAugmentationReceipts!.Single().ReceiptDigest);
        Assert.AreEqual(purchased.Document.AuxiliaryState.CharacterCreationAttributesDraft!.DraftDigest,
            archive.CharacterCreationAttributesDraft!.DraftDigest);
        Assert.AreEqual(purchased.Document.AuxiliaryState.CharacterCreationSkillsDraft!.DraftDigest,
            archive.CharacterCreationSkillsDraft!.DraftDigest);
        Assert.AreEqual(purchased.Document.AuxiliaryState.CharacterCreationQualitiesDraft!.DraftDigest,
            archive.CharacterCreationQualitiesDraft!.DraftDigest);
        Assert.AreEqual(purchased.Document.AuxiliaryState.CharacterCreationMagicResonanceDraft?.DraftDigest,
            archive.CharacterCreationMagicResonanceDraft?.DraftDigest);
    }

    private static (IReadOnlyList<CharacterCreationAttributeAllocation> Allocations, CharacterCreationAttributesPreview Preview)
        LegalAttributeEdit(CharacterCreationAttributesService service, CharacterCreationAttributesState state)
    {
        var original = state.PendingDraft!.Allocations;
        foreach (var row in original)
        foreach (int delta in new[] { -1, 1 })
        {
            var changed = original.Select(item => item.AttributeId == row.AttributeId
                ? item with { PriorityPoints = item.PriorityPoints + delta } : item).ToArray();
            var result = service.Preview(new(state.Binding, changed));
            if (result.Value is { CanConfirm: true } preview && result.Blockers.Count == 0)
                return (changed, preview);
        }
        Assert.Fail("The fixture must have an otherwise legal Attributes edit before buying an augmentation.");
        return default;
    }

    private static void Locked<T>(CharacterCreationFoundationResult<T> result) where T : class
    {
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, result.Outcome);
        Assert.IsNull(result.Value);
        CollectionAssert.AreEqual(new[] { CharacterCreationDraftEditBlockers.AugmentationContextLocked }, result.Blockers.ToArray());
    }

    private static void Unchanged(WorkspaceStoredDocument expected, WorkspaceStoredDocument actual)
    {
        Assert.AreEqual(expected.ContentRevision, actual.ContentRevision);
        Assert.AreEqual(expected.SavedRevision, actual.SavedRevision);
        Assert.AreEqual(expected.Document.Content, actual.Document.Content);
        Assert.AreEqual(expected.Document.AuxiliaryStateDigest, actual.Document.AuxiliaryStateDigest);
        Assert.AreEqual(CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(expected.Document.AuxiliaryState),
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(actual.Document.AuxiliaryState));
    }

    private static CharacterCreationAugmentationPreview LegalPurchasePreview(CharacterCreationAugmentationService service,
        Chummer.Application.Owners.OwnerContextStamp owner, CharacterCreationAugmentationState state)
    {
        foreach (var entry in state.Catalog.Entries.OrderBy(entry => entry.Name == "Simrig" ? 0 : 1))
        foreach (var grade in entry.Grades.Where(grade => grade.Name == "Standard"))
        {
            var selection = new CharacterAugmentationPurchaseSelection(state.Catalog.Kind, entry.SourceId, grade.Id,
                entry.MinimumRating, 1, 0, false, 0, false);
            var result = service.Preview(owner, new(state.Binding, selection, Guid.NewGuid(), Guid.NewGuid()));
            if (result.Value is { Quote.ChargedCost: > 0, Quote.InstalledEssence: > 0 } preview) return preview;
        }
        Assert.Fail("No supported positive-cost Create augmentation quote was available.");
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
    {
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, result.Outcome, string.Join("; ", result.Blockers));
        Assert.IsNotNull(result.Value);
        return result.Value;
    }
}
