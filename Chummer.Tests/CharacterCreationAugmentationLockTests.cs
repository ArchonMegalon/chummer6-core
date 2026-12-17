using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationAugmentationLockTests
{
    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Saved_Resources_allow_augmentation_before_equipment_and_reserve_shared_funds_once(string method)
    {
        using var context = ReadyContext.Create(includeGearReview: false, buildMethod: method);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var owner = owners.Capture();
        var service = new CharacterCreationAugmentationService(context.Store, owners, context.Resolver, Authority(context));
        var before = context.Store.Get(context.WorkspaceId).Value!;
        Assert.IsNotNull(before.Document.AuxiliaryState.CharacterCreationResourcesDraft);
        AssertNoEquipment(before);

        var state = Success(service.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Cyberware));
        Assert.IsTrue(state.Catalog.Exact);
        Assert.IsNull(state.Draft);
        Assert.AreEqual(0m, state.OtherPurchases);
        Assert.AreEqual(state.TotalStartingNuyen, state.RemainingNuyen);
        var preview = LegalPurchasePreview(service, owner, state);
        foreach (var selection in new[]
        {
            preview.Request.Selection with { GradeId = Guid.NewGuid() },
            preview.Request.Selection with { FreeCost = true },
            preview.Request.Selection with { Quantity = 2 }
        })
            Assert.IsNull(service.Preview(owner, preview.Request with { Selection = selection }).Value);
        Assert.IsFalse(bool.Parse(XElement.Parse(state.Catalog.CharacterXml).Element("created")!.Value));
        Unchanged(before, context.Store.Get(context.WorkspaceId).Value!);

        Assert.IsNull(service.Confirm(owner, new(preview, false)).Value);
        Assert.IsNull(service.Confirm(owner, new(preview with { RemainingNuyen = preview.RemainingNuyen + 1m }, true)).Value);
        Unchanged(before, context.Store.Get(context.WorkspaceId).Value!);
        var receipt = Success(service.Confirm(owner, new(preview, true)));
        var purchased = context.Store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(before.ContentRevision + 1, purchased.ContentRevision);
        Assert.AreEqual(purchased.ContentRevision, purchased.SavedRevision);
        Assert.AreEqual(before.Document.Content, purchased.Document.Content);
        AssertNoEquipment(purchased);
        Assert.AreEqual(1, purchased.Document.AuxiliaryState.CharacterCreationAugmentationReceipts!.Count);
        Assert.AreEqual(preview.Quote.ChargedCost, receipt.Draft.PurchaseCost);
        Assert.AreEqual(receipt.ReceiptDigest, Success(service.Confirm(owner, new(preview, true))).ReceiptDigest);
        Unchanged(purchased, context.Store.Get(context.WorkspaceId).Value!);

        using var cold = context.Restart();
        service = new(cold.Store, owners, cold.Resolver, Authority(cold));
        Assert.AreEqual(receipt.ReceiptDigest, Success(service.Recover(owner, context.WorkspaceId, receipt.OperationId)).ReceiptDigest);
        var reloaded = Success(service.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Cyberware));
        Assert.AreEqual(preview.Quote.ChargedCost, reloaded.ReservedAugmentations);
        Assert.AreEqual(state.TotalStartingNuyen - preview.Quote.ChargedCost, reloaded.RemainingNuyen);
        Unchanged(purchased, cold.Store.Get(context.WorkspaceId).Value!);

        var finalization = cold.Finalizer.Load(new(context.WorkspaceId));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Blocked, finalization.Outcome);
        CollectionAssert.Contains(finalization.Blockers.ToArray(), CharacterCreationFinalizationBlockers.GearDraftRequired);
        var contacts = new CharacterCreationContactsService(cold.Store, cold.Resolver).Load(new(context.WorkspaceId));
        Assert.IsFalse(contacts.Value?.CanEdit == true);
        CollectionAssert.Contains(contacts.Blockers.ToArray(), CharacterCreationContactsBlockers.BudgetAuthorityRequired);

        var gearService = new CharacterCreationGearService(cold.Store, cold.Resolver);
        var gear = gearService.Load(new(context.WorkspaceId)).Value!;
        Assert.IsTrue(gear.CanEdit, string.Join("; ", gear.Blockers));
        var stock = gear.Authority.Options.Single(row => row.IsSelectable
            && row.SourceId == Guid.Parse("76aca45d-0d4f-45a3-a532-c47ac0b26b89"));
        int quantity = checked((int)decimal.Floor(state.TotalStartingNuyen / stock.PackageCost));
        Assert.IsTrue(quantity > 0 && quantity <= gear.Authority.MaximumQuantityPerLine);
        var overspend = gearService.Preview(new(gear.Binding, [new(stock.OptionId, quantity)]));
        Assert.IsFalse(overspend.Value?.CanConfirm == true, "Gear must not reuse augmentation funds.");
        Unchanged(purchased, cold.Store.Get(context.WorkspaceId).Value!);

        CharacterCreationGearSelection[] basket = [new(stock.OptionId, 1)];
        var gearPreview = gearService.Preview(new(gear.Binding, basket)).Value!;
        Assert.IsTrue(gearPreview.CanConfirm, string.Join("; ", gearPreview.Blockers));
        Assert.IsNotNull(gearPreview.CumulativeBudgetAfter);
        Assert.AreEqual(preview.Quote.ChargedCost + stock.PackageCost, gearPreview.CumulativeBudgetAfter.KnownPurchaseCost);
        Assert.AreEqual(reloaded.RemainingNuyen - stock.PackageCost, gearPreview.CumulativeBudgetAfter.RemainingNuyen);
        var gearReceipt = gearService.Confirm(new(gear.Binding, basket, gearPreview.PreviewDigest, "gear-after-augmentation-first", true));
        Assert.AreEqual(CharacterCreationGearOutcomes.Applied, gearReceipt.Outcome, string.Join("; ", gearReceipt.Blockers));

        var loadoutService = new CharacterCreationLoadoutService(cold.Store, cold.Resolver);
        var loadout = Success(loadoutService.Prepare(context.WorkspaceId));
        Assert.AreEqual(gearPreview.CumulativeBudgetAfter.RemainingNuyen, loadout.Budget.RemainingNuyen);
        var weapon = loadout.Inputs.Authority.Options.Where(row => row.Kind == CharacterCreationLoadoutKinds.Weapon
            && row.IsSelectable && row.PricingIsExact && row.AvailabilityIsExact && row.Blockers.Count == 0 && row.UnitCost > 0m)
            .OrderBy(row => row.UnitCost).First();
        var request = new CharacterCreationLoadoutPreviewRequest(loadout.Inputs.Binding, loadout.Inputs.SnapshotDigest,
            new([new(weapon.OptionId, 1)], []));
        var weaponPreview = Success(loadoutService.Preview(request));
        var weaponReceipt = Success(loadoutService.Confirm(new(request, weaponPreview.PreviewDigest, "weapon-after-augmentation-first", true)));
        reloaded = Success(service.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Cyberware));
        Assert.AreEqual(stock.PackageCost + weaponReceipt.Draft.PurchaseCost, reloaded.OtherPurchases);
        Assert.AreEqual(preview.Quote.ChargedCost, reloaded.ReservedAugmentations);
        Assert.AreEqual(state.TotalStartingNuyen - reloaded.OtherPurchases - reloaded.ReservedAugmentations, reloaded.RemainingNuyen);

        var afterEquipment = cold.Store.Get(context.WorkspaceId).Value!;
        var history = afterEquipment.Document.AuxiliaryState;
        foreach (var invalid in new[]
        {
            history with { CharacterCreationGearDraft = null },
            history with { CharacterCreationGearDraft = history.CharacterCreationGearDraft! with { ResourcesDraftDigest = "changed" } },
            history with { CharacterCreationLoadoutDraft = null },
            history with { CharacterCreationAttributesDraft = history.CharacterCreationAttributesDraft! with { DraftDigest = "changed" } }
        })
        {
            var observed = new CharacterCreationAugmentationService(new WorkspaceContinuationReadView(WithAuxiliary(afterEquipment, invalid)),
                owners, cold.Resolver, Authority(cold));
            Assert.IsNull(observed.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Cyberware).Value);
        }
        Unchanged(afterEquipment, cold.Store.Get(context.WorkspaceId).Value!);
    }

    [TestMethod]
    public void Augmentation_without_equipment_still_rejects_missing_stale_and_unowned_inputs()
    {
        using var context = ReadyContext.Create(includeGearReview: false);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var owner = owners.Capture();
        var authority = Authority(context);
        var service = new CharacterCreationAugmentationService(context.Store, owners, context.Resolver, authority);
        var preview = LegalPurchasePreview(service, owner, Success(service.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Cyberware)));
        var saved = context.Store.Get(context.WorkspaceId).Value!;
        var state = saved.Document.AuxiliaryState;
        var invalid = new Dictionary<string, WorkspaceStoredDocument>
        {
            ["unsaved"] = saved with { ContentRevision = saved.ContentRevision + 1 },
            ["bootstrap"] = WithAuxiliary(saved, state with { CharacterCreationBootstrapBinding = null }),
            ["prerequisite"] = WithAuxiliary(saved, state with { CharacterCreationPrerequisiteDraft = null }),
            ["attributes"] = WithAuxiliary(saved, state with { CharacterCreationAttributesDraft = null }),
            ["skills"] = WithAuxiliary(saved, state with { CharacterCreationSkillsDraft = null }),
            ["qualities"] = WithAuxiliary(saved, state with { CharacterCreationQualitiesDraft = null }),
            ["resources"] = WithAuxiliary(saved, state with { CharacterCreationResourcesDraft = null }),
            ["resources receipt"] = WithAuxiliary(saved, state with { CharacterCreationResourcesReceipts = null }),
            ["resources authority"] = WithAuxiliary(saved, state with
                { CharacterCreationResourcesDraft = state.CharacterCreationResourcesDraft! with { AuthorityDigest = "changed" } }),
            ["unsupported method"] = WithAuxiliary(saved, state with
                { CharacterCreationPrerequisiteDraft = state.CharacterCreationPrerequisiteDraft! with { BuildMethod = "Karma" } }),
            ["orphan Gear receipt"] = WithAuxiliary(saved, state with { CharacterCreationGearReceipts = [null!] }),
            ["orphan loadout receipt"] = WithAuxiliary(saved, state with { CharacterCreationLoadoutReceipts = [null!] }),
            ["orphan augmentation receipt"] = WithAuxiliary(saved, state with { CharacterCreationAugmentationReceipts = [null!] })
        };
        foreach (string container in new[] { "gears", "weapons", "armors", "cyberwares" })
        {
            var raw = XElement.Parse(saved.Document.Content);
            raw.Element(container)?.Remove();
            raw.Add(new XElement(container, new XElement("imported")));
            invalid["imported " + container] = saved with { Document = saved.Document with
                { State = saved.Document.State with { Payload = raw.ToString(SaveOptions.DisableFormatting) } } };
        }
        foreach (var item in invalid)
        {
            var observed = new CharacterCreationAugmentationService(new WorkspaceContinuationReadView(item.Value), owners, context.Resolver, authority);
            var load = observed.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Cyberware);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, load.Outcome, item.Key);
            Assert.IsNull(load.Value, item.Key);
            Assert.IsNull(observed.Preview(owner, preview.Request).Value, item.Key);
        }
        Unchanged(saved, context.Store.Get(context.WorkspaceId).Value!);
    }

    [TestMethod]
    public void Augmentation_before_equipment_keeps_owner_workspace_and_revision_confirmation_binding()
    {
        using var context = ReadyContext.Create(includeGearReview: false);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var owner = owners.Capture();
        var service = new CharacterCreationAugmentationService(context.Store, owners, context.Resolver, Authority(context));
        var state = Success(service.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Cyberware));
        var preview = LegalPurchasePreview(service, owner, state);
        var saved = context.Store.Get(context.WorkspaceId).Value!;
        foreach (var binding in new[]
        {
            state.Binding with { OwnerId = "another-owner" },
            state.Binding with { WorkspaceId = new(Guid.NewGuid().ToString("D")) },
            state.Binding with { ContentRevision = state.Binding.ContentRevision + 1 },
            state.Binding with { AuxiliaryDigest = CharacterCreationFinalizationDigest.ComputeUtf8("changed") }
        })
        {
            var request = preview.Request with { Binding = binding };
            Assert.IsNull(service.Preview(owner, request).Value);
            Assert.IsNull(service.Confirm(owner, new(preview with { Request = request }, true)).Value);
        }
        owners.Set(new OwnerScope("another-owner"));
        Assert.IsNull(service.Load(owner, context.WorkspaceId, CharacterAugmentationKind.Cyberware).Value);
        Assert.IsNull(service.Preview(owner, preview.Request).Value);
        Assert.IsNull(service.Confirm(owner, new(preview, true)).Value);
        owners.Set(OwnerScope.LocalSingleUser);
        Assert.IsNull(service.Confirm(owner, new(preview, true)).Value);
        Unchanged(saved, context.Store.Get(context.WorkspaceId).Value!);
    }

    [TestMethod]
    [DataRow(null, true)]
    [DataRow("Magician", true)]
    [DataRow(null, false)]
    [DataRow("Magician", false)]
    public void Purchased_augmentation_exposes_read_only_admission_without_losing_saved_drafts_or_finalization(string? talent, bool includeGearReview)
    {
        using var context = ReadyContext.Create(includeGearReview, talentValue: talent, includeSkillPurchase: true);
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

    private static void AssertNoEquipment(WorkspaceStoredDocument saved)
    {
        Assert.IsNull(saved.Document.AuxiliaryState.CharacterCreationGearDraft);
        Assert.IsNull(saved.Document.AuxiliaryState.CharacterCreationGearReceipts);
        Assert.IsNull(saved.Document.AuxiliaryState.CharacterCreationLoadoutDraft);
        Assert.IsNull(saved.Document.AuxiliaryState.CharacterCreationLoadoutReceipts);
    }

    private static WorkspaceStoredDocument WithAuxiliary(WorkspaceStoredDocument saved, WorkspaceDocumentAuxiliaryState state)
        => saved with { Document = saved.Document with { State = saved.Document.State with { AuxiliaryState = state } } };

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
