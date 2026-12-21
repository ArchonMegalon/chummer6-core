using System.Globalization;
using System.Security.Cryptography;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Content;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;

namespace Chummer.Tests;

[TestClass]
public sealed class FileSystemCharacterCyberwarePurchaseAuthorityTests
{
    private const string ProfileId = "223a11ff-80e0-428b-89a9-6ef1c243b8b6";
    private const string SimrigId = "ed88f785-7d61-43ec-b4ed-0ebb94736f5e";
    private const string SkilljackId = "d31497dd-2be9-4b8a-808f-3ced36287c0c";
    private const string StandardGradeId = "23382221-fd16-44ec-8da7-9b935ed2c1ee";
    private const string TasteBoosterId = "99128200-57f7-4ea1-ba48-7bae7215d6bb";
    private const string ErasedId = "07f1833e-e5e0-41e1-91de-9044b2f48367";
    private const string HoleSourceId = "b57eadaa-7c3b-4b80-8d79-cbbd922c1196";
    private static readonly Guid s_InstanceId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid s_ExpenseId = Guid.Parse("22222222-2222-4222-8222-222222222222");

    [DataTestMethod]
    [DataRow(CharacterAugmentationKind.Bioware, "Cat's Eyes", "0.1")]
    [DataRow(CharacterAugmentationKind.Cyberware, "Simrig", "0.2")]
    public void Native_priority_career_reopen_reviews_standard_ware_without_saved_excon(
        CharacterAugmentationKind kind, string name, string essence)
    {
        WithNativePrioritySource(dataPath =>
        {
            string directory = Path.Combine(Path.GetDirectoryName(dataPath)!, "workspaces");
            var store = new FileWorkspaceStore(directory);
            string xml = NativePriorityCareerXml();
            var id = store.Create(new WorkspaceDocument(xml, RulesetId: "sr5"));
            var initial = store.Get(id).Value!;
            Assert.IsTrue(store.SaveCheckpoint(id, initial.ContentRevision).Success);
            var reopenedStore = new FileWorkspaceStore(directory);
            var reopened = reopenedStore.Get(id).Value!;
            Assert.AreEqual(xml, reopened.Document.Content);
            Assert.AreEqual(reopened.ContentRevision, reopened.SavedRevision);
            var root = XElement.Parse(reopened.Document.Content);
            Assert.IsNull(root.Element("excon"));
            Assert.AreEqual(0, root.Element("qualities")!.Nodes().Count());
            Assert.AreEqual(0, root.Element("improvements")!.Nodes().Count());

            var overlays = new OverlayCatalog(dataPath, enabled: false);
            var resolver = new FileSystemCharacterSourceDataResolver(overlays);
            var context = resolver.TryCreateContext(reopened.Document.Content);
            Assert.IsNotNull(context, "The genuine native profile and package must resolve after reopening.");
            Assert.IsTrue(context.TryResolveCareerSettingsProfile(out string profileXml, out string profileAuthority));
            Assert.AreEqual(NativeSr5CreationProfiles.Priority, XElement.Parse(profileXml).Element("id")!.Value);
            Assert.IsFalse(string.IsNullOrWhiteSpace(profileAuthority));
            var authority = new FileSystemCharacterCyberwarePurchaseAuthority(overlays, resolver);
            var preparation = authority.PrepareAugmentation(reopened.Document.Content, reopened.ContentRevision, kind);
            Assert.IsTrue(preparation.Exact, string.Join("; ", preparation.Blockers));
            Assert.AreEqual(0, preparation.Blockers.Count);
            Assert.AreEqual(NativeSr5CreationProfiles.Priority, preparation.SettingsProfileId);
            Assert.AreEqual(5_020m, preparation.AvailableNuyen);
            Assert.IsFalse(preparation.ExCon);
            Assert.IsNull(preparation.EssenceHoleRating);
            Assert.IsNull(preparation.EssenceAntiHoleRating);
            Assert.AreEqual(kind == CharacterAugmentationKind.Bioware
                ? FileSystemCharacterCyberwarePurchaseAuthority.BiowareXmlSha256
                : CharacterCyberwarePurchaseLegacyAuthority.CyberwareXmlSha256, preparation.SourceXmlDigest);

            var selection = AugmentationSelection(preparation, name, "Standard");
            Assert.AreEqual("4000", preparation.Entries.Single(entry => entry.SourceId == selection.SourceId).CostExpression);
            var quote = authority.QuoteAugmentation(preparation, selection);
            Assert.IsTrue(quote.Allowed, quote.BlockReason);
            Assert.AreEqual("Standard", quote.GradeName);
            Assert.AreEqual(4_000m, quote.ChargedCost);
            Assert.AreEqual(-4_000m, quote.NuyenDelta);
            Assert.AreEqual(1_020m, preparation.AvailableNuyen + quote.NuyenDelta);
            Assert.AreEqual(decimal.Parse(essence, CultureInfo.InvariantCulture), quote.InstalledEssence);
            Assert.AreEqual(0, quote.Effects.Count);
            if (kind == CharacterAugmentationKind.Bioware)
            {
                Assert.AreEqual(6m, preparation.MaximumEssence);
                Assert.AreEqual(6m, preparation.CurrentEssence);
                Assert.AreEqual(6m, quote.PreviousEssence);
                Assert.AreEqual(5.9m, quote.NewEssence);
            }
            var afterReview = new FileWorkspaceStore(directory).Get(id).Value!;
            Assert.AreEqual(xml, afterReview.Document.Content, "Review must not purchase or save anything.");
            Assert.AreEqual(reopened.ContentRevision, afterReview.ContentRevision);
            Assert.AreEqual(reopened.SavedRevision, afterReview.SavedRevision);
        });
    }

    [TestMethod]
    public void Native_priority_career_reopen_with_Erased_can_purchase_discounted_Taste_Booster()
    {
        WithNativePrioritySource(dataPath =>
        {
            string directory = Path.Combine(Path.GetDirectoryName(dataPath)!, "workspaces");
            var store = new FileWorkspaceStore(directory);
            string xml = NativePriorityCareerWithErasedXml(dataPath);
            var id = store.Create(new WorkspaceDocument(xml, RulesetId: "sr5"));
            var initial = store.Get(id).Value!;
            Assert.IsTrue(store.SaveCheckpoint(id, initial.ContentRevision).Success);
            var reopened = new FileWorkspaceStore(directory).Get(id).Value!;
            Assert.AreEqual(xml, reopened.Document.Content);
            Assert.AreEqual(reopened.ContentRevision, reopened.SavedRevision);
            var before = XElement.Parse(reopened.Document.Content);
            Assert.AreEqual("True", before.Element("created")!.Value);
            Assert.AreEqual("0", before.Element("karma")!.Value);
            Assert.IsNull(before.Element("excon"));
            Assert.IsFalse(before.Element("cyberwares")!.HasElements);
            var quality = before.Element("qualities")!.Elements("quality").Single();
            var effect = before.Element("improvements")!.Elements("improvement").Single();
            Assert.AreEqual(ErasedId, quality.Element("sourceid")!.Value);
            Assert.AreEqual("Erased", quality.Element("name")!.Value);
            Assert.AreEqual("Selected", quality.Element("qualitysource")!.Value);
            Assert.IsTrue(XNode.DeepEquals(XElement.Parse("<bonus><erased /></bonus>"), quality.Element("bonus")));
            Assert.AreEqual("Erased", effect.Element("improvementttype")!.Value);
            Assert.AreEqual("Quality", effect.Element("improvementsource")!.Value);
            Assert.AreEqual(quality.Element("guid")!.Value, effect.Element("sourcename")!.Value);
            Assert.AreEqual("1", effect.Element("enabled")!.Value);
            Assert.AreEqual("0", effect.Element("val")!.Value);

            // Both the phone's ordinary Cyberware API and the typed augmentation API must
            // admit this saved graph without dropping its unrelated quality effect.
            var authority = CreateAuthority(dataPath: dataPath);
            var ordinary = authority.Prepare(reopened.Document.Content, reopened.ContentRevision);
            Assert.IsTrue(ordinary.Exact, string.Join("; ", ordinary.Blockers));
            Assert.IsFalse(ordinary.ExCon);
            var ordinarySelection = new CharacterCyberwarePurchaseSelection(new(Guid.Parse(TasteBoosterId)),
                new(Guid.Parse(StandardGradeId)), 2, 0, false, -20m, false);
            var ordinaryQuote = authority.Quote(ordinary, ordinarySelection);
            Assert.IsTrue(ordinaryQuote.Exact, ordinaryQuote.BlockReason);
            Assert.AreEqual(6_000m, ordinaryQuote.BaseCost);
            Assert.AreEqual(4_800m, ordinaryQuote.ChargedCost);
            Assert.AreEqual(0.2m, ordinaryQuote.InstalledEssence);

            var ordinaryPurchased = authority.Commit(reopened.Document.Content, reopened.ContentRevision,
                Command(ordinary, ordinaryQuote, ordinarySelection));
            Assert.IsTrue(ordinaryPurchased.Committed, ordinaryPurchased.BlockReason);
            Assert.AreEqual(reopened.ContentRevision + 1, ordinaryPurchased.NewContentRevision);
            Assert.AreEqual(-4_800m, ordinaryPurchased.NuyenDelta);
            var ordinarySaved = XElement.Parse(ordinaryPurchased.CharacterXml);
            Assert.AreEqual(221m, decimal.Parse(ordinarySaved.Element("nuyen")!.Value, CultureInfo.InvariantCulture));
            Assert.AreEqual("0", ordinarySaved.Element("karma")!.Value);
            Assert.IsTrue(XNode.DeepEquals(before.Element("qualities"), ordinarySaved.Element("qualities")));
            Assert.IsTrue(XNode.DeepEquals(before.Element("improvements"), ordinarySaved.Element("improvements")));
            var ordinaryWare = ordinarySaved.Element("cyberwares")!.Elements("cyberware").Single();
            Assert.AreEqual(s_InstanceId.ToString("D"), ordinaryWare.Element("guid")!.Value);
            Assert.AreEqual(TasteBoosterId, ordinaryWare.Element("sourceid")!.Value);
            var ordinaryExpense = ordinarySaved.Element("expenses")!.Elements("expense").Single();
            Assert.AreEqual(s_ExpenseId.ToString("D"), ordinaryExpense.Element("guid")!.Value);
            Assert.AreEqual(-4_800m, decimal.Parse(ordinaryExpense.Element("amount")!.Value, CultureInfo.InvariantCulture));
            Assert.AreEqual("Nuyen", ordinaryExpense.Element("type")!.Value);
            Assert.AreEqual("AddCyberware", ordinaryExpense.Element("undo")!.Element("nuyentype")!.Value);
            Assert.AreEqual(ordinaryWare.Element("guid")!.Value, ordinaryExpense.Element("undo")!.Element("objectid")!.Value);
            Assert.IsNotNull(ordinaryPurchased.UndoReceipt);
            var ordinaryReceipt = ordinaryPurchased.UndoReceipt!;
            Assert.AreEqual(s_InstanceId, ordinaryReceipt.InstanceId.Value);
            Assert.AreEqual(s_ExpenseId, ordinaryReceipt.ExpenseId);
            Assert.AreEqual(ordinaryPurchased.NewContentRevision, ordinaryReceipt.ContentRevision);
            Assert.AreEqual(ordinaryPurchased.NewCharacterDigest, ordinaryReceipt.CharacterDigest);

            var ordinaryUndoAuthority = CreateAuthority(dataPath: dataPath);
            AssertUndoBlocked(ordinaryUndoAuthority, ordinaryPurchased.CharacterXml,
                ordinaryPurchased.NewContentRevision + 1, ordinaryReceipt);
            var ordinaryUndone = ordinaryUndoAuthority.Undo(ordinaryPurchased.CharacterXml,
                ordinaryPurchased.NewContentRevision, new CharacterCyberwarePurchaseUndoCommand(ordinaryReceipt));
            Assert.IsTrue(ordinaryUndone.Committed, ordinaryUndone.BlockReason);
            Assert.AreEqual(ordinaryPurchased.NewContentRevision + 1, ordinaryUndone.NewContentRevision);
            Assert.AreEqual(4_800m, ordinaryUndone.NuyenDelta);
            var ordinaryRestored = XElement.Parse(ordinaryUndone.CharacterXml);
            Assert.AreEqual(5_021m, decimal.Parse(ordinaryRestored.Element("nuyen")!.Value, CultureInfo.InvariantCulture));
            Assert.AreEqual("0", ordinaryRestored.Element("karma")!.Value);
            Assert.IsFalse(ordinaryRestored.Element("cyberwares")!.Elements("cyberware").Any());
            Assert.IsFalse(ordinaryRestored.Element("expenses")!.Elements("expense").Any());
            Assert.IsTrue(XNode.DeepEquals(before.Element("qualities"), ordinaryRestored.Element("qualities")));
            Assert.IsTrue(XNode.DeepEquals(before.Element("improvements"), ordinaryRestored.Element("improvements")));

            var preparation = authority.PrepareAugmentation(reopened.Document.Content, reopened.ContentRevision,
                CharacterAugmentationKind.Cyberware);
            Assert.IsTrue(preparation.Exact, string.Join("; ", preparation.Blockers));
            Assert.AreEqual(0, preparation.Blockers.Count);
            Assert.AreEqual(NativeSr5CreationProfiles.Priority, preparation.SettingsProfileId);
            Assert.AreEqual(5_021m, preparation.AvailableNuyen);
            Assert.IsFalse(preparation.ExCon);
            Assert.IsNull(preparation.EssenceHoleRating);
            Assert.IsNull(preparation.EssenceAntiHoleRating);
            var selection = AugmentationSelection(preparation, "Taste Booster", "Standard") with
                { Rating = 2, MarkupPercent = -20m };
            Assert.AreEqual(Guid.Parse(TasteBoosterId), selection.SourceId);
            Assert.AreEqual(Guid.Parse(StandardGradeId), selection.GradeId);
            var quote = authority.QuoteAugmentation(preparation, selection);
            Assert.IsTrue(quote.Allowed, quote.BlockReason);
            Assert.AreEqual("Standard", quote.GradeName);
            Assert.AreEqual(4_800m, quote.ChargedCost);
            Assert.AreEqual(-4_800m, quote.NuyenDelta);
            Assert.AreEqual(0.2m, quote.InstalledEssence);
            Assert.AreEqual(0, quote.Effects.Count);

            var command = AugmentationCommand(preparation, quote);
            var purchased = authority.MaterializeAugmentation(reopened.Document.Content, reopened.ContentRevision, command);
            Assert.IsTrue(purchased.Applied, purchased.BlockReason);
            var saved = XElement.Parse(purchased.CharacterXml);
            Assert.AreEqual(221m, decimal.Parse(saved.Element("nuyen")!.Value, CultureInfo.InvariantCulture));
            Assert.AreEqual("0", saved.Element("karma")!.Value);
            Assert.IsTrue(XNode.DeepEquals(before.Element("qualities"), saved.Element("qualities")));
            Assert.IsTrue(XNode.DeepEquals(before.Element("improvements"), saved.Element("improvements")));
            var ware = saved.Element("cyberwares")!.Elements("cyberware").Single();
            Assert.AreEqual(command.NewInstanceIds.Single().ToString("D"), ware.Element("guid")!.Value);
            Assert.AreEqual(TasteBoosterId, ware.Element("sourceid")!.Value);
            Assert.AreEqual("Taste Booster", ware.Element("name")!.Value);
            Assert.AreEqual("2", ware.Element("rating")!.Value);
            Assert.AreEqual("Standard", ware.Element("grade")!.Value);
            Assert.AreEqual("0.2", ware.Element("ess")!.Value);
            var expense = saved.Element("expenses")!.Elements("expense").Single();
            Assert.AreEqual(-4_800m, decimal.Parse(expense.Element("amount")!.Value, CultureInfo.InvariantCulture));
            Assert.AreEqual("Nuyen", expense.Element("type")!.Value);
            Assert.AreEqual(ware.Element("guid")!.Value, expense.Element("undo")!.Element("objectid")!.Value);
            var afterPurchase = CreateAuthority(dataPath: dataPath).PrepareAugmentation(purchased.CharacterXml,
                reopened.ContentRevision + 1, CharacterAugmentationKind.Cyberware);
            Assert.IsTrue(afterPurchase.Exact, string.Join("; ", afterPurchase.Blockers));

            var afterReview = new FileWorkspaceStore(directory).Get(id).Value!;
            Assert.AreEqual(xml, afterReview.Document.Content, "Review and materialization must not write the workspace.");
            Assert.AreEqual(reopened.ContentRevision, afterReview.ContentRevision);
            Assert.AreEqual(reopened.SavedRevision, afterReview.SavedRevision);
        });
    }

    [TestMethod]
    public void Native_priority_Erased_discounted_Taste_Booster_store_commit_recovers_original_receipt_after_reopen()
    {
        WithNativePrioritySource(dataPath =>
        {
            string directory = Path.Combine(Path.GetDirectoryName(dataPath)!, "workspaces");
            var owner = OwnerScope.LocalSingleUser;
            var store = new FileWorkspaceStore(directory);
            string xml = NativePriorityCareerWithErasedXml(dataPath);
            var before = XElement.Parse(xml);
            var id = store.Create(new WorkspaceDocument(xml, RulesetId: "sr5"));
            var initial = store.Get(id).Value!;
            Assert.IsTrue(store.SaveCheckpoint(id, initial.ContentRevision).Success);
            var saved = store.Get(id).Value!;
            var authority = CreateAuthority(dataPath: dataPath);
            var preparation = authority.PrepareAugmentation(saved.Document.Content, saved.ContentRevision,
                CharacterAugmentationKind.Cyberware);
            Assert.IsTrue(preparation.Exact, string.Join("; ", preparation.Blockers));
            var selection = AugmentationSelection(preparation, "Taste Booster", "Standard") with
                { Rating = 2, MarkupPercent = -20m };
            var quote = authority.QuoteAugmentation(preparation, selection);
            Assert.IsTrue(quote.Allowed, quote.BlockReason);
            Assert.AreEqual(4_800m, quote.ChargedCost);
            var command = AugmentationCommand(preparation, quote) with
                { Binding = new(owner.NormalizedValue, id.Value, Guid.NewGuid()) };

            var result = store.CommitAugmentationPurchase(owner, id, command, authority);
            Assert.IsFalse(result.RejectedBeforeWrite, result.RejectionReason);
            var committed = store.Get(id).Value!;
            var original = authority.LookupAugmentation(committed.Document.Content, command);
            Assert.IsTrue(original.AlreadyApplied, original.BlockReason);
            Assert.IsNotNull(original.Receipt);

            // A returned write alone is not success: recover the original command
            // and its durable receipt through fresh store and authority instances.
            var reopenedStore = new FileWorkspaceStore(directory);
            var reopened = reopenedStore.Get(id).Value!;
            var recoveredAuthority = CreateAuthority(dataPath: dataPath);
            var recovered = recoveredAuthority.LookupAugmentation(reopened.Document.Content, command);
            Assert.IsTrue(recovered.AlreadyApplied, recovered.BlockReason);
            Assert.IsFalse(recovered.Applied);
            Assert.IsNotNull(recovered.Receipt);
            Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(original.Receipt),
                System.Text.Json.JsonSerializer.Serialize(recovered.Receipt));
            var receipt = recovered.Receipt!;
            Assert.AreEqual(command.Binding, receipt.Binding);
            Assert.AreEqual(Guid.Parse(TasteBoosterId), receipt.SourceId);
            Assert.AreEqual(Guid.Parse(StandardGradeId), receipt.GradeId);
            Assert.AreEqual(command.NewExpenseId, receipt.ExpenseId);
            Assert.IsTrue(command.NewInstanceIds.SequenceEqual(receipt.InstanceIds));
            Assert.AreEqual(-4_800m, receipt.NuyenDelta);
            Assert.AreEqual(saved.ContentRevision, receipt.PreviousContentRevision);
            Assert.AreEqual(saved.ContentRevision + 1, receipt.NewContentRevision);
            Assert.AreEqual(receipt.NewContentRevision, reopened.ContentRevision);
            Assert.AreEqual(reopened.ContentRevision, reopened.SavedRevision);
            Assert.AreEqual(committed.Document.Content, reopened.Document.Content);
            var coldRecovery = recoveredAuthority.LookupAugmentation(reopened.Document.Content, command.Binding);
            Assert.IsTrue(coldRecovery.AlreadyApplied, coldRecovery.BlockReason);
            Assert.AreEqual(receipt.ReceiptDigest, coldRecovery.Receipt!.ReceiptDigest);
            Assert.IsNotNull(coldRecovery.Receipt.Command);
            Assert.AreEqual(selection, coldRecovery.Receipt.Command!.Selection);

            var replay = reopenedStore.CommitAugmentationPurchase(owner, id, command, recoveredAuthority);
            Assert.IsFalse(replay.RejectedBeforeWrite, replay.RejectionReason);
            var afterReplay = new FileWorkspaceStore(directory).Get(id).Value!;
            Assert.AreEqual(reopened.Document.Content, afterReplay.Document.Content);
            Assert.AreEqual(reopened.ContentRevision, afterReplay.ContentRevision);
            Assert.AreEqual(reopened.SavedRevision, afterReplay.SavedRevision);
            var purchased = XElement.Parse(afterReplay.Document.Content);
            Assert.AreEqual(221m, decimal.Parse(purchased.Element("nuyen")!.Value, CultureInfo.InvariantCulture));
            Assert.AreEqual("0", purchased.Element("karma")!.Value);
            Assert.IsTrue(XNode.DeepEquals(before.Element("qualities"), purchased.Element("qualities")));
            Assert.IsTrue(XNode.DeepEquals(before.Element("improvements"), purchased.Element("improvements")));
            var ware = purchased.Element("cyberwares")!.Elements("cyberware").Single();
            Assert.AreEqual(command.NewInstanceIds.Single().ToString("D"), ware.Element("guid")!.Value);
            Assert.AreEqual(TasteBoosterId, ware.Element("sourceid")!.Value);
            Assert.AreEqual("2", ware.Element("rating")!.Value);
            Assert.AreEqual("Standard", ware.Element("grade")!.Value);
            Assert.AreEqual("0.2", ware.Element("ess")!.Value);
            var expense = purchased.Element("expenses")!.Elements("expense").Single();
            Assert.AreEqual(command.NewExpenseId.ToString("D"), expense.Element("guid")!.Value);
            Assert.AreEqual(-4_800m, decimal.Parse(expense.Element("amount")!.Value, CultureInfo.InvariantCulture));
            Assert.AreEqual("Nuyen", expense.Element("type")!.Value);
            Assert.AreEqual(ware.Element("guid")!.Value, expense.Element("undo")!.Element("objectid")!.Value);
            Assert.AreEqual(command.Binding.OperationId.ToString("D"),
                purchased.Element("augmentationpurchases")!.Elements("purchase").Single().Attribute("operation")!.Value);
        });
    }

    [DataTestMethod]
    [DataRow("missing-quality")]
    [DataRow("duplicate-quality")]
    [DataRow("empty-quality-id")]
    [DataRow("unknown-quality-source")]
    [DataRow("wrong-quality-name")]
    [DataRow("wrong-quality-definition")]
    [DataRow("forged-quality-bonus")]
    [DataRow("missing-effect")]
    [DataRow("duplicate-effect")]
    [DataRow("unknown-effect")]
    [DataRow("extra-price-effect")]
    [DataRow("extra-essence-effect")]
    [DataRow("wrong-owner")]
    [DataRow("empty-owner")]
    [DataRow("malformed-owner")]
    [DataRow("duplicate-owner")]
    [DataRow("wrong-source")]
    [DataRow("disabled-effect")]
    [DataRow("malformed-enabled")]
    [DataRow("duplicate-enabled")]
    [DataRow("nested-enabled")]
    [DataRow("missing-value")]
    [DataRow("malformed-value")]
    [DataRow("forged-value")]
    [DataRow("forged-target")]
    public void Native_priority_Erased_does_not_admit_unproven_effects_or_quality_bindings(string mutation)
    {
        WithNativePrioritySource(dataPath =>
        {
            string baselineXml = NativePriorityCareerWithErasedXml(dataPath);
            var authority = CreateAuthority(dataPath: dataPath);
            var baseline = authority.PrepareAugmentation(baselineXml, 1, CharacterAugmentationKind.Cyberware);
            Assert.IsTrue(baseline.Exact, string.Join("; ", baseline.Blockers));
            var selection = AugmentationSelection(baseline, "Taste Booster", "Standard") with
                { Rating = 2, MarkupPercent = -20m };
            Assert.IsTrue(authority.QuoteAugmentation(baseline, selection).Allowed);
            var root = XElement.Parse(baselineXml);
            var quality = root.Element("qualities")!.Elements("quality").Single();
            var effect = root.Element("improvements")!.Elements("improvement").Single();
            switch (mutation)
            {
                case "missing-quality": quality.Remove(); break;
                case "duplicate-quality": quality.AddAfterSelf(new XElement(quality)); break;
                case "empty-quality-id": quality.SetElementValue("guid", Guid.Empty); break;
                case "unknown-quality-source": quality.SetElementValue("sourceid", s_InstanceId); break;
                case "wrong-quality-name": quality.SetElementValue("name", "Forged Erased"); break;
                case "wrong-quality-definition":
                    var context = new FileSystemCharacterSourceDataResolver(new OverlayCatalog(dataPath, enabled: false))
                        .TryCreateContext(baselineXml);
                    Assert.IsNotNull(context);
                    Assert.IsTrue(context.TryResolveCareerQualitySource(Guid.Parse("68cfe94a-fa7e-4129-a9b9-b5d73e3ced99"), out var alternate));
                    Assert.IsNotNull(alternate);
                    Assert.AreEqual("Ambidextrous", alternate.Name);
                    Assert.IsTrue(CharacterCreationLegacySourceProjector.TryBuildCareerQualityInstance(alternate.RawSourceXml,
                        alternate.SourceId, Guid.Parse(quality.Element("guid")!.Value), 2, true,
                        out _, out var alternateQuality, out _));
                    // A valid canonical quality identity cannot authorize another quality's effect.
                    quality.ReplaceWith(alternateQuality);
                    break;
                case "forged-quality-bonus": quality.Element("bonus")!.Add(new XElement("cyberwareesscost", "50")); break;
                case "missing-effect": effect.Remove(); break;
                case "duplicate-effect": effect.AddAfterSelf(new XElement(effect)); break;
                case "unknown-effect": effect.SetElementValue("improvementttype", "UnknownEffect"); break;
                case "extra-price-effect":
                case "extra-essence-effect":
                    var extra = new XElement(effect);
                    extra.SetElementValue("improvementttype", mutation == "extra-price-effect" ? "BlackMarketDiscount" : "CyberwareEssCost");
                    extra.SetElementValue("improvedname", mutation == "extra-price-effect" ? "Electronics" : string.Empty);
                    extra.SetElementValue("val", mutation == "extra-price-effect" ? "0" : "50");
                    effect.AddAfterSelf(extra);
                    break;
                case "wrong-owner": effect.SetElementValue("sourcename", s_InstanceId); break;
                case "empty-owner": effect.SetElementValue("sourcename", Guid.Empty); break;
                case "malformed-owner": effect.SetElementValue("sourcename", "not-a-guid"); break;
                case "duplicate-owner": effect.Add(new XElement(effect.Element("sourcename")!)); break;
                case "wrong-source": effect.SetElementValue("improvementsource", "Cyberware"); break;
                case "disabled-effect": effect.SetElementValue("enabled", "False"); break;
                case "malformed-enabled": effect.SetElementValue("enabled", "unknown"); break;
                case "duplicate-enabled": effect.Add(new XElement(effect.Element("enabled")!)); break;
                case "nested-enabled": effect.Element("enabled")!.ReplaceNodes(new XElement("value", "1")); break;
                case "missing-value": effect.Element("val")!.Remove(); break;
                case "malformed-value": effect.SetElementValue("val", "not-a-number"); break;
                case "forged-value": effect.SetElementValue("val", "1"); break;
                case "forged-target": effect.SetElementValue("target", "ESS"); break;
                default: Assert.Fail($"Unknown mutation: {mutation}"); break;
            }
            string xml = root.ToString(SaveOptions.DisableFormatting);
            var preparation = authority.PrepareAugmentation(xml, 1, CharacterAugmentationKind.Cyberware);
            Assert.IsFalse(preparation.Exact, mutation);
            Assert.IsTrue(preparation.Blockers.Count > 0, mutation);
            var quote = authority.QuoteAugmentation(preparation, selection);
            Assert.IsFalse(quote.Allowed, mutation);
            Assert.AreEqual(preparation.Blockers[0], quote.BlockReason);
            Assert.AreEqual(xml, preparation.CharacterXml);

            var ordinary = authority.Prepare(xml, 1);
            Assert.IsFalse(ordinary.Exact, mutation);
            var ordinaryQuote = authority.Quote(ordinary, new(new(Guid.Parse(TasteBoosterId)),
                new(Guid.Parse(StandardGradeId)), 2, 0, false, -20m, false));
            Assert.IsFalse(ordinaryQuote.Exact, mutation);
            Assert.AreEqual(ordinary.Blockers[0], ordinaryQuote.BlockReason);
        });
    }

    [DataTestMethod]
    [DataRow("changed-profile")]
    [DataRow("duplicate-profile")]
    [DataRow("wrong-build-method")]
    [DataRow("missing-marker")]
    [DataRow("changed-marker")]
    [DataRow("duplicate-marker")]
    [DataRow("missing-directory")]
    [DataRow("extra-directory")]
    [DataRow("duplicate-directory")]
    [DataRow("duplicate-directory-container")]
    [DataRow("changed-source-profile")]
    [DataRow("duplicate-source-profile")]
    [DataRow("extra-source-directory")]
    [DataRow("duplicate-source-directory")]
    [DataRow("changed-package")]
    [DataRow("extra-package-file")]
    public void Native_priority_career_rejects_unproven_profile_or_package(string mutation)
    {
        WithNativePrioritySource(dataPath =>
        {
            var authority = CreateAuthority(dataPath: dataPath);
            string xml = NativePriorityCareerXml();
            foreach (var kind in new[] { CharacterAugmentationKind.Bioware, CharacterAugmentationKind.Cyberware })
            {
                var baseline = authority.PrepareAugmentation(xml, 1, kind);
                Assert.IsTrue(baseline.Exact, string.Join("; ", baseline.Blockers));
            }
            var root = XElement.Parse(xml);
            string profilePath = Path.Combine(dataPath, NativeSr5CreationProfiles.SettingsFile);
            var profiles = XDocument.Load(profilePath);
            var profile = profiles.Root!.Element("settings")!.Elements("setting").Single(s =>
                s.Element("id")!.Value == NativeSr5CreationProfiles.Priority);
            var directories = root.Element("customdatadirectorynames")!;
            var sourceDirectories = profile.Element("customdatadirectorynames")!;
            var marker = root.Element(CharacterCreationLifestyleMechanicsRules.CapabilityElement)!;
            string packagePath = Path.Combine(Path.GetDirectoryName(dataPath)!, "customdata", NativeSr5CreationProfiles.PackageDirectory);
            switch (mutation)
            {
                case "changed-profile": root.SetElementValue("settings", NativeSr5CreationProfiles.Karma); break;
                case "duplicate-profile": root.Add(new XElement(root.Element("settings")!)); break;
                case "wrong-build-method": root.SetElementValue("buildmethod", "Karma"); break;
                case "missing-marker": marker.Remove(); break;
                case "changed-marker": marker.Value = "unknown"; break;
                case "duplicate-marker": root.Add(new XElement(marker)); break;
                case "missing-directory": directories.RemoveNodes(); break;
                case "extra-directory": directories.Add(new XElement("directoryname", "Unproven augmentation pack")); break;
                case "duplicate-directory": directories.Add(new XElement(directories.Elements().Single())); break;
                case "duplicate-directory-container": root.Add(new XElement(directories)); break;
                case "changed-source-profile": profile.SetElementValue("buildmethod", "Karma"); profiles.Save(profilePath); break;
                case "duplicate-source-profile": profile.AddAfterSelf(new XElement(profile)); profiles.Save(profilePath); break;
                case "extra-source-directory":
                    sourceDirectories.Add(new XElement("customdatadirectoryname", new XElement("directoryname", "Unproven augmentation pack"),
                        new XElement("enabled", "True"), new XElement("order", "1")));
                    profiles.Save(profilePath);
                    break;
                case "duplicate-source-directory":
                    sourceDirectories.Add(new XElement(sourceDirectories.Elements().Single())); profiles.Save(profilePath); break;
                case "changed-package": File.AppendAllText(Path.Combine(packagePath, "amend_lifestyles.xml"), "\n"); break;
                case "extra-package-file": File.WriteAllText(Path.Combine(packagePath, "amend_bioware.xml"), "<chummer />"); break;
                default: Assert.Fail($"Unknown mutation: {mutation}"); break;
            }
            AssertNativePriorityReviewBlocked(CreateAuthority(dataPath: dataPath), root.ToString(SaveOptions.DisableFormatting));
        });
    }

    [DataTestMethod]
    [DataRow("malformed-flag")]
    [DataRow("duplicate-flag")]
    [DataRow("nested-flag")]
    [DataRow("missing-qualities")]
    [DataRow("missing-improvements")]
    [DataRow("duplicate-qualities")]
    [DataRow("duplicate-improvements")]
    [DataRow("orphan-quality")]
    [DataRow("orphan-improvement")]
    [DataRow("false-with-orphan-quality")]
    [DataRow("false-with-orphan-improvement")]
    [DataRow("conflicting-cache")]
    [DataRow("wrong-owner")]
    [DataRow("suppressed-effect")]
    [DataRow("duplicate-effect")]
    public void Native_priority_career_rejects_malformed_or_unproven_excon_state(string mutation)
    {
        WithNativePrioritySource(dataPath =>
        {
            string baselineXml = NativePriorityCareerXml();
            var authority = CreateAuthority(dataPath: dataPath);
            foreach (var kind in new[] { CharacterAugmentationKind.Bioware, CharacterAugmentationKind.Cyberware })
            {
                var baseline = authority.PrepareAugmentation(baselineXml, 1, kind);
                Assert.IsTrue(baseline.Exact, string.Join("; ", baseline.Blockers));
            }
            var root = XElement.Parse(baselineXml);
            var quality = XElement.Parse("""
                <quality><guid>33333333-3333-4333-8333-333333333333</guid>
                <sourceid>4fe8fa5e-e31b-4126-a880-3e719a0a5820</sourceid><name>Ex-Con</name></quality>
                """);
            var improvement = XElement.Parse("""
                <improvement><improvementttype>ExCon</improvementttype><improvementsource>Quality</improvementsource>
                <sourcename>33333333-3333-4333-8333-333333333333</sourcename><enabled>True</enabled></improvement>
                """);
            switch (mutation)
            {
                case "malformed-flag": root.Add(new XElement("excon", "unknown")); break;
                case "duplicate-flag": root.Add(new XElement("excon", "False"), new XElement("excon", "False")); break;
                case "nested-flag": root.Add(new XElement("excon", new XElement("value", "False"))); break;
                case "missing-qualities": root.Element("qualities")!.Remove(); break;
                case "missing-improvements": root.Element("improvements")!.Remove(); break;
                case "duplicate-qualities": root.Add(new XElement("qualities")); break;
                case "duplicate-improvements": root.Add(new XElement("improvements")); break;
                case "orphan-quality": root.Element("qualities")!.Add(quality); break;
                case "orphan-improvement": root.Element("improvements")!.Add(improvement); break;
                case "false-with-orphan-quality": root.Add(new XElement("excon", "False")); root.Element("qualities")!.Add(quality); break;
                case "false-with-orphan-improvement": root.Add(new XElement("excon", "False")); root.Element("improvements")!.Add(improvement); break;
                case "conflicting-cache":
                case "wrong-owner":
                case "suppressed-effect":
                case "duplicate-effect":
                    root.Element("qualities")!.Add(quality);
                    root.Element("improvements")!.Add(improvement);
                    if (mutation == "conflicting-cache") root.Add(new XElement("excon", "False"));
                    if (mutation == "wrong-owner") improvement.SetElementValue("sourcename", "11111111-1111-4111-8111-111111111111");
                    if (mutation == "suppressed-effect") improvement.SetElementValue("enabled", "False");
                    if (mutation == "duplicate-effect") root.Element("improvements")!.Add(new XElement(improvement));
                    break;
                default: Assert.Fail($"Unknown mutation: {mutation}"); break;
            }
            string xml = root.ToString(SaveOptions.DisableFormatting);
            var resolver = new FileSystemCharacterSourceDataResolver(new OverlayCatalog(dataPath, enabled: false));
            var context = resolver.TryCreateContext(xml);
            Assert.IsNotNull(context, "Ex-Con controls must retain a valid native source selection.");
            if (mutation.EndsWith("orphan-quality", StringComparison.Ordinal))
            {
                Assert.IsTrue(context.TryResolveCareerQualitySource(Guid.Parse("4fe8fa5e-e31b-4126-a880-3e719a0a5820"), out var source));
                Assert.IsNotNull(source);
                Assert.AreEqual("Ex-Con", source.Name);
            }
            AssertNativePriorityReviewBlocked(authority, xml, "Ex-Con");
        });
    }

    [TestMethod]
    public void Native_priority_career_rejects_enabled_content_overlay()
    {
        WithNativePrioritySource(dataPath => AssertNativePriorityReviewBlocked(
            CreateAuthority(withEnabledOverlay: true, dataPath: dataPath), NativePriorityCareerXml(),
            CharacterCyberwarePurchaseBlockers.OverlaysUnsupported));
    }

    [TestMethod]
    public void Pinned_catalog_lists_only_deterministically_admitted_rows()
    {
        FileSystemCharacterCyberwarePurchaseAuthority authority = CreateAuthority();
        CharacterCyberwarePurchasePreparation preparation = authority.Prepare(CharacterXml(), 42);

        Assert.IsTrue(preparation.Exact, string.Join("; ", preparation.Blockers));
        Assert.AreEqual(CharacterCyberwarePurchaseLegacyAuthority.CyberwareXmlSha256, preparation.CyberwareXmlDigest);
        Assert.AreEqual(40, CharacterCyberwarePurchaseLegacyAuthority.Commit.Length);
        Assert.AreEqual(40, CharacterCyberwarePurchaseLegacyAuthority.Tree.Length);
        Assert.AreEqual(64, preparation.CatalogDigest.Length);
        CharacterCyberwarePurchaseCatalogEntry simrig = preparation.Entries.Single(entry =>
            entry.SourceId.Value == Guid.Parse(SimrigId));
        Assert.AreEqual("Simrig", simrig.Name);
        Assert.AreEqual("4000", simrig.CostExpression);
        Assert.AreEqual("0.2", simrig.EssenceExpression);
        Assert.IsTrue(simrig.BlackMarketEligible);
        Assert.IsTrue(simrig.Grades.Any(grade => grade.Id.Value == Guid.Parse(StandardGradeId)));
        Assert.IsFalse(simrig.Grades.Any(grade => string.Equals(grade.Name, "Betaware", StringComparison.Ordinal)));
        Assert.IsTrue(preparation.Exclusions.Any(exclusion =>
            exclusion.SourceId.Value == Guid.Parse(SkilljackId)
            && exclusion.Reason.Contains("unsupported", StringComparison.OrdinalIgnoreCase)));
        Assert.AreNotEqual(simrig.SourceId.Value, simrig.Grades[0].Id.Value);

        string sourcePath = Path.Combine(DataPath(), "cyberware.xml");
        string actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(sourcePath))).ToLowerInvariant();
        Assert.AreEqual(CharacterCyberwarePurchaseLegacyAuthority.CyberwareXmlSha256, actual);
        CollectionAssert.Contains(
            CharacterCyberwarePurchaseLegacyAuthority.CanonicalInputs.ToArray(),
            $"Chummer/Forms/Character Forms/CharacterCareer.cs:{CharacterCyberwarePurchaseLegacyAuthority.CharacterCareerSha256}");
        CollectionAssert.Contains(
            CharacterCyberwarePurchaseLegacyAuthority.CanonicalInputs.ToArray(),
            $"Chummer/Backend/Characters/Character.cs:{CharacterCyberwarePurchaseLegacyAuthority.CharacterSha256}");
        CollectionAssert.Contains(
            CharacterCyberwarePurchaseLegacyAuthority.CanonicalInputs.ToArray(),
            $"Chummer/Backend/Static/Extensions/DecimalExtensions.cs:{CharacterCyberwarePurchaseLegacyAuthority.DecimalExtensionsSha256}");
    }

    [TestMethod]
    public void Quote_commit_restart_and_undo_preserve_cost_hole_nuyen_expense_and_instance_identity()
    {
        FileSystemCharacterCyberwarePurchaseAuthority authority = CreateAuthority();
        string before = CharacterXml();
        CharacterCyberwarePurchasePreparation preparation = authority.Prepare(before, 42);
        CharacterCyberwarePurchaseSelection selection = SimrigSelection(
            blackMarket: true,
            markup: 10m);
        CharacterCyberwarePurchaseQuote quote = authority.Quote(preparation, selection);

        Assert.IsTrue(quote.Exact, quote.BlockReason);
        Assert.AreEqual(4_000m, quote.BaseCost);
        Assert.AreEqual(3_960m, quote.ChargedCost);
        Assert.AreEqual(-3_960m, quote.NuyenDelta);
        Assert.AreEqual(0.2m, quote.InstalledEssence);
        Assert.AreEqual(30, quote.NewEssenceHoleRating);
        Assert.AreEqual(64, quote.QuoteDigest.Length);

        CharacterCyberwarePurchaseCommitResult committed = authority.Commit(
            before,
            42,
            Command(preparation, quote, selection));
        Assert.IsTrue(committed.Committed, committed.BlockReason);
        Assert.AreEqual(43L, committed.NewContentRevision);
        Assert.AreEqual(-3_960m, committed.NuyenDelta);
        Assert.AreEqual(-0.2m, committed.EssenceHoleDelta);
        Assert.AreNotEqual(committed.PreviousCharacterDigest, committed.NewCharacterDigest);
        Assert.IsNotNull(committed.UndoReceipt);
        CharacterCyberwarePurchaseUndoReceipt undoReceipt = committed.UndoReceipt!;
        Assert.AreEqual(committed.NewContentRevision, undoReceipt.ContentRevision);
        Assert.AreEqual(committed.NewCharacterDigest, undoReceipt.CharacterDigest);
        Assert.AreEqual(committed.PreviousContentRevision, undoReceipt.PreviousContentRevision);
        Assert.AreEqual(committed.PreviousCharacterDigest, undoReceipt.PreviousCharacterDigest);
        Assert.AreEqual(10_000m, undoReceipt.PreviousAvailableNuyen);
        Assert.AreEqual(50, undoReceipt.PreviousEssenceHoleRating);
        Assert.IsNull(undoReceipt.PreviousEssenceAntiHoleRating);
        Assert.AreEqual(preparation.CatalogDigest, undoReceipt.CatalogDigest);
        Assert.AreEqual(s_InstanceId, undoReceipt.InstanceId.Value);
        Assert.AreEqual(s_ExpenseId, undoReceipt.ExpenseId);

        XDocument saved = XDocument.Parse(committed.CharacterXml, LoadOptions.None);
        XElement root = saved.Root!;
        Assert.AreEqual("6040.00", root.Element("nuyen")!.Value);
        XElement ware = root.Element("cyberwares")!.Elements("cyberware").Single(node =>
            string.Equals(node.Element("guid")?.Value, s_InstanceId.ToString("D"), StringComparison.Ordinal));
        AssertSavedSimrigExactly(ware);
        XElement expense = root.Element("expenses")!.Elements("expense").Single();
        Assert.AreEqual(s_ExpenseId.ToString("D"), expense.Element("guid")!.Value);
        Assert.AreEqual("-3960.00", expense.Element("amount")!.Value);
        Assert.AreEqual("Nuyen", expense.Element("type")!.Value);
        Assert.AreEqual("AddCyberware", expense.Element("undo")!.Element("nuyentype")!.Value);
        Assert.AreEqual(s_InstanceId.ToString("D"), expense.Element("undo")!.Element("objectid")!.Value);
        Assert.AreNotEqual(ware.Element("sourceid")!.Value, ware.Element("guid")!.Value);
        Assert.AreEqual("30", root.Element("cyberwares")!.Elements("cyberware").Single(node =>
            string.Equals(node.Element("sourceid")?.Value, HoleSourceId, StringComparison.Ordinal)).Element("rating")!.Value);

        CharacterCyberwarePurchasePreparation restarted = authority.Prepare(committed.CharacterXml, 43);
        Assert.IsTrue(restarted.Exact, string.Join("; ", restarted.Blockers));
        Assert.AreEqual(committed.NewCharacterDigest, restarted.CharacterDigest);
        Assert.AreEqual(preparation.CatalogDigest, restarted.CatalogDigest);

        CharacterCyberwarePurchaseCommitResult undone = authority.Undo(
            committed.CharacterXml,
            43,
            new CharacterCyberwarePurchaseUndoCommand(undoReceipt));
        Assert.IsTrue(undone.Committed, undone.BlockReason);
        XDocument afterUndo = XDocument.Parse(undone.CharacterXml, LoadOptions.None);
        Assert.AreEqual("10000.00", afterUndo.Root!.Element("nuyen")!.Value);
        Assert.IsFalse(afterUndo.Root.Element("cyberwares")!.Elements("cyberware").Any(node =>
            string.Equals(node.Element("guid")?.Value, s_InstanceId.ToString("D"), StringComparison.Ordinal)));
        Assert.IsFalse(afterUndo.Root.Element("expenses")!.Elements("expense").Any());
        Assert.AreEqual("30", afterUndo.Root.Element("cyberwares")!.Elements("cyberware").Single().Element("rating")!.Value,
            "Chummer5 undo deletes with increase-Essence-Hole=false, so the consumed Hole remains consumed.");
    }

    [TestMethod]
    public void Every_stale_or_colliding_commit_is_before_or_after_atomic()
    {
        FileSystemCharacterCyberwarePurchaseAuthority authority = CreateAuthority();
        string before = CharacterXml();
        CharacterCyberwarePurchasePreparation preparation = authority.Prepare(before, 7);
        CharacterCyberwarePurchaseSelection selection = SimrigSelection();
        CharacterCyberwarePurchaseQuote quote = authority.Quote(preparation, selection);
        CharacterCyberwarePurchaseCommand valid = Command(preparation, quote, selection);

        CharacterCyberwarePurchaseCommand[] hostile =
        [
            valid with { ExpectedContentRevision = 8 },
            valid with { ExpectedCharacterDigest = new string('0', 64) },
            valid with { ExpectedCatalogDigest = new string('1', 64) },
            valid with { ExpectedQuoteDigest = new string('2', 64) },
            valid with { NewInstanceId = new CharacterCyberwareInstanceId(Guid.Parse(SimrigId)) },
            valid with { NewInstanceId = new CharacterCyberwareInstanceId(Guid.Parse(StandardGradeId)) },
            valid with { NewExpenseId = s_InstanceId },
            valid with { ExpenseDate = valid.ExpenseDate.ToOffset(TimeSpan.FromHours(1)) }
        ];
        foreach (CharacterCyberwarePurchaseCommand command in hostile)
        {
            CharacterCyberwarePurchaseCommitResult result = authority.Commit(before, 7, command);
            Assert.IsFalse(result.Committed);
            Assert.AreEqual(before, result.CharacterXml);
            Assert.AreEqual(result.PreviousCharacterDigest, result.NewCharacterDigest);
            Assert.AreEqual(7L, result.NewContentRevision);
        }

        string ambiguous = before.Replace("<expenses />", "<expenses /><expenses />", StringComparison.Ordinal);
        CharacterCyberwarePurchasePreparation ambiguousPreparation = authority.Prepare(ambiguous, 7);
        CharacterCyberwarePurchaseQuote ambiguousQuote = authority.Quote(ambiguousPreparation, selection);
        CharacterCyberwarePurchaseCommitResult ambiguousResult = authority.Commit(
            ambiguous,
            7,
            Command(ambiguousPreparation, ambiguousQuote, selection));
        Assert.IsFalse(ambiguousResult.Committed);
        Assert.AreEqual(ambiguous, ambiguousResult.CharacterXml);
    }

    [TestMethod]
    public void Career_profile_and_unsupported_source_gates_never_fall_back_to_quick_add()
    {
        FileSystemCharacterCyberwarePurchaseAuthority authority = CreateAuthority();
        string pending = CharacterXml().Replace("<created>True</created>", "<created>False</created>", StringComparison.Ordinal);
        CharacterCyberwarePurchasePreparation pendingPreparation = authority.Prepare(pending, 1);
        Assert.IsFalse(pendingPreparation.Exact);
        CollectionAssert.Contains(pendingPreparation.Blockers.ToArray(), CharacterCyberwarePurchaseBlockers.NotCareer);

        string improved = CharacterXml().Replace(
            "<improvements />",
            "<improvements><improvement><improvementttype>CyberwareEssCost</improvementttype></improvement></improvements>",
            StringComparison.Ordinal);
        CharacterCyberwarePurchasePreparation improvedPreparation = authority.Prepare(improved, 1);
        Assert.IsFalse(improvedPreparation.Exact);
        CollectionAssert.Contains(improvedPreparation.Blockers.ToArray(), CharacterCyberwarePurchaseBlockers.ImprovementsUnsupported);

        CharacterCyberwarePurchasePreparation exact = authority.Prepare(CharacterXml(), 1);
        var unsupported = new CharacterCyberwarePurchaseSelection(
            new CharacterCyberwareSourceId(Guid.Parse(SkilljackId)),
            new CharacterCyberwareGradeId(Guid.Parse(StandardGradeId)),
            Rating: 1,
            EssenceDiscountPercent: 0,
            BlackMarketDiscount: false,
            MarkupPercent: 0m,
            FreeCost: false);
        CharacterCyberwarePurchaseQuote quote = authority.Quote(exact, unsupported);
        Assert.IsFalse(quote.Exact);
        Assert.AreEqual(0m, quote.NuyenDelta);

        CharacterCyberwarePurchasePreparation overlaid = CreateAuthority(withEnabledOverlay: true)
            .Prepare(CharacterXml(), 1);
        Assert.IsFalse(overlaid.Exact);
        CollectionAssert.Contains(overlaid.Blockers.ToArray(), CharacterCyberwarePurchaseBlockers.OverlaysUnsupported);

        CharacterCyberwarePurchasePreparation exCon = authority.Prepare(
            CharacterXml().Replace("<excon>False</excon>", "<excon>True</excon>", StringComparison.Ordinal),
            1);
        Assert.IsFalse(exCon.Entries.Any(entry => entry.SourceId.Value == Guid.Parse(SimrigId)));
        Assert.IsTrue(exCon.Exclusions.Any(exclusion =>
            exclusion.SourceId.Value == Guid.Parse(SimrigId)
            && exclusion.Reason.Contains("Ex-Con", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void Quote_rejects_unbound_selection_values_and_digests_are_deterministic()
    {
        FileSystemCharacterCyberwarePurchaseAuthority authority = CreateAuthority();
        CharacterCyberwarePurchasePreparation first = authority.Prepare(CharacterXml(), 11);
        CharacterCyberwarePurchasePreparation second = authority.Prepare(CharacterXml(), 11);
        Assert.AreEqual(first.CharacterDigest, second.CharacterDigest);
        Assert.AreEqual(first.CatalogDigest, second.CatalogDigest);
        Assert.AreEqual(
            authority.Quote(first, SimrigSelection()).QuoteDigest,
            authority.Quote(second, SimrigSelection()).QuoteDigest);

        CharacterCyberwarePurchaseSelection[] hostile =
        [
            SimrigSelection() with { Rating = 1 },
            SimrigSelection() with { MarkupPercent = -99.01m },
            SimrigSelection() with { MarkupPercent = 1000.01m },
            SimrigSelection() with { MarkupPercent = 0.001m },
            SimrigSelection() with { EssenceDiscountPercent = 1 },
            SimrigSelection() with { SourceId = new CharacterCyberwareSourceId(Guid.Empty) },
            SimrigSelection() with { GradeId = new CharacterCyberwareGradeId(Guid.Empty) }
        ];
        foreach (CharacterCyberwarePurchaseSelection selection in hostile)
            Assert.IsFalse(authority.Quote(first, selection).Exact);
    }

    [TestMethod]
    public void Essence_hole_fractional_centi_rounding_matches_pinned_standard_round_for_both_profiles()
    {
        FileSystemCharacterCyberwarePurchaseAuthority authority = CreateAuthority();
        CharacterCyberwarePurchasePreparation preparation = authority.Prepare(CharacterXml(), 9);

        CharacterCyberwarePurchaseQuote exactCenti = FractionalQuote(authority, preparation, "0.0100", true, 2);
        Assert.AreEqual(0.0100m, exactCenti.InstalledEssence);
        Assert.AreEqual(49, exactCenti.NewEssenceHoleRating);

        CharacterCyberwarePurchaseQuote fractionalCenti = FractionalQuote(authority, preparation, "0.0101", true, 2);
        Assert.AreEqual(0.0101m, fractionalCenti.InstalledEssence);
        Assert.AreEqual(48, fractionalCenti.NewEssenceHoleRating,
            "Pinned StandardRound ceilings every positive fractional centi-Essence value.");

        CharacterCyberwarePurchaseQuote internallyRoundedDown = FractionalQuote(
            authority,
            preparation,
            "0.0101",
            doNotRoundInternally: false,
            essenceDecimals: 2);
        Assert.AreEqual(0.01m, internallyRoundedDown.InstalledEssence);
        Assert.AreEqual(49, internallyRoundedDown.NewEssenceHoleRating);

        CharacterCyberwarePurchaseQuote internallyRoundedUp = FractionalQuote(
            authority,
            preparation,
            "0.015",
            doNotRoundInternally: false,
            essenceDecimals: 2);
        Assert.AreEqual(0.02m, internallyRoundedUp.InstalledEssence);
        Assert.AreEqual(48, internallyRoundedUp.NewEssenceHoleRating);

        Assert.AreEqual(2, CharacterCyberwarePurchaseRules.StandardRound(1.0001m));
        Assert.AreEqual(-2, CharacterCyberwarePurchaseRules.StandardRound(-1.0001m));
        Assert.AreEqual(1, CharacterCyberwarePurchaseRules.StandardRound(1m));
    }

    [TestMethod]
    public void Purchase_at_or_beyond_remaining_hole_removes_it_and_receipt_undo_stays_exact()
    {
        foreach (int initialHole in new[] { 20, 19 })
        {
            FileSystemCharacterCyberwarePurchaseAuthority authority = CreateAuthority();
            string before = CharacterXml().Replace(
                "<rating>50</rating>",
                $"<rating>{initialHole}</rating>",
                StringComparison.Ordinal);
            CharacterCyberwarePurchasePreparation preparation = authority.Prepare(before, 30);
            CharacterCyberwarePurchaseSelection selection = SimrigSelection();
            CharacterCyberwarePurchaseQuote quote = authority.Quote(preparation, selection);
            Assert.IsTrue(quote.Exact, quote.BlockReason);
            Assert.AreEqual(0, quote.NewEssenceHoleRating);

            CharacterCyberwarePurchaseCommitResult committed = authority.Commit(
                before,
                30,
                Command(preparation, quote, selection));
            Assert.IsTrue(committed.Committed, committed.BlockReason);
            XDocument saved = XDocument.Parse(committed.CharacterXml, LoadOptions.None);
            Assert.IsFalse(saved.Root!.Element("cyberwares")!.Elements("cyberware").Any(node =>
                string.Equals(node.Element("sourceid")?.Value, HoleSourceId, StringComparison.Ordinal)));

            CharacterCyberwarePurchaseCommitResult undone = authority.Undo(
                committed.CharacterXml,
                31,
                new CharacterCyberwarePurchaseUndoCommand(committed.UndoReceipt));
            Assert.IsTrue(undone.Committed, undone.BlockReason);
            XDocument afterUndo = XDocument.Parse(undone.CharacterXml, LoadOptions.None);
            Assert.IsFalse(afterUndo.Root!.Element("cyberwares")!.Elements("cyberware").Any(node =>
                string.Equals(node.Element("sourceid")?.Value, HoleSourceId, StringComparison.Ordinal)),
                "Pinned Chummer5 undo does not recreate a consumed Essence Hole.");
        }
    }

    [TestMethod]
    public void Undo_requires_fresh_career_source_and_exact_commit_receipt_under_hostile_xml()
    {
        FileSystemCharacterCyberwarePurchaseAuthority authority = CreateAuthority();
        string before = CharacterXml();
        CharacterCyberwarePurchasePreparation preparation = authority.Prepare(before, 20);
        CharacterCyberwarePurchaseSelection selection = SimrigSelection(blackMarket: true, markup: 10m);
        CharacterCyberwarePurchaseQuote quote = authority.Quote(preparation, selection);
        CharacterCyberwarePurchaseCommitResult committed = authority.Commit(
            before,
            20,
            Command(preparation, quote, selection));
        Assert.IsTrue(committed.Committed, committed.BlockReason);
        CharacterCyberwarePurchaseUndoReceipt receipt = committed.UndoReceipt!;

        CharacterCyberwarePurchaseCommitResult missingReceipt = authority.Undo(
            committed.CharacterXml,
            21,
            new CharacterCyberwarePurchaseUndoCommand(null));
        Assert.IsFalse(missingReceipt.Committed);
        Assert.AreEqual(committed.CharacterXml, missingReceipt.CharacterXml);

        AssertUndoBlocked(
            authority,
            committed.CharacterXml.Replace("<created>True</created>", "<created>False</created>", StringComparison.Ordinal),
            21,
            receipt);
        AssertUndoBlocked(
            authority,
            committed.CharacterXml.Replace("<character>", "<runner>", StringComparison.Ordinal)
                .Replace("</character>", "</runner>", StringComparison.Ordinal),
            21,
            receipt);
        AssertUndoBlocked(authority, "<character>", 21, receipt);
        AssertUndoBlocked(authority, string.Empty, 21, receipt);

        CharacterCyberwarePurchaseUndoReceipt staleCatalog = SealReceipt(receipt with
        {
            CatalogDigest = new string('0', 64)
        });
        AssertUndoBlocked(authority, committed.CharacterXml, 21, staleCatalog);

        CharacterCyberwarePurchaseUndoReceipt alteredSource = SealReceipt(receipt with
        {
            SourceId = new CharacterCyberwareSourceId(Guid.Parse(SkilljackId)),
            Selection = receipt.Selection with
            {
                SourceId = new CharacterCyberwareSourceId(Guid.Parse(SkilljackId))
            }
        });
        AssertUndoBlocked(authority, committed.CharacterXml, 21, alteredSource);

        CharacterCyberwarePurchaseUndoReceipt alteredPreviousAuthority = SealReceipt(receipt with
        {
            PreviousAvailableNuyen = receipt.PreviousAvailableNuyen + 1m,
            PreviousEssenceHoleRating = receipt.PreviousEssenceHoleRating + 1
        });
        AssertUndoBlocked(authority, committed.CharacterXml, 21, alteredPreviousAuthority);

        XDocument duplicateWareDocument = XDocument.Parse(committed.CharacterXml, LoadOptions.None);
        XElement duplicateWare = duplicateWareDocument.Root!.Element("cyberwares")!.Elements("cyberware")
            .Single(node => node.Element("guid")?.Value == s_InstanceId.ToString("D"));
        duplicateWare.AddAfterSelf(new XElement(duplicateWare));
        string duplicateWareXml = duplicateWareDocument.ToString(SaveOptions.DisableFormatting);
        AssertUndoBlocked(
            authority,
            duplicateWareXml,
            21,
            SealReceipt(receipt with
            {
                CharacterDigest = CharacterCyberwarePurchaseRules.ComputeCharacterDigest(duplicateWareXml)
            }));

        XDocument duplicateExpenseDocument = XDocument.Parse(committed.CharacterXml, LoadOptions.None);
        XElement duplicateExpense = duplicateExpenseDocument.Root!.Element("expenses")!.Elements("expense").Single();
        duplicateExpense.AddAfterSelf(new XElement(duplicateExpense));
        string duplicateExpenseXml = duplicateExpenseDocument.ToString(SaveOptions.DisableFormatting);
        AssertUndoBlocked(
            authority,
            duplicateExpenseXml,
            21,
            SealReceipt(receipt with
            {
                CharacterDigest = CharacterCyberwarePurchaseRules.ComputeCharacterDigest(duplicateExpenseXml)
            }));

        XDocument alteredWareDocument = XDocument.Parse(committed.CharacterXml, LoadOptions.None);
        XElement alteredWare = alteredWareDocument.Root!.Element("cyberwares")!.Elements("cyberware")
            .Single(node => node.Element("guid")?.Value == s_InstanceId.ToString("D"));
        alteredWare.Element("notes")!.Value = "altered";
        string alteredWareXml = alteredWareDocument.ToString(SaveOptions.DisableFormatting);
        AssertUndoBlocked(
            authority,
            alteredWareXml,
            21,
            SealReceipt(receipt with
            {
                CharacterDigest = CharacterCyberwarePurchaseRules.ComputeCharacterDigest(alteredWareXml),
                CyberwareXmlDigest = ElementDigest(alteredWare)
            }));

        XDocument alteredExpenseDocument = XDocument.Parse(committed.CharacterXml, LoadOptions.None);
        XElement alteredExpense = alteredExpenseDocument.Root!.Element("expenses")!.Element("expense")!;
        alteredExpense.Element("refund")!.Value = "True";
        string alteredExpenseXml = alteredExpenseDocument.ToString(SaveOptions.DisableFormatting);
        AssertUndoBlocked(
            authority,
            alteredExpenseXml,
            21,
            SealReceipt(receipt with
            {
                CharacterDigest = CharacterCyberwarePurchaseRules.ComputeCharacterDigest(alteredExpenseXml),
                ExpenseXmlDigest = ElementDigest(alteredExpense)
            }));

        CharacterCyberwarePurchaseCommitResult undone = authority.Undo(
            committed.CharacterXml,
            21,
            new CharacterCyberwarePurchaseUndoCommand(receipt));
        Assert.IsTrue(undone.Committed, undone.BlockReason);
        CharacterCyberwarePurchaseUndoReceipt reentry = SealReceipt(receipt with
        {
            ContentRevision = undone.NewContentRevision,
            CharacterDigest = undone.NewCharacterDigest
        });
        AssertUndoBlocked(authority, undone.CharacterXml, undone.NewContentRevision, reentry);
    }

    [TestMethod]
    public void Changed_catalog_bytes_fail_closed_before_any_row_is_admitted()
    {
        string temporary = Path.Combine(Path.GetTempPath(), $"chummer-cyberware-pin-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporary);
        try
        {
            File.WriteAllText(Path.Combine(temporary, "cyberware.xml"), "<chummer />");
            var overlays = new OverlayCatalog(temporary, enabled: false);
            var authority = new FileSystemCharacterCyberwarePurchaseAuthority(
                overlays,
                new FileSystemCharacterSourceDataResolver(overlays));

            CharacterCyberwarePurchasePreparation preparation = authority.Prepare(CharacterXml(), 3);

            Assert.IsFalse(preparation.Exact);
            CollectionAssert.Contains(
                preparation.Blockers.ToArray(),
                CharacterCyberwarePurchaseBlockers.PinnedCatalogMismatch);
            Assert.AreEqual(0, preparation.Entries.Count);
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }

    [TestMethod]
    public void Prepare_hashes_and_parses_one_immutable_catalog_snapshot()
    {
        string temporary = Path.Combine(Path.GetTempPath(), $"chummer-cyberware-snapshot-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporary);
        try
        {
            string sourcePath = Path.Combine(DataPath(), "cyberware.xml");
            string temporaryPath = Path.Combine(temporary, "cyberware.xml");
            File.Copy(sourcePath, temporaryPath);
            File.Copy(Path.Combine(DataPath(), "settings.xml"), Path.Combine(temporary, "settings.xml"));
            int reads = 0;
            byte[] ReadThenSwap(string path)
            {
                Assert.AreEqual(temporaryPath, path);
                reads++;
                byte[] snapshot = File.ReadAllBytes(path);
                File.WriteAllText(path, "<chummer />");
                return snapshot;
            }

            var overlays = new OverlayCatalog(temporary, enabled: false);
            var sourceOverlays = new OverlayCatalog(DataPath(), enabled: false);
            var authority = new FileSystemCharacterCyberwarePurchaseAuthority(
                overlays,
                new FileSystemCharacterSourceDataResolver(sourceOverlays),
                ReadThenSwap);

            CharacterCyberwarePurchasePreparation preparation = authority.Prepare(CharacterXml(), 3);

            Assert.AreEqual(1, reads);
            Assert.IsTrue(preparation.Exact, string.Join("; ", preparation.Blockers));
            Assert.AreEqual(CharacterCyberwarePurchaseLegacyAuthority.CyberwareXmlSha256,
                preparation.CyberwareXmlDigest);
            Assert.IsTrue(preparation.Entries.Any(entry => entry.SourceId.Value == Guid.Parse(SimrigId)));
            string swappedDigest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(temporaryPath)))
                .ToLowerInvariant();
            Assert.AreNotEqual(preparation.CyberwareXmlDigest, swappedDigest);
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }

    [TestMethod]
    public void Null_commit_selection_is_blocked_without_mutation()
    {
        FileSystemCharacterCyberwarePurchaseAuthority authority = CreateAuthority();
        string before = CharacterXml();
        CharacterCyberwarePurchasePreparation preparation = authority.Prepare(before, 42);
        CharacterCyberwarePurchaseSelection selection = SimrigSelection();
        CharacterCyberwarePurchaseQuote quote = authority.Quote(preparation, selection);
        CharacterCyberwarePurchaseCommand command = Command(preparation, quote, selection) with
        {
            Selection = null!
        };

        CharacterCyberwarePurchaseCommitResult result = authority.Commit(before, 42, command);

        Assert.IsFalse(result.Committed);
        Assert.AreEqual(CharacterCyberwarePurchaseBlockers.IdentityInvalid, result.BlockReason);
        Assert.AreEqual(before, result.CharacterXml);
        Assert.AreEqual(42L, result.NewContentRevision);
        Assert.AreEqual(result.PreviousCharacterDigest, result.NewCharacterDigest);
    }

    private const string AdapsinId = "3f8b9030-662e-4212-8f30-5aa394a41568";

    [TestMethod]
    public void Adapsin_purchase_is_owned_single_and_retains_old_Career_Essence_snapshots()
    {
        WithAdapsinAuthority((authority, _) =>
        {
            string initial = AdapsinCharacterXml();
            var before = authority.PrepareAugmentation(initial, 10, CharacterAugmentationKind.Cyberware);
            Assert.IsTrue(before.Exact, string.Join("; ", before.Blockers));
            var oldSelection = AugmentationSelection(before, "Simrig", "Alphaware");
            var oldQuote = authority.QuoteAugmentation(before, oldSelection);
            Assert.IsTrue(oldQuote.Allowed, oldQuote.BlockReason);
            Assert.AreEqual(0.16m, oldQuote.InstalledEssence);
            var oldPurchase = authority.MaterializeAugmentation(initial, 10, AugmentationCommand(before, oldQuote));
            Assert.IsTrue(oldPurchase.Applied, oldPurchase.BlockReason);
            var oldWare = XElement.Parse(oldPurchase.CharacterXml).Element("cyberwares")!.Elements("cyberware").Single();
            oldWare.SetElementValue("notes", "Preserve this imported note");
            // Imported Career nonretroactive modifiers are charged as saved.
            oldWare.SetElementValue("extraessadditivemultiplier", "-0.1");
            oldWare.SetElementValue("extraessmultiplicativemultiplier", "0.8");
            var original = XElement.Parse(oldPurchase.CharacterXml);
            original.Element("cyberwares")!.ReplaceNodes(new XElement(oldWare));
            original.Add(new XElement("vendor-extension", new XAttribute("version", "1"), "opaque data"));
            string xml = original.ToString(SaveOptions.DisableFormatting);
            var preparation = authority.PrepareAugmentation(xml, 11, CharacterAugmentationKind.Bioware);
            Assert.IsTrue(preparation.Exact, string.Join("; ", preparation.Blockers));
            Assert.AreEqual(5.89m, preparation.CurrentEssence); // Round(.2 * (.8-.1) * .8) = .11.
            var selection = AugmentationSelection(preparation, "Adapsin", "None");
            var quote = authority.QuoteAugmentation(preparation, selection);
            Assert.IsTrue(quote.Allowed, quote.BlockReason);
            Assert.AreEqual(30_000m, quote.ChargedCost);
            Assert.AreEqual(0.2m, quote.InstalledEssence);
            Assert.AreEqual(5.69m, quote.NewEssence);
            Assert.AreEqual("Adapsin", quote.Effects.Single().Type);
            Assert.AreEqual("adapsin", quote.Effects.Single().UniqueName);
            Assert.IsFalse(authority.QuoteAugmentation(preparation, selection with { Quantity = 2 }).Allowed);
            Assert.IsFalse(authority.QuoteAugmentation(preparation, selection with { GradeId = Guid.Parse(StandardGradeId) }).Allowed);
            var command = AugmentationCommand(preparation, quote);
            var purchased = authority.MaterializeAugmentation(xml, 11, command);
            Assert.IsTrue(purchased.Applied, purchased.BlockReason);
            var saved = XElement.Parse(purchased.CharacterXml);
            var treatment = saved.Element("cyberwares")!.Elements("cyberware").Single(w => w.Element("sourceid")!.Value == AdapsinId);
            Assert.AreEqual("True", treatment.Element("isgeneware")!.Value);
            Assert.AreEqual("None", treatment.Element("grade")!.Value);
            Assert.IsTrue(XNode.DeepEquals(oldWare, saved.Element("cyberwares")!.Elements("cyberware")
                .Single(w => w.Element("guid")!.Value == oldWare.Element("guid")!.Value)));
            Assert.IsTrue(XNode.DeepEquals(original.Element("vendor-extension"), saved.Element("vendor-extension")));
            var effect = saved.Element("improvements")!.Elements("improvement").Single();
            Assert.AreEqual(treatment.Element("guid")!.Value, effect.Element("sourcename")!.Value);
            Assert.AreEqual("Bioware", effect.Element("improvementsource")!.Value);
            Assert.AreEqual("Adapsin", effect.Element("improvementttype")!.Value);
            Assert.AreEqual("adapsin", effect.Element("unique")!.Value);
            Assert.AreEqual("0", effect.Element("val")!.Value);
            var cold = authority.PrepareAugmentation(saved.ToString(), 12, CharacterAugmentationKind.Bioware);
            Assert.IsTrue(cold.Exact, string.Join("; ", cold.Blockers));
            Assert.AreEqual(quote.NewEssence, cold.CurrentEssence);
            Assert.IsFalse(authority.QuoteAugmentation(cold, selection).Allowed);
            var recovered = authority.LookupAugmentation(saved.ToString(), command.Binding);
            Assert.IsTrue(recovered.AlreadyApplied, recovered.BlockReason);
            Assert.AreEqual(purchased.Receipt!.ReceiptDigest, recovered.Receipt!.ReceiptDigest);
        });
    }

    [TestMethod]
    public void Adapsin_grades_use_canonical_multipliers_once_and_keep_grade_and_source_guards()
    {
        WithAdapsinAuthority((authority, _) =>
        {
            string initial = AdapsinCharacterXml();
            var absent = authority.PrepareAugmentation(initial, 1, CharacterAugmentationKind.Cyberware);
            var simrig = absent.Entries.Single(e => e.Name == "Simrig");
            Assert.IsFalse(simrig.Grades.Any(g => g.Name.Contains("Adapsin", StringComparison.Ordinal)));
            var unearned = AugmentationSelection(absent, "Simrig", "Standard") with
                { GradeId = Guid.Parse("5fc14253-7bf8-4266-af24-072607a86d45") };
            Assert.IsFalse(authority.QuoteAugmentation(absent, unearned).Allowed);
            string installed = InstallAdapsin(authority, initial);
            var available = authority.PrepareAugmentation(installed, 2, CharacterAugmentationKind.Cyberware);
            Assert.IsTrue(available.Exact, string.Join("; ", available.Blockers));
            simrig = available.Entries.Single(e => e.Name == "Simrig");
            foreach (var (grade, multiplier, essence) in new[]
                { ("Standard (Adapsin)", .9m, .18m), ("Used (Adapsin)", 1.125m, .23m), ("Alphaware (Adapsin)", .7m, .14m) })
            {
                Assert.AreEqual(multiplier, simrig.Grades.Single(g => g.Name == grade).EssenceMultiplier);
                var quote = authority.QuoteAugmentation(available, AugmentationSelection(available, "Simrig", grade));
                Assert.IsTrue(quote.Allowed, quote.BlockReason);
                Assert.AreEqual(essence, quote.InstalledEssence);
                Assert.AreEqual(5.8m - essence, quote.NewEssence);
                var applied = authority.MaterializeAugmentation(installed, 2, AugmentationCommand(available, quote));
                Assert.IsTrue(applied.Applied, applied.BlockReason);
                var cold = authority.PrepareAugmentation(applied.CharacterXml, 3, CharacterAugmentationKind.Bioware);
                Assert.IsTrue(cold.Exact, string.Join("; ", cold.Blockers));
                Assert.AreEqual(quote.NewEssence, cold.CurrentEssence);
                var ware = XElement.Parse(applied.CharacterXml).Element("cyberwares")!.Elements("cyberware")
                    .Single(w => w.Element("sourceid")!.Value == SimrigId);
                Assert.AreEqual(grade, ware.Element("grade")!.Value);
                Assert.AreEqual("0", ware.Element("extraessadditivemultiplier")!.Value);
                Assert.AreEqual("1", ware.Element("extraessmultiplicativemultiplier")!.Value);
                var forged = XElement.Parse(applied.CharacterXml);
                forged.Element("cyberwares")!.Elements("cyberware").Single(w => w.Element("sourceid")!.Value == SimrigId)
                    .SetElementValue("grade", "Standard (Burnout's Way) (Adapsin)");
                Assert.IsFalse(authority.PrepareAugmentation(forged.ToString(), 3, CharacterAugmentationKind.Bioware).Exact,
                    "An installed combined grade is not earned by Adapsin alone.");
            }
            // The profile bans Betaware: its Adapsin suffix must not evade that ban.
            Assert.IsFalse(simrig.Grades.Any(g => g.Name.StartsWith("Betaware", StringComparison.Ordinal)));
            Assert.IsFalse(simrig.Grades.Any(g => g.Name.Contains("Burnout", StringComparison.Ordinal)
                || g.Name.StartsWith("Omegaware", StringComparison.Ordinal) || g.Name.StartsWith("Greyware", StringComparison.Ordinal)));
            var spoofed = XElement.Parse(installed);
            spoofed.Add(new XElement("qualities", new XElement("quality", new XElement("name", "The Burnout's Way"))));
            var spoofedGrades = authority.PrepareAugmentation(spoofed.ToString(), 2, CharacterAugmentationKind.Cyberware);
            Assert.IsFalse(spoofedGrades.Entries.SelectMany(e => e.Grades).Any(g => g.Name.Contains("Burnout", StringComparison.Ordinal)));
            CollectionAssert.AreEqual(absent.Entries.Select(e => e.SourceId).ToArray(), available.Entries.Select(e => e.SourceId).ToArray(),
                "A grade entitlement must not admit modular, paired or complex source rows.");
            var bio = authority.PrepareAugmentation(installed, 2, CharacterAugmentationKind.Bioware);
            Assert.IsFalse(bio.Entries.SelectMany(e => e.Grades).Any(g => g.Name.Contains("Adapsin", StringComparison.Ordinal)));
            Assert.IsFalse(authority.Prepare(installed, 2).Exact, "The historical Cyberware-only operation does not own special effects.");
        });
    }

    [TestMethod]
    public void Adapsin_orphan_duplicate_disabled_and_forged_owners_do_not_unlock_grades()
    {
        WithAdapsinAuthority((authority, _) =>
        {
            string installed = InstallAdapsin(authority, AdapsinCharacterXml());
            foreach (Action<XElement> corrupt in new Action<XElement>[]
            {
                r => r.Element("cyberwares")!.RemoveNodes(),
                r => r.Element("improvements")!.RemoveNodes(),
                r => r.Element("improvements")!.Add(new XElement(r.Element("improvements")!.Elements().Single())),
                r => r.Element("cyberwares")!.Add(new XElement(r.Element("cyberwares")!.Elements().Single())),
                r => r.Element("improvements")!.Elements().Single().SetElementValue("sourcename", Guid.NewGuid()),
                r => r.Element("improvements")!.Elements().Single().SetElementValue("enabled", "0"),
                r => r.Element("improvements")!.Elements().Single().SetElementValue("val", "0.9"),
                r => r.Element("improvements")!.Elements().Single().SetElementValue("improvementsource", "Quality"),
                r => r.Element("cyberwares")!.Elements().Single().SetElementValue("sourceid", Guid.NewGuid()),
                r => r.Element("cyberwares")!.Elements().Single().SetElementValue("grade", "Standard"),
                r => r.Element("cyberwares")!.Elements().Single().SetElementValue("isgeneware", "False"),
                r => r.Element("cyberwares")!.Elements().Single().Element("bonus")!.Add(new XElement("adapsin"))
            })
            {
                var root = XElement.Parse(installed);
                corrupt(root);
                foreach (var kind in new[] { CharacterAugmentationKind.Cyberware, CharacterAugmentationKind.Bioware })
                {
                    var denied = authority.PrepareAugmentation(root.ToString(), 2, kind);
                    Assert.IsFalse(denied.Exact, "Forged Adapsin state admitted for " + kind);
                    Assert.IsFalse(authority.QuoteAugmentation(denied, new(kind, Guid.Parse(SimrigId),
                        Guid.Parse("5fc14253-7bf8-4266-af24-072607a86d45"), 0, 1, 0, false, 0, false)).Allowed);
                }
            }
        });
    }

    [TestMethod]
    public void Adapsin_preview_is_read_only_and_stale_confirmation_cannot_apply()
    {
        WithAdapsinAuthority((authority, directory) =>
        {
            string xml = AdapsinCharacterXml();
            var prepared = authority.PrepareAugmentation(xml, 1, CharacterAugmentationKind.Bioware);
            var selection = AugmentationSelection(prepared, "Adapsin", "None");
            var quote = authority.QuoteAugmentation(prepared, selection);
            Assert.IsTrue(quote.Allowed, quote.BlockReason);
            Assert.AreEqual(xml, prepared.CharacterXml); // Cancel by discarding the preview.
            var command = AugmentationCommand(prepared, quote);
            Assert.IsFalse(authority.LookupAugmentation(xml, command.Binding).AlreadyApplied);
            foreach (var denied in new[]
            {
                authority.MaterializeAugmentation(xml, 2, command),
                authority.MaterializeAugmentation(xml.Replace("100000", "99999", StringComparison.Ordinal), 1, command),
                authority.MaterializeAugmentation(xml, 1, command with { ExpectedQuoteDigest = new string('a', 64) }),
                authority.MaterializeAugmentation(xml, 1, command with { Selection = selection with { Quantity = 2 } })
            })
            {
                Assert.IsFalse(denied.Applied);
                Assert.IsNull(denied.Receipt);
            }
            string profilePath = Path.Combine(directory, "settings.xml");
            var profiles = XDocument.Load(profilePath);
            profiles.Root!.Element("settings")!.Elements("setting").Single(s => s.Element("id")!.Value == ProfileId)
                .Element("books")!.Elements("book").Where(b => b.Value == "CF").Remove();
            profiles.Save(profilePath);
            var freshOverlays = new OverlayCatalog(directory, enabled: false);
            var fresh = new FileSystemCharacterCyberwarePurchaseAuthority(freshOverlays, new FileSystemCharacterSourceDataResolver(freshOverlays));
            var stale = fresh.MaterializeAugmentation(xml, 1, command);
            Assert.IsFalse(stale.Applied);
            Assert.AreEqual(xml, stale.CharacterXml);
        });
    }

    [TestMethod]
    public void File_store_finalizes_interrupted_augmentation_and_fences_delayed_commit_after_restart()
    {
        WithAugmentationStore((store, authority, id, command, directory) =>
        {
            string incarnation = store.Get(id).Value!.LocalHistory!.IncarnationId;
            var before = store.Get(id).Value!;
            string workspacePath = Directory.GetFiles(directory, id.Value + ".json", SearchOption.AllDirectories).Single();
            byte[] workspaceBytes = File.ReadAllBytes(workspacePath);
            ICharacterAugmentationPurchaseResolutionCapability resolution = store;
            Assert.IsFalse(authority.LookupAugmentation(before.Document.Content, command).AlreadyApplied);
            Assert.IsTrue(resolution.TryFinalizeUnappliedAugmentationPurchase(
                OwnerScope.LocalSingleUser, id, incarnation, command, new NonMaterializingAugmentationAuthority(authority)));
            string decisionPath = AugmentationDecisionFiles(directory).Single();
            byte[] decisionBytes = File.ReadAllBytes(decisionPath);

            // Reopen both capabilities, as after process death or discarding the Android intent.
            // Exact recovery and the late-commit fence must survive loss of source authority.
            var restarted = new FileWorkspaceStore(directory);
            var unavailable = new NonMaterializingAugmentationAuthority();
            Assert.IsTrue(restarted.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, command, unavailable));
            Assert.IsTrue(restarted.CommitAugmentationPurchase(OwnerScope.LocalSingleUser, id, command, unavailable).RejectedBeforeWrite);
            Assert.IsTrue(store.CommitAugmentationPurchase(OwnerScope.LocalSingleUser, id, command, authority).RejectedBeforeWrite);
            Assert.IsTrue(new FileWorkspaceStore(directory).TryFinalizeUnappliedAugmentationPurchase(
                OwnerScope.LocalSingleUser, id, incarnation, command, authority));
            CollectionAssert.AreEqual(decisionBytes, File.ReadAllBytes(decisionPath));
            CollectionAssert.AreEqual(workspaceBytes, File.ReadAllBytes(workspacePath));
            var after = restarted.Get(id).Value!;
            Assert.AreEqual(before.Document.Content, after.Document.Content);
            Assert.AreEqual(before.ContentRevision, after.ContentRevision);
            Assert.AreEqual(before.SavedRevision, after.SavedRevision);
            Assert.AreEqual(before.LocalHistory, after.LocalHistory);
            Assert.IsFalse(authority.LookupAugmentation(after.Document.Content, command).AlreadyApplied);
        });
    }

    [TestMethod]
    public void File_store_never_finalizes_an_applied_or_conflicting_augmentation_receipt()
    {
        WithAugmentationStore((store, authority, id, command, directory) =>
        {
            string incarnation = store.Get(id).Value!.LocalHistory!.IncarnationId;
            Assert.IsFalse(store.CommitAugmentationPurchase(OwnerScope.LocalSingleUser, id, command, authority).RejectedBeforeWrite);
            var restarted = new FileWorkspaceStore(directory);
            var applied = restarted.Get(id).Value!;
            Assert.IsTrue(authority.LookupAugmentation(applied.Document.Content, command).AlreadyApplied);
            foreach (var request in new[] { command, command with { ExpenseDate = command.ExpenseDate.AddDays(1) } })
                Assert.IsFalse(restarted.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, request, authority));
            Assert.IsFalse(restarted.CommitAugmentationPurchase(OwnerScope.LocalSingleUser, id, command, authority).RejectedBeforeWrite);
            Assert.AreEqual(applied.Document.Content, restarted.Get(id).Value!.Document.Content);
            Assert.AreEqual(applied.ContentRevision, restarted.Get(id).Value!.ContentRevision);
            Assert.AreEqual(0, AugmentationDecisionFiles(directory).Length);
        });
    }

    [TestMethod]
    public void File_store_retains_no_effect_decision_across_a_different_successful_purchase()
    {
        WithAugmentationStore((store, authority, id, command, directory) =>
        {
            string incarnation = store.Get(id).Value!.LocalHistory!.IncarnationId;
            var history = store.Get(id).Value!.LocalHistory;
            Assert.IsTrue(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, command, authority));
            var other = command with
            {
                Binding = command.Binding with { OperationId = Guid.NewGuid() },
                NewInstanceIds = [Guid.NewGuid()], NewExpenseId = Guid.NewGuid()
            };
            Assert.IsFalse(store.CommitAugmentationPurchase(OwnerScope.LocalSingleUser, id, other, authority).RejectedBeforeWrite);
            var restarted = new FileWorkspaceStore(directory);
            var saved = restarted.Get(id).Value!;
            Assert.AreEqual(command.ExpectedContentRevision + 1, saved.ContentRevision);
            Assert.AreEqual(history, saved.LocalHistory);
            Assert.IsTrue(authority.LookupAugmentation(saved.Document.Content, other).AlreadyApplied);
            Assert.IsTrue(restarted.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, command, authority));
            Assert.IsFalse(restarted.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, other, authority));
            Assert.IsTrue(restarted.CommitAugmentationPurchase(OwnerScope.LocalSingleUser, id, command, authority).RejectedBeforeWrite);
            Assert.AreEqual(1, AugmentationDecisionFiles(directory).Length);
            Assert.AreEqual(saved.Document.Content, restarted.Get(id).Value!.Document.Content);
        });
    }

    [TestMethod]
    public void File_store_no_effect_proof_requires_the_entire_original_command()
    {
        WithAugmentationStore((store, authority, id, command, directory) =>
        {
            string incarnation = store.Get(id).Value!.LocalHistory!.IncarnationId;
            Assert.IsTrue(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, command, authority));
            string path = AugmentationDecisionFiles(directory).Single();
            byte[] original = File.ReadAllBytes(path);
            foreach (var mismatch in AugmentationCommandMismatches(command))
            {
                var reopened = new FileWorkspaceStore(directory);
                Assert.IsFalse(reopened.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, mismatch, authority));
                Assert.IsTrue(reopened.CommitAugmentationPurchase(OwnerScope.LocalSingleUser, id, mismatch, authority).RejectedBeforeWrite);
                CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            }
            Assert.IsFalse(store.TryFinalizeUnappliedAugmentationPurchase(new OwnerScope("another-owner"), id, incarnation, command, authority));
            Assert.IsFalse(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, new("another-workspace"), incarnation, command, authority));
            Assert.IsTrue(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, command, authority));
            Assert.AreEqual(1, AugmentationDecisionFiles(directory).Length);
        });
    }

    [TestMethod]
    public void File_store_corrupt_no_effect_decisions_never_grant_proof_or_permit_commit()
    {
        WithAugmentationStore((store, authority, id, command, directory) =>
        {
            string incarnation = store.Get(id).Value!.LocalHistory!.IncarnationId;
            var before = store.Get(id).Value!;
            Assert.IsTrue(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, command, authority));
            string path = AugmentationDecisionFiles(directory).Single();
            string original = File.ReadAllText(path);
            foreach (string corrupt in new[]
            {
                "", "{", "null", original[..^1], original + " ", new string('x', 16 * 1024 + 1),
                original.Replace(command.NewExpenseId.ToString(), Guid.NewGuid().ToString(), StringComparison.Ordinal),
                original.Replace("\"DecisionDigest\":\"", "\"DecisionDigest\":\"0", StringComparison.Ordinal),
                original.Insert(1, "\"Unexpected\":true,"), original.Insert(1, "\"Schema\":\"duplicate\",")
            })
            {
                File.WriteAllText(path, corrupt);
                var restarted = new FileWorkspaceStore(directory);
                Assert.IsFalse(restarted.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, command, authority));
                Assert.IsTrue(restarted.CommitAugmentationPurchase(OwnerScope.LocalSingleUser, id, command, authority).RejectedBeforeWrite);
                Assert.AreEqual(corrupt, File.ReadAllText(path));
                Assert.AreEqual(before.Document.Content, restarted.Get(id).Value!.Document.Content);
            }
            // File.Exists alone would mistake this obstructed decision for absence.
            File.Delete(path);
            Directory.CreateDirectory(path);
            Assert.IsFalse(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, command, authority));
            Assert.IsTrue(store.CommitAugmentationPurchase(OwnerScope.LocalSingleUser, id, command, authority).RejectedBeforeWrite);
            if (!OperatingSystem.IsWindows())
            {
                Directory.Delete(path);
                File.CreateSymbolicLink(path, path + ".missing");
                Assert.IsFalse(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, command, authority));
                Assert.IsTrue(store.CommitAugmentationPurchase(OwnerScope.LocalSingleUser, id, command, authority).RejectedBeforeWrite);
            }
        });
    }

    [TestMethod]
    public void File_store_new_no_effect_decision_requires_clean_content_and_current_authority()
    {
        WithAugmentationStore((store, authority, id, command, directory) =>
        {
            string incarnation = store.Get(id).Value!.LocalHistory!.IncarnationId;
            foreach (var mismatch in AugmentationCommandMismatches(command, includeValidNewCommands: false))
                Assert.IsFalse(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, mismatch, authority));
            Assert.IsFalse(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation,
                command with { NewInstanceIds = [Guid.Parse("33333333-3333-4333-8333-333333333333")] }, authority));
            Assert.IsFalse(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation,
                command with { Binding = command.Binding with { OperationId = Guid.Empty } }, authority));
            Assert.IsFalse(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, command, new NonMaterializingAugmentationAuthority()));
            Assert.IsFalse(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, command, CreateAuthority(withEnabledOverlay: true)));
            Assert.AreEqual(0, AugmentationDecisionFiles(directory).Length);
            Assert.IsTrue(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, command, authority));
        });
        WithAugmentationStore((store, authority, id, command, directory) =>
        {
            string incarnation = store.Get(id).Value!.LocalHistory!.IncarnationId;
            Assert.IsFalse(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, command, authority));
            Assert.AreEqual(0, AugmentationDecisionFiles(directory).Length);
            Assert.IsTrue(store.SaveCheckpoint(id, command.ExpectedContentRevision).Success);
            Assert.IsTrue(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id, incarnation, command, authority));
        }, checkpoint: false);
    }

    [TestMethod]
    public void File_store_fences_old_augmentation_after_delete_and_private_continuation_restore()
    {
        WithAugmentationStore((store, authority, id, command, directory) =>
        {
            var owner = OwnerScope.LocalSingleUser;
            const int maximumBytes = 16 * 1024 * 1024;
            var owners = new Chummer.Infrastructure.Owners.LocalOwnerContextAccessor();
            var resolver = new FileSystemCharacterSourceDataResolver(new OverlayCatalog(DataPath(), enabled: false));

            // Make the small augmentation fixture valid for real continuation admission.
            var initial = store.Get(id).Value!;
            var root = XElement.Parse(initial.Document.Content);
            root.Add(XElement.Parse("""
                <metadata><name>Restore regression</name><metatype>Human</metatype>
                <buildmethod>Priority</buildmethod><createdversion>5.225.0</createdversion>
                <appversion>5.225.0</appversion><karma>0</karma><streetcred>0</streetcred>
                <notoriety>0</notoriety><publicawareness>0</publicawareness>
                <burntstreetcred>0</burntstreetcred></metadata>
                """).Elements());
            Assert.IsTrue(store.ReplaceWorkspaceDocument(id, initial.ContentRevision,
                new WorkspaceDocument(root.ToString(SaveOptions.DisableFormatting), RulesetId: "sr5")).Success);
            Assert.IsTrue(store.SaveCheckpoint(id, store.Get(id).Value!.ContentRevision).Success);
            var before = store.Get(id).Value!;
            string oldIncarnation = before.LocalHistory!.IncarnationId;

            CharacterAugmentationPurchaseCommand Review(WorkspaceStoredDocument saved)
            {
                var preparation = authority.PrepareAugmentation(saved.Document.Content, saved.ContentRevision,
                    CharacterAugmentationKind.Cyberware);
                Assert.IsTrue(preparation.Exact, string.Join("; ", preparation.Blockers));
                var quote = authority.QuoteAugmentation(preparation, AugmentationSelection(preparation, "Simrig", "Standard"));
                Assert.IsTrue(quote.Allowed, quote.BlockReason);
                return AugmentationCommand(preparation, quote) with
                {
                    Binding = new(owner.NormalizedValue, id.Value, Guid.NewGuid())
                };
            }

            command = Review(before) with { Binding = command.Binding };
            var exported = new WorkspaceContinuationExportService(store, owners).Export(owners.Capture(), id);
            Assert.IsTrue(exported.Success, exported.Error);
            byte[] continuation = WorkspaceContinuationCodec.Encode(exported.Value!, maximumBytes);

            // The old interrupted operation really committed before its runner was deleted.
            Assert.IsFalse(store.CommitAugmentationPurchaseForIncarnation(owner, id, oldIncarnation, command, authority)
                .RejectedBeforeWrite);
            var applied = new FileWorkspaceStore(directory).Get(id).Value!;
            Assert.IsTrue(authority.LookupAugmentation(applied.Document.Content, command).AlreadyApplied);
            Assert.IsTrue(store.Delete(id, applied.ContentRevision).Success);
            Assert.IsFalse(store.Get(id).Success);

            var restore = new WorkspaceContinuationRestoreService(store, owners, resolver,
                new XmlCharacterFileQueries(new CharacterFileService()),
                new XmlLifeModulesCatalogService(Path.Combine(DataPath(), "lifemodules.xml")), maximumBytes);
            using var review = restore.Review(owners.Capture(), continuation);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome,
                string.Join("; ", review.Result.Blockers ?? []));
            var restoredResult = restore.Confirm(review, explicitlyConfirmed: true);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, restoredResult.Outcome,
                string.Join("; ", restoredResult.Blockers ?? []));

            var restarted = new FileWorkspaceStore(directory);
            var restored = restarted.Get(id).Value!;
            string newIncarnation = restored.LocalHistory!.IncarnationId;
            Assert.AreEqual(id, restored.Id);
            Assert.AreNotEqual(oldIncarnation, newIncarnation);
            Assert.AreEqual(restoredResult.Receipt!.IncarnationId, newIncarnation);
            Assert.AreEqual(before.ContentRevision, restored.LocalHistory.ImportedThroughRevision);
            Assert.AreEqual(before.Document.Content, restored.Document.Content);
            Assert.AreEqual(before.ContentRevision, restored.ContentRevision);
            Assert.AreEqual(before.SavedRevision, restored.SavedRevision);
            Assert.IsFalse(authority.LookupAugmentation(restored.Document.Content, command).AlreadyApplied);
            string workspacePath = Directory.GetFiles(directory, id.Value + ".json", SearchOption.AllDirectories).Single();
            byte[] restoredBytes = File.ReadAllBytes(workspacePath);
            string? ledger = XElement.Parse(restored.Document.Content).Element("augmentationpurchases")?.ToString();
            Assert.AreEqual(0, AugmentationDecisionFiles(directory).Length);

            Assert.IsFalse(restarted.TryFinalizeUnappliedAugmentationPurchase(owner, id, oldIncarnation, command, authority));
            Assert.IsTrue(store.CommitAugmentationPurchaseForIncarnation(owner, id, oldIncarnation, command, authority)
                .RejectedBeforeWrite);
            Assert.AreEqual(0, AugmentationDecisionFiles(directory).Length);
            AssertUnchanged();

            // A new review against the imported incarnation still admits a genuine no-effect decision.
            var fresh = Review(restarted.Get(id).Value!);
            Assert.AreNotEqual(command.Binding.OperationId, fresh.Binding.OperationId);
            Assert.IsTrue(restarted.TryFinalizeUnappliedAugmentationPurchase(owner, id, newIncarnation, fresh, authority));
            Assert.IsTrue(new FileWorkspaceStore(directory).TryFinalizeUnappliedAugmentationPurchase(
                owner, id, newIncarnation, fresh, authority));
            Assert.IsTrue(restarted.CommitAugmentationPurchaseForIncarnation(owner, id, newIncarnation, fresh, authority)
                .RejectedBeforeWrite);
            Assert.AreEqual(1, AugmentationDecisionFiles(directory).Length);
            AssertUnchanged();

            void AssertUnchanged()
            {
                CollectionAssert.AreEqual(restoredBytes, File.ReadAllBytes(workspacePath));
                var after = new FileWorkspaceStore(directory).Get(id).Value!;
                Assert.AreEqual(restored.Document.Content, after.Document.Content);
                Assert.AreEqual(restored.ContentRevision, after.ContentRevision);
                Assert.AreEqual(restored.SavedRevision, after.SavedRevision);
                Assert.AreEqual(restored.LocalHistory, after.LocalHistory);
                Assert.AreEqual(ledger, XElement.Parse(after.Document.Content).Element("augmentationpurchases")?.ToString());
                Assert.IsFalse(authority.LookupAugmentation(after.Document.Content, command).AlreadyApplied);
            }
        });
    }

    [TestMethod]
    public void File_store_decisions_and_delayed_writers_are_bound_to_the_reviewed_incarnation()
    {
        WithAugmentationStore((store, authority, id, command, directory) =>
        {
            var owner = OwnerScope.LocalSingleUser;
            var saved = store.Get(id).Value!;
            string other = Guid.NewGuid().ToString("N");
            Assert.IsFalse(store.TryFinalizeUnappliedAugmentationPurchase(owner, id, other, command, authority));
            Assert.IsTrue(store.CommitAugmentationPurchaseForIncarnation(owner, id, other, command, authority).RejectedBeforeWrite);
            Assert.AreEqual(0, AugmentationDecisionFiles(directory).Length);
            Assert.AreEqual(saved.Document.Content, store.Get(id).Value!.Document.Content);
            string original = saved.LocalHistory!.IncarnationId;
            Assert.IsTrue(store.TryFinalizeUnappliedAugmentationPurchase(owner, id, original, command, authority));
            Assert.IsFalse(store.TryFinalizeUnappliedAugmentationPurchase(owner, id, other, command, authority));
            Assert.IsTrue(store.CommitAugmentationPurchaseForIncarnation(owner, id, original, command, authority).RejectedBeforeWrite);
            Assert.AreEqual(saved.Document.Content, store.Get(id).Value!.Document.Content);
        });
    }

    [TestMethod]
    public void File_store_canceled_resolution_does_not_create_a_decision()
    {
        WithAugmentationStore((store, authority, id, command, directory) =>
        {
            string incarnation = store.Get(id).Value!.LocalHistory!.IncarnationId;
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.ThrowsExactly<OperationCanceledException>(() => store.TryFinalizeUnappliedAugmentationPurchase(
                OwnerScope.LocalSingleUser, id, incarnation, command, authority, cancellation.Token));
            Assert.AreEqual(0, AugmentationDecisionFiles(directory).Length);
        });
    }

    private static IEnumerable<CharacterAugmentationPurchaseCommand> AugmentationCommandMismatches(
        CharacterAugmentationPurchaseCommand command, bool includeValidNewCommands = true)
    {
        yield return command with { Binding = command.Binding with { OwnerId = "another-owner" } };
        yield return command with { Binding = command.Binding with { WorkspaceId = "another-workspace" } };
        yield return command with { ExpectedContentRevision = command.ExpectedContentRevision + 1 };
        yield return command with { ExpectedCharacterDigest = new string('a', 64) };
        yield return command with { ExpectedCatalogDigest = new string('b', 64) };
        yield return command with { ExpectedQuoteDigest = new string('c', 64) };
        yield return command with { ExpectedSettingsProfileId = "another-profile" };
        yield return command with { Selection = command.Selection with { Kind = CharacterAugmentationKind.Bioware } };
        yield return command with { Selection = command.Selection with { SourceId = Guid.NewGuid() } };
        yield return command with { Selection = command.Selection with { GradeId = Guid.NewGuid() } };
        yield return command with { Selection = command.Selection with { Rating = command.Selection.Rating + 1 } };
        yield return command with { Selection = command.Selection with { Quantity = 2 } };
        yield return command with { Selection = command.Selection with { EssenceDiscountPercent = 1 } };
        yield return command with { Selection = command.Selection with { BlackMarketDiscount = true } };
        yield return command with { Selection = command.Selection with { MarkupPercent = 1m } };
        yield return command with { Selection = command.Selection with { FreeCost = true } };
        // These are independently valid new commands, but cannot match an existing decision.
        if (!includeValidNewCommands) yield break;
        yield return command with { NewInstanceIds = [Guid.NewGuid()] };
        yield return command with { NewExpenseId = Guid.NewGuid() };
        yield return command with { ExpenseDate = command.ExpenseDate.AddDays(1) };
    }

    private static string[] AugmentationDecisionFiles(string directory)
        => Directory.GetFiles(directory, "*.augmentation-no-effect.*", SearchOption.AllDirectories);

    private static void WithAugmentationStore(Action<FileWorkspaceStore, FileSystemCharacterCyberwarePurchaseAuthority,
        CharacterWorkspaceId, CharacterAugmentationPurchaseCommand, string> test, bool checkpoint = true)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"chummer-augmentation-resolution-{Guid.NewGuid():N}");
        try
        {
            var store = new FileWorkspaceStore(directory);
            var authority = CreateAuthority();
            var id = store.Create(new WorkspaceDocument(CharacterXml(), RulesetId: "sr5"));
            var saved = store.Get(id).Value!;
            if (checkpoint) Assert.IsTrue(store.SaveCheckpoint(id, saved.ContentRevision).Success);
            var preparation = authority.PrepareAugmentation(saved.Document.Content, saved.ContentRevision, CharacterAugmentationKind.Cyberware);
            Assert.IsTrue(preparation.Exact, string.Join("; ", preparation.Blockers));
            var quote = authority.QuoteAugmentation(preparation, AugmentationSelection(preparation, "Simrig", "Standard"));
            Assert.IsTrue(quote.Allowed, quote.BlockReason);
            var command = AugmentationCommand(preparation, quote) with
            {
                Binding = new(OwnerScope.LocalSingleUser.NormalizedValue, id.Value, Guid.NewGuid())
            };
            if (!OperatingSystem.IsAndroid() && !OperatingSystem.IsLinux())
            {
                // Platforms without a directory flush cannot manufacture a negative proof.
                Assert.IsFalse(store.TryFinalizeUnappliedAugmentationPurchase(OwnerScope.LocalSingleUser, id,
                    saved.LocalHistory!.IncarnationId, command, authority));
                Assert.AreEqual(0, AugmentationDecisionFiles(directory).Length);
                return;
            }
            test(store, authority, id, command, directory);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    private sealed class NonMaterializingAugmentationAuthority(ICharacterAugmentationPurchaseAuthority? authority = null)
        : ICharacterAugmentationPurchaseAuthority
    {
        public CharacterAugmentationPurchasePreparation PrepareAugmentation(string xml, long revision, CharacterAugmentationKind kind)
            => authority?.PrepareAugmentation(xml, revision, kind)
                ?? throw new InvalidOperationException("Source authority is unavailable after restart.");
        public CharacterAugmentationPurchaseQuote QuoteAugmentation(CharacterAugmentationPurchasePreparation preparation, CharacterAugmentationPurchaseSelection selection)
            => authority?.QuoteAugmentation(preparation, selection)
                ?? throw new InvalidOperationException("Source authority is unavailable after restart.");
        public CharacterAugmentationPurchaseResult MaterializeAugmentation(string xml, long revision, CharacterAugmentationPurchaseCommand command)
            => throw new InvalidOperationException("Resolution must not materialize a purchase.");
        public CharacterAugmentationPurchaseResult LookupAugmentation(string xml, CharacterAugmentationPurchaseCommand command)
            => throw new InvalidOperationException("Recovery must use the private decision.");
        public CharacterAugmentationPurchaseResult LookupAugmentation(string xml, CharacterAugmentationPurchaseBinding binding)
            => throw new InvalidOperationException("Recovery must use the private decision.");
    }

    private static string InstallAdapsin(FileSystemCharacterCyberwarePurchaseAuthority authority, string xml)
    {
        var preparation = authority.PrepareAugmentation(xml, 1, CharacterAugmentationKind.Bioware);
        Assert.IsTrue(preparation.Exact, string.Join("; ", preparation.Blockers));
        var quote = authority.QuoteAugmentation(preparation, AugmentationSelection(preparation, "Adapsin", "None"));
        Assert.IsTrue(quote.Allowed, quote.BlockReason);
        var result = authority.MaterializeAugmentation(xml, 1, AugmentationCommand(preparation, quote));
        Assert.IsTrue(result.Applied, result.BlockReason);
        return result.CharacterXml;
    }

    private static CharacterAugmentationPurchaseSelection AugmentationSelection(CharacterAugmentationPurchasePreparation p, string name, string grade)
    {
        var entry = p.Entries.Single(e => e.Name == name);
        return new(p.Kind, entry.SourceId, entry.Grades.Single(g => g.Name == grade).Id, entry.MinimumRating, 1, 0, false, 0, false);
    }

    private static CharacterAugmentationPurchaseCommand AugmentationCommand(CharacterAugmentationPurchasePreparation p, CharacterAugmentationPurchaseQuote q)
        => new(new("local", "adapsin-test", Guid.NewGuid()), p.ContentRevision, p.CharacterDigest, p.CatalogDigest,
            q.QuoteDigest, p.SettingsProfileId, q.Selection, [Guid.NewGuid()], Guid.NewGuid(),
            new DateTimeOffset(2081, 5, 6, 7, 8, 9, TimeSpan.Zero));

    private static string AdapsinCharacterXml()
    {
        var root = XElement.Parse(CharacterXml());
        root.SetElementValue("nuyen", "100000");
        root.Element("cyberwares")!.RemoveNodes();
        root.Add(new XElement("attributes", new XElement("attribute", new XElement("name", "ESS"), new XElement("metatypemax", "6"))));
        foreach (string field in new[] { "magenabled", "resenabled", "depenabled" }) root.SetElementValue(field, "False");
        return root.ToString(SaveOptions.DisableFormatting);
    }

    private static void WithAdapsinAuthority(Action<FileSystemCharacterCyberwarePurchaseAuthority, string> test)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"chummer-adapsin-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            foreach (string file in new[] { "settings.xml", "cyberware.xml", "bioware.xml" })
                File.Copy(Path.Combine(DataPath(), file), Path.Combine(directory, file));
            var profiles = XDocument.Load(Path.Combine(directory, "settings.xml"));
            profiles.Root!.Element("settings")!.Elements("setting").Single(s => s.Element("id")!.Value == ProfileId)
                .Element("books")!.Add(new XElement("book", "CF"), new XElement("book", "SG"));
            profiles.Save(Path.Combine(directory, "settings.xml"));
            var overlays = new OverlayCatalog(directory, enabled: false);
            test(new(overlays, new FileSystemCharacterSourceDataResolver(overlays)), directory);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static string NativePriorityCareerXml()
    {
        // Purchase-relevant saved shape of a finalized native Priority runner. In
        // particular, native creation does not persist the legacy excon cache.
        var root = XElement.Parse(AdapsinCharacterXml());
        root.SetElementValue("settings", NativeSr5CreationProfiles.Priority);
        root.SetElementValue("buildmethod", "Priority");
        root.SetElementValue("gameedition", "SR5");
        root.SetElementValue("metatype", "Human");
        root.SetElementValue("nuyen", "5020");
        root.Element("excon")!.Remove();
        root.Element("customdatadirectorynames")!.Add(new XElement("directoryname", NativeSr5CreationProfiles.PackageDirectory));
        root.Add(new XElement(CharacterCreationLifestyleMechanicsRules.CapabilityElement, CharacterCreationLifestyleMechanicsRules.Capability),
            new XElement("qualities"));
        return root.ToString(SaveOptions.DisableFormatting);
    }

    private static string NativePriorityCareerWithErasedXml(string dataPath)
    {
        var root = XElement.Parse(NativePriorityCareerXml());
        var resolver = new FileSystemCharacterSourceDataResolver(new OverlayCatalog(dataPath, enabled: false));
        var context = resolver.TryCreateContext(root.ToString(SaveOptions.DisableFormatting));
        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveCareerQualitySource(Guid.Parse(ErasedId), out var source));
        Assert.IsNotNull(source);
        Assert.AreEqual("Erased", source.Name);
        Assert.AreEqual("RF", source.SourceBook);
        Assert.IsTrue(CharacterCreationLegacySourceProjector.TryBuildCareerQualityInstance(source.RawSourceXml,
            source.SourceId, Guid.Parse("44444444-4444-4444-8444-444444444444"), null, true,
            out var definition, out var quality, out var improvements));
        Assert.AreEqual(8, definition.BaseKarma);
        Assert.IsTrue(CharacterCareerQualityRules.TryCalculateOrdinaryCurrentPrice(CharacterCareerQualityOperation.AcquireLevel,
            definition, new CharacterCareerQualitySettings(1, false, false), 0, out int cost, out int karmaDelta));
        Assert.AreEqual(16, cost);
        Assert.AreEqual(-16, karmaDelta);
        Assert.AreEqual(1, improvements.Length);
        // Purchase-relevant state after Career acquisition (16 -> 0 Karma) and
        // the subsequent +1 Nuyen adjustment. Keep the production writer's full
        // quality/effect shape, including enabled=1 and its quality-instance owner.
        root.SetElementValue("karma", 16 + karmaDelta);
        root.SetElementValue("nuyen", "5021");
        root.Element("qualities")!.Add(quality);
        root.Element("improvements")!.Add(improvements);
        return root.ToString(SaveOptions.DisableFormatting);
    }

    private static void WithNativePrioritySource(Action<string> test)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"chummer-native-priority-purchase-{Guid.NewGuid():N}");
        string dataPath = Path.Combine(directory, "data");
        string packagePath = Path.Combine(directory, "customdata", NativeSr5CreationProfiles.PackageDirectory);
        Directory.CreateDirectory(dataPath);
        try
        {
            // Copy the real profile and both pinned package assets byte-for-byte;
            // the production resolver still checks inventory, manifest and hashes.
            string sourceDataPath = DataPath();
            foreach (string file in new[] { "settings.xml", NativeSr5CreationProfiles.SettingsFile, "cyberware.xml", "bioware.xml", "qualities.xml" })
                File.Copy(Path.Combine(sourceDataPath, file), Path.Combine(dataPath, file));
            Directory.CreateDirectory(packagePath);
            foreach (string file in new[] { "manifest.xml", "amend_lifestyles.xml" })
                File.Copy(Path.Combine(Path.GetDirectoryName(sourceDataPath)!, "customdata", NativeSr5CreationProfiles.PackageDirectory, file),
                    Path.Combine(packagePath, file));
            test(dataPath);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void AssertNativePriorityReviewBlocked(
        FileSystemCharacterCyberwarePurchaseAuthority authority, string xml, string? expectedBlocker = null)
    {
        foreach (var kind in new[] { CharacterAugmentationKind.Bioware, CharacterAugmentationKind.Cyberware })
        {
            var preparation = authority.PrepareAugmentation(xml, 1, kind);
            Assert.IsFalse(preparation.Exact, $"{kind} must reject the unproven saved/source state.");
            Assert.IsTrue(preparation.Blockers.Count > 0);
            if (expectedBlocker is not null)
            {
                string message = kind == CharacterAugmentationKind.Bioware
                    ? expectedBlocker.Replace("Cyberware", "Bioware", StringComparison.Ordinal) : expectedBlocker;
                Assert.IsTrue(preparation.Blockers.Any(blocker => blocker.Contains(message, StringComparison.Ordinal)),
                    string.Join("; ", preparation.Blockers));
            }
            var selection = new CharacterAugmentationPurchaseSelection(kind,
                Guid.Parse(kind == CharacterAugmentationKind.Bioware ? "f038260b-f2de-4a9a-9507-5602d0e64a22" : SimrigId),
                Guid.Parse(kind == CharacterAugmentationKind.Bioware ? "f0a67dc0-6b0a-43fa-b389-a110ba1dd59d" : StandardGradeId),
                0, 1, 0, false, 0m, false);
            var quote = authority.QuoteAugmentation(preparation, selection);
            Assert.IsFalse(quote.Allowed, $"{kind} must not produce an actionable review.");
            Assert.AreEqual(preparation.Blockers[0], quote.BlockReason);
            Assert.AreEqual(xml, preparation.CharacterXml);
        }
    }

    private static FileSystemCharacterCyberwarePurchaseAuthority CreateAuthority(bool withEnabledOverlay = false, string? dataPath = null)
    {
        var overlays = new OverlayCatalog(dataPath ?? DataPath(), withEnabledOverlay);
        return new FileSystemCharacterCyberwarePurchaseAuthority(
            overlays,
            new FileSystemCharacterSourceDataResolver(overlays));
    }

    private static CharacterCyberwarePurchaseSelection SimrigSelection(
        bool blackMarket = false,
        decimal markup = 0m)
        => new(
            new CharacterCyberwareSourceId(Guid.Parse(SimrigId)),
            new CharacterCyberwareGradeId(Guid.Parse(StandardGradeId)),
            Rating: 0,
            EssenceDiscountPercent: 0,
            blackMarket,
            markup,
            FreeCost: false);

    private static CharacterCyberwarePurchaseQuote FractionalQuote(
        FileSystemCharacterCyberwarePurchaseAuthority authority,
        CharacterCyberwarePurchasePreparation preparation,
        string essence,
        bool doNotRoundInternally,
        int essenceDecimals)
    {
        CharacterCyberwarePurchaseCatalogEntry source = preparation.Entries.Single(entry =>
            entry.SourceId.Value == Guid.Parse(SimrigId));
        CharacterCyberwarePurchasePreparation projected = preparation with
        {
            EssenceHoleRating = 50,
            Settings = preparation.Settings with
            {
                DoNotRoundEssenceInternally = doNotRoundInternally,
                EssenceDecimals = essenceDecimals
            },
            Entries = preparation.Entries.Select(entry => entry.SourceId == source.SourceId
                    ? entry with { EssenceExpression = essence }
                    : entry)
                .ToArray()
        };
        CharacterCyberwarePurchaseQuote quote = authority.Quote(projected, SimrigSelection());
        Assert.IsTrue(quote.Exact, quote.BlockReason);
        return quote;
    }

    private static CharacterCyberwarePurchaseUndoReceipt SealReceipt(
        CharacterCyberwarePurchaseUndoReceipt receipt)
    {
        CharacterCyberwarePurchaseUndoReceipt unsigned = receipt with { ReceiptDigest = string.Empty };
        return unsigned with
        {
            ReceiptDigest = CharacterCyberwarePurchaseRules.ComputeUndoReceiptDigest(unsigned)
        };
    }

    private static string ElementDigest(XElement element)
        => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
                element.ToString(SaveOptions.DisableFormatting))))
            .ToLowerInvariant();

    private static void AssertUndoBlocked(
        FileSystemCharacterCyberwarePurchaseAuthority authority,
        string characterXml,
        long revision,
        CharacterCyberwarePurchaseUndoReceipt receipt)
    {
        CharacterCyberwarePurchaseCommitResult result = authority.Undo(
            characterXml,
            revision,
            new CharacterCyberwarePurchaseUndoCommand(receipt));
        Assert.IsFalse(result.Committed, result.BlockReason);
        Assert.AreEqual(characterXml, result.CharacterXml);
        Assert.AreEqual(revision, result.NewContentRevision);
        Assert.AreEqual(result.PreviousCharacterDigest, result.NewCharacterDigest);
    }

    private static CharacterCyberwarePurchaseCommand Command(
        CharacterCyberwarePurchasePreparation preparation,
        CharacterCyberwarePurchaseQuote quote,
        CharacterCyberwarePurchaseSelection selection)
        => new(
            preparation.ContentRevision,
            preparation.CharacterDigest,
            preparation.CatalogDigest,
            quote.QuoteDigest,
            selection,
            new CharacterCyberwareInstanceId(s_InstanceId),
            s_ExpenseId,
            new DateTimeOffset(2081, 5, 6, 7, 8, 9, TimeSpan.Zero));

    private static void AssertSavedSimrigExactly(XElement ware)
    {
        string[] exactFields =
        [
            "guid", "sourceid", "name", "category", "limbslot", "limbslotcount",
            "inheritattributes", "ess", "capacity", "avail", "cost", "weight", "source", "page",
            "parentid", "hasmodularmount", "plugsintomodularmount", "blocksmounts", "forced", "rating",
            "minagility", "minstrength", "minrating", "maxrating", "ratinglabel", "subsystems", "wirelesson",
            "grade", "location", "extra", "suite", "stolen", "essdiscount", "extraessadditivemultiplier",
            "extraessmultiplicativemultiplier", "forcegrade", "matrixcmfilled", "matrixcmbonus",
            "prototypetranshuman", "bonus", "pairbonus", "wirelessbonus", "wirelesspairbonus",
            "improvementsource", "pairinclude", "wirelesspairinclude", "notes", "notesColor", "discountedcost",
            "addtoparentess", "addtoparentcapacity", "isgeneware", "active", "homenode", "devicerating",
            "programlimit", "overclocked", "canformpersona", "attack", "sleaze", "dataprocessing", "firewall",
            "attributearray", "modattack", "modsleaze", "moddataprocessing", "modfirewall", "modattributearray",
            "canswapattributes", "sortorder"
        ];
        CollectionAssert.AreEqual(exactFields, ware.Elements().Select(node => node.Name.LocalName).ToArray());
        Assert.AreEqual(s_InstanceId.ToString("D"), ware.Element("guid")!.Value);
        Assert.AreEqual(SimrigId, ware.Element("sourceid")!.Value);
        Assert.AreEqual("Simrig", ware.Element("name")!.Value);
        Assert.AreEqual("Headware", ware.Element("category")!.Value);
        Assert.AreEqual("0.2", ware.Element("ess")!.Value);
        Assert.AreEqual("0", ware.Element("capacity")!.Value);
        Assert.AreEqual("12R", ware.Element("avail")!.Value);
        Assert.AreEqual("4000", ware.Element("cost")!.Value);
        Assert.AreEqual("Standard", ware.Element("grade")!.Value);
        Assert.AreEqual("Cyberware", ware.Element("improvementsource")!.Value);
        Assert.AreEqual("Chocolate", ware.Element("notesColor")!.Value);
        Assert.AreEqual("True", ware.Element("discountedcost")!.Value);
        Assert.AreEqual("None", ware.Element("overclocked")!.Value);
        Assert.AreEqual("Simrig", ware.Element("pairinclude")!.Element("name")!.Value);
        Assert.AreEqual("Simrig", ware.Element("wirelesspairinclude")!.Element("name")!.Value);
    }

    private static string CharacterXml()
        => $"""
           <character>
             <settings>{ProfileId}</settings>
             <created>True</created>
             <excon>False</excon>
             <nuyen>10000.00</nuyen>
             <customdatadirectorynames />
             <improvements />
             <cyberwares>
               <cyberware>
                 <guid>33333333-3333-4333-8333-333333333333</guid>
                 <sourceid>{HoleSourceId}</sourceid>
                 <name>Essence Hole</name>
                 <rating>50</rating>
               </cyberware>
             </cyberwares>
             <expenses />
           </character>
           """;

    private static string DataPath()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, "Chummer", "data");
            if (File.Exists(Path.Combine(candidate, "cyberware.xml")))
                return candidate;
        }
        throw new DirectoryNotFoundException("Could not locate the carried Chummer/data corpus.");
    }

    private sealed class OverlayCatalog : IContentOverlayCatalogService
    {
        private readonly ContentOverlayCatalog _catalog;

        public OverlayCatalog(string dataPath, bool enabled)
        {
            ContentOverlayPack[] overlays = enabled
                ? [new ContentOverlayPack("hostile", "Hostile", dataPath, dataPath, dataPath, 1, true,
                    ContentOverlayModes.MergeCatalog, "test")]
                : [];
            _catalog = new ContentOverlayCatalog(dataPath, dataPath, overlays);
        }

        public ContentOverlayCatalog GetCatalog() => _catalog;
        public IReadOnlyList<string> GetDataDirectories() => [_catalog.BaseDataPath];
        public IReadOnlyList<string> GetLanguageDirectories() => [_catalog.BaseLanguagePath];
        public string ResolveDataFile(string fileName) => Path.Combine(_catalog.BaseDataPath, fileName);
    }
}
