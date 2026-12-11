using System.Text.Json;
using System.Security.Cryptography;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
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
