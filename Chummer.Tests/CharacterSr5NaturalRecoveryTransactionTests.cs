using System.Diagnostics;
using System.Reflection;
using System.Xml.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Application.Workspaces.TypedWizard;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rules = Chummer.Contracts.Characters.CharacterSr5DowntimeHealingRules;
using Tx = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterSr5NaturalRecoveryTransactionTests
{
    private const string Incarnation = "11111111111111111111111111111111";
    private static readonly OwnerScope Owner = new("natural-recovery-owner");
    private static readonly CharacterWorkspaceId WorkspaceId = new("natural-recovery-runner");
    private static readonly DateTimeOffset Start = new(2078, 3, 21, 0, 0, 0, TimeSpan.Zero);

    [TestMethod]
    [DataRow("add", false)]
    [DataRow("edit", false)]
    [DataRow("delete", false)]
    [DataRow("edit", true)]
    public void Calendar_edit_is_refused_before_mutation_and_recovery_can_cancel_after_reopen(string kind, bool started)
    {
        using var fixture = ReadyRecovery();
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
        var owners = new RecoveryOwners();
        Assert.IsTrue(owners.TryAcquire(owners.Capture(), out var lease));
        using (lease)
        {
            var time = new DateTimeOffset(2081, 3, 20, 0, 0, 0, TimeSpan.Zero);
            var request = new Sr5RecoveryRequest(fixture.WorkspaceId, Guid.NewGuid(), Guid.NewGuid(),
                Sr5RecoveryAction.Reserve, CharacterSr5HealingTrack.Stun, time, time);
            Sr5RecoveryResult Execute(FileWorkspaceStore target, Sr5RecoveryRequest next)
            {
                var command = target.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver,
                    (saved, resolver, runtime, binding, current) =>
                        Tx.Review(owners.Current, saved, next, resolver, runtime, binding, current).Command with { ExplicitlyConfirmed = true });
                return target.ExecuteNaturalRecovery(owners, lease!, command, fixture.Resolver, CancellationToken.None);
            }
            Assert.AreEqual(Sr5RecoveryOutcome.Applied, Execute(store, request).Outcome);
            if (started)
                Assert.AreEqual(Sr5RecoveryOutcome.Applied,
                    Execute(store, request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Start }).Outcome);
            var saved = store.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver, (value, _, _, _) => value);
            var calendar = CareerCalendarEditorProjector.ProjectCalendarState(saved.Document.Content);
            var week = calendar.Weeks.Single();
            WorkspaceWizardAction action = kind switch
            {
                "add" => new WorkspaceCalendarAdd(calendar.Revision, calendar.SourceAuthorityDigest, new(Guid.NewGuid()), 0, 0),
                "delete" => new WorkspaceCalendarDelete(calendar.Revision, calendar.SourceAuthorityDigest,
                    week, week.LogicalRevision, week.SourceRevision, true),
                _ => new WorkspaceCalendarEdit(calendar.Revision, calendar.SourceAuthorityDigest,
                    week, week.LogicalRevision, week.SourceRevision, "New notes", week.NotesColor)
            };
            var edit = new WorkspaceWizardRequest(saved.Id, saved.ContentRevision, Guid.NewGuid(), action);
            string before = JsonSerializer.Serialize(saved);
            var refused = Assert.ThrowsExactly<InvalidOperationException>(() =>
                WorkspaceWizardTransaction.Build(saved, edit, owners.Current.NormalizedValue, fixture.Resolver, out _));
            StringAssert.Contains(refused.Message, "Finish or cancel natural recovery");
            Assert.AreEqual(before, JsonSerializer.Serialize(saved));

            var reopened = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
            var cancelled = Execute(reopened, request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Cancel });
            Assert.AreEqual(Sr5RecoveryOutcome.Applied, cancelled.Outcome);
            Assert.AreEqual(Sr5RecoveryPhase.Cancelled, cancelled.Operation!.Activity.Phase);
            var after = reopened.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver, (value, _, _, _) => value);
            Assert.AreEqual(saved.Document.Content, after.Document.Content);
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                WorkspaceWizardTransaction.Build(after, edit, owners.Current.NormalizedValue, fixture.Resolver, out _));
            var changed = WorkspaceWizardTransaction.Build(after, edit with { ExpectedContentRevision = after.ContentRevision },
                owners.Current.NormalizedValue, fixture.Resolver, out var receipt);
            Assert.AreNotEqual(after.Document.Content, changed.Content);
            Assert.AreEqual(after.ContentRevision + 1, receipt.CommittedRevision);
            Assert.AreEqual(Sr5RecoveryOutcome.Recovered, Tx.Lookup(owners.Current, after,
                cancelled.Operation.Command.Request.OperationId, cancelled.Operation.CommandDigest).Outcome);
        }
    }

    [TestMethod]
    public void Unresolved_roll_blocks_wizard_edits_without_retiring_or_replaying_the_roll()
    {
        var (saved, pending) = PendingRoll();
        string before = JsonSerializer.Serialize(saved);
        var edit = new WorkspaceWizardRequest(saved.Id, saved.ContentRevision, Guid.NewGuid(), new WorkspaceAliasEdit("Changed"));
        var refused = Assert.ThrowsExactly<InvalidOperationException>(() =>
            WorkspaceWizardTransaction.Build(saved, edit, Owner.NormalizedValue, null!, out _));
        StringAssert.Contains(refused.Message, "unresolved recovery roll");
        Assert.AreEqual(Sr5RecoveryOutcome.Unknown, Tx.Lookup(Owner, saved,
            pending.Command.Request.OperationId, pending.CommandDigest).Outcome);
        Assert.AreEqual(before, JsonSerializer.Serialize(saved));
    }

    [TestMethod]
    public void Existing_calendar_receipt_still_replays_and_validates_with_an_active_recovery()
    {
        var (saved, _) = Reserve();
        var calendar = CareerCalendarEditorProjector.ProjectCalendarState(saved.Document.Content);
        var action = new WorkspaceCalendarAdd(calendar.Revision, calendar.SourceAuthorityDigest,
            new(Guid.NewGuid()), 2078, 12);
        var request = new WorkspaceWizardRequest(saved.Id, saved.ContentRevision, Guid.NewGuid(), action);
        // Recreate a pre-gate committed receipt through the original calendar
        // adapter; new Build calls must refuse this same mutation.
        string xml = CareerCalendarMutation.Add(saved.Document.Content, new(saved.Id, saved.ContentRevision,
            action.CalendarRevision, action.SourceAuthorityDigest, action.NewIdentity, action.FirstYear, action.FirstWeek));
        var receipt = new WorkspaceWizardReceipt(saved.Id, Owner.NormalizedValue, request.OperationId,
            WorkspaceWizardTransaction.RequestDigest(request), saved.ContentRevision, saved.ContentRevision + 1,
            WorkspaceWizardTransaction.Hash(xml), null, "");
        receipt = receipt with { ReceiptDigest = WorkspaceWizardTransaction.Hash(receipt) };
        var after = saved with { ContentRevision = receipt.CommittedRevision, SavedRevision = receipt.CommittedRevision,
            Document = saved.Document with { State = saved.Document.State with { Payload = xml,
                AuxiliaryState = saved.Document.AuxiliaryState with { WorkspaceWizardReceipts = [receipt] } } } };
        Assert.IsTrue(WorkspaceWizardTransaction.IsCalendarSuccessor(saved, after, Owner.NormalizedValue, null!, receipt));
        Assert.AreEqual(WorkspaceWizardOutcome.Replayed, WorkspaceWizardTransaction.Lookup(after, Owner.NormalizedValue, request).Outcome);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            WorkspaceWizardTransaction.Build(saved, request, Owner.NormalizedValue, null!, out _));
        Assert.IsFalse(WorkspaceWizardTransaction.IsCalendarSuccessor(saved, after, "different-owner", null!, receipt));
    }

    [TestMethod]
    public void Last_admitted_reservation_can_complete_at_operation_256_or_cancel_and_refuse_another_reservation()
    {
        var (saved, _) = Reserve();
        // Build valid terminal history without repeatedly validating every prefix
        // in fixture setup. The boundary operations use the production transaction.
        while (saved.Document.AuxiliaryState.Sr5NaturalRecovery!.Operations.Count < 252)
        {
            saved = AppendSyntheticCancellation(saved);
            if (saved.Document.AuxiliaryState.Sr5NaturalRecovery!.Operations.Count < 252)
                saved = AppendSyntheticReservation(saved, CapacityReview(saved));
        }
        Assert.IsTrue(Tx.IsValidHistory(saved));
        var reservation = CapacityReview(saved);
        var admitted = ApplyCapacityReview(saved, reservation);
        var cancelled = ApplyCapacityReview(admitted, CapacityContinuation(admitted, Sr5RecoveryAction.Cancel));
        Assert.AreEqual(254, cancelled.Document.AuxiliaryState.Sr5NaturalRecovery!.Operations.Count);
        var refused = CapacityReview(cancelled);
        string before = JsonSerializer.Serialize(cancelled);
        Assert.ThrowsExactly<InvalidDataException>(() => ApplyCapacityReview(cancelled, refused));
        Assert.AreEqual(before, JsonSerializer.Serialize(cancelled));

        var started = ApplyCapacityReview(admitted, CapacityContinuation(admitted, Sr5RecoveryAction.Start));
        var pending = ApplyCapacityReview(started, CapacityContinuation(started, Sr5RecoveryAction.Roll));
        var operation = pending.Document.AuxiliaryState.Sr5NaturalRecovery!.Operations[^1];
        var rolled = Tx.FinishRoll(pending.Document, operation, Enumerable.Repeat(4, operation.Activity.Quote.DicePool).ToArray());
        var complete = ApplyCapacityReview(pending with { Document = rolled.Document },
            CapacityContinuation(pending with { Document = rolled.Document }, Sr5RecoveryAction.Complete));
        var reopened = WorkspaceSnapshotTestReader.ReadSnapshot(JsonSerializer.Serialize(complete));
        Assert.AreEqual(256, reopened.Document.AuxiliaryState.Sr5NaturalRecovery!.Operations.Count);
        Assert.IsTrue(Tx.IsValidHistory(reopened));
        Assert.AreEqual(Sr5RecoveryPhase.Completed, reopened.Document.AuxiliaryState.Sr5NaturalRecovery.Operations[^1].Activity.Phase);
        Assert.AreEqual(Sr5RecoveryOutcome.Recovered, Tx.Lookup(Owner, reopened,
            rolled.Operation.Command.Request.OperationId, rolled.Operation.CommandDigest).Outcome);
    }

    [TestMethod]
    public void Ledger_byte_admission_budgets_maximum_dice_and_both_terminal_shapes()
    {
        var (original, _) = Reserve();
        var empty = original with { Document = original.Document with { State = original.Document.State with
            { AuxiliaryState = original.Document.AuxiliaryState with { Sr5NaturalRecovery = null } } } };
        int low = 0, high = 1000;
        while (low + 1 < high)
        {
            int middle = (low + high) / 2;
            var review = CapacityReview(empty, middle);
            if (Tx.HasLifecycleCapacity(null, review.Command, review.Activity)) low = middle;
            else high = middle;
        }
        Assert.IsTrue(low > 0 && high < 1000);
        var allowed = CapacityReview(empty, low);
        var denied = CapacityReview(empty, high);
        Assert.IsTrue(Rules.IsCoherent(denied.Activity.Quote));
        Assert.IsTrue(JsonSerializer.SerializeToUtf8Bytes(denied.Activity).Length < Tx.MaximumLedgerBytes,
            "The reservation alone fits; its remaining lifecycle does not.");
        Assert.ThrowsExactly<InvalidDataException>(() => ApplyCapacityReview(empty, denied));
        int bound = Tx.LifecycleOperationBytes(allowed.Command, allowed.Activity);
        var saved = ApplyCapacityReview(empty, allowed);
        saved = ApplyCapacityReview(saved, CapacityContinuation(saved, Sr5RecoveryAction.Start));
        saved = ApplyCapacityReview(saved, CapacityContinuation(saved, Sr5RecoveryAction.Roll));
        var fence = saved.Document.AuxiliaryState.Sr5NaturalRecovery!.Operations[^1];
        var result = Tx.FinishRoll(saved.Document, fence, Enumerable.Repeat(4, Rules.MaximumDicePool).ToArray());
        saved = saved with { Document = result.Document };
        foreach (var action in new[] { Sr5RecoveryAction.Complete, Sr5RecoveryAction.Cancel })
        {
            var terminal = ApplyCapacityReview(saved, CapacityContinuation(saved, action));
            var ledger = terminal.Document.AuxiliaryState.Sr5NaturalRecovery!;
            Assert.IsTrue(Tx.IsValidHistory(terminal));
            Assert.IsTrue(ledger.Operations.All(op => JsonSerializer.SerializeToUtf8Bytes(op).Length <= bound));
            Assert.IsTrue(JsonSerializer.SerializeToUtf8Bytes(ledger).Length <= Tx.MaximumLedgerBytes);
        }
    }

    private static Sr5RecoveryReview CapacityReview(WorkspaceStoredDocument saved, int modifiers = 0)
    {
        var request = new Sr5RecoveryRequest(saved.Id, Guid.NewGuid(), Guid.NewGuid(), Sr5RecoveryAction.Reserve,
            CharacterSr5HealingTrack.Physical, Start, Start);
        var changes = Enumerable.Range(0, modifiers).Select(i => new CharacterSr5HealingDicePoolModifier(
            i.ToString("D4") + new string('\u0800', 196), i == 0 ? Rules.MaximumDicePool - 6 : 0, Tx.Hash("capacity-source"))).ToArray();
        Assert.IsTrue(Rules.TryCreateQuote(new(saved.Id, saved.ContentRevision,
            Tx.CalendarRevision(saved.Document.AuxiliaryState.Sr5NaturalRecovery), request.ActivityId, true, "sr5", request.Track,
            5, 3, 4, changes, Start, Tx.Hash("runtime"), Tx.Hash("sources"), Tx.Hash(saved.Document.Content), Tx.Hash("calendar")), out var quote));
        Assert.IsTrue(Rules.TryCreatePlan(quote, request.OperationId, Start, out var plan));
        Assert.IsTrue(Rules.TryReserve(quote, plan, quote.QuoteDigest, plan.PlanDigest, saved.ContentRevision,
            quote.CalendarRevision, Start, true, out var reservation));
        var activity = new Sr5RecoveryActivity(quote, reservation, Sr5RecoveryPhase.Reserved, Tx.OtherAuxiliaryDigest(saved.Document));
        var command = new Sr5RecoveryCommand(request, Owner.NormalizedValue, saved.ContentRevision, saved.Document.AuxiliaryStateDigest,
            Tx.LedgerDigest(saved.Document.AuxiliaryState.Sr5NaturalRecovery), quote.QuoteDigest, Tx.Digest<Sr5RecoveryActivity?>(null), false)
            { LocalIncarnationId = saved.LocalHistory!.IncarnationId, CurrentEnvironmentDigest = Tx.Hash("environment") };
        command = command with { ReviewDigest = Tx.ReviewDigest(command) };
        return new(command, activity, null, null);
    }

    private static Sr5RecoveryReview CapacityContinuation(WorkspaceStoredDocument saved, Sr5RecoveryAction action)
    {
        var prior = saved.Document.AuxiliaryState.Sr5NaturalRecovery!.Operations[^1];
        var activity = prior.Activity;
        var request = prior.Command.Request with { OperationId = Guid.NewGuid(), Action = action,
            GameTimeUtc = action is Sr5RecoveryAction.Roll or Sr5RecoveryAction.Complete || activity.Roll is not null
                ? activity.Started!.EligibleCompletionUtc : Start };
        var command = prior.Command with { Request = request, AuxiliaryDigest = saved.Document.AuxiliaryStateDigest,
            LedgerDigest = Tx.LedgerDigest(saved.Document.AuxiliaryState.Sr5NaturalRecovery), ActivityDigest = Tx.Digest(activity),
            ExplicitlyConfirmed = false, ReviewDigest = "" };
        command = command with { ReviewDigest = Tx.ReviewDigest(command) };
        CharacterSr5HealingCancellationQuote? cancellation = null;
        if (action == Sr5RecoveryAction.Cancel)
        {
            Assert.IsTrue(Rules.TryCreateCancellationQuote(activity.Quote, activity.Started is null ? activity.Reservation : null,
                activity.Started, request.GameTimeUtc, out var value));
            cancellation = value;
        }
        return new(command, activity, activity.Completion, cancellation);
    }

    private static WorkspaceStoredDocument ApplyCapacityReview(WorkspaceStoredDocument saved, Sr5RecoveryReview review)
    {
        var next = Tx.Apply(saved, review, review.Command with { ExplicitlyConfirmed = true });
        return saved with { Document = next.Document, ContentRevision = next.Operation.RecordedRevision, SavedRevision = next.Operation.RecordedRevision };
    }

    private static WorkspaceStoredDocument AppendSyntheticReservation(WorkspaceStoredDocument saved, Sr5RecoveryReview review)
        => AppendCapacityFixture(saved, review.Command, review.Activity, saved.ContentRevision);

    private static WorkspaceStoredDocument AppendSyntheticCancellation(WorkspaceStoredDocument saved)
    {
        var review = CapacityContinuation(saved, Sr5RecoveryAction.Cancel);
        var cancellation = review.Cancellation!;
        Assert.IsTrue(Rules.TryCreateCancellationCommand(cancellation, review.Command.Request.OperationId,
            cancellation.CancellationQuoteDigest, cancellation.SubjectDigest, true, out var command));
        Assert.IsTrue(Rules.TryCreateCancellationReceipt(cancellation, command, saved.ContentRevision + 1,
            review.Activity.Quote.CalendarRevision + 1, review.Activity.Quote.DamageBoxesBefore, out var receipt));
        return AppendCapacityFixture(saved, review.Command, review.Activity with
            { Phase = Sr5RecoveryPhase.Cancelled, Cancellation = cancellation, Cancelled = receipt }, saved.ContentRevision + 1);
    }

    private static WorkspaceStoredDocument AppendCapacityFixture(WorkspaceStoredDocument saved, Sr5RecoveryCommand command,
        Sr5RecoveryActivity activity, long revision)
    {
        command = command with { ExplicitlyConfirmed = true };
        var history = saved.Document.AuxiliaryState.Sr5NaturalRecovery!.Operations;
        var operation = new Sr5RecoveryOperation(command, Tx.Digest(command), activity, revision,
            Tx.Hash(saved.Document.Content), history[^1].Digest, "");
        operation = operation with { Digest = Tx.OperationDigest(operation) };
        return saved with { ContentRevision = revision, SavedRevision = revision, Document = saved.Document with
            { State = saved.Document.State with
                { AuxiliaryState = saved.Document.AuxiliaryState with { Sr5NaturalRecovery = new([.. history, operation]) } } } };
    }

    [TestMethod]
    [DataRow("immutable")]
    [DataRow("wrapped-queries")]
    [DataRow("wrapped-parser")]
    public void First_retained_recovery_review_reuses_only_the_immutable_read_observation(string queryKind)
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true);
        var state = fixture.Finalizer.Load(new(fixture.WorkspaceId)).Value!;
        var cash = state.StartingCashSource is { } source
            ? new CharacterCreationStartingCashChoice(source.AuthorityDigest, source.Dice) : null;
        var review = fixture.Finalizer.Review(new(state.Binding) { StartingCash = cash }).Value!;
        Assert.IsTrue(review.CanConfirm);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied,
            fixture.Finalizer.Confirm(new(state.Binding, review.PreviewDigest, review.Plan!.PlanDigest,
                "natural-recovery-first-review", true) { StartingCash = cash }).Outcome);

        // The ordinary finalizer writes a local runner without a frozen rule
        // environment. Opening that record in a retained-capable store alone
        // would take the legacy path for every query implementation.
        CaptureRecoveryEnvironment(fixture);

        ICharacterFileQueries queries = queryKind switch
        {
            "wrapped-queries" => new RecoveryQueries(fixture.Queries),
            "wrapped-parser" => new XmlCharacterFileQueries(new RecoveryParser()),
            _ => fixture.Queries
        };
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, queries);
        var owners = new RecoveryOwners();
        Assert.IsTrue(owners.TryAcquire(owners.Capture(), out var lease));
        using (lease)
        {
            Assert.AreEqual(queryKind == "immutable", store.CanReuseRecoveryObservation);
            // These adapters cannot admit this retained ruleset. Build the same valid
            // command through the trusted reader so the write path is exercised too.
            var reader = store;
            if (queryKind != "immutable")
            {
                AssertRecoveryAdmissionRefused(store, owners, lease!, fixture);
                reader = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
            }
            owners.Captures = 0;
            // The screen read already has the same narrow immutable-source exemption.
            // Observe its opening fences before its mandatory final observation.
            var observed = reader.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver,
                (saved, _, _, _) => (Saved: saved, Captures: owners.Captures));
            // Entry, recovery read, gear admission and its storage observation.
            Assert.AreEqual(4, observed.Captures);
            Assert.AreEqual(observed.Captures + 2, owners.Captures,
                "The screen must still revalidate the retained environment and its owner after projection.");
            var request = new Sr5RecoveryRequest(fixture.WorkspaceId, Guid.NewGuid(), Guid.NewGuid(),
                Sr5RecoveryAction.Start, CharacterSr5HealingTrack.Physical, Start, Start);
            var command = new Sr5RecoveryCommand(request, owners.Current.NormalizedValue,
                observed.Saved.ContentRevision, observed.Saved.Document.AuxiliaryStateDigest,
                Tx.LedgerDigest(null), Tx.Hash("absent activity quote"), Tx.Digest<Sr5RecoveryActivity?>(null), true)
            {
                LocalIncarnationId = observed.Saved.LocalHistory!.IncarnationId
            };
            command = command with { ReviewDigest = Tx.ReviewDigest(command) };
            Assert.IsTrue(Tx.ValidCommand(command));

            owners.Captures = 0;
            // A valid envelope with an absent activity reaches the first Review and
            // stops there, before publication or any unrelated quote/source reads.
            var result = store.ExecuteNaturalRecovery(owners, lease!, command, fixture.Resolver, CancellationToken.None);
            Assert.AreEqual(Sr5RecoveryOutcome.Unknown, result.Outcome);
            if (queryKind == "immutable")
                Assert.AreEqual(observed.Captures, owners.Captures,
                    "Only the duplicate immutable first-review observation may be omitted.");
            Assert.IsNull(result.Operation);
            // The generic Get deliberately refuses a runner with an active environment.
            var after = reader.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver,
                (saved, _, _, _) => saved);
            Assert.AreEqual(JsonSerializer.Serialize(observed.Saved), JsonSerializer.Serialize(after));
        }
    }

    private static void AssertRecoveryAdmissionRefused(FileWorkspaceStore store, RecoveryOwners owners,
        IOwnerContextLease lease, CharacterCreationFinalizationServiceTests.ReadyContext fixture)
    {
        bool projected = false;
        var refusal = Assert.ThrowsExactly<WorkspaceCurrentRuleEnvironmentUnavailableException>(() =>
            store.ReadNaturalRecovery(owners, lease, fixture.WorkspaceId, fixture.Resolver,
                (_, _, _, _) => projected = true));
        Assert.IsFalse(projected);
        Assert.IsTrue(refusal.Blockers.Contains("current-rule-environment-canonical-consumption-unavailable"));
    }

    private static void CaptureRecoveryEnvironment(CharacterCreationFinalizationServiceTests.ReadyContext fixture)
    {
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
        var bridge = new WorkspaceRoamingRuleEnvironmentBridge(store, owners, fixture.Resolver, fixture.Queries);
        using var exported = bridge.Export(owners.Capture(), fixture.WorkspaceId);
        using var review = bridge.ReviewLocalCapture(owners.Capture(), exported);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome,
            string.Join(",", review.Result.Blockers ?? []));
        var captured = bridge.ConfirmLocalCapture(review);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, captured.Outcome,
            string.Join(",", captured.Blockers ?? []));
    }

    [TestMethod]
    [DataRow("immutable")]
    [DataRow("wrapped-queries")]
    [DataRow("wrapped-parser")]
    public void Native_recovery_store_read_reuses_only_its_private_immutable_sheet(string queryKind)
    {
        using var fixture = ReadyRecovery();
        ICharacterFileQueries queries = queryKind switch
        {
            "wrapped-queries" => new RecoveryQueries(fixture.Queries),
            "wrapped-parser" => new XmlCharacterFileQueries(new RecoveryParser()),
            _ => fixture.Queries
        };
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, queries);
        var owners = new RecoveryOwners();
        Assert.IsTrue(owners.TryAcquire(owners.Capture(), out var lease));
        using (lease)
        {
            Assert.AreEqual(queryKind == "immutable", store.CanReuseRecoveryObservation);
            if (queryKind != "immutable")
            {
                AssertRecoveryAdmissionRefused(store, owners, lease!, fixture);
                return;
            }
            var observed = store.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver,
                (saved, resolver, runtime, binding, current) =>
                {
                    Assert.IsNull(current, "Native history must not be passed as imported Priority evidence.");
                    string before = JsonSerializer.Serialize(saved);
                    var first = Tx.ReadAuthority(saved, resolver, current);
                    var second = Tx.ReadAuthority(saved, resolver, current);
                    Assert.AreSame(first.Condition, second.Condition,
                        "Only the concrete immutable store observation may share the complete sheet.");
                    Assert.AreEqual(first.Condition, second.Condition);
                    Assert.AreEqual(first.Source, second.Source);
                    Assert.AreEqual(JsonSerializer.Serialize(first.Calendar), JsonSerializer.Serialize(second.Calendar));
                    Assert.AreEqual(3, first.Physical);
                    Assert.AreEqual(2, first.Stun);
                    var (tracks, windows) = Tx.ReadTracks(saved, resolver, runtime, current);
                    Assert.AreEqual(2, tracks.Count);
                    Assert.IsTrue(windows.Count > 0);
                    foreach (var track in tracks)
                    {
                        Assert.AreEqual(track.Track == CharacterSr5HealingTrack.Stun ? first.Stun : first.Physical,
                            track.Quote.DamageBoxesBefore);
                        Assert.AreEqual(track.Track == CharacterSr5HealingTrack.Stun
                            ? first.Condition.StunRecoveryPool : first.Condition.PhysicalRecoveryPool, track.Quote.DicePool);
                    }
                    // The same private eligibility now serves the single session
                    // Review. Its native quote must agree with a full public reread.
                    var request = new Sr5RecoveryRequest(saved.Id, Guid.NewGuid(), Guid.NewGuid(),
                        Sr5RecoveryAction.Reserve, CharacterSr5HealingTrack.Stun, windows[0].Start, windows[0].Start);
                    var review = Tx.Review(owners.Current, saved, request, resolver, runtime, binding, current);
                    var uncached = new RecoveryResolver(resolver);
                    var repeated = Tx.Review(owners.Current, saved, request, uncached, runtime, binding, current);
                    Assert.AreEqual(JsonSerializer.Serialize(review), JsonSerializer.Serialize(repeated));
                    Assert.AreSame(first.Condition, Tx.ReadAuthority(saved, resolver, current).Condition);
                    Assert.AreNotSame(first.Condition, Tx.ReadAuthority(saved, uncached, current).Condition,
                        "Wrapping the resolver must not inherit native sheet reuse.");
                    Assert.AreEqual(before, JsonSerializer.Serialize(saved));
                    return (Saved: saved, Resolver: resolver, first.Condition);
                });
            Assert.ThrowsExactly<InvalidDataException>(() => Tx.ReadAuthority(observed.Saved, observed.Resolver),
                "An escaped carrier must retire before the final store observation.");
            var next = store.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver,
                (saved, resolver, _, _) => Tx.ReadAuthority(saved, resolver));
            Assert.AreEqual(observed.Condition, next.Condition);
            Assert.AreNotSame(observed.Condition, next.Condition, "No sheet may cross store observations.");
        }
    }

    [TestMethod]
    [DataRow("mutable-resolver")]
    [DataRow("mutable-book")]
    [DataRow("revision")]
    [DataRow("edition")]
    [DataRow("content")]
    [DataRow("owner")]
    public void Native_recovery_observation_keeps_public_rereads_and_saved_owner_fences(string change)
    {
        using var fixture = ReadyRecovery();
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
        var owners = new RecoveryOwners();
        Assert.IsTrue(owners.TryAcquire(owners.Capture(), out var lease));
        using (lease)
        {
            void Read() => store.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver,
                (saved, resolver, _, _) =>
                {
                    var first = Tx.ReadAuthority(saved, resolver);
                    if (change == "owner") { owners.Generation++; return first; }
                    if (change is "mutable-resolver" or "mutable-book")
                    {
                        // A public adapter around the real immutable source cannot
                        // inherit its private projection capability. Fail on the last
                        // context read observed in a successful full authority read.
                        var mutable = new RecoveryResolver(resolver) { WrapBooks = change == "mutable-book" };
                        var fresh = Tx.ReadAuthority(saved, mutable);
                        Assert.AreEqual(first.Condition, fresh.Condition);
                        Assert.AreEqual(first.Source, fresh.Source);
                        Assert.AreNotSame(first.Condition, fresh.Condition);
                        int observedReads = mutable.WrapBooks ? mutable.BookReads : mutable.Reads;
                        Assert.IsTrue(observedReads > 1);
                        if (mutable.WrapBooks) mutable.FailBookAt = observedReads;
                        else mutable.FailAt = observedReads;
                        mutable.Reads = mutable.BookReads = 0;
                        Assert.ThrowsExactly<InvalidDataException>(() => Tx.ReadAuthority(saved, mutable));
                        Assert.AreEqual(observedReads, mutable.WrapBooks ? mutable.BookReads : mutable.Reads);
                    }
                    else
                    {
                        var changed = change switch
                        {
                            "revision" => saved with { ContentRevision = saved.ContentRevision + 1,
                                SavedRevision = saved.SavedRevision + 1 },
                            "edition" => saved with { Document = saved.Document with
                                { State = saved.Document.State with { RulesetId = "sr6" } } },
                            _ => saved with { Document = saved.Document with
                                { State = saved.Document.State with { Payload = saved.Document.Content.Replace(
                                    "<physicalcmfilled>3</physicalcmfilled>", "<physicalcmfilled>4</physicalcmfilled>",
                                    StringComparison.Ordinal) } } }
                        };
                        if (change == "content") Assert.AreNotEqual(saved.Document.Content, changed.Document.Content);
                        return Tx.ReadAuthority(changed, resolver);
                    }
                    return first;
                });
            if (change == "owner") Assert.ThrowsExactly<IOException>(Read);
            else if (change is "mutable-resolver" or "mutable-book") Read();
            else Assert.ThrowsExactly<InvalidDataException>(Read);
        }
    }

    [TestMethod]
    public void Nested_recovery_read_rechecks_unchanged_length_and_timestamp_before_projection()
    {
        using var fixture = ReadyRecovery();
        string path = Directory.EnumerateFiles(fixture.Directory, fixture.WorkspaceId.Value + ".json",
            SearchOption.AllDirectories).Single();
        string digest = JsonNode.Parse(File.ReadAllBytes(path))!["RetainedRuleSources"]!["CurrentEnvironment"]!["CaptureDigest"]!.GetValue<string>();
        string archive = Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(path)!,
            ".retained-rule-sources", fixture.WorkspaceId.Value), digest[7..] + ".bin", SearchOption.AllDirectories).Single();
        var original = File.ReadAllBytes(archive);
        var timestamp = File.GetLastWriteTimeUtc(archive);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
        Assert.IsTrue(store.CanReuseRecoveryObservation);
        var owners = new RecoveryOwners();
        Assert.IsTrue(owners.TryAcquire(owners.Capture(), out var lease));
        using (lease)
        {
            int opens = 0, projections = 0, thread = Environment.CurrentManagedThreadId;
            using var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity =>
                {
                    if (Environment.CurrentManagedThreadId != thread || activity.OperationName != "record-rule-sources"
                        || ++opens != 2) return;
                    byte[] changed = original.ToArray();
                    changed[^1] ^= 1;
                    File.WriteAllBytes(archive, changed);
                    File.SetLastWriteTimeUtc(archive, timestamp);
                }
            };
            ActivitySource.AddActivityListener(listener);
            WorkspaceStoredDocument Read() => store.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver,
                (saved, _, _, _) => { ++projections; return saved; });
            try
            {
                Assert.ThrowsExactly<IOException>(() => Read());
                Assert.AreEqual(2, opens);
                Assert.AreEqual(0, projections);
            }
            finally
            {
                File.WriteAllBytes(archive, original);
                File.SetLastWriteTimeUtc(archive, timestamp);
            }
            Read();
            Assert.AreEqual(1, projections);
        }
    }

    [TestMethod]
    public void Retained_start_reuses_frozen_evaluations_and_recovers_the_saved_interval_without_replay()
    {
        using var fixture = ReadyRecovery();
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
        Assert.IsTrue(store.CanReuseRecoveryObservation);
        var owners = new RecoveryOwners();
        Assert.IsTrue(owners.TryAcquire(owners.Capture(), out var lease));
        using (lease)
        {
            int evaluations = 0, projections = 0, thread = Environment.CurrentManagedThreadId;
            using var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name is "Chummer.Startup.Shell8910" or "Chummer.Sr5.NaturalRecovery",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity =>
                {
                    if (Environment.CurrentManagedThreadId != thread) return;
                    if (activity.OperationName == "admission-evaluate") ++evaluations;
                    if (activity.OperationName == "native-sheet-projection") ++projections;
                }
            };
            ActivitySource.AddActivityListener(listener);

            WorkspaceStoredDocument Read(FileWorkspaceStore reader) =>
                reader.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver,
                    (saved, _, _, _) => saved);
            Sr5RecoveryCommand Review(Sr5RecoveryRequest request) =>
                store.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver,
                    (saved, resolver, runtime, binding, current) =>
                        Tx.Review(owners.Current, saved, request, resolver, runtime, binding, current).Command
                            with { ExplicitlyConfirmed = true });
            (Sr5RecoveryResult Result, int Evaluations) Execute(Sr5RecoveryCommand command)
            {
                evaluations = projections = 0;
                var result = store.ExecuteNaturalRecovery(owners, lease!, command, fixture.Resolver, CancellationToken.None);
                int expectedProjections = command.Request.Action == Sr5RecoveryAction.Reserve ? 3 : 1;
                Assert.AreEqual(expectedProjections, projections,
                    "The initial quote and each Reserve publication review must have their own private projection.");
                return (result, evaluations);
            }

            // Use the reusable fixture's saved week in 2081, not the legacy 2078 fixture date.
            var startsAt = new DateTimeOffset(2081, 3, 20, 0, 0, 0, TimeSpan.Zero);
            var request = new Sr5RecoveryRequest(fixture.WorkspaceId, Guid.NewGuid(), Guid.NewGuid(),
                Sr5RecoveryAction.Reserve, CharacterSr5HealingTrack.Physical, startsAt, startsAt);
            var reserved = Execute(Review(request));
            Assert.AreEqual(Sr5RecoveryOutcome.Applied, reserved.Result.Outcome);
            Assert.AreEqual(4, reserved.Evaluations,
                "Reserve must share the initial immutable read and keep the independent publication checks.");
            var before = Read(store);

            var command = Review(request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Start });
            var started = Execute(command);
            Assert.AreEqual(Sr5RecoveryOutcome.Applied, started.Result.Outcome);
            Assert.AreEqual(reserved.Evaluations, started.Evaluations,
                "Start must retain the same fresh AFTER admission and live fences as Reserve without duplicate frozen evaluations.");
            Assert.AreEqual(Sr5RecoveryPhase.Started, started.Result.Operation!.Activity.Phase);
            Assert.IsNotNull(started.Result.Operation.Activity.Started);
            Assert.IsNull(started.Result.Operation.Activity.Roll);

            var saved = Read(store);
            Assert.AreEqual(before.Document.Content, saved.Document.Content);
            Assert.AreEqual(before.ContentRevision, saved.ContentRevision);
            Assert.AreEqual(before.SavedRevision, saved.SavedRevision);
            Assert.AreEqual(before.LastUpdatedUtc, saved.LastUpdatedUtc);
            Assert.AreEqual(Tx.OtherAuxiliaryDigest(before.Document), Tx.OtherAuxiliaryDigest(saved.Document));
            Assert.AreEqual(JsonSerializer.Serialize(before.LocalHistory), JsonSerializer.Serialize(saved.LocalHistory));
            var operations = saved.Document.AuxiliaryState.Sr5NaturalRecovery!.Operations;
            Assert.AreEqual(2, operations.Count);
            Assert.AreEqual(reserved.Result.Operation!.Digest, operations[0].Digest);
            Assert.AreEqual(JsonSerializer.Serialize(started.Result.Operation), JsonSerializer.Serialize(operations[1]));

            string path = Directory.EnumerateFiles(fixture.Directory, fixture.WorkspaceId.Value + ".json",
                SearchOption.AllDirectories).Single();
            byte[] original = File.ReadAllBytes(path);
            var reopened = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
            projections = 0;
            var recovered = reopened.ExecuteNaturalRecovery(owners, lease!, command, fixture.Resolver, CancellationToken.None);
            Assert.AreEqual(Sr5RecoveryOutcome.Recovered, recovered.Outcome);
            Assert.AreEqual(0, projections, "Exact receipt lookup must not plan the rest again.");
            Assert.AreEqual(JsonSerializer.Serialize(started.Result.Operation), JsonSerializer.Serialize(recovered.Operation));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            Assert.AreEqual(JsonSerializer.Serialize(saved), JsonSerializer.Serialize(Read(reopened)));
        }
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(3)]
    public void Retained_reserve_refuses_source_drift_in_each_publication_review_without_replay(int publicationProjection)
    {
        using var fixture = ReadyRecovery();
        string path = Directory.EnumerateFiles(fixture.Directory, fixture.WorkspaceId.Value + ".json",
            SearchOption.AllDirectories).Single();
        var probe = new RecoveryPublicationProbe(path);
        int dice = 0;
        var store = FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(fixture.Directory,
            fixture.Queries, probe, () => { ++dice; return 6; });
        Assert.IsTrue(store.CanReuseRecoveryObservation);
        var owners = new RecoveryOwners();
        Assert.IsTrue(owners.TryAcquire(owners.Capture(), out var lease));
        using (lease)
        {
            var before = store.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver,
                (saved, _, _, _) => saved);
            var startsAt = new DateTimeOffset(2081, 3, 20, 0, 0, 0, TimeSpan.Zero);
            var request = new Sr5RecoveryRequest(fixture.WorkspaceId,
                Guid.Parse("fa32eebc-5f06-4bc4-a4fa-773625bcfa10"), Guid.Parse("fa32eebc-5f06-4bc4-a4fa-773625bcfa11"),
                Sr5RecoveryAction.Reserve, CharacterSr5HealingTrack.Physical, startsAt, startsAt);
            var command = store.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver,
                (saved, resolver, runtime, binding, current) =>
                    Tx.Review(owners.Current, saved, request, resolver, runtime, binding, current).Command
                        with { ExplicitlyConfirmed = true });
            Assert.IsTrue(Tx.ValidCommand(command));
            byte[] originalRunner = File.ReadAllBytes(path);
            string capture = JsonNode.Parse(originalRunner)!["RetainedRuleSources"]!["CurrentEnvironment"]!["CaptureDigest"]!.GetValue<string>();
            string archive = Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(path)!,
                ".retained-rule-sources", fixture.WorkspaceId.Value), capture[7..] + ".bin", SearchOption.AllDirectories).Single();
            byte[] originalArchive = File.ReadAllBytes(archive);
            byte[] changedArchive = originalArchive.ToArray();
            changedArchive[^1] ^= 1;
            var timestamp = File.GetLastWriteTimeUtc(archive);
            int projections = 0, flushes = 0, projectionsAtFlush = -1, thread = Environment.CurrentManagedThreadId;
            bool injected = false;
            probe.AfterFlush = () => { ++flushes; projectionsAtFlush = projections; };
            using var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Chummer.Sr5.NaturalRecovery",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity =>
                {
                    if (Environment.CurrentManagedThreadId != thread || activity.OperationName != "native-sheet-projection"
                        || ++projections != publicationProjection) return;
                    Assert.IsFalse(injected);
                    injected = true;
                    // Projection 1 belongs to the opening quote. Each publication
                    // review must project independently, even with frozen inputs.
                    File.WriteAllBytes(archive, changedArchive);
                    File.SetLastWriteTimeUtc(archive, timestamp);
                }
            };
            ActivitySource.AddActivityListener(listener);
            try
            {
                var rejected = store.ExecuteNaturalRecovery(owners, lease!, command, fixture.Resolver, CancellationToken.None);
                Assert.IsTrue(injected, "Each publication review must obtain its own native sheet.");
                Assert.AreEqual(publicationProjection, projections);
                Assert.AreEqual(publicationProjection == 2 ? 0 : 1, flushes);
                Assert.AreEqual(publicationProjection == 2 ? -1 : 2, projectionsAtFlush,
                    "The second publication review must run after the temporary record is flushed.");
                Assert.AreEqual(Sr5RecoveryOutcome.Unknown, rejected.Outcome);
                Assert.IsNull(rejected.Operation);
                Assert.AreEqual(0, dice);
                CollectionAssert.AreEqual(originalRunner, File.ReadAllBytes(path));
                CollectionAssert.AreEqual(changedArchive, File.ReadAllBytes(archive),
                    "Refusal must not repair or replace the changed retained source.");
                Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(archive));

                // Observe the uncertain result through receipt lookup, never by
                // executing the reservation again, even after reopening the store.
                projections = 0;
                var reopened = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
                foreach (var reader in new[] { store, reopened })
                {
                    var receipt = reader.LookupNaturalRecovery(owners, lease!, fixture.WorkspaceId,
                        request.OperationId, Tx.Digest(command));
                    Assert.AreEqual(Sr5RecoveryOutcome.NotFound, receipt.Outcome);
                    Assert.IsNull(receipt.Operation);
                    CollectionAssert.AreEqual(originalRunner, File.ReadAllBytes(path));
                    CollectionAssert.AreEqual(changedArchive, File.ReadAllBytes(archive));
                }
                Assert.AreEqual(0, projections, "Receipt lookup must not replan the refused reservation.");
                Assert.AreEqual(0, dice);
            }
            finally
            {
                File.WriteAllBytes(archive, originalArchive);
                File.SetLastWriteTimeUtc(archive, timestamp);
            }
            var after = store.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver,
                (saved, _, _, _) => saved);
            Assert.AreEqual(JsonSerializer.Serialize(before), JsonSerializer.Serialize(after),
                "A refused Reserve must leave the saved document and all operations unchanged.");
            CollectionAssert.AreEqual(originalRunner, File.ReadAllBytes(path));
        }
    }

    [TestMethod]
    [DataRow("none")]
    [DataRow("owner")]
    [DataRow("revision")]
    [DataRow("rollback")]
    [DataRow("document")]
    [DataRow("slot")]
    [DataRow("archive")]
    [DataRow("roll-owner")]
    [DataRow("roll-revision")]
    [DataRow("roll-rollback")]
    [DataRow("roll-document")]
    [DataRow("roll-slot")]
    [DataRow("roll-archive")]
    [DataRow("draw-owner")]
    [DataRow("draw-archive")]
    public void Retained_complete_reuses_only_preparation_and_preserves_final_fences(string change)
    {
        using var fixture = ReadyRecovery();
        string path = Directory.EnumerateFiles(fixture.Directory, fixture.WorkspaceId.Value + ".json",
            SearchOption.AllDirectories).Single();
        var probe = new RecoveryPublicationProbe(path);
        int dice = 0, evaluations = 0, evaluationsBeforeDraw = -1;
        Action? duringDraw = null;
        var store = FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(fixture.Directory,
            fixture.Queries, probe, () =>
            {
                if (dice == 0)
                {
                    evaluationsBeforeDraw = evaluations;
                    duringDraw?.Invoke();
                }
                ++dice;
                return 6;
            });
        Assert.IsTrue(store.CanReuseRecoveryObservation);
        var owners = new RecoveryOwners();
        Assert.IsTrue(owners.TryAcquire(owners.Capture(), out var lease));
        using (lease)
        {
            int thread = Environment.CurrentManagedThreadId;
            using var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity =>
                {
                    if (Environment.CurrentManagedThreadId == thread && activity.OperationName == "admission-evaluate")
                        ++evaluations;
                }
            };
            ActivitySource.AddActivityListener(listener);
            WorkspaceStoredDocument Read(FileWorkspaceStore reader) =>
                reader.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver,
                    (saved, _, _, _) => saved);
            Sr5RecoveryCommand Review(Sr5RecoveryRequest request) =>
                store.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver,
                    (saved, resolver, runtime, binding, current) =>
                        Tx.Review(owners.Current, saved, request, resolver, runtime, binding, current).Command
                            with { ExplicitlyConfirmed = true });
            (Sr5RecoveryResult Result, int Evaluations, int AtFlush) Execute(Sr5RecoveryCommand command, Action? afterFlush = null)
            {
                evaluations = 0;
                int atFlush = -1;
                probe.AfterFlush = () => { atFlush = evaluations; afterFlush?.Invoke(); };
                var result = store.ExecuteNaturalRecovery(owners, lease!, command, fixture.Resolver, CancellationToken.None);
                Assert.IsTrue(atFlush > 0, "The real retained write must reach its flushed temporary record.");
                return (result, evaluations, atFlush);
            }

            var startsAt = new DateTimeOffset(2081, 3, 20, 0, 0, 0, TimeSpan.Zero);
            var request = new Sr5RecoveryRequest(fixture.WorkspaceId, Guid.NewGuid(), Guid.NewGuid(),
                Sr5RecoveryAction.Reserve, CharacterSr5HealingTrack.Stun, startsAt, startsAt);
            var reserved = Execute(Review(request));
            Assert.AreEqual(Sr5RecoveryOutcome.Applied, reserved.Result.Outcome);
            var started = Execute(Review(request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Start }));
            Assert.AreEqual(Sr5RecoveryOutcome.Applied, started.Result.Outcome);
            var roll = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Roll,
                GameTimeUtc = started.Result.Operation!.Activity.Started!.EligibleCompletionUtc };
            evaluations = 0;
            var rollCommand = Review(roll);
            int reviewEvaluations = evaluations;
            bool atEntropy = change.StartsWith("draw-", StringComparison.Ordinal);
            if (atEntropy || change.StartsWith("roll-", StringComparison.Ordinal))
            {
                AssertRejected(rollCommand, Read(store), change[5..], atDraw: atEntropy);
                Assert.AreEqual(started.Result.Operation!.Activity.Quote.DicePool, dice);
                return;
            }
            var rolled = Execute(rollCommand);
            Assert.AreEqual(Sr5RecoveryOutcome.Applied, rolled.Result.Outcome);
            Assert.IsTrue(reviewEvaluations > 0);
            Assert.AreEqual(reviewEvaluations, evaluationsBeforeDraw,
                "Roll must evaluate the opening document as often as one fresh review before drawing dice.");
            Assert.IsTrue(rolled.Result.Operation!.Activity.Completion!.CanComplete);
            int draws = dice;
            Assert.IsTrue(draws >= 2);
            Assert.AreEqual(rolled.Result.Operation.Activity.Quote.DicePool, draws);
            Assert.AreEqual(3, rolled.Evaluations - rolled.AtFlush,
                "The generic admission and both live evaluations must still run after Roll flushes.");
            if (change == "none")
            {
                byte[] rolledBytes = File.ReadAllBytes(path);
                var secondStore = FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(fixture.Directory,
                    fixture.Queries, new RecoveryPublicationProbe(path), () => { ++dice; return 1; });
                var receipt = secondStore.ExecuteNaturalRecovery(owners, lease!, rollCommand, fixture.Resolver, CancellationToken.None);
                Assert.AreEqual(Sr5RecoveryOutcome.Recovered, receipt.Outcome);
                Assert.AreEqual(JsonSerializer.Serialize(rolled.Result.Operation), JsonSerializer.Serialize(receipt.Operation));
                CollectionAssert.AreEqual(rolledBytes, File.ReadAllBytes(path));
                Assert.AreEqual(draws, dice);
            }
            var before = Read(store);
            var command = Review(roll with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Complete });
            if (change != "none")
            {
                AssertRejected(command, before, change, expectedAtFlush: rolled.AtFlush);
                Assert.AreEqual(draws, dice);
                return;
            }

            var completed = Execute(command);
            Assert.AreEqual(rolled.AtFlush, completed.AtFlush,
                "Roll and Complete must both skip only the duplicate preparation pair.");
            Assert.AreEqual(draws, dice, "Complete must consume the retained roll without drawing again.");
            Assert.AreEqual(Sr5RecoveryOutcome.Applied, completed.Result.Outcome);
            Assert.AreEqual(rolled.Evaluations, completed.Evaluations);
            Assert.AreEqual(3, completed.Evaluations - completed.AtFlush,
                "Generic final admission and both before/after evaluations must remain fresh after the callback.");
            Assert.AreEqual(Sr5RecoveryPhase.Completed, completed.Result.Operation!.Activity.Phase);
            var saved = Read(store);
            Assert.AreEqual(before.ContentRevision + 1, saved.ContentRevision);
            Assert.AreEqual(saved.ContentRevision, saved.SavedRevision);
            Assert.AreEqual("0", XElement.Parse(saved.Document.Content).Element("stuncmfilled")!.Value);
            var operations = saved.Document.AuxiliaryState.Sr5NaturalRecovery!.Operations;
            Assert.AreEqual(4, operations.Count);
            Assert.AreEqual(rolled.Result.Operation.Digest, operations[2].Digest);
            Assert.AreEqual(completed.Result.Operation.Digest, operations[3].Digest);
            byte[] committed = File.ReadAllBytes(path);
            var reopened = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
            var recovered = reopened.ExecuteNaturalRecovery(owners, lease!, command, fixture.Resolver, CancellationToken.None);
            Assert.AreEqual(Sr5RecoveryOutcome.Recovered, recovered.Outcome);
            Assert.AreEqual(JsonSerializer.Serialize(completed.Result.Operation), JsonSerializer.Serialize(recovered.Operation));
            Assert.AreEqual(JsonSerializer.Serialize(saved), JsonSerializer.Serialize(Read(reopened)));
            CollectionAssert.AreEqual(committed, File.ReadAllBytes(path));
            Assert.AreEqual(draws, dice);

            void AssertRejected(Sr5RecoveryCommand original, WorkspaceStoredDocument snapshot,
                string fault, bool atDraw = false, int? expectedAtFlush = null)
            {
                byte[] expectedRunner = File.ReadAllBytes(path);
                string? changedPath = null;
                byte[]? changedBytes = null;
                bool injected = false;
                void Mutate()
                {
                    Assert.IsFalse(injected);
                    injected = true;
                    if (fault == "owner") owners.Generation++;
                    if (fault is "revision" or "rollback" or "document")
                    {
                        var record = JsonNode.Parse(expectedRunner)!.AsObject();
                        if (fault == "document")
                        {
                            var xml = XElement.Parse(snapshot.Document.Content);
                            xml.SetElementValue("stuncmfilled", "1");
                            string changed = xml.ToString(SaveOptions.DisableFormatting);
                            Assert.AreNotEqual(snapshot.Document.Content, changed);
                            record["Envelope"]!["Payload"] = changed;
                        }
                        else
                        {
                            record["ContentRevision"] = snapshot.ContentRevision + (fault == "rollback" ? -1 : 1);
                            record["SavedRevision"] = snapshot.SavedRevision + (fault == "rollback" ? -1 : 1);
                        }
                        File.WriteAllText(path, record.ToJsonString());
                        expectedRunner = File.ReadAllBytes(path);
                    }
                    if (fault == "slot")
                    {
                        changedPath = path + ".slot";
                        File.WriteAllText(changedPath, Guid.NewGuid().ToString("N"));
                    }
                    if (fault == "archive")
                    {
                        string capture = JsonNode.Parse(expectedRunner)!["RetainedRuleSources"]!["CurrentEnvironment"]!["CaptureDigest"]!.GetValue<string>();
                        changedPath = Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(path)!,
                            ".retained-rule-sources", fixture.WorkspaceId.Value), capture[7..] + ".bin", SearchOption.AllDirectories).Single();
                        File.AppendAllText(changedPath, "changed retained source bytes");
                    }
                    if (changedPath is not null) changedBytes = File.ReadAllBytes(changedPath);
                }

                Sr5RecoveryResult rejected;
                if (atDraw)
                {
                    duringDraw = Mutate;
                    rejected = store.ExecuteNaturalRecovery(owners, lease!, original, fixture.Resolver, CancellationToken.None);
                }
                else
                {
                    var write = Execute(original, Mutate);
                    if (expectedAtFlush.HasValue) Assert.AreEqual(expectedAtFlush.Value, write.AtFlush);
                    rejected = write.Result;
                }
                Assert.IsTrue(injected, "The selected fault must run inside the write.");
                Assert.AreEqual(Sr5RecoveryOutcome.Unknown, rejected.Outcome);
                Assert.IsNull(rejected.Operation);
                CollectionAssert.AreEqual(expectedRunner, File.ReadAllBytes(path), "A changed final fence must prevent replacement.");
                if (changedPath is not null) CollectionAssert.AreEqual(changedBytes!, File.ReadAllBytes(changedPath));
            }
        }
    }

    private sealed class RecoveryPublicationProbe(string path) : IFileWorkspaceStoreFaultInjector
    {
        internal Action? AfterFlush;
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            if (stage != FileWorkspaceStoreFaultStage.AfterTempFileFlushed || targetPath != path) return;
            var callback = AfterFlush;
            AfterFlush = null;
            callback?.Invoke();
        }
    }

    private static CharacterCreationFinalizationServiceTests.ReadyContext ReadyRecovery()
    {
        var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true,
            beforeDrafts: xml =>
            {
                // Bind the ordinary native lifestyle semantics before finalization.
                xml.SetElementValue(CharacterCreationLifestyleMechanicsRules.CapabilityElement,
                    CharacterCreationLifestyleMechanicsRules.Capability);
                xml.SetElementValue("physicalcmfilled", "3");
                xml.SetElementValue("stuncmfilled", "2");
                xml.Add(new XElement("calendar", new XElement("week",
                    new XElement("guid", "346890ce-c71a-4b74-a27f-50a749faf396"),
                    new XElement("year", 2081), new XElement("week", 12),
                    new XElement("notes", ""), new XElement("notesColor", CharacterCareerCalendarRules.DefaultNotesColor))));
            });
        var state = fixture.Finalizer.Load(new(fixture.WorkspaceId)).Value!;
        var cash = state.StartingCashSource is { } source
            ? new CharacterCreationStartingCashChoice(source.AuthorityDigest, source.Dice) : null;
        var review = fixture.Finalizer.Review(new(state.Binding) { StartingCash = cash }).Value!;
        Assert.IsTrue(review.CanConfirm);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied,
            fixture.Finalizer.Confirm(new(state.Binding, review.PreviewDigest, review.Plan!.PlanDigest,
                "natural-recovery-native-observation", true) { StartingCash = cash }).Outcome);
        CaptureRecoveryEnvironment(fixture);
        return fixture;
    }

    private sealed class RecoveryResolver(ICharacterSourceDataResolver inner) : ICharacterSourceDataResolver
    {
        internal int Reads;
        internal int FailAt;
        internal bool WrapBooks;
        internal int BookReads;
        internal int FailBookAt;
        public ICharacterSourceDataContext? TryCreateContext(string xml)
        {
            var context = ++Reads == FailAt ? null : inner.TryCreateContext(xml);
            // ReadAuthority's opening context owns both book checks. Sheet
            // contexts retain all of the concrete source's owner interfaces.
            if (!WrapBooks || Reads != 1 || context is null) return context;
            var proxy = DispatchProxy.Create<ICharacterSourceDataContext, RecoveryBookContext>();
            var reader = (RecoveryBookContext)(object)proxy;
            reader.Inner = context;
            reader.DisableBook = () => ++BookReads == FailBookAt;
            return proxy;
        }
    }

    public class RecoveryBookContext : DispatchProxy
    {
        internal ICharacterSourceDataContext Inner = null!;
        internal Func<bool> DisableBook = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            if (method!.Name == nameof(ICharacterSourceDataContext.TryIsBookEnabled)
                && arguments![0] is "SR5" && DisableBook())
            {
                arguments[1] = false;
                return true;
            }
            return method.Invoke(Inner, arguments);
        }
    }

    private sealed class RecoveryQueries(ICharacterFileQueries inner) : ICharacterFileQueries
    {
        public CharacterFileSummary ParseSummary(CharacterDocument document) => inner.ParseSummary(document);
        public CharacterValidationResult Validate(CharacterDocument document) => inner.Validate(document);
    }

    private sealed class RecoveryParser : ICharacterFileService
    {
        private readonly CharacterFileService inner = new();
        public CharacterFileSummary ParseSummaryFromXml(string xml) => inner.ParseSummaryFromXml(xml);
        public CharacterValidationResult ValidateXml(string xml) => inner.ValidateXml(xml);
        public string ApplyMetadataUpdate(string xml, CharacterMetadataUpdate update) => inner.ApplyMetadataUpdate(xml, update);
    }

    private sealed class RecoveryOwners : IOwnerContextLeaseAccessor
    {
        internal int Captures;
        internal long Generation;
        public OwnerScope Current => OwnerScope.LocalSingleUser;
        public OwnerContextStamp Capture() { ++Captures; return new(Current, "natural-recovery-observation-test", Generation); }
        public bool TryAcquire(OwnerContextStamp expected,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IOwnerContextLease? lease)
        {
            lease = expected == Capture() ? new RecoveryLease(expected) : null;
            return lease is not null;
        }
        private sealed class RecoveryLease(OwnerContextStamp stamp) : IOwnerContextLease
        {
            public OwnerContextStamp Stamp => stamp;
            public void Dispose() { }
        }
    }

    [TestMethod]
    public void Local_reservation_at_import_boundary_recovers_original_operation_without_reapplying()
    {
        var (saved, operation) = Reserve();
        Assert.AreEqual(saved.ContentRevision, saved.LocalHistory!.ImportedThroughRevision);
        Assert.AreEqual(saved.LocalHistory.ImportedThroughRevision, operation.RecordedRevision);
        Assert.AreEqual(saved.LocalHistory.IncarnationId, operation.Command.LocalIncarnationId);
        Assert.IsFalse(saved.CanReplayReceipt(operation.RecordedRevision),
            "The ordinary revision fence cannot distinguish this locally committed auxiliary receipt.");

        AssertLookup(saved, operation, Sr5RecoveryOutcome.Recovered);
        AssertLookup(saved, operation, Sr5RecoveryOutcome.Recovered);
    }

    [TestMethod]
    public void Imported_reservation_in_different_incarnation_is_refused_without_rewriting_receipt()
    {
        var (saved, operation) = Reserve();
        var imported = saved with
        {
            LocalHistory = saved.LocalHistory! with { IncarnationId = "22222222222222222222222222222222" }
        };
        Assert.AreNotEqual(operation.Command.LocalIncarnationId, imported.LocalHistory.IncarnationId);
        Assert.IsTrue(imported.LocalHistory.IsValid(imported.ContentRevision));
        Assert.IsTrue(Tx.IsValidHistory(imported), "Refusal must concern provenance, not a damaged ledger.");

        AssertLookup(imported, operation, Sr5RecoveryOutcome.Conflict);
    }

    [TestMethod]
    public void Legacy_unbound_reservation_preserves_original_command_digest_and_revision_fence()
    {
        var (saved, operation) = Reserve(bindIncarnation: false);
        var command = operation.Command;
        Assert.IsNull(command.LocalIncarnationId);
        // The pre-incarnation command schema, including its original property order.
        string originalJson = JsonSerializer.Serialize(new
        {
            command.Request, command.OwnerId, command.WorkspaceRevision, command.AuxiliaryDigest,
            command.LedgerDigest, command.QuoteDigest, command.ActivityDigest,
            command.ExplicitlyConfirmed, command.ReviewDigest, command.CurrentEnvironmentDigest
        });
        Assert.AreEqual(originalJson, JsonSerializer.Serialize(command));
        Assert.AreEqual(Tx.Hash(originalJson), operation.CommandDigest);

        AssertLookup(saved, operation, Sr5RecoveryOutcome.Conflict);
        // An unbound receipt that really predates continuation support keeps its old behavior.
        AssertLookup(saved with { LocalHistory = null }, operation, Sr5RecoveryOutcome.Recovered);
    }

    private static void AssertLookup(WorkspaceStoredDocument saved, Sr5RecoveryOperation operation,
        Sr5RecoveryOutcome expected)
    {
        Assert.IsTrue(Tx.IsValidHistory(saved));
        string before = JsonSerializer.Serialize(saved);
        var result = Tx.Lookup(Owner, saved, operation.Command.Request.OperationId, operation.CommandDigest);
        Assert.AreEqual(expected, result.Outcome);
        if (expected == Sr5RecoveryOutcome.Recovered) Assert.AreSame(operation, result.Operation);
        else Assert.IsNull(result.Operation);
        Assert.AreEqual(before, JsonSerializer.Serialize(saved));
        Assert.AreEqual(1, saved.Document.AuxiliaryState.Sr5NaturalRecovery!.Operations.Count);
        Assert.AreEqual(Sr5RecoveryPhase.Reserved, operation.Activity.Phase);
        Assert.IsNull(operation.Activity.Roll);
    }

    [TestMethod]
    public void Persisted_historical_roll_without_dice_remains_unknown_and_unchanged()
    {
        var (saved, operation) = PendingRoll();
        string original = JsonSerializer.Serialize(saved);
        var reopened = WorkspaceSnapshotTestReader.ReadSnapshot(original);
        var result = Tx.Lookup(Owner, reopened, operation.Command.Request.OperationId, operation.CommandDigest);
        Assert.AreEqual(Sr5RecoveryOutcome.Unknown, result.Outcome);
        Assert.AreEqual(operation.Digest, result.Operation!.Digest);
        Assert.IsNull(result.Operation.Activity.Roll);
        Assert.AreEqual(original, JsonSerializer.Serialize(reopened));
        Assert.AreEqual(Sr5RecoveryOutcome.NotFound,
            Tx.Lookup(Owner, reopened, Guid.NewGuid(), operation.CommandDigest).Outcome);
    }

    [TestMethod]
    [DataRow("1,2,3,4,5,6", 2, false, false)]
    [DataRow("2,3,4,2,3,4", 0, false, false)]
    [DataRow("1,1,1,1,5,6", 2, true, false)]
    [DataRow("1,1,1,1,2,2", 0, true, true)]
    public void Persisted_roll_receipt_recovers_the_original_outcome_without_current_rules(
        string values, int hits, bool glitch, bool critical)
    {
        var (saved, operation) = PendingRoll();
        int[] dice = values.Split(',').Select(int.Parse).ToArray();
        var rolled = Tx.FinishRoll(saved.Document, operation, dice);
        string original = JsonSerializer.Serialize(saved with { Document = rolled.Document });
        var reopened = WorkspaceSnapshotTestReader.ReadSnapshot(original);
        Assert.IsTrue(Tx.IsValidHistory(reopened));
        var result = Tx.Lookup(Owner, reopened, operation.Command.Request.OperationId, operation.CommandDigest);
        Assert.AreEqual(Sr5RecoveryOutcome.Recovered, result.Outcome);
        Assert.AreEqual(rolled.Operation.Digest, result.Operation!.Digest);
        CollectionAssert.AreEqual(dice, result.Operation.Activity.Roll!.Dice.ToArray());
        Assert.AreEqual(hits, result.Operation.Activity.Roll.Hits);
        Assert.AreEqual(glitch, result.Operation.Activity.Roll.Glitch);
        Assert.AreEqual(critical, result.Operation.Activity.Roll.CriticalGlitch);
        Assert.AreEqual(!glitch, result.Operation.Activity.Completion!.CanComplete);
        Assert.AreEqual(original, JsonSerializer.Serialize(reopened));
    }

    [TestMethod]
    public void Committed_legacy_roll_keeps_its_original_receipt_and_digest()
    {
        var (saved, pending) = PendingRoll(bindIncarnation: false);
        var rolled = Tx.FinishRoll(saved.Document, pending, new[] { 1, 2, 3, 4, 5, 6 });
        var legacy = saved with { Document = rolled.Document, LocalHistory = null };
        string original = JsonSerializer.Serialize(legacy);
        var reopened = WorkspaceSnapshotTestReader.ReadSnapshot(original);
        Assert.IsNull(reopened.LocalHistory);
        Assert.AreEqual(original, JsonSerializer.Serialize(reopened));
        var result = Tx.Lookup(Owner, reopened, pending.Command.Request.OperationId, pending.CommandDigest);
        Assert.AreEqual(Sr5RecoveryOutcome.Recovered, result.Outcome);
        Assert.IsNull(result.Operation!.Command.LocalIncarnationId);
        Assert.AreEqual(JsonSerializer.Serialize(rolled.Operation), JsonSerializer.Serialize(result.Operation));
    }

    private static (WorkspaceStoredDocument Saved, Sr5RecoveryOperation Operation) PendingRoll(bool bindIncarnation = true)
    {
        var (saved, prior) = Reserve(bindIncarnation);
        foreach (var action in new[] { Sr5RecoveryAction.Start, Sr5RecoveryAction.Roll })
        {
            var request = prior.Command.Request with
            {
                OperationId = Guid.NewGuid(), Action = action,
                GameTimeUtc = action == Sr5RecoveryAction.Start ? Start : prior.Activity.Started!.EligibleCompletionUtc
            };
            var command = prior.Command with
            {
                Request = request, AuxiliaryDigest = saved.Document.AuxiliaryStateDigest,
                LedgerDigest = Tx.LedgerDigest(saved.Document.AuxiliaryState.Sr5NaturalRecovery),
                ActivityDigest = Tx.Digest(prior.Activity), ExplicitlyConfirmed = false, ReviewDigest = ""
            };
            command = command with { ReviewDigest = Tx.ReviewDigest(command) };
            var review = new Sr5RecoveryReview(command, prior.Activity, null, null);
            var next = Tx.Apply(saved, review, command with { ExplicitlyConfirmed = true });
            saved = saved with { Document = next.Document }; prior = next.Operation;
        }
        return (saved, prior);
    }

    private static (WorkspaceStoredDocument Saved, Sr5RecoveryOperation Operation) Reserve(bool bindIncarnation = true)
    {
        // Exercise the existing transaction entry with deterministic domain data. Source and
        // retained-environment identities stay fixed; source resolution/UI acceptance belongs
        // to the native journey. Lookup has no dispatcher or entropy dependency to replay.
        var saved = new WorkspaceStoredDocument(WorkspaceId,
            new WorkspaceDocument("<character><created>True</created><gameedition>SR5</gameedition>"
                + "<physicalcmfilled>5</physicalcmfilled><stuncmfilled>4</stuncmfilled></character>", "sr5"),
            ContentRevision: 1, SavedRevision: 1, LastUpdatedUtc: Start)
        {
            LocalHistory = new(Incarnation, 1, Tx.Hash("synthetic imported snapshot"))
        };
        var request = new Sr5RecoveryRequest(WorkspaceId,
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Guid.Parse("44444444-4444-4444-4444-444444444444"),
            Sr5RecoveryAction.Reserve, CharacterSr5HealingTrack.Physical, Start, Start);
        Assert.IsTrue(Rules.TryCreateQuote(new(WorkspaceId, saved.ContentRevision, 1, request.ActivityId,
            true, "sr5", request.Track, 5, 3, 4, [], Start,
            Tx.Hash("synthetic runtime"), Tx.Hash("synthetic retained sources"),
            Tx.Hash(saved.Document.Content), Tx.Hash("synthetic calendar")), out var quote));
        Assert.IsTrue(Rules.TryCreatePlan(quote, request.OperationId, Start, out var plan));
        Assert.IsTrue(Rules.TryReserve(quote, plan, quote.QuoteDigest, plan.PlanDigest,
            saved.ContentRevision, quote.CalendarRevision, Start, true, out var reservation));
        var activity = new Sr5RecoveryActivity(quote, reservation, Sr5RecoveryPhase.Reserved,
            Tx.OtherAuxiliaryDigest(saved.Document));
        var command = new Sr5RecoveryCommand(request, Owner.NormalizedValue, saved.ContentRevision,
            saved.Document.AuxiliaryStateDigest, Tx.LedgerDigest(null), quote.QuoteDigest,
            Tx.Digest<Sr5RecoveryActivity?>(null), false)
        {
            CurrentEnvironmentDigest = Tx.Hash("synthetic retained environment observation"),
            LocalIncarnationId = bindIncarnation ? saved.LocalHistory.IncarnationId : null
        };
        command = command with { ReviewDigest = Tx.ReviewDigest(command) };
        var review = new Sr5RecoveryReview(command, activity, null, null);
        var committed = Tx.Apply(saved, review, command with { ExplicitlyConfirmed = true });
        Assert.AreEqual(saved.Document.Content, committed.Document.Content);
        Assert.AreEqual(saved.ContentRevision, committed.Operation.RecordedRevision);
        Assert.AreEqual(command.CurrentEnvironmentDigest, committed.Operation.Command.CurrentEnvironmentDigest);
        Assert.AreEqual(quote.SourceDigest, committed.Operation.Activity.Quote.SourceDigest);
        return (saved with { Document = committed.Document }, committed.Operation);
    }
}
