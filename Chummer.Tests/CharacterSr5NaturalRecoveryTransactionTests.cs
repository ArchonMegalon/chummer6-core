using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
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
        public OwnerScope Current => OwnerScope.LocalSingleUser;
        public OwnerContextStamp Capture() { ++Captures; return new(Current, "natural-recovery-observation-test", 0); }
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
