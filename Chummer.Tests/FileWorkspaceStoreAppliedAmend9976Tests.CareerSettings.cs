using System.Globalization;
using System.Text.Json;
using System.Security.Cryptography;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    [TestMethod]
    public void Career_gear_catalog_decodes_once_per_read_and_refuses_a_changed_retained_archive()
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, nativeDisplayEnvelope: true,
            owner: new OwnerScope("install-account-v1:" + new string('b', 64)));
        f.Reopen();
        var saved = f.ReadCurrent();
        var service = new WorkspaceCharacterCareerGearPurchaseService(f.Store, f.Resolver(), f.Owners);
        var query = new CharacterCareerGearPurchaseCatalogQuery(f.Id, saved.ContentRevision);
        string record = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(record);
        using var json = JsonDocument.Parse(before);
        string digest = json.RootElement.GetProperty("RetainedRuleSources")
            .GetProperty("CurrentEnvironment").GetProperty("CaptureDigest").GetString()!;
        string path = Directory.GetFiles(f.State, digest["sha256:".Length..] + ".bin", SearchOption.AllDirectories).Single();
        var original = File.ReadAllBytes(path);
        var timestamp = File.GetLastWriteTimeUtc(path);
        var changed = original.ToArray();
        changed[0] ^= 0x40;

        // Change only the bytes between outer admission and the nested workspace read.
        // A borrowed decode must never turn a stale capture into an available catalog.
        try
        {
            var refused = ObserveRunContactsSourceReads(() =>
            {
                var result = service.QueryCatalog(f.Owners.Current, query);
                Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Unavailable, result.Outcome);
                Assert.IsNull(result.Catalog);
            }, imports =>
            {
                Assert.AreEqual(1, imports);
                File.WriteAllBytes(path, changed);
                File.SetLastWriteTimeUtc(path, timestamp);
                Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(path));
            });
            Assert.AreEqual(2, refused.Admissions);
            CollectionAssert.AreEqual(changed, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(record));
        }
        finally
        {
            File.WriteAllBytes(path, original);
            File.SetLastWriteTimeUtc(path, timestamp);
        }

        // Reuse the same service. No decoded state may survive the failed query.
        var counts = ObserveRunContactsSourceReads(() =>
        {
            var result = service.QueryCatalog(f.Owners.Current, query);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Available, result.Outcome, string.Join(",", result.Blockers));
            Assert.IsNotNull(result.Catalog);
            var row = result.Catalog.Rows.Single(r => r.SourceId == Guid.Parse("22222222-2222-2222-2222-222222222222"));
            Assert.IsNotNull(row.Selection);
            Assert.AreEqual(f.Owners.Current.NormalizedValue, row.Selection.Binding.OwnerId);
            Assert.AreEqual(f.Id, row.Selection.Binding.WorkspaceId);
            Assert.AreEqual(saved.ContentRevision, row.Selection.Binding.WorkspaceRevision);
        });
        Assert.AreEqual(2, counts.Admissions, "Both source admissions must still run.");
        Assert.AreEqual(1, counts.Imports, "Only the nested read may reuse the current decode.");
        Assert.AreEqual(2, counts.Revalidations, "Recheck the runner before and after the catalog projection.");
        CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(record));
    }

    [TestMethod]
    public void CareerSettings10884_de_DE_fractional_balance_survives_paid_gear_and_fresh_store_read()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            using var f = new SavedRunner(false, createImport: sources =>
            {
                // Set the initial import, before the fixture persists or captures it.
                var character = XElement.Parse(CreatePriorityImport10101(sources));
                character.Element("nuyen")!.Value = 3400.50m.ToString(CultureInfo.InvariantCulture);
                return character.ToString(SaveOptions.DisableFormatting);
            }, nativeDisplayEnvelope: true,
                owner: new OwnerScope("install-account-v1:" + new string('a', 64)));

            f.Reopen();
            var before = f.ReadCurrent();
            var beforeXml = XElement.Parse(before.Document.Content);
            Assert.AreEqual("3400.50", beforeXml.Element("nuyen")!.Value);
            Assert.AreEqual(before.ContentRevision, before.SavedRevision);
            Assert.AreEqual(0, before.Document.AuxiliaryState.CharacterCareerGearPurchaseReceipts?.Count ?? 0);
            var service = new WorkspaceCharacterCareerGearPurchaseService(f.Store, f.Resolver(), f.Owners);
            var request = new CharacterCareerGearPurchaseRequest(f.Id, Guid.NewGuid(),
                Guid.Parse("22222222-2222-2222-2222-222222222222"), 0, 1m,
                new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Unspecified));
            var result = service.Preview(f.Owners.Current, request);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Available, result.Outcome);
            var preview = result.Preview!;
            Assert.AreEqual(3400.50m, preview.Quote.NuyenBefore);
            Assert.AreEqual(10m, preview.Quote.UnitCost);
            Assert.AreEqual(10m, preview.Quote.TotalCost);
            Assert.AreEqual(3390.50m, preview.Quote.NuyenAfter);
            Assert.AreEqual(f.Owners.Current.NormalizedValue, preview.Command.Binding.OwnerId);
            Assert.AreEqual(preview.PreviewDigest, preview.Command.ExpectedPreviewDigest);
            Assert.IsFalse(preview.Command.ExplicitlyConfirmed);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Conflict,
                service.Commit(f.Owners.Current, preview.Command).Outcome);
            Assert.AreEqual(before.Document.Content, f.ReadCurrent().Document.Content);

            var command = preview.Command with { ExplicitlyConfirmed = true };
            var paid = service.Commit(f.Owners.Current, command);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Applied, paid.Outcome);
            Assert.IsNotNull(paid.Receipt);
            var committed = paid.Receipt!;
            Assert.IsTrue(CharacterCareerGearPurchaseTransaction.IsCoherent(committed));
            string receipt = JsonSerializer.Serialize(committed);
            AssertPurchase(f.ReadCurrent());

            f.Reopen();
            var reopened = f.ReadCurrent();
            AssertPurchase(reopened);
            var freshService = new WorkspaceCharacterCareerGearPurchaseService(f.Store, f.Resolver(), f.Owners);
            var replay = freshService.Commit(f.Owners.Current, command);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Replayed, replay.Outcome);
            Assert.AreEqual(receipt, JsonSerializer.Serialize(replay.Receipt));
            Assert.AreEqual(reopened.Document.Content, f.ReadCurrent().Document.Content);
            AssertPurchase(f.ReadCurrent());

            void AssertPurchase(WorkspaceStoredDocument saved)
            {
                Assert.AreEqual(before.ContentRevision + 1, saved.ContentRevision);
                Assert.AreEqual(saved.ContentRevision, saved.SavedRevision);
                Assert.IsTrue(CharacterCareerGearPurchaseTransaction.IsValidHistory(saved));
                var xml = XElement.Parse(saved.Document.Content);
                Assert.AreEqual("3390.50", xml.Element("nuyen")!.Value);
                Assert.AreEqual(3390.50m, decimal.Parse(xml.Element("nuyen")!.Value, CultureInfo.InvariantCulture));
                var expenses = xml.Element("expenses")!.Elements("expense").ToArray();
                Assert.AreEqual((beforeXml.Element("expenses")?.Elements("expense").Count() ?? 0) + 1, expenses.Length);
                var expense = expenses.Single(e => e.Element("guid")?.Value == committed.Quote.ExpenseId.ToString("D"));
                Assert.AreEqual("Nuyen", expense.Element("type")!.Value);
                Assert.AreEqual(-10m, decimal.Parse(expense.Element("amount")!.Value, CultureInfo.InvariantCulture));
                Assert.AreEqual(committed.Quote.GearId.ToString("D"), expense.Element("undo")!.Element("objectid")!.Value);
                Assert.AreEqual(1, xml.Element("gears")!.Elements("gear")
                    .Count(g => g.Element("guid")?.Value == committed.Quote.GearId.ToString("D")));
                var savedReceipt = saved.Document.AuxiliaryState.CharacterCareerGearPurchaseReceipts!.Single();
                Assert.AreEqual(receipt, JsonSerializer.Serialize(savedReceipt));
                Assert.AreEqual(committed.CharacterPayloadDigestAfter,
                    CharacterCareerGearPurchaseTransaction.Hash(saved.Document.Content));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [TestMethod]
    public void CareerSettings10884_paid_gear_exports_under_amend_and_rejects_unsafe_witnesses()
    {
        using var f = new SavedRunner(false);
        var service = new WorkspaceCharacterCareerGearPurchaseService(f.Store, f.Resolver(), f.Owners);
        var request = new CharacterCareerGearPurchaseRequest(f.Id, Guid.NewGuid(),
            Guid.Parse("22222222-2222-2222-2222-222222222222"), 0, 1m,
            new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Unspecified));
        var preview = service.Preview(f.Owners.Current, request);
        Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Available, preview.Outcome);
        Assert.AreEqual(10m, preview.Preview!.Quote.UnitCost);
        var paid = service.Commit(f.Owners.Current, preview.Preview.Command with { ExplicitlyConfirmed = true });
        Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Applied, paid.Outcome);
        string receipt = JsonSerializer.Serialize(paid.Receipt);
        var baseline = f.Export();
        f.StageAmend();
        using var review = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), baseline.Binding, f.Resolver());
        Assert.IsNotNull(review.UpdatePreview);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, f.Service.Confirm(review, true).Outcome);
        Assert.AreEqual(80m, f.Quote());

        // The purchase belongs to the old settings/source witness. Export must
        // retain it verbatim even though the current rule environment has changed.
        var closure = f.Export();
        var imported = WorkspacePrivateRuleSourceClosure.Import(closure.ExportPrivateBytes(), closure.Binding,
            WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, f.Queries);
        Assert.AreEqual(receipt, JsonSerializer.Serialize(imported.ExportContinuation().Snapshot.Workspace
            .Document.AuxiliaryState.CharacterCareerGearPurchaseReceipts!.Single()));
        f.Reopen();
        CollectionAssert.AreEqual(closure.ExportPrivateBytes(), f.Export().ExportPrivateBytes());

        var quote = paid.Receipt!.Quote;
        var parts = quote.SettingsAuthority.Split('\0');
        Assert.AreEqual(5, parts.Length);
        Assert.AreEqual("sr5-career-settings-profile/v1", parts[0]);
        Assert.AreEqual(quote.Source.ProfileDigest, parts[2]);
        Assert.AreEqual(quote.SettingsXml, parts[4]);
        string member = nameof(quote.SettingsAuthority);
        Assert.IsTrue(WorkspacePrivateRuleSourceText.TryValidate(quote, member, quote.SettingsAuthority));
        Assert.IsFalse(WorkspacePrivateRuleSourceText.TryValidate(new { quote.SettingsAuthority }, member, quote.SettingsAuthority));
        Assert.IsFalse(WorkspacePrivateRuleSourceText.TryValidate(quote, "Notes", quote.SettingsAuthority));
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            RetainedCharacterRuleSourceInputs.ValidatePortableTransferDocumentText(quote.SettingsAuthority));

        var decoded = WorkspacePrivateRuleSourceClosure.DecodeForRestore(closure.ExportPrivateBytes(), closure.Binding, f.Queries, default);
        void Reject(CharacterCareerGearPurchaseQuote changed)
        {
            var document = decoded.Snapshot.Workspace.Document;
            var changedDocument = document with { State = document.State with
            {
                AuxiliaryState = document.AuxiliaryState with
                {
                    CharacterCareerGearPurchaseReceipts = [paid.Receipt with { Quote = changed }]
                }
            } };
            var snapshot = decoded.Snapshot with
            {
                Workspace = decoded.Snapshot.Workspace with { Document = changedDocument }
            };
            // Reframe the real canonical wire with the modified typed receipt,
            // recomputing transport digests so those alone cannot explain refusal.
            string digest = WorkspaceContinuationSnapshotDigest.Compute(snapshot);
            byte[] continuation = WorkspaceContinuationCodec.Encode(new(snapshot, digest),
                WorkspacePrivateRuleSourceClosureBinding.MaximumContinuationBytes);
            byte[] original = closure.ExportPrivateBytes();
            using var input = new MemoryStream(original);
            using var reader = new BinaryReader(input);
            int schemaLength = reader.ReadInt32(); input.Position += schemaLength;
            int prefixLength = (int)input.Position;
            int continuationLength = reader.ReadInt32(); input.Position += continuationLength;
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            writer.Write(original, 0, prefixLength);
            writer.Write(continuation.Length); writer.Write(continuation);
            writer.Write(original, (int)input.Position, original.Length - (int)input.Position);
            byte[] bytes = output.ToArray();
            var binding = closure.Binding with { ContinuationDigest = digest,
                ClosureDigest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)) };
            var error = Assert.ThrowsExactly<InvalidOperationException>(() => WorkspacePrivateRuleSourceClosure.Import(
                bytes, binding, WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, f.Queries));
            Assert.AreEqual("Private source closure is unavailable or invalid.", error.Message);
        }
        CharacterCareerGearPurchaseQuote Frame(int position, string value)
        {
            var changed = (string[])parts.Clone(); changed[position] = value;
            return quote with { SettingsAuthority = string.Join('\0', changed) };
        }
        Reject(Frame(0, "wrong-witness/v1"));
        Reject(Frame(1, "/private/settings.xml"));
        Reject(Frame(2, "sha256:" + new string('0', 64)));
        Reject(Frame(3, "sha256:invalid"));
        Reject(Frame(3, "sha256:" + new string('0', 64)));
        Reject(quote with { SettingsAuthority = quote.SettingsAuthority + '\0' });
        Reject(quote with { SettingsXml = "<settings />" });
        foreach (string path in new[] { "/private/runner", @"C:\private\runner", @"\\server\private", "file:///private/runner", "&#47;private/runner" })
        {
            string xml = quote.SettingsXml.Replace("</settings>", "<notes>" + path + "</notes></settings>", StringComparison.Ordinal);
            Reject(Frame(4, xml) with { SettingsXml = xml });
        }
        Reject(Frame(4, "<settings>") with { SettingsXml = "<settings>" });
        Reject(quote with { Source = quote.Source with { SourceXml = "<gear><notes>/private/runner</notes></gear>" } });
        Reject(quote with { GearXml = "<gear><notes>/private/runner</notes></gear>" });
        // Refusal did not modify the actual saved purchase or current environment.
        CollectionAssert.AreEqual(closure.ExportPrivateBytes(), f.Export().ExportPrivateBytes());
    }
}
