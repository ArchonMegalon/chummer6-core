using System.Globalization;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class Sr6PlayIntegrityTests
{
    private static WorkspaceStoredDocument _initial = null!;

    [ClassInitialize]
    public static void Initialize(TestContext _)
    {
        // Use an actually finalized SR6 runner; tests below exercise integrity directly,
        // without relying on fabricated creation archives or calling a play transaction.
        using var fixture = new FinalizedRunner();
        _initial = fixture.Saved;
    }

    [TestMethod]
    public void Digests_are_canonical_and_exclude_only_their_own_digest_field()
    {
        Assert.AreEqual(Sr6PlayIntegrity.Digest(new Dictionary<string, int> { ["b"] = 2, ["a"] = 1 }),
            Sr6PlayIntegrity.Digest(new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 }));
        var command = Start(_initial);
        Assert.AreEqual(command.Review.BindingDigest,
            Sr6PlayIntegrity.BindingDigest(command.Review with { BindingDigest = "ignored" }));
        var receipt = Receipt(command);
        Assert.AreEqual(receipt.ReceiptDigest, Sr6PlayIntegrity.ReceiptDigest(receipt with { ReceiptDigest = "ignored" }));
        Assert.AreNotEqual(receipt.ReceiptDigest, Sr6PlayIntegrity.ReceiptDigest(receipt with { CommittedRevision = receipt.CommittedRevision + 1 }));
    }

    [TestMethod]
    public void Freeze_detaches_source_anchors_and_detects_later_input_edits()
    {
        var anchors = new[] { "sr6_core_de_2024:p45" };
        var command = Rebind(Start(_initial), q => q with { SourceAnchorIds = anchors });
        Assert.IsTrue(Sr6PlayIntegrity.TryFreezeCommand(command, out var frozen));
        anchors[0] = "changed";
        Assert.IsFalse(Sr6PlayIntegrity.IsConfirmed(command));
        Assert.IsTrue(Sr6PlayIntegrity.IsConfirmed(frozen));
        Assert.AreEqual("sr6_core_de_2024:p45", frozen.Review.SourceAnchorIds[0]);
    }

    [TestMethod]
    public void Session_start_initializes_or_resets_edge_without_healing()
    {
        var command = Rebind(Start(_initial), q => q with { Before = new(12, 11, 6, null) })
            with { After = new(12, 11, 6, 2) };
        Assert.IsTrue(Sr6PlayIntegrity.IsConfirmed(command));
        Assert.IsFalse(Sr6PlayIntegrity.IsConfirmed(command with { After = new(10, 11, 6, 2) }));
        var alreadyStarted = Rebind(command, q => q with { Before = command.After });
        Assert.IsTrue(Sr6PlayIntegrity.IsConfirmed(alreadyStarted), "Explicit session start may be a no-op.");
        Assert.IsFalse(Sr6PlayIntegrity.IsConfirmed(command with { After = command.After with { AvailableEdge = 3 } }));
    }

    [TestMethod]
    public void Edge_requires_initialization_and_can_reach_seven_independently_of_natural_edge()
    {
        var saved = Append(_initial, Start(_initial));
        var command = Command(saved, Sr6PlayAction.RecordEdge, new(0, 0, 0, 7));
        Assert.IsTrue(Sr6PlayIntegrity.IsConfirmed(command));
        Assert.IsFalse(Sr6PlayIntegrity.IsConfirmed(Command(_initial, Sr6PlayAction.RecordEdge, new(0, 0, 0, 1))));
        Assert.IsFalse(Sr6PlayIntegrity.IsConfirmed(command with { After = new(0, 0, 0, 8) }));
        Assert.IsFalse(Sr6PlayIntegrity.IsConfirmed(command with { After = new(0, 0, 0, null) }));
        Assert.IsFalse(Sr6PlayIntegrity.IsConfirmed(command with { After = new(0, 0, 0, 2) }));
        Assert.IsFalse(Sr6PlayIntegrity.IsConfirmed(command with { After = new(1, 0, 0, 7) }));
    }

    [TestMethod]
    public void Condition_edits_preserve_edge_and_do_not_implicitly_spill_damage()
    {
        var command = Command(_initial, Sr6PlayAction.RecordCondition, new(10, 9, 0, null));
        Assert.IsTrue(Sr6PlayIntegrity.IsConfirmed(command));
        foreach (var after in new Sr6PlayState[]
        {
            new(0, 0, 0, null), new(10, 9, 0, 2), new(11, 0, 0, null),
            new(0, 10, 0, null), new(10, 0, 1, null), new(-1, 0, 0, null)
        }) Assert.IsFalse(Sr6PlayIntegrity.IsConfirmed(command with { After = after }), after.ToString());

        var full = Rebind(command, q => q with { Before = new(10, 0, 0, null) });
        Assert.IsTrue(Sr6PlayIntegrity.IsConfirmed(full with { After = new(10, 0, 4, null) }));
        Assert.IsFalse(Sr6PlayIntegrity.IsConfirmed(full with { After = new(10, 0, 5, null) }));
        Assert.IsTrue(Sr6PlayIntegrity.IsConfirmed(full with { After = new(0, 0, 0, null) }), "Healing requires an explicit edit.");
    }

    [TestMethod]
    public void Reduced_capacities_preserve_accumulated_injuries_until_explicitly_edited()
    {
        var command = Rebind(Start(_initial), q => q with { Before = new(12, 11, 6, 2) });
        Assert.IsTrue(Sr6PlayIntegrity.IsConfirmed(command with { Action = Sr6PlayAction.RecordEdge, After = new(12, 11, 6, 7) }));
        Assert.IsTrue(Sr6PlayIntegrity.IsConfirmed(command with { Action = Sr6PlayAction.RecordCondition, After = new(10, 11, 6, 2) }));
        Assert.IsFalse(Sr6PlayIntegrity.IsConfirmed(command with { Action = Sr6PlayAction.RecordCondition, After = new(11, 11, 6, 2) }));
    }

    [TestMethod]
    public void Invalid_command_shapes_and_forged_bindings_are_rejected()
    {
        var command = Start(_initial);
        Assert.IsFalse(Sr6PlayIntegrity.IsConfirmed(null));
        foreach (var invalid in new Sr6PlayCommand[]
        {
            command with { ExplicitlyConfirmed = false }, command with { OperationId = Guid.Empty },
            command with { Review = null! }, command with { After = null! }, command with { Action = (Sr6PlayAction)99 },
            command with { Review = command.Review with { StartingEdge = 3 } },
            Rebind(command, q => q with { Schema = "unknown" }), Rebind(command, q => q with { OwnerId = " " }),
            Rebind(command, q => q with { OwnerId = new string('x', 257) }),
            Rebind(command, q => q with { WorkspaceId = new("../outside") }),
            Rebind(command, q => q with { IncarnationId = "not-an-incarnation" }),
            Rebind(command, q => q with { WorkspaceRevision = long.MaxValue }),
            Rebind(command, q => q with { SavedRevision = -1 }),
            Rebind(command, q => q with { SavedRevision = q.WorkspaceRevision + 1 }),
            Rebind(command, q => q with { SourceDigest = "not-a-digest" }),
            Rebind(command, q => q with { RuleDigest = "not-a-digest" }),
            Rebind(command, q => q with { PhysicalCapacity = 0 }),
            Rebind(command, q => q with { StunCapacity = -1 }),
            Rebind(command, q => q with { OverflowCapacity = 0 }),
            Rebind(command, q => q with { EdgeCapacity = 8 }),
            Rebind(command, q => q with { Before = null! }),
            Rebind(command, q => q with { Before = new(0, 0, 0, -1) }),
            Rebind(command, q => q with { SourceAnchorIds = null! }),
            Rebind(command, q => q with { SourceAnchorIds = [] }),
            Rebind(command, q => q with { SourceAnchorIds = ["duplicate", "duplicate"] }),
            Rebind(command, q => q with { SourceAnchorIds = [null!] }),
            Rebind(command, q => q with { SourceAnchorIds = [new string('x', 1025)] }),
            Rebind(command, q => q with { SourceAnchorIds = Enumerable.Range(0, 129).Select(x => "source-" + x).ToArray() })
        }) Assert.IsFalse(Sr6PlayIntegrity.TryFreezeCommand(invalid, out _));
        Assert.IsTrue(Sr6PlayIntegrity.IsConfirmed(Rebind(command,
            q => q with { SourceAnchorIds = Enumerable.Range(0, 128).Select(x => "source-" + x).ToArray() })));
    }

    [TestMethod]
    public void Complete_ledger_accepts_revision_gaps_and_replays_older_commands_against_latest_state()
    {
        var first = Start(_initial);
        var saved = Append(_initial, first);
        saved = saved with { ContentRevision = saved.ContentRevision + 2, SavedRevision = saved.SavedRevision + 2 };
        var second = Command(saved, Sr6PlayAction.RecordCondition, new(10, 3, 0, 2));
        saved = Append(saved, second);
        saved = Append(saved, Command(saved, Sr6PlayAction.RecordCondition, new(10, 3, 2, 2)));
        saved = Append(saved, Command(saved, Sr6PlayAction.RecordEdge, new(10, 3, 2, 7)));
        Assert.IsTrue(Valid(saved));
        Assert.IsTrue(Sr6PlayIntegrity.MatchesCurrentState(saved.Document.Content, saved.Document.AuxiliaryState));
        Assert.AreEqual(Sr6PlayOutcome.Replayed, Sr6PlayIntegrity.Lookup(saved, first).Outcome);
        Assert.AreEqual(Sr6PlayOutcome.Replayed, Sr6PlayIntegrity.Lookup(saved, second).Outcome);
        Assert.AreEqual(Sr6PlayOutcome.IdempotencyConflict,
            Sr6PlayIntegrity.Lookup(saved, first with { After = new(0, 0, 0, 3) }).Outcome);
        Assert.AreEqual(Sr6PlayOutcome.NotFound, Sr6PlayIntegrity.Lookup(saved, first with { OperationId = Guid.NewGuid() }).Outcome);
    }

    [TestMethod]
    public void Conditions_can_be_recorded_before_session_start_and_survive_it()
    {
        var saved = Append(_initial, Command(_initial, Sr6PlayAction.RecordCondition, new(5, 2, 0, null)));
        Assert.IsTrue(Valid(saved));
        Assert.IsTrue(Sr6PlayIntegrity.MatchesCurrentState(saved.Document.Content, saved.Document.AuxiliaryState));
        saved = Append(saved, Start(saved));
        Assert.IsTrue(Valid(saved));
        Assert.AreEqual(new Sr6PlayState(5, 2, 0, 2), saved.Document.AuxiliaryState.Sr6PlayReceipts![1].Command.After);
        Assert.IsTrue(Sr6PlayIntegrity.MatchesCurrentState(saved.Document.Content, saved.Document.AuxiliaryState));
    }

    [TestMethod]
    public void Imported_history_stays_reserved_and_new_incarnation_can_continue_it()
    {
        var oldCommand = Start(_initial);
        var imported = Append(_initial, oldCommand);
        imported = imported with
        {
            LocalHistory = new(Guid.NewGuid().ToString("N"), imported.ContentRevision,
                CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalSha256("snapshot"))
        };
        Assert.IsTrue(imported.LocalHistory.IsValid(imported.ContentRevision));
        Assert.IsTrue(Valid(imported));
        Assert.AreEqual(Sr6PlayOutcome.IdempotencyConflict, Sr6PlayIntegrity.Lookup(imported, oldCommand).Outcome);
        var newCommand = Command(imported, Sr6PlayAction.RecordEdge, new(0, 0, 0, 7));
        var continued = Append(imported, newCommand);
        Assert.IsTrue(Valid(continued));
        Assert.AreEqual(Sr6PlayOutcome.Replayed, Sr6PlayIntegrity.Lookup(continued, newCommand).Outcome);
        var malformed = continued with
        {
            LocalHistory = continued.LocalHistory! with { ImportedSnapshotDigest = Sr6PlayIntegrity.Digest("snapshot") }
        };
        Assert.IsFalse(malformed.LocalHistory.IsValid(malformed.ContentRevision));
        Assert.AreEqual(Sr6PlayOutcome.IdempotencyConflict, Sr6PlayIntegrity.Lookup(malformed, newCommand).Outcome);
        Assert.AreEqual(Sr6PlayOutcome.IdempotencyConflict, Sr6PlayIntegrity.Lookup(continued, oldCommand).Outcome);
        var legacy = continued with { LocalHistory = null };
        Assert.AreEqual(Sr6PlayOutcome.IdempotencyConflict, Sr6PlayIntegrity.Lookup(legacy, oldCommand).Outcome);
        Assert.AreEqual(Sr6PlayOutcome.IdempotencyConflict, Sr6PlayIntegrity.Lookup(legacy, newCommand).Outcome);
        var changed = continued with { LocalHistory = new(Guid.NewGuid().ToString("N"), 0, null) };
        Assert.AreEqual(Sr6PlayOutcome.IdempotencyConflict, Sr6PlayIntegrity.Lookup(changed, newCommand).Outcome);
    }

    [TestMethod]
    public void Ledger_validates_all_receipts_not_just_the_tail()
    {
        var saved = Append(_initial, Start(_initial));
        saved = Append(saved, Command(saved, Sr6PlayAction.RecordEdge, new(0, 0, 0, 7)));
        var entries = saved.Document.AuxiliaryState.Sr6PlayReceipts!;
        Assert.IsFalse(Valid(WithEntries(saved, [entries[0] with { ReceiptDigest = Sr6PlayIntegrity.Digest("forged") }, entries[1]])));
        Assert.IsFalse(Valid(WithEntries(saved, [null!, entries[1]])));
        var illegal = entries[0].Command with { After = new(1, 0, 0, 2) };
        Assert.IsFalse(Valid(WithEntries(saved, [Receipt(illegal), entries[1]])), "Rehashing cannot legalize session healing/damage.");
        var brokenChain = Rebind(entries[1].Command, q => q with { Before = new(0, 0, 0, 1) });
        Assert.IsFalse(Valid(WithEntries(saved, [entries[0], Receipt(brokenChain)])));
        Assert.IsFalse(Valid(WithEntries(saved, [entries[1], entries[0]])));
    }

    [TestMethod]
    public void Ledger_rejects_identity_collisions_revision_rewrites_and_missing_origin()
    {
        var saved = Append(_initial, Start(_initial));
        var first = saved.Document.AuxiliaryState.Sr6PlayReceipts![0];
        var next = Command(saved, Sr6PlayAction.RecordEdge, new(0, 0, 0, 7));
        var otherId = new CharacterWorkspaceId(Guid.NewGuid().ToString("N"));
        foreach (var bad in new[]
        {
            next with { OperationId = first.Command.OperationId },
            next with { OperationId = _initial.Document.AuxiliaryState.Sr6CreationFinalizationArchive!.Receipt.Command.OperationId },
            next with { OperationId = _initial.Document.AuxiliaryState.Sr6CreationFinalizationArchive!.OriginalState.Sr6CreationFoundationDecisions![0].Command.OperationId },
            Rebind(next, q => q with { OwnerId = "another-owner" }),
            Rebind(next, q => q with { WorkspaceId = otherId }),
            Rebind(next, q => q with { WorkspaceRevision = q.WorkspaceRevision - 1, SavedRevision = q.SavedRevision - 1 }),
            Rebind(next, q => q with { SavedRevision = q.SavedRevision - 1 })
        }) Assert.IsFalse(Valid(Append(saved, bad)));

        var receipt = Receipt(next);
        var wrongRevision = receipt with { CommittedRevision = receipt.CommittedRevision + 1 };
        wrongRevision = wrongRevision with { ReceiptDigest = Sr6PlayIntegrity.ReceiptDigest(wrongRevision) };
        Assert.IsFalse(Valid(WithEntries(saved with { ContentRevision = wrongRevision.CommittedRevision }, [first, wrongRevision])));
        Assert.IsFalse(Valid(saved with { ContentRevision = first.CommittedRevision - 1 }));
        Assert.AreEqual(Sr6PlayOutcome.Corrupt,
            Sr6PlayIntegrity.Lookup(saved with { SavedRevision = first.CommittedRevision - 1 }, first.Command).Outcome);
        Assert.IsFalse(Valid(WithState(saved, saved.Document.AuxiliaryState with { Sr6CreationFinalizationArchive = null })));
        Assert.IsFalse(Sr6PlayIntegrity.IsValidLedger(otherId, saved.ContentRevision, saved.Document.AuxiliaryState));
    }

    [TestMethod]
    public void Career_and_play_share_owner_operation_ids_and_revision_space()
    {
        var career = CareerReceipt(_initial);
        var saved = WithState(_initial with { ContentRevision = career.CommittedRevision, SavedRevision = career.CommittedRevision },
            _initial.Document.AuxiliaryState with { Sr6CareerAttributeReceipts = [career] });
        saved = WithExpense(saved, career);
        var start = Start(saved);
        Assert.IsTrue(Valid(Append(saved, start)));
        Assert.IsFalse(Valid(Append(saved, start with { OperationId = career.Command.OperationId })));
        Assert.IsFalse(Valid(Append(saved, Rebind(start, q => q with { OwnerId = "different-owner" }))));
        var overlapping = Rebind(start, q => q with { WorkspaceRevision = _initial.ContentRevision, SavedRevision = _initial.SavedRevision });
        Assert.IsFalse(Valid(Append(saved, overlapping)));
        var damaged = WithState(saved, saved.Document.AuxiliaryState with
        {
            Sr6CareerAttributeReceipts = [career with { KarmaAfter = career.KarmaAfter + 1 }]
        });
        Assert.IsFalse(Valid(Append(damaged, start)));
        Assert.AreEqual(Sr6PlayOutcome.IdempotencyConflict,
            Sr6PlayIntegrity.Lookup(saved, start with { OperationId = career.Command.OperationId }).Outcome);
    }

    [TestMethod]
    public void Retention_limit_accepts_4096_and_rejects_4097_receipts_and_empty_arrays()
    {
        var entries = new List<Sr6PlayReceipt>();
        var saved = _initial;
        var before = new Sr6PlayState(0, 0, 0, null);
        for (int i = 0; i < 4097; i++)
        {
            var command = Rebind(Start(saved), q => q with { Before = before });
            var receipt = Receipt(command);
            entries.Add(receipt);
            before = command.After;
            saved = saved with { ContentRevision = receipt.CommittedRevision, SavedRevision = receipt.CommittedRevision };
            if (i == 4095) Assert.IsTrue(Valid(WithEntries(saved, entries.ToArray())));
        }
        Assert.IsFalse(Valid(WithEntries(saved, entries.ToArray())));
        Assert.IsFalse(Valid(WithEntries(_initial, [])));
    }

    [TestMethod]
    public void Oversized_collections_are_rejected_without_reading_or_enumerating_them()
    {
        var command = Start(_initial);
        Assert.IsFalse(Sr6PlayIntegrity.IsConfirmed(command with
            { Review = command.Review with { SourceAnchorIds = new OversizedList<string>() } }));
        Assert.IsFalse(Valid(WithEntries(_initial, new OversizedList<Sr6PlayReceipt>())));
        Assert.IsFalse(Valid(WithState(_initial, _initial.Document.AuxiliaryState with
            { Sr6CareerAttributeReceipts = new OversizedList<Sr6CareerAttributeReceipt>() })));
    }

    [TestMethod]
    public void Finalized_initial_state_is_protected_before_first_play_receipt()
    {
        Assert.IsTrue(Valid(_initial));
        Assert.IsTrue(Sr6PlayIntegrity.MatchesCurrentState(_initial.Document.Content, _initial.Document.AuxiliaryState));
        Assert.IsTrue(CurrentMatches(_initial, root => root.SetElementValue("physicalcmfilled", "0")));
        Assert.IsFalse(CurrentMatches(_initial, root => root.SetElementValue("physicalcmfilled", "1")));
        Assert.IsFalse(CurrentMatches(_initial, root => root.SetElementValue("sr6availableedge", "0")));
        Assert.IsTrue(CurrentMatches(_initial, root => root.SetElementValue("edgeused", "999")), "SR5 edgeused is never read as SR6 Edge.");
    }

    [TestMethod]
    public void Current_xml_uses_last_receipt_and_never_uses_xml_maxima_to_heal()
    {
        var saved = Append(_initial, Start(_initial));
        saved = Append(saved, Command(saved, Sr6PlayAction.RecordCondition, new(10, 3, 0, 2)));
        Assert.IsTrue(CurrentMatches(saved, root => root.SetElementValue("physicalcm", "1")));
        Assert.IsFalse(CurrentMatches(saved, root => root.SetElementValue("physicalcmfilled", "1")));
        Assert.IsFalse(Sr6PlayIntegrity.MatchesCurrentState(_initial.Document.Content, saved.Document.AuxiliaryState));
        var corrupt = EditXml(saved, root => root.SetElementValue("stuncmfilled", "0"));
        Assert.AreEqual(Sr6PlayOutcome.Corrupt, Sr6PlayIntegrity.Lookup(corrupt, saved.Document.AuxiliaryState.Sr6PlayReceipts![0].Command).Outcome);
    }

    [TestMethod]
    [DataRow("<physicalcmfilled>0</physicalcmfilled><PhysicalCmFilled>0</PhysicalCmFilled>")]
    [DataRow("<p:physicalcmfilled xmlns:p='urn:alias'>0</p:physicalcmfilled>")]
    [DataRow("<wrapper><physicalcmfilled>0</physicalcmfilled></wrapper>")]
    [DataRow("<physicalcmfilled value='0'>0</physicalcmfilled>")]
    [DataRow("<physicalcmfilled><value>0</value></physicalcmfilled>")]
    [DataRow("<physicalcmfilled><![CDATA[0]]></physicalcmfilled>")]
    [DataRow("<physicalcmfilled>0<!--hidden--></physicalcmfilled>")]
    [DataRow("<physicalcmfilled> 0 </physicalcmfilled>")]
    [DataRow("<physicalcmfilled>+0</physicalcmfilled>")]
    [DataRow("<physicalcmfilled>00</physicalcmfilled>")]
    [DataRow("<physicalcmfilled>2147483648</physicalcmfilled>")]
    [DataRow("<physicalcmfilled>-1</physicalcmfilled>")]
    [DataRow("<stuncmfilled/>")]
    [DataRow("<wrapper physicalcmoverflow='0'/>")]
    [DataRow("<sr6availableedge>8</sr6availableedge>")]
    [DataRow("<Created>true</Created>")]
    [DataRow("<gameedition>SR6</gameedition>")]
    public void Protected_xml_fields_require_unique_exact_scalar_elements(string body)
    {
        string xml = "<character><gameedition>SR6</gameedition><created>true</created>" + body + "</character>";
        Assert.IsFalse(Sr6PlayIntegrity.MatchesCurrentState(xml, _initial.Document.AuxiliaryState));
    }

    [TestMethod]
    public void Hostile_xml_and_nested_archives_fail_without_recursive_archive_validation()
    {
        var state = _initial.Document.AuxiliaryState;
        Assert.IsFalse(Sr6PlayIntegrity.MatchesCurrentState("<!DOCTYPE character [<!ENTITY x '0'>]><character>&x;</character>", state));
        Assert.IsFalse(Sr6PlayIntegrity.MatchesCurrentState("<character>", state));
        Assert.IsFalse(CurrentMatches(_initial, root => root.SetElementValue("gameedition", "SR5")));
        Assert.IsFalse(CurrentMatches(_initial, root => root.SetElementValue("created", "false")));
        Assert.IsFalse(Sr6PlayIntegrity.MatchesCurrentState(new string('x', 16 * 1024 * 1024 + 1), state));
        string deep = "<character><gameedition>SR6</gameedition><created>true</created>"
            + string.Concat(Enumerable.Repeat("<nested>", 130)) + string.Concat(Enumerable.Repeat("</nested>", 130)) + "</character>";
        Assert.IsFalse(Sr6PlayIntegrity.MatchesCurrentState(deep, state));
        var archive = state.Sr6CreationFinalizationArchive!;
        var nested = state with { Sr6CreationFinalizationArchive = archive with
            { OriginalState = archive.OriginalState with { Sr6CreationFinalizationArchive = archive } } };
        Assert.IsFalse(Sr6PlayIntegrity.MatchesCurrentState(_initial.Document.Content, nested));
        Assert.IsFalse(Sr6PlayIntegrity.MatchesCurrentState(_initial.Document.Content,
            state with { Sr6CreationFinalizationArchive = archive with { Receipt = null! } }));

        var changedDocument = EditXml(_initial, root => root.SetElementValue("name", "changed after review")).Document.Content;
        string changedDigest = Sr6CreationFinalizationIntegrity.DocumentDigest(changedDocument);
        var changedReceipt = archive.Receipt with { DocumentDigest = changedDigest };
        changedReceipt = changedReceipt with { ReceiptDigest = Sr6CreationFinalizationIntegrity.ReceiptDigest(changedReceipt) };
        var changedArchive = archive with
        {
            Review = archive.Review with { Document = new(changedDocument), DocumentDigest = changedDigest },
            Receipt = changedReceipt
        };
        Assert.IsFalse(Valid(WithState(_initial, state with { Sr6CreationFinalizationArchive = changedArchive })),
            "A rehashed receipt cannot replace the document bound by the creation review.");
    }

    private static bool Valid(WorkspaceStoredDocument saved)
        => Sr6PlayIntegrity.IsValidLedger(saved.Id, saved.ContentRevision, saved.Document.AuxiliaryState);

    private static Sr6PlayCommand Start(WorkspaceStoredDocument saved)
    {
        var before = saved.Document.AuxiliaryState.Sr6PlayReceipts?.Last().Command.After ?? new(0, 0, 0, null);
        return Command(saved, Sr6PlayAction.StartSession, before with { AvailableEdge = 2 });
    }

    private static Sr6PlayCommand Command(WorkspaceStoredDocument saved, Sr6PlayAction action, Sr6PlayState after)
    {
        var review = new Sr6PlayReview(Sr6PlaySchemas.ReviewV1, "owner-a", saved.Id,
            saved.LocalHistory!.IncarnationId, saved.ContentRevision, saved.SavedRevision,
            Sr6PlayIntegrity.Digest(saved.Document.Content), Sr6PlayIntegrity.Digest("sr6-runtime"),
            saved.Document.AuxiliaryState.Sr6PlayReceipts?.Last().Command.After ?? new(0, 0, 0, null),
            10, 9, 4, 2, 7, ["sr6_core_de_2024:p45"], "");
        review = review with { BindingDigest = Sr6PlayIntegrity.BindingDigest(review) };
        return new(review, action, after, Guid.NewGuid(), true);
    }

    private static Sr6PlayCommand Rebind(Sr6PlayCommand command, Func<Sr6PlayReview, Sr6PlayReview> edit)
    {
        var review = edit(command.Review);
        return command with { Review = review with { BindingDigest = Sr6PlayIntegrity.BindingDigest(review) } };
    }

    private static Sr6PlayReceipt Receipt(Sr6PlayCommand command)
    {
        var receipt = new Sr6PlayReceipt(command, command.Review.WorkspaceRevision + 1, "");
        return receipt with { ReceiptDigest = Sr6PlayIntegrity.ReceiptDigest(receipt) };
    }

    private static WorkspaceStoredDocument Append(WorkspaceStoredDocument saved, Sr6PlayCommand command)
    {
        var receipt = Receipt(command);
        saved = WithEntries(saved with { ContentRevision = receipt.CommittedRevision, SavedRevision = receipt.CommittedRevision },
            [.. (saved.Document.AuxiliaryState.Sr6PlayReceipts ?? []), receipt]);
        return EditXml(saved, root =>
        {
            root.SetElementValue("physicalcmfilled", command.After.Physical.ToString(CultureInfo.InvariantCulture));
            root.SetElementValue("stuncmfilled", command.After.Stun.ToString(CultureInfo.InvariantCulture));
            root.SetElementValue("physicalcmoverflow", command.After.Overflow.ToString(CultureInfo.InvariantCulture));
            root.SetElementValue("sr6availableedge", command.After.AvailableEdge?.ToString(CultureInfo.InvariantCulture));
        });
    }

    private static WorkspaceStoredDocument WithEntries(WorkspaceStoredDocument saved, IReadOnlyList<Sr6PlayReceipt> entries)
        => WithState(saved, saved.Document.AuxiliaryState with { Sr6PlayReceipts = entries });

    private static WorkspaceStoredDocument WithState(WorkspaceStoredDocument saved, WorkspaceDocumentAuxiliaryState state)
        => saved with { Document = saved.Document with { State = saved.Document.State with { AuxiliaryState = state } } };

    private static WorkspaceStoredDocument EditXml(WorkspaceStoredDocument saved, Action<XElement> edit)
    {
        var root = XDocument.Parse(saved.Document.Content).Root!;
        edit(root);
        return saved with { Document = saved.Document with { State = saved.Document.State with { Payload = root.ToString(SaveOptions.DisableFormatting) } } };
    }

    private static bool CurrentMatches(WorkspaceStoredDocument saved, Action<XElement> edit)
        => Sr6PlayIntegrity.MatchesCurrentState(EditXml(saved, edit).Document.Content, saved.Document.AuxiliaryState);

    private static WorkspaceStoredDocument WithExpense(WorkspaceStoredDocument saved, Sr6CareerAttributeReceipt purchase)
        => EditXml(saved, root =>
        {
            if (root.Element("expenses") is null) root.Add(new XElement("expenses"));
            root.Element("expenses")!.Add(Sr6CareerAttributeIntegrity.Expense(purchase.Command));
        });

    [TestMethod]
    public void Historical_play_requires_native_envelope_and_the_original_career_expense()
    {
        var career = CareerReceipt(_initial);
        var advanced = WithState(_initial with { ContentRevision = career.CommittedRevision, SavedRevision = career.CommittedRevision },
            _initial.Document.AuxiliaryState with { Sr6CareerAttributeReceipts = [career] });
        var start = Start(advanced);
        var missing = Append(advanced, start);
        var saved = WithExpense(missing, career);
        Assert.AreEqual(Sr6PlayOutcome.Replayed, Sr6PlayIntegrity.Lookup(saved, start).Outcome);
        var document = saved.Document;
        foreach (var invalid in new[]
        {
            missing,
            WithExpense(saved, career),
            EditXml(saved, root => root.Element("expenses")!.Elements().Last().SetElementValue("amount", "-1")),
            EditXml(saved, root => root.Add(new XElement("expenses"))),
            saved with { Document = document with { Format = WorkspaceDocumentFormat.Json } },
            saved with { Document = document with { State = document.State with { SchemaVersion = 2 } } },
            saved with { Document = document with { State = document.State with { PayloadKind = "sr5/chum5-xml" } } },
            saved with { Document = document with { State = document.State with { RulesetId = RulesetDefaults.Sr5 } } }
        })
        {
            var result = Sr6PlayIntegrity.Lookup(invalid, start);
            Assert.AreEqual(Sr6PlayOutcome.Corrupt, result.Outcome);
            Assert.IsNull(result.Receipt);
        }
    }

    private static Sr6CareerAttributeReceipt CareerReceipt(WorkspaceStoredDocument saved)
    {
        var quote = new Sr6CareerAttributeQuote(Sr6CareerAttributeSchemas.QuoteV1, "owner-a", saved.Id, saved.ContentRevision,
            Sr6PlayIntegrity.Digest("source"), Sr6PlayIntegrity.Digest("rules"), "Body", 4, 5, 0, 6, 100, 25,
            null, ["sr6_core_de_2024:p65"], "");
        quote = quote with { BindingDigest = Sr6CareerAttributeIntegrity.BindingDigest(quote) };
        var command = new Sr6CareerAttributeCommand(quote, Guid.NewGuid(), new DateTime(2080, 1, 2), true);
        var receipt = new Sr6CareerAttributeReceipt(command, saved.ContentRevision + 1, 75, command.OperationId, -25, "");
        return receipt with { ReceiptDigest = Sr6CareerAttributeIntegrity.ReceiptDigest(receipt) };
    }

    private sealed class RejectSr5 : ICharacterSourceDataResolver
    {
        public ICharacterSourceDataContext? TryCreateContext(string xml) => throw new AssertFailedException("SR5 resolver used for SR6");
    }

    private sealed class OversizedList<T> : IReadOnlyList<T>
    {
        public int Count => int.MaxValue;
        public T this[int index] => throw new AssertFailedException("Oversized history was accessed.");
        public IEnumerator<T> GetEnumerator() => throw new AssertFailedException("Oversized history was enumerated.");
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class FinalizedRunner : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "sr6-play-integrity-" + Guid.NewGuid().ToString("N"));
        public WorkspaceStoredDocument Saved { get; }

        public FinalizedRunner()
        {
            try
            {
                var store = new FileWorkspaceStore(_directory);
                var owner = new LocalOwnerContextAccessor();
                var queries = new XmlCharacterFileQueries(new CharacterFileService());
                var codec = new Sr6WorkspaceCodec(queries, new XmlCharacterSectionQueries(new CharacterSectionService()),
                    new XmlCharacterMetadataCommands(new CharacterFileService()));
                var bootstrap = new CharacterCreationBootstrapService(store, new RulesetWorkspaceCodecResolver([codec]), queries,
                    new RejectSr5(), rulesetBootstrapProviders: [new Sr6CharacterCreationBootstrapProvider()]);
                Sr6CharacterCreationBootstrapProfiles.TryResolveCanonicalSettingsProfileId("Priority", out var profile);
                var created = new OwnerBoundCharacterCreationBootstrapService(bootstrap, owner).Create(owner.Capture(),
                    new(CharacterCreationBootstrapSchemas.RequestV1, CharacterCreationBootstrapStages.AwaitingFoundationSelection,
                        RulesetDefaults.Sr6, "Play integrity", "Test", "Priority", profile));
                Assert.IsNotNull(created.Value, string.Join(",", created.Blockers));
                var id = created.Value.WorkspaceId;
                var creation = new Sr6CreationFoundationService(store, owner);
                var binding = creation.Load(owner.Capture(), id).Value!.Binding;
                var selection = new Sr6CreationFoundationSelection("human", "mundane",
                    [new(CharacterCreationPriorityCategoryIds.Heritage, "D"), new(CharacterCreationPriorityCategoryIds.Talent, "E"),
                     new(CharacterCreationPriorityCategoryIds.Attributes, "A"), new(CharacterCreationPriorityCategoryIds.Skills, "B"),
                     new(CharacterCreationPriorityCategoryIds.Resources, "C")])
                {
                    Attributes = new(Sr6CreationAttributeIds.Ordered.Select(attributeId => new Sr6CreationAttributeSpend(attributeId, attributeId == "Body" ? 3 : 0, 0)).ToArray()),
                    Skills = new([new("Athletics", 1, [])]), Karma = new([], [], 0),
                    Knowledge = new("German", [new(Guid.NewGuid(), "Seattle")], []), Contacts = new([]), Gear = new([]), Lifestyle = new("street", 1)
                };
                var preview = creation.Preview(owner.Capture(), binding, selection);
                Assert.IsNotNull(preview.Value, string.Join(",", preview.Blockers));
                var confirmed = creation.Confirm(owner.Capture(), new(binding, selection, preview.Value.PreviewDigest, Guid.NewGuid(), true));
                Assert.IsNotNull(confirmed.Value, string.Join(",", confirmed.Blockers));
                binding = creation.Load(owner.Capture(), id).Value!.Binding;
                var review = creation.ReviewFinalization(owner.Capture(), binding);
                Assert.IsNotNull(review.Value, string.Join(",", review.Blockers));
                var finalized = creation.ConfirmFinalization(owner.Capture(), new(binding, review.Value.ReviewDigest, Guid.NewGuid(), true, true));
                Assert.IsNotNull(finalized.Value, string.Join(",", finalized.Blockers));
                Saved = store.Get(id).Value!;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
        }
    }
}
