using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationManualLoadoutFinalizationTests
{
    private const string FirearmOptionId = "weapon:676660a2-3320-4b4a-acaf-f645f2ba6cd7";
    private const string KnifeOptionId = "weapon:eb16de72-e646-4880-aa5b-21a5a0a2b342";

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority, false, false, FirearmOptionId)]
    [DataRow(CharacterCreationBuildMethods.Priority, true, true, FirearmOptionId)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, true, false, FirearmOptionId)]
    [DataRow(CharacterCreationBuildMethods.Priority, false, false, KnifeOptionId)]
    [DataRow(CharacterCreationBuildMethods.Priority, true, true, KnifeOptionId)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, true, false, KnifeOptionId)]
    public void Saved_manual_purchases_finalize_normally_once_and_replay_from_cold_archive(
        string method, bool buyArmor, bool buyLifestyle, string weaponOptionId)
    {
        using var context = ReadyContext.Create(true, includeNonEmptyPurchases: true, buildMethod: method);
        var initial = context.Store.Get(context.WorkspaceId).Value!;
        var manual = new CharacterCreationLoadoutService(context.Store, context.Resolver);
        var state = manual.Prepare(context.WorkspaceId).Value!;
        Assert.IsNotNull(state);
        var weapon = state.Inputs.Authority.Options.Single(row => row.OptionId == weaponOptionId);
        Assert.AreEqual(CharacterCreationLoadoutKinds.Weapon, weapon.Kind);
        Assert.IsTrue(weapon.IsSelectable, string.Join(",", weapon.Blockers));
        if (weaponOptionId == KnifeOptionId)
        {
            Assert.AreEqual(Guid.Parse("eb16de72-e646-4880-aa5b-21a5a0a2b342"), weapon.SourceId);
            Assert.AreEqual("Knife", weapon.Name);
            Assert.AreEqual("Blades", weapon.Category);
            Assert.AreEqual("SR5", weapon.SourceBook);
            Assert.AreEqual("422", weapon.Page);
            Assert.AreEqual(10m, weapon.UnitCost);
            Assert.IsTrue(weapon.PricingIsExact);
            Assert.IsTrue(weapon.AvailabilityIsExact);
            Assert.AreEqual(0, weapon.Availability);
            Assert.AreEqual(CharacterCreationGearLegality.Legal, weapon.Legality);
            Assert.AreEqual("Melee", XElement.Parse(weapon.SourceNodeXml).Element("type")!.Value);
            Assert.AreEqual("({STR}+1)P", XElement.Parse(weapon.SourceNodeXml).Element("damage")!.Value);
            Assert.AreEqual("melee", (string?)XElement.Parse(weapon.SourceCategoryXml).Attribute("type"));
        }
        var first = Purchase(manual, state, new([new(weapon.OptionId, 2)], []), "normal-manual-weapons");
        var purchasedLine = first.Receipt.Draft.Lines.Single();
        Assert.AreEqual(weapon.SourceId, purchasedLine.SourceId);
        Assert.AreEqual(weapon.UnitCost, purchasedLine.UnitCost);
        Assert.AreEqual(2, purchasedLine.Quantity);
        Assert.AreEqual(weapon.UnitCost * 2, first.Receipt.Draft.PurchaseCost);
        Assert.AreEqual(weapon.SourceNodeXml, purchasedLine.SourceNodeXml);
        Assert.AreEqual(weapon.SourceNodeDigest, purchasedLine.SourceNodeDigest);
        Assert.AreEqual(weapon.SourceCategoryXml, purchasedLine.SourceCategoryXml);
        Assert.AreEqual(weapon.SourceCategoryDigest, purchasedLine.SourceCategoryDigest);
        Assert.AreEqual(2, first.Receipt.Draft.Instances.Single().InstanceIds.Distinct().Count());
        CharacterCreationLoadoutConfirmRequest? armorCommand = null;
        if (buyArmor)
        {
            state = manual.Prepare(context.WorkspaceId).Value!;
            var armor = Cheapest(state.Inputs, CharacterCreationLoadoutKinds.Armor);
            armorCommand = Purchase(manual, state,
                new(state.Inputs.OriginalSelections.Weapons, [new(armor.OptionId)]), "normal-manual-armor").Command;
        }
        decimal lifestyleCost = buyLifestyle ? BuyLifestyle(context) : 0m;
        var before = context.Store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(initial.Document.Content, before.Document.Content,
            "Manual purchases must retain the original player graph until finalization.");
        var draft = before.Document.AuxiliaryState.CharacterCreationLoadoutDraft!;
        CollectionAssert.AreEqual(first.Receipt.Draft.Instances.Single().InstanceIds.ToArray(),
            draft.Instances.Single(row => row.OptionId == weapon.OptionId).InstanceIds.ToArray());

        var writes = new CommitProbe();
        var store = new FileWorkspaceStore(context.Directory, writes);
        var pendingCheckpoint = SnapshotCheckpoint(context.Directory);
        var finalizer = ReadyContext.BuildFinalizer(store, context.Queries, context.Resolver);
        var (review, command) = Review(finalizer, context.WorkspaceId);
        var plan = review.Plan!;
        decimal creationFunding = before.Document.AuxiliaryState.CharacterCreationResourcesDraft!.Budget.TotalStartingNuyen;
        decimal gearCost = before.Document.AuxiliaryState.CharacterCreationGearDraft!.Budget.BasketCost;
        Assert.IsTrue(gearCost > 0);
        decimal remaining = creationFunding - gearCost - lifestyleCost - draft.PurchaseCost;
        Assert.IsTrue(remaining >= 0);
        Assert.AreEqual(remaining.ToString(CultureInfo.InvariantCulture),
            review.OrderedDeltas.Single(row => row.DeltaId == "resources:remaining-nuyen").AfterValue);
        Assert.AreEqual(Math.Min(remaining, plan.CarryoverPolicy!.MaximumNuyen) + plan.StartingNuyen,
            plan.NuyenRemaining);
        Assert.AreEqual(draft.PurchaseCost, review.OrderedDeltas
            .Where(row => row.Kind is CharacterCreationLoadoutKinds.Weapon or CharacterCreationLoadoutKinds.Armor)
            .Sum(row => row.NuyenCost));
        foreach (var line in draft.Lines)
            foreach (string anchor in line.SourceAnchorIds)
                CollectionAssert.Contains(review.SourceAnchorIds.ToArray(), anchor);
        Assert.AreEqual(0, writes.Replacements, "Load and Review must remain read-only.");
        Assert.IsTrue(CharacterCreationFinalizationTransaction.TryBuild(
            store, Chummer.Contracts.Owners.OwnerScope.LocalSingleUser, before, context.Resolver, context.Queries,
            command, out var canonical, out _));
        Assert.IsFalse(store.ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(before.Id,
            before.ContentRevision, before.Document.AuxiliaryStateDigest, canonical!).Success,
            "Even a valid manual-purchase finalization requires the source-admitted typed commit.");
        Assert.AreEqual(0, writes.Replacements);
        AssertUnchanged(before, store.Get(context.WorkspaceId).Value!);
        AssertCheckpointUnchanged(context.Directory, pendingCheckpoint);
        var confirmed = finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, confirmed.Outcome, string.Join(",", confirmed.Blockers));
        Assert.IsNotNull(confirmed.Value);
        Assert.AreEqual(1, writes.Replacements);

        var cold = new FileWorkspaceStore(context.Directory, writes);
        var career = cold.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(before.ContentRevision + 1, career.ContentRevision);
        Assert.AreEqual(career.ContentRevision, career.SavedRevision);
        Assert.HasCount(1, career.Document.AuxiliaryState.CharacterCreationFinalizationReceipts!);
        var coldEntry = career.Document.AuxiliaryState.CharacterCreationFinalizationReceipts!.Single();
        var receipt = coldEntry.Receipt;
        Assert.AreEqual(CharacterCreationFinalizationDigest.ComputeIdempotencyKeyDigest(command.IdempotencyKey),
            coldEntry.IdempotencyKeyDigest);
        Assert.AreEqual(confirmed.Value.IdempotencyKeyDigest, coldEntry.IdempotencyKeyDigest);
        Assert.AreEqual(confirmed.Value.CommandDigest, coldEntry.CommandDigest);
        Assert.AreEqual(context.WorkspaceId, receipt.WorkspaceId);
        Assert.AreEqual(method, receipt.BuildMethod);
        Assert.AreEqual(before.ContentRevision, receipt.PreviousContentRevision);
        Assert.AreEqual(before.SavedRevision, receipt.PreviousSavedRevision);
        Assert.AreEqual(career.ContentRevision, receipt.ContentRevision);
        Assert.AreEqual(career.SavedRevision, receipt.SavedRevision);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, receipt.PreviousAuxiliaryStateDigest);
        Assert.AreEqual(command.Binding.AuthorityDigest, receipt.AuthorityDigest);
        Assert.AreEqual(command.PreviewDigest, receipt.PreviewDigest);
        Assert.AreEqual(command.PlanDigest, receipt.PlanDigest);
        Assert.AreEqual(plan.ExpectedResultRawCharacterXmlDigest, receipt.RawCharacterXmlDigest);
        Assert.IsTrue(receipt.CharacterCreated);
        Assert.IsTrue(receipt.RequiresFreshCareerReopen);
        // Confirm and replay return the receipt payload, not its persisted ledger envelope.
        string coldReceipt = JsonSerializer.Serialize(receipt);
        Assert.AreEqual(JsonSerializer.Serialize(confirmed.Value), coldReceipt);
        Assert.IsNull(career.Document.AuxiliaryState.CharacterCreationLoadoutDraft);
        Assert.IsNull(career.Document.AuxiliaryState.CharacterCreationLoadoutReceipts);
        Assert.AreEqual(JsonSerializer.Serialize(before.Document.AuxiliaryState),
            JsonSerializer.Serialize(career.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.State));
        Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidTransition(context.WorkspaceId,
            before.ContentRevision, before.SavedRevision, career.ContentRevision, before.Document, career.Document));
        var root = XElement.Parse(career.Document.Content);
        Assert.AreEqual("True", root.Element("created")!.Value);
        Assert.AreEqual(creationFunding, decimal.Parse(root.Element("startingnuyen")!.Value, CultureInfo.InvariantCulture));
        Assert.AreEqual(plan.NuyenRemaining, decimal.Parse(root.Element("nuyen")!.Value, CultureInfo.InvariantCulture));
        AssertSavedGraph(root, draft);
        var careerCheckpoint = SnapshotCheckpoint(context.Directory);

        // Neither finalization nor purchase retries may ask current source data
        // to reconstruct or reprice an already accepted historical decision.
        var unavailable = new UnavailableResolver();
        var replayFinalizer = ReadyContext.BuildFinalizer(cold, context.Queries, unavailable);
        var replay = replayFinalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, replay.Outcome);
        Assert.AreEqual(confirmed.Value!.ReceiptDigest, replay.Value!.ReceiptDigest);
        Assert.AreEqual(coldReceipt, JsonSerializer.Serialize(replay.Value));
        var lookup = replayFinalizer.LookupReceipt(new(context.WorkspaceId, command.IdempotencyKey));
        Assert.AreEqual(confirmed.Value.ReceiptDigest,
            lookup.Value!.ReceiptDigest);
        Assert.AreEqual(coldReceipt, JsonSerializer.Serialize(lookup.Value));
        var replayManual = new CharacterCreationLoadoutService(cold, unavailable);
        var replayPurchase = replayManual.Confirm(first.Command);
        Assert.AreEqual(first.Receipt.ReceiptDigest, replayPurchase.Value!.ReceiptDigest);
        Assert.AreEqual(JsonSerializer.Serialize(first.Receipt), JsonSerializer.Serialize(replayPurchase.Value));
        if (armorCommand is not null) Assert.IsNotNull(replayManual.Confirm(armorCommand).Value);
        Assert.AreEqual(1, writes.Replacements);
        Assert.AreEqual(career.ContentRevision, cold.Get(context.WorkspaceId).Value!.ContentRevision);
        if (buyLifestyle) AssertRestoredArchive(context, cold, career, command, first.Command);
        var unchanged = new FileWorkspaceStore(context.Directory, writes).Get(context.WorkspaceId).Value!;
        AssertUnchanged(career, unchanged);
        Assert.AreEqual(career.LastUpdatedUtc, unchanged.LastUpdatedUtc);
        Assert.AreEqual(JsonSerializer.Serialize(career.Document.AuxiliaryState),
            JsonSerializer.Serialize(unchanged.Document.AuxiliaryState));
        AssertSavedGraph(XElement.Parse(unchanged.Document.Content), draft);
        AssertCheckpointUnchanged(context.Directory, careerCheckpoint);
    }

    [TestMethod]
    public void Corrected_manual_instances_finalize_once_with_original_receipts_archived()
    {
        using var context = ReadyContext.Create(true, includeNonEmptyPurchases: true);
        var manual = new CharacterCreationLoadoutService(context.Store, context.Resolver);
        var state = manual.Prepare(context.WorkspaceId).Value!;
        var weapon = Cheapest(state.Inputs, CharacterCreationLoadoutKinds.Weapon);
        var armor = Cheapest(state.Inputs, CharacterCreationLoadoutKinds.Armor);
        var original = Purchase(manual, state, new([new(weapon.OptionId, 2)], [new(armor.OptionId)]), "final-original");
        state = manual.Prepare(context.WorkspaceId).Value!;
        var other = state.Inputs.Authority.Options.Where(row => row.Kind == CharacterCreationLoadoutKinds.Armor
            && row.IsSelectable && row.OptionId != armor.OptionId && row.UnitCost > 0).OrderBy(row => row.UnitCost).First();
        var preview = manual.Preview(new(state.Inputs.Binding, state.Inputs.SnapshotDigest,
            new([new(weapon.OptionId)], [new(other.OptionId)])) { Correction = state.Correction });
        Assert.IsNotNull(preview.Value, string.Join(",", preview.Blockers));
        var correction = new CharacterCreationLoadoutConfirmRequest(preview.Value.Request, preview.Value.PreviewDigest, "final-correction", true);
        var corrected = manual.Confirm(correction).Value!;
        Assert.IsNotNull(corrected);
        var store = new FileWorkspaceStore(context.Directory);
        var before = store.Get(context.WorkspaceId).Value!;
        var finalizer = ReadyContext.BuildFinalizer(store, context.Queries, context.Resolver);
        var (review, command) = Review(finalizer, context.WorkspaceId);
        Assert.AreEqual(preview.Value.RemainingNuyen.ToString(CultureInfo.InvariantCulture),
            review.OrderedDeltas.Single(row => row.DeltaId == "resources:remaining-nuyen").AfterValue);
        var result = finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, result.Outcome, string.Join(",", result.Blockers));
        var cold = new FileWorkspaceStore(context.Directory);
        var career = cold.Get(context.WorkspaceId).Value!;
        var archive = career.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.State;
        Assert.AreEqual(2, archive.CharacterCreationLoadoutReceipts!.Count);
        Assert.AreEqual(original.Receipt.ReceiptDigest, archive.CharacterCreationLoadoutReceipts[0].ReceiptDigest);
        Assert.AreEqual(corrected.ReceiptDigest, archive.CharacterCreationLoadoutReceipts[1].ReceiptDigest);
        Assert.AreEqual(before.ContentRevision + 1, career.ContentRevision);
        AssertSavedGraph(XElement.Parse(career.Document.Content), corrected.Draft);
        var replay = new CharacterCreationLoadoutService(cold, new UnavailableResolver());
        Assert.AreEqual(corrected.ReceiptDigest, replay.Confirm(correction).Value!.ReceiptDigest);
        Assert.AreEqual(original.Receipt.ReceiptDigest, replay.Confirm(original.Command).Value!.ReceiptDigest);
        Assert.AreEqual(career.ContentRevision, cold.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.IsNull(replay.Prepare(context.WorkspaceId).Value, "Career stock must never gain creation correction authority.");
    }

    [TestMethod]
    public void Initial_resources_refuses_same_source_imported_stock_without_removal_refund_or_draft_mutation()
    {
        using var context = ReadyContext.CreateUnprepared(CharacterCreationBuildMethods.Priority);
        var unprepared = context.Store.Get(context.WorkspaceId).Value!;
        Assert.IsTrue(context.Resolver.TryCreateContext(unprepared.Document.Content)!
            .TryResolveCreationLoadoutAuthority(out var authority));
        var weapon = authority.Options.Where(row => row.Kind == CharacterCreationLoadoutKinds.Weapon
                && row.IsSelectable && row.UnitCost > 0m).OrderBy(row => row.UnitCost).First();
        Assert.IsTrue(CharacterCreationLoadoutRules.TryProjectBasket(new([new(weapon.OptionId)], []), authority,
            out var lines, out _, out _));
        var importedId = Guid.NewGuid();
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryBuildGraph(lines,
            CharacterCreationLoadoutRules.Compute("existing-stock-fixture"), out var weapons, out _, [new(weapon.OptionId, [importedId])]));

        // Bind the imported shape before any drafts. A source-exact item is not
        // evidence that its historical cost is exempt from the starting budget.
        var root = XElement.Parse(unprepared.Document.Content);
        root.Element("weapons")?.Remove();
        root.Add(new XElement("weapons", weapons.Select(row => new XElement(row))));
        var workspaceId = new CharacterWorkspaceId(Guid.NewGuid().ToString("N"));
        var document = new WorkspaceDocument(new WorkspacePayloadEnvelope("sr5", 1,
            "sr5/chum5-xml", root.ToString(SaveOptions.DisableFormatting)));
        Assert.IsTrue(CharacterCreationBootstrapAuthority.TryPrepareBinding(workspaceId, document, context.Resolver,
            out var binding, out _, out var bootstrapBlockers), string.Join(",", bootstrapBlockers));
        document = document with { State = document.State with
        {
            AuxiliaryState = new WorkspaceDocumentAuxiliaryState(CharacterCreationBootstrapBinding: binding)
        } };
        var created = ((ICharacterCreationBootstrapAtomicCreateCapability)context.Store)
            .CreateCharacterCreationBootstrapWorkspaceDocument(workspaceId, document);
        Assert.IsTrue(created.Success, created.Error);

        var prerequisites = new CharacterCreationPrerequisiteService(context.Store, context.Queries, context.Resolver);
        var prerequisite = prerequisites.Load(new(workspaceId)).Value!;
        Assert.IsNotNull(prerequisite);
        var ranks = CharacterCreationPrerequisiteServiceTests.Assign("A", "E", "B", "C", "D");
        var heritage = prerequisite.Authority.Options.Single(row => row.CategoryId == CharacterCreationPriorityCategoryIds.Heritage
            && row.Rank == "A").HeritageOptions.First(row => row.IsEnabled && row.MetavariantSourceId is null && row.MetatypeName == "Human");
        var talent = prerequisite.Authority.Options.Single(row => row.CategoryId == CharacterCreationPriorityCategoryIds.Talent
            && row.Rank == "E").TalentOptions.First(row => row.IsEnabled
                && string.Equals(row.Value, CharacterCreationMagicResonanceKinds.Mundane, StringComparison.OrdinalIgnoreCase)
                && row.Magic is null && row.Resonance is null && row.Depth is null
                && row.ActiveSkillGrant is null && row.SkillGroupGrant is null);
        var foundation = prerequisites.Preview(new(prerequisite.Binding, ranks)
        { HeritageSelectionId = heritage.SelectionId, TalentSelectionId = talent.SelectionId }).Value!;
        Assert.IsNotNull(foundation);
        var foundationReceipt = prerequisites.Confirm(new(foundation.Binding, ranks, foundation.PreviewDigest, ExplicitlyConfirmed: true)
        { HeritageSelectionId = heritage.SelectionId, TalentSelectionId = talent.SelectionId });
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, foundationReceipt.Outcome, string.Join(",", foundationReceipt.Blockers));

        var before = context.Store.Get(workspaceId).Value!;
        Assert.IsTrue(context.Resolver.TryCreateContext(before.Document.Content)!
            .TryResolveCreationLoadoutAuthority(out var importedAuthority));
        var sameSource = importedAuthority.Options.Single(row => row.OptionId == weapon.OptionId);
        Assert.IsTrue(sameSource.IsSelectable);
        Assert.AreEqual(weapon.SourceId, sameSource.SourceId);
        Assert.AreEqual(weapon.UnitCost, sameSource.UnitCost);
        Assert.AreEqual(weapon.SourceNodeDigest, sameSource.SourceNodeDigest);
        var original = XElement.Parse(before.Document.Content).Element("weapons")!.Elements("weapon").Single();
        Assert.AreEqual(importedId.ToString("D"), original.Element("guid")!.Value);
        Assert.AreEqual(sameSource.SourceId.ToString("D"), original.Element("sourceid")!.Value);
        Assert.AreEqual(sameSource.UnitCost, decimal.Parse(original.Element("cost")!.Value, CultureInfo.InvariantCulture));
        Assert.IsNull(before.Document.AuxiliaryState.CharacterCreationResourcesDraft);
        Assert.IsNull(before.Document.AuxiliaryState.CharacterCreationResourcesReceipts);
        Assert.IsNull(before.Document.AuxiliaryState.CharacterCreationLoadoutDraft);
        Assert.IsNull(before.Document.AuxiliaryState.CharacterCreationLoadoutReceipts);

        var resources = new CharacterCreationResourcesService(context.Store, context.Resolver);
        var loaded = resources.Load(new(workspaceId));
        Assert.AreEqual(CharacterCreationResourcesOutcomes.Available, loaded.Outcome);
        Assert.IsNotNull(loaded.Value);
        Assert.IsFalse(loaded.Value.CanEdit);
        Assert.IsFalse(loaded.Value.Budget.IsExact);
        CollectionAssert.AreEqual(new[] { CharacterCreationResourcesBlockers.PurchaseCostAuthorityRequired }, loaded.Blockers.ToArray());
        AssertUnchanged(before, context.Store.Get(workspaceId).Value!);
        var zeroKarma = loaded.Value.Options.Single(row => row.IsEnabled && row.KarmaInvestment == 0);
        var preview = resources.Preview(new(loaded.Value.Binding, zeroKarma.OptionId));
        Assert.AreEqual(CharacterCreationResourcesOutcomes.Blocked, preview.Outcome);
        Assert.IsNotNull(preview.Value);
        Assert.IsFalse(preview.Value.CanConfirm);
        CollectionAssert.Contains(preview.Blockers.ToArray(), CharacterCreationResourcesBlockers.PurchaseCostAuthorityRequired);
        AssertUnchanged(before, context.Store.Get(workspaceId).Value!);
        var refused = resources.Confirm(new(preview.Value.Binding, zeroKarma.OptionId, preview.Value.PreviewDigest,
            "refuse-initial-resources-beside-import", ExplicitlyConfirmed: true));
        Assert.AreEqual(CharacterCreationResourcesOutcomes.Blocked, refused.Outcome);
        Assert.IsNull(refused.Value);
        CollectionAssert.Contains(refused.Blockers.ToArray(), CharacterCreationResourcesBlockers.PurchaseCostAuthorityRequired);

        // No purchase/correction was admitted: preserve cash, original stock and
        // every draft/receipt, including after a real FileWorkspaceStore reopen.
        AssertUnchanged(before, context.Store.Get(workspaceId).Value!);
        var cold = new FileWorkspaceStore(context.Directory).Get(workspaceId).Value!;
        AssertUnchanged(before, cold);
        Assert.AreEqual(JsonSerializer.Serialize(before.Document.AuxiliaryState), JsonSerializer.Serialize(cold.Document.AuxiliaryState));
        var retained = XElement.Parse(cold.Document.Content);
        Assert.IsTrue(XNode.DeepEquals(original, retained.Element("weapons")!.Elements("weapon").Single()));
        Assert.AreEqual(importedId.ToString("D"), retained.Element("weapons")!.Element("weapon")!.Element("guid")!.Value);
        Assert.AreEqual(root.Element("nuyen")!.Value, retained.Element("nuyen")!.Value, "Refusal must not refund original stock or grant funding.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Imported_or_advanced_inventory_does_not_gain_draft_correction_authority(bool advanced)
    {
        using var context = ReadyContext.Create(true);
        var manual = new CharacterCreationLoadoutService(context.Store, context.Resolver);
        var state = manual.Prepare(context.WorkspaceId).Value!;
        var weapon = Cheapest(state.Inputs, CharacterCreationLoadoutKinds.Weapon);
        var purchased = Purchase(manual, state, new([new(weapon.OptionId)], []), "import-boundary-original");
        var before = context.Store.Get(context.WorkspaceId).Value!;
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryBuildGraph(purchased.Receipt.Draft.Lines,
            purchased.Receipt.Draft.DraftDigest, out var weapons, out _, purchased.Receipt.Draft.Instances));
        var root = XElement.Parse(before.Document.Content);
        root.Element("weapons")?.Remove();
        if (advanced) weapons[0].Add(new XElement("accessories", new XElement("accessory", new XElement("name", "Foreign attachment"))));
        root.Add(new XElement("weapons", weapons));
        // A hostile observation claiming an imported instance with the same source
        // and GUID is not evidence that the draft owns it. Never write this fixture.
        var observed = before with { Document = before.Document with { State = before.Document.State with
        { Payload = root.ToString(SaveOptions.DisableFormatting) } } };
        var proxy = DispatchProxy.Create<IWorkspaceStore, ReadProxy>();
        ((ReadProxy)(object)proxy).Inner = context.Store;
        ((ReadProxy)(object)proxy).Observation = observed;
        var guarded = new CharacterCreationLoadoutService(proxy, context.Resolver);
        Assert.IsNull(guarded.Prepare(context.WorkspaceId).Value);
        var current = manual.Prepare(context.WorkspaceId).Value!;
        var remove = new CharacterCreationLoadoutPreviewRequest(current.Inputs.Binding, current.Inputs.SnapshotDigest,
            CharacterCreationLoadoutSelections.Empty) { Correction = current.Correction };
        Assert.IsNull(guarded.Preview(remove).Value);
        AssertUnchanged(before, context.Store.Get(context.WorkspaceId).Value!);
    }

    [TestMethod]
    [DataRow("price")]
    [DataRow("damage")]
    [DataRow("disabled")]
    public void Changed_manual_source_after_final_review_cannot_commit_or_reprice_saved_rows(string change)
    {
        using var context = ReadyContext.Create(true);
        var source = new ChangingResolver(context.Resolver);
        var manual = new CharacterCreationLoadoutService(context.Store, source);
        var state = manual.Prepare(context.WorkspaceId).Value!;
        var weapon = Cheapest(state.Inputs, CharacterCreationLoadoutKinds.Weapon);
        _ = Purchase(manual, state, new([new(weapon.OptionId)], []), "drift-manual-purchase");
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var writes = new CommitProbe();
        var store = new FileWorkspaceStore(context.Directory, writes);
        var finalizer = ReadyContext.BuildFinalizer(store, context.Queries, source);
        var (_, command) = Review(finalizer, context.WorkspaceId);
        source.OptionId = weapon.OptionId;
        source.Change = change;
        Assert.IsNull(finalizer.Confirm(command).Value);
        var loaded = finalizer.Load(new(context.WorkspaceId));
        Assert.IsFalse(loaded.Value?.CanReview == true);
        Assert.AreEqual(0, writes.Replacements);
        AssertUnchanged(before, store.Get(context.WorkspaceId).Value!);
        source.Change = null;
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, finalizer.Confirm(command).Outcome,
            "Returning the exact source must make the original saved graph reviewable again.");
        Assert.AreEqual(1, writes.Replacements);
    }

    [TestMethod]
    [DataRow("price")]
    [DataRow("damage")]
    [DataRow("disabled")]
    public void Source_change_after_flush_never_finalizes_manual_purchases_and_exact_retry_commits_once(string change)
    {
        using var context = ReadyContext.Create(true);
        var source = new ChangingResolver(context.Resolver);
        var manual = new CharacterCreationLoadoutService(context.Store, source);
        var state = manual.Prepare(context.WorkspaceId).Value!;
        var weapon = Cheapest(state.Inputs, CharacterCreationLoadoutKinds.Weapon);
        _ = Purchase(manual, state, new([new(weapon.OptionId)], []), "post-flush-manual-purchase");
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var writes = new CommitProbe();
        var store = new FileWorkspaceStore(context.Directory, writes);
        var (_, command) = Review(ReadyContext.BuildFinalizer(store, context.Queries, source), context.WorkspaceId);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var owner = owners.Capture();
        var finalizer = new OwnerBoundCharacterCreationFinalizationService(store, owners, context.Queries, source);
        source.OptionId = weapon.OptionId;
        writes.AfterFlush = () => source.Change = change;

        Assert.IsNull(finalizer.Confirm(owner, command).Value);
        Assert.AreEqual(1, writes.Flushes, "The source must change inside the actual flushed-file commit window.");
        Assert.AreEqual(0, writes.Replacements);
        var cold = new FileWorkspaceStore(context.Directory, writes);
        var stillPending = cold.Get(context.WorkspaceId).Value!;
        AssertUnchanged(before, stillPending);
        Assert.IsNull(stillPending.Document.AuxiliaryState.CharacterCreationFinalizationReceipts);
        Assert.IsNull(stillPending.Document.AuxiliaryState.CharacterCreationFinalizationArchive);
        Assert.AreEqual(0, owners.ActiveLeases);

        source.Change = null;
        var confirmed = finalizer.Confirm(owner, command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, confirmed.Outcome, string.Join(",", confirmed.Blockers));
        Assert.AreEqual(1, writes.Replacements);
        var replay = new OwnerBoundCharacterCreationFinalizationService(cold, owners, context.Queries, new UnavailableResolver())
            .Confirm(owner, command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, replay.Outcome);
        Assert.AreEqual(confirmed.Value!.ReceiptDigest, replay.Value!.ReceiptDigest);
        Assert.AreEqual(1, writes.Replacements);
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    [TestMethod]
    public void Individually_receipted_purchases_cannot_finalize_an_overcommitted_combined_budget()
    {
        using var context = ReadyContext.Create(true);
        var gear = new CharacterCreationGearService(context.Store, context.Resolver);
        var gearState = gear.Load(new(context.WorkspaceId)).Value!;
        decimal total = gearState.Budget.TotalStartingNuyen;
        var option = gearState.Authority.Options.Where(row => row.IsSelectable && row.PackageCost > 0
                && row.PackageCost <= total).OrderByDescending(row => row.PackageCost).First();
        ConfirmGear(gear, context.WorkspaceId, [new(option.OptionId, 1)], "earlier-large-gear");
        var earlier = context.Store.Get(context.WorkspaceId).Value!;
        ConfirmGear(gear, context.WorkspaceId, [], "remove-earlier-gear");
        var manual = new CharacterCreationLoadoutService(context.Store, context.Resolver);
        var state = manual.Prepare(context.WorkspaceId).Value!;
        var weapon = state.Inputs.Authority.Options.First(row => row.Kind == CharacterCreationLoadoutKinds.Weapon
            && row.IsSelectable && row.UnitCost > 0 && row.UnitCost * 20 <= total
            && row.UnitCost * 20 + option.PackageCost > total);
        _ = Purchase(manual, state, new([new(weapon.OptionId, 20)], []), "later-manual-purchase");
        var saved = context.Store.Get(context.WorkspaceId).Value!;
        // Both histories are real purchases from this workspace. Reintroduce
        // the older Gear history only in a hostile read observation; it must
        // not be accepted merely because each individual ledger validates.
        var overcommitted = saved with { Document = saved.Document with { State = saved.Document.State with
        {
            AuxiliaryState = saved.Document.AuxiliaryState with
            {
                CharacterCreationGearDraft = earlier.Document.AuxiliaryState.CharacterCreationGearDraft,
                CharacterCreationGearReceipts = earlier.Document.AuxiliaryState.CharacterCreationGearReceipts
            }
        } } };
        var source = context.Resolver.TryCreateContext(saved.Document.Content)!;
        Assert.IsTrue(source.TryResolveCreationCarryoverPolicy(out var policy));
        Assert.IsFalse(CharacterCreationFinalizationProjector.TryProject(overcommitted,
            out _, out _, out _, out _, out _, out _, out var blockers, policy));
        CollectionAssert.Contains(blockers, CharacterCreationResourcesBlockers.InsufficientNuyen);
        var observedStore = DispatchProxy.Create<IWorkspaceStore, ReadProxy>();
        ((ReadProxy)(object)observedStore).Inner = context.Store;
        ((ReadProxy)(object)observedStore).Observation = overcommitted;
        var finalizer = ReadyContext.BuildFinalizer(observedStore, context.Queries, context.Resolver);
        var loaded = finalizer.Load(new(context.WorkspaceId));
        Assert.IsFalse(loaded.Value?.CanReview == true);
        CollectionAssert.Contains(loaded.Blockers.ToArray(), CharacterCreationResourcesBlockers.InsufficientNuyen);
        AssertUnchanged(saved, context.Store.Get(context.WorkspaceId).Value!);
    }

    [TestMethod]
    [DataRow("receipt")]
    [DataRow("funding")]
    [DataRow("identity")]
    [DataRow("xml")]
    public void Ordinary_projection_rejects_unreceipted_unfunded_or_imported_manual_graphs(string change)
    {
        using var context = ReadyContext.Create(true);
        var manual = new CharacterCreationLoadoutService(context.Store, context.Resolver);
        var state = manual.Prepare(context.WorkspaceId).Value!;
        var weapon = Cheapest(state.Inputs, CharacterCreationLoadoutKinds.Weapon);
        _ = Purchase(manual, state, new([new(weapon.OptionId)], []), "normal-rejected-manual");
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var auxiliary = before.Document.AuxiliaryState;
        if (change == "receipt") auxiliary = auxiliary with { CharacterCreationLoadoutReceipts = [] };
        if (change == "funding") auxiliary = auxiliary with { CharacterCreationResourcesReceipts = [] };
        if (change == "identity")
        {
            var draft = auxiliary.CharacterCreationLoadoutDraft! with
            { Instances = [new(weapon.OptionId, [Guid.NewGuid()])] };
            draft = draft with { DraftDigest = CharacterCreationLoadoutDraftRules.DraftDigest(draft) };
            var receipt = auxiliary.CharacterCreationLoadoutReceipts!.Single() with { Draft = draft };
            receipt = receipt with { ReceiptDigest = CharacterCreationLoadoutDraftRules.ReceiptDigest(receipt) };
            auxiliary = auxiliary with { CharacterCreationLoadoutDraft = draft, CharacterCreationLoadoutReceipts = [receipt] };
        }
        string xml = before.Document.Content;
        if (change == "xml")
        {
            var root = XElement.Parse(xml);
            root.Element("weapons")?.Remove();
            root.Add(new XElement("weapons", new XElement("weapon", new XElement("name", "Unpriced import"))));
            xml = root.ToString(SaveOptions.DisableFormatting);
            auxiliary = auxiliary with { CharacterCreationLoadoutDraft = null, CharacterCreationLoadoutReceipts = null };
        }
        var invalid = before with { Document = before.Document with { State = before.Document.State with
        { Payload = xml, AuxiliaryState = auxiliary } } };
        Assert.IsTrue(context.Resolver.TryCreateContext(before.Document.Content)!.TryResolveCreationCarryoverPolicy(out var policy));
        Assert.IsFalse(CharacterCreationFinalizationProjector.TryProject(invalid,
            out _, out _, out _, out _, out _, out _, out _, policy));
        AssertUnchanged(before, context.Store.Get(context.WorkspaceId).Value!);
    }

    private static CharacterCreationLoadoutCatalogOption Cheapest(CharacterCreationLoadoutCompletionInputs inputs, string kind)
        => inputs.Authority.Options.Where(row => row.Kind == kind && row.IsSelectable && row.UnitCost > 0m)
            .OrderBy(row => row.UnitCost).First();

    private static (CharacterCreationLoadoutConfirmRequest Command, CharacterCreationLoadoutReceipt Receipt) Purchase(
        CharacterCreationLoadoutService service, CharacterCreationLoadoutState state,
        CharacterCreationLoadoutSelections selections, string key)
    {
        var preview = service.Preview(new(state.Inputs.Binding, state.Inputs.SnapshotDigest, selections));
        Assert.IsNotNull(preview.Value, string.Join(",", preview.Blockers));
        var command = new CharacterCreationLoadoutConfirmRequest(preview.Value.Request, preview.Value.PreviewDigest, key, true);
        var result = service.Confirm(command);
        Assert.IsNotNull(result.Value, string.Join(",", result.Blockers));
        return (command, result.Value);
    }

    private static (CharacterCreationFinalizationReview Review, CharacterCreationFinalizationConfirmRequest Command) Review(
        ICharacterCreationFinalizationService service, CharacterWorkspaceId id)
    {
        var loaded = service.Load(new(id));
        Assert.IsNotNull(loaded.Value, string.Join(",", loaded.Blockers));
        Assert.IsTrue(loaded.Value.CanReview, string.Join(",", loaded.Blockers));
        var source = loaded.Value.StartingCashSource!;
        var choice = new CharacterCreationStartingCashChoice(source.AuthorityDigest, source.Dice * 3);
        var result = service.Review(new(loaded.Value.Binding) { StartingCash = choice });
        Assert.IsNotNull(result.Value, string.Join(",", result.Blockers));
        Assert.IsTrue(result.Value.CanConfirm, string.Join(",", result.Blockers));
        return (result.Value, new(loaded.Value.Binding, result.Value.PreviewDigest, result.Value.Plan!.PlanDigest,
            "normal-manual-finalization", true) { StartingCash = choice });
    }

    private static decimal BuyLifestyle(ReadyContext context)
    {
        var service = new CharacterCreationLifestylesService(context.Store, context.Resolver);
        var state = service.Load(new(context.WorkspaceId)).Value!;
        var low = state.Authority.LifestyleOptions.Single(row => row.Name == "Low");
        int months = (int)(state.Budget.Total / low.BaseCost);
        Assert.IsTrue(months > 0);
        var id = Guid.NewGuid();
        var configuration = new CharacterCreationLifestyleConfiguration(id, low.OptionId, "Manual runner home",
            CharacterCreationLifestyleStyleIds.Standard, low.DefaultIncrementId, months, 100m, 0,
            false, false, 0, 0, 0, 0, "Seattle", "", "", []);
        var mutation = new CharacterCreationLifestyleMutation(CharacterCreationLifestyleMutationKinds.Create, id, configuration);
        var preview = service.Preview(new(state.Binding, mutation)).Value!;
        Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));
        var result = service.Confirm(new(state.Binding, mutation, preview.PreviewDigest, "normal-manual-home", true));
        Assert.IsTrue(result.Success, string.Join(",", result.Blockers));
        return low.BaseCost * months;
    }

    private static void ConfirmGear(CharacterCreationGearService service, CharacterWorkspaceId id,
        CharacterCreationGearSelection[] selections, string key)
    {
        var state = service.Load(new(id)).Value!;
        var preview = service.Preview(new(state.Binding, selections)).Value!;
        Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));
        var result = service.Confirm(new(state.Binding, selections, preview.PreviewDigest, key, true));
        Assert.AreEqual(CharacterCreationGearOutcomes.Applied, result.Outcome, string.Join(",", result.Blockers));
    }

    private static void AssertSavedGraph(XElement root, CharacterCreationLoadoutDraft draft)
    {
        var nodes = root.Element("weapons")!.Elements("weapon").Concat(root.Element("armors")!.Elements("armor")).ToArray();
        Assert.AreEqual(draft.Instances.Sum(row => row.InstanceIds.Count), nodes.Length);
        foreach (var line in draft.Lines)
        {
            var source = XElement.Parse(line.SourceNodeXml);
            foreach (Guid id in draft.Instances.Single(row => row.OptionId == line.OptionId).InstanceIds)
            {
                var node = nodes.Single(row => row.Element("guid")!.Value == id.ToString("D"));
                Assert.AreEqual(line.Kind, node.Name.LocalName);
                Assert.AreEqual(line.SourceId.ToString("D"), node.Element("sourceid")!.Value);
                Assert.AreEqual("True", node.Element("equipped")!.Value);
                foreach (string field in new[] { "name", "category", "source", "page", "cost", "avail" })
                    Assert.AreEqual(source.Element(field)?.Value ?? "", node.Element(field)!.Value, field);
                string stat = line.Kind == CharacterCreationLoadoutKinds.Weapon ? "damage" : "armor";
                Assert.AreEqual(source.Element(stat)!.Value, node.Element(stat)!.Value);
                Assert.AreEqual(line.UnitCost, decimal.Parse(node.Element("cost")!.Value, CultureInfo.InvariantCulture));
                if (line.OptionId == KnifeOptionId)
                {
                    foreach (string field in new[] { "type", "accuracy", "reach", "ap", "conceal", "mode", "rc", "ammo", "spec" })
                        Assert.AreEqual(source.Element(field)!.Value, node.Element(field)!.Value, field);
                    Assert.AreEqual("melee", node.Element("weapontype")!.Value);
                    Assert.AreEqual(string.Empty, node.Element("useskill")!.Value);
                    Assert.AreEqual(string.Empty, node.Element("useskillspec")!.Value);
                    Assert.IsNull(node.Element("clips"));
                    Assert.IsNull(node.Element("ammoremaining"));
                    Assert.IsNull(node.Element("accessories"));
                    Assert.IsNull(node.Element("gears"));
                }
            }
        }
    }

    private static void AssertRestoredArchive(ReadyContext context, FileWorkspaceStore source,
        WorkspaceStoredDocument career, CharacterCreationFinalizationConfirmRequest finalization,
        CharacterCreationLoadoutConfirmRequest purchase)
    {
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var exported = new WorkspaceContinuationExportService(source, owners).Export(owners.Capture(), career.Id);
        Assert.IsTrue(exported.Success, exported.Error);
        string directory = Directory.CreateTempSubdirectory("chummer-manual-finalization-restore-").FullName;
        try
        {
            var store = new FileWorkspaceStore(directory);
            var restore = new WorkspaceContinuationRestoreService(store, owners, context.Resolver, context.Queries,
                LifeModulesCatalog(), 16 * 1024 * 1024);
            using var review = restore.Review(owners.Capture(), WorkspaceContinuationCodec.Encode(exported.Value!, 16 * 1024 * 1024));
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, restore.Confirm(review, true).Outcome);
            var cold = new FileWorkspaceStore(directory);
            var restored = cold.Get(career.Id).Value!;
            Assert.AreEqual(career.Document.Content, restored.Document.Content);
            Assert.AreEqual(career.Document.AuxiliaryStateDigest, restored.Document.AuxiliaryStateDigest);
            Assert.IsNotNull(restored.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.State.CharacterCreationLoadoutDraft);
            Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidArchive(career.Id,
                restored.ContentRevision, restored.Document.AuxiliaryState.CharacterCreationFinalizationArchive,
                restored.Document.AuxiliaryState.CharacterCreationFinalizationReceipts));
            // Imported receipts retain provenance but are not local idempotency authority.
            var finalizer = ReadyContext.BuildFinalizer(cold, context.Queries, new UnavailableResolver());
            Assert.AreEqual(CharacterCreationFinalizationOutcomes.Conflict, finalizer.Confirm(finalization).Outcome);
            Assert.IsNull(new CharacterCreationLoadoutService(cold, new UnavailableResolver()).Confirm(purchase).Value);
            AssertUnchanged(restored, cold.Get(career.Id).Value!);
        }
        finally { Directory.Delete(directory, true); }
    }

    private static XmlLifeModulesCatalogService LifeModulesCatalog()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string path = Path.Combine(directory.FullName, "Chummer", "data", "lifemodules.xml");
            if (File.Exists(path)) return new(path);
        }
        throw new DirectoryNotFoundException("Canonical Life Modules data is missing.");
    }

    private static void AssertUnchanged(WorkspaceStoredDocument before, WorkspaceStoredDocument after)
    {
        Assert.AreEqual(before.ContentRevision, after.ContentRevision);
        Assert.AreEqual(before.SavedRevision, after.SavedRevision);
        Assert.AreEqual(before.Document.Content, after.Document.Content);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, after.Document.AuxiliaryStateDigest);
    }

    private static Dictionary<string, byte[]> SnapshotCheckpoint(string directory)
        => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).ToDictionary(
            path => Path.GetRelativePath(directory, path), File.ReadAllBytes, StringComparer.Ordinal);

    private static void AssertCheckpointUnchanged(string directory, Dictionary<string, byte[]> before)
    {
        var after = SnapshotCheckpoint(directory);
        CollectionAssert.AreEquivalent(before.Keys.ToArray(), after.Keys.ToArray());
        foreach (var entry in before)
            CollectionAssert.AreEqual(entry.Value, after[entry.Key], entry.Key);
    }

    private sealed class CommitProbe : IFileWorkspaceStoreFaultInjector
    {
        public int Replacements { get; private set; }
        public int Flushes { get; private set; }
        public Action? AfterFlush { get; set; }
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string temporaryPath)
        {
            if (stage == FileWorkspaceStoreFaultStage.AfterTargetReplaced) Replacements++;
            if (stage != FileWorkspaceStoreFaultStage.AfterTempFileFlushed) return;
            Flushes++;
            var action = AfterFlush; AfterFlush = null; action?.Invoke();
        }
    }

    private sealed class UnavailableResolver : ICharacterSourceDataResolver
    {
        public ICharacterSourceDataContext? TryCreateContext(string characterXml)
            => throw new AssertFailedException("Receipt replay must not read live source authority.");
    }

    private sealed class ChangingResolver(ICharacterSourceDataResolver inner) : ICharacterSourceDataResolver
    {
        public string? Change { get; set; }
        public string? OptionId { get; set; }
        public ICharacterSourceDataContext? TryCreateContext(string xml)
        {
            var context = inner.TryCreateContext(xml);
            if (context is null) return null;
            var proxy = DispatchProxy.Create<ICharacterSourceDataContext, SourceProxy>();
            ((SourceProxy)(object)proxy).Inner = context;
            ((SourceProxy)(object)proxy).Transform = authority =>
            {
                if (Change is null) return authority;
                var options = authority.Options.Select(option =>
                {
                    if (option.OptionId != OptionId) return option;
                    if (Change == "disabled")
                        option = option with { IsSelectable = false, Blockers = [CharacterCreationLoadoutBlockers.SourceDisabled] };
                    else
                    {
                        var node = XElement.Parse(option.SourceNodeXml);
                        node.SetElementValue(Change == "price" ? "cost" : "damage", Change == "price"
                            ? (option.UnitCost + 1).ToString(CultureInfo.InvariantCulture) : "99P");
                        string xml = node.ToString(SaveOptions.DisableFormatting);
                        option = option with { UnitCost = Change == "price" ? option.UnitCost + 1 : option.UnitCost,
                            SourceNodeXml = xml, SourceNodeDigest = CharacterCreationLoadoutRules.ComputeSourceNodeDigest(xml) };
                    }
                    return option with { OptionDigest = CharacterCreationLoadoutRules.ComputeOptionDigest(option) };
                }).ToArray();
                var changed = authority with { Options = options, SourceDigest = CharacterCreationLoadoutRules.Compute(options) };
                return changed with { AuthorityDigest = CharacterCreationLoadoutRules.ComputeAuthorityDigest(changed) };
            };
            return proxy;
        }
    }

    public class SourceProxy : DispatchProxy
    {
        public ICharacterSourceDataContext Inner { get; set; } = null!;
        public Func<CharacterCreationLoadoutAuthority, CharacterCreationLoadoutAuthority> Transform { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            object? result = targetMethod!.Invoke(Inner, args);
            if (targetMethod.Name == nameof(ICharacterSourceDataContext.TryResolveCreationLoadoutAuthority)
                && result is true && args is { Length: 1 } && args[0] is CharacterCreationLoadoutAuthority authority)
                args[0] = Transform(authority);
            return result;
        }
    }

    public class ReadProxy : DispatchProxy
    {
        public IWorkspaceStore Inner { get; set; } = null!;
        public WorkspaceStoredDocument Observation { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            object? result = targetMethod!.Invoke(Inner, args);
            return targetMethod.Name == nameof(IWorkspaceStore.Get) && result is WorkspaceStoreReadResult read
                ? read with { Value = Observation } : result;
        }
    }
}
