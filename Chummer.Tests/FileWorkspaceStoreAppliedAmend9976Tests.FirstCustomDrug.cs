using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    private static readonly Guid FirstDrugId = Guid.Parse("669cd713-6a21-4df1-887b-7cae6e1d0771");
    private static readonly Guid FirstDrugComponentId = Guid.Parse("669cd713-6a21-4df1-887b-7cae6e1d0772");

    private static CharacterCustomDrugSelection FirstDrugRecipe() => new("First Career Tank",
        new(Guid.Parse("b00a075a-2c2c-4816-bb4a-0d0a33d06370")), 1m, false, false, 0m,
        [new(new(Guid.Parse("33ae6b1c-62f6-4824-967d-0e2b37c7d1b9")), 0)]);

    private static CharacterCustomDrugCommitCommand FirstDrugCommand(CharacterCustomDrugPreparation preparation,
        CharacterCustomDrugQuote quote) => new(preparation.ContentRevision, preparation.CharacterDigest,
        preparation.CatalogDigest, preparation.RulesDigest, quote.QuoteDigest, "first-career-custom-drug",
        FirstDrugRecipe(), new(FirstDrugId), [FirstDrugComponentId]);

    // This is the established selected-source bootstrap fixture followed by real
    // Priority choices and finalization. No drugs node is removed or preinserted.
    private static string FirstDrugImport(string sources)
    {
        string xml = CreatePriorityImport10101(sources);
        Assert.IsNull(XElement.Parse(xml).Element("drugs"));
        var authority = new FileSystemCharacterCustomDrugAuthority(new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(sources, sources, null)));
        var preparation = authority.Prepare(xml, 1, CharacterCustomDrugContext.Career);
        Assert.IsTrue(preparation.Exact, string.Join(";", preparation.Blockers));
        var quote = authority.Quote(preparation, FirstDrugRecipe());
        Assert.IsTrue(quote.Exact, quote.BlockReason);
        // Frozen recipe-definition rules include one free initial dose. Paid
        // additional stock must use the separate confirmed purchase transaction.
        Assert.AreEqual(0m, quote.ChargedCost);
        var command = FirstDrugCommand(preparation, quote);
        var rejected = authority.Commit(xml, 1, CharacterCustomDrugContext.Career,
            command with { ExpectedCharacterDigest = new string('0', 64) });
        Assert.IsFalse(rejected.Committed);
        Assert.AreEqual(xml, rejected.CharacterXml);
        Assert.IsNull(XElement.Parse(rejected.CharacterXml).Element("drugs"));
        var acquired = authority.Commit(xml, 1, CharacterCustomDrugContext.Career, command);
        Assert.IsTrue(acquired.Committed, acquired.BlockReason);
        var root = XElement.Parse(acquired.CharacterXml);
        var inventory = root.Elements("drugs").Single();
        Assert.AreEqual("First Career Tank", inventory.Elements("drug").Single().Element("name")!.Value);
        Assert.AreEqual("1", inventory.Element("drug")!.Element("quantity")!.Value);
        inventory.Remove();
        Assert.IsTrue(XNode.DeepEquals(XElement.Parse(xml), root), "Only the new canonical collection may change.");
        var replay = authority.Commit(acquired.CharacterXml, 2, CharacterCustomDrugContext.Career, command);
        Assert.IsTrue(replay.AlreadyCommitted);
        Assert.AreEqual(acquired.CharacterXml, replay.CharacterXml);
        return acquired.CharacterXml;
    }

    [TestMethod]
    public void FirstCustomDrug_finalized_absent_inventory_reads_empty_and_stale_target_without_mutation()
    {
        using var f = new SavedRunner(false);
        var saved = f.ReadCurrent();
        string before = JsonSerializer.Serialize(saved);
        Assert.IsNull(XElement.Parse(saved.Document.Content).Element("drugs"));
        var resolver = f.Resolver();
        var authority = new FileSystemCharacterCustomDrugAuthority(resolver);
        var service = new WorkspaceCharacterCareerCustomDrugPurchaseService(f.Store, resolver, f.Owners, authority);
        var catalog = service.QueryCatalog(f.Owners.Current, new(f.Id, saved.ContentRevision));
        Assert.AreEqual(CharacterCareerCustomDrugPurchaseOutcome.Available, catalog.Outcome,
            string.Join(";", catalog.Blockers));
        Assert.AreEqual(0, catalog.Catalog!.Rows.Count);
        Assert.AreEqual(f.Owners.Current.NormalizedValue, catalog.Catalog.Snapshot.OwnerId);
        Assert.AreEqual(saved.ContentRevision, catalog.Catalog.Snapshot.WorkspaceRevision);
        Assert.AreEqual(saved.Document.AuxiliaryStateDigest, catalog.Catalog.Snapshot.AuxiliaryStateDigest);
        Assert.AreEqual(string.Empty, catalog.Catalog.Snapshot.CatalogDigest,
            "An empty read must not invent or expand the frozen source catalog.");
        Assert.IsFalse(CharacterCareerCustomDrugPurchaseTransaction.IsBoundCommand(new(
            new(f.Id, Guid.NewGuid(), FirstDrugId, 1m, new DateTime(2026, 12, 11, 12, 0, 0)),
            catalog.Catalog.Snapshot)));
        string runtime = CharacterCareerCustomDrugPurchaseTransaction.Hash("first-custom-drug-test");
        Assert.IsFalse(CharacterCareerCustomDrugPurchaseTransaction.TryRead(f.Owners.Current, saved, FirstDrugId,
            resolver, authority, runtime, out var purchase, out var error));
        Assert.IsNull(purchase);
        Assert.AreEqual("custom_drug_target_not_found", error);
        Assert.IsFalse(CharacterCareerCustomDrugPurchaseTransaction.TryReadDoseRecipe(f.Owners.Current, saved, FirstDrugId,
            resolver, authority, runtime, out var dose, out error));
        Assert.IsNull(dose);
        Assert.AreEqual("custom_drug_target_not_found", error);
        var preview = service.Preview(f.Owners.Current, new(f.Id, Guid.NewGuid(), FirstDrugId, 1m,
            new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Unspecified)));
        Assert.IsNull(preview.Preview);
        Assert.AreEqual("custom_drug_target_not_found", preview.Error);
        Assert.AreEqual(before, JsonSerializer.Serialize(f.ReadCurrent()));
    }

    [TestMethod]
    public void FirstCustomDrug_legal_import_empty_shapes_preserve_unknown_fields_and_quote_without_mutation()
    {
        using var f = new SavedRunner(false);
        var saved = f.ReadCurrent();
        var authority = new FileSystemCharacterCustomDrugAuthority(f.Resolver());
        foreach (string collection in new[] { "", "<drugs/>", "<drugs>\n<!-- retained inventory note -->\n</drugs>" })
        {
            var root = XElement.Parse(saved.Document.Content);
            Assert.IsNull(root.Element("drugs"));
            root.Add(new XElement("future-data", new XAttribute("version", "unrecognized"),
                new XElement("payload", "retain <&> exactly")));
            if (collection.Length != 0) root.Add(XElement.Parse(collection, LoadOptions.PreserveWhitespace));
            string xml = root.ToString(SaveOptions.DisableFormatting);
            var preparation = authority.Prepare(xml, 1, CharacterCustomDrugContext.Career);
            Assert.IsTrue(preparation.Exact, string.Join(";", preparation.Blockers));
            var quote = authority.Quote(preparation, FirstDrugRecipe());
            Assert.IsTrue(quote.Exact, quote.BlockReason);
            Assert.AreEqual(CharacterCustomDrugRules.ComputeCharacterDigest(xml), preparation.CharacterDigest);
            var command = FirstDrugCommand(preparation, quote);
            var lookup = authority.LookupReceipt(xml, 1, CharacterCustomDrugContext.Career, command);
            Assert.IsFalse(lookup.Committed);
            Assert.AreEqual(xml, lookup.CharacterXml);
            var applied = authority.Commit(xml, 1, CharacterCustomDrugContext.Career, command);
            Assert.IsTrue(applied.Committed, applied.BlockReason);
            var after = XElement.Parse(applied.CharacterXml);
            var drugs = after.Elements("drugs").Single();
            drugs.Elements("drug").Single().Remove();
            if (collection.Length == 0) drugs.Remove();
            // Whitespace formatting is not inventory state; comments and all
            // unknown root data must survive the existing XML serialization.
            Assert.IsTrue(XNode.DeepEquals(XElement.Parse(xml), after));
        }
        Assert.AreEqual(saved.Document.Content, f.ReadCurrent().Document.Content);
    }

    [TestMethod]
    public void FirstCustomDrug_duplicate_malformed_and_mixed_collections_remain_rejected()
    {
        using var f = new SavedRunner(false);
        var saved = f.ReadCurrent();
        var authority = new FileSystemCharacterCustomDrugAuthority(f.Resolver());
        foreach (string collection in new[]
        {
            "<drugs/><drugs/>", "<drugs unexpected='true'/>", "<drugs>not inventory</drugs>",
            "<drugs><unexpected/></drugs>", "<drugs xmlns='urn:other'/>",
            "<drugs/><drugs xmlns='urn:other'/>", "<drugs><drug xmlns='urn:other'/></drugs>"
        })
        {
            var root = XElement.Parse(saved.Document.Content);
            root.Add(XElement.Parse("<fragment>" + collection + "</fragment>").Nodes());
            string xml = root.ToString(SaveOptions.DisableFormatting);
            var preparation = authority.Prepare(xml, 1, CharacterCustomDrugContext.Career);
            Assert.IsFalse(preparation.Exact, collection);
            var quote = authority.Quote(preparation, FirstDrugRecipe());
            var result = authority.Commit(xml, 1, CharacterCustomDrugContext.Career, FirstDrugCommand(preparation, quote));
            Assert.IsFalse(result.Committed, collection);
            Assert.AreEqual(xml, result.CharacterXml);
            var malformed = saved with { Document = saved.Document with
                { State = saved.Document.State with { Payload = xml } } };
            Assert.IsFalse(CharacterCareerCustomDrugPurchaseTransaction.TryReadDoseRecipe(f.Owners.Current, malformed,
                FirstDrugId, f.Resolver(), authority, CharacterCareerCustomDrugPurchaseTransaction.Hash("first-drug"),
                out _, out var error), collection);
            Assert.AreNotEqual("custom_drug_target_not_found", error, collection);
        }
        Assert.AreEqual(saved.Document.Content, f.ReadCurrent().Document.Content);
    }

    [TestMethod]
    public void FirstCustomDrug_acquire_confirm_pay_once_reopen_inspect_and_use_named_recipe()
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: FirstDrugImport);
        var saved = f.ReadCurrent();
        var service = new WorkspaceCharacterCareerCustomDrugPurchaseService(f.Store, f.Resolver(), f.Owners,
            new FileSystemCharacterCustomDrugAuthority(f.Resolver()));
        var catalog = service.QueryCatalog(f.Owners.Current, new(f.Id, saved.ContentRevision));
        Assert.AreEqual(CharacterCareerCustomDrugPurchaseOutcome.Available, catalog.Outcome,
            string.Join(";", catalog.Blockers));
        var row = catalog.Catalog!.Rows.Single();
        Assert.AreEqual("First Career Tank", row.Name);
        Assert.AreEqual(FirstDrugId, row.TargetDrugId);
        Assert.AreEqual(1m, row.CurrentQuantity);
        Assert.IsTrue(row.Supported);
        var request = new CharacterCareerCustomDrugPurchaseRequest(f.Id, Guid.NewGuid(), FirstDrugId, 1m,
            new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Unspecified));
        var preview = service.Preview(f.Owners.Current, request, row.Selection!);
        Assert.AreEqual(CharacterCareerCustomDrugPurchaseOutcome.Available, preview.Outcome, preview.Error);
        Assert.IsTrue(preview.Preview!.Quote.Price.ChargedCost > 0m);
        string before = JsonSerializer.Serialize(f.ReadCurrent());
        var command = preview.Preview.Command;
        Assert.AreEqual(CharacterCareerCustomDrugPurchaseOutcome.Conflict, service.Commit(f.Owners.Current, command).Outcome);
        command = command with { ExplicitlyConfirmed = true };
        Assert.AreEqual(CharacterCareerCustomDrugPurchaseOutcome.Conflict,
            service.Commit(new OwnerScope("other-first-drug-owner"), command).Outcome);
        Assert.AreEqual(CharacterCareerCustomDrugPurchaseOutcome.Conflict, service.Commit(f.Owners.Current,
            command with { Binding = command.Binding with { WorkspaceRevision = saved.ContentRevision + 1 } }).Outcome);
        Assert.AreEqual(before, JsonSerializer.Serialize(f.ReadCurrent()), "Preview and refusals cannot mutate inventory or money.");
        var paid = service.Commit(f.Owners.Current, command);
        Assert.AreEqual(CharacterCareerCustomDrugPurchaseOutcome.Applied, paid.Outcome, paid.Error);
        var after = f.ReadCurrent();
        Assert.AreEqual(saved.ContentRevision + 1, after.ContentRevision);
        Assert.AreEqual(after.ContentRevision, after.SavedRevision);
        Assert.AreEqual(preview.Preview.Quote.NuyenAfter, decimal.Parse(XElement.Parse(after.Document.Content)
            .Element("nuyen")!.Value, CultureInfo.InvariantCulture));
        Assert.AreEqual(preview.Preview.Quote.NuyenBefore - preview.Preview.Quote.Price.ChargedCost,
            preview.Preview.Quote.NuyenAfter);
        Assert.AreEqual(XElement.Parse(saved.Document.Content).Element("expenses")!.Elements().Count() + 1,
            XElement.Parse(after.Document.Content).Element("expenses")!.Elements().Count());
        Assert.AreEqual(JsonSerializer.Serialize(saved.Document.AuxiliaryState.ExtensionData),
            JsonSerializer.Serialize(after.Document.AuxiliaryState.ExtensionData));
        Assert.AreEqual(1, after.Document.AuxiliaryState.CharacterCareerCustomDrugPurchaseReceipts!.Count);
        Assert.AreEqual(CharacterCareerCustomDrugPurchaseOutcome.Replayed, service.Commit(f.Owners.Current, command).Outcome);
        Assert.AreEqual(JsonSerializer.Serialize(after), JsonSerializer.Serialize(f.ReadCurrent()));
        f.Reopen();
        service = new(f.Store, f.Resolver(), f.Owners, new FileSystemCharacterCustomDrugAuthority(f.Resolver()));
        row = service.QueryCatalog(f.Owners.Current, new(f.Id, after.ContentRevision)).Catalog!.Rows.Single();
        Assert.AreEqual("First Career Tank", row.Name);
        Assert.AreEqual(FirstDrugId, row.TargetDrugId);
        Assert.AreEqual(2m, row.CurrentQuantity);
        Assert.IsTrue(row.Supported);
        var replay = service.Commit(f.Owners.Current, command);
        Assert.AreEqual(CharacterCareerCustomDrugPurchaseOutcome.Replayed, replay.Outcome, replay.Error);
        Assert.AreEqual(JsonSerializer.Serialize(paid.Receipt), JsonSerializer.Serialize(replay.Receipt));

        // The ordinary dose review requires a separately explicit TEST GM ruling;
        // 60 seconds is not a claim about the source's custom-drug duration.
        var inspect = new WorkspaceWizardRequest(f.Id, after.ContentRevision, Guid.NewGuid(),
            new WorkspaceDrugDoseInspect(FirstDrugId, new("first-custom-drug-test", 100),
                new(60, "Injection", "TEST GM duration ruling", true, true)));
        var review = PreviewFirstDrug(f, inspect);
        Assert.AreEqual(WorkspaceWizardOutcome.Available, review.Outcome, review.Error);
        Assert.IsTrue(review.DrugDose!.CanApply);
        var use = PreviewFirstDrug(f, review.DrugDose.ApplyRequest!);
        Assert.AreEqual(WorkspaceWizardOutcome.Available, use.Outcome, use.Error);
        Assert.AreEqual(after.Document.Content, f.ReadCurrent().Document.Content);
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var applied = f.Store.CommitWizardMutation(f.Owners, stamp, lease!, use.Command!);
            Assert.AreEqual(WorkspaceWizardOutcome.Applied, applied.Outcome, applied.Error);
            Assert.AreEqual(WorkspaceWizardOutcome.Replayed,
                f.Store.CommitWizardMutation(f.Owners, stamp, lease!, use.Command!).Outcome);
        }
        f.Reopen();
        var drug = XElement.Parse(f.ReadCurrent().Document.Content).Element("drugs")!.Elements("drug").Single();
        Assert.AreEqual("First Career Tank", drug.Element("name")!.Value);
        Assert.AreEqual(1m, decimal.Parse(drug.Element("quantity")!.Value, CultureInfo.InvariantCulture));
    }

    private static WorkspaceWizardResult PreviewFirstDrug(SavedRunner f, WorkspaceWizardRequest request)
    {
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
            return f.Store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
    }
}
