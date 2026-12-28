using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    [TestMethod]
    public void AppliedAmend9976_Returned_SR5_attribute_purchase_compares_then_adopts_without_losing_original()
    {
        // Managed Core proof on disposable workspaces, not Windows-device acceptance.
        // The fixture uses ordinary capture/import; no history or authority is fabricated here.
        using var f = new SavedRunner(false, createImport: sources =>
        {
            var character = XElement.Parse(CreatePriorityImport10101(sources));
            character.SetElementValue("karma", 100);
            return character.ToString(SaveOptions.DisableFormatting);
        });
        const string profileId = "497f868a-962a-45d6-8e1f-571088607fd7";
        Assert.AreEqual(profileId, CharacterCreationBootstrapProfiles.PrioritySettingsProfileId);
        var stamp = f.Owners.Capture();
        var body = new CharacterCareerAttributeIdentity("BOD", CharacterCareerAttributeKind.Normal);
        var original = f.Export();
        byte[] originalBytes = original.ExportPrivateBytes();
        var originalSaved = f.ReadCurrent();
        var originalCharacter = XElement.Parse(originalSaved.Document.Content);
        Assert.AreEqual("SR5", originalCharacter.Element("gameedition")!.Value);
        Assert.AreEqual("Priority", originalCharacter.Element("buildmethod")!.Value);
        Assert.AreEqual(profileId, originalCharacter.Element("settings")!.Value);
        Assert.AreEqual(0, originalCharacter.Element("expenses")!.Elements("expense").Count());
        var originalQuote = ReadBody(f.Store);
        AssertQuote(originalQuote, 1, 2, 10, 100);

        string branchState = f.State + "-attribute-return";
        FileWorkspaceStore OpenBranch() => FileWorkspaceStore.CreateWithRetainedRuleSources(branchState, f.Queries,
            new FileWorkspaceStore.OriginTrustDomain(f.Trust));
        var branch = OpenBranch();
        var branchService = new WorkspacePrivateRuleSourceClosureRestoreService(branch, f.Owners, f.Queries,
            reviewLifetime: TimeSpan.FromMinutes(30));
        using (var import = branchService.Review(stamp, originalBytes, original.Binding))
        {
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, import.Result.Outcome,
                string.Join(",", import.Result.Blockers ?? []));
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, branchService.Confirm(import, true).Outcome);
        }
        CollectionAssert.AreEqual(originalBytes, ExportBranch().ExportPrivateBytes());

        // Amend only the selected Priority profile in the synthetic source copy.
        string settingsPath = Path.Combine(f.Sources, "data", "settings-all-sources.xml");
        var settings = XDocument.Load(settingsPath);
        var priority = settings.Descendants("setting").Single(row => row.Element("id")?.Value == profileId);
        Assert.AreEqual("Standard (all sources)", priority.Element("name")!.Value);
        Assert.AreEqual("Priority", priority.Element("buildmethod")!.Value);
        var multiplier = priority.Element("karmacost")!.Element("karmaattribute")!;
        Assert.AreEqual(5, (int)multiplier);
        multiplier.Value = "6";
        settings.Save(settingsPath);
        AssertQuote(ReadBody(branch), 1, 2, 10, 100);
        using (var amend = branchService.ReviewAuthoredUpdate(stamp, original.Binding, f.Resolver()))
        {
            Assert.IsNotNull(amend.UpdatePreview, string.Join(",", amend.Result.Blockers ?? []));
            Assert.IsNotNull(amend.UpdatePreview.Calculated);
            AssertAttributeCostAmend(amend.UpdatePreview.Calculated);
            var result = branchService.Confirm(amend, true);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, result.Outcome,
                string.Join(",", result.Blockers ?? []));
        }
        var amended = ExportBranch();
        var amendedSaved = ReadBranch();
        Assert.AreEqual(originalSaved.Document.Content, amendedSaved.Document.Content);
        Assert.AreEqual(JsonSerializer.Serialize(originalSaved.Document.AuxiliaryState),
            JsonSerializer.Serialize(amendedSaved.Document.AuxiliaryState));
        Assert.AreNotEqual(original.Binding.CurrentEnvironmentDigest, amended.Binding.CurrentEnvironmentDigest);
        var quote = ReadBody(branch);
        AssertQuote(quote, 1, 2, 12, 100);
        Assert.AreNotEqual(originalQuote.RuleDigest, quote.RuleDigest);

        var expenseId = Guid.NewGuid();
        var purchase = new WorkspaceAttributeAdvance(quote, quote.LogicalRevision, quote.SourceRevision,
            quote.RuleDigest, true, expenseId, new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Unspecified));
        var request = new WorkspaceWizardRequest(f.Id, amendedSaved.ContentRevision,
            WorkspaceWizardTransaction.OperationIdentity(f.Id, amendedSaved.ContentRevision, purchase), purchase);
        // Preview detaches its nested quote collections. Compare all wire fields
        // and the canonical command, including the original operation identity.
        var requestBytes = JsonSerializer.SerializeToUtf8Bytes(request);
        string requestDigest = WorkspaceWizardTransaction.RequestDigest(request);
        WorkspaceWizardReceipt receipt;
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var purchaseLease));
        using (purchaseLease)
        {
            var preview = branch.PreviewWizardMutation(f.Owners, stamp, purchaseLease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            Assert.IsNotNull(preview.Command);
            CollectionAssert.AreEqual(requestBytes, JsonSerializer.SerializeToUtf8Bytes(preview.Command.Request));
            Assert.AreEqual(requestDigest, WorkspaceWizardTransaction.RequestDigest(preview.Command.Request));
            var committed = branch.CommitWizardMutation(f.Owners, stamp, purchaseLease!, preview.Command);
            Assert.AreEqual(WorkspaceWizardOutcome.Applied, committed.Outcome, committed.Error);
            Assert.IsNotNull(committed.Receipt);
            receipt = committed.Receipt;
        }
        Assert.AreEqual(amendedSaved.ContentRevision, receipt.PreviousRevision);
        Assert.AreEqual(amendedSaved.ContentRevision + 1, receipt.CommittedRevision);
        Assert.AreEqual(request.OperationId, receipt.OperationId);
        Assert.AreEqual(requestDigest, receipt.CommandDigest);
        CollectionAssert.AreEqual(requestBytes, JsonSerializer.SerializeToUtf8Bytes(request));
        Assert.AreEqual(stamp.Owner.NormalizedValue, receipt.OwnerId);
        Assert.IsNotNull(receipt.AttributeReceipt);
        Assert.IsTrue(CharacterCareerAttributeAdvanceRules.IsCoherent(receipt.AttributeReceipt));
        Assert.AreEqual(body, receipt.AttributeReceipt.Identity);
        Assert.AreEqual(quote.KarmaPoints, receipt.AttributeReceipt.AttributeKarmaBefore);
        Assert.AreEqual(quote.KarmaPoints + 1, receipt.AttributeReceipt.AttributeKarmaAfter);
        Assert.AreEqual(100, receipt.AttributeReceipt.CharacterKarmaBefore);
        Assert.AreEqual(88, receipt.AttributeReceipt.CharacterKarmaAfter);
        Assert.AreEqual(expenseId, receipt.AttributeReceipt.ExpenseId);
        Assert.AreEqual(-12, receipt.AttributeReceipt.ExpenseAmount);
        Assert.AreEqual(quote.LogicalRevision, receipt.AttributeReceipt.LogicalRevision);
        Assert.AreEqual(quote.SourceRevision, receipt.AttributeReceipt.SourceRevision);
        Assert.AreEqual(quote.RuleDigest, receipt.AttributeReceipt.RuleDigest);
        var paid = ReadBranch();
        Assert.AreEqual(receipt.CommittedRevision, paid.ContentRevision);
        AssertPaid(paid);
        AssertQuote(ReadBody(branch), 2, 3, 18, 88);
        var returned = ExportBranch();
        byte[] returnedBytes = returned.ExportPrivateBytes();

        // A fresh store must reconstruct both characters and rules without the source filesystem.
        Directory.Delete(f.Sources, true);
        Assert.IsFalse(Directory.Exists(f.Sources));
        branch = OpenBranch();
        f.Reopen();
        CollectionAssert.AreEqual(returnedBytes, ExportBranch().ExportPrivateBytes());
        AssertPaid(ReadBranch());
        AssertQuote(ReadBody(branch), 2, 3, 18, 88);
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lookupLease));
        using (lookupLease)
        {
            var lookup = branch.LookupWizardMutation(f.Owners, stamp, lookupLease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Replayed, lookup.Outcome, lookup.Error);
            Assert.IsNotNull(lookup.Receipt);
            CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(receipt),
                JsonSerializer.SerializeToUtf8Bytes(lookup.Receipt));
        }
        CollectionAssert.AreEqual(returnedBytes, ExportBranch().ExportPrivateBytes());
        CollectionAssert.AreEqual(originalBytes, f.Export().ExportPrivateBytes());
        AssertQuote(ReadBody(f.Store), 1, 2, 10, 100);

        using (var review = f.Service.ReviewUpdate(stamp, returnedBytes, returned.Binding, f.Resolver()))
        {
            Assert.IsNotNull(review.UpdatePreview, string.Join(",", review.Result.Blockers ?? []));
            var calculated = review.UpdatePreview.Calculated;
            var amendOnly = review.UpdatePreview.AmendOnly;
            Assert.IsNotNull(calculated);
            Assert.IsNotNull(amendOnly, review.UpdatePreview.AmendOnlyUnavailableReason);
            Assert.IsNull(review.UpdatePreview.AmendOnlyUnavailableReason);
            AssertAttributeCostAmend(amendOnly); // Same original Body 1, multiplier 5 -> 6: 10 -> 12.
            var costChange = calculated.Changes.Single(change => change.Section == CharacterRuleEffectSection.Profile
                && change.Before?.Entity == body.ToString() && change.Before.Metric == CharacterRuleEffectMetric.KarmaCost);
            Assert.AreEqual(10m, costChange.Before!.Number);
            Assert.IsNotNull(costChange.After);
            Assert.AreEqual(18m, costChange.After.Number);
            AssertProjection(calculated.Before, 1m, 10m, 100m);
            AssertProjection(calculated.After, 2m, 18m, 88m);
            AssertProjection(amendOnly.Before, 1m, 10m, 100m);
            AssertProjection(amendOnly.After, 1m, 12m, 100m);
            Assert.AreEqual(calculated.Before.Binding, amendOnly.Before.Binding);
            Assert.AreEqual(amendOnly.Before.Binding.CharacterDigest, amendOnly.After.Binding.CharacterDigest);
            Assert.AreEqual(amendOnly.Before.Binding.AuxiliaryDigest, amendOnly.After.Binding.AuxiliaryDigest);
            Assert.AreEqual(amendOnly.Before.Binding.ContentRevision, amendOnly.After.Binding.ContentRevision);
            Assert.AreEqual(amendOnly.Before.Binding.SavedRevision, amendOnly.After.Binding.SavedRevision);
            Assert.AreNotEqual(calculated.Before.Binding.CharacterDigest, calculated.After.Binding.CharacterDigest);
            Assert.AreNotEqual(calculated.Before.Binding.AuxiliaryDigest, calculated.After.Binding.AuxiliaryDigest);
            Assert.AreEqual(calculated.After.Binding.RequiredPackageSetDigest, amendOnly.After.Binding.RequiredPackageSetDigest);
            CollectionAssert.AreEqual(calculated.SourceChanges.ToArray(), amendOnly.SourceChanges.ToArray());
            AssertOriginalRuleUpdateDigest(review, returned);
            CollectionAssert.AreEqual(originalBytes, f.Export().ExportPrivateBytes());
            Assert.AreEqual(0, f.Service.ListUpdateAlternatives(stamp, f.Id).Count);

            // Deliberate adoption uses the issued review, not either comparison display.
            var result = f.Service.Confirm(review, true);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, result.Outcome,
                string.Join(",", result.Blockers ?? []));
            Assert.AreEqual(WorkspaceRuleUpdateState.CommittedUpdate, result.RuleUpdate?.State);
        }
        f.Reopen();
        AssertPaid(f.ReadCurrent());
        Assert.AreEqual(paid.Document.Content, f.ReadCurrent().Document.Content);
        Assert.AreEqual(JsonSerializer.Serialize(paid.Document.AuxiliaryState),
            JsonSerializer.Serialize(f.ReadCurrent().Document.AuxiliaryState));
        AssertQuote(ReadBody(f.Store), 2, 3, 18, 88);
        CollectionAssert.AreEqual(returnedBytes, ExportBranch().ExportPrivateBytes());

        var alternative = f.Service.ListUpdateAlternatives(stamp, f.Id).Single();
        Assert.AreEqual(original.Binding, alternative.Binding);
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var preservedLease));
        using (preservedLease)
        {
            var preserved = f.Store.ReadRuleUpdateAlternative(stamp.Owner, f.Id, alternative.OperationId);
            Assert.AreEqual(original.Binding, preserved.Binding);
            CollectionAssert.AreEqual(originalBytes, preserved.Bytes);
        }
        using (var restore = f.Service.ReviewUpdateAlternative(stamp, f.Id, alternative.OperationId, f.Resolver()))
        {
            Assert.IsNotNull(restore.UpdatePreview, string.Join(",", restore.Result.Blockers ?? []));
            Assert.IsTrue(restore.UpdatePreview.RestoresSavedAlternative);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, f.Service.Confirm(restore, true).Outcome);
        }
        f.Reopen();
        Assert.AreEqual(originalSaved.Document.Content, f.ReadCurrent().Document.Content);
        Assert.AreEqual(JsonSerializer.Serialize(originalSaved.Document.AuxiliaryState),
            JsonSerializer.Serialize(f.ReadCurrent().Document.AuxiliaryState));
        AssertQuote(ReadBody(f.Store), 1, 2, 10, 100);
        CollectionAssert.AreEqual(returnedBytes, ExportBranch().ExportPrivateBytes());

        WorkspaceStoredDocument ReadBranch() => branch.WithCurrentRuleEnvironment(f.Owners, stamp, f.Id,
            (saved, _) => saved);
        WorkspacePrivateRuleSourceClosure ExportBranch() => branch.ExportCurrentRuleEnvironmentClosure(
            f.Owners, stamp, f.Id, WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, f.Resolver());
        CharacterCareerAttributeAdvanceQuote ReadBody(FileWorkspaceStore store)
        {
            var saved = store.WithCurrentRuleEnvironment(f.Owners, stamp, f.Id, (current, _) => current);
            Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
            using (lease)
            {
                var catalog = store.ReadWizardAdvancement(f.Owners, stamp, lease!, f.Id,
                    saved.ContentRevision, attributes: true);
                Assert.AreEqual(WorkspaceWizardOutcome.Available, catalog.Outcome, catalog.Error);
                return catalog.Attributes.Single(row => row.Identity == body);
            }
        }
        void AssertQuote(CharacterCareerAttributeAdvanceQuote actual, int value, int target, int cost, int karma)
        {
            Assert.AreEqual(body, actual.Identity);
            Assert.AreEqual(value, actual.EffectiveValue);
            Assert.AreEqual(target, actual.TargetValue);
            Assert.AreEqual(cost, actual.KarmaCost);
            Assert.AreEqual(karma, actual.AvailableKarma);
            Assert.IsTrue(actual.CanAdvance);
            Assert.AreEqual(CharacterCareerAttributeAdvanceBlocker.None, actual.Blocker);
            Assert.IsTrue(actual.Prerequisites.All(row => row.Satisfied));
        }
        void AssertPaid(WorkspaceStoredDocument saved)
        {
            Assert.AreEqual(saved.ContentRevision, saved.SavedRevision);
            CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(receipt),
                JsonSerializer.SerializeToUtf8Bytes(saved.Document.AuxiliaryState.WorkspaceWizardReceipts!.Single()));
            var character = XElement.Parse(saved.Document.Content);
            Assert.AreEqual(profileId, character.Element("settings")!.Value);
            Assert.AreEqual(88, (int)character.Element("karma")!);
            var attribute = character.Element("attributes")!.Elements("attribute")
                .Single(row => row.Element("name")?.Value == "BOD");
            Assert.AreEqual(quote.BasePoints, (int)attribute.Element("base")!);
            Assert.AreEqual(quote.KarmaPoints + 1, (int)attribute.Element("karma")!);
            var expense = character.Element("expenses")!.Elements("expense").Single();
            Assert.AreEqual(expenseId, Guid.Parse(expense.Element("guid")!.Value));
            Assert.AreEqual("Karma", expense.Element("type")!.Value);
            Assert.AreEqual(-12m, (decimal)expense.Element("amount")!);
        }
        void AssertProjection(CharacterRuleEffectProjection projection, decimal value, decimal cost, decimal karma)
        {
            foreach (var (metric, expected) in new[] {
                (CharacterRuleEffectMetric.Unaugmented, value),
                (CharacterRuleEffectMetric.KarmaCost, cost),
                (CharacterRuleEffectMetric.KarmaRemaining, karma) })
            {
                var observed = projection.Sections.Single(row => row.Section == CharacterRuleEffectSection.Profile)
                    .Values.Single(row => row.Entity == body.ToString() && row.Metric == metric);
                Assert.AreEqual(CharacterRuleEffectValueState.Known, observed.State);
                Assert.AreEqual(expected, observed.Number);
            }
        }
    }
}
