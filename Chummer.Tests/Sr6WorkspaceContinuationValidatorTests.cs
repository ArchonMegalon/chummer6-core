using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

// Shares the real bootstrap/finalization/store fixture; include alongside
// Sr6CareerAttributeAdvancementTests.cs in the controller-owned test project.
public sealed partial class Sr6CareerAttributeAdvancementTests
{
    [TestMethod]
    [DataRow("workspace")]
    [DataRow("sr6/chum6-xml")]
    public void Continuation_finalization_only_has_stable_current_authority(string payloadKind)
    {
        using var f = new Fixture(2);
        var saved = ContinuationCandidate(f);
        var archive = saved.Document.AuxiliaryState.Sr6CreationFinalizationArchive!;
        saved = saved with
        {
            ContentRevision = archive.Receipt.ContentRevision,
            SavedRevision = archive.Receipt.SavedRevision,
            Document = saved.Document with
            {
                State = saved.Document.State with { PayloadKind = payloadKind, Payload = archive.Review.Document.Content }
            }
        };
        byte[] before = File.ReadAllBytes(f.RecordPath);
        ISr6WorkspaceContinuationValidator validator = new Sr6WorkspaceContinuationValidator();
        Assert.IsTrue(validator.TryValidate(saved, f.Owner.Capture().Owner, out var first));
        Assert.IsTrue(CharacterCreationBootstrapBindingDigest.IsCanonical(first));
        Assert.IsTrue(new Sr6WorkspaceContinuationValidator().TryValidate(saved.CopyDataOnly(),
            f.Owner.Capture().Owner, out var second));
        Assert.AreEqual(first, second);
        Assert.IsNull(saved.LocalHistory);
        Assert.IsNull(saved.Document.AuxiliaryState.Sr6CareerAttributeReceipts);
        Assert.IsNull(saved.Document.AuxiliaryState.Sr6PlayReceipts);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Continuation_reconstructs_both_play_and_attribute_orders_without_live_incarnation(bool playFirst)
    {
        using var f = new Fixture(2);
        if (playFirst) ContinuationRecordInjury(f);
        var purchase = f.Command(f.Quote());
        Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, f.Advance(purchase).Outcome);
        if (!playFirst) ContinuationRecordInjury(f);
        var live = f.Read();
        var candidate = ContinuationCandidate(f);
        byte[] before = File.ReadAllBytes(f.RecordPath);
        var owner = f.Owner.Capture().Owner;
        var validator = new Sr6WorkspaceContinuationValidator();
        Assert.IsTrue(validator.TryValidate(candidate, owner, out var digest));
        Assert.IsTrue(CharacterCreationBootstrapBindingDigest.IsCanonical(digest));
        Assert.IsTrue(validator.TryValidate(candidate, owner, out var repeated));
        Assert.AreEqual(digest, repeated);
        Assert.IsNull(candidate.LocalHistory);
        Assert.AreEqual(Sr6PlayOutcome.Available, Sr6PlayRules.Review(live, owner, f.Store.Sr6PlayRuntimeDigest).Outcome);
        Assert.AreEqual(Sr6PlayOutcome.Unavailable, Sr6PlayRules.Review(candidate, owner, f.Store.Sr6PlayRuntimeDigest).Outcome);
        Assert.AreEqual(Sr6CareerAttributeOutcome.Unavailable,
            Sr6CareerAttributeAdvancementRules.Quote(candidate, owner, "Body", f.Store.Sr6CareerAttributeRuntimeDigest).Outcome);
        Assert.IsFalse(validator.TryValidate(live, owner, out var liveDigest));
        Assert.IsNull(liveDigest);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    [DataRow("attribute")]
    [DataRow("play")]
    public void Continuation_accepts_either_optional_ledger_alone(string ledger)
    {
        using var f = new Fixture(2);
        if (ledger == "attribute")
            Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, f.Advance(f.Command(f.Quote())).Outcome);
        else ContinuationStartSession(f);
        Assert.IsTrue(new Sr6WorkspaceContinuationValidator().TryValidate(
            ContinuationCandidate(f), f.Owner.Capture().Owner, out _));
    }

    [TestMethod]
    public void Continuation_authority_digest_binds_owner_and_exact_candidate_observation()
    {
        using var f = new Fixture(2);
        var candidate = ContinuationCandidate(f);
        var validator = new Sr6WorkspaceContinuationValidator();
        var owner = f.Owner.Capture().Owner;
        Assert.IsTrue(validator.TryValidate(candidate, owner, out var first));
        var renamed = ContinuationEdit(candidate, root => root.Element("name")!.Value = "Portable runner");
        Assert.IsTrue(validator.TryValidate(renamed, owner, out var renamedDigest));
        Assert.AreNotEqual(first, renamedDigest);
        Assert.IsTrue(validator.TryValidate(candidate with { LastUpdatedUtc = candidate.LastUpdatedUtc.AddTicks(1) },
            owner, out var timestampDigest));
        Assert.AreNotEqual(first, timestampDigest);
        // Finalization has no owner field: the outer continuation admission must
        // verify its owner. The returned observation still binds that admitted owner.
        Assert.IsTrue(validator.TryValidate(candidate, new OwnerScope("another-owner"), out var ownerDigest));
        Assert.AreNotEqual(first, ownerDigest);
    }

    [TestMethod]
    [DataRow("play-source")]
    [DataRow("play-capacity")]
    [DataRow("attribute-source")]
    [DataRow("attribute-limit")]
    public void Continuation_rejects_rehashed_receipts_without_current_rule_authority(string mutation)
    {
        using var f = new Fixture(2);
        if (mutation.StartsWith("play", StringComparison.Ordinal)) ContinuationStartSession(f);
        else Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, f.Advance(f.Command(f.Quote())).Outcome);
        var candidate = ContinuationCandidate(f);
        var state = candidate.Document.AuxiliaryState;
        if (mutation.StartsWith("play", StringComparison.Ordinal))
        {
            var receipt = state.Sr6PlayReceipts!.Single();
            var review = mutation == "play-source"
                ? receipt.Command.Review with { SourceAnchorIds = ["sr6_unapproved:p1"] }
                : receipt.Command.Review with { PhysicalCapacity = receipt.Command.Review.PhysicalCapacity + 1 };
            review = review with { BindingDigest = Sr6PlayIntegrity.BindingDigest(review) };
            receipt = receipt with { Command = receipt.Command with { Review = review } };
            receipt = receipt with { ReceiptDigest = Sr6PlayIntegrity.ReceiptDigest(receipt) };
            state = state with { Sr6PlayReceipts = [receipt] };
        }
        else
        {
            var receipt = state.Sr6CareerAttributeReceipts!.Single();
            var quote = mutation == "attribute-source"
                ? receipt.Command.Quote with { SourceAnchorIds = ["sr6_unapproved:p1"] }
                : receipt.Command.Quote with { NaturalMaximum = receipt.Command.Quote.NaturalMaximum + 1 };
            quote = quote with { BindingDigest = Sr6CareerAttributeIntegrity.BindingDigest(quote) };
            receipt = receipt with { Command = receipt.Command with { Quote = quote } };
            receipt = receipt with { ReceiptDigest = Sr6CareerAttributeIntegrity.ReceiptDigest(receipt) };
            state = state with { Sr6CareerAttributeReceipts = [receipt] };
        }
        Assert.IsTrue(Sr6PlayIntegrity.IsValidLedger(candidate.Id, candidate.ContentRevision, state));
        Assert.IsTrue(Sr6CareerAttributeIntegrity.IsValidLedger(candidate.Id, candidate.ContentRevision, state));
        AssertContinuationRejected(ContinuationWithState(candidate, state), f.Owner.Capture().Owner);
    }

    [TestMethod]
    public void Continuation_rejects_rehashed_finalization_source_drift()
    {
        using var f = new Fixture(2);
        var candidate = ContinuationCandidate(f);
        var state = candidate.Document.AuxiliaryState;
        var archive = state.Sr6CreationFinalizationArchive!;
        var review = archive.Review with { SourceAnchorIds = ["sr6_unapproved:p1"] };
        review = review with { ReviewDigest = Sr6CreationFinalizationIntegrity.ReviewDigest(review) };
        var receipt = archive.Receipt with
        {
            Command = archive.Receipt.Command with { ReviewDigest = review.ReviewDigest }
        };
        receipt = receipt with { ReceiptDigest = Sr6CreationFinalizationIntegrity.ReceiptDigest(receipt) };
        state = state with { Sr6CreationFinalizationArchive = archive with { Review = review, Receipt = receipt } };
        Assert.IsTrue(Sr6CreationFinalizationIntegrity.IsValidArchive(candidate.Id, candidate.ContentRevision, state));
        AssertContinuationRejected(ContinuationWithState(candidate, state), f.Owner.Capture().Owner);
    }

    [TestMethod]
    public void Continuation_uses_combined_transition_order_even_for_individually_valid_ledgers()
    {
        using var f = new Fixture(2);
        ContinuationStartSession(f);
        Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, f.Advance(f.Command(f.Quote())).Outcome);
        var candidate = ContinuationCandidate(f);
        var state = candidate.Document.AuxiliaryState;
        var play = state.Sr6PlayReceipts!.Single();
        var career = state.Sr6CareerAttributeReceipts!.Single();
        long firstRevision = play.CommittedRevision;
        long secondRevision = career.CommittedRevision;
        var quote = career.Command.Quote with { WorkspaceRevision = firstRevision - 1 };
        quote = quote with { BindingDigest = Sr6CareerAttributeIntegrity.BindingDigest(quote) };
        career = career with { Command = career.Command with { Quote = quote }, CommittedRevision = firstRevision };
        career = career with { ReceiptDigest = Sr6CareerAttributeIntegrity.ReceiptDigest(career) };
        var review = play.Command.Review with { WorkspaceRevision = secondRevision - 1, SavedRevision = secondRevision - 1 };
        review = review with { BindingDigest = Sr6PlayIntegrity.BindingDigest(review) };
        play = play with { Command = play.Command with { Review = review }, CommittedRevision = secondRevision };
        play = play with { ReceiptDigest = Sr6PlayIntegrity.ReceiptDigest(play) };
        state = state with { Sr6PlayReceipts = [play], Sr6CareerAttributeReceipts = [career] };
        Assert.IsTrue(Sr6PlayIntegrity.IsValidLedger(candidate.Id, candidate.ContentRevision, state));
        Assert.IsTrue(Sr6CareerAttributeIntegrity.IsValidLedger(candidate.Id, candidate.ContentRevision, state));
        // Moving Body 2 -> 3 ahead of play invalidates the historical physical capacity.
        AssertContinuationRejected(ContinuationWithState(candidate, state), f.Owner.Capture().Owner);
    }

    [TestMethod]
    [DataRow("play")]
    [DataRow("attribute")]
    public void Continuation_receipt_owner_must_match_admitted_owner(string ledger)
    {
        using var f = new Fixture(2);
        if (ledger == "play") ContinuationStartSession(f);
        else Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, f.Advance(f.Command(f.Quote())).Outcome);
        AssertContinuationRejected(ContinuationCandidate(f), new OwnerScope("another-owner"));
    }

    [TestMethod]
    [DataRow("foreign-domain")]
    [DataRow("unknown-domain")]
    [DataRow("pending-foundation")]
    [DataRow("missing-archive")]
    [DataRow("nested-archive")]
    [DataRow("null-review")]
    [DataRow("null-receipt")]
    [DataRow("null-decision")]
    [DataRow("null-play")]
    [DataRow("null-career")]
    [DataRow("empty-play")]
    [DataRow("empty-career")]
    public void Continuation_rejects_mixed_domains_and_malformed_records(string mutation)
    {
        using var f = new Fixture(2);
        var candidate = ContinuationCandidate(f);
        var state = candidate.Document.AuxiliaryState;
        var archive = state.Sr6CreationFinalizationArchive!;
        state = mutation switch
        {
            "foreign-domain" => state with { CharacterAfterRunRewardReceipts = [] },
            "unknown-domain" => state with { ExtensionData = new Dictionary<string, JsonElement>
                { ["unapprovedDomain"] = JsonSerializer.SerializeToElement(new { Receipt = "unknown" }) } },
            "pending-foundation" => state with { Sr6CreationFoundationDecisions = archive.OriginalState.Sr6CreationFoundationDecisions },
            "missing-archive" => state with { Sr6CreationFinalizationArchive = null },
            "nested-archive" => state with { Sr6CreationFinalizationArchive = archive with { OriginalState = state } },
            "null-review" => state with { Sr6CreationFinalizationArchive = archive with { Review = null! } },
            "null-receipt" => state with { Sr6CreationFinalizationArchive = archive with { Receipt = null! } },
            "null-decision" => state with { Sr6CreationFinalizationArchive = archive with
                { OriginalState = archive.OriginalState with { Sr6CreationFoundationDecisions = [null!] } } },
            "null-play" => state with { Sr6PlayReceipts = [null!] },
            "null-career" => state with { Sr6CareerAttributeReceipts = [null!] },
            "empty-play" => state with { Sr6PlayReceipts = [] },
            "empty-career" => state with { Sr6CareerAttributeReceipts = [] },
            _ => throw new AssertFailedException(mutation)
        };
        AssertContinuationRejected(ContinuationWithState(candidate, state), f.Owner.Capture().Owner);
    }

    [TestMethod]
    [DataRow("ruleset")]
    [DataRow("schema")]
    [DataRow("payload")]
    [DataRow("format")]
    [DataRow("unsaved")]
    [DataRow("zero-revision")]
    [DataRow("overflow-revision")]
    [DataRow("wrong-workspace")]
    [DataRow("delegated-history")]
    [DataRow("history-segment")]
    [DataRow("null-document")]
    public void Continuation_rejects_unsupported_envelopes(string mutation)
    {
        using var f = new Fixture(2);
        var candidate = ContinuationCandidate(f);
        var document = candidate.Document;
        candidate = mutation switch
        {
            "ruleset" => candidate with { Document = document with { State = document.State with { RulesetId = "sr5" } } },
            "schema" => candidate with { Document = document with { State = document.State with { SchemaVersion = 2 } } },
            "payload" => candidate with { Document = document with { State = document.State with { PayloadKind = "sr5/chum5-xml" } } },
            "format" => candidate with { Document = document with { Format = WorkspaceDocumentFormat.Json } },
            "unsaved" => candidate with { SavedRevision = candidate.ContentRevision - 1 },
            "zero-revision" => candidate with { ContentRevision = 0, SavedRevision = 0 },
            "overflow-revision" => candidate with { ContentRevision = long.MaxValue, SavedRevision = long.MaxValue },
            "wrong-workspace" => candidate with { Id = new(Guid.NewGuid().ToString("N")) },
            "delegated-history" => candidate with { HasDelegatedGmHistory = true },
            "history-segment" => candidate with { DelegatedGmHistorySegmentStarts = [0] },
            "null-document" => candidate with { Document = null! },
            _ => throw new AssertFailedException(mutation)
        };
        AssertContinuationRejected(candidate, f.Owner.Capture().Owner);
    }

    [TestMethod]
    [DataRow("counter")]
    [DataRow("duplicate-counter")]
    [DataRow("nested-counter")]
    [DataRow("natural-attribute")]
    [DataRow("missing-expense")]
    [DataRow("invalid-xml")]
    [DataRow("dtd")]
    public void Continuation_rejects_xml_that_disagrees_with_reconstructed_history(string mutation)
    {
        using var f = new Fixture(2);
        ContinuationStartSession(f);
        Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, f.Advance(f.Command(f.Quote())).Outcome);
        var candidate = ContinuationCandidate(f);
        candidate = ContinuationEdit(candidate, root =>
        {
            switch (mutation)
            {
                case "counter": root.Element("physicalcmfilled")!.Value = "1"; break;
                case "duplicate-counter": root.Add(new XElement("physicalcmfilled", 0)); break;
                case "nested-counter": root.Element("physicalcmfilled")!.Add(new XElement("value", 0)); break;
                case "natural-attribute": root.Element("attributes")!.Elements("attribute")
                    .Single(x => x.Element("sr6id")?.Value == "Body").Element("base")!.Value = "99"; break;
                case "missing-expense": root.Element("expenses")!.Remove(); break;
            }
        });
        if (mutation is "invalid-xml" or "dtd")
            candidate = candidate with { Document = candidate.Document with { State = candidate.Document.State with
                { Payload = mutation == "dtd" ? "<!DOCTYPE character []>" + candidate.Document.Content : "<character>" } } };
        AssertContinuationRejected(candidate, f.Owner.Capture().Owner);
    }

    [TestMethod]
    public void Continuation_rejects_missing_or_untrusted_local_owner_and_null_candidate()
    {
        using var f = new Fixture(2);
        AssertContinuationRejected(ContinuationCandidate(f), default);
        AssertContinuationRejected(ContinuationCandidate(f), new OwnerScope("local-single-user"));
        AssertContinuationRejected(null!, f.Owner.Capture().Owner);
    }

    private static WorkspaceStoredDocument ContinuationCandidate(Fixture f) => f.Read() with { LocalHistory = null };

    private static WorkspaceStoredDocument ContinuationWithState(WorkspaceStoredDocument candidate, WorkspaceDocumentAuxiliaryState state)
        => candidate with { Document = candidate.Document with { State = candidate.Document.State with { AuxiliaryState = state } } };

    private static WorkspaceStoredDocument ContinuationEdit(WorkspaceStoredDocument candidate, Action<XElement> edit)
    {
        var root = XDocument.Parse(candidate.Document.Content).Root!;
        edit(root);
        return candidate with { Document = candidate.Document with { State = candidate.Document.State with
            { Payload = root.ToString(SaveOptions.DisableFormatting) } } };
    }

    private static void AssertContinuationRejected(WorkspaceStoredDocument candidate, OwnerScope owner)
    {
        Assert.IsFalse(new Sr6WorkspaceContinuationValidator().TryValidate(candidate, owner, out var digest));
        Assert.IsNull(digest);
    }

    private static Sr6PlayReview ContinuationPlayReview(Fixture f)
    {
        var result = new Sr6PlayService(f.Store, f.Owner).Review(f.Owner.Capture(), f.Id);
        Assert.AreEqual(Sr6PlayOutcome.Available, result.Outcome, result.Error);
        return result.Review!;
    }

    private static void ContinuationApplyPlay(Fixture f, Sr6PlayReview review, Sr6PlayAction action, Sr6PlayState after)
    {
        var result = new Sr6PlayService(f.Store, f.Owner).Apply(f.Owner.Capture(), new(review, action, after, Guid.NewGuid(), true));
        Assert.AreEqual(Sr6PlayOutcome.Applied, result.Outcome, result.Error);
    }

    private static void ContinuationStartSession(Fixture f)
    {
        var review = ContinuationPlayReview(f);
        ContinuationApplyPlay(f, review, Sr6PlayAction.StartSession, review.Before with { AvailableEdge = review.StartingEdge });
    }

    private static void ContinuationRecordInjury(Fixture f)
    {
        var review = ContinuationPlayReview(f);
        ContinuationApplyPlay(f, review, Sr6PlayAction.RecordCondition, review.Before with { Physical = review.PhysicalCapacity });
        review = ContinuationPlayReview(f);
        ContinuationApplyPlay(f, review, Sr6PlayAction.RecordCondition, review.Before with { Overflow = 1 });
        ContinuationStartSession(f);
    }
}
