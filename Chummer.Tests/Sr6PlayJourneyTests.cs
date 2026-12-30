using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

// Shares the real bootstrap/finalization fixture and atomic-write fault injector.
public sealed partial class Sr6CareerAttributeAdvancementTests
{
    [TestMethod]
    public void Play_review_starts_uninitialized_and_binds_the_finalized_workspace()
    {
        using var f = new Fixture(3);
        byte[] before = File.ReadAllBytes(f.RecordPath);
        var saved = f.Read();
        var review = PlayReview(f);
        Assert.AreEqual(new Sr6PlayState(0, 0, 0, null), review.Before);
        Assert.AreEqual(Sr6PlaySchemas.ReviewV1, review.Schema);
        Assert.AreEqual(f.Owner.Capture().Owner.NormalizedValue, review.OwnerId);
        Assert.AreEqual(f.Id, review.WorkspaceId);
        Assert.IsFalse(string.IsNullOrWhiteSpace(review.IncarnationId));
        Assert.AreEqual(saved.ContentRevision, review.WorkspaceRevision);
        Assert.AreEqual(saved.SavedRevision, review.SavedRevision);
        Assert.AreEqual(10, review.PhysicalCapacity);
        Assert.AreEqual(9, review.StunCapacity);
        Assert.AreEqual(6, review.OverflowCapacity);
        Assert.AreEqual(7, review.EdgeCapacity);
        Assert.AreEqual(NaturalPlayEdge(f), review.StartingEdge);
        Assert.IsTrue(review.SourceAnchorIds.Count is > 0 and <= 128);
        Assert.AreEqual(Sr6PlayIntegrity.BindingDigest(review), review.BindingDigest);
        Assert.IsNull(XDocument.Parse(saved.Document.Content).Root!.Element("sr6availableedge"));
        Assert.IsNull(saved.Document.AuxiliaryState.Sr6PlayReceipts);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    public void Play_damage_and_overflow_are_separate_and_session_start_never_heals()
    {
        using var f = new Fixture(3);
        string? priorEdgeUsed = XDocument.Parse(f.Read().Document.Content).Root!.Element("edgeused")?.Value;
        var review = PlayReview(f);
        // Filling physical cannot create overflow in the same operation: it was not full on entry.
        AssertPlayRefused(f, PlayCommand(review, Sr6PlayAction.RecordCondition,
            review.Before with { Physical = review.PhysicalCapacity, Overflow = 1 }));
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordCondition,
            review.Before with { Physical = review.PhysicalCapacity, Stun = 2 }));
        review = PlayReview(f);
        Assert.IsNull(review.Before.AvailableEdge);
        AssertPlayCounters(f, review.Before);
        Assert.IsNull(XDocument.Parse(f.Read().Document.Content).Root!.Element("sr6availableedge"));

        var injured = review.Before with { Overflow = 1 };
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordCondition, injured));
        review = PlayReview(f);
        Assert.AreEqual(injured, review.Before);
        var command = PlayCommand(review, Sr6PlayAction.StartSession,
            injured with { AvailableEdge = review.StartingEdge });
        var receipt = ApplyPlay(f, command);
        Assert.AreEqual(command.Review.WorkspaceRevision + 1, receipt.CommittedRevision);
        Assert.AreEqual(Sr6PlayIntegrity.ReceiptDigest(receipt), receipt.ReceiptDigest);
        AssertPlayCounters(f, command.After);
        Assert.AreEqual(command.After, PlayReview(f).Before);
        Assert.AreEqual(priorEdgeUsed, XDocument.Parse(f.Read().Document.Content).Root!.Element("edgeused")?.Value);
        Assert.HasCount(3, f.Read().Document.AuxiliaryState.Sr6PlayReceipts!);
    }

    [TestMethod]
    public void Play_available_edge_can_exceed_natural_rating_and_explicit_session_start_resets_it()
    {
        using var f = new Fixture(3);
        var review = PlayReview(f);
        int naturalEdge = NaturalPlayEdge(f);
        Assert.IsTrue(naturalEdge < 7);
        AssertPlayRefused(f, PlayCommand(review, Sr6PlayAction.RecordEdge,
            review.Before with { AvailableEdge = 1 }));
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.StartSession,
            review.Before with { AvailableEdge = naturalEdge }));
        review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordEdge, review.Before with { AvailableEdge = 7 }));
        review = PlayReview(f);
        Assert.AreEqual(7, review.Before.AvailableEdge);
        Assert.AreEqual(naturalEdge, NaturalPlayEdge(f));
        AssertPlayCounters(f, review.Before);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordEdge, review.Before with { AvailableEdge = 0 }));
        review = PlayReview(f);
        Assert.AreEqual(0, review.Before.AvailableEdge);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.StartSession,
            review.Before with { AvailableEdge = naturalEdge }));
        review = PlayReview(f);
        Assert.AreEqual(naturalEdge, review.Before.AvailableEdge);
        // A new explicitly confirmed session start is permitted even if its counters are unchanged.
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.StartSession, review.Before));
        Assert.HasCount(5, f.Read().Document.AuxiliaryState.Sr6PlayReceipts!);
    }

    [TestMethod]
    [DataRow("physical-negative")]
    [DataRow("physical-over-capacity")]
    [DataRow("stun-negative")]
    [DataRow("stun-over-capacity")]
    [DataRow("overflow-negative")]
    [DataRow("overflow-over-capacity")]
    [DataRow("overflow-before-full")]
    [DataRow("edge-negative")]
    [DataRow("edge-over-seven")]
    [DataRow("edge-uninitialize")]
    [DataRow("condition-changes-edge")]
    [DataRow("edge-changes-condition")]
    [DataRow("start-changes-condition")]
    [DataRow("start-uses-wrong-edge")]
    [DataRow("condition-no-op")]
    [DataRow("edge-no-op")]
    public void Play_invalid_state_transitions_never_write(string invalid)
    {
        using var f = new Fixture(3);
        var review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.StartSession,
            review.Before with { AvailableEdge = review.StartingEdge }));
        review = PlayReview(f);
        var before = review.Before;
        var (action, after) = invalid switch
        {
            "physical-negative" => (Sr6PlayAction.RecordCondition, before with { Physical = -1 }),
            "physical-over-capacity" => (Sr6PlayAction.RecordCondition, before with { Physical = review.PhysicalCapacity + 1 }),
            "stun-negative" => (Sr6PlayAction.RecordCondition, before with { Stun = -1 }),
            "stun-over-capacity" => (Sr6PlayAction.RecordCondition, before with { Stun = review.StunCapacity + 1 }),
            "overflow-negative" => (Sr6PlayAction.RecordCondition, before with { Overflow = -1 }),
            "overflow-over-capacity" => (Sr6PlayAction.RecordCondition, before with { Physical = review.PhysicalCapacity, Overflow = review.OverflowCapacity + 1 }),
            "overflow-before-full" => (Sr6PlayAction.RecordCondition, before with { Overflow = 1 }),
            "edge-negative" => (Sr6PlayAction.RecordEdge, before with { AvailableEdge = -1 }),
            "edge-over-seven" => (Sr6PlayAction.RecordEdge, before with { AvailableEdge = 8 }),
            "edge-uninitialize" => (Sr6PlayAction.RecordEdge, before with { AvailableEdge = null }),
            "condition-changes-edge" => (Sr6PlayAction.RecordCondition, before with { Physical = 1, AvailableEdge = 7 }),
            "edge-changes-condition" => (Sr6PlayAction.RecordEdge, before with { Physical = 1, AvailableEdge = 7 }),
            "start-changes-condition" => (Sr6PlayAction.StartSession, before with { Physical = 1 }),
            "start-uses-wrong-edge" => (Sr6PlayAction.StartSession, before with { AvailableEdge = 7 }),
            "condition-no-op" => (Sr6PlayAction.RecordCondition, before),
            "edge-no-op" => (Sr6PlayAction.RecordEdge, before),
            _ => throw new AssertFailedException("Unknown transition case")
        };
        AssertPlayRefused(f, PlayCommand(review, action, after));
        Assert.AreEqual(before, PlayReview(f).Before);
        Assert.HasCount(1, f.Read().Document.AuxiliaryState.Sr6PlayReceipts!);
    }

    [TestMethod]
    public void Play_overflow_bounds_are_checked_when_physical_is_already_full()
    {
        using var f = new Fixture(3);
        var review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordCondition,
            review.Before with { Physical = review.PhysicalCapacity }));
        review = PlayReview(f);
        AssertPlayRefused(f, PlayCommand(review, Sr6PlayAction.RecordCondition,
            review.Before with { Overflow = review.OverflowCapacity + 1 }));
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordCondition,
            review.Before with { Overflow = review.OverflowCapacity }));
        Assert.AreEqual(review.OverflowCapacity, PlayReview(f).Before.Overflow);
        AssertPlayCounters(f, PlayReview(f).Before);
        review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordCondition,
            review.Before with { Stun = review.StunCapacity }));
        review = PlayReview(f);
        Assert.AreEqual(review.StunCapacity, review.Before.Stun);
        // Healing is an explicit condition edit; the uninitialized Edge stays uninitialized.
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordCondition, new(0, 0, 0, null)));
        Assert.AreEqual(new Sr6PlayState(0, 0, 0, null), PlayReview(f).Before);
        AssertPlayCounters(f, PlayReview(f).Before);
    }

    [TestMethod]
    public void Play_historical_lookup_reopens_after_later_operations_without_replaying_mutation()
    {
        using var f = new Fixture(3);
        var review = PlayReview(f);
        var first = PlayCommand(review, Sr6PlayAction.StartSession,
            review.Before with { AvailableEdge = review.StartingEdge });
        var receipt = ApplyPlay(f, first);
        review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordCondition, review.Before with { Physical = 2, Stun = 1 }));
        review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordEdge, review.Before with { AvailableEdge = 7 }));
        byte[] before = File.ReadAllBytes(f.RecordPath);
        var coldStore = new FileWorkspaceStore(f.Directory);
        var cold = new Sr6PlayService(coldStore, f.Owner);
        var found = cold.Lookup(f.Owner.Capture(), first);
        Assert.AreEqual(Sr6PlayOutcome.Replayed, found.Outcome, found.Error);
        Assert.AreEqual(receipt.ReceiptDigest, found.Receipt!.ReceiptDigest);
        Assert.AreEqual(receipt.CommittedRevision, found.Receipt.CommittedRevision);
        Assert.AreEqual(Sr6PlayOutcome.Replayed, cold.Apply(f.Owner.Capture(), first).Outcome);
        Assert.HasCount(3, coldStore.Get(f.Id).Value!.Document.AuxiliaryState.Sr6PlayReceipts!);
        Assert.AreEqual(new Sr6PlayState(2, 1, 0, 7), cold.Review(f.Owner.Capture(), f.Id).Review!.Before);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));

        var changedIntent = first with
        {
            Action = Sr6PlayAction.RecordCondition,
            After = first.Review.Before with { Physical = 1 }
        };
        Assert.AreEqual(Sr6PlayOutcome.IdempotencyConflict, cold.Lookup(f.Owner.Capture(), changedIntent).Outcome);
        Assert.AreEqual(Sr6PlayOutcome.IdempotencyConflict, cold.Apply(f.Owner.Capture(), changedIntent).Outcome);
        var latest = PlayReview(f);
        var reusedId = PlayCommand(latest, Sr6PlayAction.RecordEdge,
            latest.Before with { AvailableEdge = 0 }) with { OperationId = first.OperationId };
        Assert.AreEqual(Sr6PlayOutcome.IdempotencyConflict, cold.Apply(f.Owner.Capture(), reusedId).Outcome);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    public void Play_stale_review_and_uncheckpointed_notes_cannot_mutate()
    {
        using var f = new Fixture(3);
        var review = PlayReview(f);
        var command = PlayCommand(review, Sr6PlayAction.RecordCondition, review.Before with { Physical = 1 });
        var saved = f.Read();
        var root = XDocument.Parse(saved.Document.Content).Root!;
        root.SetElementValue("notes", "Session notes awaiting checkpoint");
        Assert.IsTrue(f.Store.ReplaceWorkspaceDocument(f.Id, saved.ContentRevision,
            saved.Document with { State = saved.Document.State with { Payload = root.ToString(SaveOptions.DisableFormatting) } }).Success);
        AssertPlayRefused(f, command);
        byte[] beforeReview = File.ReadAllBytes(f.RecordPath);
        AssertPlayFailure(new Sr6PlayService(f.Store, f.Owner).Review(f.Owner.Capture(), f.Id));
        CollectionAssert.AreEqual(beforeReview, File.ReadAllBytes(f.RecordPath));
        Assert.IsTrue(f.Store.SaveCheckpoint(f.Id, f.Read().ContentRevision).Success);
        AssertPlayRefused(f, command, Sr6PlayOutcome.Conflict);
        review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordCondition, review.Before with { Physical = 1 }));
        Assert.AreEqual("Session notes awaiting checkpoint", XDocument.Parse(f.Read().Document.Content).Root!.Element("notes")!.Value);
    }

    [TestMethod]
    public void Play_and_career_cannot_reuse_each_others_durable_operation_ids()
    {
        using var f = new Fixture(3);
        var career = f.Command(f.Quote());
        Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, f.Advance(career).Outcome);
        var review = PlayReview(f);
        var play = PlayCommand(review, Sr6PlayAction.RecordCondition, review.Before with { Physical = 1 });
        AssertPlayRefused(f, play with { OperationId = career.OperationId }, Sr6PlayOutcome.IdempotencyConflict);
        ApplyPlay(f, play);
        byte[] before = File.ReadAllBytes(f.RecordPath);
        var reused = f.Command(f.Quote()) with { OperationId = play.OperationId };
        Assert.AreEqual(Sr6CareerAttributeOutcome.IdempotencyConflict, f.Advance(reused).Outcome);
        Assert.HasCount(1, f.Read().Document.AuxiliaryState.Sr6CareerAttributeReceipts!);
        Assert.HasCount(1, f.Read().Document.AuxiliaryState.Sr6PlayReceipts!);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    [DataRow("owner")]
    [DataRow("incarnation")]
    [DataRow("source")]
    [DataRow("rules")]
    [DataRow("revision")]
    [DataRow("saved-revision")]
    public void Play_rebound_review_cannot_supply_authority(string changed)
    {
        using var f = new Fixture(3);
        var review = PlayReview(f);
        var altered = changed switch
        {
            "owner" => review with { OwnerId = "another-owner" },
            "incarnation" => review with { IncarnationId = Guid.NewGuid().ToString("N") },
            "source" => review with { SourceDigest = Sr6PlayIntegrity.Digest("different-source") },
            "rules" => review with { RuleDigest = Sr6PlayIntegrity.Digest("different-rules") },
            "revision" => review with { WorkspaceRevision = review.WorkspaceRevision + 1, SavedRevision = review.SavedRevision + 1 },
            "saved-revision" => review with { SavedRevision = review.SavedRevision - 1 },
            _ => throw new AssertFailedException("Unknown binding case")
        };
        altered = altered with { BindingDigest = Sr6PlayIntegrity.BindingDigest(altered) };
        AssertPlayRefused(f, PlayCommand(altered, Sr6PlayAction.RecordCondition,
            altered.Before with { Physical = 1 }), Sr6PlayOutcome.Conflict);
    }

    [TestMethod]
    public void Play_review_from_another_finalized_workspace_cannot_be_retargeted()
    {
        using var source = new Fixture(3);
        using var target = new Fixture(3);
        byte[] sourceBefore = File.ReadAllBytes(source.RecordPath);
        var review = PlayReview(source) with { WorkspaceId = target.Id };
        review = review with { BindingDigest = Sr6PlayIntegrity.BindingDigest(review) };
        AssertPlayRefused(target, PlayCommand(review, Sr6PlayAction.RecordCondition,
            review.Before with { Physical = 1 }), Sr6PlayOutcome.Conflict);
        CollectionAssert.AreEqual(sourceBefore, File.ReadAllBytes(source.RecordPath));
    }

    [TestMethod]
    public void Play_owner_admission_precedes_historical_lookup_and_mutation()
    {
        using var f = new Fixture(3);
        var review = PlayReview(f);
        var command = PlayCommand(review, Sr6PlayAction.StartSession,
            review.Before with { AvailableEdge = review.StartingEdge });
        ApplyPlay(f, command);
        byte[] before = File.ReadAllBytes(f.RecordPath);
        var service = new Sr6PlayService(f.Store, f.Owner);
        var forgedStamp = f.Owner.Capture() with { Owner = new("another-owner") };
        AssertPlayFailure(service.Review(forgedStamp, f.Id));
        AssertPlayFailure(service.Lookup(forgedStamp, command));
        AssertPlayFailure(service.Apply(forgedStamp, command));
        // A different live authority is also insufficient to read this local owner's history.
        using var foreign = new RequestOwnerContextAccessor(new("another-owner"));
        var foreignService = new Sr6PlayService(f.Store, foreign);
        AssertPlayFailure(foreignService.Review(foreign.Capture(), f.Id));
        AssertPlayFailure(foreignService.Lookup(foreign.Capture(), command));
        AssertPlayFailure(foreignService.Apply(foreign.Capture(), command));
        AssertPlayFailure(service.Apply(f.Owner.Capture(), command with { ExplicitlyConfirmed = false }));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    public void Play_malformed_or_oversized_commands_cannot_write()
    {
        using var f = new Fixture(3);
        var review = PlayReview(f);
        var command = PlayCommand(review, Sr6PlayAction.RecordCondition, review.Before with { Physical = 1 });
        AssertPlayRefused(f, command with { OperationId = Guid.Empty });
        AssertPlayRefused(f, command with { ExplicitlyConfirmed = false });
        AssertPlayRefused(f, command with { Action = (Sr6PlayAction)0 });
        AssertPlayRefused(f, command with { Action = (Sr6PlayAction)99 });
        var oversized = review with
        {
            SourceAnchorIds = Enumerable.Range(1, 129).Select(page => $"sr6_core_de_2024:p{page}").ToArray()
        };
        oversized = oversized with { BindingDigest = Sr6PlayIntegrity.BindingDigest(oversized) };
        command = command with { Review = oversized };
        Assert.IsFalse(Sr6PlayIntegrity.IsConfirmed(command));
        Assert.IsFalse(Sr6PlayIntegrity.TryFreezeCommand(command, out _));
        AssertPlayRefused(f, command);
    }

    [TestMethod]
    public void Play_notes_checkpoint_and_natural_body_advancement_preserve_accumulated_injury()
    {
        using var f = new Fixture(2);
        var review = PlayReview(f);
        Assert.AreEqual(9, review.PhysicalCapacity);
        Assert.AreEqual(4, review.OverflowCapacity);
        var start = PlayCommand(review, Sr6PlayAction.StartSession,
            review.Before with { AvailableEdge = review.StartingEdge });
        var firstReceipt = ApplyPlay(f, start);
        review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordCondition,
            review.Before with { Physical = review.PhysicalCapacity, Stun = 2 }));
        review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordCondition, review.Before with { Overflow = 1 }));
        review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordEdge, review.Before with { AvailableEdge = 7 }));
        var injuries = PlayReview(f).Before;
        f.Edit(root => root.SetElementValue("notes", "Keep these wounds across the Body purchase."));
        Assert.AreEqual(injuries, PlayReview(f).Before);
        var quote = f.Quote();
        Assert.AreEqual(2, quote.NaturalRating);
        Assert.AreEqual(15, quote.KarmaCost);
        Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, f.Advance(f.Command(quote)).Outcome);
        review = PlayReview(f);
        Assert.AreEqual(10, review.PhysicalCapacity);
        Assert.AreEqual(6, review.OverflowCapacity);
        Assert.AreEqual(9, review.StunCapacity);
        Assert.AreEqual(injuries, review.Before);
        Assert.IsTrue(review.Before.Physical < review.PhysicalCapacity);
        Assert.AreEqual(1, review.Before.Overflow);
        AssertPlayCounters(f, injuries);
        Assert.AreEqual("Keep these wounds across the Body purchase.", XDocument.Parse(f.Read().Document.Content).Root!.Element("notes")!.Value);
        Assert.HasCount(4, f.Read().Document.AuxiliaryState.Sr6PlayReceipts!);
        Assert.HasCount(1, f.Read().Document.AuxiliaryState.Sr6CareerAttributeReceipts!);
        Assert.AreEqual(7, PlayRecordVersion(f));
        byte[] before = File.ReadAllBytes(f.RecordPath);
        var cold = new Sr6PlayService(new FileWorkspaceStore(f.Directory), f.Owner);
        Assert.AreEqual(injuries, cold.Review(f.Owner.Capture(), f.Id).Review!.Before);
        var found = cold.Lookup(f.Owner.Capture(), start);
        Assert.AreEqual(Sr6PlayOutcome.Replayed, found.Outcome, found.Error);
        Assert.AreEqual(firstReceipt.ReceiptDigest, found.Receipt!.ReceiptDigest);
        Assert.AreEqual(Sr6PlayOutcome.Replayed, cold.Apply(f.Owner.Capture(), start).Outcome);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.StartSession,
            injuries with { AvailableEdge = review.StartingEdge }));
        Assert.AreEqual(injuries with { AvailableEdge = review.StartingEdge }, PlayReview(f).Before);
    }

    [TestMethod]
    public void Play_version_seven_is_reserved_for_nonempty_play_history()
    {
        using var f = new Fixture(3);
        int ordinaryVersion = PlayRecordVersion(f);
        Assert.IsTrue(ordinaryVersion < 6);
        Assert.IsNull(f.Read().Document.AuxiliaryState.Sr6PlayReceipts);
        _ = PlayReview(f);
        Assert.AreEqual(ordinaryVersion, PlayRecordVersion(f));
        Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, f.Advance(f.Command(f.Quote())).Outcome);
        Assert.AreEqual(6, PlayRecordVersion(f));
        Assert.IsNull(f.Read().Document.AuxiliaryState.Sr6PlayReceipts);
        var review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.StartSession,
            review.Before with { AvailableEdge = review.StartingEdge }));
        Assert.AreEqual(7, PlayRecordVersion(f));
        Assert.HasCount(1, f.Read().Document.AuxiliaryState.Sr6CareerAttributeReceipts!);
        Assert.HasCount(1, f.Read().Document.AuxiliaryState.Sr6PlayReceipts!);
    }

    [TestMethod]
    [DataRow("SchemaVersion")]
    [DataRow("PayloadKind")]
    [DataRow("Format")]
    public void First_play_receipt_cannot_upgrade_an_unreadable_envelope(string field)
    {
        using var f = new Fixture(3);
        var review = PlayReview(f);
        var command = PlayCommand(review, Sr6PlayAction.StartSession,
            review.Before with { AvailableEdge = review.StartingEdge });
        var record = JsonNode.Parse(File.ReadAllText(f.RecordPath))!;
        Assert.AreEqual(4, record["RecordSchemaVersion"]!.GetValue<int>());
        if (field == "Format") record[field] = "Json";
        else if (field == "SchemaVersion") record["Envelope"]![field] = 2;
        else record["Envelope"]![field] = "sr5/chum5-xml";
        File.WriteAllText(f.RecordPath, record.ToJsonString());
        byte[] before = File.ReadAllBytes(f.RecordPath);
        var service = new Sr6PlayService(new FileWorkspaceStore(f.Directory), f.Owner);
        Assert.AreNotEqual(Sr6PlayOutcome.Available, service.Review(f.Owner.Capture(), f.Id).Outcome);
        Assert.IsNull(service.Apply(f.Owner.Capture(), command).Receipt);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    [DataRow("format")]
    [DataRow("missing-format")]
    [DataRow("schema-version")]
    [DataRow("missing-schema-version")]
    [DataRow("payload-kind")]
    [DataRow("missing-payload-kind")]
    [DataRow("remove")]
    [DataRow("amount")]
    [DataRow("date")]
    [DataRow("reason")]
    [DataRow("type")]
    [DataRow("refund")]
    [DataRow("forcecareervisible")]
    [DataRow("guid")]
    [DataRow("duplicate")]
    [DataRow("second-guid")]
    [DataRow("duplicate-expenses")]
    public void Historical_play_refuses_changed_career_expenses_or_envelope_on_cold_open(string change)
    {
        using var f = new Fixture(3);
        var advance = f.Command(f.Quote());
        Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, f.Advance(advance).Outcome);
        var review = PlayReview(f);
        var command = PlayCommand(review, Sr6PlayAction.StartSession,
            review.Before with { AvailableEdge = review.StartingEdge });
        var receipt = ApplyPlay(f, command);
        review = PlayReview(f);
        var pending = PlayCommand(review, Sr6PlayAction.RecordCondition, review.Before with { Physical = 1 });
        AddUncheckpointedHistoricalPlayNotes(f);
        byte[] intact = File.ReadAllBytes(f.RecordPath);
        var service = new Sr6PlayService(new FileWorkspaceStore(f.Directory), f.Owner);
        var replay = service.Lookup(f.Owner.Capture(), command);
        Assert.AreEqual(Sr6PlayOutcome.Replayed, replay.Outcome, replay.Error);
        Assert.AreEqual(receipt.ReceiptDigest, replay.Receipt!.ReceiptDigest);
        Assert.AreEqual(Sr6PlayOutcome.NotFound, service.Lookup(f.Owner.Capture(), pending).Outcome);
        CollectionAssert.AreEqual(intact, File.ReadAllBytes(f.RecordPath));

        var record = JsonNode.Parse(intact)!;
        var envelope = record["Envelope"]!;
        switch (change)
        {
            case "format": record["Format"] = "Json"; break;
            case "missing-format": record.AsObject().Remove("Format"); break;
            case "schema-version": envelope["SchemaVersion"] = 2; break;
            case "missing-schema-version": envelope.AsObject().Remove("SchemaVersion"); break;
            case "payload-kind": envelope["PayloadKind"] = "sr5/chum5-xml"; break;
            case "missing-payload-kind": envelope.AsObject().Remove("PayloadKind"); break;
            default:
            {
                var root = XDocument.Parse(envelope["Payload"]!.GetValue<string>()).Root!;
                var expense = root.Element("expenses")!.Elements().Single(x =>
                    Guid.TryParse(x.Element("guid")?.Value, out var id) && id == advance.OperationId);
                switch (change)
                {
                    case "remove": expense.Remove(); break;
                    case "amount": expense.SetElementValue("amount", "-1"); break;
                    case "date": expense.SetElementValue("date", "2081-01-02T00:00:00"); break;
                    case "reason": expense.SetElementValue("reason", "Changed purchase reason"); break;
                    case "type": expense.SetElementValue("type", "Nuyen"); break;
                    case "refund": expense.SetElementValue("refund", true); break;
                    case "forcecareervisible": expense.SetElementValue("forcecareervisible", false); break;
                    case "guid": expense.SetElementValue("guid", Guid.NewGuid()); break;
                    case "duplicate": expense.AddAfterSelf(new XElement(expense)); break;
                    case "second-guid":
                        var extra = new XElement(expense);
                        extra.AddFirst(new XElement("guid", Guid.NewGuid()));
                        expense.AddAfterSelf(extra);
                        break;
                    case "duplicate-expenses": root.Add(new XElement("expenses")); break;
                    default: throw new AssertFailedException("Unknown expense change");
                }
                envelope["Payload"] = root.ToString(SaveOptions.DisableFormatting);
                break;
            }
        }
        File.WriteAllText(f.RecordPath, record.ToJsonString());
        byte[] corrupted = File.ReadAllBytes(f.RecordPath);
        CollectionAssert.AreNotEqual(intact, corrupted, "The row must change the stored record.");
        var coldStore = new FileWorkspaceStore(f.Directory);
        var read = coldStore.Get(f.Id);
        Assert.AreEqual(WorkspaceOperationOutcome.Corrupt, read.Outcome, change);
        Assert.IsNull(read.Value);
        CollectionAssert.AreEqual(corrupted, File.ReadAllBytes(f.RecordPath), "Get rewrote the record.");
        service = new Sr6PlayService(coldStore, f.Owner);
        foreach (var (operation, invoke) in new (string, Func<Sr6PlayResult>)[]
        {
            ("Review", () => service.Review(f.Owner.Capture(), f.Id)),
            ("Lookup history", () => service.Lookup(f.Owner.Capture(), command)),
            ("Apply history", () => service.Apply(f.Owner.Capture(), command)),
            ("Lookup pending", () => service.Lookup(f.Owner.Capture(), pending)),
            ("Apply pending", () => service.Apply(f.Owner.Capture(), pending))
        })
        {
            var result = invoke();
            Assert.AreEqual(Sr6PlayOutcome.Corrupt, result.Outcome, $"{change}: {operation}: {result.Error}");
            Assert.IsNull(result.Receipt, operation);
            Assert.IsNull(result.Review, operation);
            CollectionAssert.AreEqual(corrupted, File.ReadAllBytes(f.RecordPath), operation);
        }

        var after = JsonNode.Parse(File.ReadAllBytes(f.RecordPath))!;
        var original = JsonNode.Parse(intact)!;
        foreach (string field in new[] { "AuxiliaryState", "LocalHistory", "ContentRevision", "SavedRevision" })
            Assert.IsTrue(JsonNode.DeepEquals(original[field], after[field]), $"{change}: changed {field}");
        Assert.AreEqual(receipt.CommittedRevision + 1, after["ContentRevision"]!.GetValue<long>());
        Assert.AreEqual(receipt.CommittedRevision, after["SavedRevision"]!.GetValue<long>());
        Assert.AreEqual("Session notes awaiting historical replay",
            XDocument.Parse(after["Envelope"]!["Payload"]!.GetValue<string>()).Root!.Element("notes")!.Value);
    }

    [TestMethod]
    [DataRow("workspace")]
    [DataRow("sr6/chum6-xml")]
    public void Historical_play_accepts_native_payload_kinds_without_checkpointing_pending_notes(string payloadKind)
    {
        using var f = new Fixture(3);
        Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, f.Advance(f.Command(f.Quote())).Outcome);
        var review = PlayReview(f);
        var command = PlayCommand(review, Sr6PlayAction.StartSession,
            review.Before with { AvailableEdge = review.StartingEdge });
        var receipt = ApplyPlay(f, command);
        AddUncheckpointedHistoricalPlayNotes(f);
        var record = JsonNode.Parse(File.ReadAllBytes(f.RecordPath))!;
        record["Envelope"]!["PayloadKind"] = payloadKind;
        File.WriteAllText(f.RecordPath, record.ToJsonString());
        byte[] before = File.ReadAllBytes(f.RecordPath);

        var coldStore = new FileWorkspaceStore(f.Directory);
        var read = coldStore.Get(f.Id);
        Assert.IsTrue(read.Success, read.Error);
        Assert.AreEqual(payloadKind, read.Value!.Document.PayloadKind);
        Assert.AreEqual(receipt.CommittedRevision + 1, read.Value.ContentRevision);
        Assert.AreEqual(receipt.CommittedRevision, read.Value.SavedRevision);
        Assert.HasCount(1, read.Value.Document.AuxiliaryState.Sr6CareerAttributeReceipts!);
        Assert.HasCount(1, read.Value.Document.AuxiliaryState.Sr6PlayReceipts!);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
        var service = new Sr6PlayService(coldStore, f.Owner);
        foreach (var result in new[] { service.Lookup(f.Owner.Capture(), command), service.Apply(f.Owner.Capture(), command) })
        {
            Assert.AreEqual(Sr6PlayOutcome.Replayed, result.Outcome, result.Error);
            Assert.AreEqual(receipt.ReceiptDigest, result.Receipt!.ReceiptDigest);
            Assert.AreEqual(receipt.CommittedRevision, result.Receipt.CommittedRevision);
        }
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    public void Play_version_seven_without_a_play_ledger_is_corrupt()
    {
        using var f = new Fixture(3);
        var record = JsonNode.Parse(File.ReadAllText(f.RecordPath))!;
        record["RecordSchemaVersion"] = 7;
        File.WriteAllText(f.RecordPath, record.ToJsonString());
        byte[] before = File.ReadAllBytes(f.RecordPath);
        Assert.AreEqual(WorkspaceOperationOutcome.Corrupt, new FileWorkspaceStore(f.Directory).Get(f.Id).Outcome);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(4)]
    [DataRow(5)]
    [DataRow(6)]
    [DataRow(8)]
    public void Play_unknown_or_downgraded_receipt_versions_fail_closed(int version)
    {
        using var f = new Fixture(3);
        var review = PlayReview(f);
        var command = PlayCommand(review, Sr6PlayAction.StartSession,
            review.Before with { AvailableEdge = review.StartingEdge });
        ApplyPlay(f, command);
        var record = JsonNode.Parse(File.ReadAllText(f.RecordPath))!;
        record["RecordSchemaVersion"] = version;
        File.WriteAllText(f.RecordPath, record.ToJsonString());
        AssertCorruptPlayRecordIsUnchanged(f, command);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("null")]
    [DataRow("empty")]
    [DataRow("digest")]
    [DataRow("payload")]
    [DataRow("duplicate")]
    public void Play_corrupted_or_missing_ledger_is_never_rewritten(string corruption)
    {
        using var f = new Fixture(3);
        var review = PlayReview(f);
        var command = PlayCommand(review, Sr6PlayAction.StartSession,
            review.Before with { AvailableEdge = review.StartingEdge });
        ApplyPlay(f, command);
        var record = JsonNode.Parse(File.ReadAllText(f.RecordPath))!;
        var auxiliary = record["AuxiliaryState"]!.AsObject();
        var ledger = auxiliary["Sr6PlayReceipts"]!.AsArray();
        switch (corruption)
        {
            case "missing": auxiliary.Remove("Sr6PlayReceipts"); break;
            case "null": auxiliary["Sr6PlayReceipts"] = null; break;
            case "empty": ledger.Clear(); break;
            case "digest": ledger[0]!["ReceiptDigest"] = Sr6PlayIntegrity.Digest("corrupt-receipt"); break;
            case "payload": ledger[0]!["Command"]!["After"]!["Physical"] = 1; break;
            case "duplicate": ledger.Add(ledger[0]!.DeepClone()); break;
            default: throw new AssertFailedException("Unknown corruption case");
        }
        File.WriteAllText(f.RecordPath, record.ToJsonString());
        AssertCorruptPlayRecordIsUnchanged(f, command);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Play_generic_auxiliary_writer_cannot_remove_or_rewrite_history(bool rewrite)
    {
        using var f = new Fixture(3);
        var review = PlayReview(f);
        var command = PlayCommand(review, Sr6PlayAction.StartSession,
            review.Before with { AvailableEdge = review.StartingEdge });
        ApplyPlay(f, command);
        var saved = f.Read();
        var receipt = saved.Document.AuxiliaryState.Sr6PlayReceipts!.Single();
        var replacement = saved.Document with { State = saved.Document.State with
        {
            AuxiliaryState = saved.Document.AuxiliaryState with
            {
                Sr6PlayReceipts = rewrite ? [receipt with { ReceiptDigest = Sr6PlayIntegrity.Digest("rewrite") }] : null
            }
        } };
        byte[] before = File.ReadAllBytes(f.RecordPath);
        Assert.IsFalse(f.Store.ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(f.Id,
            saved.ContentRevision, saved.Document.AuxiliaryStateDigest, replacement).Success);
        Assert.AreEqual(7, PlayRecordVersion(f));
        Assert.AreEqual(Sr6PlayOutcome.Replayed, new Sr6PlayService(f.Store, f.Owner).Lookup(f.Owner.Capture(), command).Outcome);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    [DataRow("remove")]
    [DataRow("rewrite")]
    [DataRow("downgrade")]
    public void Play_atomic_writer_preserves_the_receipt_fence(string attemptedChange)
    {
        using var f = new Fixture(3);
        var review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.StartSession,
            review.Before with { AvailableEdge = review.StartingEdge }));
        byte[] before = File.ReadAllBytes(f.RecordPath);
        var candidate = JsonNode.Parse(before)!;
        switch (attemptedChange)
        {
            case "remove":
                candidate["AuxiliaryState"]!.AsObject().Remove("Sr6PlayReceipts");
                candidate["RecordSchemaVersion"] = 4;
                break;
            case "rewrite":
                candidate["AuxiliaryState"]!["Sr6PlayReceipts"]![0]!["Command"]!["After"]!["Physical"] = 1;
                break;
            case "downgrade": candidate["RecordSchemaVersion"] = 6; break;
            default: throw new AssertFailedException("Unknown write case");
        }
        // The same real restore-writer seam exercised by the existing career tests.
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic;
        var recordType = typeof(FileWorkspaceStore).GetNestedType("PersistedWorkspaceRecord", flags)!;
        var dispositionType = typeof(FileWorkspaceStore).GetNestedType("WorkspaceWriteDisposition", flags)!;
        var writer = typeof(FileWorkspaceStore).GetMethod("WriteRecordAtomically", flags | System.Reflection.BindingFlags.Instance)!;
        var record = JsonSerializer.Deserialize(candidate.ToJsonString(), recordType)!;
        object?[] arguments = [f.RecordPath, record, Enum.Parse(dispositionType, "ReplaceExisting"),
            .. writer.GetParameters().Skip(3).Select(_ => Type.Missing)];
        var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => writer.Invoke(f.Store, arguments));
        Assert.IsInstanceOfType<IOException>(error.InnerException);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
        Assert.AreEqual(7, PlayRecordVersion(f));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Play_failed_atomic_replace_retries_the_same_identity_once(bool afterReplace)
    {
        using var f = new Fixture(3);
        var review = PlayReview(f);
        var command = PlayCommand(review, Sr6PlayAction.StartSession,
            review.Before with { AvailableEdge = review.StartingEdge });
        byte[] before = File.ReadAllBytes(f.RecordPath);
        f.Fault.Stage = afterReplace ? FileWorkspaceStoreFaultStage.AfterTargetReplaced : FileWorkspaceStoreFaultStage.AfterTempFileFlushed;
        var first = new Sr6PlayService(f.Store, f.Owner).Apply(f.Owner.Capture(), command);
        f.Fault.Stage = null;
        Assert.AreEqual(afterReplace ? Sr6PlayOutcome.Applied : Sr6PlayOutcome.Unavailable, first.Outcome, first.Error);
        if (!afterReplace) CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
        var cold = new Sr6PlayService(new FileWorkspaceStore(f.Directory), f.Owner);
        var retried = cold.Apply(f.Owner.Capture(), command);
        Assert.AreEqual(afterReplace ? Sr6PlayOutcome.Replayed : Sr6PlayOutcome.Applied, retried.Outcome, retried.Error);
        Assert.AreEqual(Sr6PlayOutcome.Replayed, cold.Lookup(f.Owner.Capture(), command).Outcome);
        Assert.HasCount(1, f.Read().Document.AuxiliaryState.Sr6PlayReceipts!);
        Assert.AreEqual(review.WorkspaceRevision + 1, f.Read().ContentRevision);
        Assert.AreEqual(f.Read().ContentRevision, f.Read().SavedRevision);
        AssertPlayCounters(f, command.After);
    }

    [TestMethod]
    public void Play_competing_conditions_commit_one_atomic_revision()
    {
        using var f = new Fixture(3);
        var review = PlayReview(f);
        var commands = new[]
        {
            PlayCommand(review, Sr6PlayAction.RecordCondition, review.Before with { Physical = 1 }),
            PlayCommand(review, Sr6PlayAction.RecordCondition, review.Before with { Physical = 2 })
        };
        var results = new Sr6PlayResult[2];
        Parallel.For(0, 2, index => results[index] = new Sr6PlayService(f.Store, f.Owner).Apply(f.Owner.Capture(), commands[index]));
        Assert.AreEqual(1, results.Count(result => result.Outcome == Sr6PlayOutcome.Applied));
        Assert.AreEqual(1, results.Count(result => result.Outcome == Sr6PlayOutcome.Conflict));
        int winner = Array.FindIndex(results, result => result.Outcome == Sr6PlayOutcome.Applied);
        Assert.AreEqual(commands[winner].After, PlayReview(f).Before);
        Assert.AreEqual(review.WorkspaceRevision + 1, f.Read().ContentRevision);
        Assert.AreEqual(f.Read().ContentRevision, f.Read().SavedRevision);
        Assert.HasCount(1, f.Read().Document.AuxiliaryState.Sr6PlayReceipts!);
    }

    private static Sr6PlayReview PlayReview(Fixture f)
    {
        var result = new Sr6PlayService(f.Store, f.Owner).Review(f.Owner.Capture(), f.Id);
        Assert.AreEqual(Sr6PlayOutcome.Available, result.Outcome, result.Error);
        Assert.IsNotNull(result.Review);
        return result.Review;
    }

    private static Sr6PlayCommand PlayCommand(Sr6PlayReview review, Sr6PlayAction action, Sr6PlayState after)
        => new(review, action, after, Guid.NewGuid(), true);

    private static Sr6PlayReceipt ApplyPlay(Fixture f, Sr6PlayCommand command)
    {
        var result = new Sr6PlayService(f.Store, f.Owner).Apply(f.Owner.Capture(), command);
        Assert.AreEqual(Sr6PlayOutcome.Applied, result.Outcome, result.Error);
        Assert.IsNotNull(result.Receipt);
        Assert.AreEqual(command.OperationId, result.Receipt.Command.OperationId);
        Assert.AreEqual(command.After, result.Receipt.Command.After);
        return result.Receipt;
    }

    private static void AssertPlayRefused(Fixture f, Sr6PlayCommand command, Sr6PlayOutcome? expected = null)
    {
        byte[] before = File.ReadAllBytes(f.RecordPath);
        var result = new Sr6PlayService(f.Store, f.Owner).Apply(f.Owner.Capture(), command);
        if (expected is { } outcome) Assert.AreEqual(outcome, result.Outcome, result.Error);
        else AssertPlayFailure(result);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }

    private static void AssertPlayFailure(Sr6PlayResult result)
        => Assert.IsTrue(result.Outcome is Sr6PlayOutcome.Blocked or Sr6PlayOutcome.Conflict
            or Sr6PlayOutcome.Unavailable or Sr6PlayOutcome.Corrupt or Sr6PlayOutcome.Missing,
            $"Expected refusal, got {result.Outcome}: {result.Error}");

    private static void AssertPlayCounters(Fixture f, Sr6PlayState expected)
    {
        var root = XDocument.Parse(f.Read().Document.Content).Root!;
        Assert.AreEqual(expected.Physical, (int?)root.Element("physicalcmfilled") ?? 0);
        Assert.AreEqual(expected.Stun, (int?)root.Element("stuncmfilled") ?? 0);
        Assert.AreEqual(expected.Overflow, (int?)root.Element("physicalcmoverflow") ?? 0);
        Assert.AreEqual(expected.AvailableEdge, (int?)root.Element("sr6availableedge"));
    }

    private static int NaturalPlayEdge(Fixture f)
        => (int)XDocument.Parse(f.Read().Document.Content).Root!.Element("sr6creation")!
            .Element("passiveattributes")!.Elements("attribute")
            .Single(attribute => (string?)attribute.Attribute("id") == "Edge").Element("natural")!;

    private static int PlayRecordVersion(Fixture f)
        => JsonNode.Parse(File.ReadAllText(f.RecordPath))!["RecordSchemaVersion"]!.GetValue<int>();

    private static void AddUncheckpointedHistoricalPlayNotes(Fixture f)
    {
        var saved = f.Read();
        var root = XDocument.Parse(saved.Document.Content).Root!;
        root.SetElementValue("notes", "Session notes awaiting historical replay");
        var result = f.Store.ReplaceWorkspaceDocument(f.Id, saved.ContentRevision,
            saved.Document with { State = saved.Document.State with { Payload = root.ToString(SaveOptions.DisableFormatting) } });
        Assert.IsTrue(result.Success, result.Error);
        Assert.AreEqual(saved.ContentRevision + 1, f.Read().ContentRevision);
        Assert.AreEqual(saved.SavedRevision, f.Read().SavedRevision);
    }

    private static void AssertCorruptPlayRecordIsUnchanged(Fixture f, Sr6PlayCommand historical)
    {
        byte[] before = File.ReadAllBytes(f.RecordPath);
        var coldStore = new FileWorkspaceStore(f.Directory);
        Assert.AreEqual(WorkspaceOperationOutcome.Corrupt, coldStore.Get(f.Id).Outcome);
        var service = new Sr6PlayService(coldStore, f.Owner);
        AssertPlayFailure(service.Review(f.Owner.Capture(), f.Id));
        AssertPlayFailure(service.Lookup(f.Owner.Capture(), historical));
        AssertPlayFailure(service.Apply(f.Owner.Capture(), historical));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }
}
