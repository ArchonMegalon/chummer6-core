using Chummer.Application.Characters;
using Chummer.Application.LifeModules;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.LifeModules;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Xml.Linq;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationFinalizationServiceTests
{
    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority, false, 0)]
    [DataRow(CharacterCreationBuildMethods.Priority, true, 0)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, true, 1)]
    public void Qualities_after_attribute_edit_keeps_receipted_choices_with_explicit_current_confirmation(
        string method, bool nonEmpty, int karmaLevels)
    {
        using var context = ReadyContext.Create(true, includeNonEmptyPurchases: nonEmpty,
            qualityName: nonEmpty ? "Ambidextrous" : null, buildMethod: method);
        var attributes = new CharacterCreationAttributesService(context.Store, context.Resolver);
        var qualities = new CharacterCreationQualitiesService(context.Store, context.Resolver,
            new CharacterCreationPrerequisiteService(context.Store, context.Queries, context.Resolver), attributes);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var old = before.Document.AuxiliaryState.CharacterCreationQualitiesDraft!;
        Assert.IsNull(qualities.LoadReReview(new(context.WorkspaceId)).Value,
            "A current draft does not need exceptional re-review.");
        CharacterCreationAttributeAllocation[] allocations = [new("BOD", 1, karmaLevels)];
        var attributePreview = attributes.Preview(new(attributes.Load(new(context.WorkspaceId)).Value!.Binding, allocations)).Value!;
        Assert.IsTrue(attributePreview.CanConfirm, string.Join(",", attributePreview.Blockers));
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success,
            attributes.Confirm(new(attributePreview.Binding, allocations, attributePreview.PreviewDigest, true)).Outcome);
        var edited = context.Store.Get(context.WorkspaceId).Value!;
        var ordinary = qualities.Load(new(context.WorkspaceId)).Value!;
        CollectionAssert.AreEqual(new[] { CharacterCreationQualitiesBlockers.DraftInvalid }, ordinary.Blockers.ToArray());
        Assert.IsFalse(ordinary.CanEdit, "Normal editing must not silently rebind a historical draft.");
        var review = qualities.LoadReReview(new(context.WorkspaceId));
        Assert.IsNotNull(review.Value, string.Join(",", review.Blockers));
        Assert.AreEqual(old.DraftDigest, review.Value.Current.PendingDraft!.DraftDigest);
        var current = review.Value.Current;
        var command = new CharacterCreationQualitiesReReviewConfirmRequest(current.Binding,
            review.Value.HistoricalReceiptDigest, old.SelectedOptionIds.ToArray(), current.Preview.PreviewDigest,
            "quality-after-attributes", Guid.NewGuid(), true);
        Assert.IsNull(qualities.Confirm(new(current.Binding, old.SelectedOptionIds, current.Preview.PreviewDigest,
            "ordinary-cannot-rebind", Guid.NewGuid(), true)).Value);
        Assert.IsNull(qualities.ConfirmReReview(command with { ExplicitlyReviewedChanges = false }).Value);
        Assert.IsNull(qualities.ConfirmReReview(command with { HistoricalReceiptDigest = new string('f', 64) }).Value);
        Assert.IsNull(qualities.ConfirmReReview(command with { PreviewDigest = new string('f', 64) }).Value);
        Assert.IsNull(qualities.ConfirmReReview(command with { SelectedOptionIds = ["not-the-recorded-selection"] }).Value);
        Assert.AreEqual(edited.Document.AuxiliaryStateDigest, context.Store.Get(context.WorkspaceId).Value!.Document.AuxiliaryStateDigest,
            "Load or a rejected confirmation rewrote saved decisions.");
        var result = qualities.ConfirmReReview(command);
        Assert.IsNotNull(result.Value, string.Join(",", result.Blockers));
        var saved = context.Store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(edited.ContentRevision + 1, saved.ContentRevision);
        Assert.AreEqual(saved.ContentRevision, saved.SavedRevision);
        Assert.AreEqual(before.Document.Content, saved.Document.Content);
        var rebound = saved.Document.AuxiliaryState.CharacterCreationQualitiesDraft!;
        Assert.AreEqual(old.DraftRevision + 1, rebound.DraftRevision);
        Assert.AreEqual(edited.Document.AuxiliaryState.CharacterCreationAttributesDraft!.DraftRevision, rebound.AttributesDraftRevision);
        Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(old.Selections), System.Text.Json.JsonSerializer.Serialize(rebound.Selections));
        Assert.AreEqual(old.PositiveKarmaUsed, rebound.PositiveKarmaUsed);
        Assert.AreEqual(old.NegativeKarmaUsed, rebound.NegativeKarmaUsed);
        Assert.AreEqual(current.Preview.KarmaRemaining, rebound.KarmaRemaining);
        var expectedAuxiliary = edited.Document.AuxiliaryState with
        {
            CharacterCreationQualitiesDraft = rebound,
            CharacterCreationQualitiesReceipts = [.. edited.Document.AuxiliaryState.CharacterCreationQualitiesReceipts!, result.Value]
        };
        Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(expectedAuxiliary),
            System.Text.Json.JsonSerializer.Serialize(saved.Document.AuxiliaryState), "An unrelated draft changed.");
        using var cold = context.Restart();
        var coldService = new CharacterCreationQualitiesService(cold.Store, cold.Resolver,
            new CharacterCreationPrerequisiteService(cold.Store, cold.Queries, cold.Resolver),
            new CharacterCreationAttributesService(cold.Store, cold.Resolver));
        Assert.IsTrue(coldService.Load(new(cold.WorkspaceId)).Value!.CanEdit);
        Assert.AreEqual(result.Value.ReceiptDigest, coldService.ConfirmReReview(command).Value?.ReceiptDigest);
        Assert.AreEqual(saved.ContentRevision, cold.Store.Get(cold.WorkspaceId).Value!.ContentRevision);
        if (nonEmpty)
        {
            var remove = coldService.Preview(new(coldService.Load(new(cold.WorkspaceId)).Value!.Binding, [])).Value!;
            Assert.IsNotNull(coldService.Confirm(new(remove.Binding, [], remove.PreviewDigest,
                "later-explicit-quality-edit", Guid.NewGuid(), true)).Value);
            var later = cold.Store.Get(cold.WorkspaceId).Value!;
            Assert.AreEqual(result.Value.ReceiptDigest, coldService.ConfirmReReview(command).Value?.ReceiptDigest,
                "Retry reconstructed its command from a later draft instead of the accepted choices.");
            Assert.AreEqual(later.Document.AuxiliaryStateDigest, cold.Store.Get(cold.WorkspaceId).Value!.Document.AuxiliaryStateDigest);
        }
    }

    [TestMethod]
    public void Qualities_after_attribute_edit_rejects_stale_review_and_new_budget_overrun()
    {
        using var context = ReadyContext.Create(true, includeNonEmptyPurchases: true, qualityName: "Ambidextrous");
        var attributes = new CharacterCreationAttributesService(context.Store, context.Resolver);
        var qualities = new CharacterCreationQualitiesService(context.Store, context.Resolver,
            new CharacterCreationPrerequisiteService(context.Store, context.Queries, context.Resolver), attributes);
        void Change(int points, int karma)
        {
            CharacterCreationAttributeAllocation[] allocations = [new("BOD", points, karma)];
            var preview = attributes.Preview(new(attributes.Load(new(context.WorkspaceId)).Value!.Binding, allocations)).Value!;
            Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success,
                attributes.Confirm(new(preview.Binding, allocations, preview.PreviewDigest, true)).Outcome);
        }
        Change(1, 0);
        var first = qualities.LoadReReview(new(context.WorkspaceId)).Value!;
        Assert.IsNotNull(first);
        var command = new CharacterCreationQualitiesReReviewConfirmRequest(first.Current.Binding,
            first.HistoricalReceiptDigest, first.Current.PendingDraft!.SelectedOptionIds,
            first.Current.Preview.PreviewDigest, "quality-stale-review", Guid.NewGuid(), true);
        Change(2, 0);
        var beforeDenied = context.Store.Get(context.WorkspaceId).Value!;
        Assert.IsNull(qualities.ConfirmReReview(command).Value);
        Assert.AreEqual(beforeDenied.Document.AuxiliaryStateDigest, context.Store.Get(context.WorkspaceId).Value!.Document.AuxiliaryStateDigest);
        Assert.IsNotNull(qualities.LoadReReview(new(context.WorkspaceId)).Value, "A fresh review must remain possible.");
        Change(0, 2); // 25 Karma of attributes cannot coexist with the saved five-Karma quality.
        var blocked = qualities.Load(new(context.WorkspaceId));
        CollectionAssert.Contains(blocked.Blockers.ToArray(), CharacterCreationQualitiesBlockers.KarmaExceeded);
        Assert.IsNull(qualities.LoadReReview(new(context.WorkspaceId)).Value);
    }

    [TestMethod]
    public void Qualities_after_attribute_edit_reconciles_a_lost_acknowledgement_without_a_second_write()
    {
        using var context = ReadyContext.Create(true, includeNonEmptyPurchases: true, qualityName: "Ambidextrous");
        var attributes = new CharacterCreationAttributesService(context.Store, context.Resolver);
        CharacterCreationAttributeAllocation[] allocations = [new("BOD", 1, 0)];
        var preview = attributes.Preview(new(attributes.Load(new(context.WorkspaceId)).Value!.Binding, allocations)).Value!;
        Assert.IsNotNull(attributes.Confirm(new(preview.Binding, allocations, preview.PreviewDigest, true)).Value);
        var store = new CommitThenReportUnavailableStore(context.Store);
        var service = new CharacterCreationQualitiesService(store, context.Resolver,
            new CharacterCreationPrerequisiteService(store, context.Queries, context.Resolver),
            new CharacterCreationAttributesService(store, context.Resolver));
        var review = service.LoadReReview(new(context.WorkspaceId)).Value!;
        Assert.IsNotNull(review);
        var request = new CharacterCreationQualitiesReReviewConfirmRequest(review.Current.Binding,
            review.HistoricalReceiptDigest, review.Current.PendingDraft!.SelectedOptionIds,
            review.Current.Preview.PreviewDigest, "quality-lost-acknowledgement", Guid.NewGuid(), true);
        Assert.AreNotEqual(CharacterCreationFoundationOutcomes.Success, service.ConfirmReReview(request).Outcome);
        Assert.AreEqual(1, store.AtomicCommitCount);
        var saved = context.Store.Get(context.WorkspaceId).Value!;
        var retry = service.ConfirmReReview(request);
        Assert.IsNotNull(retry.Value);
        Assert.AreEqual(saved.Document.AuxiliaryState.CharacterCreationQualitiesReceipts![^1].ReceiptDigest,
            retry.Value.ReceiptDigest);
        Assert.AreEqual(1, store.AtomicCommitCount);
        Assert.AreEqual(saved.Document.AuxiliaryStateDigest, context.Store.Get(context.WorkspaceId).Value!.Document.AuxiliaryStateDigest);
        Assert.IsNull(service.LoadReReview(new(context.WorkspaceId)).Value, "A committed repair must not be offered again.");
    }

    [TestMethod]
    [DataRow("receipt")]
    [DataRow("selection")]
    [DataRow("source")]
    public void Qualities_after_attribute_edit_does_not_repair_unreceipted_or_changed_history(string change)
    {
        using var context = ReadyContext.Create(true, includeNonEmptyPurchases: true, qualityName: "Ambidextrous");
        var attributes = new CharacterCreationAttributesService(context.Store, context.Resolver);
        CharacterCreationAttributeAllocation[] allocations = [new("BOD", 1, 0)];
        var preview = attributes.Preview(new(attributes.Load(new(context.WorkspaceId)).Value!.Binding, allocations)).Value!;
        Assert.IsNotNull(attributes.Confirm(new(preview.Binding, allocations, preview.PreviewDigest, true)).Value);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var aux = before.Document.AuxiliaryState;
        var draft = aux.CharacterCreationQualitiesDraft!;
        if (change == "selection") draft = draft with { SelectedOptionIds = [], Selections = [], PositiveKarmaUsed = 0 };
        if (change == "source") draft = draft with { AuthorityDigest = new string('f', 64) };
        draft = draft with { DraftDigest = CharacterCreationQualitiesRules.ComputeDraftDigest(draft) };
        var damaged = aux with { CharacterCreationQualitiesDraft = draft,
            CharacterCreationQualitiesReceipts = change == "receipt" ? [] : aux.CharacterCreationQualitiesReceipts };
        var changed = before.Document with { State = before.Document.State with { AuxiliaryState = damaged } };
        Assert.IsFalse(((IWorkspaceAuxiliaryStateAtomicCommitCapability)context.Store)
            .ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(context.WorkspaceId, before.ContentRevision,
                before.Document.AuxiliaryStateDigest, changed).Success, "The store must reject malformed history.");
        // Also exercise the service independently of the production store's
        // admission guard, without writing invalid history to disk.
        var observed = new CommitThenReportUnavailableStore(context.Store)
            { ReadTransform = value => value with { Document = changed } };
        var service = new CharacterCreationQualitiesService(observed, context.Resolver,
            new CharacterCreationPrerequisiteService(observed, context.Queries, context.Resolver),
            new CharacterCreationAttributesService(observed, context.Resolver));
        Assert.IsNull(service.LoadReReview(new(context.WorkspaceId)).Value);
        Assert.AreEqual(0, observed.AtomicCommitCount);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest,
            context.Store.Get(context.WorkspaceId).Value!.Document.AuxiliaryStateDigest);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority, "Human", 2000)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, "Human", 2000)]
    public void Pending_lifestyles_use_saved_resources_and_persist_without_mutating_character_xml(
        string method, string metatype, int cost)
    {
        using var context = ReadyContext.Create(true, buildMethod: method, metatypeName: metatype);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var service = new CharacterCreationLifestylesService(context.Store, context.Resolver);
        var loaded = service.Load(new(context.WorkspaceId));
        Assert.IsTrue(loaded.Success, string.Join(",", loaded.Blockers));
        var state = loaded.Value!;
        Assert.IsTrue(state.CanEdit, string.Join(",", state.Blockers));
        Assert.IsTrue(state.Budget.IsExact);
        decimal available = before.Document.AuxiliaryState.CharacterCreationGearDraft!.Budget.RemainingNuyen;
        Assert.IsTrue(available >= cost);
        Assert.AreEqual(available, state.Budget.Total);
        var low = state.Authority.LifestyleOptions.Single(option => option.Name == "Low");
        Guid id = Guid.Parse("ef1f8c48-c015-4ea9-b71f-63c6ae8ddb04");
        var configuration = new CharacterCreationLifestyleConfiguration(id, low.OptionId, "Saved apartment",
            CharacterCreationLifestyleStyleIds.Standard, low.DefaultIncrementId, 1, 100m, 0,
            false, false, 0, 0, 0, 0, "Seattle", "", "", []);
        var mutation = new CharacterCreationLifestyleMutation(CharacterCreationLifestyleMutationKinds.Create, id, configuration);
        var preview = service.Preview(new(state.Binding, mutation));
        Assert.IsTrue(preview.Value?.CanConfirm == true, string.Join(",", preview.Value?.Blockers ?? preview.Blockers));
        Assert.AreEqual((decimal)cost, preview.Value!.BudgetAfter.Used);
        var request = new CharacterCreationLifestyleConfirmRequest(state.Binding, mutation,
            preview.Value.PreviewDigest, "pending-lifestyle-low", true);
        var committed = service.Confirm(request);
        Assert.IsTrue(committed.Success, string.Join(",", committed.Blockers));
        var saved = context.Store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(before.Document.Content, saved.Document.Content);
        Assert.AreEqual(before.ContentRevision + 1, saved.ContentRevision);
        Assert.HasCount(1, saved.Document.AuxiliaryState.CharacterCreationLifestylesDraft!.Lifestyles);
        Assert.HasCount(1, saved.Document.AuxiliaryState.CharacterCreationLifestyleReceipts!);
        Assert.AreEqual(before.Document.AuxiliaryState.CharacterCreationGearDraft.DraftDigest,
            saved.Document.AuxiliaryState.CharacterCreationGearDraft!.DraftDigest);
        var entry = saved.Document.AuxiliaryState.CharacterCreationLifestyleReceipts!.Single();
        Assert.IsTrue(CharacterCreationLifestyleReceiptLedgerIntegrity.HasValidContentTransition(
            entry, before.Document, saved.Document));
        var wrongBalance = entry.Receipt with { LifestyleBudgetRemaining = entry.Receipt.LifestyleBudgetRemaining + 1m };
        wrongBalance = wrongBalance with { ReceiptDigest = CharacterCreationLifestylesRules.ComputeReceiptDigest(wrongBalance) };
        Assert.IsFalse(CharacterCreationLifestyleReceiptLedgerIntegrity.HasValidContentTransition(
            entry with { Receipt = wrongBalance }, before.Document, saved.Document));
        var wrongParent = saved.Document.AuxiliaryState.CharacterCreationLifestylesDraft! with
            { SkillsDraftDigest = CharacterCreationFinalizationDigest.Compute("unrelated skills") };
        wrongParent = wrongParent with { DraftDigest = CharacterCreationLifestylesDraftRules.Digest(wrongParent) };
        var wrongPlan = entry.Receipt.WritePlan with { PendingDraft = wrongParent };
        wrongPlan = wrongPlan with { PlanDigest = CharacterCreationLifestylesRules.ComputePlanDigest(wrongPlan) };
        var wrongReceipt = entry.Receipt with { WritePlan = wrongPlan };
        wrongReceipt = wrongReceipt with { ReceiptDigest = CharacterCreationLifestylesRules.ComputeReceiptDigest(wrongReceipt) };
        var wrongEntry = entry with { Receipt = wrongReceipt };
        var forged = saved.Document with { State = saved.Document.State with
        {
            AuxiliaryState = saved.Document.AuxiliaryState with
            {
                CharacterCreationLifestylesDraft = wrongParent,
                CharacterCreationLifestyleReceipts = [wrongEntry]
            }
        } };
        Assert.IsFalse(CharacterCreationLifestyleReceiptLedgerIntegrity.HasValidContentTransition(
            wrongEntry, before.Document, forged), "Rehashed local claims cannot substitute a parent draft.");
        Assert.IsFalse(context.Store.ReplaceWorkspaceDocument(saved.Id, saved.ContentRevision, forged).Success);
        Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(saved),
            System.Text.Json.JsonSerializer.Serialize(context.Store.Get(saved.Id).Value));
        using var cold = context.Restart();
        var coldService = new CharacterCreationLifestylesService(cold.Store, cold.Resolver);
        var reopened = coldService.Load(new(context.WorkspaceId));
        Assert.IsTrue(reopened.Value?.CanEdit == true, string.Join(",", reopened.Value?.Blockers ?? reopened.Blockers));
        Assert.AreEqual(available - cost, reopened.Value!.Budget.Remaining);
        Assert.AreEqual("Saved apartment", reopened.Value.Lifestyles.Single().Configuration.Name);
        Assert.AreEqual(CharacterCreationLifestyleOutcomes.Replayed, coldService.Confirm(request).Outcome);
        Assert.AreEqual(saved.ContentRevision, cold.Store.Get(context.WorkspaceId).Value!.ContentRevision);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Pending_lifestyles_finalize_paid_months_and_starting_cash_once(string method)
    {
        using var context = ReadyContext.Create(true, buildMethod: method);
        var service = new CharacterCreationLifestylesService(context.Store, context.Resolver);
        var state = service.Load(new(context.WorkspaceId)).Value!;
        var low = state.Authority.LifestyleOptions.Single(option => option.Name == "Low");
        // Leave less than the carryover cap, so deducting after clamping cannot pass.
        int months = (int)(state.Budget.Total / low.BaseCost) - 1;
        Assert.IsTrue(months > 0);
        Guid id = Guid.Parse("90c9cd36-01fb-42a0-9ec0-95a1a01a501a");
        var configuration = new CharacterCreationLifestyleConfiguration(id, low.OptionId, "Home",
            CharacterCreationLifestyleStyleIds.Standard, low.DefaultIncrementId, months, 100m, 0,
            false, false, 0, 0, 0, 0, "Seattle", "Redmond", "", []);
        var mutation = new CharacterCreationLifestyleMutation(CharacterCreationLifestyleMutationKinds.Create, id, configuration);
        var preview = service.Preview(new(state.Binding, mutation)).Value!;
        Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));
        var purchase = new CharacterCreationLifestyleConfirmRequest(state.Binding, mutation,
            preview.PreviewDigest, "pending-lifestyle-career-purchase", true);
        Assert.IsTrue(service.Confirm(purchase).Success);
        using var cold = context.Restart();
        var ready = cold.Finalizer.Load(new(context.WorkspaceId)).Value!;
        Assert.IsTrue(ready.CanReview, string.Join(",", ready.Blockers));
        Assert.AreEqual("Low", ready.StartingCashSource!.Name);
        var cash = new CharacterCreationStartingCashChoice(ready.StartingCashSource.AuthorityDigest,
            ready.StartingCashSource.Dice * 3);
        var review = cold.Finalizer.Review(new(ready.Binding) { StartingCash = cash }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        Assert.AreEqual(preview.BudgetAfter.Remaining + cash.DiceTotal * ready.StartingCashSource.Multiplier,
            review.Plan!.NuyenRemaining);
        Assert.AreEqual(low.BaseCost * months, review.OrderedDeltas
            .Where(row => row.Kind == "lifestyle").Sum(row => row.NuyenCost));
        var confirm = new CharacterCreationFinalizationConfirmRequest(ready.Binding, review.PreviewDigest,
            review.Plan.PlanDigest, "pending-lifestyle-finalization", true) { StartingCash = cash };
        var result = cold.Finalizer.Confirm(confirm);
        Assert.IsTrue(result.Success, string.Join(",", result.Blockers));
        using var career = context.Restart();
        var saved = career.Store.Get(context.WorkspaceId).Value!;
        var root = XElement.Parse(saved.Document.Content);
        Assert.AreEqual("True", root.Element("created")!.Value);
        var home = root.Element("lifestyles")!.Elements("lifestyle").Single();
        Assert.AreEqual(id.ToString("D"), home.Element("guid")!.Value);
        Assert.AreEqual("Low", home.Element("baselifestyle")!.Value);
        Assert.AreEqual(months.ToString(System.Globalization.CultureInfo.InvariantCulture), home.Element("months")!.Value);
        Assert.AreEqual("Seattle", home.Element("city")!.Value);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, career.Finalizer.Confirm(confirm).Outcome);
        Assert.AreEqual(CharacterCreationLifestyleOutcomes.Replayed,
            new CharacterCreationLifestylesService(career.Store, career.Resolver).Confirm(purchase).Outcome);
        Assert.AreEqual(saved.ContentRevision, career.Store.Get(context.WorkspaceId).Value!.ContentRevision);
    }

    [TestMethod]
    public void Pending_lifestyles_multiple_edit_delete_and_invalid_choices_preserve_budget_and_siblings()
    {
        using var context = ReadyContext.Create(true);
        var service = new CharacterCreationLifestylesService(context.Store, context.Resolver);
        var start = service.Load(new(context.WorkspaceId)).Value!;
        var low = start.Authority.LifestyleOptions.Single(option => option.Name == "Low");
        var street = start.Authority.LifestyleOptions.Single(option => option.Name == "Street");
        var home = new CharacterCreationLifestyleConfiguration(Guid.Parse("eeeeeeee-0000-4000-8000-000000000001"),
            low.OptionId, "Home", CharacterCreationLifestyleStyleIds.Standard, low.DefaultIncrementId, 1, 100m, 0,
            false, false, 0, 0, 0, 0, "Seattle", "", "", []);
        var second = home with { LifestyleId = Guid.Parse("11111111-0000-4000-8000-000000000001"),
            BaseLifestyleOptionId = street.OptionId, Name = "Hideout" };
        var staleMutation = new CharacterCreationLifestyleMutation(CharacterCreationLifestyleMutationKinds.Create, second.LifestyleId, second);
        var stale = service.Preview(new(start.Binding, staleMutation)).Value!;
        Apply(CharacterCreationLifestyleMutationKinds.Create, home, "multiple-home");
        var staleResult = service.Confirm(new(start.Binding, staleMutation, stale.PreviewDigest, "multiple-stale", true));
        Assert.IsFalse(staleResult.Success);
        Apply(CharacterCreationLifestyleMutationKinds.Create, second, "multiple-hideout");
        var cashState = context.Finalizer.Load(new(context.WorkspaceId)).Value!;
        Assert.HasCount(2, cashState.StartingCashSources!);
        Assert.AreEqual("Low", cashState.StartingCashSource!.Name);
        var lower = cashState.StartingCashSources!.Single(source => source.Name == "Street");
        Assert.IsTrue(context.Finalizer.Review(new(cashState.Binding)
            { StartingCash = new(lower.AuthorityDigest, lower.Dice) }).Value?.CanConfirm == true);
        var raw = context.Store.Get(context.WorkspaceId).Value!.Document.Content;
        Assert.IsTrue(context.Resolver.TryCreateContext(raw)!.TryResolveCreationPriorityStartingNuyen(
            start.Authority.LifestyleOptions.Single(option => option.Name == "High").SourceId, out var unowned));
        Assert.IsFalse(context.Finalizer.Review(new(cashState.Binding)
            { StartingCash = new(unowned!.AuthorityDigest, unowned.Dice) }).Value?.CanConfirm == true);
        var beforeInvalid = context.Store.Get(context.WorkspaceId).Value!;
        var fresh = service.Load(new(context.WorkspaceId)).Value!;
        var overspend = home with { Increments = 10000 };
        var denied = service.Preview(new(fresh.Binding,
            new(CharacterCreationLifestyleMutationKinds.Edit, home.LifestyleId, overspend))).Value!;
        Assert.IsFalse(denied.CanConfirm);
        CollectionAssert.Contains(denied.Blockers.ToArray(), CharacterCreationLifestylesBlockers.InsufficientFunds);
        Assert.IsFalse(service.Confirm(new(fresh.Binding,
            new(CharacterCreationLifestyleMutationKinds.Edit, home.LifestyleId, overspend),
            denied.PreviewDigest, "multiple-overspend", true)).Success);
        Assert.AreEqual(beforeInvalid.ContentRevision, context.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(beforeInvalid.Document.AuxiliaryStateDigest,
            context.Store.Get(context.WorkspaceId).Value!.Document.AuxiliaryStateDigest);
        Apply(CharacterCreationLifestyleMutationKinds.Edit, home with { Increments = 2 }, "multiple-edit");
        Assert.AreEqual(4000m, service.Load(new(context.WorkspaceId)).Value!.Budget.Used);
        Apply(CharacterCreationLifestyleMutationKinds.Delete, home, "multiple-delete-home");
        var retained = service.Load(new(context.WorkspaceId)).Value!;
        Assert.AreEqual(0m, retained.Budget.Used);
        Assert.AreEqual("Hideout", retained.Lifestyles.Single().Configuration.Name);
        Apply(CharacterCreationLifestyleMutationKinds.Delete, second, "multiple-delete-last");
        using var cold = context.Restart();
        var reopened = new CharacterCreationLifestylesService(cold.Store, cold.Resolver).Load(new(context.WorkspaceId)).Value!;
        Assert.IsTrue(reopened.CanEdit, string.Join(",", reopened.Blockers));
        Assert.AreEqual(start.Budget.Total, reopened.Budget.Remaining);
        Assert.IsEmpty(reopened.Lifestyles);
        Assert.AreEqual(raw, cold.Store.Get(context.WorkspaceId).Value!.Document.Content);
        Assert.AreEqual("Street", cold.Finalizer.Load(new(context.WorkspaceId)).Value!.StartingCashSource!.Name);

        void Apply(string kind, CharacterCreationLifestyleConfiguration config, string key)
        {
            var state = service.Load(new(context.WorkspaceId)).Value!;
            var mutation = new CharacterCreationLifestyleMutation(kind, config.LifestyleId,
                kind == CharacterCreationLifestyleMutationKinds.Delete ? null : config);
            var preview = service.Preview(new(state.Binding, mutation)).Value!;
            Assert.IsTrue(preview.CanConfirm, key + ":" + string.Join(",", preview.Blockers));
            var result = service.Confirm(new(state.Binding, mutation, preview.PreviewDigest, key, true));
            Assert.IsTrue(result.Success, key + ":" + string.Join(",", result.Blockers));
        }
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority, "Elf")]
    [DataRow(CharacterCreationBuildMethods.SumToTen, "Ork")]
    public void Racial_vision_does_not_block_paid_ambidextrous_and_both_survive_cold_finalization(string method, string metatype)
    {
        using var context = ReadyContext.Create(true, includeNonEmptyPurchases: true,
            qualityName: "Ambidextrous", buildMethod: method, metatypeName: metatype);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var draft = before.Document.AuxiliaryState.CharacterCreationQualitiesDraft!;
        var attributes = before.Document.AuxiliaryState.CharacterCreationAttributesDraft!;
        Assert.AreEqual("Ambidextrous", draft.Selections.Single().Name);
        Assert.AreEqual(4, draft.Selections.Single().KarmaCost);
        Assert.AreEqual(4, attributes.CreationKarmaTotal - attributes.CreationKarmaUsed - draft.KarmaRemaining);
        using var coldDraft = context.Restart();
        var state = coldDraft.Finalizer.Load(new(context.WorkspaceId)).Value!;
        var review = coldDraft.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(coldDraft) }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        Assert.AreEqual(4m, review.OrderedDeltas
            .Where(item => item.Kind == CharacterCreationFinalizationDeltaKinds.Quality
                || item.TargetId == "qualities-karma-adjustment").Sum(item => item.KarmaCost));
        var command = new CharacterCreationFinalizationConfirmRequest(state.Binding, review.PreviewDigest,
            review.Plan!.PlanDigest, "racial-ambidextrous-finalization", true) { StartingCash = review.Plan.StartingCash };
        var applied = coldDraft.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, applied.Outcome, string.Join(",", applied.Blockers));
        using var cold = context.Restart();
        var saved = cold.Store.Get(context.WorkspaceId).Value!;
        var root = XElement.Parse(saved.Document.Content);
        Assert.AreEqual("True", root.Element("created")!.Value);
        Assert.AreEqual(metatype, root.Element("metatype")!.Value);
        var qualities = root.Element("qualities")!.Elements("quality").ToArray();
        Assert.HasCount(2, qualities);
        Assert.AreEqual("Low-Light Vision", qualities.Single(item => item.Element("qualitysource")?.Value == "Metatype").Element("name")!.Value);
        var purchased = qualities.Single(item => item.Element("qualitysource")?.Value == "Selected");
        Assert.AreEqual("Ambidextrous", purchased.Element("name")!.Value);
        Assert.AreEqual("4", purchased.Element("bp")!.Value);
        var improvement = root.Element("improvements")!.Elements("improvement")
            .Single(item => item.Element("improvementttype")?.Value == "Ambidextrous");
        Assert.AreEqual(purchased.Element("guid")!.Value, improvement.Element("sourcename")!.Value);
        Assert.AreEqual("1", improvement.Element("enabled")!.Value);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, cold.Finalizer.Confirm(command).Outcome);
        Assert.AreEqual(saved.ContentRevision, cold.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(saved.Document.Content, cold.Store.Get(context.WorkspaceId).Value!.Document.Content);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority, "Elf", null)]
    [DataRow(CharacterCreationBuildMethods.Priority, "Ork", null)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, "Elf", null)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, "Ork", null)]
    [DataRow(CharacterCreationBuildMethods.Priority, "Elf", "Magician")]
    [DataRow(CharacterCreationBuildMethods.Priority, "Ork", "Adept")]
    public void Priority_racial_qualities_finalize_once_and_survive_cold_reopen(string method, string metatype, string? talent)
    {
        using var context = ReadyContext.Create(true, buildMethod: method, metatypeName: metatype,
            talentValue: talent, rankAssignments: talent is null ? null : new Dictionary<string, string>
            {
                [CharacterCreationPriorityCategoryIds.Heritage] = "A",
                [CharacterCreationPriorityCategoryIds.Talent] = "B",
                [CharacterCreationPriorityCategoryIds.Attributes] = "C",
                [CharacterCreationPriorityCategoryIds.Skills] = "D",
                [CharacterCreationPriorityCategoryIds.Resources] = "E"
            });
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var heritage = before.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!.HeritageSelection!;
        Assert.AreEqual(metatype, heritage.MetatypeName);
        Assert.HasCount(1, heritage.RacialQualitySources!);
        var source = heritage.RacialQualitySources!.Single();
        Assert.AreEqual("Low-Light Vision", source.Name);
        var qualityService = new CharacterCreationQualitiesService(context.Store, context.Resolver,
            new CharacterCreationPrerequisiteService(context.Store, context.Queries, context.Resolver),
            new CharacterCreationAttributesService(context.Store, context.Resolver));
        var qualities = qualityService.Load(new(context.WorkspaceId)).Value!;
        Assert.IsTrue(qualities.CanEdit, string.Join(",", qualities.Blockers));
        Assert.HasCount(talent is null ? 1 : 2, qualities.Preview.GrantedQualities);
        Assert.IsTrue(qualities.Preview.GrantedQualities.All(item => !item.CountsAgainstKarma));
        Assert.AreEqual(0, qualities.Preview.PositiveQualityBudget.Used);
        foreach (var duplicate in qualities.Authority.Options.Where(item => item.SourceId.ToString("D") == source.SourceId))
            Assert.IsFalse(qualityService.Preview(new(qualities.Binding, [duplicate.OptionId])).Value!.CanConfirm);
        var state = context.Finalizer.Load(new(context.WorkspaceId)).Value!;
        var review = context.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        CollectionAssert.IsSubsetOf(source.SourceAnchorIds.ToArray(), review.Plan!.SourceAnchorIds.ToArray());
        var command = new CharacterCreationFinalizationConfirmRequest(state.Binding, review.PreviewDigest,
            review.Plan.PlanDigest, "racial-finalize", true) { StartingCash = review.Plan.StartingCash };
        var applied = context.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, applied.Outcome, string.Join(",", applied.Blockers));
        using var cold = context.Restart();
        var reopened = cold.Store.Get(context.WorkspaceId).Value!;
        var root = XElement.Parse(reopened.Document.Content);
        Assert.AreEqual("True", root.Element("created")!.Value);
        Assert.AreEqual(metatype, root.Element("metatype")!.Value);
        Assert.AreEqual(talent is null ? 1 : 2, root.Element("qualities")!.Elements("quality").Count());
        var racial = root.Element("qualities")!.Elements("quality")
            .Single(item => item.Element("qualitysource")?.Value == "Metatype");
        Assert.AreEqual(source.SourceId, racial.Element("sourceid")!.Value);
        Assert.AreEqual(source.Name, racial.Element("name")!.Value);
        Assert.AreEqual("Metatype", racial.Element("qualitysource")!.Value);
        foreach (var expected in before.Document.AuxiliaryState.CharacterCreationAttributesDraft!.Attributes)
        {
            var saved = root.Element("attributes")!.Elements("attribute")
                .Single(item => item.Element("name")!.Value == expected.AttributeId);
            Assert.AreEqual(expected.Minimum.ToString(), saved.Element("metatypemin")!.Value);
            Assert.AreEqual(expected.Maximum.ToString(), saved.Element("metatypemax")!.Value);
        }
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, cold.Finalizer.Confirm(command).Outcome);
        Assert.AreEqual(reopened.ContentRevision, cold.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(reopened.Document.Content, cold.Store.Get(context.WorkspaceId).Value!.Document.Content);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority, "Troll", null, "A")]
    [DataRow(CharacterCreationBuildMethods.SumToTen, "Troll", null, "B")]
    [DataRow(CharacterCreationBuildMethods.Priority, "Ork", "Oni", "A")]
    [DataRow(CharacterCreationBuildMethods.SumToTen, "Ork", "Oni", "B")]
    [DataRow(CharacterCreationBuildMethods.Priority, "Troll", "Cyclops", "A")]
    [DataRow(CharacterCreationBuildMethods.Priority, "Troll", null, "B")]
    [DataRow(CharacterCreationBuildMethods.Priority, "Dwarf", "Menehune", "A")]
    [DataRow(CharacterCreationBuildMethods.SumToTen, "Dwarf", "Menehune", "B")]
    [DataRow(CharacterCreationBuildMethods.Priority, "Dwarf", "Hanuman", "A")]
    [DataRow(CharacterCreationBuildMethods.SumToTen, "Dwarf", "Hanuman", "B")]
    public void Stock_heritage_preserves_cost_stats_grants_and_identity_after_cold_finalization(
        string method, string metatype, string? variant, string rank)
    {
        var ranks = new Dictionary<string, string>
        {
            [CharacterCreationPriorityCategoryIds.Heritage] = rank,
            [CharacterCreationPriorityCategoryIds.Talent] = "E",
            [CharacterCreationPriorityCategoryIds.Attributes] = rank == "A" ? "B" : "A",
            [CharacterCreationPriorityCategoryIds.Skills] = rank == "C" ? "B" : "C",
            [CharacterCreationPriorityCategoryIds.Resources] = "D"
        };
        using var context = ReadyContext.Create(true, buildMethod: method, rankAssignments: ranks,
            metatypeName: metatype, metavariantName: variant, amendSettings: variant is null ? null : profile =>
            {
                if (!profile.Element("books")!.Elements("book").Any(book => book.Value == "RF"))
                    profile.Element("books")!.Add(new XElement("book", "RF"));
            });
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var prerequisite = before.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!;
        var heritage = prerequisite.HeritageSelection!;
        var data = Path.Combine(ReadyContext.FindCoreRoot(), "Chummer", "data");
        var parent = XDocument.Load(Path.Combine(data, "metatypes.xml")).Root!.Element("metatypes")!
            .Elements("metatype").Single(node => node.Element("name")!.Value == metatype);
        var source = variant is null ? parent : parent.Element("metavariants")!.Elements("metavariant")
            .Single(node => node.Element("name")!.Value == variant);
        var priority = XDocument.Load(Path.Combine(data, "priorities.xml")).Root!.Element("priorities")!
            .Elements("priority").Single(node => node.Element("category")!.Value == "Heritage"
                && node.Element("value")!.Value == rank).Element("metatypes")!.Elements("metatype")
            .Single(node => node.Element("name")!.Value == metatype);
        var choice = variant is null ? priority : priority.Element("metavariants")!.Elements("metavariant")
            .Single(node => node.Element("name")!.Value == variant);
        Assert.AreEqual(int.Parse(choice.Element("karma")!.Value), heritage.KarmaCost);
        Assert.AreEqual(int.Parse(choice.Element("value")!.Value), heritage.SpecialAttributePoints);
        Assert.AreEqual(heritage.KarmaCost, prerequisite.CreationKarmaUsed);
        Assert.AreEqual(heritage.KarmaCost, before.Document.AuxiliaryState.CharacterCreationAttributesDraft!.CreationKarmaUsed);
        Assert.AreEqual(parent.Element("id")!.Value, heritage.MetatypeSourceId);
        Assert.AreEqual(variant is null ? null : source.Element("id")!.Value, heritage.MetavariantSourceId);
        CollectionAssert.AreEqual(source.Element("qualities")!.Elements().Elements("quality").Select(node => node.Value).ToArray(),
            heritage.RacialQualitySources!.Select(row => row.Reference).ToArray());

        using var coldDraft = context.Restart();
        var state = coldDraft.Finalizer.Load(new(context.WorkspaceId)).Value!;
        var review = coldDraft.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(coldDraft) }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        var command = new CharacterCreationFinalizationConfirmRequest(state.Binding, review.PreviewDigest,
            review.Plan!.PlanDigest, "stock-heritage-finalization", true) { StartingCash = review.Plan.StartingCash };
        var applied = coldDraft.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, applied.Outcome, string.Join(",", applied.Blockers));
        using var cold = context.Restart();
        var reopened = cold.Store.Get(context.WorkspaceId).Value!;
        var root = XElement.Parse(reopened.Document.Content);
        Assert.IsTrue(CharacterMetatypeIdentity.TryRead(root, out var savedName, out var savedId, out var savedVariant, out var savedVariantId));
        Assert.AreEqual(metatype, savedName);
        Assert.AreEqual(Guid.Parse(heritage.MetatypeSourceId), savedId);
        Assert.AreEqual(variant ?? string.Empty, savedVariant);
        Assert.AreEqual(Guid.Parse(heritage.MetavariantSourceId ?? Guid.Empty.ToString("D")), savedVariantId);
        Assert.AreEqual(root.Element("metatypeguid")!.Value, root.Element("metatypeid")!.Value);
        Assert.AreEqual(root.Element("metavariantguid")!.Value, root.Element("metavariantid")!.Value);
        Assert.AreEqual(heritage.KarmaCost.ToString(), root.Element("metatypebp")!.Value);
        foreach (var attribute in heritage.Attributes.Where(row => row.AttributeId is "BOD" or "AGI" or "REA" or "STR" or "CHA" or "INT" or "LOG" or "WIL"))
        {
            string prefix = attribute.AttributeId.ToLowerInvariant();
            var saved = root.Element("attributes")!.Elements("attribute").Single(node => node.Element("name")!.Value == attribute.AttributeId);
            Assert.AreEqual(source.Element(prefix + "min")!.Value, saved.Element("metatypemin")!.Value);
            Assert.AreEqual(source.Element(prefix + "max")!.Value, saved.Element("metatypemax")!.Value);
            Assert.AreEqual(source.Element(prefix + "aug")!.Value, saved.Element("metatypeaugmax")!.Value);
        }
        foreach (var racial in heritage.RacialQualitySources!)
        {
            var saved = root.Element("qualities")!.Elements("quality").Single(node => node.Element("sourceid")!.Value == racial.SourceId);
            Assert.AreEqual("Metatype", saved.Element("qualitysource")!.Value);
            Assert.AreEqual(racial.Name, saved.Element("name")!.Value);
        }
        foreach (var (field, type) in new[] { ("armor", "Armor"), ("reach", "Reach"), ("lifestylecost", "LifestyleCost") })
        {
            var expected = source.Element("bonus")?.Element(field);
            var saved = root.Element("improvements")!.Elements("improvement")
                .Where(node => node.Element("improvementsource")?.Value == "Metatype"
                    && node.Element("improvementttype")?.Value == type).ToArray();
            Assert.AreEqual(expected is null ? 0 : 1, saved.Length);
            if (expected is not null)
            {
                Assert.AreEqual(expected.Value, saved[0].Element("val")!.Value);
                Assert.AreEqual(heritage.MetavariantSourceId ?? heritage.MetatypeSourceId, saved[0].Element("sourcename")!.Value);
            }
        }
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, cold.Finalizer.Confirm(command).Outcome);
        Assert.AreEqual(reopened.ContentRevision, cold.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(reopened.Document.Content, cold.Store.Get(context.WorkspaceId).Value!.Document.Content);
    }

    [TestMethod]
    public void Confirmed_heritage_change_reconciles_both_aliases_and_rejects_conflicting_original_aliases()
    {
        using var context = ReadyContext.Create(true);
        var draft = context.Store.Get(context.WorkspaceId).Value!.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!;
        var parent = XDocument.Load(Path.Combine(ReadyContext.FindCoreRoot(), "Chummer", "data", "metatypes.xml"))
            .Root!.Element("metatypes")!.Elements("metatype").Single(node => node.Element("name")!.Value == "Ork");
        var child = parent.Element("metavariants")!.Elements("metavariant").Single(node => node.Element("name")!.Value == "Oni");
        var selected = draft.HeritageSelection! with { Kind = CharacterCreationPriorityChildKinds.Metavariant,
            MetatypeSourceId = parent.Element("id")!.Value, MetatypeName = parent.Element("name")!.Value,
            MetavariantSourceId = child.Element("id")!.Value, MetavariantName = child.Element("name")!.Value };
        var root = new XElement("character", new XElement("metatype", draft.HeritageSelection!.MetatypeName),
            new XElement("metatypeid", draft.HeritageSelection.MetatypeSourceId),
            new XElement("metatypeguid", draft.HeritageSelection.MetatypeSourceId),
            new XElement("metavariantid", Guid.Empty), new XElement("metavariantguid", Guid.Empty));
        CharacterCreationCompletionFinalizationProjector.CompilePrerequisiteSelection(root, draft with { HeritageSelection = selected });
        Assert.IsTrue(CharacterMetatypeIdentity.TryRead(root, out var name, out var id, out var variant, out var variantId));
        Assert.AreEqual(selected.MetatypeName, name);
        Assert.AreEqual(Guid.Parse(selected.MetatypeSourceId), id);
        Assert.AreEqual(selected.MetavariantName, variant);
        Assert.AreEqual(Guid.Parse(selected.MetavariantSourceId!), variantId);
        CharacterCreationHeritageGraph832.ApplyIdentity(root, draft.HeritageSelection);
        Assert.IsTrue(CharacterMetatypeIdentity.TryRead(root, out _, out _, out var clearedName, out var clearedId));
        Assert.AreEqual(string.Empty, clearedName);
        Assert.AreEqual(Guid.Empty, clearedId);
        foreach (int index in Enumerable.Range(0, 5))
        {
            var bad = new XElement(root);
            if (index == 0) bad.Element("metatypeid")!.Value = selected.MetatypeSourceId;
            if (index == 1) bad.Element("metavariantid")!.Value = selected.MetavariantSourceId!;
            if (index == 2) bad.Add(new XElement("metatypeid", draft.HeritageSelection.MetatypeSourceId));
            if (index == 3) bad.Element("metavariantguid")!.Value = "not-a-guid";
            if (index == 4) bad.Element("metatypeid")!.Name = XName.Get("metatypeid", "urn:lookalike");
            string original = bad.ToString();
            Assert.ThrowsExactly<InvalidDataException>(() => CharacterCreationHeritageGraph832.ApplyIdentity(bad, selected));
            Assert.AreEqual(original, bad.ToString());
        }
    }

    [TestMethod]
    public void Warm_file_reads_reject_same_length_archive_tampering_and_return_fresh_graphs()
    {
        using var context = ReadyContext.Create(true);
        var state = context.Finalizer.Load(new(context.WorkspaceId)).Value!;
        var choice = FixtureCashChoice(context);
        var review = context.Finalizer.Review(new(state.Binding) { StartingCash = choice }).Value!;
        var applied = context.Finalizer.Confirm(new(state.Binding, review.PreviewDigest,
            review.Plan!.PlanDigest, "read-validation-finalization", true) { StartingCash = choice });
        Assert.IsTrue(applied.Success, string.Join(",", applied.Blockers));
        string path = Path.Combine(context.Directory, "workspaces", context.WorkspaceId.Value + ".json");
        var record = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        string original = record.ToJsonString();
        File.WriteAllText(path, original);
        var store = new FileWorkspaceStore(context.Directory);
        var first = store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(1, store.CachedReadValidationCount);
        var firstArchive = first.Document.AuxiliaryState.CharacterCreationFinalizationArchive!;
        var anchors = (IList<string>)firstArchive.State.CharacterCreationPrerequisiteDraft!.SourceAnchorIds;
        string anchor = anchors[0];
        anchors[0] = "caller mutation, never a cached runner";
        var second = store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(anchor, second.Document.AuxiliaryState.CharacterCreationFinalizationArchive!
            .State.CharacterCreationPrerequisiteDraft!.SourceAnchorIds[0]);
        Assert.AreEqual(1, store.CachedReadValidationCount);

        var draft = record["AuxiliaryState"]!["CharacterCreationFinalizationArchive"]!["State"]!["CharacterCreationPrerequisiteDraft"]!;
        string digest = draft["DraftDigest"]!.GetValue<string>();
        draft["DraftDigest"] = digest[..7] + (digest[7] == 'a' ? 'b' : 'a') + digest[8..];
        string forged = record.ToJsonString();
        Assert.AreEqual(original.Length, forged.Length);
        DateTime timestamp = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, forged);
        File.SetLastWriteTimeUtc(path, timestamp);
        Assert.AreEqual(WorkspaceOperationOutcome.Corrupt, store.Get(context.WorkspaceId).Outcome);
        Assert.AreEqual(WorkspaceOperationOutcome.Corrupt, new FileWorkspaceStore(context.Directory).Get(context.WorkspaceId).Outcome);
        Assert.AreEqual(WorkspaceOperationOutcome.Corrupt, store.ReadContinuation(context.WorkspaceId).Outcome);
        Assert.IsFalse(store.SaveCheckpoint(context.WorkspaceId, second.ContentRevision).Success);
        Assert.AreEqual(forged, File.ReadAllText(path), "Invalid state must not be repaired by a read or mutation.");
        File.WriteAllText(path, original);
        Assert.IsTrue(store.Get(context.WorkspaceId).Success);
        Assert.AreEqual(original, File.ReadAllText(path));
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Final_review_names_are_bound_to_the_exact_drafts_without_changing_target_identity(string method)
    {
        using var context = ReadyContext.Create(true, includeNonEmptyPurchases: true,
            buildMethod: method, includeSkillPurchase: true);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var drafts = before.Document.AuxiliaryState;
        var state = context.Finalizer.Load(new(context.WorkspaceId)).Value!;
        var choice = FixtureCashChoice(context);
        var review = context.Finalizer.Review(new(state.Binding) { StartingCash = choice }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        var plan = review.Plan!;
        Assert.AreEqual(drafts.CharacterCreationPrerequisiteDraft!.HeritageSelection!.MetatypeName,
            plan.OrderedDeltas.Single(delta => delta.DeltaId == "metatype:selected").TargetName);
        foreach (var skill in drafts.CharacterCreationSkillsDraft!.Skills)
        {
            var delta = plan.OrderedDeltas.Single(row => row.DeltaId == $"skill:{skill.Kind}:{skill.SourceSkillId}");
            Assert.AreEqual(skill.SourceSkillId, delta.TargetId);
            Assert.AreEqual(skill.SpecializationName is { Length: > 0 } specialization
                ? $"{skill.Name} ({specialization})" : skill.Name, delta.TargetName);
        }
        foreach (var group in drafts.CharacterCreationSkillsDraft.SkillGroups)
            Assert.AreEqual(group.Name, plan.OrderedDeltas.Single(row => row.DeltaId == $"skill-group:{group.GroupId}").TargetName);
        foreach (var quality in drafts.CharacterCreationQualitiesDraft!.Selections)
        {
            var delta = plan.OrderedDeltas.Single(row => row.DeltaId == $"quality:{quality.OptionId}");
            Assert.AreEqual(quality.SourceId.ToString("D"), delta.TargetId);
            Assert.AreEqual(quality.Name, delta.TargetName);
        }
        foreach (var gear in drafts.CharacterCreationGearDraft!.Lines)
        {
            var delta = plan.OrderedDeltas.Single(row => row.DeltaId == $"gear:{gear.OptionId}");
            Assert.AreEqual(gear.SourceId.ToString("D"), delta.TargetId);
            Assert.AreEqual(gear.Name, delta.TargetName);
            Assert.AreEqual(gear.TotalCost, delta.NuyenCost);
        }
        var json = System.Text.Json.JsonSerializer.Serialize(plan);
        var roundTrip = System.Text.Json.JsonSerializer.Deserialize<CharacterCreationFinalizationPlan>(json)!;
        Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(plan), CharacterCreationFinalizationDigest.Compute(roundTrip));
        var forged = plan with
        {
            OrderedDeltas = plan.OrderedDeltas.Select(delta => delta.TargetName is null
                ? delta : delta with { TargetName = "A different purchase" }).ToArray(),
            PlanDigest = string.Empty
        };
        string forgedDigest = CharacterCreationFinalizationDigest.Compute(forged);
        Assert.AreNotEqual(plan.PlanDigest, forgedDigest);
        var rejected = context.Finalizer.Confirm(new(state.Binding, review.PreviewDigest,
            forgedDigest, "forged-final-review-name", true) { StartingCash = choice });
        Assert.IsFalse(rejected.Success);
        var after = context.Store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(before.ContentRevision, after.ContentRevision);
        Assert.AreEqual(before.Document.Content, after.Document.Content);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, after.Document.AuxiliaryStateDigest);
    }

    [TestMethod]
    public void Historical_finalization_delta_without_name_keeps_exact_json_and_digest()
    {
        const string json = "{\"Order\":1,\"DeltaId\":\"quality:original\",\"Kind\":\"quality\",\"TargetId\":\"original\",\"BeforeValue\":null,\"AfterValue\":\"1\",\"KarmaCost\":4,\"NuyenCost\":0,\"SourceAnchorIds\":[\"original-source\"]}";
        var old = System.Text.Json.JsonSerializer.Deserialize<CharacterCreationFinalizationDelta>(json)!;
        Assert.IsNull(old.TargetName);
        Assert.AreEqual(json, System.Text.Json.JsonSerializer.Serialize(old));
        Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(json)),
            CharacterCreationFinalizationDigest.Compute(old));
        var named = old with { TargetName = "Ambidextrous" };
        Assert.AreNotEqual(CharacterCreationFinalizationDigest.Compute(old), CharacterCreationFinalizationDigest.Compute(named));
        Assert.AreEqual(old.TargetId, named.TargetId);
        Assert.AreEqual(old.DeltaId, named.DeltaId);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority, 1)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, 6)]
    public void Explicit_starting_cash_is_added_after_carryover_and_saved_with_lifestyle_once(string method, int face)
    {
        using ReadyContext context = ReadyContext.Create(true, buildMethod: method);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var state = context.Finalizer.Load(new(context.WorkspaceId)).Value!;
        Assert.IsTrue(state.CanReview, string.Join(",", state.Blockers));
        var source = state.StartingCashSource!;
        Assert.IsNotNull(source);
        var missing = context.Finalizer.Review(new CharacterCreationFinalizationReviewRequest(state.Binding)).Value!;
        Assert.IsFalse(missing.CanConfirm);
        CollectionAssert.Contains(missing.Blockers.ToArray(), CharacterCreationFinalizationBlockers.StartingCashChoiceRequired);
        var choice = new CharacterCreationStartingCashChoice(source.AuthorityDigest, source.Dice * face);
        var review = context.Finalizer.Review(new(state.Binding) { StartingCash = choice }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        decimal cash = choice.DiceTotal * source.Multiplier;
        decimal carried = Math.Min(before.Document.AuxiliaryState.CharacterCreationGearDraft!.Budget.RemainingNuyen,
            review.Plan!.CarryoverPolicy!.MaximumNuyen);
        Assert.AreEqual(cash, review.Plan.StartingNuyen);
        Assert.AreEqual(carried + cash, review.Plan.NuyenRemaining);
        Assert.AreEqual(choice, review.Plan.StartingCash);
        Assert.AreEqual(before.Document.Content, context.Store.Get(context.WorkspaceId).Value!.Document.Content);
        var command = new CharacterCreationFinalizationConfirmRequest(state.Binding, review.PreviewDigest,
            review.Plan.PlanDigest, "explicit-starting-cash", true) { StartingCash = choice };
        Assert.AreNotEqual(CharacterCreationFinalizationOutcomes.Applied,
            context.Finalizer.Confirm(command with { ExplicitlyConfirmed = false }).Outcome);
        Assert.IsFalse(context.Finalizer.Confirm(command with { StartingCash = null }).Success);
        var applied = context.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, applied.Outcome, string.Join(",", applied.Blockers));
        using var cold = context.Restart();
        var after = cold.Store.Get(context.WorkspaceId).Value!;
        var root = XElement.Parse(after.Document.Content);
        Assert.AreEqual(before.Document.AuxiliaryState.CharacterCreationResourcesDraft!.FinalizationContribution.StartingNuyen
            .ToString(System.Globalization.CultureInfo.InvariantCulture), root.Element("startingnuyen")!.Value,
            "The legacy startingnuyen field retains creation funding, separately from lifestyle cash.");
        Assert.AreEqual((carried + cash).ToString(System.Globalization.CultureInfo.InvariantCulture), root.Element("nuyen")!.Value);
        var lifestyle = root.Element("lifestyles")!.Elements("lifestyle").Single();
        Assert.AreEqual(source.SourceId, lifestyle.Element("sourceid")!.Value);
        Assert.AreEqual(source.Name, lifestyle.Element("baselifestyle")!.Value);
        Assert.AreEqual(choice, applied.Value!.StartingCash);
        Assert.IsNotNull(after.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.StartingCash);
        var archive = after.Document.AuxiliaryState.CharacterCreationFinalizationArchive;
        var cashAuthority = archive.StartingCash!;
        var changedCash = cashAuthority with { Choice = cashAuthority.Choice with { DiceTotal = source.Dice * (face == 1 ? 6 : 1) } };
        changedCash = changedCash with { AuthorityDigest = CharacterCreationFinalizationStartingCashRules.Digest(changedCash) };
        Assert.IsFalse(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidArchive(context.WorkspaceId,
            after.ContentRevision, archive with { StartingCash = null }, after.Document.AuxiliaryState.CharacterCreationFinalizationReceipts));
        Assert.IsFalse(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidArchive(context.WorkspaceId,
            after.ContentRevision, archive with { StartingCash = changedCash }, after.Document.AuxiliaryState.CharacterCreationFinalizationReceipts),
            "A rehashed cash archive must not substitute another explicit choice beneath the durable receipt.");
        var replay = cold.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, replay.Outcome);
        Assert.AreEqual(applied.Value, replay.Value);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Conflict,
            cold.Finalizer.Confirm(command with { StartingCash = choice with { DiceTotal = choice.DiceTotal + 1 } }).Outcome);
        Assert.AreEqual(after.ContentRevision, cold.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(after.Document.Content, cold.Store.Get(context.WorkspaceId).Value!.Document.Content);
        Assert.AreEqual(after.Document.AuxiliaryStateDigest, cold.Store.Get(context.WorkspaceId).Value!.Document.AuxiliaryStateDigest);
    }

    [TestMethod]
    public void Explicit_starting_cash_rejects_foreign_source_and_out_of_range_rolls_without_writes()
    {
        using ReadyContext context = ReadyContext.Create(true);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var state = context.Finalizer.Load(new(context.WorkspaceId)).Value!;
        Assert.IsTrue(state.CanReview, string.Join(",", state.Blockers));
        var source = state.StartingCashSource!;
        foreach (var choice in new[]
                 {
                     new CharacterCreationStartingCashChoice(CharacterCreationFinalizationDigest.ComputeUtf8("foreign"), source.Dice),
                     new(source.AuthorityDigest, source.Dice - 1), new(source.AuthorityDigest, source.Dice * 6 + 1),
                     new(source.AuthorityDigest, int.MaxValue)
                 })
        {
            var review = context.Finalizer.Review(new(state.Binding) { StartingCash = choice }).Value!;
            Assert.IsFalse(review.CanConfirm);
            Assert.IsNull(review.Plan);
            CollectionAssert.Contains(review.Blockers.ToArray(), CharacterCreationFinalizationBlockers.StartingCashChoiceInvalid);
        }
        Assert.AreEqual(before.ContentRevision, context.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(before.Document.Content, context.Store.Get(context.WorkspaceId).Value!.Document.Content);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, context.Store.Get(context.WorkspaceId).Value!.Document.AuxiliaryStateDigest);
    }

    [TestMethod]
    public void Starting_cash_source_drift_after_review_cannot_commit_old_terms()
    {
        using ReadyContext context = ReadyContext.Create(true, amendSettings: _ => { });
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var state = context.Finalizer.Load(new(context.WorkspaceId)).Value!;
        var choice = new CharacterCreationStartingCashChoice(state.StartingCashSource!.AuthorityDigest, state.StartingCashSource.Dice);
        var review = context.Finalizer.Review(new(state.Binding) { StartingCash = choice }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        string path = Path.Combine(context.Directory, "source", "data", "lifestyles.xml");
        var source = XDocument.Load(path);
        source.Root!.Element("lifestyles")!.Elements("lifestyle").Single(item => item.Element("name")!.Value == "Street")
            .SetElementValue("multiplier", "999");
        source.Save(path);
        var result = context.Finalizer.Confirm(new(state.Binding, review.PreviewDigest, review.Plan!.PlanDigest,
            "changed-starting-cash", true) { StartingCash = choice });
        Assert.IsFalse(result.Success);
        Assert.IsNull(result.Value);
        var after = new FileWorkspaceStore(context.Directory).Get(context.WorkspaceId).Value!;
        Assert.AreEqual(before.ContentRevision, after.ContentRevision);
        Assert.AreEqual(before.SavedRevision, after.SavedRevision);
        Assert.AreEqual(before.Document.Content, after.Document.Content);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, after.Document.AuxiliaryStateDigest);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    [DataRow(CharacterCreationBuildMethods.Karma)]
    [DataRow(CharacterCreationBuildMethods.LifeModules)]
    public void Default_starting_cash_terms_are_source_owned_and_read_only_for_supported_methods(string method)
    {
        using ReadyContext context = ReadyContext.CreateUnprepared(method);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var source = context.Resolver.TryCreateContext(before.Document.Content)!;
        Assert.IsTrue(source.TryResolveCreationDefaultStartingNuyen(out var cash));
        Assert.IsTrue(CharacterCreationKarmaFinalizationBudgetRules.IsValidStartingCashSource(cash));
        Assert.AreEqual("Street", cash!.Name);
        var profile = before.Document.AuxiliaryState.CharacterCreationBootstrapBinding!;
        Assert.AreEqual(profile.SettingsProfileId, cash.SettingsProfileId);
        Assert.AreEqual(profile.RawProfileInputsDigest, cash.RawProfileInputsDigest);
        var row = XElement.Parse(cash.SourceNodeXml);
        Assert.AreEqual(row.Element("dice")!.Value, cash.Dice.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.AreEqual(row.Element("multiplier")!.Value, cash.Multiplier.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.AreEqual(method == CharacterCreationBuildMethods.Karma,
            source.TryResolveCreationKarmaDefaultStartingNuyen(out var karmaCash));
        if (karmaCash is not null) Assert.AreEqual(cash.AuthorityDigest, karmaCash.AuthorityDigest);
        var after = context.Store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(before.ContentRevision, after.ContentRevision);
        Assert.AreEqual(before.Document.Content, after.Document.Content);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, after.Document.AuxiliaryStateDigest);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    [DataRow(CharacterCreationBuildMethods.LifeModules)]
    public void Default_starting_cash_never_substitutes_for_an_existing_or_malformed_lifestyle(string method)
    {
        using ReadyContext context = ReadyContext.CreateUnprepared(method);
        string original = context.Store.Get(context.WorkspaceId).Value!.Document.Content;
        foreach (string node in new[] { "<lifestyles><lifestyle><name>Low</name></lifestyle></lifestyles>",
                     "<lifestyles malformed='true' />", "<lifestyles>lost choice</lifestyles>",
                     "<lifestyles /><lifestyles />" })
        {
            var root = XElement.Parse(original);
            root.Elements("lifestyles").Remove();
            root.Add(XElement.Parse("<rows>" + node + "</rows>").Elements());
            var source = context.Resolver.TryCreateContext(root.ToString(SaveOptions.DisableFormatting))!;
            Assert.IsFalse(source.TryResolveCreationDefaultStartingNuyen(out var cash), node);
            Assert.IsNull(cash);
        }
        Assert.AreEqual(original, context.Store.Get(context.WorkspaceId).Value!.Document.Content);
    }

    [TestMethod]
    public void Default_starting_cash_does_not_admit_life_modules_through_the_karma_only_resolver()
    {
        using ReadyContext context = ReadyContext.CreateUnprepared(CharacterCreationBuildMethods.LifeModules);
        var source = context.Resolver.TryCreateContext(context.Store.Get(context.WorkspaceId).Value!.Document.Content)!;
        Assert.IsTrue(source.TryResolveCreationDefaultStartingNuyen(out _));
        Assert.IsFalse(source.TryResolveCreationKarmaDefaultStartingNuyen(out var cash));
        Assert.IsNull(cash);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority, 3, "1234.5")]
    [DataRow(CharacterCreationBuildMethods.SumToTen, 11, "0")]
    [DataRow(CharacterCreationBuildMethods.Priority, 0, "5000")]
    [DataRow(CharacterCreationBuildMethods.SumToTen, 50, "1000000")]
    public void Finalization_applies_profile_carryover_in_review_and_cold_replay(
        string buildMethod, int maximumKarma, string maximumNuyenText)
    {
        decimal maximumNuyen = decimal.Parse(maximumNuyenText, System.Globalization.CultureInfo.InvariantCulture);
        using ReadyContext context = ReadyContext.Create(true, buildMethod: buildMethod,
            amendSettings: profile =>
            {
                profile.Element("karmacost")!.SetElementValue("karmacarryover", maximumKarma);
                profile.SetElementValue("nuyencarryover", maximumNuyenText);
            });
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var auxiliary = before.Document.AuxiliaryState;
        decimal expectedKarma = Math.Min(auxiliary.CharacterCreationQualitiesDraft!.KarmaRemaining
            - auxiliary.CharacterCreationResourcesDraft!.KarmaInvestment, maximumKarma);
        decimal expectedNuyen = Math.Min(auxiliary.CharacterCreationGearDraft!.Budget.RemainingNuyen, maximumNuyen);
        var state = context.Finalizer.Load(new(context.WorkspaceId)).Value!;
        var review = context.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        Assert.AreEqual(expectedKarma, review.Plan!.KarmaRemaining,
            "Career Karma must respect the active profile's carryover, not retain the creation budget.");
        Assert.AreEqual(expectedNuyen + review.Plan.StartingNuyen, review.Plan.NuyenRemaining);
        Assert.AreEqual(maximumKarma, review.Plan.CarryoverPolicy!.MaximumKarma);
        Assert.AreEqual(maximumNuyen, review.Plan.CarryoverPolicy.MaximumNuyen);
        foreach (string target in new[] { "karma", "nuyen" })
        {
            var reduction = review.OrderedDeltas.Single(item => item.DeltaId == "carryover:" + target);
            Assert.AreEqual(0m, reduction.KarmaCost);
            Assert.AreEqual(0m, reduction.NuyenCost);
            Assert.IsNotEmpty(reduction.SourceAnchorIds);
            Assert.AreEqual((target == "karma" ? expectedKarma : expectedNuyen)
                .ToString(System.Globalization.CultureInfo.InvariantCulture), reduction.AfterValue);
        }
        Assert.AreEqual(before.Document.Content, context.Store.Get(context.WorkspaceId).Value!.Document.Content,
            "Review must not trim the saved draft before explicit confirmation.");

        var command = new CharacterCreationFinalizationConfirmRequest(state.Binding, review.PreviewDigest,
            review.Plan.PlanDigest, "profile-karma-carryover", true) { StartingCash = review.Plan.StartingCash };
        Assert.AreNotEqual(CharacterCreationFinalizationOutcomes.Applied,
            context.Finalizer.Confirm(command with { ExplicitlyConfirmed = false }).Outcome);
        Assert.AreEqual(before.ContentRevision, context.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        var confirmed = context.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, confirmed.Outcome,
            string.Join(",", confirmed.Blockers));
        using ReadyContext cold = context.Restart();
        var after = cold.Store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(expectedKarma.ToString(System.Globalization.CultureInfo.InvariantCulture),
            XElement.Parse(after.Document.Content).Element("karma")!.Value);
        Assert.AreEqual((expectedNuyen + review.Plan.StartingNuyen).ToString(System.Globalization.CultureInfo.InvariantCulture),
            XElement.Parse(after.Document.Content).Element("nuyen")!.Value);
        Assert.AreEqual(review.Plan.CarryoverPolicy.AuthorityDigest, confirmed.Value!.CarryoverPolicy!.AuthorityDigest);
        Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidTransition(context.WorkspaceId,
            before.ContentRevision, before.SavedRevision, after.ContentRevision, before.Document, after.Document));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, cold.Finalizer.Confirm(command).Outcome);
        Assert.AreEqual(confirmed.Value!.ReceiptDigest, cold.Finalizer.Confirm(command).Value!.ReceiptDigest);
        Assert.AreEqual(after.ContentRevision, cold.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(after.Document.Content, cold.Store.Get(context.WorkspaceId).Value!.Document.Content);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Carryover_rejects_missing_foreign_and_tampered_policies_without_output(string method)
    {
        using ReadyContext context = ReadyContext.Create(true, buildMethod: method);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var policy = ResolveCarryoverPolicy(context);
        Assert.IsFalse(context.Resolver.TryCreateContext(before.Document.Content)!
            .TryResolveCreationKarmaCarryoverPolicy(out _), "The Karma-specific resolver must retain its method boundary.");
        var foreign = policy with { SettingsProfileId = "foreign-profile" };
        foreign = foreign with { AuthorityDigest = CharacterCreationKarmaFinalizationBudgetRules.PolicyDigest(foreign) };
        var wrongMoney = policy with { MaximumNuyen = policy.MaximumNuyen + 1 };
        wrongMoney = wrongMoney with { AuthorityDigest = CharacterCreationKarmaFinalizationBudgetRules.PolicyDigest(wrongMoney) };
        foreach (var invalid in new CharacterCreationKarmaCarryoverPolicy?[]
                 { null, foreign, wrongMoney, policy with { MaximumKarma = policy.MaximumKarma + 1 } })
        {
            Assert.IsFalse(CharacterCreationFinalizationProjector.TryProject(before,
                out string xml, out var deltas, out var anchors, out _, out _, out _, out var blockers, invalid));
            CollectionAssert.Contains(blockers, CharacterCreationFinalizationBlockers.CarryoverPolicyUnavailable);
            Assert.AreEqual(string.Empty, xml);
            Assert.IsEmpty(deltas);
            Assert.IsEmpty(anchors);
        }
        Assert.AreEqual(before.Document.Content, context.Store.Get(context.WorkspaceId).Value!.Document.Content);
        Assert.AreEqual(before.ContentRevision, context.Store.Get(context.WorkspaceId).Value!.ContentRevision);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Carryover_profile_drift_after_review_cannot_commit_or_reuse_old_limits(string method)
    {
        using ReadyContext context = ReadyContext.Create(true, buildMethod: method,
            amendSettings: profile => profile.Element("karmacost")!.SetElementValue("karmacarryover", 3));
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var state = context.Finalizer.Load(new(context.WorkspaceId)).Value!;
        var review = context.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        var command = new CharacterCreationFinalizationConfirmRequest(state.Binding, review.PreviewDigest,
            review.Plan!.PlanDigest, "drifted-carryover-profile", true) { StartingCash = review.Plan.StartingCash };
        string settingsPath = Path.Combine(context.Directory, "source", "data",
            CharacterCreationBootstrapProfiles.SettingsSourceFile(review.Plan.CarryoverPolicy!.SettingsProfileId));
        var settings = XDocument.Load(settingsPath);
        var profile = settings.Root!.Element("settings")!.Elements("setting")
            .Single(item => item.Element("id")!.Value == review.Plan.CarryoverPolicy!.SettingsProfileId);
        profile.Element("karmacost")!.SetElementValue("karmacarryover", 4);
        settings.Save(settingsPath);
        var result = context.Finalizer.Confirm(command);
        Assert.IsFalse(result.Success);
        Assert.IsNull(result.Value);
        using ReadyContext cold = context.Restart();
        var after = cold.Store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(before.ContentRevision, after.ContentRevision);
        Assert.AreEqual(before.SavedRevision, after.SavedRevision);
        Assert.AreEqual(before.Document.Content, after.Document.Content);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, after.Document.AuxiliaryStateDigest);
    }

    [TestMethod]
    public void Historical_pre_carryover_receipt_retains_its_exact_digest_and_read_only_validity()
    {
        // Captured from the fresh synthetic Sum-to-Ten Adept emulator walk on
        // 2026-09-20, before this fix. Do not regenerate this expected receipt.
        const string json = """
            {
              "Schema":"chummer.sr5.creation-finalization.receipt.v1",
              "ReceiptId":"sha256:ab821aed474b982fcb2c88100a641c5ee44df7ccf5f4b654bc831fcc1075edd2",
              "WorkspaceId":{"Value":"6004c9dc93a04859bcaf30ba37a261c0"},
              "IdempotencyKeyDigest":"sha256:8eb71c824e7d80c6bd7992c12d84fab403fcf04c8f7ac6902081adbefb34e8e6",
              "CommandDigest":"sha256:6e7ded8c3e4380a228576bca0618ec4d1d192eeba85de6d591b45b6f429f4109",
              "PreviousContentRevision":8,"ContentRevision":9,"PreviousSavedRevision":8,"SavedRevision":9,
              "PreviousRawCharacterXmlDigest":"sha256:b95ad4bcbba20a51fd7b6efecc169526f1796d7731b292f4aaba11edc229f2c0",
              "RawCharacterXmlDigest":"sha256:422eae5ea6c927a5a7e227811209cc831df89afb4c596318099e87dab75de123",
              "PreviousAuxiliaryStateDigest":"4770cf1dd0da453a804ce3f7cb3baeadf93183d1eeb25c9060e4f3014ad99ab0",
              "AuthorityDigest":"sha256:1b9ac5f44ac1d7ceb270f2e9e48c27ff83eb60cac23be95074993f834b4140ea",
              "PreviewDigest":"sha256:ad73b0c8a038ff77be6e5412d9182088f0ba875561b01ed09ad06809431c64f9",
              "PlanDigest":"sha256:b65e76ba31cf465bf431cbddb57aa532354da758b2e7b35ab60ddad6c2736793",
              "BuildMethod":"SumtoTen","CharacterCreated":true,"RequiresFreshCareerReopen":true,
              "PreviousReceiptDigest":"sha256:671914b1f004f2816a0d621fcafbd6e437bd71a18e739b7f47dc9832ecb5d2ca",
              "ReceiptDigest":"sha256:259a4fbc5caf5da5217fcb9063251c59d4c19a99e937c3bdcc7ab12945922f6a"
            }
            """;
        var receipt = System.Text.Json.JsonSerializer.Deserialize<CharacterCreationFinalizationReceipt>(json)!;
        Assert.IsNull(receipt.CarryoverPolicy);
        Assert.AreEqual(receipt.ReceiptDigest, CharacterCreationFinalizationDigest.ComputeReceiptDigest(receipt));
        Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidLedger(receipt.WorkspaceId, 9,
            [new(receipt.IdempotencyKeyDigest, receipt.CommandDigest, receipt)]));
        Assert.IsFalse(System.Text.Json.JsonSerializer.Serialize(receipt).Contains("CarryoverPolicy", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Carryover_policy_value_identity_survives_a_json_round_trip()
    {
        var policy = new CharacterCreationKarmaCarryoverPolicy(CharacterCreationKarmaCarryoverPolicy.SchemaV1,
            "profile", CharacterCreationFinalizationDigest.ComputeUtf8("profile"), 3, 1234.5m,
            ["settings.xml#setting:profile", CharacterCreationKarmaFinalizationBudgetRules.CarryoverAnchor], string.Empty);
        policy = policy with { AuthorityDigest = CharacterCreationKarmaFinalizationBudgetRules.PolicyDigest(policy) };
        var reopened = System.Text.Json.JsonSerializer.Deserialize<CharacterCreationKarmaCarryoverPolicy>(
            System.Text.Json.JsonSerializer.Serialize(policy))!;
        Assert.AreNotSame(policy.SourceAnchorIds, reopened.SourceAnchorIds);
        Assert.AreEqual(policy, reopened, "Source-anchor array identity is not receipt identity.");
        Assert.AreEqual(policy.GetHashCode(), reopened.GetHashCode());
        Assert.AreNotEqual(policy, reopened with { MaximumKarma = 4 });
        Assert.AreNotEqual(policy, reopened with { SourceAnchorIds = ["foreign-source"] });
    }

    [TestMethod]
    [DataRow("Conjuring")]
    [DataRow("Enchanting")]
    [DataRow("Sorcery")]
    public void Aspected_priority_zero_rating_prompt_preserves_the_choice_without_granting_free_levels(string aspect)
    {
        using ReadyContext context = ReadyContext.Create(true, talentValue: "Aspected Magician",
            talentRank: "D", talentGroupName: aspect);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var prerequisite = before.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!;
        var choice = prerequisite.TalentSelection!.GrantPlan!.SkillGroups.Single();
        Assert.AreEqual(aspect, choice.CanonicalName);
        Assert.AreEqual(0, choice.BaseRating);
        Assert.AreEqual(0, before.Document.AuxiliaryState.CharacterCreationSkillsDraft!.SkillGroups.Count,
            "A selection-only prompt must not add a zero-rated purchased or granted skill-group row.");
        var state = context.Finalizer.Load(new(context.WorkspaceId)).Value!;
        var preview = context.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }).Value!;
        Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));
        var command = new CharacterCreationFinalizationConfirmRequest(state.Binding, preview.PreviewDigest,
            preview.Plan!.PlanDigest, "aspected-zero-rating-choice", true) { StartingCash = preview.Plan.StartingCash };
        Assert.AreNotEqual(CharacterCreationFinalizationOutcomes.Applied,
            context.Finalizer.Confirm(command with { ExplicitlyConfirmed = false }).Outcome);
        Assert.AreEqual(before.ContentRevision, context.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(before.Document.Content, context.Store.Get(context.WorkspaceId).Value!.Document.Content);
        var confirmed = context.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, confirmed.Outcome, string.Join(",", confirmed.Blockers));
        using ReadyContext cold = context.Restart();
        var after = cold.Store.Get(context.WorkspaceId).Value!;
        var improvements = XElement.Parse(after.Document.Content).Element("improvements")!.Elements("improvement").ToArray();
        Assert.IsTrue(improvements.Any(item => item.Element("improvementttype")?.Value == "SpecialSkills"
            && item.Element("improvedname")?.Value == aspect));
        Assert.IsFalse(improvements.Any(item => item.Element("improvementttype")?.Value == "SkillGroupBase"),
            "The source choice has no free skill-group levels.");
        Assert.AreEqual(confirmed.Value!.ReceiptDigest, cold.Finalizer.Confirm(command).Value!.ReceiptDigest);
        Assert.AreEqual(after.ContentRevision, cold.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(after.Document.Content, cold.Store.Get(context.WorkspaceId).Value!.Document.Content);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(4)]
    public void Mystic_adept_purchase_is_reviewed_charged_once_and_cold_saved(int powerPoints)
    {
        using ReadyContext context = ReadyContext.Create(true, talentValue: "Mystic Adept", mysticPowerPoints: powerPoints);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var auxiliary = before.Document.AuxiliaryState;
        var magic = auxiliary.CharacterCreationMagicResonanceDraft!;
        var purchase = magic.FinalizationContribution!.MysticAdeptPowerPoints!;
        Assert.AreEqual(powerPoints, magic.Selections.MysticAdeptPowerPoints);
        Assert.AreEqual(powerPoints, purchase.PowerPoints);
        Assert.AreEqual(powerPoints * purchase.Policy.KarmaPerPowerPoint, purchase.KarmaCost);
        Assert.AreEqual(0, purchase.ExchangedSpellSlots);
        Assert.IsFalse(magic.CharacterEffectsApplied);
        Assert.IsNull(XElement.Parse(before.Document.Content).Element("magsplitadept"));
        var state = context.Finalizer.Load(new(context.WorkspaceId)).Value!;
        var review = context.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        Assert.AreEqual(Math.Min(auxiliary.CharacterCreationQualitiesDraft!.KarmaRemaining
            - auxiliary.CharacterCreationResourcesDraft!.KarmaInvestment - purchase.KarmaCost,
            ResolveCarryoverPolicy(context).MaximumKarma), review.Plan!.KarmaRemaining);
        CollectionAssert.IsSubsetOf(purchase.Policy.SourceAnchorIds.ToArray(), review.Plan.SourceAnchorIds.ToArray());
        var command = new CharacterCreationFinalizationConfirmRequest(state.Binding, review.PreviewDigest,
            review.Plan.PlanDigest, "mystic-purchase-finalize", true) { StartingCash = review.Plan.StartingCash };
        Assert.AreNotEqual(CharacterCreationFinalizationOutcomes.Applied,
            context.Finalizer.Confirm(command with { ExplicitlyConfirmed = false }).Outcome);
        Assert.AreEqual(before.Document.Content, context.Store.Get(context.WorkspaceId).Value!.Document.Content);
        var applied = context.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, applied.Outcome, string.Join(",", applied.Blockers));
        using var cold = context.Restart();
        var after = cold.Store.Get(context.WorkspaceId).Value!;
        XElement saved = XElement.Parse(after.Document.Content);
        Assert.AreEqual(powerPoints.ToString(System.Globalization.CultureInfo.InvariantCulture), saved.Element("magsplitadept")!.Value);
        Assert.AreEqual(review.Plan.KarmaRemaining, decimal.Parse(saved.Element("karma")!.Value, System.Globalization.CultureInfo.InvariantCulture));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, cold.Finalizer.Confirm(command).Outcome);
        Assert.AreEqual(after.ContentRevision, cold.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(after.Document.Content, cold.Store.Get(context.WorkspaceId).Value!.Document.Content);
    }

    [TestMethod]
    [DataRow(false, 7, 3, true)]
    [DataRow(false, 7, 4, false)]
    [DataRow(true, 7, 4, true)]
    [DataRow(false, 0, 4, true)]
    public void Mystic_custom_profile_purchase_and_spell_exchange_reach_whole_build_budget(
        bool exchange, int price, int powerPoints, bool canFinalize)
    {
        using ReadyContext context = ReadyContext.Create(true, talentValue: "Mystic Adept", mysticPowerPoints: powerPoints,
            amendSettings: settings =>
            {
                settings.Element("priorityspellsasadeptpowers")!.Value = exchange.ToString();
                settings.Element("karmacost")!.Element("karmamysadpp")!.Value = price.ToString();
            });
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var magic = before.Document.AuxiliaryState.CharacterCreationMagicResonanceDraft!;
        var purchase = magic.FinalizationContribution!.MysticAdeptPowerPoints!;
        Assert.AreEqual(price, purchase.Policy.KarmaPerPowerPoint);
        Assert.AreEqual(exchange ? powerPoints : 0, purchase.ExchangedSpellSlots);
        Assert.AreEqual(exchange ? 0 : price * powerPoints, purchase.KarmaCost);
        Assert.AreEqual(purchase.SpellBudget, magic.Selections.Spells.Count);
        var loaded = context.Finalizer.Load(new(context.WorkspaceId));
        var review = context.Finalizer.Review(new(loaded.Value!.Binding) { StartingCash = FixtureCashChoice(context) });
        Assert.AreEqual(canFinalize, review.Value?.CanConfirm == true, string.Join(",", review.Blockers));
        if (!canFinalize)
        {
            CollectionAssert.Contains(review.Blockers.ToArray(), CharacterCreationFinalizationBlockers.GlobalKarmaExceeded);
            Assert.AreEqual(before.ContentRevision, context.Store.Get(context.WorkspaceId).Value!.ContentRevision);
            Assert.AreEqual(before.Document.Content, context.Store.Get(context.WorkspaceId).Value!.Document.Content);
            return;
        }
        var plan = review.Value!.Plan!;
        var command = new CharacterCreationFinalizationConfirmRequest(loaded.Value.Binding, review.Value.PreviewDigest,
            plan.PlanDigest, "custom-profile-mystic-finalization", true) { StartingCash = plan.StartingCash };
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, context.Finalizer.Confirm(command).Outcome);
        using var cold = context.Restart();
        XElement saved = XElement.Parse(cold.Store.Get(context.WorkspaceId).Value!.Document.Content);
        Assert.AreEqual(powerPoints.ToString(), saved.Element("magsplitadept")!.Value);
        Assert.AreEqual(purchase.SpellBudget, saved.Element("spells")!.Elements("spell").Count());
        Assert.AreEqual(plan.KarmaRemaining, decimal.Parse(saved.Element("karma")!.Value, System.Globalization.CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void Mystic_purchase_rejects_rehashed_cost_budget_and_selection_forgery_without_persistence()
    {
        using ReadyContext context = ReadyContext.Create(true, talentValue: "Mystic Adept", mysticPowerPoints: 2);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var auxiliary = before.Document.AuxiliaryState;
        var magic = auxiliary.CharacterCreationMagicResonanceDraft!;
        var contribution = magic.FinalizationContribution!;
        var service = new CharacterCreationMagicResonanceService(context.Store, context.Resolver);
        var state = service.Load(new(context.WorkspaceId)).Value!;
        foreach (var invalid in new[]
        {
            contribution with { MysticAdeptPowerPoints = contribution.MysticAdeptPowerPoints! with { KarmaCost = 0 } },
            contribution with { MysticAdeptPowerPoints = contribution.MysticAdeptPowerPoints! with { PowerPoints = 3 } },
            contribution with { MysticAdeptPowerPoints = contribution.MysticAdeptPowerPoints! with { ExchangedSpellSlots = 2 } },
            contribution with { MysticAdeptPowerPoints = null }
        })
        {
            var forgedContribution = invalid with { ContributionDigest = CharacterCreationMagicResonanceFinalizationRules.ComputeContributionDigest(invalid) };
            var forgedDraft = magic with { FinalizationContribution = forgedContribution, DraftDigest = string.Empty };
            forgedDraft = forgedDraft with { DraftDigest = CharacterCreationMagicResonanceDraftIntegrity.ComputeDigest(forgedDraft) };
            Assert.IsFalse(CharacterCreationMagicResonanceFinalizationRules.IsValidContribution(forgedContribution,
                forgedDraft, state.Authority, auxiliary.CharacterCreationAttributesDraft));
            var forged = before with { Document = before.Document with { State = before.Document.State with
                { AuxiliaryState = auxiliary with { CharacterCreationMagicResonanceDraft = forgedDraft } } } };
            Assert.IsFalse(CharacterCreationFinalizationProjector.TryProject(forged, out string xml, out var changes,
                out _, out _, out _, out _, out _, ResolveCarryoverPolicy(context), FixtureCashAuthority(context)));
            Assert.AreEqual(string.Empty, xml);
            Assert.IsEmpty(changes);
        }
        foreach (int invalid in new[] { -1, state.MysticAdeptPowerPoints!.MaximumPowerPoints + 1, int.MaxValue })
        {
            var preview = service.Preview(new(state.Binding, magic.Selections with { MysticAdeptPowerPoints = invalid })).Value!;
            Assert.IsFalse(preview.CanConfirm);
            Assert.IsNull(preview.FinalizationContribution);
        }
        Assert.AreEqual(before.ContentRevision, context.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(before.Document.Content, context.Store.Get(context.WorkspaceId).Value!.Document.Content);
    }

    [TestMethod]
    [DataRow("Magician", "Hermetic")]
    [DataRow("Aspected Magician", "Hermetic")]
    [DataRow("Mystic Adept", "Hermetic")]
    [DataRow("Adept", "Hermetic")]
    [DataRow("Technomancer", "Hermetic")]
    [DataRow("Magician", "Qabbalism")]
    [DataRow("Magician", "Vodou")]
    [DataRow("Magician", "Insect Shaman")]
    [DataRow("Magician", "Egyptian")]
    [DataRow("Magician", "Psionic")]
    [DataRow("Magician", "Santeria")]
    [DataRow("Magician", "Svetoid")]
    public void Actual_awakened_priority_finishes_and_cold_reopens_without_losing_talent_effects(string talentValue, string traditionName)
    {
        using ReadyContext context = ReadyContext.Create(includeGearReview: true, talentValue: talentValue, traditionName: traditionName);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var magic = before.Document.AuxiliaryState.CharacterCreationMagicResonanceDraft!;
        var skills = before.Document.AuxiliaryState.CharacterCreationSkillsDraft!;
        var qualityService = new CharacterCreationQualitiesService(context.Store, context.Resolver,
            new CharacterCreationPrerequisiteService(context.Store, context.Queries, context.Resolver),
            new CharacterCreationAttributesService(context.Store, context.Resolver));
        var qualityState = qualityService.Load(new(context.WorkspaceId)).Value!;
        Assert.IsTrue(qualityState.CanEdit, string.Join(",", qualityState.Blockers));
        Assert.AreEqual(1, qualityState.Preview.GrantedQualities.Count);
        Assert.AreEqual(0, qualityState.Preview.PositiveQualityBudget.Used);
        Assert.IsFalse(qualityState.Preview.GrantedQualities.Single().CountsAgainstKarma);
        Assert.IsTrue(qualityState.Preview.GrantedQualities.Single().KarmaCost > 0);
        if (talentValue == "Magician" && traditionName == "Hermetic") AssertAwakenedForgeryRejected(before, ResolveCarryoverPolicy(context), FixtureCashAuthority(context));
        if (talentValue == "Technomancer") AssertTechnomancerForgeryRejected(context, before);
        var state = context.Finalizer.Load(new(context.WorkspaceId));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Available, state.Outcome, string.Join(",", state.Blockers));
        var review = context.Finalizer.Review(new(state.Value!.Binding) { StartingCash = FixtureCashChoice(context) });
        Assert.IsTrue(review.Value!.CanConfirm, string.Join(",", review.Blockers));
        if (talentValue == "Technomancer")
        {
            string[] gearAnchors = magic.FinalizationContribution!.Talent.GrantedQualitySources!.Single()
                .GrantedGearSources!.Single().SourceAnchorIds.ToArray();
            CollectionAssert.IsSubsetOf(gearAnchors, magic.SourceAnchorIds.ToArray());
            CollectionAssert.IsSubsetOf(gearAnchors, magic.FinalizationContribution.SourceAnchorIds.ToArray());
            CollectionAssert.IsSubsetOf(gearAnchors, review.Value.Plan!.SourceAnchorIds.ToArray());
        }
        var command = new CharacterCreationFinalizationConfirmRequest(state.Value.Binding,
            review.Value.PreviewDigest, review.Value.Plan!.PlanDigest, "actual-awakened-finalization", true)
        { StartingCash = review.Value.Plan.StartingCash };
        Assert.AreNotEqual(CharacterCreationFinalizationOutcomes.Applied,
            context.Finalizer.Confirm(command with { ExplicitlyConfirmed = false }).Outcome);
        Assert.AreEqual(before.Document.Content, context.Store.Get(context.WorkspaceId).Value!.Document.Content);
        var confirmed = context.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, confirmed.Outcome, string.Join(",", confirmed.Blockers));
        using ReadyContext cold = context.Restart();
        var after = cold.Store.Get(context.WorkspaceId).Value!;
        XElement root = XElement.Parse(after.Document.Content);
        Assert.AreEqual("True", root.Element("created")!.Value);
        Assert.AreEqual(talentValue == "Technomancer" ? "False" : "True", root.Element("magenabled")!.Value);
        Assert.AreEqual(talentValue == "Technomancer" ? "True" : "False", root.Element("resenabled")!.Value);
        Assert.AreEqual(talentValue is "Adept" or "Mystic Adept" ? "True" : "False", root.Element("adept")!.Value);
        Assert.AreEqual(talentValue is "Adept" or "Technomancer" ? "False" : "True", root.Element("magician")!.Value);
        XElement heritage = root.Element("qualities")!.Elements("quality").Single(item => item.Element("qualitysource")?.Value == "Heritage");
        Assert.AreEqual(talentValue, heritage.Element("name")!.Value);
        var source = magic.FinalizationContribution!.Talent.GrantedQualitySources!.Single();
        Assert.AreEqual(source.SourceId, heritage.Element("sourceid")!.Value);
        XElement[] improvements = root.Element("improvements")!.Elements("improvement").ToArray();
        Assert.IsTrue(improvements.Any(item => item.Element("improvementttype")?.Value == "Attribute"
            && item.Element("improvedname")?.Value == (talentValue == "Technomancer" ? "RES" : "MAG")
            && item.Element("unique")?.Value == "enableattribute"));
        if (talentValue == "Technomancer")
        {
            XElement persona = root.Element("gears")!.Elements("gear").Single(item => item.Element("name")?.Value == "Living Persona");
            Assert.AreEqual("73b55822-dfb8-48f5-8ff8-37ef498ab9ef", persona.Element("sourceid")!.Value);
            Assert.AreEqual(heritage.Element("guid")!.Value, persona.Element("parentid")!.Value);
            Assert.AreEqual("0", persona.Element("cost")!.Value);
            Assert.AreEqual("True", persona.Element("active")!.Value);
            Assert.AreEqual("Self", persona.Element("canformpersona")!.Value);
            foreach (var (field, value) in new[] { ("devicerating", "{RES}"), ("attack", "{CHA}"),
                         ("sleaze", "{INT}"), ("dataprocessing", "{LOG}"), ("firewall", "{WIL}") })
                Assert.AreEqual(value, persona.Element(field)!.Value);
            Assert.IsTrue(improvements.Any(item => item.Element("improvementttype")?.Value == "Gear"
                && item.Element("improvedname")?.Value == persona.Element("guid")!.Value
                && item.Element("sourcename")?.Value == heritage.Element("guid")!.Value));
            XElement perception = improvements.Single(item => item.Element("improvementttype")?.Value == "Skill"
                && item.Element("improvedname")?.Value == "Computer");
            Assert.AreEqual("2", perception.Element("val")!.Value);
            Assert.AreEqual("Matrix Perception", perception.Element("condition")!.Value);
            Assert.AreEqual("0", perception.Element("addtorating")!.Value);
            Assert.AreEqual(heritage.Element("guid")!.Value, perception.Element("sourcename")!.Value);
            Assert.AreEqual(magic.Selections.ComplexForms.Count, root.Element("complexforms")!.Elements("complexform").Count());
            Assert.AreEqual("RES", root.Element("tradition")!.Element("traditiontype")!.Value);
        }
        foreach (var grant in skills.Skills.Where(item => item.GrantedRating > 0))
        {
            XElement saved = root.Element("newskills")!.Element("skills")!.Elements("skill")
                .Single(item => item.Element("suid")?.Value == grant.SourceSkillId);
            Assert.AreEqual(grant.Rating - grant.GrantedRating, (int?)saved.Element("base"));
            Assert.IsTrue(improvements.Any(item => item.Element("improvementttype")?.Value == "SkillBase"
                && item.Element("improvementsource")?.Value == "Heritage"
                && item.Element("improvedname")?.Value == grant.Name && (int?)item.Element("val") == grant.GrantedRating));
        }
        foreach (var grant in skills.SkillGroups.Where(item => item.GrantedRating > 0))
        {
            XElement saved = root.Element("newskills")!.Element("groups")!.Elements("group")
                .Single(item => item.Element("name")?.Value == grant.Name);
            Assert.AreEqual(grant.Rating - grant.GrantedRating, (int?)saved.Element("base"));
            Assert.IsTrue(improvements.Any(item => item.Element("improvementttype")?.Value == "SkillGroupBase"
                && item.Element("improvedname")?.Value == grant.Name && (int?)item.Element("val") == grant.GrantedRating));
            if (talentValue == "Aspected Magician")
                Assert.IsTrue(improvements.Any(item => item.Element("improvementttype")?.Value == "SpecialSkills"
                    && item.Element("improvedname")?.Value == grant.Name));
        }
        Assert.AreEqual(magic.Selections.Spells.Count, root.Element("spells")!.Elements("spell").Count());
        Assert.AreEqual(magic.Selections.AdeptPowers.Count, root.Element("powers")!.Elements("power").Count());
        foreach (var power in magic.FinalizationContribution!.AdeptPowers)
        {
            XElement saved = root.Element("powers")!.Elements("power").Single(item => item.Element("sourceid")!.Value == power.Identity.SourceId);
            XElement definition = XElement.Parse(power.CanonicalSourceXml);
            Assert.AreEqual("False", saved.Element("discounted")!.Value);
            Assert.AreEqual(definition.Element("points")!.Value, saved.Element("pointsperlevel")!.Value);
            Assert.AreEqual((definition.Element("adeptwayrequires") ?? new XElement("adeptwayrequires")).ToString(SaveOptions.DisableFormatting),
                saved.Element("adeptwayrequires")!.ToString(SaveOptions.DisableFormatting));
        }
        if (magic.Selections.Tradition is not null)
        {
            XElement tradition = root.Element("tradition")!;
            var definition = XElement.Parse(magic.FinalizationContribution!.Tradition!.CanonicalSourceXml);
            Assert.AreEqual(traditionName, tradition.Element("name")!.Value);
            Assert.AreEqual(definition.Element("id")!.Value, tradition.Element("sourceid")!.Value);
            Assert.AreEqual(definition.Element("drain")!.Value, tradition.Element("drain")!.Value);
            Assert.AreEqual(definition.Element("spiritform")?.Value ?? "Materialization", tradition.Element("spiritform")!.Value);
            foreach (string field in new[] { "spiritcombat", "spiritdetection", "spirithealth", "spiritillusion", "spiritmanipulation" })
                Assert.AreEqual(definition.Element("spirits")?.Element(field)?.Value ?? string.Empty, tradition.Element(field)!.Value);
        }
        Assert.IsNotNull(after.Document.AuxiliaryState.CharacterCreationFinalizationArchive);
        Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidTransition(context.WorkspaceId,
            before.ContentRevision, before.SavedRevision, after.ContentRevision, before.Document, after.Document));
        Assert.AreEqual(confirmed.Value!.ReceiptDigest, cold.Finalizer.Confirm(command).Value!.ReceiptDigest);
        Assert.AreEqual(after.ContentRevision, cold.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(after.Document.Content, cold.Store.Get(context.WorkspaceId).Value!.Document.Content);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Native_technomancer_reopen_custody_rejects_changed_xml_at_the_receipt_revision(string method)
    {
        using var context = ReadyContext.Create(true, talentValue: "Technomancer", buildMethod: method);
        var stored = FinalizeTechnomancerForCustody(context);
        var root = XElement.Parse(stored.Document.Content);
        var source = context.Resolver.TryCreateContext(stored.Document.Content)!;
        Assert.IsTrue(CharacterCreationPriorityGrantAuthority3563.TryCapture(stored, source, out var genuine));
        Assert.IsTrue(genuine!.CoversCareerCustody(root));

        root.SetElementValue("notes", "Changed without a Career revision.");
        var changed = stored with { Document = WithCharacterXml(stored.Document, root) };
        Assert.AreEqual(stored.ContentRevision, changed.ContentRevision);
        var historical = CharacterCreationReceiptHistory3659.Attach(changed, null);
        Assert.IsTrue(historical.CreationReceiptHistory3659!.TryRead(historical, out _, out _),
            "The archive remains valid historical data even though the current XML changed.");
        Assert.IsFalse(historical.CreationReceiptHistory3659.IsCurrentDocumentBoundTo(historical));
        Assert.IsFalse(CharacterCreationPriorityGrantAuthority3563.TryCapture(historical, source, out var rejected));
        Assert.IsNull(rejected);
        Assert.IsFalse(CharacterCreationPriorityGrantAuthority3563.Capture(historical, source)!.CoversCareerCustody(root));

        // Ordinary legacy archives do not compare current XML inside the shared
        // validator. Its capability must not bypass the custody receipt fence.
        var completed = CharacterCreationReceiptHistory3659.ValidateCompletedRead(changed, null);
        Assert.IsNotNull(completed);
        Assert.IsFalse(CharacterCreationPriorityGrantAuthority3563.TryCapture(completed, source, out rejected));
        Assert.IsNull(rejected);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Native_technomancer_reopen_custody_requires_full_current_validation_and_matching_binding(string method)
    {
        using var context = ReadyContext.Create(true, talentValue: "Technomancer", buildMethod: method);
        var stored = FinalizeTechnomancerForCustody(context);
        var source = context.Resolver.TryCreateContext(stored.Document.Content)!;
        var wrongWorkspace = new CharacterWorkspaceId(Guid.NewGuid().ToString("N"));
        var auxiliary = stored.Document.AuxiliaryState;
        var invalidCurrent = stored with
        {
            Document = stored.Document with
            {
                State = stored.Document.State with
                {
                    AuxiliaryState = auxiliary with
                    {
                        CharacterCreationBootstrapBinding = auxiliary.CharacterCreationFinalizationArchive!
                            .State.CharacterCreationBootstrapBinding! with { WorkspaceId = wrongWorkspace }
                    }
                }
            }
        };
        var historical = CharacterCreationReceiptHistory3659.Attach(invalidCurrent, null);
        Assert.IsTrue(historical.CreationReceiptHistory3659!.TryRead(historical, out _, out _));
        Assert.IsNull(CharacterCreationReceiptHistory3659.ValidateCompletedRead(historical, null));
        Assert.IsFalse(CharacterCreationPriorityGrantAuthority3563.TryCapture(historical, source, out var rejected),
            "A valid archive cannot replace validation of the current auxiliary graph.");
        Assert.IsNull(rejected);

        var completed = CharacterCreationReceiptHistory3659.ValidateCompletedRead(stored, null)!;
        Assert.IsNotNull(completed);
        foreach (var changed in new[]
        {
            completed with { Id = wrongWorkspace },
            completed with { ContentRevision = stored.ContentRevision - 1 }
        })
        {
            Assert.IsFalse(completed.CreationReceiptHistory3659!.IsCurrentDocumentBoundTo(changed));
            Assert.IsFalse(CharacterCreationPriorityGrantAuthority3563.TryCapture(changed, source, out rejected));
            Assert.IsNull(rejected);
        }
    }

    [TestMethod]
    public void Native_technomancer_reopen_custody_reuses_only_an_exact_fully_validated_read()
    {
        using var context = ReadyContext.Create(true, talentValue: "Technomancer");
        var stored = FinalizeTechnomancerForCustody(context);
        var source = context.Resolver.TryCreateContext(stored.Document.Content)!;
        var historical = CharacterCreationReceiptHistory3659.Attach(stored, null);
        var recovery = new CustodyReadRecovery();
        Assert.IsFalse(historical.CreationReceiptHistory3659!.IsCurrentDocumentBoundTo(historical));
        Assert.IsTrue(CharacterCreationPriorityGrantAuthority3563.TryCapture(historical, source, out var fromHistory, recovery));
        Assert.IsTrue(fromHistory!.CoversCareerCustody(XElement.Parse(stored.Document.Content)));
        Assert.IsTrue(recovery.ValidationCount > 1, "Bare history must run full current and archived-state validation.");

        var completed = CharacterCreationReceiptHistory3659.ValidateCompletedRead(stored, null)!;
        Assert.IsNotNull(completed);
        var proof = completed.CreationReceiptHistory3659!;
        Assert.IsTrue(proof.IsCurrentDocumentBoundTo(completed));
        recovery.ValidationCount = 0;
        Assert.IsTrue(CharacterCreationPriorityGrantAuthority3563.TryCapture(completed, source, out var reused, recovery));
        Assert.IsTrue(reused!.CoversCareerCustody(XElement.Parse(completed.Document.Content)));
        Assert.AreEqual(1, recovery.ValidationCount,
            "Retained sources are fenced, but an exact completed read must not replay the archive again.");
        recovery.ValidationCount = 0;
        Assert.IsTrue(CharacterCreationPriorityGrantAuthority3563.Capture(completed, source, recovery)!
            .CoversCareerCustody(XElement.Parse(completed.Document.Content)));
        Assert.AreEqual(1, recovery.ValidationCount, "Capture should validate only once.");
        var revoked = new CustodyReadRecovery { Retained = false };
        Assert.IsFalse(CharacterCreationPriorityGrantAuthority3563.TryCapture(completed, source, out var denied, revoked));
        Assert.IsNull(denied);
        Assert.AreEqual(1, revoked.ValidationCount);

        var copy = completed.CopyDataOnly();
        Assert.IsNull(copy.CreationReceiptHistory3659);
        Assert.IsFalse(proof.IsCurrentDocumentBoundTo(copy));
        recovery.ValidationCount = 0;
        Assert.IsTrue(CharacterCreationPriorityGrantAuthority3563.TryCapture(copy, source, out _, recovery));
        Assert.IsTrue(recovery.ValidationCount > 1, "A data copy must earn its own current validation.");

        var assignments = (System.Collections.IList)completed.Document.AuxiliaryState.CharacterCreationFinalizationArchive!
            .State.CharacterCreationPrerequisiteDraft!.Assignments;
        var original = assignments[0];
        try
        {
            assignments[0] = assignments[1];
            Assert.IsFalse(proof.IsCurrentDocumentBoundTo(completed));
            Assert.IsFalse(CharacterCreationPriorityGrantAuthority3563.TryCapture(completed, source, out var rejected));
            Assert.IsNull(rejected);
        }
        finally { assignments[0] = original; }

        recovery = new CustodyReadRecovery { OnValidation = () => assignments[0] = assignments[1] };
        try
        {
            Assert.IsFalse(CharacterCreationPriorityGrantAuthority3563.TryCapture(stored, source, out var rejected, recovery),
                "A change during detached current validation must fail closed, including its binding exception.");
            Assert.IsNull(rejected);
            Assert.IsTrue(recovery.ValidationCount > 0);
            Assert.IsFalse(proof.IsCurrentDocumentBoundTo(completed));
        }
        finally { assignments[0] = original; }
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Native_technomancer_reopen_custody_allows_later_career_edits(string method)
    {
        using var context = ReadyContext.Create(true, talentValue: "Technomancer", buildMethod: method);
        var stored = FinalizeTechnomancerForCustody(context);
        var root = XElement.Parse(stored.Document.Content);
        root.SetElementValue("name", "Technomancer after a Career session");
        root.SetElementValue("notes", "Updated after the first run.");
        var edit = context.Store.ReplaceWorkspaceDocumentAndCheckpoint(context.WorkspaceId,
            stored.ContentRevision, WithCharacterXml(stored.Document, root));
        Assert.IsTrue(edit.Success, edit.Error);
        using var cold = context.Restart();
        var later = cold.Store.Get(cold.WorkspaceId).Value!.CopyDataOnly();
        Assert.IsTrue(later.ContentRevision > stored.ContentRevision);
        Assert.AreNotEqual(later.Document.AuxiliaryState.CharacterCreationFinalizationReceipts![0].Receipt.RawCharacterXmlDigest,
            CharacterCreationFinalizationDigest.ComputeUtf8(later.Document.Content));
        Assert.IsTrue(CharacterCreationPriorityGrantAuthority3563.TryCapture(later,
            cold.Resolver.TryCreateContext(later.Document.Content)!, out var grants));
        var reopened = XElement.Parse(later.Document.Content);
        Assert.IsTrue(grants!.CoversCareerCustody(reopened));
        Assert.IsTrue(CharacterCreationOriginalInventory3475.TryCaptureFinalizedPhysical3847(
            reopened, cold.Resolver, out var stock, grants));
        Assert.IsNotNull(stock);
    }

    private static WorkspaceStoredDocument FinalizeTechnomancerForCustody(ReadyContext context)
    {
        var state = AssertAvailable(context.Finalizer.Load(new(context.WorkspaceId)));
        var review = AssertAvailable(context.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }));
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        var confirmed = context.Finalizer.Confirm(new(state.Binding, review.PreviewDigest, review.Plan!.PlanDigest,
            "technomancer-custody-reopen", true) { StartingCash = review.Plan.StartingCash });
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, confirmed.Outcome, string.Join(",", confirmed.Blockers));
        using var cold = context.Restart();
        return cold.Store.Get(cold.WorkspaceId).Value!.CopyDataOnly();
    }

    [TestMethod]
    public void Play_receipt_read_observes_cancellation_before_and_during_history_validation()
    {
        using var context = ReadyContext.Create(true, talentValue: "Technomancer");
        var saved = FinalizeTechnomancerForCustody(context);
        var original = System.Text.Json.JsonSerializer.Serialize(saved);
        using var stop = new CancellationTokenSource();
        var recovery = new CustodyReadRecovery { OnValidation = stop.Cancel };
        var canceled = Assert.ThrowsExactly<OperationCanceledException>(() =>
            CharacterCreationReceiptHistory3659.ValidateCompletedRead(saved, recovery, stop.Token));
        Assert.AreEqual(stop.Token, canceled.CancellationToken);
        Assert.AreEqual(1, recovery.ValidationCount, "Cancellation must stop before the next archive read.");
        Assert.IsNull(saved.CreationReceiptHistory3659);

        Assert.AreEqual(stop.Token, Assert.ThrowsExactly<OperationCanceledException>(() =>
            saved.WithValidatedCreationReceiptHistory(recovery, stop.Token)).CancellationToken);
        Assert.AreEqual(stop.Token, Assert.ThrowsExactly<OperationCanceledException>(() =>
            CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(
                saved, out _, out _, out _, recovery, stop.Token)).CancellationToken);
        Assert.AreEqual(1, recovery.ValidationCount);
        Assert.IsNull(saved.CreationReceiptHistory3659);
        Assert.AreEqual(original, System.Text.Json.JsonSerializer.Serialize(saved));

        var fresh = saved.WithValidatedCreationReceiptHistory(null, CancellationToken.None);
        Assert.IsTrue(fresh.CreationReceiptHistory3659!.IsBoundTo(fresh));
        Assert.IsNull(saved.CreationReceiptHistory3659);
    }

    private sealed class CustodyReadRecovery : ICharacterCreationRuleSourceRecovery
    {
        public int ValidationCount { get; set; }
        public Action? OnValidation { get; init; }
        public bool Retained { get; init; } = true;
        public bool ValidateRetainedRuleSources()
        {
            ValidationCount++;
            OnValidation?.Invoke();
            return Retained;
        }
        public bool TryRecoverRuleSources(string captureDigest, out CharacterCreationRuleSourceExecutionContext? execution)
        {
            execution = null;
            Assert.Fail("Ordinary finalization must not require composite rule-source recovery.");
            return false;
        }
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Native_technomancer_initial_round_retains_grants_and_conditional_attack_gate(string method)
    {
        using var context = ReadyContext.Create(true, talentValue: "Technomancer", buildMethod: method);
        var (root, grants) = NativeTechnomancerAmmunition12589(context);
        string before = root.ToString(SaveOptions.DisableFormatting);
        var diagnostics = new List<SessionPlayDiagnostic>();
        var sheet = CharacterSheetDerivedQuery.ParsePhysicalAmmunition5701(before, context.Resolver,
            diagnostics, out _, out var states, out var custody, grants);
        Assert.IsNull(sheet.UnavailableReason, sheet.UnavailableReason);
        Assert.IsNotNull(custody, string.Join(",", diagnostics.Select(row => row.Code)));
        Assert.HasCount(1, states);
        var weapon = custody.Weapons.Single();
        var ammo = custody.Inventory.Single();
        Assert.AreEqual(0, weapon.LoadedRounds);
        Assert.AreEqual(ammo.TotalRounds, ammo.AvailableRounds);
        Assert.IsTrue(sheet.MatrixDevices!.Single().Active);
        var conditional = sheet.RuleModifiers!.Single(row => row.Kind == CharacterSheetRuleModifierKind.ConditionalSkill);
        Assert.AreEqual("Computer", conditional.Target);
        Assert.AreEqual("Matrix Perception", conditional.Condition);
        Assert.AreEqual(2m, conditional.Value);
        Assert.AreEqual(Guid.Parse(root.Element("qualities")!.Elements("quality")
            .Single(row => row.Element("sourceid")!.Value == "c4b35412-bd91-45b4-b428-29da7edd5ff4")
            .Element("guid")!.Value), conditional.OwnerId);
        Assert.IsTrue(sheet.Skills.Where(row => row.Name == "Computer").All(row => row.DicePool is null));
        Assert.IsNotNull(CharacterPhysicalRoutineEffectBoundary3828.UnsupportedReason(root));
        Assert.IsNotNull(CharacterPhysicalRoutineEffectBoundary3828.UnsupportedShape5701(root));
        Assert.AreEqual(before, root.ToString(SaveOptions.DisableFormatting));

        // Execute the same reducer and native clip representation as the initial
        // ammunition loader, then require a fresh complete owner/source read.
        var transfer = new SessionPlayAmmoTransfer(SessionPlayAmmoTransferKind.Reload, weapon.WeaponId,
            ammo.GearId, weapon.Feeds.Single().Id, 1, states.Single().Revision, custody.Revision);
        var transferred = SessionPlayAmmunitionReducer.Transfer(custody,
            states.ToDictionary(row => row.Identity.WeaponId.ToString("D")), transfer,
            CharacterCreationFinalizationDigest.ComputeUtf8("native-technomancer-first-round"));
        var loaded = new XElement(root);
        var savedWeapon = loaded.Element("weapons")!.Element("weapon")!;
        savedWeapon.Element("clips")?.Remove();
        savedWeapon.Add(new XElement("clips", new XElement("clip",
            new XElement("id", ammo.GearId.ToString("D")), new XElement("count", 1))));
        string loadedBefore = loaded.ToString(SaveOptions.DisableFormatting);
        var loadedStates = SessionPlayWeaponAuthority.ResolveForPhysicalRoutine3828(loaded, loadedBefore,
            context.Resolver, diagnostics, out var verified, grants);
        Assert.IsNotNull(verified, string.Join(",", diagnostics.Select(row => row.Code)));
        Assert.HasCount(1, loadedStates);
        Assert.AreEqual(1, verified.Weapons.Single().LoadedRounds);
        Assert.AreEqual(ammo.GearId, loadedStates.Single().Identity.AmmoGearId);
        Assert.AreEqual(transferred.Inventory.Single().AvailableRounds, verified.Inventory.Single().AvailableRounds);
        Assert.AreEqual(ammo.TotalRounds - 1, verified.Inventory.Single().AvailableRounds);
        Assert.AreEqual(loadedBefore, loaded.ToString(SaveOptions.DisableFormatting));
        CollectionAssert.AreEqual(root.Element("improvements")!.Elements().Select(row => row.ToString()).ToArray(),
            loaded.Element("improvements")!.Elements().Select(row => row.ToString()).ToArray());
        Assert.IsNotNull(CharacterPhysicalRoutineEffectBoundary3828.UnsupportedShape5701(loaded));

        Assert.IsTrue(CharacterCreationOriginalInventory3475.TryCapture(loaded, context.Resolver, out var transferProof, grants));
        Assert.IsNotNull(transferProof);
        AssertTransferredStockReplay(context, loaded, grants, transferProof);
        var career = new XElement(loaded);
        career.SetElementValue("created", "True");
        Assert.IsFalse(CharacterCreationOriginalInventory3475.TryCaptureFinalizedPhysical3847(
            career, context.Resolver, out _, grants), "A Creation grant must not authorize a lifecycle flip.");
        var handoff = grants.ForTransferredStock(transferProof, career, context.Resolver);
        Assert.IsTrue(CharacterCreationOriginalInventory3475.TryCaptureFinalizedPhysical3847(
            career, context.Resolver, out var finalStock, handoff));
        Assert.IsNotNull(finalStock);
        Assert.IsNotNull(CharacterPhysicalRoutineEffectBoundary3828.UnsupportedShape5701(career));
        var changed = new XElement(career);
        changed.Descendants("clip").Single().SetElementValue("count", 2);
        Assert.IsFalse(handoff.CoversCareerCustody(changed));
        Assert.IsFalse(grants.ForTransferredStock(transferProof, changed, context.Resolver).CoversCareerCustody(changed));
        Assert.IsFalse(CharacterCreationOriginalInventory3475.TryCaptureFinalizedPhysical3847(
            changed, context.Resolver, out _, handoff));
        Assert.AreEqual(loadedBefore, loaded.ToString(SaveOptions.DisableFormatting));
    }

    private static void AssertTransferredStockReplay(ReadyContext context, XElement loaded,
        CharacterCreationPriorityGrantAuthority3563 grants, CharacterCreationOriginalInventory3475 original)
    {
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var reader = new OwnerBoundCharacterCreationCompletionReader(context.Store, owners, context.Resolver, context.Queries);
        var result = reader.LoadCompletionInputsWithInitiativeSourceExecution(owners.Capture(),
            new(context.WorkspaceId), includeLoadout: true);
        Assert.IsNotNull(result.Value, string.Join(",", result.Blockers));
        var inputs = result.Value.Inputs;
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
            result.Value.Execution.ExportPrivateInputs(), inputs.RuleSourceCaptureDigest!, out var capture));
        var resolution = capture!.CreateExecutionResolution(inputs.RuleSourceExecutionSchema);
        Assert.IsNotNull(resolution);
        Assert.IsTrue(resolution.EnablePurchaseSourceExecution());
        Assert.IsTrue(resolution.EnableCompleteSkillCapSourceExecution());
        var xml = loaded.ToString(SaveOptions.DisableFormatting);
        var seed = CharacterCreationFinalizationDigest.ComputeUtf8("test-stock-handoff");
        var source = resolution.CreateCompiledGraphRead(new(resolution, inputs.RuleSourceCaptureDigest!,
            inputs.OriginalCharacter!.RawCharacterXml, xml, seed));
        Assert.IsInstanceOfType<ICharacterCreationCompiledGraphResolver>(source);
        var basket = CharacterCreationCompleteRuleSourceExecution.EmptyPhysicalStockBasket3861();

        Assert.IsTrue(CharacterCreationOriginalInventory3475.TryCaptureTransferredStock(loaded,
            source!, grants, seed, () => true, out var saved));
        Assert.IsNotNull(saved);
        Assert.AreEqual(original.AuthorityDigest, saved.AuthorityDigest);
        Assert.IsTrue(saved.MatchesCombinedLoadout3497(loaded, basket, seed),
            "The returned proof must still work after closing the transfer scope.");
        Assert.IsTrue(CharacterCreationOriginalLoadout3478.TryEvaluate(loaded, basket, original, out var cold, seed));
        Assert.IsNotNull(cold);
        Assert.IsTrue(CharacterCreationOriginalLoadout3478.TryEvaluate(loaded, basket, saved, out var compiled, seed));
        Assert.IsNotNull(compiled);
        Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(cold), CharacterCreationFinalizationDigest.Compute(compiled));

        var stockGraph = new XElement(loaded);
        int calculations = 0;
        Assert.IsTrue(saved.WithVerifiedStockLoadout(stockGraph, basket, seed, () => ++calculations == 1));
        Assert.AreEqual(1, calculations);
        Assert.IsFalse(saved.WithVerifiedStockLoadout(stockGraph, basket, seed, () =>
        {
            calculations++;
            stockGraph.Descendants("clip").Single().SetElementValue("count", 2);
            return true;
        }), "A clip change during calculation must fail the second comparison.");
        Assert.AreEqual(2, calculations);
        Assert.IsFalse(saved.WithVerifiedStockLoadout(stockGraph, basket, seed, () => { calculations++; return true; }));
        Assert.AreEqual(2, calculations, "A stale graph must fail before calculation.");
        Assert.IsFalse(CharacterCreationOriginalLoadout3478.TryEvaluate(stockGraph, basket, saved, out var rejected, seed));
        Assert.IsNull(rejected);
        Assert.IsFalse(saved.WithVerifiedStockLoadout(loaded, basket, seed, () => false));
        Assert.IsTrue(saved.MatchesCombinedLoadout3497(loaded, basket, seed));
        Assert.IsFalse(CharacterCreationOriginalInventory3475.TryCaptureTransferredStock(loaded,
            source!, grants, seed, () => false, out var stale));
        Assert.IsNull(stale);

        var changed = new XElement(loaded);
        Assert.IsFalse(CharacterCreationOriginalInventory3475.TryCaptureTransferredStock(changed,
            source!, grants, seed, () =>
            {
                changed.Descendants("clip").Single().SetElementValue("count", 2);
                return true;
            }, out var changedProof));
        Assert.IsNull(changedProof);
        Assert.AreEqual("2", changed.Descendants("clip").Single().Element("count")!.Value);
        Assert.AreEqual(xml, loaded.ToString(SaveOptions.DisableFormatting));
    }

    [TestMethod]
    public void Native_technomancer_custody_refuses_changed_dormant_foreign_and_unproven_effects()
    {
        using var context = ReadyContext.Create(true, talentValue: "Technomancer");
        var (original, grants) = NativeTechnomancerAmmunition12589(context);
        foreach (var (name, change) in new (string, Action<XElement>)[]
        {
            ("dormant-persona", root => Persona(root).SetElementValue("active", "False")),
            ("unequipped-persona", root => Persona(root).SetElementValue("equipped", "False")),
            ("foreign-parent", root => Persona(root).SetElementValue("parentid", Guid.NewGuid().ToString("D"))),
            ("forged-device", root => Persona(root).SetElementValue("firewall", "99")),
            ("foreign-owner", root => Effect(root, "Skill").SetElementValue("sourcename", Guid.NewGuid().ToString("D"))),
            ("conditional-tab", root => Effect(root, "SpecialTab").SetElementValue("condition", "Matrix Perception")),
            ("other-condition", root => Effect(root, "Skill").SetElementValue("condition", "Physical Attack")),
            ("other-skill", root => Effect(root, "Skill").SetElementValue("improvedname", "Pistols")),
            ("dormant-effect", root => Effect(root, "Skill").SetElementValue("enabled", "0")),
            ("unsupported-effect", root => Effect(root, "Gear").SetElementValue("improvementttype", "UnconsumedEffect")),
            ("duplicate-effect", root => root.Element("improvements")!.Add(new XElement(Effect(root, "Gear")))),
            ("duplicate-persona", root => root.Element("gears")!.Add(new XElement(Persona(root)))),
            ("career", root => root.SetElementValue("created", "True")),
            ("sr6", root => root.SetElementValue("gameedition", "SR6"))
        })
        {
            var changed = new XElement(original);
            change(changed);
            Refuse(changed, grants, name);
        }
        Refuse(original, null, "missing-native-priority-proof");

        void Refuse(XElement root, CharacterCreationPriorityGrantAuthority3563? proof, string name)
        {
            string before = root.ToString(SaveOptions.DisableFormatting);
            var states = SessionPlayWeaponAuthority.ResolveForPhysicalRoutine3828(root, before,
                context.Resolver, new List<SessionPlayDiagnostic>(), out var custody, proof);
            Assert.IsNull(custody, name);
            Assert.HasCount(0, states, name);
            Assert.AreEqual(before, root.ToString(SaveOptions.DisableFormatting), name);
        }
        static XElement Persona(XElement root) => root.Element("gears")!.Elements("gear")
            .Single(row => row.Element("sourceid")!.Value == "73b55822-dfb8-48f5-8ff8-37ef498ab9ef");
        static XElement Effect(XElement root, string type) => root.Element("improvements")!.Elements("improvement")
            .Single(row => row.Element("improvementttype")!.Value == type);
    }

    [TestMethod]
    [DataRow("condition", "Physical Attack")]
    [DataRow("condition", "career")]
    [DataRow("name", "Pistols")]
    [DataRow("bonus", "3")]
    public void Native_technomancer_custody_refuses_other_source_proven_conditional_grants(string field, string value)
    {
        using var context = ReadyContext.Create(true, talentValue: "Technomancer", prepareSource: directory =>
        {
            string path = Path.Combine(directory, "data", "qualities.xml");
            var source = XDocument.Load(path);
            source.Descendants("quality").Single(row => row.Element("id")?.Value == "c4b35412-bd91-45b4-b428-29da7edd5ff4")
                .Element("bonus")!.Element("specificskill")!.SetElementValue(field, value);
            source.Save(path);
        });
        var (root, grants) = NativeTechnomancerAmmunition12589(context);
        string before = root.ToString(SaveOptions.DisableFormatting);
        var sheet = CharacterSheetDerivedQuery.ParsePhysicalAmmunition5701(before, context.Resolver,
            new List<SessionPlayDiagnostic>(), out _, out var states, out var custody, grants);
        Assert.IsNull(sheet.UnavailableReason, sheet.UnavailableReason);
        Assert.IsNotNull(sheet.RuleModifiers!.Single(row => row.Kind == CharacterSheetRuleModifierKind.ConditionalSkill));
        Assert.IsNull(custody, "A reconciled native source still needs the exact supported custody semantics.");
        Assert.HasCount(0, states);
        Assert.AreEqual(before, root.ToString(SaveOptions.DisableFormatting));
    }

    [TestMethod]
    public void Native_technomancer_custody_refuses_stale_native_grant_source()
    {
        string sourcePath = "";
        using var context = ReadyContext.Create(true, talentValue: "Technomancer",
            prepareSource: directory => sourcePath = Path.Combine(directory, "data", "qualities.xml"));
        var (root, grants) = NativeTechnomancerAmmunition12589(context);
        string xml = root.ToString(SaveOptions.DisableFormatting);
        Assert.HasCount(1, SessionPlayWeaponAuthority.ResolveForPhysicalRoutine3828(root, xml,
            context.Resolver, new List<SessionPlayDiagnostic>(), out var before, grants));
        Assert.IsNotNull(before);
        var source = XDocument.Load(sourcePath);
        source.Descendants("quality").Single(row => row.Element("id")?.Value == "c4b35412-bd91-45b4-b428-29da7edd5ff4")
            .Element("bonus")!.Element("specificskill")!.Element("bonus")!.Value = "3";
        source.Save(sourcePath);
        Assert.HasCount(0, SessionPlayWeaponAuthority.ResolveForPhysicalRoutine3828(root, xml,
            context.Resolver, new List<SessionPlayDiagnostic>(), out var after, grants));
        Assert.IsNull(after);
        Assert.AreEqual(xml, root.ToString(SaveOptions.DisableFormatting));
    }

    private static (XElement Root, CharacterCreationPriorityGrantAuthority3563 Grants)
        NativeTechnomancerAmmunition12589(ReadyContext context)
    {
        var observation = context.Store.Get(context.WorkspaceId).Value!;
        Assert.IsTrue(CharacterCreationFinalizationProjector.TryProjectContactInputs(observation,
            ResolveCarryoverPolicy(context), out string xml, out var blockers), string.Join(",", blockers));
        var root = XElement.Parse(xml);
        Assert.AreEqual("False", root.Element("created")!.Value);
        var source = context.Resolver.TryCreateContext(xml)!;
        var grants = CharacterCreationPriorityGrantAuthority3563.Capture(observation, source);
        Assert.IsNotNull(grants);
        Assert.IsTrue(source.TryResolveCreationLoadoutAuthority(out var loadout));
        var pistol = loadout.Options.Single(row => row.SourceId == Guid.Parse("676660a2-3320-4b4a-acaf-f645f2ba6cd7"));
        Assert.IsTrue(CharacterCreationLoadoutRules.TryProjectBasket(new([new(pistol.OptionId)], []), loadout,
            out var weapons, out _, out var weaponBlockers), string.Join(",", weaponBlockers));
        string seed = CharacterCreationFinalizationDigest.ComputeUtf8("native-technomancer-custody-fixture");
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryBuildGraph(weapons, seed, out var savedWeapons, out _));
        root.Element("weapons")?.Remove();
        root.Add(new XElement("weapons", savedWeapons));
        Assert.IsTrue(source.TryResolveCreationGearAuthority(out var gear));
        var ammunition = gear.Options.Single(row => row.SourceId == Guid.Parse("b2a0b340-c793-4322-8422-8b03d18a6fae"));
        Assert.IsTrue(CharacterCreationGearRules.TryProjectBasket([new(ammunition.OptionId, 7)], gear,
            ammunition.PackageCost * 7, out var lines, out _, out var ammoBlockers), string.Join(",", ammoBlockers));
        Assert.IsTrue(CharacterCreationLegacySourceProjector.TryBuildGear(lines.Single(), seed, out var savedAmmo));
        savedAmmo.SetElementValue("extra", pistol.Category);
        root.Element("gears")!.Add(savedAmmo);
        return (root, grants);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Native_technomancer_mechanics_executes_matrix_perception_without_ordinary_computer_bonus(string method)
    {
        AssertNativeTechnomancerMatrixPerception(method, paidComputer: false);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Native_technomancer_mechanics_executes_matrix_perception_with_paid_computer(string method)
    {
        AssertNativeTechnomancerMatrixPerception(method, paidComputer: true);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Native_technomancer_mechanics_requires_exact_compiled_persona_for_capacity(string method)
    {
        using var context = ReadyContext.Create(true, talentValue: "Technomancer", buildMethod: method,
            talentSkillNames: TechnomancerGrants(includeComputer: true));
        var fixture = TechnomancerMechanicsFixture(context, currentInventory: true);
        Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4,
            fixture.Prepared.Inputs.RuleSourceExecutionSchema);
        Assert.AreEqual(CharacterCreationCompletionReviewSchemas.EssenceResultV1, fixture.Review.Request.EssenceResultSchema);
        Assert.IsTrue(fixture.Execution.HasCompiledLivingPersona(fixture.Graph),
            "The exact grant in the freshly compiled inventory must have capacity evidence.");
        Assert.IsTrue(fixture.Execution.TryReadCompiledZeroCapacityGear(fixture.Graph, out var targets));
        var originalPersona = fixture.Graph.Element("gears")!.Elements("gear").Single(row =>
            (string?)row.Element("sourceid") == CharacterSheetOwnerGraph.LivingPersona5082.ToString("D"));
        Assert.IsTrue(targets.Contains(originalPersona));
        var forged = new XElement(fixture.Graph);
        forged.Element("gears")!.Elements("gear").Single(row =>
            (string?)row.Element("guid") == originalPersona.Element("guid")!.Value).SetElementValue("capacity", "1");
        Assert.IsFalse(fixture.Execution.HasCompiledLivingPersona(forged));
        var extra = new XElement(fixture.Graph);
        extra.Element("gears")!.Add(new XElement(originalPersona));
        Assert.IsFalse(fixture.Execution.HasCompiledLivingPersona(extra));
        var orphan = new XElement(fixture.Graph);
        orphan.Element("qualities")!.RemoveNodes();
        Assert.IsFalse(fixture.Execution.HasCompiledLivingPersona(orphan));
        var parent = new XElement(fixture.Graph);
        parent.Element("gears")!.Elements("gear").Single(row =>
            (string?)row.Element("guid") == originalPersona.Element("guid")!.Value).SetElementValue("parentid", Guid.Empty.ToString("D"));
        Assert.IsFalse(fixture.Execution.HasCompiledLivingPersona(parent));
        Assert.IsTrue(fixture.Execution.HasCompiledLivingPersona(fixture.Graph));
    }

    private static string[] TechnomancerGrants(bool includeComputer) =>
        ["Compiling", "Cybercombat", includeComputer ? "Computer" : "Decompiling"];

    private static void AssertNativeTechnomancerMatrixPerception(string method, bool paidComputer)
    {
        using var context = ReadyContext.Create(true, talentValue: "Technomancer", buildMethod: method,
            talentSkillNames: TechnomancerGrants(includeComputer: !paidComputer));
        var fixture = TechnomancerMechanicsFixture(context);
        AssertTechnomancerMechanicsCoverage(fixture.Review, true);
        Assert.IsFalse(fixture.Execution.HasCompiledLivingPersona(fixture.Graph),
            "The historical V2 mechanics request must not acquire a V4 gear proof.");
        string graphBefore = fixture.Graph.ToString(SaveOptions.DisableFormatting);
        Assert.IsTrue(EvaluateTechnomancerMechanics(fixture, fixture.Graph, out var calculation));
        Assert.AreEqual(graphBefore, fixture.Graph.ToString(SaveOptions.DisableFormatting));
        var computer = calculation!.Skills.Single(row => row.Kind == CharacterCreationSkillKinds.Active && row.Name == "Computer");
        var projectedComputer = fixture.Review.Skills!.Skills.Single(row =>
            row.Kind == CharacterCreationSkillKinds.Active && row.Name == "Computer");
        Assert.AreEqual(paidComputer ? 2 : 4, computer.LearnedRating);
        Assert.AreEqual(paidComputer ? 0 : 4, projectedComputer.GrantedRating);
        Assert.AreEqual(paidComputer ? 2 : 0, projectedComputer.PointCost);
        var grants = fixture.Review.Skills.Skills.Where(row => row.GrantedRating > 0).ToArray();
        Assert.HasCount(3, grants);
        Assert.IsTrue(grants.All(row => row.Rating == 4 && row.GrantedRating == 4 && row.PointCost == 0));
        var attributes = fixture.Review.Skills!.Attributes.Attributes.ToDictionary(row => row.AttributeId, row => row.Current);
        Assert.AreNotEqual(attributes["LOG"], attributes["INT"], "The contextual action must use Intuition, not Computer's default Logic.");
        Assert.AreEqual("LOG", computer.Attribute);
        Assert.AreEqual(0, computer.Action.DiceModifier);
        Assert.AreEqual(attributes["LOG"] + computer.LearnedRating, computer.Action.DicePool);
        var effect = calculation.Effects.Single(row => row.Consumer == "matrix-perception");
        Assert.AreEqual("Skill", effect.Type);
        var findings = (IReadOnlyList<CharacterCreationRoleFinding>)effect.Result;
        Assert.IsTrue(findings.All(row => row.State == CharacterCreationRoleFindingState.AssessedPass));
        Assert.AreEqual((decimal?)(attributes["INT"] + computer.LearnedRating + 2),
            findings.Single(row => row.Code == "routine-action-pool").Actual);
        Assert.AreEqual((decimal?)attributes["LOG"], findings.Single(row => row.Code == "routine-action-limit").Actual);
        Assert.AreEqual((decimal?)attributes["RES"], findings.Single(row => row.Code == "living-persona:devicerating").Actual);
        Assert.HasCount(fixture.Graph.Element("improvements")!.Elements().Count(), calculation.Effects);
        Assert.AreEqual(calculation.Effects.Count, calculation.Effects.Select(row => row.Index).Distinct().Count());

        // Only mechanics coverage is asserted. The independent policy verdict
        // remains required; no sheet, custody or graph probe authorizes Finish.
        Assert.IsFalse(fixture.Review.CompleteAssessment!.SatisfiesComplete);
        CollectionAssert.AreEqual(new[] { CharacterCreationEffectivePolicyContext.CoverageUnavailable }, fixture.Review.Blockers.ToArray());
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
            fixture.Prepared.Execution.ExportPrivateInputs(), fixture.Prepared.Inputs.RuleSourceCaptureDigest!, out var restored));
        var cold = CharacterCreationCompletionReviewService.Review(fixture.Prepared.Inputs, fixture.Review.Request,
            ruleSources: new(restored!, context.Queries)).Value!;
        AssertTechnomancerMechanicsCoverage(cold, true);
        CollectionAssert.AreEqual(TechnomancerMechanicsRows(fixture.Review).Select(row => row.EvaluationDigest).ToArray(),
            TechnomancerMechanicsRows(cold).Select(row => row.EvaluationDigest).ToArray());
        Assert.AreEqual(fixture.ObservationDigest, CharacterCreationFinalizationDigest.Compute(context.Store.Get(context.WorkspaceId).Value!));
    }

    [TestMethod]
    public void Native_technomancer_mechanics_refuses_changed_reordered_unmatched_and_unbound_graphs()
    {
        using var context = ReadyContext.Create(true, talentValue: "Technomancer",
            talentSkillNames: TechnomancerGrants(includeComputer: true));
        var fixture = TechnomancerMechanicsFixture(context);
        Assert.IsTrue(EvaluateTechnomancerMechanics(fixture, fixture.Graph, out _), "First require actual baseline execution.");
        string before = fixture.Graph.ToString(SaveOptions.DisableFormatting);
        foreach (var (name, change) in new (string, Action<XElement>)[]
        {
            ("ordinary-computer-bonus", root => Conditional(root).SetElementValue("condition", "")),
            ("other-condition", root => Conditional(root).SetElementValue("condition", "Physical Attack")),
            ("changed-value", root => Conditional(root).SetElementValue("val", "3")),
            ("rating-bonus", root => Conditional(root).SetElementValue("addtorating", "1")),
            ("other-skill", root => Conditional(root).SetElementValue("improvedname", "Pistols")),
            ("missing-effect-owner", root => Conditional(root).Element("sourcename")!.Remove()),
            ("duplicate-effect-owner", root =>
            {
                var conditional = Conditional(root);
                conditional.Add(new XElement(conditional.Element("sourcename")!));
            }),
            ("foreign-owner", root => Conditional(root).SetElementValue("sourcename", Guid.Empty.ToString("D"))),
            ("unrelated-owner", root =>
            {
                var unrelated = new XElement(root.Element("qualities")!.Elements("quality").Single());
                string id = CharacterCreationFinalizationProjector.StableGuid("unrelated-technomancer-owner").ToString("D");
                unrelated.SetElementValue("guid", id);
                root.Element("qualities")!.Add(unrelated);
                Conditional(root).SetElementValue("sourcename", id);
            }),
            ("foreign-source", root => Conditional(root).SetElementValue("improvementsource", "Custom")),
            ("disabled", root => Conditional(root).SetElementValue("enabled", "0")),
            ("missing-conditional", root => Conditional(root).Remove()),
            ("duplicate-conditional", root => root.Element("improvements")!.Add(new XElement(Conditional(root)))),
            ("reordered-chain", root => { var row = Conditional(root); row.Remove(); root.Element("improvements")!.AddFirst(row); }),
            ("unsupported", root => Conditional(root).SetElementValue("improvementttype", "UnconsumedEffect")),
            ("missing-tab", root => root.Element("improvements")!.Elements().Single(row => row.Element("improvementttype")?.Value == "SpecialTab").Remove()),
            ("missing-chain", root => root.Element("improvements")!.RemoveNodes()),
            ("missing-owner", root => root.Element("qualities")!.RemoveNodes()),
            ("foreign-parent", root => Persona(root).SetElementValue("parentid", Guid.Empty.ToString("D"))),
            ("changed-persona", root => Persona(root).SetElementValue("dataprocessing", "99")),
            ("inactive-persona", root => Persona(root).SetElementValue("active", "False")),
            ("unequipped-persona", root => Persona(root).SetElementValue("equipped", "False")),
            ("missing-persona", root => Persona(root).Remove()),
            ("duplicate-persona", root => root.Element("gears")!.Add(new XElement(Persona(root)))),
            ("sr6", root => root.SetElementValue("gameedition", "SR6")),
            ("career", root => root.SetElementValue("created", "True"))
        })
        {
            var changed = new XElement(fixture.Graph);
            change(changed);
            string unchanged = changed.ToString(SaveOptions.DisableFormatting);
            Assert.IsFalse(EvaluateTechnomancerMechanics(fixture, changed, out var rejected), name);
            Assert.IsNull(rejected, name);
            Assert.AreEqual(unchanged, changed.ToString(SaveOptions.DisableFormatting), name);
        }
        Assert.IsFalse(Mechanics695Execution.TryEvaluateGraph(fixture.Graph, fixture.Review.Skills!, fixture.Prepared.Inputs.Skills.Authority,
            fixture.Review.UpstreamBudget!.Qualities.Qualities, fixture.Consumers, fixture.Seed, out var missingBinding));
        Assert.IsNull(missingBinding);
        Assert.IsFalse(Mechanics695Execution.TryEvaluateGraph(fixture.Graph, fixture.Review.Skills!, fixture.Prepared.Inputs.Skills.Authority,
            fixture.Review.UpstreamBudget!.Qualities.Qualities, fixture.Consumers,
            CharacterCreationFinalizationDigest.ComputeUtf8("wrong-technomancer-seed"), out var wrongBinding, fixture.Execution));
        Assert.IsNull(wrongBinding);
        var wrongMagic = fixture.Consumers with { MagicResult = fixture.Consumers.MagicResult with
            { ProposalDigest = CharacterCreationFinalizationDigest.ComputeUtf8("wrong-magic-result") } };
        Assert.IsFalse(Mechanics695Execution.TryEvaluateGraph(fixture.Graph, fixture.Review.Skills!, fixture.Prepared.Inputs.Skills.Authority,
            fixture.Review.UpstreamBudget!.Qualities.Qualities, wrongMagic, fixture.Seed, out var wrongResult, fixture.Execution));
        Assert.IsNull(wrongResult);
        var wrongAuthority = fixture.Prepared.Inputs.Skills.Authority with
            { AuthorityDigest = CharacterCreationFinalizationDigest.ComputeUtf8("wrong-skills-authority") };
        Assert.IsFalse(Mechanics695Execution.TryEvaluateGraph(fixture.Graph, fixture.Review.Skills!, wrongAuthority,
            fixture.Review.UpstreamBudget!.Qualities.Qualities, fixture.Consumers, fixture.Seed, out var wrongSkills, fixture.Execution));
        Assert.IsNull(wrongSkills);
        Assert.AreEqual(before, fixture.Graph.ToString(SaveOptions.DisableFormatting));
        Assert.AreEqual(fixture.ObservationDigest, CharacterCreationFinalizationDigest.Compute(context.Store.Get(context.WorkspaceId).Value!));

        static XElement Conditional(XElement root) => root.Element("improvements")!.Elements("improvement")
            .Single(row => row.Element("improvementttype")?.Value == "Skill");
        static XElement Persona(XElement root) => root.Element("gears")!.Elements("gear")
            .Single(row => row.Element("name")?.Value == "Living Persona");
    }

    [TestMethod]
    [DataRow("condition", "Physical Attack")]
    [DataRow("condition", "")]
    [DataRow("name", "Pistols")]
    [DataRow("bonus", "3")]
    [DataRow("order", "")]
    public void Native_technomancer_mechanics_refuses_changed_source_proven_grants(string field, string value)
    {
        using var context = ReadyContext.Create(true, talentValue: "Technomancer",
            talentSkillNames: TechnomancerGrants(includeComputer: true), prepareSource: directory =>
        {
            string path = Path.Combine(directory, "data", "qualities.xml");
            var source = XDocument.Load(path);
            var bonus = source.Descendants("quality").Single(row => row.Element("id")?.Value == "c4b35412-bd91-45b4-b428-29da7edd5ff4")
                .Element("bonus")!;
            if (field == "order")
            {
                var conditional = bonus.Element("specificskill")!;
                conditional.Remove();
                bonus.AddFirst(conditional);
            }
            else bonus.Element("specificskill")!.SetElementValue(field, value);
            source.Save(path);
        });
        var fixture = TechnomancerMechanicsFixture(context);
        AssertTechnomancerMechanicsCoverage(fixture.Review, false);
        Assert.IsFalse(EvaluateTechnomancerMechanics(fixture, fixture.Graph, out var result));
        Assert.IsNull(result);
        Assert.AreEqual(fixture.ObservationDigest, CharacterCreationFinalizationDigest.Compute(context.Store.Get(context.WorkspaceId).Value!));
    }

    [TestMethod]
    public void Native_technomancer_mechanics_requires_trained_computer_and_retained_source_binding()
    {
        using var context = ReadyContext.Create(true, talentValue: "Technomancer", talentSkillNames: TechnomancerGrants(includeComputer: false));
        var fixture = TechnomancerMechanicsFixture(context, trainedComputer: false);
        AssertTechnomancerMechanicsCoverage(fixture.Review, false);
        Assert.IsFalse(EvaluateTechnomancerMechanics(fixture, fixture.Graph, out var result));
        Assert.IsNull(result, "The current Matrix action consumer does not execute untrained Computer/defaulting.");
        var request = fixture.Review.Request;
        Assert.IsNull(CharacterCreationCompletionReviewService.Review(fixture.Prepared.Inputs, request).Value);
        var mismatched = CharacterCreationCompletionReviewService.Review(fixture.Prepared.Inputs,
            request with { RuleSourceCaptureDigest = CharacterCreationFinalizationDigest.ComputeUtf8("wrong-technomancer-capture") },
            ruleSources: fixture.Prepared.Execution);
        if (mismatched.Value is not null) AssertTechnomancerMechanicsCoverage(mismatched.Value, false);
        Assert.AreEqual(fixture.ObservationDigest, CharacterCreationFinalizationDigest.Compute(context.Store.Get(context.WorkspaceId).Value!));
    }

    private sealed record NativeTechnomancerMechanicsFixture(CharacterCreationRuleSourcePreparation Prepared,
        CharacterCreationCompletionReview Review, XElement Graph, Mechanics695Execution.DomainExecutions Consumers,
        string Seed, CharacterCreationCompleteRuleSourceExecution Execution, string ObservationDigest);

    private static NativeTechnomancerMechanicsFixture TechnomancerMechanicsFixture(ReadyContext context, bool trainedComputer = true,
        bool currentInventory = false)
    {
        string before = CharacterCreationFinalizationDigest.Compute(context.Store.Get(context.WorkspaceId).Value!);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var reader = new OwnerBoundCharacterCreationCompletionReader(context.Store, owners, context.Resolver, context.Queries);
        var loaded = currentInventory
            ? reader.LoadCompletionInputsWithInitiativeSourceExecution(owners.Capture(), new(context.WorkspaceId), includeLoadout: true)
            : reader.LoadCompletionInputsWithPurchaseSourceExecution(owners.Capture(), new(context.WorkspaceId), includeLoadout: true);
        Assert.IsNotNull(loaded.Value, string.Join(",", loaded.Blockers));
        var prepared = loaded.Value!;
        var inputs = prepared.Inputs;
        var selections = ReadyContext.BaselineSelections(inputs) with
        {
            Loadout = inputs.Loadout?.OriginalSelections,
            SkillKarmaPurchases = inputs.Skills.KarmaPurchasePolicy is null ? null : [],
            AttributeAllocations = [new("LOG", 3, 0), new("INT", 1, 0)], ChangeableAttributeIds = ["LOG", "INT"]
        };
        var computer = inputs.Skills.Authority.ActiveSkills.Single(row => row.Name == "Computer");
        var existingComputer = selections.SkillAllocations.SingleOrDefault(row =>
            row.Kind == CharacterCreationSkillKinds.Active && row.SourceSkillId == computer.SourceSkillId);
        if (trainedComputer && existingComputer is null)
        {
            selections = selections with { SkillAllocations = selections.SkillAllocations.Append(
                new CharacterCreationSkillAllocation(computer.SourceSkillId, CharacterCreationSkillKinds.Active, 2, null, false)).ToArray() };
        }
        if (!trainedComputer)
            Assert.IsNull(existingComputer, "The untrained fixture must choose talent grants other than Computer.");
        var request = new CharacterCreationCompletionReviewRequest(inputs.SnapshotDigest, selections)
        {
            PolicyRequirement = CharacterCreationPolicyRequirement.Complete, EffectivePolicyDigest = inputs.EffectivePolicy!.PolicyDigest,
            PolicyConsumptionSchema = inputs.EffectivePolicy.SettingObservations is null ? null : CharacterCreationPolicyConsumption.SchemaV1,
            CompleteAssessmentSchema = CharacterCreationCompleteAssessment.SchemaV4,
            OriginalCharacterExecutionSchema = CharacterCreationCompletionReviewSchemas.OriginalCharacterExecutionV1,
            RuleSourceExecutionSchema = inputs.RuleSourceExecutionSchema, RuleSourceCaptureDigest = inputs.RuleSourceCaptureDigest,
            EssenceResultSchema = currentInventory ? CharacterCreationCompletionReviewSchemas.EssenceResultV1 : null,
            AdditionalConsumerExecutionSchema = CharacterCreationCompletionReviewSchemas.AdditionalConsumerExecutionV1,
            MaximumAttributesDefaultExecutionSchema = CharacterCreationCompletionReviewSchemas.MaximumAttributesDefaultExecutionV1
        };
        var reviewed = CharacterCreationCompletionReviewService.Review(inputs, request, ruleSources: prepared.Execution);
        Assert.IsNotNull(reviewed.Value, string.Join(",", reviewed.Blockers));
        var review = reviewed.Value!;
        Assert.AreEqual(true, review.CompleteAssessment?.MechanicalSucceeded, string.Join(",", review.Blockers));
        CollectionAssert.AreEqual(new[] { CharacterCreationEffectivePolicyContext.CoverageUnavailable }, review.Blockers.ToArray());
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(prepared.Execution.ExportPrivateInputs(),
            inputs.RuleSourceCaptureDigest!, out var capture));
        var resolution = capture!.CreateExecutionResolution(inputs.RuleSourceExecutionSchema);
        Assert.IsNotNull(resolution);
        if (currentInventory)
        {
            // Mirror ResolveOriginal before the first source read. V4 Essence
            // requires both capabilities on this separate retained resolution.
            Assert.IsTrue(resolution.EnablePurchaseSourceExecution());
            Assert.IsTrue(resolution.EnableCompleteSkillCapSourceExecution());
            resolution.EnableNativeLifestyleComplete4018(request);
        }
        Assert.IsTrue(CharacterCreationOriginalCharacterSource.TryFromFull(inputs, out var original));
        var execution = new CharacterCreationCompleteRuleSourceExecution(inputs, request, resolution, original!, capture.EffectivePolicyDigest);
        var authority = CharacterCreationCompleteAssessmentService.FromFullAuthority(inputs, request, execution);
        string seed = CharacterCreationSelectedEffectsConsumer.CompilationSeed(authority);
        // Match ReviewCore's mechanical inputs before its independent policy
        // verdict is appended. Keep and assert the unchanged real review above.
        var mechanical = review with { Blockers = [], CompleteAssessment = null };
        var effects = CharacterCreationSelectedEffectsConsumer.FromFull(inputs, mechanical, authority, essence1222: execution);
        Assert.IsNotNull(effects);
        var graph = effects.CopyCompiledGraph();
        var source = resolution.Resolver.TryCreateContext(inputs.OriginalCharacter!.RawCharacterXml)!;
        Assert.IsTrue(source.TryResolveCareerReputationSettings(out var settings, out _));
        Assert.IsTrue(CharacterCareerReputationProjector.TryEvaluateGraph(graph, settings!,
            CharacterCareerReputationProjector.CharacterReputationPhase.Creation, out var reputation, out _));
        Assert.IsTrue(CharacterCreationSelectedPrerequisiteConsumer.TryCheckFinalGraph(graph, inputs.Skills.PrerequisiteDraft!,
            inputs.Magic.SelectedTalent.GrantedQualitySources!, review.Skills!.Attributes.Attributes, out var prerequisites));
        // This graph probe has no paid effects. Full review above must separately
        // earn all domain execution receipts before it can expose mechanics coverage.
        var consumers = new Mechanics695Execution.DomainExecutions(null, "", "", "", "", "", reputation!,
            review.UpstreamBudget!.Magic, prerequisites, inputs.Skills.MovementCapability, review.Lifestyles, review.Contacts);
        Assert.AreEqual(0, owners.ActiveLeases);
        return new(prepared, review, graph, consumers, seed, execution, before);
    }

    private static bool EvaluateTechnomancerMechanics(NativeTechnomancerMechanicsFixture fixture, XElement graph,
        out Mechanics695Execution.Calculation? result)
        => Mechanics695Execution.TryEvaluateGraph(graph, fixture.Review.Skills!, fixture.Prepared.Inputs.Skills.Authority,
            fixture.Review.UpstreamBudget!.Qualities.Qualities, fixture.Consumers, fixture.Seed, out result, fixture.Execution);

    private static CharacterCreationCompleteObligation[] TechnomancerMechanicsRows(CharacterCreationCompletionReview review)
        => review.CompleteAssessment!.Obligations.Where(row => row.Domain == CharacterCreationPolicyDomain.CharacterMechanics
            || row.Operation == CharacterCreationConsumerPolicyOperation.CharacterMechanics).ToArray();

    private static void AssertTechnomancerMechanicsCoverage(CharacterCreationCompletionReview review, bool evaluated)
    {
        var rows = TechnomancerMechanicsRows(review);
        Assert.IsTrue(rows.Length > 0);
        if (evaluated) Assert.IsTrue(rows.All(row => row.Coverage == CharacterCreationCompleteCoverage.Evaluated
            && CharacterCreationFinalizationDigest.IsCanonical(row.EvaluationDigest)), string.Join(",", review.Blockers));
        else Assert.IsFalse(rows.Any(row => row.Coverage == CharacterCreationCompleteCoverage.Evaluated));
    }

    private static void AssertTechnomancerForgeryRejected(ReadyContext context, WorkspaceStoredDocument original)
    {
        var draft = original.Document.AuxiliaryState.CharacterCreationMagicResonanceDraft!;
        var contribution = draft.FinalizationContribution!;
        var quality = contribution.Talent.GrantedQualitySources!.Single();
        var source = quality.GrantedGearSources!.Single();
        var sourceContext = context.Resolver.TryCreateContext(original.Document.Content)!;
        Assert.IsTrue(sourceContext.TryResolveCreationMagicResonanceAuthority(out var authority));
        Assert.IsTrue(CharacterCreationMagicResonanceFinalizationRules.IsValidContribution(contribution, draft, authority));
        foreach (var (change, unsupported) in new (Action<XElement>, bool)[]
        {
            (node => node.Element("firewall")!.Value = "{CHA}", false),
            (node => node.Add(new XElement("bonus", new XElement("invented-effect"))), true),
            (node => node.Add(new XElement("hide", "hidden instructions")), true),
            (node => node.Add(new XText("uninterpreted source text")), true),
            (node => node.Add(new XElement("attack", "99")), true)
        })
        {
            XElement node = XElement.Parse(source.CanonicalSourceXml);
            change(node);
            string xml = node.ToString(SaveOptions.DisableFormatting);
            var forgedSource = source with { CanonicalSourceXml = xml,
                CanonicalSourceXmlDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8(xml),
                SourceNodeDigest = CharacterCreationTalentQualitySourceRules.ComputeGearNodeDigest(source.EffectiveSourceDigest, source.SourceId, xml) };
            var changedQuality = quality with { GrantedGearSources = [forgedSource] };
            var talent = contribution.Talent with { GrantedQualitySources = [changedQuality] };
            talent = talent with { ProjectionDigest = CharacterCreationMagicResonanceFinalizationRules.ComputeTalentProjectionDigest(talent) };
            var altered = contribution with { Talent = talent };
            altered = altered with { ContributionDigest = CharacterCreationMagicResonanceFinalizationRules.ComputeContributionDigest(altered) };
            var forgedDraft = draft with { FinalizationContribution = altered };
            forgedDraft = forgedDraft with { DraftDigest = CharacterCreationMagicResonanceDraftIntegrity.ComputeDigest(forgedDraft) };
            Assert.IsFalse(CharacterCreationMagicResonanceFinalizationRules.IsValidContribution(altered, forgedDraft, authority),
                "Rehashing a nested gear source cannot replace independent current source authority.");
            if (unsupported)
            {
                var forgedDocument = original.Document with { State = original.Document.State with
                { AuxiliaryState = original.Document.AuxiliaryState with { CharacterCreationMagicResonanceDraft = forgedDraft } } };
                Assert.IsFalse(CharacterCreationFinalizationProjector.TryProject(original with { Document = forgedDocument },
                    out var output, out var deltas, out _, out _, out _, out _, out _, ResolveCarryoverPolicy(context), FixtureCashAuthority(context)));
                Assert.AreEqual(string.Empty, output);
                Assert.IsEmpty(deltas);
            }
        }
        Assert.AreEqual(original.Document.Content, context.Store.Get(context.WorkspaceId).Value!.Document.Content);
    }

    [TestMethod]
    public void Tradition_spirit_form_rehash_cannot_replace_current_source_or_write_invalid_saved_graph()
    {
        using ReadyContext context = ReadyContext.Create(includeGearReview: true, talentValue: "Magician");
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var draft = before.Document.AuxiliaryState.CharacterCreationMagicResonanceDraft!;
        var contribution = draft.FinalizationContribution!;
        var original = contribution.Tradition!;
        Assert.IsTrue(context.Resolver.TryCreateContext(before.Document.Content)!
            .TryResolveCreationMagicResonanceAuthority(out var authority));
        Assert.IsTrue(CharacterCreationMagicResonanceFinalizationRules.IsValidContribution(contribution, draft, authority));
        foreach (var (field, malformed) in new[]
        {
            ("<spiritform>Possession</spiritform>", false),
            ("<spiritform>Inhabitation</spiritform>", false),
            ("<spiritform>Unknown</spiritform>", true),
            ("<spiritform />", true),
            ("<spiritform>Possession</spiritform><spiritform>Materialization</spiritform>", true),
            ("<spiritform extra='true'>Possession</spiritform>", true),
            ("<spiritform><value>Possession</value></spiritform>", true),
            ("<spiritform xmlns='urn:invalid'>Possession</spiritform>", true),
            ("<spiritform>Possession<?invalid value?></spiritform>", true),
            ("<spiritform>Possession<!--uncompiled--></spiritform>", true)
        })
        {
            XElement node = XElement.Parse(original.CanonicalSourceXml);
            node.Add(XElement.Parse("<fragment>" + field + "</fragment>").Elements());
            string xml = node.ToString(SaveOptions.DisableFormatting);
            var source = original with { CanonicalSourceXml = xml,
                CanonicalSourceXmlDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8(xml) };
            source = source with { ProjectionDigest = CharacterCreationMagicResonanceFinalizationRules.ComputeOptionProjectionDigest(source) };
            var changed = contribution with { Tradition = source };
            changed = changed with { ContributionDigest = CharacterCreationMagicResonanceFinalizationRules.ComputeContributionDigest(changed) };
            var forged = draft with { FinalizationContribution = changed };
            forged = forged with { DraftDigest = CharacterCreationMagicResonanceDraftIntegrity.ComputeDigest(forged) };
            Assert.IsFalse(CharacterCreationMagicResonanceFinalizationRules.IsValidContribution(changed, forged, authority),
                "Rehashing a valid form cannot change the admitted tradition's actual source.");
            if (malformed)
            {
                var document = before.Document with { State = before.Document.State with
                { AuxiliaryState = before.Document.AuxiliaryState with { CharacterCreationMagicResonanceDraft = forged } } };
                Assert.IsFalse(CharacterCreationFinalizationProjector.TryProject(before with { Document = document },
                    out string output, out var deltas, out _, out _, out _, out _, out _,
                    ResolveCarryoverPolicy(context), FixtureCashAuthority(context)), field);
                Assert.AreEqual(string.Empty, output);
                Assert.IsEmpty(deltas);
            }
        }
        Assert.AreEqual(before.ContentRevision, context.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(before.Document.Content, context.Store.Get(context.WorkspaceId).Value!.Document.Content);
    }

    private static void AssertAwakenedForgeryRejected(WorkspaceStoredDocument original,
        CharacterCreationKarmaCarryoverPolicy policy, CharacterCreationFinalizationStartingCash cash)
    {
        var magic = original.Document.AuxiliaryState.CharacterCreationMagicResonanceDraft!;
        var contribution = magic.FinalizationContribution!;
        var source = contribution.Talent.GrantedQualitySources!.Single();
        foreach (Action<XElement> change in new Action<XElement>[]
        {
            node => node.Element("bonus")!.Add(new XElement("invented-effect")),
            node => node.Element("bonus")!.ReplaceWith(new XElement("bonus")),
            node => node.Element("bonus")!.Add(new XText("uncompiled instructions")),
            node => node.Element("bonus")!.Element("enableattribute")!.Element("name")!.Value = "DEP",
            node => node.Element("forbidden")!.Element("oneof")!.Add(new XElement("quality", "Magician")),
            node => node.Add(new XElement("firstlevelbonus", new XElement("ambidextrous")))
        })
        {
            XElement node = XElement.Parse(source.CanonicalSourceXml);
            change(node);
            string xml = node.ToString(SaveOptions.DisableFormatting);
            var forgedSource = source with { CanonicalSourceXml = xml,
                CanonicalSourceXmlDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8(xml),
                SourceNodeDigest = CharacterCreationTalentQualitySourceRules.ComputeSourceNodeDigest(source.EffectiveSourceDigest, source.SourceId, xml) };
            var forgedTalent = contribution.Talent with { GrantedQualitySources = [forgedSource] };
            forgedTalent = forgedTalent with { ProjectionDigest = CharacterCreationMagicResonanceFinalizationRules.ComputeTalentProjectionDigest(forgedTalent) };
            var forged = contribution with { Talent = forgedTalent };
            forged = forged with { ContributionDigest = CharacterCreationMagicResonanceFinalizationRules.ComputeContributionDigest(forged) };
            var draft = magic with { FinalizationContribution = forged };
            draft = draft with { DraftDigest = CharacterCreationMagicResonanceDraftIntegrity.ComputeDigest(draft) };
            var document = original.Document with { State = original.Document.State with
            { AuxiliaryState = original.Document.AuxiliaryState with { CharacterCreationMagicResonanceDraft = draft } } };
            Assert.IsFalse(CharacterCreationFinalizationProjector.TryProject(original with { Document = document },
                out var output, out var deltas, out _, out _, out _, out _, out _, policy, cash));
            Assert.AreEqual(string.Empty, output);
            Assert.IsEmpty(deltas);
        }
        var skills = original.Document.AuxiliaryState.CharacterCreationSkillsDraft!;
        foreach (int grant in new[] { 0, 99 })
        {
            var changed = skills with { Skills = skills.Skills.Select(item => item.GrantedRating > 0 ? item with { GrantedRating = grant } : item).ToArray() };
            changed = changed with { DraftDigest = CharacterCreationSkillsDraftIntegrity.ComputeDigest(changed) };
            var document = original.Document with { State = original.Document.State with
            { AuxiliaryState = original.Document.AuxiliaryState with { CharacterCreationSkillsDraft = changed } } };
            Assert.IsFalse(CharacterCreationFinalizationProjector.TryProject(original with { Document = document },
                out _, out _, out _, out _, out _, out _, out _, policy, cash));
        }
    }

    [TestMethod]
    public void Finalization_keeps_confirmed_step_history_while_consuming_only_pending_drafts()
    {
        using ReadyContext context = ReadyContext.Create(includeGearReview: true, includeNonEmptyPurchases: true);
        WorkspaceStoredDocument before = context.Store.Get(context.WorkspaceId).Value!;
        WorkspaceDocumentAuxiliaryState prior = before.Document.AuxiliaryState;
        Assert.IsNotEmpty(prior.CharacterCreationSkillsReceipts!);
        Assert.IsNotEmpty(prior.CharacterCreationQualitiesReceipts!);
        Assert.IsNotEmpty(prior.CharacterCreationResourcesReceipts!);
        Assert.IsNotEmpty(prior.CharacterCreationGearReceipts!);

        var state = AssertAvailable(context.Finalizer.Load(new(context.WorkspaceId)));
        var review = AssertAvailable(context.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }));
        var result = context.Finalizer.Confirm(new(state.Binding, review.PreviewDigest,
            review.Plan!.PlanDigest, "keep-confirmed-step-history", ExplicitlyConfirmed: true) { StartingCash = review.Plan.StartingCash });
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, result.Outcome,
            string.Join(",", result.Blockers));
        using ReadyContext cold = context.Restart();
        WorkspaceStoredDocument after = cold.Store.Get(context.WorkspaceId).Value!;
        var actual = after.Document.AuxiliaryState;
        Assert.IsNotNull(actual.CharacterCreationFinalizationArchive);
        Assert.IsFalse(actual.IsEmpty);
        Assert.IsFalse(after.Document.Content.Contains(nameof(CharacterCreationFinalizationArchive), StringComparison.Ordinal),
            "Build history stays in workspace storage, never in the downloadable runner XML.");
        Assert.AreEqual(before.Document.AuxiliaryStateDigest,
            WorkspaceDocumentAuxiliaryStateDigest.Compute(actual.CharacterCreationFinalizationArchive.State),
            "Finishing Creation must not erase the user's confirmed step history.");
        Assert.IsNull(actual.CharacterCreationBootstrapBinding);
        Assert.IsNull(actual.CharacterCreationPrerequisiteDraft);
        Assert.IsNull(actual.CharacterCreationAttributesDraft);
        Assert.IsNull(actual.CharacterCreationSkillsDraft);
        Assert.IsNull(actual.CharacterCreationSkillsReceipts);
        Assert.IsNull(actual.CharacterCreationGearDraft);
        Assert.IsNull(actual.CharacterCreationGearReceipts);
        Assert.AreEqual(before.ContentRevision + 1, after.ContentRevision);
        Assert.AreEqual(after.ContentRevision, after.SavedRevision);
        Assert.AreEqual(result.Value!.ReceiptDigest,
            cold.Finalizer.LookupReceipt(new(context.WorkspaceId, "keep-confirmed-step-history")).Value!.ReceiptDigest);
        Assert.HasCount(4, context.ReplayChecks);
        foreach (var verifyReplay in context.ReplayChecks)
            verifyReplay(cold.Store);
        Assert.AreEqual(after.ContentRevision, cold.Store.Get(context.WorkspaceId).Value!.ContentRevision,
            "Recovering a confirmed Creation step in Career must never apply it again.");

        Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidTransition(
            context.WorkspaceId, before.ContentRevision, before.SavedRevision, after.ContentRevision,
            before.Document, after.Document));
        foreach (var changed in new[]
        {
            new WorkspaceDocumentAuxiliaryState(CharacterCreationFinalizationReceipts: actual.CharacterCreationFinalizationReceipts),
            actual with { CharacterCreationFinalizationArchive = null },
            actual with { CharacterCreationFinalizationArchive = new(prior with { CharacterCreationGearReceipts = null }) },
            actual with { CharacterCreationFinalizationArchive = new(prior with { CharacterCreationGearReceipts = [] }) },
            actual with { CharacterCreationFinalizationArchive = new(prior with { CharacterCreationResourcesReceipts = null }) },
            actual with { CharacterCreationFinalizationArchive = new(prior with { CharacterCreationSkillsReceipts = null }) },
            actual with { CharacterCreationFinalizationArchive = new(prior with { CharacterCreationQualitiesReceipts = null }) },
            actual with { CharacterCreationFinalizationArchive = new(prior with { CharacterCreationFinalizationArchive = new(prior) }) },
            actual with { CharacterCreationFinalizationArchive = new(prior with { CharacterCreationFinalizationReceipts = actual.CharacterCreationFinalizationReceipts }) },
            actual with { CharacterCreationFinalizationArchive = new(null!) },
            actual with { CharacterCreationAttributesDraft = prior.CharacterCreationAttributesDraft },
            actual with { CharacterCreationBootstrapBinding = prior.CharacterCreationBootstrapBinding }
        })
        {
            Assert.IsFalse(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidTransition(
                context.WorkspaceId, before.ContentRevision, before.SavedRevision, after.ContentRevision,
                before.Document, after.Document with { State = after.Document.State with { AuxiliaryState = changed } }),
                "The store boundary must reject dropped history or retained pending selections.");
            var mutation = ((IWorkspaceAuxiliaryStateAtomicCommitCapability)cold.Store)
                .ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(context.WorkspaceId,
                    after.ContentRevision, after.Document.AuxiliaryStateDigest,
                    after.Document with { State = after.Document.State with { AuxiliaryState = changed } });
            Assert.IsFalse(mutation.Success,
                "A later generic write must not strip, replace or reactivate completed Creation history.");
            var unchanged = new FileWorkspaceStore(context.Directory).Get(context.WorkspaceId).Value!;
            Assert.AreEqual(after.ContentRevision, unchanged.ContentRevision);
            Assert.AreEqual(after.Document.AuxiliaryStateDigest, unchanged.Document.AuxiliaryStateDigest);
        }
    }

    [TestMethod]
    public void Finalization_archive_is_optional_for_legacy_state_but_never_accepts_nesting()
    {
        var empty = WorkspaceDocumentAuxiliaryState.Empty;
        Assert.IsTrue(empty.IsEmpty);
        Assert.AreEqual("{\"CharacterCreationFoundationDraft\":null,\"IsEmpty\":true}",
            System.Text.Json.JsonSerializer.Serialize(empty),
            "Adding optional build history must not change any pre-existing empty-state bytes.");
        Assert.IsFalse((empty with { CharacterCreationFinalizationArchive = new(empty) }).IsEmpty);
        Assert.IsFalse(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidArchive(
            new("unfinalized"), 1, new(empty), null));
        Assert.IsFalse(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidArchive(
            new("nested"), 1, new(empty with { CharacterCreationFinalizationArchive = new(empty) }), []));
        Assert.IsFalse(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidArchive(
            new("null-entry"), 1, new(empty), [null!]));
        Assert.IsFalse(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidLedger(
            new("null-receipt"), 1, [new("", "", null!)]));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void Actual_priority_creation_reopens_with_usable_reputation_and_preserves_finalization_receipts(
        bool includePurchases, bool olderDraft)
    {
        using ReadyContext context = ReadyContext.Create(includeGearReview: true, includeNonEmptyPurchases: includePurchases,
            beforeDrafts: olderDraft ? root =>
            {
                foreach (string field in CareerBaselineFields) root.Elements(field).Remove();
            } : null);
        var original = context.Store.Get(context.WorkspaceId).Value!;
        var state = AssertAvailable(context.Finalizer.Load(new(context.WorkspaceId)));
        var review = AssertAvailable(context.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }));
        Assert.AreEqual(original.Document.Content, context.Store.Get(context.WorkspaceId).Value!.Document.Content,
            "Reading or previewing an older draft must not initialize persisted state.");
        var initialization = review.OrderedDeltas.Where(delta => delta.DeltaId.StartsWith("career-initialization:", StringComparison.Ordinal)).ToArray();
        Assert.HasCount(olderDraft ? 7 : 0, initialization);
        foreach (var delta in initialization)
        {
            Assert.IsNull(delta.BeforeValue);
            Assert.AreEqual(0m, delta.KarmaCost);
            Assert.AreEqual(0m, delta.NuyenCost);
            Assert.AreEqual(CareerBaselineFields.Take(4).Contains(delta.TargetId) ? "0" : "", delta.AfterValue);
        }
        const string finalizeKey = "creation-to-local-reputation";
        var finalized = context.Finalizer.Confirm(new(state.Binding, review.PreviewDigest,
            review.Plan!.PlanDigest, finalizeKey, ExplicitlyConfirmed: true) { StartingCash = review.Plan.StartingCash });
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, finalized.Outcome,
            string.Join(",", finalized.Blockers));
        using ReadyContext reopened = context.Restart();
        var before = reopened.Store.Get(reopened.WorkspaceId).Value!;
        var reputation = new WorkspaceCharacterCareerReputationService(reopened.Store, reopened.Resolver);
        var read = reputation.Read(reopened.WorkspaceId);
        Assert.AreEqual(CharacterCareerReputationOutcome.Available, read.Outcome,
            "Actual Bootstrap + confirmed drafts + finalization produced unusable Career input: " + read.Error);
        Assert.IsNotNull(read.Snapshot);
        Assert.AreEqual(0, read.Snapshot.Reputation.Inputs.StreetCred);
        Assert.AreEqual(0, read.Snapshot.Reputation.Inputs.Notoriety);
        Assert.AreEqual(0, read.Snapshot.Reputation.Inputs.PublicAwareness);
        Assert.AreEqual(0, read.Snapshot.Reputation.Inputs.BurntStreetCred);
        Assert.AreEqual(0, read.Snapshot.Reputation.Inputs.CareerKarma);
        var request = new CharacterCareerReputationRequest(reopened.WorkspaceId, Guid.NewGuid(),
            CharacterCareerReputationOperation.AdjustManualAwards, new(1, null, null), "First local Career reputation decision");
        var preview = reputation.Preview(request);
        Assert.AreEqual(CharacterCareerReputationOutcome.Available, preview.Outcome, preview.Error);
        Assert.IsNotNull(preview.Preview);
        Assert.AreEqual(before.Document.Content, reopened.Store.Get(reopened.WorkspaceId).Value!.Document.Content);
        var command = preview.Preview.Command with { ExplicitlyConfirmed = true };
        var applied = reputation.Commit(command);
        Assert.AreEqual(CharacterCareerReputationOutcome.Applied, applied.Outcome, applied.Error);
        var after = reopened.Store.Get(reopened.WorkspaceId).Value!;
        Assert.AreEqual(before.ContentRevision + 1, after.ContentRevision);
        Assert.AreEqual(after.ContentRevision, after.SavedRevision);
        Assert.HasCount(1, after.Document.AuxiliaryState.CharacterCreationFinalizationReceipts!);
        Assert.HasCount(1, after.Document.AuxiliaryState.CharacterCareerReputationReceipts!);
        Assert.IsNotNull(before.Document.AuxiliaryState.CharacterCreationFinalizationArchive);
        Assert.AreEqual(original.Document.AuxiliaryStateDigest,
            WorkspaceDocumentAuxiliaryStateDigest.Compute(after.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.State));
        var beforeXml = XDocument.Parse(before.Document.Content).Root!;
        var afterXml = XDocument.Parse(after.Document.Content).Root!;
        foreach (string field in new[] { "karma", "nuyen", "settings", "qualities", "gears", "improvements", "expenses" })
            Assert.IsTrue(XNode.DeepEquals(beforeXml.Element(field), afterXml.Element(field)),
                "Reputation changed another finalized domain: " + field);
        var cold = new WorkspaceCharacterCareerReputationService(new FileWorkspaceStore(context.Directory), reopened.Resolver);
        Assert.AreEqual(1, cold.Read(reopened.WorkspaceId).Snapshot!.Reputation.Inputs.StreetCred);
        Assert.AreEqual(CharacterCareerReputationOutcome.Replayed, cold.Commit(command).Outcome);
        var recoveredFinalization = reopened.Finalizer.LookupReceipt(new(reopened.WorkspaceId, finalizeKey));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, recoveredFinalization.Outcome);
        Assert.AreEqual(finalized.Value!.ReceiptDigest, recoveredFinalization.Value!.ReceiptDigest);
        Assert.AreEqual(after.ContentRevision, reopened.Store.Get(reopened.WorkspaceId).Value!.ContentRevision);

        // A real first After Run grant must also work on this created runner,
        // and earned Career Karma must not include leftover Creation Karma.
        var rewards = new WorkspaceCharacterAfterRunRewardService(new FileWorkspaceStore(context.Directory));
        var rewardRead = rewards.Read(reopened.WorkspaceId);
        Assert.AreEqual(CharacterAfterRunRewardOutcome.Available, rewardRead.Outcome, rewardRead.Error);
        Assert.IsEmpty(rewardRead.Snapshot!.Expenses);
        var rewardPreview = rewards.Preview(new(reopened.WorkspaceId, Guid.NewGuid(), Guid.NewGuid(),
            8, 12500, new DateTime(2078, 9, 7, 18, 0, 0), "First locally recorded run"));
        Assert.AreEqual(CharacterAfterRunRewardOutcome.Available, rewardPreview.Outcome, rewardPreview.Error);
        Assert.AreEqual(review.Plan.KarmaRemaining + 8, rewardPreview.Preview!.KarmaAfter);
        Assert.AreEqual(review.Plan.NuyenRemaining + 12500, rewardPreview.Preview.NuyenAfter);
        var rewardCommand = rewardPreview.Preview.Command with { ExplicitlyConfirmed = true };
        var rewardCommit = rewards.Commit(rewardCommand);
        Assert.AreEqual(CharacterAfterRunRewardOutcome.Applied, rewardCommit.Outcome, rewardCommit.Error);
        var afterRun = new FileWorkspaceStore(context.Directory).Get(reopened.WorkspaceId).Value!;
        Assert.AreEqual(original.Document.AuxiliaryStateDigest,
            WorkspaceDocumentAuxiliaryStateDigest.Compute(afterRun.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.State));
        Assert.AreEqual(after.ContentRevision + 1, afterRun.ContentRevision);
        Assert.AreEqual(8, cold.Read(reopened.WorkspaceId).Snapshot!.Reputation.Inputs.CareerKarma);
        Assert.AreEqual(1, cold.Read(reopened.WorkspaceId).Snapshot!.Reputation.Inputs.StreetCred);
        Assert.AreEqual(CharacterCareerReputationOutcome.Replayed, cold.Commit(command).Outcome);
        Assert.AreEqual(CharacterAfterRunRewardOutcome.Replayed, rewards.Commit(rewardCommand).Outcome);
        Assert.AreEqual(finalized.Value.ReceiptDigest,
            reopened.Finalizer.LookupReceipt(new(reopened.WorkspaceId, finalizeKey)).Value!.ReceiptDigest);
        Assert.AreEqual(afterRun.ContentRevision, reopened.Store.Get(reopened.WorkspaceId).Value!.ContentRevision);
    }

    private static readonly string[] CareerBaselineFields =
        ["streetcred", "notoriety", "publicawareness", "burntstreetcred", "expenses", "improvements", "contacts"];

    [TestMethod]
    public void Malformed_persisted_career_value_blocks_review_and_confirm_without_writing()
    {
        using ReadyContext context = ReadyContext.Create(includeGearReview: true,
            beforeDrafts: root => root.SetElementValue("streetcred", "invalid"));
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var loaded = context.Finalizer.Load(new(context.WorkspaceId));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Blocked, loaded.Outcome);
        Assert.IsNotNull(loaded.Value);
        Assert.IsFalse(loaded.Value.CanReview);
        CollectionAssert.Contains(loaded.Blockers.ToList(), CharacterCreationFinalizationBlockers.DraftAuthorityInvalid);
        var review = context.Finalizer.Review(new(loaded.Value.Binding) { StartingCash = FixtureCashChoice(context) });
        Assert.IsNotNull(review.Value);
        Assert.IsFalse(review.Value.CanConfirm);
        Assert.IsNull(review.Value.Plan);
        var confirmed = context.Finalizer.Confirm(new(loaded.Value.Binding, review.Value.PreviewDigest,
            CharacterCreationFinalizationDigest.ComputeUtf8("no-valid-career-plan"),
            "malformed-career-must-not-finalize", ExplicitlyConfirmed: true));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Blocked, confirmed.Outcome);
        Assert.IsNull(confirmed.Value);
        var after = new FileWorkspaceStore(context.Directory).Get(context.WorkspaceId).Value!;
        Assert.AreEqual(before.Document.Content, after.Document.Content);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, after.Document.AuxiliaryStateDigest);
        Assert.AreEqual(before.ContentRevision, after.ContentRevision);
        Assert.AreEqual(before.SavedRevision, after.SavedRevision);
    }

    [TestMethod]
    public void Finalization_preserves_present_manual_reputation_and_career_history()
    {
        using ReadyContext context = ReadyContext.Create(includeGearReview: true, beforeDrafts: root =>
        {
            foreach ((string field, int value) in new[]
                     { ("streetcred", 3), ("notoriety", 4), ("publicawareness", 5), ("burntstreetcred", 2) })
                root.SetElementValue(field, value);
            root.Element("expenses")!.Add(XElement.Parse(
                "<expense><guid>11111111-1111-4111-8111-111111111111</guid><date>2078-09-07T18:00:00</date>"
                + "<type>Karma</type><amount>20</amount><refund>False</refund><forcecareervisible>False</forcecareervisible></expense>"));
            root.Element("contacts")!.Add(XElement.Parse("<contact><name>Existing contact</name></contact>"));
        });
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var state = AssertAvailable(context.Finalizer.Load(new(context.WorkspaceId)));
        var review = AssertAvailable(context.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }));
        var result = context.Finalizer.Confirm(new(state.Binding, review.PreviewDigest,
            review.Plan!.PlanDigest, "preserve-career-inputs", ExplicitlyConfirmed: true) { StartingCash = review.Plan.StartingCash });
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, result.Outcome, string.Join(",", result.Blockers));
        var after = context.Store.Get(context.WorkspaceId).Value!;
        var beforeRoot = XDocument.Parse(before.Document.Content).Root!;
        var afterRoot = XDocument.Parse(after.Document.Content).Root!;
        foreach (string field in CareerBaselineFields)
            Assert.IsTrue(XNode.DeepEquals(beforeRoot.Element(field), afterRoot.Element(field)), field);
        var read = new WorkspaceCharacterCareerReputationService(new FileWorkspaceStore(context.Directory), context.Resolver)
            .Read(context.WorkspaceId);
        Assert.AreEqual(CharacterCareerReputationOutcome.Available, read.Outcome, read.Error);
        Assert.AreEqual(20, read.Snapshot!.Reputation.Inputs.CareerKarma);
        Assert.AreEqual(0, read.Snapshot.Reputation.Inputs.NotorietyImprovement);
        Assert.AreEqual(3, read.Snapshot.Reputation.Inputs.StreetCred);
        Assert.AreEqual(2, read.Snapshot.Reputation.Inputs.BurntStreetCred);
    }

    [TestMethod]
    public void Projection_preserves_existing_effect_rows_when_adding_confirmed_quality_effects()
    {
        using ReadyContext context = ReadyContext.Create(includeGearReview: true, includeNonEmptyPurchases: true);
        var saved = context.Store.Get(context.WorkspaceId).Value!;
        var root = XDocument.Parse(saved.Document.Content).Root!;
        var existing = XElement.Parse("<improvement><improvementttype>Notoriety</improvementttype><val>2</val><enabled>1</enabled></improvement>");
        root.Element("improvements")!.Add(existing);
        // Projector preservation only. An imported nonempty effect graph before
        // attribute allocation is deliberately rejected by the Creation service;
        // this test must not claim that unsupported full-service route works.
        var projectedInput = saved with { Document = WithCharacterXml(saved.Document, root) };
        Assert.IsTrue(CharacterCreationFinalizationProjector.TryProject(projectedInput,
            out string xml, out _, out _, out _, out _, out _, out var blockers, ResolveCarryoverPolicy(context), FixtureCashAuthority(context)), string.Join(",", blockers));
        var output = XDocument.Parse(xml).Root!.Element("improvements")!;
        Assert.HasCount(1, output.Elements().Where(row => XNode.DeepEquals(existing, row)).ToArray());
        Assert.AreEqual(saved.Document.Content, context.Store.Get(context.WorkspaceId).Value!.Document.Content);
    }

    [TestMethod]
    public void Malformed_present_career_inputs_fail_projection_without_repair_or_output()
    {
        using ReadyContext context = ReadyContext.Create(includeGearReview: true);
        var stored = context.Store.Get(context.WorkspaceId).Value!;
        string[] invalidNodes =
        [
            "<streetcred />", "<streetcred> 0</streetcred>", "<streetcred>1.5</streetcred>",
            "<streetcred><value>0</value></streetcred>", "<streetcred extra='0'>0</streetcred>",
            "<streetcred>2147483648</streetcred>", "<burntstreetcred>-1</burntstreetcred>",
            "<expenses>lost history</expenses>", "<expenses><wrong /></expenses>",
            "<expenses><expense><type>Karma</type><amount>bad</amount></expense></expenses>",
            "<expenses><expense><type>Karma</type><amount>2147483648</amount></expense></expenses>",
            "<improvements><improvement><improvementttype>Notoriety</improvementttype><val>bad</val></improvement></improvements>",
            "<contacts>lost contact</contacts>", "<contacts><wrong /></contacts>"
        ];
        foreach (string invalid in invalidNodes)
        {
            XElement root = XDocument.Parse(stored.Document.Content).Root!;
            XElement replacement = XElement.Parse(invalid);
            root.Element(replacement.Name)!.ReplaceWith(replacement);
            AssertInvalidCareerProjection(stored, root, invalid, ResolveCarryoverPolicy(context), FixtureCashAuthority(context));
        }
        foreach (string field in CareerBaselineFields)
        {
            XElement root = XDocument.Parse(stored.Document.Content).Root!;
            root.Add(new XElement(root.Element(field)!));
            AssertInvalidCareerProjection(stored, root, "duplicate " + field, ResolveCarryoverPolicy(context), FixtureCashAuthority(context));
            root = XDocument.Parse(stored.Document.Content).Root!;
            root.Element(field)!.Name = XName.Get(field, "urn:foreign");
            AssertInvalidCareerProjection(stored, root, "foreign namespace " + field, ResolveCarryoverPolicy(context), FixtureCashAuthority(context));
        }
        Assert.AreEqual(stored.Document.Content, context.Store.Get(context.WorkspaceId).Value!.Document.Content);
        Assert.AreEqual(stored.ContentRevision, context.Store.Get(context.WorkspaceId).Value!.ContentRevision);
    }

    private static void AssertInvalidCareerProjection(WorkspaceStoredDocument stored, XElement root, string reason,
        CharacterCreationKarmaCarryoverPolicy policy, CharacterCreationFinalizationStartingCash cash)
    {
        var changed = stored with { Document = WithCharacterXml(stored.Document, root) };
        Assert.IsFalse(CharacterCreationFinalizationProjector.TryProject(changed,
            out string xml, out var deltas, out var anchors, out _, out _, out _, out var blockers, policy, cash), reason);
        Assert.AreEqual("", xml, reason);
        Assert.IsEmpty(deltas, reason);
        Assert.IsEmpty(anchors, reason);
        CollectionAssert.Contains(blockers, CharacterCreationFinalizationBlockers.DraftAuthorityInvalid, reason);
    }

    private static WorkspaceDocument WithCharacterXml(WorkspaceDocument document, XElement root)
        => document with { State = document.State with { Payload = root.ToString(SaveOptions.DisableFormatting) } };

    [TestMethod]
    [DataRow("Human")]
    [DataRow("Elf")]
    public void Priority_projection_cannot_discard_a_life_module_foundation(string metatype)
    {
        using ReadyContext context = ReadyContext.Create(includeGearReview: true);
        WorkspaceStoredDocument original = context.Store.Get(context.WorkspaceId).Value!;
        Assert.IsTrue(CharacterCreationFinalizationProjector.TryProject(
            original, out _, out _, out _, out _, out _, out _, out _, ResolveCarryoverPolicy(context), FixtureCashAuthority(context)));
        WorkspaceStoredDocument mixed = WithPendingFoundation(original, metatype);
        string beforeDigest = mixed.Document.AuxiliaryStateDigest;

        bool projected = CharacterCreationFinalizationProjector.TryProject(
            mixed, out string xml, out var deltas, out var anchors,
            out _, out _, out _, out string[] blockers, ResolveCarryoverPolicy(context), FixtureCashAuthority(context));

        Assert.IsFalse(projected,
            "A stale cross-method draft is not permission to discard or grant Life Module effects.");
        CollectionAssert.Contains(blockers, "creation-finalization-foundation-draft-not-applicable");
        Assert.AreEqual(string.Empty, xml);
        Assert.IsEmpty(deltas);
        Assert.IsEmpty(anchors);
        Assert.AreEqual(beforeDigest, mixed.Document.AuxiliaryStateDigest);
        Assert.AreEqual(original.ContentRevision, context.Store.Get(context.WorkspaceId).Value!.ContentRevision);
    }

    [TestMethod]
    public void Cross_method_foundation_blocks_review_and_confirmation_without_a_write()
    {
        using ReadyContext context = ReadyContext.Create(includeGearReview: true);
        WorkspaceStoredDocument before = context.Store.Get(context.WorkspaceId).Value!;
        var observedStore = new CommitThenReportUnavailableStore(context.Store)
        {
            ReadTransform = workspace => WithPendingFoundation(workspace, "Human")
        };
        ICharacterCreationFinalizationService finalizer = ReadyContext.BuildFinalizer(
            observedStore, context.Queries, context.Resolver);
        CharacterCreationFinalizationResult<CharacterCreationFinalizationState> loaded =
            finalizer.Load(new(context.WorkspaceId));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Blocked, loaded.Outcome);
        Assert.IsNotNull(loaded.Value);
        Assert.IsFalse(loaded.Value.CanReview);
        CollectionAssert.Contains(loaded.Blockers.ToList(),
            "creation-finalization-foundation-draft-not-applicable");
        CharacterCreationFinalizationResult<CharacterCreationFinalizationReview> review =
            finalizer.Review(new(loaded.Value.Binding) { StartingCash = FixtureCashChoice(context) });
        Assert.IsNotNull(review.Value);
        Assert.IsFalse(review.Value.CanConfirm);
        Assert.IsNull(review.Value.Plan);

        CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt> confirmation =
            finalizer.Confirm(new(
                loaded.Value.Binding,
                review.Value.PreviewDigest,
                CharacterCreationFinalizationDigest.ComputeUtf8("no-projectable-plan"),
                "cross-method-foundation-must-not-finalize",
                ExplicitlyConfirmed: true));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Blocked, confirmation.Outcome);
        Assert.IsNull(confirmation.Value);
        Assert.AreEqual(0, observedStore.AtomicCommitCount);
        WorkspaceStoredDocument after = context.Store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(before.ContentRevision, after.ContentRevision);
        Assert.AreEqual(before.Document.Content, after.Document.Content);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, after.Document.AuxiliaryStateDigest);
    }

    private static WorkspaceStoredDocument WithPendingFoundation(
        WorkspaceStoredDocument workspace, string metatype)
    {
        // This is deliberately a stale/mixed-method input, not a claim that the
        // Foundation service lets a normal Priority user confirm a Life Module.
        var draft = new CharacterCreationFoundationDraftLedger(
            CharacterCreationFoundationSchemas.DraftLedgerV1,
            workspace.Id,
            DraftRevision: 1,
            BaseContentRevision: workspace.ContentRevision - 1,
            CharacterCreationFinalizationProjector.ComputeRawCharacterXmlDigest(workspace.Document.Content),
            CharacterCreationFinalizationDigest.ComputeUtf8("life-module-source-test"),
            metatype,
            new CharacterCreationFoundationSelection("nationality-test", null),
            [], [], new Dictionary<string, string>(), ["source:life-module-test"],
            CharacterCreationFoundationDraftStatuses.PendingFinalization,
            CharacterEffectsApplied: false,
            DraftDigest: string.Empty);
        draft = draft with { DraftDigest = CharacterCreationFoundationDraftLedgerIntegrity.ComputeDigest(draft) };
        return workspace with
        {
            Document = workspace.Document with
            {
                State = workspace.Document.State with
                {
                    AuxiliaryState = workspace.Document.AuxiliaryState with
                    {
                        CharacterCreationFoundationDraft = draft
                    }
                }
            }
        };
    }

    [TestMethod]
    public void Priority_projection_cannot_discard_accepted_life_module_history()
    {
        using ReadyContext context = ReadyContext.Create(includeGearReview: true);
        WorkspaceStoredDocument mixed = PersistAcceptedLifeModuleHistoryWithoutFoundation(context);
        IReadOnlyList<LifeModuleDecisionAcceptance> history = mixed.Document.AuxiliaryState
            .LifeModuleDecisionAcceptances!;
        Assert.IsTrue(LifeModuleDecisionAcceptanceIntegrity.TryValidateLedger(
            mixed.Id,
            mixed.ContentRevision,
            history),
            "The regression input must be valid accepted history, not malformed foreign data.");

        bool projected = CharacterCreationFinalizationProjector.TryProject(
            mixed, out string xml, out var deltas, out var anchors,
            out _, out _, out _, out string[] blockers, ResolveCarryoverPolicy(context), FixtureCashAuthority(context));

        Assert.IsFalse(projected);
        CollectionAssert.Contains(blockers,
            CharacterCreationFinalizationBlockers.LifeModuleDecisionHistoryNotApplicable);
        Assert.AreEqual(string.Empty, xml);
        Assert.IsEmpty(deltas);
        Assert.IsEmpty(anchors);
    }

    [TestMethod]
    public void Accepted_life_module_history_blocks_review_and_confirmation_without_a_write()
    {
        using ReadyContext context = ReadyContext.Create(includeGearReview: true);
        WorkspaceStoredDocument before = PersistAcceptedLifeModuleHistoryWithoutFoundation(context);
        var observedStore = new CommitThenReportUnavailableStore(context.Store);
        ICharacterCreationFinalizationService finalizer = ReadyContext.BuildFinalizer(
            observedStore, context.Queries, context.Resolver);

        CharacterCreationFinalizationResult<CharacterCreationFinalizationState> loaded =
            finalizer.Load(new(before.Id));
        Assert.IsNotNull(loaded.Value);
        CharacterCreationFinalizationResult<CharacterCreationFinalizationReview> review =
            finalizer.Review(new(loaded.Value.Binding) { StartingCash = FixtureCashChoice(context) });
        Assert.IsNotNull(review.Value);
        CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt> confirmation =
            finalizer.Confirm(new(
                loaded.Value.Binding,
                review.Value.PreviewDigest,
                review.Value.Plan?.PlanDigest
                ?? CharacterCreationFinalizationDigest.ComputeUtf8("no-projectable-plan"),
                "accepted-life-module-history-must-not-finalize",
                ExplicitlyConfirmed: true));

        WorkspaceStoredDocument after = context.Store.Get(before.Id).Value!;
        Assert.IsNotNull(after.Document.AuxiliaryState.LifeModuleDecisionAcceptances,
            "Priority finalization must not erase accepted Life Module history.");
        Assert.HasCount(1, after.Document.AuxiliaryState.LifeModuleDecisionAcceptances);
        Assert.AreEqual(0, observedStore.AtomicCommitCount);
        Assert.AreEqual(before.ContentRevision, after.ContentRevision);
        Assert.AreEqual(before.SavedRevision, after.SavedRevision);
        Assert.AreEqual(before.Document.Content, after.Document.Content);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, after.Document.AuxiliaryStateDigest);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Blocked, loaded.Outcome);
        Assert.IsFalse(loaded.Value.CanReview);
        CollectionAssert.Contains(loaded.Blockers.ToList(),
            CharacterCreationFinalizationBlockers.LifeModuleDecisionHistoryNotApplicable);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Blocked, review.Outcome);
        Assert.IsFalse(review.Value.CanConfirm);
        Assert.IsNull(review.Value.Plan);
        CollectionAssert.Contains(review.Blockers.ToList(),
            CharacterCreationFinalizationBlockers.LifeModuleDecisionHistoryNotApplicable);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Blocked, confirmation.Outcome);
        Assert.IsNull(confirmation.Value);
        CollectionAssert.Contains(confirmation.Blockers.ToList(),
            CharacterCreationFinalizationBlockers.LifeModuleDecisionHistoryNotApplicable);
    }

    private static WorkspaceStoredDocument PersistAcceptedLifeModuleHistoryWithoutFoundation(
        ReadyContext context)
    {
        WorkspaceStoredDocument current = context.Store.Get(context.WorkspaceId).Value!;
        CharacterCreationFoundationDraftLedger foundation = PendingFoundationForTransition(current);
        LifeModuleDecisionAcceptance acceptance = AcceptedLifeModuleHistory(
            current.Id,
            current.ContentRevision);
        WorkspaceDocument withHistory = current.Document with
        {
            State = current.Document.State with
            {
                AuxiliaryState = current.Document.AuxiliaryState with
                {
                    CharacterCreationFoundationDraft = foundation,
                    LifeModuleDecisionAcceptances = [acceptance]
                }
            }
        };
        WorkspaceStoreMutationResult accepted = context.Store
            .ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(
                current.Id,
                current.ContentRevision,
                current.Document.AuxiliaryStateDigest,
                withHistory);
        Assert.IsTrue(accepted.Success, accepted.Error);

        WorkspaceStoredDocument persisted = context.Store.Get(current.Id).Value!;
        WorkspaceDocument withoutFoundation = persisted.Document with
        {
            State = persisted.Document.State with
            {
                AuxiliaryState = persisted.Document.AuxiliaryState with
                {
                    CharacterCreationFoundationDraft = null
                }
            }
        };
        WorkspaceStoreMutationResult cleared = context.Store
            .ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(
                persisted.Id,
                persisted.ContentRevision,
                persisted.Document.AuxiliaryStateDigest,
                withoutFoundation);
        Assert.IsTrue(cleared.Success, cleared.Error);

        WorkspaceStoredDocument result = context.Store.Get(current.Id).Value!;
        Assert.IsNull(result.Document.AuxiliaryState.CharacterCreationFoundationDraft);
        return result;
    }

    private static CharacterCreationFoundationDraftLedger PendingFoundationForTransition(
        WorkspaceStoredDocument workspace)
    {
        var draft = new CharacterCreationFoundationDraftLedger(
            CharacterCreationFoundationSchemas.DraftLedgerV1,
            workspace.Id,
            DraftRevision: 1,
            BaseContentRevision: workspace.ContentRevision,
            CharacterCreationFinalizationProjector.ComputeRawCharacterXmlDigest(
                workspace.Document.Content),
            CharacterCreationFinalizationDigest.ComputeUtf8("life-module-source-transition-test"),
            "Human",
            new CharacterCreationFoundationSelection("nationality-transition-test", null),
            [], [], new Dictionary<string, string>(), ["source:life-module-transition-test"],
            CharacterCreationFoundationDraftStatuses.PendingFinalization,
            CharacterEffectsApplied: false,
            DraftDigest: string.Empty);
        return draft with
        {
            DraftDigest = CharacterCreationFoundationDraftLedgerIntegrity.ComputeDigest(draft)
        };
    }

    private static LifeModuleDecisionAcceptance AcceptedLifeModuleHistory(
        CharacterWorkspaceId workspaceId,
        long previousWorkspaceRevision)
    {
        const string decisionId = "accepted-life-module-decision";
        const string sourceAnchor = "lifemodules.xml#module:accepted-history-test";
        string Digest(string value) =>
            LifeModuleDecisionAcceptanceIntegrity.ComputeCanonicalDigest(value);
        var fact = new OriginCanonicalNarrativeFact(
            "accepted-life-module-fact",
            "accepted-life-module",
            "Accepted Life Module history.",
            decisionId,
            [sourceAnchor],
            string.Empty);
        fact = fact with
        {
            FactDigest = LifeModuleDecisionAcceptanceIntegrity.ComputeCanonicalDigest(
                fact with { FactDigest = string.Empty })
        };
        string contentDigest = Digest("accepted-life-module-content");
        string sourceDigest = Digest("accepted-life-module-source");
        string rulesDigest = Digest("accepted-life-module-rules");
        string runtimeDigest = Digest("accepted-life-module-runtime");
        string graphDigest = Digest("accepted-life-module-graph");
        string mechanicsDigest = Digest("accepted-life-module-mechanics");
        var terminal = new LifeModuleDecisionAuthorityStep(
            OriginDossierSchemas.DecisionAuthorityStepV1,
            RulesetDefaults.Sr5,
            workspaceId.Value,
            previousWorkspaceRevision + 1,
            "local-single-user",
            "runner-accepted-history",
            "Accepted History Runner",
            "en-US",
            "sr5-life-modules-foundation",
            "nationality-accepted",
            1,
            "turn-accepted-history",
            2,
            "Accepted Life Module history.",
            "Continue character creation.",
            [],
            [fact],
            [decisionId],
            Digest("accepted-life-module-previous-turn"),
            graphDigest,
            Digest("accepted-life-module-decision-step"),
            contentDigest,
            sourceDigest,
            rulesDigest,
            runtimeDigest,
            mechanicsDigest)
        {
            IsTerminal = true
        };
        var receipt = new LifeModuleAcceptedDecisionReceipt(
            OriginDossierSchemas.AcceptedDecisionReceiptV1,
            decisionId,
            "accepted-life-module-choice",
            Digest("accepted-life-module-command"),
            Digest("accepted-life-module-idempotency"),
            previousWorkspaceRevision,
            previousWorkspaceRevision + 1,
            Digest("accepted-life-module-previous-content"),
            contentDigest,
            sourceDigest,
            rulesDigest,
            runtimeDigest,
            Digest("accepted-life-module-previous-decision"),
            Digest("accepted-life-module-previous-mechanics"),
            graphDigest,
            mechanicsDigest,
            "Accepted Life Module history.",
            [fact],
            string.Empty);
        receipt = receipt with
        {
            ReceiptDigest = LifeModuleDecisionAcceptanceIntegrity.ComputeReceiptDigest(receipt)
        };
        return new LifeModuleDecisionAcceptance(receipt, terminal);
    }

    [TestMethod]
    public void Missing_required_step_and_partial_composite_write_fail_closed()
    {
        using ReadyContext context = ReadyContext.Create(includeGearReview: false);
        CharacterCreationFinalizationResult<CharacterCreationFinalizationState> missing =
            context.Finalizer.Load(new(context.WorkspaceId));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Blocked, missing.Outcome);
        CollectionAssert.Contains(
            missing.Blockers.ToList(),
            CharacterCreationFinalizationBlockers.GearDraftRequired);

        WorkspaceStoredDocument current = context.Store.Get(context.WorkspaceId).Value!;
        WorkspaceDocument partial = current.Document with
        {
            State = current.Document.State with
            {
                AuxiliaryState = current.Document.AuxiliaryState with
                {
                    CharacterCreationPrerequisiteDraft = null,
                    CharacterCreationAttributesDraft = null
                }
            }
        };
        WorkspaceStoreMutationResult rejected =
            ((IWorkspaceAuxiliaryStateAtomicCommitCapability)context.Store)
            .ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(
                context.WorkspaceId,
                current.ContentRevision,
                current.Document.AuxiliaryStateDigest,
                partial);
        Assert.IsFalse(rejected.Success, "A partial whole-build clear must never commit.");
        WorkspaceStoredDocument unchanged = context.Store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(current.ContentRevision, unchanged.ContentRevision);
        Assert.IsNotNull(unchanged.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft);
        Assert.IsNotNull(unchanged.Document.AuxiliaryState.CharacterCreationAttributesDraft);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Finalization_is_digest_bound_idempotent_restart_recoverable_and_reopens_in_career(string method)
    {
        using ReadyContext context = ReadyContext.Create(includeGearReview: true, buildMethod: method);
        CharacterCreationFinalizationState state = AssertAvailable(
            context.Finalizer.Load(new(context.WorkspaceId)));
        Assert.IsTrue(state.CanReview);
        Assert.IsTrue(state.Steps.All(static step => step.IsComplete));

        CharacterCreationFinalizationResult<CharacterCreationFinalizationReview> stale =
            context.Finalizer.Review(new(state.Binding with
            {
                ContentRevision = state.Binding.ContentRevision - 1
            }));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Conflict, stale.Outcome);
        CollectionAssert.Contains(
            stale.Blockers.ToList(),
            CharacterCreationFinalizationBlockers.StaleWorkspaceRevision);

        CharacterCreationFinalizationResult<CharacterCreationFinalizationReview> staleDigest =
            context.Finalizer.Review(new(state.Binding with
            {
                RawCharacterXmlDigest = CharacterCreationFinalizationDigest.ComputeUtf8("stale")
            }));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Conflict, staleDigest.Outcome);
        CollectionAssert.Contains(
            staleDigest.Blockers.ToList(),
            CharacterCreationFinalizationBlockers.StaleRawCharacterXmlDigest);

        CharacterCreationFinalizationReview review = AssertAvailable(
            context.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }));
        Assert.IsTrue(review.CanConfirm);
        Assert.IsNotNull(review.Plan);
        Assert.IsTrue(review.OrderedDeltas.Count > 3);
        Assert.IsTrue(review.OrderedDeltas.Select(static delta => delta.Order)
            .SequenceEqual(Enumerable.Range(1, review.OrderedDeltas.Count)));

        const string idempotencyKey = "finalize-priority-mundane-test-0001";
        CharacterCreationFinalizationConfirmRequest command = new(
            state.Binding,
            review.PreviewDigest,
            review.Plan!.PlanDigest,
            idempotencyKey,
            ExplicitlyConfirmed: true) { StartingCash = review.Plan.StartingCash };
        CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt> applied =
            context.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, applied.Outcome,
            string.Join(",", applied.Blockers));
        CharacterCreationFinalizationReceipt receipt = applied.Value!;
        Assert.IsTrue(receipt.CharacterCreated);
        Assert.IsTrue(receipt.RequiresFreshCareerReopen);
        Assert.AreEqual(receipt.ContentRevision, receipt.SavedRevision);

        CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt> duplicate =
            context.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, duplicate.Outcome);
        Assert.AreEqual(receipt.ReceiptDigest, duplicate.Value!.ReceiptDigest);

        CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt> conflicting =
            context.Finalizer.Confirm(command with
            {
                PlanDigest = CharacterCreationFinalizationDigest.ComputeUtf8("different-plan")
            });
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Conflict, conflicting.Outcome);
        CollectionAssert.Contains(
            conflicting.Blockers.ToList(),
            CharacterCreationFinalizationBlockers.IdempotencyConflict);

        ReadyContext restarted = context.Restart();
        using (restarted)
        {
            CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt> recovered =
                restarted.Finalizer.LookupReceipt(new(restarted.WorkspaceId, idempotencyKey));
            Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, recovered.Outcome);
            Assert.AreEqual(receipt.ReceiptDigest, recovered.Value!.ReceiptDigest);

            WorkspaceStoredDocument reopened = restarted.Store.Get(restarted.WorkspaceId).Value!;
            CharacterFileSummary summary = restarted.Queries.ParseSummary(
                new CharacterDocument(reopened.Document.Content));
            Assert.IsTrue(summary.Created, "A fresh process must reopen the finalized runner in Career.");
            Assert.AreEqual(method, summary.BuildMethod);
            Assert.AreEqual(receipt.ContentRevision, reopened.ContentRevision);
            Assert.AreEqual(receipt.SavedRevision, reopened.SavedRevision);
            Assert.IsNull(reopened.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft);
            Assert.IsNull(reopened.Document.AuxiliaryState.CharacterCreationGearDraft);
            Assert.HasCount(1,
                reopened.Document.AuxiliaryState.CharacterCreationFinalizationReceipts!);
        }
    }

    [TestMethod]
    public void Unknown_commit_outcome_recovers_the_exact_durable_receipt()
    {
        using ReadyContext context = ReadyContext.Create(includeGearReview: true);
        var ambiguousStore = new CommitThenReportUnavailableStore(context.Store);
        ICharacterCreationFinalizationService finalizer = ReadyContext.BuildFinalizer(
            ambiguousStore,
            context.Queries,
            context.Resolver);
        CharacterCreationFinalizationState state = AssertAvailable(finalizer.Load(new(context.WorkspaceId)));
        CharacterCreationFinalizationReview review = AssertAvailable(finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }));
        const string idempotencyKey = "finalize-priority-unknown-outcome-0001";

        CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt> recovered =
            finalizer.Confirm(new(
                state.Binding,
                review.PreviewDigest,
                review.Plan!.PlanDigest,
                idempotencyKey,
                ExplicitlyConfirmed: true) { StartingCash = review.Plan.StartingCash });

        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, recovered.Outcome);
        Assert.IsNotNull(recovered.Value);
        Assert.IsTrue(recovered.Value.CharacterCreated);
        Assert.AreEqual(1, ambiguousStore.AtomicCommitCount);
        CharacterFileSummary reopened = context.Queries.ParseSummary(new(
            context.Store.Get(context.WorkspaceId).Value!.Document.Content));
        Assert.IsTrue(reopened.Created);
    }

    [TestMethod]
    [DataRow(1, false, 5)]
    [DataRow(2, false, 10)]
    [DataRow(2, true, 13)]
    public void Quality_profile_cost_is_charged_once_and_retains_unscaled_BP_after_cold_finalization(
        int multiplier, bool doubleExcess, int expectedCost)
    {
        using ReadyContext context = ReadyContext.Create(true, includeNonEmptyPurchases: true,
            amendSettings: profile =>
            {
                profile.Element("karmacost")!.SetElementValue("karmaquality", multiplier);
                profile.SetElementValue("qualitykarmalimit", 7);
                profile.SetElementValue("exceedpositivequalities", true);
                profile.SetElementValue("exceedpositivequalitiescostdoubled", doubleExcess);
                if (!profile.Element("books")!.Elements("book").Any(book => book.Value == "RF"))
                    profile.Element("books")!.Add(new XElement("book", "RF"));
            }, qualityName: "Overclocker");
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var draft = before.Document.AuxiliaryState.CharacterCreationQualitiesDraft!;
        var attributes = before.Document.AuxiliaryState.CharacterCreationAttributesDraft!;
        Assert.AreEqual(5, draft.Selections.Single().KarmaCost);
        Assert.AreEqual(expectedCost, attributes.CreationKarmaTotal - attributes.CreationKarmaUsed - draft.KarmaRemaining);
        using ReadyContext coldDraft = context.Restart();
        var state = coldDraft.Finalizer.Load(new(context.WorkspaceId)).Value!;
        var review = coldDraft.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        Assert.AreEqual((decimal)expectedCost, review.OrderedDeltas
            .Where(item => item.Kind == CharacterCreationFinalizationDeltaKinds.Quality
                || item.TargetId == "qualities-karma-adjustment")
            .Sum(item => item.KarmaCost));
        var command = new CharacterCreationFinalizationConfirmRequest(state.Binding, review.PreviewDigest,
            review.Plan!.PlanDigest, "quality-profile-finalization", true) { StartingCash = review.Plan.StartingCash };
        var applied = coldDraft.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, applied.Outcome, string.Join(",", applied.Blockers));
        using ReadyContext reopened = context.Restart();
        var saved = reopened.Store.Get(context.WorkspaceId).Value!;
        var root = XElement.Parse(saved.Document.Content);
        Assert.AreEqual("5", root.Element("qualities")!.Element("quality")!.Element("bp")!.Value);
        Assert.AreEqual(Math.Min(draft.KarmaRemaining, ResolveCarryoverPolicy(coldDraft).MaximumKarma)
            .ToString(System.Globalization.CultureInfo.InvariantCulture), root.Element("karma")!.Value);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, reopened.Finalizer.Confirm(command).Outcome);
        Assert.AreEqual(saved.ContentRevision, reopened.Store.Get(context.WorkspaceId).Value!.ContentRevision);
        Assert.AreEqual(saved.Document.Content, reopened.Store.Get(context.WorkspaceId).Value!.Document.Content);
    }

    [TestMethod]
    public void Nonempty_quality_and_gear_are_source_bound_atomically_finalized_and_reopened()
    {
        using ReadyContext context = ReadyContext.Create(
            includeGearReview: true,
            includeNonEmptyPurchases: true);
        WorkspaceStoredDocument before = context.Store.Get(context.WorkspaceId).Value!;
        CharacterCreationQualitiesDraft qualityDraft = before.Document.AuxiliaryState
            .CharacterCreationQualitiesDraft!;
        CharacterCreationGearDraft gearDraft = before.Document.AuxiliaryState
            .CharacterCreationGearDraft!;
        Assert.HasCount(1, qualityDraft.Selections);
        Assert.HasCount(1, gearDraft.Lines);
        CharacterCreationQualitySelection selectedQuality = qualityDraft.Selections.Single();
        CharacterCreationGearLine selectedGear = gearDraft.Lines.Single();

        CharacterCreationFinalizationState state = AssertAvailable(
            context.Finalizer.Load(new(context.WorkspaceId)));
        CharacterCreationFinalizationReview review = AssertAvailable(
            context.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }));
        Assert.IsTrue(review.OrderedDeltas.Any(delta =>
            delta.Kind == CharacterCreationFinalizationDeltaKinds.Quality
            && delta.TargetId == selectedQuality.SourceId.ToString("D")));
        Assert.IsTrue(review.OrderedDeltas.Any(delta =>
            delta.Kind == CharacterCreationFinalizationDeltaKinds.Gear
            && delta.TargetId == selectedGear.SourceId.ToString("D")));

        CharacterCreationQualitySelection tamperedSelection = selectedQuality with
        {
            SourceNodeXml = selectedQuality.SourceNodeXml.Replace(
                selectedQuality.Name,
                selectedQuality.Name + " tampered",
                StringComparison.Ordinal)
        };
        WorkspaceStoredDocument tamperedWorkspace = before with
        {
            Document = before.Document with
            {
                State = before.Document.State with
                {
                    AuxiliaryState = before.Document.AuxiliaryState with
                    {
                        CharacterCreationQualitiesDraft = qualityDraft with
                        {
                            Selections = [tamperedSelection]
                        }
                    }
                }
            }
        };
        Assert.IsFalse(CharacterCreationFinalizationProjector.TryProject(
            tamperedWorkspace,
            out _, out _, out _, out _, out _, out _, out string[] tamperBlockers, ResolveCarryoverPolicy(context), FixtureCashAuthority(context)));
        CollectionAssert.Contains(
            tamperBlockers.ToList(),
            CharacterCreationFinalizationBlockers.DraftAuthorityInvalid);
        CharacterCreationGearLine tamperedGear = selectedGear with
        {
            SourceNodeXml = selectedGear.SourceNodeXml.Replace(
                selectedGear.Name,
                selectedGear.Name + " tampered",
                StringComparison.Ordinal)
        };
        WorkspaceStoredDocument gearTamperedWorkspace = before with
        {
            Document = before.Document with
            {
                State = before.Document.State with
                {
                    AuxiliaryState = before.Document.AuxiliaryState with
                    {
                        CharacterCreationGearDraft = gearDraft with
                        {
                            Lines = [tamperedGear],
                            FinalizationContribution = gearDraft.FinalizationContribution with
                            {
                                Lines = [tamperedGear]
                            }
                        }
                    }
                }
            }
        };
        Assert.IsFalse(CharacterCreationFinalizationProjector.TryProject(
            gearTamperedWorkspace,
            out _, out _, out _, out _, out _, out _, out string[] gearTamperBlockers, ResolveCarryoverPolicy(context), FixtureCashAuthority(context)));
        CollectionAssert.Contains(
            gearTamperBlockers.ToList(),
            CharacterCreationFinalizationBlockers.DraftAuthorityInvalid);

        const string key = "finalize-priority-nonempty-quality-gear-0001";
        CharacterCreationFinalizationConfirmRequest command = new(
            state.Binding,
            review.PreviewDigest,
            review.Plan!.PlanDigest,
            key,
            ExplicitlyConfirmed: true) { StartingCash = review.Plan.StartingCash };
        CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt> applied =
            context.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, applied.Outcome,
            string.Join(",", applied.Blockers));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed,
            context.Finalizer.Confirm(command).Outcome);

        using ReadyContext restarted = context.Restart();
        WorkspaceStoredDocument reopened = restarted.Store.Get(restarted.WorkspaceId).Value!;
        XDocument document = XDocument.Parse(reopened.Document.Content, LoadOptions.None);
        XElement root = document.Root!;
        XElement[] qualities = root.Element("qualities")!.Elements("quality").ToArray();
        XElement[] gears = root.Element("gears")!.Elements("gear").ToArray();
        Assert.HasCount(1, qualities);
        Assert.HasCount(1, gears);
        XElement quality = qualities.Single();
        XElement gear = gears.Single();
        Assert.AreEqual(selectedQuality.SourceId.ToString("D"), quality.Element("sourceid")!.Value);
        Assert.AreEqual(selectedQuality.Name, quality.Element("name")!.Value);
        Assert.IsNotNull(quality.Element("bonus"));
        Assert.IsNotNull(quality.Element("firstlevelbonus"));
        XElement[] qualityImprovements = (root.Element("improvements")
                ?.Elements("improvement") ?? Enumerable.Empty<XElement>())
            .Where(item => item.Element("sourcename")?.Value == quality.Element("guid")!.Value)
            .ToArray();
        Assert.IsTrue(qualityImprovements.Length <= 1);
        Assert.AreEqual(selectedGear.SourceId.ToString("D"), gear.Element("sourceid")!.Value);
        Assert.AreEqual(selectedGear.Name, gear.Element("name")!.Value);
        Assert.AreEqual(selectedGear.Quantity, int.Parse(gear.Element("qty")!.Value));
        Assert.IsNotNull(gear.Element("children"));
        Assert.IsNotNull(gear.Element("wirelessbonus"));
        Assert.IsTrue(restarted.Queries.ParseSummary(new(reopened.Document.Content)).Created);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed,
            restarted.Finalizer.LookupReceipt(new(restarted.WorkspaceId, key)).Outcome);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Original_arm_limited_quality_survives_draft_restart_and_exact_once_career_finalization(string method)
    {
        using ReadyContext context = ReadyContext.Create(true, includeNonEmptyPurchases: true,
            qualityName: "Ambidextrous", buildMethod: method);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var draft = before.Document.AuxiliaryState.CharacterCreationQualitiesDraft!;
        var selection = draft.Selections.Single();
        Assert.AreEqual(2, selection.ResolvedArmCount);
        Assert.AreEqual(1, selection.Rating);
        Assert.AreEqual(4, selection.KarmaCost);
        Assert.AreEqual("{arm} - 1", XElement.Parse(selection.SourceNodeXml).Element("limit")!.Value);
        using ReadyContext cold = context.Restart();
        var stored = cold.Store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(draft.DraftDigest, stored.Document.AuxiliaryState.CharacterCreationQualitiesDraft!.DraftDigest);
        var state = AssertAvailable(cold.Finalizer.Load(new(context.WorkspaceId)));
        var review = AssertAvailable(cold.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(cold) }));
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        Assert.AreEqual(4m, review.OrderedDeltas.Where(item => item.Kind == CharacterCreationFinalizationDeltaKinds.Quality
            || item.TargetId == "qualities-karma-adjustment").Sum(item => item.KarmaCost));
        var command = new CharacterCreationFinalizationConfirmRequest(state.Binding, review.PreviewDigest,
            review.Plan!.PlanDigest, "arm-limit-finalization", true) { StartingCash = review.Plan.StartingCash };
        var applied = cold.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, applied.Outcome, string.Join(",", applied.Blockers));
        using ReadyContext reopened = context.Restart();
        var saved = reopened.Store.Get(context.WorkspaceId).Value!;
        var root = XElement.Parse(saved.Document.Content);
        Assert.AreEqual("True", root.Element("created")!.Value);
        Assert.AreEqual(method, root.Element("buildmethod")!.Value);
        var quality = root.Element("qualities")!.Elements("quality").Single();
        Assert.AreEqual("Ambidextrous", quality.Element("name")!.Value);
        Assert.AreEqual("4", quality.Element("bp")!.Value);
        var improvement = root.Element("improvements")!.Elements("improvement")
            .Single(item => item.Element("improvementttype")?.Value == "Ambidextrous");
        Assert.AreEqual(quality.Element("guid")!.Value, improvement.Element("sourcename")!.Value);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, reopened.Finalizer.Confirm(command).Outcome);
        Assert.AreEqual(saved.Document.Content, reopened.Store.Get(context.WorkspaceId).Value!.Document.Content);
        Assert.AreEqual(saved.ContentRevision, reopened.Store.Get(context.WorkspaceId).Value!.ContentRevision);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Existing_quality_draft_keeps_its_exact_catalog_after_anatomy_support_is_added(string method)
    {
        using ReadyContext context = ReadyContext.Create(true, includeNonEmptyPurchases: true,
            buildMethod: method, legacyQualityCatalog: true);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var draft = before.Document.AuxiliaryState.CharacterCreationQualitiesDraft!;
        Assert.IsTrue(draft.Selections.All(item => item.ResolvedArmCount is null));
        var currentResolver = ((LegacyQualityCatalogResolver)context.Resolver).Inner;
        var currentSource = currentResolver.TryCreateContext(before.Document.Content)!;
        Assert.IsTrue(currentSource.TryResolveCreationQualitiesAuthority(out var unresolvedCatalog));
        Assert.AreEqual(draft.AuthorityDigest, unresolvedCatalog.AuthorityDigest);
        Assert.IsTrue(currentSource.TryResolveCreationQualitiesAuthority(
            before.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!, out var currentCatalog));
        Assert.AreNotEqual(draft.AuthorityDigest, currentCatalog.AuthorityDigest);
        Assert.IsTrue(currentSource.TryResolveCreationQualitiesAuthority(out var unresolvedAgain));
        Assert.AreEqual(unresolvedCatalog.AuthorityDigest, unresolvedAgain.AuthorityDigest,
            "A warm anatomy-aware catalog must not replace the unresolved-arm catalog.");
        Assert.IsTrue(currentSource.TryResolveCreationQualitiesAuthority(
            before.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!, out var currentAgain));
        Assert.AreEqual(currentCatalog.AuthorityDigest, currentAgain.AuthorityDigest);
        var unsupported = before.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft! with { TalentSelection = null };
        Assert.IsTrue(currentSource.TryResolveCreationQualitiesAuthority(unsupported, out var rejectedAnatomy));
        Assert.AreEqual(unresolvedCatalog.AuthorityDigest, rejectedAnatomy.AuthorityDigest,
            "Reuse must not bypass the current prerequisite's anatomy admission.");

        var reopenedStore = new FileWorkspaceStore(context.Directory);
        var currentQualities = new CharacterCreationQualitiesService(reopenedStore, currentResolver,
            new CharacterCreationPrerequisiteService(reopenedStore, context.Queries, currentResolver),
            new CharacterCreationAttributesService(reopenedStore, currentResolver));
        var qualityState = currentQualities.Load(new(context.WorkspaceId)).Value!;
        Assert.IsTrue(qualityState.CanEdit, string.Join(",", qualityState.Blockers));
        Assert.AreEqual(draft.AuthorityDigest, qualityState.Authority.AuthorityDigest);
        Assert.AreEqual(draft.DraftDigest, qualityState.PendingDraft!.DraftDigest);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest,
            reopenedStore.Get(context.WorkspaceId).Value!.Document.AuxiliaryStateDigest);

        var finalizer = ReadyContext.BuildFinalizer(reopenedStore, context.Queries, currentResolver);
        var state = AssertAvailable(finalizer.Load(new(context.WorkspaceId)));
        var review = AssertAvailable(finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }));
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        var result = finalizer.Confirm(new(state.Binding, review.PreviewDigest, review.Plan!.PlanDigest,
            "historical-quality-catalog", true) { StartingCash = review.Plan.StartingCash });
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, result.Outcome, string.Join(",", result.Blockers));
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority, false)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, false)]
    [DataRow(CharacterCreationBuildMethods.Priority, true)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, true)]
    public void Contacts_accept_the_exact_saved_current_or_legacy_quality_catalog_after_cold_reopen(
        string method, bool legacyCatalog)
    {
        using ReadyContext context = ReadyContext.Create(true, buildMethod: method,
            legacyQualityCatalog: legacyCatalog);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var qualityDraft = before.Document.AuxiliaryState.CharacterCreationQualitiesDraft!;
        var resolver = legacyCatalog ? ((LegacyQualityCatalogResolver)context.Resolver).Inner : context.Resolver;
        var store = new FileWorkspaceStore(context.Directory);
        var contacts = new CharacterCreationContactsService(store, resolver);
        var loaded = contacts.Load(new(context.WorkspaceId));
        Assert.IsTrue(loaded.Success, string.Join(",", loaded.Blockers));
        var state = loaded.Value!;
        Assert.IsTrue(state.CanEdit, string.Join(",", state.Blockers));
        Assert.IsTrue(state.ContactBudget.IsExact);
        Assert.IsNotNull(state.NewContactTemplate);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, store.Get(context.WorkspaceId).Value!.Document.AuxiliaryStateDigest,
            "Loading Contacts must not migrate the saved quality catalog.");

        var edit = new CharacterCreationContactEdit(Guid.NewGuid(),
            state.NewContactTemplate.Identity with { Name = "Street Medic" }, Connection: 1, Loyalty: 1)
            { ChangeKind = CharacterCreationContactChangeKind.Add };
        var preview = contacts.Preview(new(state.Binding, edit));
        Assert.IsTrue(preview.Success, string.Join(",", preview.Blockers));
        Assert.AreEqual(CharacterCreationContactsSchemas.DraftWritePlanV1, preview.Value!.WritePlan.Schema);
        var command = new CharacterCreationContactConfirmRequest(state.Binding, edit,
            preview.Value.PreviewDigest, "exact-quality-contact", true);
        var applied = contacts.Confirm(command);
        Assert.AreEqual(CharacterCreationContactOutcomes.Applied, applied.Outcome, string.Join(",", applied.Blockers));

        var coldStore = new FileWorkspaceStore(context.Directory);
        var coldContacts = new CharacterCreationContactsService(coldStore, resolver);
        var cold = coldContacts.Load(new(context.WorkspaceId)).Value!;
        Assert.IsTrue(cold.CanEdit, string.Join(",", cold.Blockers));
        Assert.AreEqual("Street Medic", cold.Contacts.Single().Identity.Name);
        Assert.AreEqual(2, cold.ContactBudget.Used);
        var saved = coldStore.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(before.ContentRevision + 1, saved.ContentRevision);
        Assert.AreEqual(before.Document.Content, saved.Document.Content, "Contact drafts must not mutate pending character XML.");
        Assert.AreEqual(qualityDraft.DraftDigest, saved.Document.AuxiliaryState.CharacterCreationQualitiesDraft!.DraftDigest);
        Assert.AreEqual(qualityDraft.AuthorityDigest, saved.Document.AuxiliaryState.CharacterCreationQualitiesDraft!.AuthorityDigest);
        Assert.AreEqual(CharacterCreationContactOutcomes.Replayed, coldContacts.Confirm(command).Outcome);
        Assert.AreEqual(saved.ContentRevision, coldStore.Get(context.WorkspaceId).Value!.ContentRevision);
    }

    [TestMethod]
    public void Contacts_reject_changed_quality_sources_without_rewriting_the_saved_draft()
    {
        using ReadyContext context = ReadyContext.Create(true, amendSettings: _ => { });
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var service = new CharacterCreationContactsService(context.Store, context.Resolver);
        var initial = service.Load(new(context.WorkspaceId)).Value!;
        Assert.IsTrue(initial.CanEdit, string.Join(",", initial.Blockers));
        string path = Path.Combine(context.Directory, "source", "data", "qualities.xml");
        XDocument source = XDocument.Load(path);
        var quality = source.Root!.Element("qualities")!.Elements("quality")
            .Single(item => item.Element("name")?.Value == "Ambidextrous");
        quality.SetElementValue("karma", "5");
        source.Save(path);
        var blocked = new CharacterCreationContactsService(new FileWorkspaceStore(context.Directory), context.Resolver)
            .Load(new(context.WorkspaceId)).Value!;
        Assert.IsFalse(blocked.CanEdit);
        CollectionAssert.Contains(blocked.Blockers.ToArray(), CharacterCreationContactsBlockers.BudgetAuthorityRequired);
        var after = context.Store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(before.ContentRevision, after.ContentRevision);
        Assert.AreEqual(before.Document.Content, after.Document.Content);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, after.Document.AuxiliaryStateDigest);
    }

    private sealed class LegacyQualityCatalogResolver(ICharacterSourceDataResolver inner) : ICharacterSourceDataResolver
    {
        internal ICharacterSourceDataResolver Inner => inner;
        public ICharacterSourceDataContext? TryCreateContext(string characterXml)
        {
            var context = inner.TryCreateContext(characterXml);
            if (context is null) return null;
            var proxy = System.Reflection.DispatchProxy.Create<ICharacterSourceDataContext, LegacyQualityCatalogContext>();
            ((LegacyQualityCatalogContext)proxy).Inner = context;
            return proxy;
        }
    }

    // Reproduces the pre-change resolver entry point with original source bytes;
    // the fixture is saved by real services, not by rehashing a fabricated draft.
    public class LegacyQualityCatalogContext : System.Reflection.DispatchProxy
    {
        public ICharacterSourceDataContext Inner { get; set; } = null!;
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(ICharacterSourceDataContext.TryResolveCreationQualitiesAuthority)
                && args!.Length == 2)
            {
                bool resolved = Inner.TryResolveCreationQualitiesAuthority(out var authority);
                args[1] = authority;
                return resolved;
            }
            return method.Invoke(Inner, args);
        }
    }

    [TestMethod]
    public void Supported_quality_effect_projects_the_complete_legacy_quality_and_improvement_graph()
    {
        Guid sourceId = Guid.Parse("68cfe94a-fa7e-4129-a9b9-b5d73e3ced99");
        string sourceNodeXml = $"<quality><id>{sourceId:D}</id><name>Exact Ambidextrous</name><karma>4</karma><category>Positive</category><implemented>True</implemented><contributetobp>True</contributetobp><contributetolimit>True</contributetolimit><doublecareer>True</doublecareer><bonus><ambidextrous /></bonus><firstlevelbonus /><source>SR5</source><page>71</page><notes>source note</notes><notesColor>#010203</notesColor></quality>";
        string sourceNodeDigest = CharacterCreationQualitiesRules.ComputeSourceNodeDigest(
            sourceNodeXml);
        var selection = new CharacterCreationQualitySelection(
            "quality:exact-ambidextrous:rating:1",
            sourceId,
            sourceId.ToString("D"),
            "Exact Ambidextrous",
            CharacterCreationQualityType.Positive,
            Rating: 1,
            KarmaCost: 4,
            IsMetagenic: false,
            CountsAgainstQualityLimit: true,
            CountsAgainstKarma: true,
            IsFreeOrGranted: false,
            FollowUpChoiceId: null,
            FollowUpChoiceLabel: null,
            SourceAnchorIds: [$"qualities.xml#quality:{sourceId:D}"],
            SourceNodeXml: sourceNodeXml,
            SourceNodeDigest: sourceNodeDigest,
            OptionDigest: CharacterCreationFinalizationDigest.ComputeUtf8("option"));
        string draftDigest = CharacterCreationFinalizationDigest.ComputeUtf8("quality-draft");

        Assert.IsTrue(CharacterCreationLegacySourceProjector.IsQualitySourceProjectable(
            sourceNodeXml));
        Assert.IsTrue(CharacterCreationLegacySourceProjector.TryBuildQualityGraph(
            selection,
            draftDigest,
            out XElement[] qualities,
            out XElement[] improvements));
        Assert.HasCount(1, qualities);
        Assert.HasCount(1, improvements);
        XElement quality = qualities.Single();
        XElement improvement = improvements.Single();
        Assert.AreEqual(sourceId.ToString("D"), quality.Element("sourceid")!.Value);
        Assert.AreEqual("4", quality.Element("bp")!.Value);
        Assert.AreEqual("Selected", quality.Element("qualitysource")!.Value);
        Assert.AreEqual("source note", quality.Element("notes")!.Value);
        Assert.AreEqual("#010203", quality.Element("notesColor")!.Value);
        Assert.IsNotNull(quality.Element("bonus")!.Element("ambidextrous"));
        Assert.AreEqual("Ambidextrous", improvement.Element("improvementttype")!.Value);
        Assert.AreEqual("Quality", improvement.Element("improvementsource")!.Value);
        Assert.AreEqual(quality.Element("guid")!.Value, improvement.Element("sourcename")!.Value);
        Assert.AreEqual("1", improvement.Element("enabled")!.Value);
        Assert.IsFalse(CharacterCreationLegacySourceProjector.TryBuildQualityGraph(
            selection with { SourceNodeDigest = CharacterCreationFinalizationDigest.ComputeUtf8("tampered") },
            draftDigest,
            out _,
            out _));
    }

    [TestMethod]
    [DataRow(null, "E", "A", 46, 10)]
    [DataRow("Magician", "C", "B", 36, 5)]
    [DataRow("Technomancer", "C", "B", 36, 5)]
    public void SumToTen_repeated_ranks_finalize_once_and_reopen_in_career_with_exact_method(
        string? talent, string talentRank, string allocationRank, int activeTotal, int groupTotal)
    {
        var ranks = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [CharacterCreationPriorityCategoryIds.Heritage] = "E",
            [CharacterCreationPriorityCategoryIds.Talent] = talentRank,
            [CharacterCreationPriorityCategoryIds.Attributes] = allocationRank,
            [CharacterCreationPriorityCategoryIds.Skills] = allocationRank,
            [CharacterCreationPriorityCategoryIds.Resources] = "C"
        };
        using ReadyContext context = ReadyContext.Create(includeGearReview: true,
            includeNonEmptyPurchases: true, buildMethod: CharacterCreationBuildMethods.SumToTen,
            rankAssignments: ranks, talentValue: talent, includeSkillPurchase: true);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var prerequisite = before.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!;
        Assert.AreEqual(CharacterCreationBuildMethods.SumToTen, prerequisite.BuildMethod);
        Assert.AreEqual(10, prerequisite.Assignments.Sum(item => item.SumToTenValue));
        Assert.AreEqual(3, prerequisite.Assignments.Select(item => item.Rank).Distinct().Count(),
            "Exercise a genuinely Sum-to-Ten assignment, not Priority's five distinct ranks.");
        var skills = before.Document.AuxiliaryState.CharacterCreationSkillsDraft!;
        Assert.AreEqual(activeTotal, skills.ActivePointTotal);
        Assert.AreEqual(groupTotal, skills.SkillGroupPointTotal);
        Assert.AreEqual(2, skills.ActivePointUsed);
        Assert.AreEqual(1, skills.SkillGroupPointUsed);

        var state = AssertAvailable(context.Finalizer.Load(new(context.WorkspaceId)));
        Assert.AreEqual(CharacterCreationBuildMethods.SumToTen, state.Binding.BuildMethod);
        Assert.IsTrue(state.Steps.All(step => step.IsComplete));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Conflict,
            context.Finalizer.Review(new(state.Binding with
            { BuildMethod = CharacterCreationBuildMethods.Priority })).Outcome);
        var review = AssertAvailable(context.Finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }));
        Assert.IsTrue(review.CanConfirm);
        Assert.IsNotNull(review.Plan);
        Assert.IsTrue(review.Plan.SourceAnchorIds.Count > 0);
        var command = new CharacterCreationFinalizationConfirmRequest(state.Binding,
            review.PreviewDigest, review.Plan.PlanDigest, "sum-to-ten-finalize", true) { StartingCash = review.Plan.StartingCash };
        Assert.AreNotEqual(CharacterCreationFinalizationOutcomes.Applied,
            context.Finalizer.Confirm(command with { ExplicitlyConfirmed = false }).Outcome);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest,
            context.Store.Get(context.WorkspaceId).Value!.Document.AuxiliaryStateDigest);
        var applied = context.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, applied.Outcome,
            string.Join(",", applied.Blockers));

        using ReadyContext cold = context.Restart();
        var after = cold.Store.Get(context.WorkspaceId).Value!;
        var summary = cold.Queries.ParseSummary(new CharacterDocument(after.Document.Content));
        Assert.IsTrue(summary.Created);
        Assert.AreEqual(CharacterCreationBuildMethods.SumToTen, summary.BuildMethod);
        Assert.AreEqual(before.ContentRevision + 1, after.ContentRevision);
        Assert.AreEqual(after.ContentRevision, after.SavedRevision);
        var root = XDocument.Parse(after.Document.Content).Root!;
        string allocationValue = allocationRank == "A" ? "A,4" : "B,3";
        Assert.AreEqual(allocationValue, root.Element("priorityattributes")!.Value);
        Assert.AreEqual(allocationValue, root.Element("priorityskills")!.Value);
        Assert.AreEqual("E,0", root.Element("prioritymetatype")!.Value);
        Assert.AreEqual(talentRank == "E" ? "E,0" : "C,2", root.Element("priorityspecial")!.Value);
        Assert.AreEqual("C,2", root.Element("priorityresources")!.Value);
        Assert.AreEqual("10", root.Element("sumtoten")!.Value);
        Assert.AreEqual(before.Document.AuxiliaryState.CharacterCreationResourcesDraft!
            .FinalizationContribution.StartingNuyen.ToString(System.Globalization.CultureInfo.InvariantCulture),
            root.Element("startingnuyen")!.Value);
        Assert.IsNull(after.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft);
        Assert.IsNull(after.Document.AuxiliaryState.CharacterCreationGearDraft);
        Assert.HasCount(1, after.Document.AuxiliaryState.CharacterCreationFinalizationReceipts!);
        var replay = cold.Finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, replay.Outcome);
        Assert.AreEqual(applied.Value!.ReceiptDigest, replay.Value!.ReceiptDigest);
        Assert.AreEqual(CharacterCreationBuildMethods.SumToTen, replay.Value.BuildMethod);
        Assert.AreEqual(applied.Value.ReceiptDigest,
            cold.Finalizer.LookupReceipt(new(context.WorkspaceId, command.IdempotencyKey)).Value!.ReceiptDigest);
        foreach (var check in context.ReplayChecks) check(cold.Store);
        Assert.AreEqual(after.Document.AuxiliaryStateDigest,
            cold.Store.Get(context.WorkspaceId).Value!.Document.AuxiliaryStateDigest);
    }

    [TestMethod]
    public void SumToTen_whole_build_finalization_requires_confirmed_typed_drafts()
    {
        using ReadyContext context = ReadyContext.CreateUnprepared(
            CharacterCreationBuildMethods.SumToTen);
        CharacterCreationFinalizationResult<CharacterCreationFinalizationState> result =
            context.Finalizer.Load(new(context.WorkspaceId));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Blocked, result.Outcome);
        CollectionAssert.Contains(
            result.Blockers.ToList(),
            CharacterCreationFinalizationBlockers.PrerequisiteDraftRequired);
        Assert.IsFalse(result.Value!.CanReview);
        Assert.AreEqual(7, result.Value.Steps.Count);
        Assert.IsFalse(result.Blockers.Contains(CharacterCreationFinalizationBlockers.BuildMethodNotReady));
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Karma, CharacterCreationFinalizationBlockers.BuildMethodUnsupported)]
    [DataRow(CharacterCreationBuildMethods.LifeModules, CharacterCreationFinalizationBlockers.BuildMethodNotReady)]
    public void Unavailable_finalization_method_does_not_load_unrelated_priority_sources(
        string method, string blocker)
    {
        using ReadyContext context = ReadyContext.CreateUnprepared(method);
        var resolver = new FinalizationSourceReadProbe(context.Resolver);
        var finalizer = ReadyContext.BuildFinalizer(context.Store, context.Queries, resolver);
        var before = context.Store.Get(context.WorkspaceId).Value!;

        var result = finalizer.Load(new(context.WorkspaceId));
        Assert.AreEqual(0, resolver.Calls,
            "An unavailable finalizer must not hold the phone owner gate while resolving Priority domains.");
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Blocked, result.Outcome);
        CollectionAssert.Contains(result.Blockers.ToArray(), blocker);
        var state = result.Value!;
        Assert.IsFalse(state.CanReview);
        Assert.AreEqual(0, state.Steps.Count, "Unloaded domains are not completed/validated steps.");
        Assert.AreEqual(method, state.Binding.BuildMethod);
        Assert.AreEqual(before.ContentRevision, state.Binding.ContentRevision);
        Assert.AreEqual(before.SavedRevision, state.Binding.SavedRevision);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, state.Binding.AuxiliaryStateDigest);
        Assert.AreEqual(state.SnapshotDigest, finalizer.Load(new(context.WorkspaceId)).Value!.SnapshotDigest);

        var review = finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) });
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Blocked, review.Outcome);
        Assert.IsFalse(review.Value!.CanConfirm);
        Assert.IsNull(review.Value.Plan);
        var confirm = finalizer.Confirm(new(state.Binding, review.Value.PreviewDigest,
            CharacterCreationFinalizationDigest.ComputeUtf8("no-admitted-plan"), "unavailable-method", true));
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Blocked, confirm.Outcome);
        Assert.IsNull(confirm.Value);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Conflict,
            finalizer.Review(new(state.Binding with { ContentRevision = state.Binding.ContentRevision + 1 })).Outcome);
        Assert.AreEqual(0, resolver.Calls, "Review/Confirm must keep the same method gate.");

        var after = context.Store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(before.ContentRevision, after.ContentRevision);
        Assert.AreEqual(before.SavedRevision, after.SavedRevision);
        Assert.AreEqual(before.LastUpdatedUtc, after.LastUpdatedUtc);
        Assert.AreEqual(before.Document.Content, after.Document.Content);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, after.Document.AuxiliaryStateDigest);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Available_finalization_method_still_loads_fresh_domain_authority(string method)
    {
        using ReadyContext context = ReadyContext.CreateUnprepared(method);
        var resolver = new FinalizationSourceReadProbe(context.Resolver);
        var finalizer = ReadyContext.BuildFinalizer(context.Store, context.Queries, resolver);
        var result = finalizer.Load(new(context.WorkspaceId));
        Assert.IsTrue(resolver.Calls > 0, "Priority-table methods may not bypass their live source authority.");
        Assert.AreEqual(7, result.Value!.Steps.Count);
        Assert.IsFalse(result.Value.CanReview);
        CollectionAssert.Contains(result.Blockers.ToArray(), CharacterCreationFinalizationBlockers.PrerequisiteDraftRequired);
        int calls = resolver.Calls;
        finalizer.Load(new(context.WorkspaceId));
        Assert.IsTrue(resolver.Calls > calls, "The method gate must not cache prior domain reads.");
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Absent_finalization_drafts_do_not_load_choice_catalogs_or_become_complete(string method)
    {
        using ReadyContext context = ReadyContext.CreateUnprepared(method);
        var finalizer = BuildCatalogReadProbe(context, out var reads);
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var state = finalizer.Load(new(context.WorkspaceId)).Value!;
        Assert.IsFalse(state.CanReview);
        foreach (string id in new[] { CharacterCreationWizardStepIds.Attributes,
                     CharacterCreationWizardStepIds.Skills, CharacterCreationWizardStepIds.Resources,
                     CharacterCreationWizardStepIds.Qualities,
                     CharacterCreationWizardStepIds.MagicResonance, "gear" })
        {
            var step = state.Steps.Single(item => item.StepId == id);
            Assert.IsFalse(step.IsComplete);
            Assert.IsNull(step.DraftDigest);
            Assert.IsNotEmpty(step.Blockers);
            Assert.IsEmpty(step.SourceAnchorIds);
        }
        var review = finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }).Value!;
        Assert.IsFalse(review.CanConfirm);
        Assert.IsNull(review.Plan);
        var confirm = finalizer.Confirm(new(state.Binding, review.PreviewDigest,
            CharacterCreationFinalizationDigest.ComputeUtf8("missing-drafts"), "missing-drafts", true));
        Assert.IsNull(confirm.Value);
        Assert.IsFalse(confirm.Success);
        Assert.IsTrue(reads.All(probe => probe.Loads == 0),
            "A missing draft cannot be made finalizable by materializing its choice catalog.");
        using ReadyContext cold = context.Restart();
        Assert.AreEqual(state.SnapshotDigest, cold.Finalizer.Load(new(context.WorkspaceId)).Value!.SnapshotDigest);
        var after = cold.Store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(before.ContentRevision, after.ContentRevision);
        Assert.AreEqual(before.SavedRevision, after.SavedRevision);
        Assert.AreEqual(before.LastUpdatedUtc, after.LastUpdatedUtc);
        Assert.AreEqual(before.Document.Content, after.Document.Content);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, after.Document.AuxiliaryStateDigest);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Present_finalization_drafts_reload_choice_authority_on_every_review(string method)
    {
        using ReadyContext context = ReadyContext.Create(true, buildMethod: method,
            talentValue: "Mystic Adept", mysticPowerPoints: 1);
        var finalizer = BuildCatalogReadProbe(context, out var reads);
        var state = finalizer.Load(new(context.WorkspaceId)).Value!;
        Assert.IsTrue(state.CanReview, string.Join(",", state.Blockers));
        Assert.IsTrue(reads.All(probe => probe.Loads == 1));
        var review = finalizer.Review(new(state.Binding) { StartingCash = FixtureCashChoice(context) }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        Assert.IsNotNull(review.Plan);
        Assert.IsTrue(reads.All(probe => probe.Loads == 2), "Existing drafts must never use cached authority.");
    }

    private static ICharacterCreationFinalizationService BuildCatalogReadProbe(
        ReadyContext context, out FinalizationDomainReadProbe[] reads)
    {
        var prerequisites = new CharacterCreationPrerequisiteService(context.Store, context.Queries, context.Resolver);
        var attributes = new CharacterCreationAttributesService(context.Store, context.Resolver);
        var qualities = FinalizationDomainReadProbe.Wrap<ICharacterCreationQualitiesService>(
            new CharacterCreationQualitiesService(context.Store, context.Resolver, prerequisites, attributes), out var qualityReads);
        var magic = FinalizationDomainReadProbe.Wrap<ICharacterCreationMagicResonanceService>(
            new CharacterCreationMagicResonanceService(context.Store, context.Resolver), out var magicReads);
        var gear = FinalizationDomainReadProbe.Wrap<ICharacterCreationGearService>(
            new CharacterCreationGearService(context.Store, context.Resolver), out var gearReads);
        var attributeService = FinalizationDomainReadProbe.Wrap<ICharacterCreationAttributesService>(
            attributes, out var attributeReads);
        var skills = FinalizationDomainReadProbe.Wrap<ICharacterCreationSkillsService>(
            new CharacterCreationSkillsService(context.Store, context.Resolver), out var skillReads);
        var resources = FinalizationDomainReadProbe.Wrap<ICharacterCreationResourcesService>(
            new CharacterCreationResourcesService(context.Store, context.Resolver), out var resourceReads);
        reads = [attributeReads, skillReads, resourceReads, qualityReads, magicReads, gearReads];
        return new CharacterCreationFinalizationService(context.Store, context.Queries, prerequisites, attributeService,
            skills, qualities, magic, resources, gear, context.Resolver);
    }

    public class FinalizationDomainReadProbe : System.Reflection.DispatchProxy
    {
        private object _inner = null!;
        public int Loads { get; private set; }
        public static T Wrap<T>(T inner, out FinalizationDomainReadProbe probe) where T : class
        {
            T service = Create<T, FinalizationDomainReadProbe>();
            probe = (FinalizationDomainReadProbe)(object)service;
            probe._inner = inner;
            return service;
        }
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? arguments)
        {
            if (method!.Name == "Load") Loads++;
            return method.Invoke(_inner, arguments);
        }
    }

    private sealed class FinalizationSourceReadProbe(ICharacterSourceDataResolver inner) : ICharacterSourceDataResolver
    {
        public int Calls { get; private set; }
        public ICharacterSourceDataContext? TryCreateContext(string characterXml)
        {
            Calls++;
            return inner.TryCreateContext(characterXml);
        }
    }

    private static CharacterCreationKarmaCarryoverPolicy ResolveCarryoverPolicy(ReadyContext context)
    {
        var document = context.Store.Get(context.WorkspaceId).Value!.Document;
        var source = context.Resolver.TryCreateContext(document.Content)!;
        Assert.IsTrue(source.TryResolveCreationCarryoverPolicy(out var policy));
        return policy!;
    }

    // Existing fixtures explicitly choose the minimum legal result; production
    // never supplies this choice. Missing-choice tests above call Core directly.
    private static CharacterCreationStartingCashChoice? FixtureCashChoice(ReadyContext context)
    {
        var document = context.Store.Get(context.WorkspaceId).Value!.Document;
        var source = context.Resolver.TryCreateContext(document.Content);
        return source?.TryResolveCreationDefaultStartingNuyen(out var cash) == true && cash is not null
            ? new(cash.AuthorityDigest, cash.Dice) : null;
    }

    private static CharacterCreationFinalizationStartingCash FixtureCashAuthority(ReadyContext context)
    {
        var document = context.Store.Get(context.WorkspaceId).Value!.Document;
        var source = context.Resolver.TryCreateContext(document.Content)!;
        Assert.IsTrue(source.TryResolveCreationDefaultStartingNuyen(out var cash));
        Assert.IsTrue(source.TryResolveCreationLifestylesAuthority(out var lifestyles));
        Assert.IsTrue(CharacterCreationFinalizationStartingCashRules.TryPrepare(cash, lifestyles,
            new(cash!.AuthorityDigest, cash.Dice), out var authority));
        return authority!;
    }

    private static T AssertAvailable<T>(CharacterCreationFinalizationResult<T> result)
        where T : class
    {
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Available, result.Outcome,
            string.Join(",", result.Blockers));
        Assert.IsNotNull(result.Value);
        return result.Value;
    }

    internal sealed class ReadyContext : IDisposable
    {
        private readonly bool _ownsDirectory;
        private readonly ICharacterSourceDataResolver _resolver;

        private ReadyContext(
            string directory,
            FileWorkspaceStore store,
            CharacterWorkspaceId workspaceId,
            ICharacterFileQueries queries,
            ICharacterSourceDataResolver resolver,
            bool ownsDirectory)
        {
            Directory = directory;
            Store = store;
            WorkspaceId = workspaceId;
            Queries = queries;
            _resolver = resolver;
            _ownsDirectory = ownsDirectory;
            Finalizer = BuildFinalizer(store, queries, resolver);
        }

        public string Directory { get; }
        public FileWorkspaceStore Store { get; }
        public CharacterWorkspaceId WorkspaceId { get; }
        public ICharacterFileQueries Queries { get; }
        public ICharacterSourceDataResolver Resolver => _resolver;
        public ICharacterCreationFinalizationService Finalizer { get; }
        public IReadOnlyList<Action<IWorkspaceStore>> ReplayChecks { get; init; } = [];
        public OwnerScope? SourcebooksOwner800 { get; init; }

        internal static CharacterCreationCompletionSelections BaselineSelections(CharacterCreationCompletionReviewInputs inputs)
            => new(inputs.Skills.Attributes.PendingDraft?.Allocations.ToArray() ?? [],
                inputs.Skills.Allocations.ToArray(), inputs.Skills.GroupAllocations.ToArray(), inputs.Magic.Selections,
                inputs.Lifestyles.Qualities.SelectedOptionIds.ToArray(),
                inputs.Lifestyles.Gear.Resources.PendingDraft?.KarmaInvestment ?? 0,
                inputs.Lifestyles.Gear.State.PendingDraft?.Lines
                    .Select(line => new CharacterCreationGearSelection(line.OptionId, line.Quantity)).ToArray() ?? [],
                inputs.Contacts.Contacts.ToArray(), inputs.Lifestyles.Lifestyles.ToArray(),
                inputs.Lifestyles.Lifestyles.FirstOrDefault()?.LifestyleId);

        public static ReadyContext Create(
            bool includeGearReview,
            bool includeNonEmptyPurchases = false,
            Action<XElement>? beforeDrafts = null,
            string? talentValue = null,
            int mysticPowerPoints = 0,
            Action<XElement>? amendSettings = null,
            string talentRank = "B",
            string? talentGroupName = null,
            string? qualityName = null,
            string buildMethod = CharacterCreationBuildMethods.Priority,
            IReadOnlyDictionary<string, string>? rankAssignments = null,
            bool includeSkillPurchase = false,
            bool legacyQualityCatalog = false,
            string traditionName = "Hermetic",
            string metatypeName = "Human",
            Func<ICharacterSourceDataResolver, ICharacterSourceDataResolver>? wrapResolver = null,
            IReadOnlyList<string>? playerChosenAttributeIds = null,
            Action<string>? prepareSource = null,
            IReadOnlyList<string>? spellSourceIds = null,
            OwnerScope? sourcebooksOwner800 = null,
            string? metavariantName = null,
            IReadOnlyList<string>? talentSkillNames = null)
        {
            string directory = Path.Combine(
                Path.GetTempPath(),
                $"chummer-creation-finalization-{Guid.NewGuid():N}");
            System.IO.Directory.CreateDirectory(directory);
            try
            {
                string coreRoot = FindCoreRoot();
                if (amendSettings is not null || prepareSource is not null)
                {
                    string sourceData = Path.Combine(coreRoot, "Chummer", "data");
                    coreRoot = Path.Combine(directory, "source");
                    string destination = Path.Combine(coreRoot, "data");
                    System.IO.Directory.CreateDirectory(destination);
                    foreach (string sourceFile in System.IO.Directory.EnumerateFiles(sourceData, "*.xml"))
                        File.Copy(sourceFile, Path.Combine(destination, Path.GetFileName(sourceFile)));
                    Assert.IsTrue(CharacterCreationBootstrapProfiles.TryResolveCanonicalSettingsProfileId(
                        buildMethod, out string settingsProfileId));
                    string settingsPath = Path.Combine(destination, CharacterCreationBootstrapProfiles.SettingsSourceFile(settingsProfileId));
                    XDocument settingsDocument = XDocument.Load(settingsPath);
                    XElement profile = settingsDocument.Root!.Element("settings")!.Elements("setting")
                        .Single(item => item.Element("id")!.Value == settingsProfileId);
                    amendSettings?.Invoke(profile);
                    settingsDocument.Save(settingsPath);
                    prepareSource?.Invoke(coreRoot);
                }
                ICharacterSourceDataResolver resolver = new FileSystemCharacterSourceDataResolver(
                    new FileSystemContentOverlayCatalogService(coreRoot, coreRoot, null));
                if (legacyQualityCatalog) resolver = new LegacyQualityCatalogResolver(resolver);
                if (wrapResolver is not null) resolver = wrapResolver(resolver);
                ICharacterFileQueries queries = new XmlCharacterFileQueries(new CharacterFileService());
                var store = new FileWorkspaceStore(directory);
                var sourcebookOwners800 = new CharacterCreationAttributesServiceTests.AllocationOwners();
                if (sourcebooksOwner800 is not null) sourcebookOwners800.Set(sourcebooksOwner800.Value);
                if (sourcebooksOwner800 is not null && beforeDrafts is not null)
                    throw new InvalidOperationException("Linked Sourcebooks800 fixtures require ordinary bootstrap.");
                CharacterWorkspaceId workspaceId = beforeDrafts is null
                    ? Bootstrap(store, queries, resolver, buildMethod, sourcebooksOwner800 is null ? null : sourcebookOwners800)
                    : BootstrapPersistedShapeFixture(store, resolver, beforeDrafts);
                var replayChecks = new List<Action<IWorkspaceStore>>();
                void FinishSourcebooks800(IWorkspaceStore admittedStore) => CompleteDrafts(
                    admittedStore,
                    workspaceId,
                    queries,
                    resolver,
                    includeGearReview,
                    includeNonEmptyPurchases,
                    replayChecks, talentValue, mysticPowerPoints, talentRank, talentGroupName, qualityName,
                    rankAssignments, includeSkillPurchase, traditionName, metatypeName, playerChosenAttributeIds, spellSourceIds,
                    metavariantName, talentSkillNames);
                if (sourcebooksOwner800 is null) FinishSourcebooks800(store);
                else
                {
                    var stamp = sourcebookOwners800.Capture();
                    Assert.IsTrue(sourcebookOwners800.TryAcquire(stamp, out var lease));
                    using (lease)
                        FinishSourcebooks800(new OwnerBoundCreationWorkspaceStore(store, lease!, stamp, workspaceId));
                    Assert.AreEqual(0, sourcebookOwners800.ActiveLeases);
                }

                return new ReadyContext(
                    directory,
                    store,
                    workspaceId,
                    queries,
                    resolver,
                    ownsDirectory: true) { ReplayChecks = replayChecks, SourcebooksOwner800 = sourcebooksOwner800 };
            }
            catch
            {
                System.IO.Directory.Delete(directory, recursive: true);
                throw;
            }
        }

        public static ReadyContext CreateUnprepared(string buildMethod)
        {
            string directory = Path.Combine(
                Path.GetTempPath(),
                $"chummer-creation-finalization-{Guid.NewGuid():N}");
            System.IO.Directory.CreateDirectory(directory);
            string coreRoot = FindCoreRoot();
            ICharacterSourceDataResolver resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(coreRoot, coreRoot, null));
            ICharacterFileQueries queries = new XmlCharacterFileQueries(new CharacterFileService());
            var store = new FileWorkspaceStore(directory);
            CharacterWorkspaceId workspaceId = Bootstrap(store, queries, resolver, buildMethod);
            return new ReadyContext(
                directory,
                store,
                workspaceId,
                queries,
                resolver,
                ownsDirectory: true);
        }

        public ReadyContext Restart() => new(
            Directory,
            new FileWorkspaceStore(Directory),
            WorkspaceId,
            Queries,
            _resolver,
            ownsDirectory: false);

        public void Dispose()
        {
            if (_ownsDirectory && System.IO.Directory.Exists(Directory))
                System.IO.Directory.Delete(Directory, recursive: true);
        }

        private static CharacterWorkspaceId Bootstrap(
            IWorkspaceStore store,
            ICharacterFileQueries queries,
            ICharacterSourceDataResolver resolver,
            string buildMethod = CharacterCreationBuildMethods.Priority,
            CharacterCreationAttributesServiceTests.AllocationOwners? sourcebookOwners800 = null)
        {
            var codec = new Sr5WorkspaceCodec(
                queries,
                new XmlCharacterSectionQueries(new CharacterSectionService(resolver)),
                new XmlCharacterMetadataCommands(new CharacterFileService()));
            var service = new CharacterCreationBootstrapService(
                store,
                new RulesetWorkspaceCodecResolver([codec]),
                queries,
                resolver);
            Assert.IsTrue(CharacterCreationBootstrapProfiles.TryResolveCanonicalSettingsProfileId(
                buildMethod,
                out string settingsProfileId));
            var bootstrapRequest800 = new CharacterCreationBootstrapRequest(
                CharacterCreationBootstrapSchemas.RequestV1,
                CharacterCreationBootstrapStages.AwaitingFoundationSelection,
                RulesetDefaults.Sr5,
                "Finalization Runner",
                "Finalizer",
                buildMethod,
                settingsProfileId);
            CharacterCreationBootstrapResult<CharacterCreationBootstrapReceipt> result = sourcebookOwners800 is null
                ? service.Create(bootstrapRequest800)
                : new OwnerBoundCharacterCreationBootstrapService(service, sourcebookOwners800)
                    .Create(sourcebookOwners800.Capture(), bootstrapRequest800);
            Assert.AreEqual(CharacterCreationBootstrapOutcomes.Success, result.Outcome,
                string.Join(",", result.Blockers));
            return result.Value!.WorkspaceId;
        }

        private static CharacterWorkspaceId BootstrapPersistedShapeFixture(
            FileWorkspaceStore store, ICharacterSourceDataResolver resolver, Action<XElement> configure)
        {
            // Captured pre-decision SR5 shape for legacy/custom-data cases only.
            // Bind it through the real authority and atomic-create capability;
            // changing XML after bootstrap would correctly invalidate its digest.
            // Ordinary new-runner cases above use the actual Bootstrap service.
            var root = XElement.Parse($"""
                <character>
                  <name>Finalization Runner</name><alias>Finalizer</alias><buildmethod>Priority</buildmethod>
                  <createdversion>5.225.0</createdversion><appversion>5.225.0</appversion>
                  <karma>0</karma><nuyen>0</nuyen><created>False</created><gameedition>SR5</gameedition>
                  <settings>{CharacterCreationBootstrapProfiles.PrioritySettingsProfileId}</settings>
                  <{CharacterCreationBootstrapXml.MarkerElement}>
                    <{CharacterCreationBootstrapXml.SchemaElement}>{CharacterCreationBootstrapSchemas.MarkerV1}</{CharacterCreationBootstrapXml.SchemaElement}>
                    <{CharacterCreationBootstrapXml.StageElement}>{CharacterCreationBootstrapStages.AwaitingFoundationSelection}</{CharacterCreationBootstrapXml.StageElement}>
                  </{CharacterCreationBootstrapXml.MarkerElement}>
                  <streetcred>0</streetcred><notoriety>0</notoriety><publicawareness>0</publicawareness><burntstreetcred>0</burntstreetcred>
                  <expenses /><improvements /><contacts />
                </character>
                """);
            configure(root);
            var id = new CharacterWorkspaceId(Guid.NewGuid().ToString("N"));
            var document = new WorkspaceDocument(new WorkspacePayloadEnvelope("sr5", 1,
                "sr5/chum5-xml", root.ToString(SaveOptions.DisableFormatting)));
            Assert.IsTrue(CharacterCreationBootstrapAuthority.TryPrepareBinding(id, document, resolver,
                out var binding, out _, out var blockers), string.Join(",", blockers));
            document = document with { State = document.State with
            {
                AuxiliaryState = new WorkspaceDocumentAuxiliaryState(CharacterCreationBootstrapBinding: binding)
            } };
            var created = ((ICharacterCreationBootstrapAtomicCreateCapability)store)
                .CreateCharacterCreationBootstrapWorkspaceDocument(id, document);
            Assert.IsTrue(created.Success, created.Error);
            return id;
        }

        private static void CompleteDrafts(
            IWorkspaceStore store,
            CharacterWorkspaceId workspaceId,
            ICharacterFileQueries queries,
            ICharacterSourceDataResolver resolver,
            bool includeGearReview,
            bool includeNonEmptyPurchases,
            ICollection<Action<IWorkspaceStore>>? replayChecks = null,
            string? talentValue = null,
            int mysticPowerPoints = 0,
            string talentPriorityRank = "B",
            string? talentGroupName = null,
            string? qualityName = null,
            IReadOnlyDictionary<string, string>? rankAssignments = null,
            bool includeSkillPurchase = false,
            string traditionName = "Hermetic",
            string metatypeName = "Human",
            IReadOnlyList<string>? playerChosenAttributeIds = null,
            IReadOnlyList<string>? spellSourceIds = null,
            string? metavariantName = null,
            IReadOnlyList<string>? talentSkillNames = null)
        {
            var prerequisites = new CharacterCreationPrerequisiteService(store, queries, resolver);
            CharacterCreationPrerequisiteState prerequisite = prerequisites.Load(new(workspaceId)).Value!;
            IReadOnlyDictionary<string, string> ranks = rankAssignments ?? new Dictionary<string, string>(
                StringComparer.Ordinal)
            {
                [CharacterCreationPriorityCategoryIds.Heritage] = talentValue is null ? "A" : "E",
                [CharacterCreationPriorityCategoryIds.Talent] = talentValue is null ? "E" : talentPriorityRank,
                [CharacterCreationPriorityCategoryIds.Attributes] = talentValue is null ? "B" : "A",
                [CharacterCreationPriorityCategoryIds.Skills] = "C",
                [CharacterCreationPriorityCategoryIds.Resources] = talentValue is not null && talentPriorityRank == "D" ? "B" : "D"
            };
            CharacterCreationPriorityOptionProjection heritageRank = prerequisite.Authority.Options.Single(
                option => option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage
                          && option.Rank == ranks[CharacterCreationPriorityCategoryIds.Heritage]);
            CharacterCreationPriorityHeritageOptionProjection heritage = heritageRank.HeritageOptions.First(
                option => option.IsEnabled
                                 && option.MetavariantName == metavariantName
                                 && option.MetatypeName == metatypeName);
            CharacterCreationPriorityOptionProjection talentRank = prerequisite.Authority.Options.Single(
                option => option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                          && option.Rank == ranks[CharacterCreationPriorityCategoryIds.Talent]);
            CharacterCreationPriorityTalentOptionProjection talent = talentValue is not null
                ? talentRank.TalentOptions.First(option => option.IsEnabled && option.Value == talentValue)
                : talentRank.TalentOptions.First(
                static option => option.IsEnabled
                                 && string.Equals(option.Value,
                                     CharacterCreationMagicResonanceKinds.Mundane,
                                     StringComparison.OrdinalIgnoreCase)
                                 && option.Magic is null
                                 && option.Resonance is null
                                 && option.Depth is null
                                 && option.ActiveSkillGrant is null
                                 && option.SkillGroupGrant is null);
            string[] talentSkills = talentSkillNames is null
                ? talent.ActiveSkillGrant?.Options.Where(item => item.IsEnabled)
                    .Take(talent.ActiveSkillGrant.Quantity).Select(item => item.SelectionId).ToArray() ?? []
                : talentSkillNames.Select(name => talent.ActiveSkillGrant!.Options
                    .Single(item => item.IsEnabled && item.CanonicalName == name).SelectionId).ToArray();
            string[] talentGroups = talent.SkillGroupGrant?.Options
                .Where(item => talentGroupName is null || item.CanonicalName == talentGroupName)
                .Take(talent.SkillGroupGrant.Quantity).Select(item => item.SelectionId).ToArray() ?? [];
            var prerequisiteRequest = new CharacterCreationPrerequisitePreviewRequest(
                prerequisite.Binding,
                ranks)
            {
                HeritageSelectionId = heritage.SelectionId,
                TalentSelectionId = talent.SelectionId,
                TalentActiveSkillSelectionIds = talentSkills, TalentSkillGroupSelectionIds = talentGroups
            };
            CharacterCreationPrerequisitePreview prerequisitePreview =
                prerequisites.Preview(prerequisiteRequest).Value!;
            var prerequisiteConfirmResult = prerequisites.Confirm(new(
                    prerequisitePreview.Binding,
                    ranks,
                    prerequisitePreview.PreviewDigest,
                    ExplicitlyConfirmed: true)
                {
                    HeritageSelectionId = heritage.SelectionId,
                    TalentSelectionId = talent.SelectionId,
                    TalentActiveSkillSelectionIds = talentSkills, TalentSkillGroupSelectionIds = talentGroups
                });
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success,
                prerequisiteConfirmResult.Outcome, string.Join(",", prerequisiteConfirmResult.Blockers));

            var attributes = new CharacterCreationAttributesService(store, resolver);
            CharacterCreationAttributesState attributeState = attributes.Load(new(workspaceId)).Value!;
            CharacterCreationAttributesPreview attributePreview = attributes.Preview(new(
                attributeState.Binding,
                []) { PlayerChosenAttributeIds = playerChosenAttributeIds }).Value!;
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success,
                attributes.Confirm(new(
                    attributePreview.Binding,
                    [],
                    attributePreview.PreviewDigest,
                    ExplicitlyConfirmed: true) { PlayerChosenAttributeIds = playerChosenAttributeIds }).Outcome);

            var skills = new CharacterCreationSkillsService(store, resolver);
            CharacterCreationSkillsState skillsState = skills.Load(new(workspaceId)).Value!;
            CharacterCreationSkillCatalogEntry native = skillsState.Authority.KnowledgeSkills.First(
                static option => option.CanBeNativeLanguage);
            CharacterCreationSkillAllocation[] skillAllocations =
                [new(native.SourceSkillId, CharacterCreationSkillKinds.Knowledge, null, null, true)];
            CharacterCreationSkillGroupAllocation[] groupAllocations = [];
            if (includeSkillPurchase)
            {
                var pistols = skillsState.Authority.ActiveSkills.Single(item => item.Name == "Pistols");
                var athletics = skillsState.Authority.SkillGroups.Single(item => item.Name == "Athletics");
                skillAllocations = [.. skillAllocations,
                    new(pistols.SourceSkillId, CharacterCreationSkillKinds.Active, 2, null, false)];
                groupAllocations = [new(athletics.GroupId, 1)];
            }
            CharacterCreationSkillsPreview skillsPreview = skills.Preview(new(
                skillsState.Binding,
                skillAllocations,
                groupAllocations)).Value!;
            var skillCommand = new CharacterCreationSkillsConfirmRequest(
                    skillsPreview.Binding,
                    skillAllocations,
                    groupAllocations,
                    skillsPreview.PreviewDigest,
                    "skills-finalization-test",
                    ExplicitlyConfirmed: true);
            var skillReceipt = skills.Confirm(skillCommand);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, skillReceipt.Outcome,
                string.Join(",", skillReceipt.Blockers));
            replayChecks?.Add(reopenedStore =>
            {
                var service = new CharacterCreationSkillsService(reopenedStore, resolver);
                var replay = service.Confirm(skillCommand);
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, replay.Outcome, string.Join(",", replay.Blockers));
                Assert.AreEqual(skillReceipt.Value!.ReceiptDigest, replay.Value!.ReceiptDigest);
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Conflict,
                    service.Confirm(skillCommand with { PreviewDigest = CharacterCreationFinalizationDigest.ComputeUtf8("changed-preview") }).Outcome);
                Assert.AreNotEqual(CharacterCreationFoundationOutcomes.Success,
                    service.Confirm(skillCommand with { IdempotencyKey = "new-career-skill-command" }).Outcome);
            });

            if (talentValue is not null)
            {
                var magicService = new CharacterCreationMagicResonanceService(store, resolver);
                var magicState = magicService.Load(new(workspaceId)).Value!;
                Assert.IsTrue(magicState.CanEdit, string.Join(",", magicState.Blockers));
                var selected = magicState.SelectedTalent!;
                bool separateAdeptMagic = selected.Kind == CharacterCreationMagicResonanceKinds.MysticAdept
                    && magicState.Authority.MysticAdeptPowerPointPolicy?.UsesSeparateMagicAttribute == true;
                int? currentMagicAdept = separateAdeptMagic
                    ? magicState.AttributesDraft!.Attributes.Single(item => item.AttributeId == "MAGAdept").Current
                    : null;
                Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryEvaluate(magicState.Authority.MysticAdeptPowerPointPolicy,
                    selected.Kind, magicState.AttributesDraft!.Attributes.Single(item => item.AttributeId == "MAG").Current,
                    selected.SpellBudget, mysticPowerPoints, out var mysticPurchase, currentMagicAdept));
                var powers = new List<CharacterCreationAdeptPowerAllocation>();
                decimal remaining = selected.Kind == CharacterCreationMagicResonanceKinds.MysticAdept && !separateAdeptMagic
                    ? mysticPowerPoints : magicState.AdeptPowerPointBudget.Total;
                foreach (var power in magicState.Authority.AdeptPowers.Where(item => item.IsEnabled && item.PointCost > 0)
                    .OrderByDescending(item => item.PointCost))
                {
                    int levels = (int)Math.Min(CharacterCreationAdeptPowerSourceRules.EffectiveMaximumLevels(power, selected.Magic),
                        decimal.Floor(remaining / power.PointCost));
                    if (levels == 0) continue;
                    powers.Add(new(power.Identity, levels));
                    remaining -= levels * power.PointCost;
                }
                Assert.AreEqual(0m, remaining);
                var selections = new CharacterCreationMagicResonanceSelections(
                    selected.RequiresTradition ? magicState.Authority.Traditions.Single(item => item.Name == traditionName).Identity : null,
                    selected.RequiresStream ? magicState.Authority.Streams.Single(item => item.Name == "Default").Identity : null,
                    powers,
                    spellSourceIds is null
                        ? magicState.Authority.Spells.Where(item => item.IsEnabled).Take(mysticPurchase?.SpellBudget ?? selected.SpellBudget).Select(item => item.Identity).ToArray()
                        : spellSourceIds.Select(id => magicState.Authority.Spells.Single(item => item.IsEnabled && item.Identity.SourceId == id).Identity).ToArray(),
                    magicState.Authority.ComplexForms.Where(item => item.IsEnabled).Take(selected.ComplexFormBudget).Select(item => item.Identity).ToArray())
                {
                    MysticAdeptPowerPoints = mysticPowerPoints
                };
                var preview = magicService.Preview(new(magicState.Binding, selections)).Value!;
                Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Success,
                    magicService.Confirm(new(preview.Binding, selections, preview.PreviewDigest, "finalize-magic-source", true)).Outcome);
            }

            var qualities = new CharacterCreationQualitiesService(
                store, resolver, prerequisites, attributes);
            CharacterCreationQualitiesState qualityState = qualities.Load(new(workspaceId)).Value!;
            Assert.IsTrue(qualityState.CanEdit, string.Join(",", qualityState.Blockers));
            string[] selectedQualityIds = includeNonEmptyPurchases
                ?
                [qualityState.Authority.Options
                    .Where(static option => option.IsSelectable)
                    // Default fixtures choose a small positive purchase. An
                    // explicitly named quality may instead be a disadvantage;
                    // the real preview/confirmation still enforces its budget.
                    .Where(option => qualityName is not null || option.KarmaCost is >= 0 and <= 25)
                    .Where(option => qualityName is null || option.Name == qualityName)
                    .OrderBy(static option => option.KarmaCost)
                    .ThenBy(static option => option.OptionId, StringComparer.Ordinal)
                    .First().OptionId]
                : [];
            CharacterCreationQualitiesPreview qualityPreview = qualities.Preview(new(
                qualityState.Binding,
                selectedQualityIds)).Value!;
            var qualityCommand = new CharacterCreationQualitiesConfirmRequest(
                    qualityPreview.Binding,
                    selectedQualityIds,
                    qualityPreview.PreviewDigest,
                    "qualities-finalization-test",
                    Guid.NewGuid(),
                    ExplicitlyConfirmed: true);
            CharacterCreationFoundationResult<CharacterCreationQualitiesDraftReceipt> qualityReceipt =
                qualities.Confirm(qualityCommand);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success,
                qualityReceipt.Outcome,
                string.Join(",", qualityReceipt.Blockers));
            replayChecks?.Add(reopenedStore =>
            {
                var service = new CharacterCreationQualitiesService(reopenedStore, resolver,
                    new CharacterCreationPrerequisiteService(reopenedStore, queries, resolver),
                    new CharacterCreationAttributesService(reopenedStore, resolver));
                var replay = service.Confirm(qualityCommand);
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, replay.Outcome, string.Join(",", replay.Blockers));
                Assert.AreEqual(qualityReceipt.Value!.ReceiptDigest, replay.Value!.ReceiptDigest);
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Conflict,
                    service.Confirm(qualityCommand with { PreviewDigest = CharacterCreationFinalizationDigest.ComputeUtf8("changed-preview") }).Outcome);
                Assert.AreNotEqual(CharacterCreationFoundationOutcomes.Success,
                    service.Confirm(qualityCommand with { IdempotencyKey = "new-career-quality-command" }).Outcome);
            });

            var resources = new CharacterCreationResourcesService(store, resolver);
            CharacterCreationResourcesState resourcesState = resources.Load(new(workspaceId)).Value!;
            CharacterCreationResourceAllocationOption zeroKarma = resourcesState.Options.First(
                static option => option.IsEnabled && option.KarmaInvestment == 0);
            CharacterCreationResourcesPreview resourcePreview = resources.Preview(new(
                resourcesState.Binding,
                zeroKarma.OptionId)).Value!;
            var resourceCommand = new CharacterCreationResourcesConfirmRequest(
                    resourcePreview.Binding,
                    zeroKarma.OptionId,
                    resourcePreview.PreviewDigest,
                    "resources-finalization-test",
                    ExplicitlyConfirmed: true);
            var resourceReceipt = resources.Confirm(resourceCommand);
            Assert.AreEqual(CharacterCreationResourcesOutcomes.Applied, resourceReceipt.Outcome);
            replayChecks?.Add(reopenedStore =>
            {
                var service = new CharacterCreationResourcesService(reopenedStore, resolver);
                var lookup = service.LookupReceipt(new(workspaceId, resourceCommand.IdempotencyKey));
                Assert.AreEqual(CharacterCreationResourcesOutcomes.Available, lookup.Outcome, string.Join(",", lookup.Blockers));
                Assert.AreEqual(resourceReceipt.Value!.ReceiptDigest, lookup.Value!.ReceiptDigest);
                Assert.AreEqual(CharacterCreationResourcesOutcomes.Replayed, service.Confirm(resourceCommand).Outcome);
                Assert.AreEqual(CharacterCreationResourcesOutcomes.Conflict,
                    service.Confirm(resourceCommand with { PreviewDigest = CharacterCreationFinalizationDigest.ComputeUtf8("changed-preview") }).Outcome);
                Assert.AreNotEqual(CharacterCreationResourcesOutcomes.Applied,
                    service.Confirm(resourceCommand with { IdempotencyKey = "new-career-resource-command" }).Outcome);
            });

            if (!includeGearReview)
                return;
            var gear = new CharacterCreationGearService(store, resolver);
            CharacterCreationGearState gearState = gear.Load(new(workspaceId)).Value!;
            CharacterCreationGearSelection[] basket = includeNonEmptyPurchases
                ?
                [new CharacterCreationGearSelection(
                    gearState.Authority.Options
                        .Where(static option => option.IsSelectable)
                        .Where(option => option.PackageQuantity == 1
                                         && option.PackageCost > 0m
                                         && option.PackageCost <= gearState.Budget.TotalStartingNuyen)
                        .OrderBy(static option => option.PackageCost)
                        .ThenBy(static option => option.OptionId, StringComparer.Ordinal)
                        .First().OptionId,
                    Quantity: 1)]
                : [];
            CharacterCreationGearPreview gearPreview = gear.Preview(new(
                gearState.Binding,
                basket)).Value!;
            var gearCommand = new CharacterCreationGearConfirmRequest(
                    gearPreview.Binding,
                    basket,
                    gearPreview.PreviewDigest,
                    "gear-finalization-test",
                    ExplicitlyConfirmed: true);
            var gearReceipt = gear.Confirm(gearCommand);
            Assert.AreEqual(CharacterCreationGearOutcomes.Applied, gearReceipt.Outcome);
            replayChecks?.Add(reopenedStore =>
            {
                var service = new CharacterCreationGearService(reopenedStore, resolver);
                var lookup = service.LookupReceipt(new(workspaceId, gearCommand.IdempotencyKey));
                Assert.AreEqual(CharacterCreationGearOutcomes.Available, lookup.Outcome, string.Join(",", lookup.Blockers));
                Assert.AreEqual(gearReceipt.Value!.ReceiptDigest, lookup.Value!.ReceiptDigest);
                Assert.AreEqual(CharacterCreationGearOutcomes.Replayed, service.Confirm(gearCommand).Outcome);
                Assert.AreEqual(CharacterCreationGearOutcomes.Conflict,
                    service.Confirm(gearCommand with { PreviewDigest = CharacterCreationFinalizationDigest.ComputeUtf8("changed-preview") }).Outcome);
                Assert.AreNotEqual(CharacterCreationGearOutcomes.Applied,
                    service.Confirm(gearCommand with { IdempotencyKey = "new-career-gear-command" }).Outcome);
            });
        }

        internal static ICharacterCreationFinalizationService BuildFinalizer(
            IWorkspaceStore store,
            ICharacterFileQueries queries,
            ICharacterSourceDataResolver resolver)
        {
            var prerequisites = new CharacterCreationPrerequisiteService(store, queries, resolver);
            var attributes = new CharacterCreationAttributesService(store, resolver);
            return new CharacterCreationFinalizationService(
                store,
                queries,
                prerequisites,
                attributes,
                new CharacterCreationSkillsService(store, resolver),
                new CharacterCreationQualitiesService(store, resolver, prerequisites, attributes),
                new CharacterCreationMagicResonanceService(store, resolver),
                new CharacterCreationResourcesService(store, resolver),
                new CharacterCreationGearService(store, resolver), resolver);
        }

        internal static string FindCoreRoot()
        {
            DirectoryInfo? current = new(AppDomain.CurrentDomain.BaseDirectory);
            while (current is not null)
            {
                if (File.Exists(Path.Combine(current.FullName, "Chummer", "data", "settings.xml")))
                    return current.FullName;
                current = current.Parent;
            }
            throw new DirectoryNotFoundException("Could not locate canonical Chummer data.");
        }
    }

    private sealed class CommitThenReportUnavailableStore :
        IWorkspaceStore,
        IWorkspaceAuxiliaryStateAtomicCommitCapability
    {
        private readonly FileWorkspaceStore _inner;

        public CommitThenReportUnavailableStore(FileWorkspaceStore inner) => _inner = inner;

        public int AtomicCommitCount { get; private set; }
        public Func<WorkspaceStoredDocument, WorkspaceStoredDocument>? ReadTransform { get; init; }
        public bool SupportsWorkspaceAuxiliaryStateAtomicCommit => true;

        public WorkspaceStoreMutationResult ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(
            CharacterWorkspaceId id,
            long expectedContentRevision,
            string expectedAuxiliaryStateDigest,
            WorkspaceDocument document)
        {
            AtomicCommitCount++;
            WorkspaceStoreMutationResult committed =
                ((IWorkspaceAuxiliaryStateAtomicCommitCapability)_inner)
                .ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(
                    id,
                    expectedContentRevision,
                    expectedAuxiliaryStateDigest,
                    document);
            return committed.Success
                ? new WorkspaceStoreMutationResult(
                    WorkspaceOperationOutcome.Unavailable,
                    Error: "Simulated lost acknowledgement after durable commit.")
                : committed;
        }

        public WorkspaceStoreMutationResult CreateWorkspaceDocument(WorkspaceDocument document) =>
            _inner.CreateWorkspaceDocument(document);
        public WorkspaceStoreMutationResult CreateWorkspaceDocument(OwnerScope owner, WorkspaceDocument document) =>
            _inner.CreateWorkspaceDocument(owner, document);
        public WorkspaceStoreMutationResult CreateWorkspaceDocument(CharacterWorkspaceId id, WorkspaceDocument document) =>
            _inner.CreateWorkspaceDocument(id, document);
        public WorkspaceStoreMutationResult CreateWorkspaceDocument(
            OwnerScope owner, CharacterWorkspaceId id, WorkspaceDocument document) =>
            _inner.CreateWorkspaceDocument(owner, id, document);
        public IReadOnlyList<WorkspaceStoreEntry> List() => _inner.List();
        public IReadOnlyList<WorkspaceStoreEntry> List(OwnerScope owner) => _inner.List(owner);
        public WorkspaceStoreReadResult Get(CharacterWorkspaceId id) => Transform(_inner.Get(id));
        public WorkspaceStoreReadResult Get(OwnerScope owner, CharacterWorkspaceId id) => Transform(_inner.Get(owner, id));
        private WorkspaceStoreReadResult Transform(WorkspaceStoreReadResult result) =>
            result.Value is { } value && ReadTransform is { } transform
                ? result with { Value = transform(value) }
                : result;
        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(
            CharacterWorkspaceId id, long expectedContentRevision, WorkspaceDocument document) =>
            _inner.ReplaceWorkspaceDocument(id, expectedContentRevision, document);
        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(
            OwnerScope owner, CharacterWorkspaceId id, long expectedContentRevision, WorkspaceDocument document) =>
            _inner.ReplaceWorkspaceDocument(owner, id, expectedContentRevision, document);
        public WorkspaceStoreMutationResult SaveCheckpoint(
            CharacterWorkspaceId id, long expectedContentRevision) =>
            _inner.SaveCheckpoint(id, expectedContentRevision);
        public WorkspaceStoreMutationResult SaveCheckpoint(
            OwnerScope owner, CharacterWorkspaceId id, long expectedContentRevision) =>
            _inner.SaveCheckpoint(owner, id, expectedContentRevision);
        public WorkspaceStoreMutationResult Delete(CharacterWorkspaceId id, long expectedContentRevision) =>
            _inner.Delete(id, expectedContentRevision);
        public WorkspaceStoreMutationResult Delete(
            OwnerScope owner, CharacterWorkspaceId id, long expectedContentRevision) =>
            _inner.Delete(owner, id, expectedContentRevision);
    }
}
