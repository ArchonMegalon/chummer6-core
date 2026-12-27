using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Tx = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    [TestMethod]
    [DataRow(Sr5RecoveryAction.Reserve, false)]
    [DataRow(Sr5RecoveryAction.Reserve, true)]
    [DataRow(Sr5RecoveryAction.Start, false)]
    [DataRow(Sr5RecoveryAction.Start, true)]
    [DataRow(Sr5RecoveryAction.Complete, false)]
    [DataRow(Sr5RecoveryAction.Complete, true)]
    public void Native_session_recovery_review_matches_uncached_quote_and_rechecks_owner(
        Sr5RecoveryAction action, bool changeOwner)
    {
        using var fixture = new ReservationResolutionFixture(stun: true, native: true);
        using var live = fixture.Open();
        var owner = OwnerScope.LocalSingleUser;
        var request = fixture.Request(CharacterSr5HealingTrack.Stun);
        if (action is Sr5RecoveryAction.Start or Sr5RecoveryAction.Complete)
        {
            var reserved = live.Play.ExecuteNaturalRecovery(owner, fixture.Id, live.Review(request), true, live.Canonical);
            Assert.IsNull(reserved.Failure, reserved.Failure?.Code);
            request = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Start };
        }
        if (action == Sr5RecoveryAction.Complete)
        {
            var started = live.Play.ExecuteNaturalRecovery(owner, fixture.Id, live.Review(request), true, live.Canonical);
            Assert.IsNull(started.Failure, started.Failure?.Code);
            var roll = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Roll,
                GameTimeUtc = started.Payload!.Operation.Activity.Started!.EligibleCompletionUtc };
            var rolled = live.Play.ExecuteNaturalRecovery(owner, fixture.Id, live.Review(roll), true, live.Canonical);
            Assert.IsNull(rolled.Failure, rolled.Failure?.Code);
            request = roll with { OperationId = Guid.NewGuid(), Action = action };
        }
        var reference = live.Workspace.ReadNaturalRecovery(live.Owners, live.Lease,
            fixture.Context.WorkspaceId, fixture.Context.Resolver, (_, sources, runtime, binding, current) =>
            {
                Assert.IsNull(current, "Native history must not be passed as imported Priority evidence.");
                Assert.IsInstanceOfType<Tx.NativeReadObservation>(sources,
                    "This fixture must exercise the shared native eligibility, not the legacy fallback.");
                return (Runtime: runtime, Binding: binding);
            });
        var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
            new ReadbackProfiles1601(), fixture.Context.Resolver);
        Sr5RecoveryReview? uncached = null;
        string before = fixture.PersistedBytes();
        int dice = fixture.Dice;
        var owners = new ReviewOwnerProbe(live.Owners);
        SessionNaturalRecoveryCanonicalReview Read() => live.Workspace.ReviewSessionNaturalRecovery5472(
            owners, live.Lease, request, fixture.Context.Resolver, (saved, sources, environment, current) =>
            {
                Assert.IsNull(current);
                Assert.IsFalse(sources is Tx.NativeReadObservation,
                    "The session authority projection must stay outside the quote's native observation.");
                var authority = resolver.ResolveObserved5262(owner, fixture.Id, saved, sources, true, environment, current);
                uncached = Tx.Review(owner, saved, request, sources, reference.Runtime, reference.Binding, current);
                owners.AfterProjection();
                if (changeOwner) live.Owners.Generation++;
                return authority;
            });
        if (changeOwner)
            Assert.ThrowsExactly<IOException>(() => Read(),
                "The session must still validate its live observation after authority projection.");
        else
        {
            var actual = Read();
            Assert.IsNotNull(uncached);
            Assert.AreEqual(Digest(uncached), Digest(actual.Recovery));
            Assert.AreEqual(Digest(actual), Digest(Read()), "A new quote must independently admit the same saved state.");

            // Expire the original lease only on the last owner check observed on
            // the successful path. Both storage checks, before the quote and
            // after its disposal, must succeed before the final refusal.
            Assert.IsTrue(owners.CapturesAfterProjection >= 3);
            owners.ExpireAt = owners.CapturesAfterProjection;
            var failure = Assert.ThrowsExactly<IOException>(() => Read());
            Assert.AreEqual("recovery_owner_changed", failure.Message);
        }
        Assert.AreEqual(before, fixture.PersistedBytes(), "A quote must not change the runner or its journal.");
        Assert.AreEqual(dice, fixture.Dice, "A quote must not draw or replay recovery dice.");
    }

    [TestMethod]
    [DataRow(Sr5RecoveryAction.Start)]
    [DataRow(Sr5RecoveryAction.Roll)]
    public void Reopened_rest_preview_reuses_immutable_rules_and_rechecks_storage(Sr5RecoveryAction action)
    {
        using var fixture = new ReservationResolutionFixture(stun: true, native: true);
        var owner = OwnerScope.LocalSingleUser;
        var request = fixture.Request(CharacterSr5HealingTrack.Stun);
        using (var live = fixture.Open())
        {
            var reserved = live.Play.ExecuteNaturalRecovery(owner, fixture.Id, live.Review(request), true, live.Canonical);
            Assert.IsNull(reserved.Failure, reserved.Failure?.Code);
            request = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Start };
            if (action == Sr5RecoveryAction.Roll)
            {
                var started = live.Play.ExecuteNaturalRecovery(owner, fixture.Id, live.Review(request), true, live.Canonical);
                Assert.IsNull(started.Failure, started.Failure?.Code);
                request = request with { OperationId = Guid.NewGuid(), Action = action,
                    GameTimeUtc = started.Payload!.Operation.Activity.Started!.EligibleCompletionUtc };
            }
        }

        using var reopened = fixture.Open();
        Assert.IsTrue(reopened.Workspace.CanReuseRecoveryObservation);
        var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
            new ReadbackProfiles1601(), fixture.Context.Resolver);
        var owners = new ReviewOwnerProbe(reopened.Owners);
        var before = fixture.PersistedBytes();
        int dice = fixture.Dice, thread = Environment.CurrentManagedThreadId;
        var stages = new List<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Chummer.Startup.Shell8910" or "Chummer.Sr5.NaturalRecovery",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = a =>
            {
                if (Environment.CurrentManagedThreadId == thread && owners.CapturesAfterProjection >= 0
                    && a.OperationName is "native-sheet-projection" or "retained-read-revalidation")
                    stages.Add(a.OperationName);
            }
        };
        ActivitySource.AddActivityListener(listener);
        var review = reopened.Workspace.ReviewSessionNaturalRecovery5472(owners, reopened.Lease, request,
            fixture.Context.Resolver, (saved, sources, environment, current) =>
            {
                var authority = resolver.ResolveObserved5262(owner, fixture.Id, saved, sources, true, environment, current);
                owners.AfterProjection();
                return authority;
            });
        Assert.IsFalse(review.Recovery.Command.ExplicitlyConfirmed);
        CollectionAssert.AreEqual(new[] { "native-sheet-projection", "retained-read-revalidation" }, stages);
        Assert.IsTrue(owners.CapturesAfterProjection >= 3, "Both storage fences and the final owner check must remain.");
        Assert.AreEqual(before, fixture.PersistedBytes());
        Assert.AreEqual(dice, fixture.Dice);
    }

    [TestMethod]
    [DataRow(CharacterSr5HealingTrack.Stun)]
    [DataRow(CharacterSr5HealingTrack.Physical)]
    public void Uncommitted_reservation_absence_survives_clean_reopen_without_changing_bytes(CharacterSr5HealingTrack track)
    {
        using var fixture = new ReservationResolutionFixture(stun: track == CharacterSr5HealingTrack.Stun);
        SessionNaturalRecoveryReview review;
        OwnerContextStamp stamp;
        using (var live = fixture.Open())
        {
            stamp = live.Lease.Stamp;
            review = live.Review(fixture.Request(track));
            string before = fixture.PersistedBytes();
            var result = live.InspectAbsence(review);
            Assert.IsNull(result.Failure, result.Failure?.Code);
            Assert.AreEqual(review.Recovery.Command.Request.OperationId, result.Payload!.OperationId);
            Assert.AreEqual(before, fixture.PersistedBytes());
        }
        string persisted = fixture.PersistedBytes();
        using (var cold = fixture.Open())
        {
            Assert.AreNotEqual(stamp, cold.Lease.Stamp);
            Guid operationId = review.Recovery.Command.Request.OperationId;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var recovered = cold.Play.RecoverNaturalRecovery(OwnerScope.LocalSingleUser,
                    fixture.Id, operationId, cold.Canonical);
                Assert.AreEqual("natural-recovery-requires-original-recovery", recovered.Failure?.Code);
                Assert.AreEqual(operationId.ToString("D"), recovered.Failure!.OperationId);
                Assert.IsNull(recovered.Payload);
                Assert.IsFalse(review.Recovery.Command.ExplicitlyConfirmed);
                Assert.AreEqual(0, fixture.Stored().Count);
                Assert.AreEqual(persisted, fixture.PersistedBytes());
                Assert.AreEqual(0, fixture.Dice);

                var resolved = cold.Resolve(review);
                Assert.AreEqual("natural-recovery-requires-original-recovery", resolved.Failure?.Code);
                Assert.AreEqual(operationId.ToString("D"), resolved.Failure!.OperationId);
                Assert.IsNull(resolved.Payload);
                Assert.IsFalse(review.Recovery.Command.ExplicitlyConfirmed);
                Assert.AreEqual(0, fixture.Stored().Count, "An absent intent must not become a NoEffect entry.");
                Assert.AreEqual(persisted, fixture.PersistedBytes());
                Assert.AreEqual(0, fixture.Dice);

                var result = cold.InspectAbsence(review);
                Assert.IsNull(result.Failure, result.Failure?.Code);
                Assert.AreEqual(review.Recovery.Command.Request.OperationId, result.Payload!.OperationId);
                Assert.AreEqual(Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction.Digest(
                    review.Recovery.Command with { ExplicitlyConfirmed = true }), result.Payload.CommandDigest);
            }
        }
        Assert.AreEqual(0, fixture.Stored().Count);
        Assert.IsFalse(File.Exists(fixture.ArchivePath));
        Assert.AreEqual(persisted, fixture.PersistedBytes());
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Uncommitted_reservation_absence_rejects_a_plan_published_before_journal_intent(bool differentOperation)
    {
        using var fixture = new ReservationResolutionFixture(stun: true);
        SessionNaturalRecoveryReview review;
        using (var live = fixture.Open())
        {
            review = live.Review(fixture.Request(CharacterSr5HealingTrack.Stun));
            var planned = differentOperation ? live.Review(fixture.Request(CharacterSr5HealingTrack.Stun)) : review;
            fixture.Fault.Arm(fixture.ArchivePath, FileWorkspaceStoreFaultStage.AfterTargetReplaced);
            Assert.IsNotNull(live.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser,
                fixture.Id, planned, true, live.Canonical).Failure);
            Assert.IsTrue(fixture.Fault.Fired);
            Assert.IsTrue(File.Exists(fixture.ArchivePath));
            Assert.AreEqual(0, fixture.Stored().Count, "The durable archive must precede the absent journal intent.");
        }
        string persisted = fixture.PersistedBytes();
        using (var cold = fixture.Open())
        {
            var command = review.Recovery.Command with { ExplicitlyConfirmed = true };
            Assert.AreEqual(Sr5RecoveryOutcome.NotFound, fixture.Journal().Inspect(OwnerScope.LocalSingleUser, fixture.Id,
                _ => cold.Canonical.Lookup(OwnerScope.LocalSingleUser, fixture.Id, command.Request.OperationId,
                    Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction.Digest(command))).Outcome);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                Guid operationId = command.Request.OperationId;
                var recovered = cold.Play.RecoverNaturalRecovery(OwnerScope.LocalSingleUser,
                    fixture.Id, operationId, cold.Canonical);
                Assert.AreEqual("natural-recovery-requires-original-recovery", recovered.Failure?.Code);
                Assert.AreEqual(operationId.ToString("D"), recovered.Failure!.OperationId);
                Assert.IsNull(recovered.Payload);
                Assert.IsFalse(review.Recovery.Command.ExplicitlyConfirmed);
                Assert.AreEqual(0, fixture.Stored().Count);
                Assert.AreEqual(persisted, fixture.PersistedBytes());
                Assert.AreEqual(0, fixture.Dice);

                var resolved = cold.Resolve(review);
                Assert.AreEqual("natural-recovery-requires-original-recovery", resolved.Failure?.Code);
                Assert.AreEqual(operationId.ToString("D"), resolved.Failure!.OperationId);
                Assert.IsNull(resolved.Payload);
                Assert.IsFalse(review.Recovery.Command.ExplicitlyConfirmed);
                Assert.AreEqual(0, fixture.Stored().Count, "An absent intent must not become a NoEffect entry.");
                Assert.AreEqual(persisted, fixture.PersistedBytes());
                Assert.AreEqual(0, fixture.Dice);

                var result = cold.InspectAbsence(review);
                Assert.IsNotNull(result.Failure);
                Assert.IsNull(result.Payload);
            }
        }
        Assert.AreEqual(persisted, fixture.PersistedBytes(), "Inspection must retain the only publication evidence.");
        Assert.AreEqual(0, fixture.Stored().Count);
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow("journal-temp")]
    [DataRow("journal-temp-directory")]
    [DataRow("workspace-temp")]
    [DataRow("archive-temp")]
    [DataRow("archive-directory")]
    [DataRow("archive-corrupt")]
    [DataRow("slot-temp")]
    [DataRow("rule-publication")]
    [DataRow("missing-workspace-lock")]
    public void Uncommitted_reservation_absence_preserves_and_rejects_publication_remnants(string fault)
    {
        using var fixture = new ReservationResolutionFixture(stun: true);
        SessionNaturalRecoveryReview review;
        using (var live = fixture.Open()) review = live.Review(fixture.Request(CharacterSr5HealingTrack.Stun));
        string retained = fault switch
        {
            "journal-temp" or "journal-temp-directory" => Path.Combine(fixture.JournalScope, ".pending-retained.tmp"),
            "archive-temp" => fixture.ArchivePath + ".tmp.retained",
            "archive-directory" or "archive-corrupt" => fixture.ArchivePath,
            "slot-temp" => fixture.RunnerPath + ".slot.tmp.retained",
            "rule-publication" => Path.Combine(Path.GetDirectoryName(fixture.RunnerPath)!, ".rule-update-branches", fixture.Id),
            "missing-workspace-lock" => fixture.RunnerPath + ".lock",
            _ => fixture.RunnerPath + ".tmp.retained"
        };
        if (fault == "missing-workspace-lock") { Assert.IsTrue(File.Exists(retained)); File.Delete(retained); }
        else if (fault is "journal-temp-directory" or "rule-publication" or "archive-directory") Directory.CreateDirectory(retained);
        else File.WriteAllText(retained, "unresolved publication evidence");
        string persisted = fixture.PersistedBytes();
        using (var cold = fixture.Open())
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var result = cold.InspectAbsence(review);
                Assert.IsNotNull(result.Failure, fault);
                Assert.IsNull(result.Payload, fault);
            }
        }
        Assert.AreEqual(persisted, fixture.PersistedBytes());
        if (fault == "missing-workspace-lock") Assert.IsFalse(File.Exists(retained));
        else Assert.IsTrue(File.Exists(retained) || Directory.Exists(retained));
        Assert.AreEqual(0, fixture.Stored().Count);
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow("slot")]
    [DataRow("incarnation")]
    [DataRow("unsaved")]
    [DataRow("owner")]
    [DataRow("workspace")]
    [DataRow("origin")]
    [DataRow("event-count")]
    [DataRow("command-revision")]
    [DataRow("command-incarnation")]
    [DataRow("command-auxiliary")]
    [DataRow("command-ledger")]
    [DataRow("command-activity")]
    public void Uncommitted_reservation_absence_rejects_changed_authority_or_binding(string fault)
    {
        using var fixture = new ReservationResolutionFixture(stun: true);
        SessionNaturalRecoveryReview review;
        using (var live = fixture.Open()) review = live.Review(fixture.Request(CharacterSr5HealingTrack.Stun));
        if (fault is "slot" or "incarnation" or "unsaved") fixture.ConflictCanonical(fault);
        if (fault == "origin") File.Delete(Path.Combine(fixture.JournalScope, "origin.json"));
        if (fault == "event-count") review = review with { EventCount = review.EventCount + 1 };
        var command = review.Recovery.Command;
        command = fault switch
        {
            "command-revision" => command with { WorkspaceRevision = command.WorkspaceRevision + 1 },
            "command-incarnation" => command with { LocalIncarnationId = Guid.NewGuid().ToString("N") },
            "command-auxiliary" => command with { AuxiliaryDigest = new string('a', 64) },
            "command-ledger" => command with { LedgerDigest = new string('a', 64) },
            "command-activity" => command with { ActivityDigest = new string('a', 64) },
            _ => command
        };
        command = command with { ReviewDigest = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction.ReviewDigest(command) };
        review = review with { Recovery = review.Recovery with { Command = command }, Digest = "" };
        review = review with { Digest = Digest(review) };
        string persisted = fixture.PersistedBytes();
        using (var cold = fixture.Open())
        {
            if (fault == "owner") cold.Owners.Generation++;
            var result = cold.Play.InspectUncommittedNaturalRecoveryReservation(OwnerScope.LocalSingleUser,
                fault == "workspace" ? "unrelated-runner" : fixture.Id, review, cold.Canonical);
            Assert.IsNotNull(result.Failure, fault);
            Assert.IsNull(result.Payload, fault);
        }
        Assert.AreEqual(persisted, fixture.PersistedBytes());
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Uncommitted_reservation_absence_rejects_pending_play_operations(bool sameOperation)
    {
        using var fixture = new ReservationResolutionFixture(stun: true);
        SessionNaturalRecoveryReview review;
        using (var live = fixture.Open()) review = live.Review(fixture.Request(CharacterSr5HealingTrack.Stun));
        var version = review.Canonical.Authority.Binding.Version;
        var events = new[] { new SessionEventEnvelope("other-event", review.OverlayId, version, "device",
            OwnerScope.LocalSingleUser.NormalizedValue, 1, SessionEventTypes.ResourceSpend,
            new Dictionary<string, RulesetCapabilityValue> { ["tracker"] = new("string", StringValue: "edge"),
                ["amount"] = new("integer", IntegerValue: 1) }, DateTimeOffset.UtcNow) };
        string id = sameOperation ? review.Recovery.Command.Request.OperationId.ToString("D") : "other-pending";
        fixture.Journal().Execute(OwnerScope.LocalSingleUser, fixture.Id, tx => tx.Prepare(new(id,
            OperationDigest("apply", review.OverlayId, version, events, null), "apply", review.OverlayId, version, events, null, DateTimeOffset.UtcNow)));
        string persisted = fixture.PersistedBytes();
        using (var cold = fixture.Open())
        {
            var result = cold.InspectAbsence(review);
            Assert.AreEqual("original-operation-needs-inspection", result.Failure?.Code);
            Assert.IsNull(result.Payload);
        }
        Assert.AreEqual(persisted, fixture.PersistedBytes());
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Uncommitted_reservation_absence_rejects_canonical_operations_without_a_live_intent(bool differentOperation)
    {
        using var fixture = new ReservationResolutionFixture(stun: true);
        SessionNaturalRecoveryReview review;
        using (var live = fixture.Open())
        {
            review = live.Review(fixture.Request(CharacterSr5HealingTrack.Stun));
            var committed = differentOperation ? live.Review(fixture.Request(CharacterSr5HealingTrack.Stun)) : review;
            var result = live.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, committed, true, live.Canonical);
            Assert.IsNull(result.Failure, result.Failure?.Code);
            Assert.IsNotNull(result.Payload);
        }
        // Isolate canonical operation evidence after loss of the live intent/archive.
        foreach (string path in Directory.EnumerateFiles(fixture.JournalScope, "*.recovery-*.json")) File.Delete(path);
        File.Delete(fixture.ArchivePath);
        Assert.AreEqual(0, fixture.Stored().Count);
        string persisted = fixture.PersistedBytes();
        using (var cold = fixture.Open())
        {
            var result = cold.InspectAbsence(review);
            Assert.IsNotNull(result.Failure);
            Assert.IsNull(result.Payload);
        }
        Assert.AreEqual(persisted, fixture.PersistedBytes());
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    public void Uncommitted_reservation_absence_requires_a_coherent_store_capability()
    {
        using var fixture = new ReservationResolutionFixture(stun: true);
        SessionNaturalRecoveryReview review;
        using (var live = fixture.Open()) review = live.Review(fixture.Request(CharacterSr5HealingTrack.Stun));
        string persisted = fixture.PersistedBytes();
        using (var cold = fixture.Open())
        {
            var split = new ReservationSplitReadStore(cold.Canonical);
            var result = cold.Play.InspectUncommittedNaturalRecoveryReservation(OwnerScope.LocalSingleUser,
                fixture.Id, review, split);
            Assert.AreEqual("recovery-absence-proof-unavailable", result.Failure?.Code);
            Assert.IsNull(result.Payload);
            Assert.AreEqual(0, split.Reads, "Separate lookup/review reads cannot implement this proof.");
        }
        Assert.AreEqual(persisted, fixture.PersistedBytes());
    }

    [TestMethod]
    public void Live_recovery_review_requires_an_existing_session_and_the_displayed_revision()
    {
        using var fixture = new ReservationResolutionFixture();
        using var live = fixture.Open();
        var owner = OwnerScope.LocalSingleUser;
        var request = fixture.Request();
        var play = live.Play;
        var missing = play.ReviewExistingNaturalRecovery(owner, fixture.Id, request, live.Canonical, 1);
        Assert.AreEqual("recovery-original-session-required", missing.Failure?.Code);
        Assert.IsNull(fixture.Journal().Inspect(owner, fixture.Id, r => r?.ReadOrigin()));
        var expected = live.Review(request);
        long revision = expected.Canonical.SavedRevision;
        var stale = play.ReviewExistingNaturalRecovery(owner, fixture.Id, request, live.Canonical, revision + 1);
        Assert.AreEqual("recovery-live-review-stale", stale.Failure?.Code);
        var actual = play.ReviewExistingNaturalRecovery(owner, fixture.Id, request, live.Canonical, revision);
        Assert.IsNull(actual.Failure, actual.Failure?.Code);
        Assert.AreEqual(expected.Digest, actual.Payload!.Digest);
        Assert.AreEqual(0, fixture.Stored().Count);
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Atomic_recovery_roll_survives_reopen_and_lost_acknowledgement_without_rerolling(bool loseAck)
    {
        using var fixture = new ReservationResolutionFixture(stun: true);
        var owner = OwnerScope.LocalSingleUser;
        var request = fixture.Request(CharacterSr5HealingTrack.Stun);
        Sr5RecoveryRequest roll;
        using (var live = fixture.Open())
        {
            var reserved = live.Play.ExecuteNaturalRecovery(owner, fixture.Id, live.Review(request), true, live.Canonical);
            Assert.IsNull(reserved.Failure, reserved.Failure?.Code);
            var start = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Start };
            var started = live.Play.ExecuteNaturalRecovery(owner, fixture.Id, live.Review(start), true, live.Canonical);
            Assert.IsNull(started.Failure, started.Failure?.Code);
            roll = request with
            {
                OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Roll,
                GameTimeUtc = started.Payload!.Operation.Activity.Started!.EligibleCompletionUtc
            };
        }
        Assert.AreEqual(0, fixture.Dice);
        using (var reopened = fixture.Open(loseAck ? "lose-roll-ack" : null))
        {
            var review = reopened.Review(roll);
            var issued = reopened.Play.ExecuteNaturalRecovery(owner, fixture.Id, review, true, reopened.Canonical);
            if (loseAck) Assert.IsNotNull(issued.Failure);
            else Assert.IsNull(issued.Failure, issued.Failure?.Code);
            Assert.AreEqual(review.Recovery.Activity.Quote.DicePool, fixture.Dice);
        }
        int draws = fixture.Dice;
        Assert.IsTrue(draws > 0);
        var row = fixture.Stored().Last();
        Assert.AreEqual(roll.OperationId, row.Intent.Command.Request.OperationId);
        Assert.IsNull(row.Unresolved);
        Assert.AreEqual(!loseAck, row.IsTerminal);
        string runner = File.ReadAllText(fixture.RunnerPath);
        SessionNaturalRecoveryReceipt receipt;
        using (var cold = fixture.Open())
        {
            var recovered = cold.Play.RecoverNaturalRecovery(owner, fixture.Id, roll.OperationId, cold.Canonical);
            Assert.IsNull(recovered.Failure, recovered.Failure?.Code);
            receipt = recovered.Payload!;
            Assert.AreEqual(Sr5RecoveryPhase.Rolled, receipt.Operation.Activity.Phase);
            var result = receipt.Operation.Activity.Roll!;
            Assert.AreEqual(roll.OperationId, result.RollId);
            Assert.AreEqual(roll.GameTimeUtc, result.CompletedAtUtc);
            CollectionAssert.AreEqual(Enumerable.Repeat(4, draws).ToArray(), result.Dice.ToArray());
            Assert.AreEqual(row.Intent.Review.Condition.Current, receipt.Condition);
            if (!loseAck) Assert.AreEqual(Digest(row.Receipt), Digest(receipt));
        }
        var rows = fixture.Stored();
        Assert.AreEqual(3, rows.Count);
        Assert.IsNull(rows.Last().Unresolved);
        Assert.AreEqual(Digest(receipt), Digest(rows.Last().Receipt));
        string persisted = fixture.PersistedBytes();
        using (var again = fixture.Open())
        {
            var original = again.Play.RecoverNaturalRecovery(owner, fixture.Id, roll.OperationId, again.Canonical);
            Assert.IsNull(original.Failure, original.Failure?.Code);
            Assert.AreEqual(Digest(receipt), Digest(original.Payload));
        }
        Assert.AreEqual(draws, fixture.Dice);
        Assert.AreEqual(runner, File.ReadAllText(fixture.RunnerPath));
        Assert.AreEqual(persisted, fixture.PersistedBytes());

        // Re-sealing an incomplete result must not make it an acknowledgement.
        var incomplete = receipt.Operation with { Activity = receipt.Operation.Activity with { Roll = null } };
        incomplete = incomplete with { Digest = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction.OperationDigest(incomplete) };
        var malformed = receipt with { Operation = incomplete, Digest = "" };
        malformed = malformed with { Digest = Digest(malformed) };
        Assert.ThrowsExactly<SessionPlayException>(() => SessionNaturalRecoveryRules.ValidateReceipt(malformed, row.Intent));

        if (loseAck) return;
        // A separate old-format journal with a fence must remain pending
        // until the original result, with the original dice, is acknowledged.
        var legacyRoot = Path.Combine(fixture.Context.Directory, "old-roll-journal");
        var origin = fixture.Journal().Inspect(owner, fixture.Id, reader => reader!.ReadOrigin())!;
        var fence = receipt.Operation with { Activity = receipt.Operation.Activity with
            { Phase = Sr5RecoveryPhase.RollUnresolved, Roll = null, Completion = null } };
        fence = fence with { Digest = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction.OperationDigest(fence) };
        var marker = receipt with { Operation = fence, Digest = "" };
        marker = marker with { Digest = Digest(marker) };
        var legacy = new FileSessionLedgerStore(legacyRoot);
        legacy.Execute(owner, fixture.Id, tx =>
        {
            tx.CreateOrigin(origin);
            foreach (var old in rows.Take(2))
                tx.AcknowledgeNaturalRecovery(tx.PrepareNaturalRecovery(old.Intent), old.Receipt!);
            tx.AcknowledgeNaturalRecovery(tx.PrepareNaturalRecovery(row.Intent), marker);
            return true;
        });
        var pending = new FileSessionLedgerStore(legacyRoot).Inspect(owner, fixture.Id, reader => reader!.ReadNaturalRecoveries().Last());
        Assert.IsFalse(pending.IsTerminal);
        Assert.IsNull(pending.Receipt);
        Assert.AreEqual(Digest(marker), Digest(pending.Unresolved));
        legacy.Execute(owner, fixture.Id, tx => { tx.AcknowledgeNaturalRecovery(pending, receipt); return true; });
        var settled = new FileSessionLedgerStore(legacyRoot).Inspect(owner, fixture.Id, reader => reader!.ReadNaturalRecoveries().Last());
        Assert.AreEqual(Digest(receipt), Digest(settled.Receipt));
        Assert.AreEqual(draws, fixture.Dice);
    }

    [TestMethod]
    public void Live_reservation_review_and_reopened_canonical_read_preserve_the_original_receipt()
    {
        using var fixture = new ReservationResolutionFixture();
        var owner = OwnerScope.LocalSingleUser;
        SessionNaturalRecoveryReceipt receipt;
        OwnerContextStamp originalStamp;
        string origin;
        using (var live = fixture.Open())
        {
            originalStamp = live.Lease.Stamp;
            var request = fixture.Request();
            var displayed = live.Review(request);
            var existing = fixture.Journal().Inspect(owner, fixture.Id, reader => reader!.ReadOrigin());
            Assert.IsNotNull(existing);
            origin = Digest(existing);
            string beforeReview = fixture.PersistedBytes();
            var reviewed = live.Play.ReviewExistingNaturalRecovery(owner, fixture.Id, request, live.Canonical,
                displayed.Canonical.SavedRevision);
            Assert.IsNull(reviewed.Failure, reviewed.Failure?.Code);
            Assert.AreEqual(displayed.Digest, reviewed.Payload!.Digest);
            Assert.AreEqual(beforeReview, fixture.PersistedBytes(), "Review must leave the saved week and live origin unchanged.");
            var committed = live.Play.ExecuteNaturalRecovery(owner, fixture.Id, reviewed.Payload!, true, live.Canonical);
            Assert.IsNull(committed.Failure, committed.Failure?.Code);
            Assert.IsNotNull(committed.Payload);
            receipt = committed.Payload!;
            Assert.AreEqual(request.OperationId, receipt.Operation.Command.Request.OperationId);
            Assert.AreEqual(Sr5RecoveryPhase.Reserved, receipt.Operation.Activity.Phase);
            Assert.AreEqual(reviewed.Payload!.Condition.Current, receipt.Condition);
        }
        string persisted = fixture.PersistedBytes();
        using (var cold = fixture.Open())
        {
            Assert.AreNotEqual(originalStamp, cold.Lease.Stamp, "Readback must use a fresh owner lease.");
            var recovered = cold.Play.RecoverNaturalRecovery(owner, fixture.Id,
                receipt.Operation.Command.Request.OperationId, cold.Canonical);
            Assert.IsNull(recovered.Failure, recovered.Failure?.Code);
            Assert.AreEqual(Digest(receipt), Digest(recovered.Payload));
            // An acknowledged Reserve returns its journal receipt during recovery.
            // Exercise the current canonical read separately, under the journal lease.
            var exact = fixture.Journal().Inspect(owner, fixture.Id, reader => cold.Canonical.ReadCommitted(owner,
                fixture.Id, reader!.ReadNaturalRecoveries().Single().Intent, receipt.Operation));
            Assert.AreEqual(Digest(receipt), Digest(exact));
            Assert.AreEqual(origin, Digest(fixture.Journal().Inspect(owner, fixture.Id, reader => reader!.ReadOrigin())));
        }
        var stored = fixture.Stored().Single();
        Assert.AreEqual(Digest(receipt), Digest(stored.Receipt));
        Assert.IsNull(stored.Unresolved);
        Assert.IsNull(stored.NoEffect);
        Assert.AreEqual(persisted, fixture.PersistedBytes(), "Receipt readback must preserve every persisted byte.");
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow(Sr5RecoveryAction.Reserve)]
    [DataRow(Sr5RecoveryAction.Start)]
    public void Play_original_recovery_preserves_consecutive_canonical_planning_reads_and_reopen(Sr5RecoveryAction action)
    {
        using var fixture = new ReservationResolutionFixture(stun: true, native: true, stunDamage: 2);
        var owner = OwnerScope.LocalSingleUser;
        var request = fixture.Request(CharacterSr5HealingTrack.Stun);
        if (action == Sr5RecoveryAction.Start)
        {
            using var live = fixture.Open();
            var reserved = live.Play.ExecuteNaturalRecovery(owner, fixture.Id, live.Review(request), true, live.Canonical);
            Assert.IsNull(reserved.Failure, reserved.Failure?.Code);
            request = request with { OperationId = Guid.NewGuid(), Action = action };
        }
        long expectedRevision;
        Sr5RecoveryCommand expectedCommand;
        OwnerContextStamp issuedStamp;
        using (var interrupted = fixture.Open("lose-recovery-ack"))
        {
            issuedStamp = interrupted.Lease.Stamp;
            var review = interrupted.Review(request);
            expectedRevision = review.Canonical.SavedRevision;
            expectedCommand = review.Recovery.Command with { ExplicitlyConfirmed = true };
            Assert.IsTrue(interrupted.Workspace.CanReuseRecoveryObservation);
            var preparation = new ReservationPreparationProbe(interrupted.Canonical);
            var issued = interrupted.Play.ExecuteNaturalRecovery(owner, fixture.Id, review, true, preparation);
            Assert.IsNotNull(issued.Failure, "The saved original must survive an unknown dispatch response.");
            Assert.IsNull(issued.Payload);
            Assert.AreEqual(1, preparation.Executions);
            Assert.IsTrue(preparation.Imports.Count >= 2, "Both opening retained admissions must still run.");
            Assert.IsTrue(preparation.Imports[0] > 0, "Execution must independently import its retained sources.");
            Assert.AreEqual(preparation.Imports[0] - (action == Sr5RecoveryAction.Reserve ? 1 : 0),
                preparation.Imports[1], "Only Reserve's immediate nested read may avoid the current archive import.");
            Assert.IsTrue(preparation.Imports.Skip(2).Any(count => count > 0),
                "Later publication/readback admissions must independently import their retained sources.");
        }
        var pending = fixture.Stored().Last();
        Assert.AreEqual(request.OperationId, pending.Intent.Command.Request.OperationId);
        Assert.IsFalse(pending.IsTerminal, "Play recovery must perform the real canonical lookup and receipt read.");
        Assert.IsNull(pending.Receipt);
        Assert.IsNull(pending.Unresolved);
        Assert.IsNull(pending.NoEffect);
        var original = JsonNode.Parse(File.ReadAllText(fixture.ArchivePath))!["Entries"]!.AsArray().Last()!["Receipt"]!
            .Deserialize<SessionNaturalRecoveryReceipt>(Json)!;
        Assert.AreEqual(request.OperationId, original.Operation.Command.Request.OperationId);
        Assert.AreEqual(Digest(expectedCommand), Digest(original.Operation.Command));
        Assert.AreEqual(expectedRevision, original.Operation.RecordedRevision);
        Assert.AreEqual(action == Sr5RecoveryAction.Start ? Sr5RecoveryPhase.Started : Sr5RecoveryPhase.Reserved,
            original.Operation.Activity.Phase);
        if (action == Sr5RecoveryAction.Start) Assert.IsNotNull(original.Operation.Activity.Started);
        else Assert.IsNull(original.Operation.Activity.Started);
        byte[] runner = File.ReadAllBytes(fixture.RunnerPath);
        OwnerContextStamp recoveredStamp;
        using (var cold = fixture.Open())
        {
            recoveredStamp = cold.Lease.Stamp;
            Assert.AreNotEqual(issuedStamp, recoveredStamp);
            var recovered = cold.Play.RecoverNaturalRecovery(owner, fixture.Id, request.OperationId, cold.Canonical);
            Assert.IsNull(recovered.Failure, recovered.Failure?.Code);
            Assert.AreEqual(Digest(original), Digest(recovered.Payload));
            AssertCurrentPlan(cold);
        }
        string persisted = fixture.PersistedBytes();
        using (var reopened = fixture.Open())
        {
            Assert.AreNotEqual(recoveredStamp, reopened.Lease.Stamp);
            // A fresh app reads the same plan without another recovery, review or action.
            AssertCurrentPlan(reopened);
        }
        Assert.AreEqual(action == Sr5RecoveryAction.Start ? 2 : 1, fixture.Stored().Count);
        Assert.AreEqual(Digest(original), Digest(fixture.Stored().Last().Receipt));
        CollectionAssert.AreEqual(runner, File.ReadAllBytes(fixture.RunnerPath));
        Assert.AreEqual(persisted, fixture.PersistedBytes());
        Assert.AreEqual(0, fixture.Dice);

        void AssertCurrentPlan(ReservationSession session)
        {
            var planning = new CharacterSr5NaturalRecoveryService(session.Workspace, fixture.Context.Resolver, session.Owners);
            string before = fixture.PersistedBytes();
            // No Preview, Review, Execute or other service action may repair the first read.
            var first = planning.Read(owner, fixture.Context.WorkspaceId);
            var second = planning.Read(owner, fixture.Context.WorkspaceId);
            foreach (var screen in new[] { first, second })
            {
                Assert.IsNotNull(screen);
                Assert.AreEqual(fixture.Context.WorkspaceId, screen.WorkspaceId);
                Assert.AreEqual(expectedRevision, screen.WorkspaceRevision);
                Assert.IsNull(screen.UnavailableReason, screen.UnavailableReason);
                Assert.IsNotNull(screen.Prerequisites);
                Assert.AreEqual(Sr5RecoveryPrerequisiteState.Available, screen.Prerequisites.Condition);
                Assert.AreEqual(Sr5RecoveryPrerequisiteState.Available, screen.Prerequisites.Calendar);
                Assert.AreEqual(2, screen.Tracks.Count);
                Assert.AreEqual(3, screen.Tracks.Single(t => t.Track == CharacterSr5HealingTrack.Physical).SavedDamage);
                Assert.AreEqual(2, screen.Tracks.Single(t => t.Track == CharacterSr5HealingTrack.Stun).SavedDamage);
                Assert.IsTrue(screen.Tracks.All(t => t.Quote.CanPlan && t.Quote.WorkspaceRevision == expectedRevision));
                var plan = original.Operation.Activity.Reservation.Plan;
                Assert.IsTrue(screen.Calendar.Any(w => w.Start <= plan.StartsAtUtc && w.End >= plan.CompletesAtUtc));
                var activity = screen.Activities.Single();
                Assert.AreEqual(request.ActivityId, activity.Quote.ActivityId);
                Assert.AreEqual(CharacterSr5HealingTrack.Stun, activity.Quote.Track);
                Assert.AreEqual(Digest(original.Operation.Activity), Digest(activity));
                Assert.AreEqual(original.Operation.Activity.Started, activity.Started);
                Assert.IsNull(activity.Roll);
            }
            Assert.AreEqual(first!.AuxiliaryDigest, second!.AuxiliaryDigest);
            Assert.AreEqual(first.LedgerDigest, second.LedgerDigest);
            Assert.AreEqual(before, fixture.PersistedBytes(), "Planning reads must preserve every persisted byte.");
            Assert.AreEqual(0, fixture.Dice);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Play_reserve_preparation_refuses_same_metadata_archive_drift(bool afterNestedRead)
    {
        using var fixture = new ReservationResolutionFixture(stun: true, native: true, stunDamage: 2);
        using var live = fixture.Open();
        var owner = OwnerScope.LocalSingleUser;
        var request = fixture.Request(CharacterSr5HealingTrack.Stun);
        var review = live.Review(request);
        Assert.IsTrue(live.Workspace.CanReuseRecoveryObservation);
        string before = fixture.PersistedBytes();
        byte[] runner = File.ReadAllBytes(fixture.RunnerPath);
        using var document = JsonDocument.Parse(runner);
        string digest = document.RootElement.GetProperty("RetainedRuleSources")
            .GetProperty("CurrentEnvironment").GetProperty("CaptureDigest").GetString()!;
        string archive = Directory.GetFiles(fixture.Context.Directory, digest["sha256:".Length..] + ".bin",
            SearchOption.AllDirectories).Single();
        byte[] originalArchive = File.ReadAllBytes(archive);
        Assert.IsTrue(originalArchive.Length > 0);
        byte[] changedArchive = originalArchive.ToArray();
        changedArchive[0] ^= 0x40;
        DateTime timestamp = File.GetLastWriteTimeUtc(archive);
        bool changed = false;
        var preparation = new ReservationPreparationProbe(live.Canonical);
        void ChangeArchive()
        {
            Assert.AreEqual(2, preparation.Imports.Count, "Drift must occur in the opening execution read.");
            Assert.IsTrue(preparation.Imports[0] > 0, "The outer admission must first decode the original archive.");
            if (afterNestedRead)
                Assert.AreEqual(preparation.Imports[0] - 1, preparation.Imports[1],
                    "The nested read must finish borrowing before the later drift.");
            File.WriteAllBytes(archive, changedArchive);
            File.SetLastWriteTimeUtc(archive, timestamp);
            changed = true;
            Assert.AreEqual(originalArchive.LongLength, new FileInfo(archive).Length);
            Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(archive));
        }
        if (afterNestedRead) preparation.AtFirstRevalidation = ChangeArchive;
        else preparation.BeforeNestedRead = ChangeArchive;
        try
        {
            var result = live.Play.ExecuteNaturalRecovery(owner, fixture.Id, review, true, preparation);
            Assert.IsNotNull(result.Failure, "Changed archive bytes must refuse Reserve before publication.");
            Assert.IsNull(result.Payload);
            Assert.AreEqual(1, preparation.Executions);
            Assert.IsTrue(changed, "The requested execution boundary must be exercised.");
            CollectionAssert.AreEqual(changedArchive, File.ReadAllBytes(archive));
            CollectionAssert.AreEqual(runner, File.ReadAllBytes(fixture.RunnerPath));
            Assert.AreEqual(0, fixture.Stored().Count, "Refused preparation must not publish a journal intent or receipt.");
            Assert.IsFalse(File.Exists(fixture.ArchivePath));
            Assert.AreEqual(0, fixture.Dice);
        }
        finally
        {
            File.WriteAllBytes(archive, originalArchive);
            File.SetLastWriteTimeUtc(archive, timestamp);
        }
        Assert.AreEqual(before, fixture.PersistedBytes(), "Refusal must preserve every persisted byte apart from injected drift.");
        Assert.AreEqual(Sr5RecoveryOutcome.NotFound,
            live.Canonical.Lookup(owner, fixture.Id, request.OperationId, Tx.Digest(review.Recovery.Command with { ExplicitlyConfirmed = true })).Outcome);
    }

    [TestMethod]
    public void Canonical_receipt_read_rejects_a_changed_slot_after_a_successful_read_on_the_same_lease()
    {
        using var fixture = new ReservationResolutionFixture();
        using var live = fixture.Open();
        var owner = OwnerScope.LocalSingleUser;
        var request = fixture.Request();
        var displayed = live.Review(request);
        var reviewed = live.Play.ReviewExistingNaturalRecovery(owner, fixture.Id, request, live.Canonical,
            displayed.Canonical.SavedRevision);
        Assert.IsNull(reviewed.Failure, reviewed.Failure?.Code);
        var committed = live.Play.ExecuteNaturalRecovery(owner, fixture.Id, reviewed.Payload!, true, live.Canonical);
        Assert.IsNull(committed.Failure, committed.Failure?.Code);
        Assert.IsNotNull(committed.Payload);
        var receipt = committed.Payload!;
        var exact = fixture.Journal().Inspect(owner, fixture.Id, reader => live.Canonical.ReadCommitted(owner,
            fixture.Id, reader!.ReadNaturalRecoveries().Single().Intent, receipt.Operation));
        Assert.AreEqual(Digest(receipt), Digest(exact));
        fixture.ConflictCanonical("slot");
        string changed = fixture.PersistedBytes();
        Assert.ThrowsExactly<IOException>(() => fixture.Journal().Inspect(owner, fixture.Id,
            reader => live.Canonical.ReadCommitted(owner, fixture.Id,
                reader!.ReadNaturalRecoveries().Single().Intent, receipt.Operation)));
        var historical = live.Play.InspectNaturalRecovery(owner, fixture.Id, request.OperationId);
        Assert.IsNull(historical.Failure, historical.Failure?.Code);
        Assert.AreEqual(Digest(receipt), Digest(historical.Payload));
        Assert.AreEqual(1, fixture.Stored().Count);
        Assert.AreEqual(changed, fixture.PersistedBytes(), "Rejecting changed custody must preserve the evidence and receipt.");
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    public void Recovery_cannot_start_without_a_reservation_and_does_not_record_an_intent()
    {
        using var fixture = new ReservationResolutionFixture();
        using var live = fixture.Open();
        var request = fixture.Request() with { Action = Sr5RecoveryAction.Start };
        var result = live.Play.ReviewNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, request, live.Canonical);
        Assert.AreEqual("invalid-or-unavailable-session-source", result.Failure?.Code);
        Assert.IsNull(result.Payload);
        Assert.AreEqual(0, fixture.Stored().Count);
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    public void No_effect_resolution_requires_the_exact_displayed_review_even_for_the_same_operation()
    {
        using var fixture = new ReservationResolutionFixture();
        var original = fixture.InterruptReserve();
        string journal = fixture.JournalBytes();
        byte[] archive = File.ReadAllBytes(fixture.ArchivePath);
        var changed = original with { EventCount = original.EventCount + 1, Digest = "" };
        changed = changed with { Digest = Digest(changed) };
        using var cold = fixture.Open();
        var result = cold.Resolve(changed);
        Assert.AreEqual("recovery-original-review-mismatch", result.Failure?.Code);
        Assert.IsNull(result.Payload);
        Assert.AreEqual(journal, fixture.JournalBytes());
        CollectionAssert.AreEqual(archive, File.ReadAllBytes(fixture.ArchivePath));
    }

    [TestMethod]
    public void Interrupted_reserve_is_explicitly_resolved_without_effect_and_keeps_its_identity_after_reopen()
    {
        using var fixture = new ReservationResolutionFixture();
        var review = fixture.InterruptReserve();
        string runner = File.ReadAllText(fixture.RunnerPath);
        string intent = File.ReadAllText(fixture.IntentPath);
        var pending = fixture.Stored().Single();
        // Adding the optional terminal must not change serialization of existing stored records.
        Assert.AreEqual(Digest(new { pending.Ordinal, pending.Intent, pending.Unresolved, pending.Receipt }), Digest(pending));
        using (var cold = fixture.Open())
        {
            string journal = fixture.JournalBytes();
            Assert.AreEqual("recovery-original-needs-inspection", cold.Play.InspectUncommittedNaturalRecoveryReservation(OwnerScope.LocalSingleUser,
                fixture.Id, review, cold.Canonical).Failure?.Code);
            Assert.IsNotNull(cold.Play.RecoverNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id,
                review.Recovery.Command.Request.OperationId, cold.Canonical).Failure);
            Assert.IsNotNull(cold.Play.GetCharacterProjection(OwnerScope.LocalSingleUser, fixture.Id).Failure);
            Assert.AreEqual(journal, fixture.JournalBytes(), "Inspection and receipt recovery must not retire an intent.");
            var result = cold.Resolve(review);
            Assert.IsNull(result.Failure, result.Failure?.Code);
            Assert.AreEqual(review.Recovery.Command.Request.OperationId, result.Payload!.OperationId);
        }
        var terminal = fixture.Stored().Single();
        Assert.IsNotNull(terminal.NoEffect);
        Assert.IsNull(terminal.Receipt);
        Assert.IsNull(terminal.Unresolved);
        Assert.AreEqual(intent, File.ReadAllText(fixture.IntentPath));
        Assert.AreEqual(runner, File.ReadAllText(fixture.RunnerPath));
        using (var cold = fixture.Open())
        {
            Assert.AreEqual(Digest(terminal.NoEffect), Digest(cold.Resolve(review).Payload));
            Assert.AreEqual(Digest(terminal.NoEffect), Digest(cold.Play.InspectNaturalRecoveryReservationResolution(
                OwnerScope.LocalSingleUser, fixture.Id, terminal.NoEffect.OperationId).Payload));
            Assert.AreEqual("recovery-reservation-not-applied", cold.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser,
                fixture.Id, review, true, cold.Canonical).Failure!.Code);
            Assert.IsNotNull(cold.Play.ReviewNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id,
                review.Recovery.Command.Request, cold.Canonical).Failure);
            Assert.AreEqual(Sr5RecoveryOutcome.Conflict, cold.Workspace.ExecuteNaturalRecovery(cold.Owners, cold.Lease,
                terminal.Intent.Command, fixture.Context.Resolver, default).Outcome, "The canonical API cannot replay the consumed ID either.");
            var frame = cold.Play.GetCharacterProjection(OwnerScope.LocalSingleUser, fixture.Id);
            Assert.IsNull(frame.Failure, frame.Failure?.Code);
            Assert.AreEqual(review.Condition.Current, frame.Payload!.Overlay.Play!.Condition5412!.Current);
            var next = cold.Review(fixture.Request());
            Assert.IsNull(cold.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, next, true, cold.Canonical).Failure);
        }
        var reopened = fixture.Stored();
        Assert.AreEqual(2, reopened.Count);
        Assert.AreEqual(2L, reopened[1].Ordinal);
        Assert.IsNotNull(reopened[1].Receipt);
        Assert.AreEqual(intent, File.ReadAllText(fixture.IntentPath));
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow("journal-temp")]
    [DataRow("workspace-temp")]
    [DataRow("archive-temp")]
    [DataRow("rule-publication")]
    [DataRow("preimage")]
    [DataRow("bytes")]
    [DataRow("timestamp")]
    [DataRow("slot")]
    [DataRow("legacy-plan")]
    [DataRow("mismatched-plan")]
    [DataRow("owner")]
    [DataRow("operation")]
    [DataRow("session")]
    public void Interrupted_reserve_refuses_missing_mismatched_or_uncertain_evidence(string fault)
    {
        using var fixture = new ReservationResolutionFixture();
        var review = fixture.InterruptReserve();
        string? retained = null;
        switch (fault)
        {
            case "journal-temp": retained = Path.Combine(Path.GetDirectoryName(fixture.IntentPath)!, ".pending-retained.tmp"); break;
            case "workspace-temp": retained = fixture.RunnerPath + ".tmp.retained"; break;
            case "archive-temp": retained = fixture.ArchivePath + ".tmp.retained"; break;
            case "rule-publication":
                string branch = Path.Combine(Path.GetDirectoryName(fixture.RunnerPath)!, ".rule-update-branches", fixture.Id);
                Directory.CreateDirectory(branch); retained = Path.Combine(branch, "unresolved.pending"); break;
            case "preimage":
                var record = JsonNode.Parse(File.ReadAllText(fixture.RunnerPath))!.AsObject();
                record["SavedRevision"] = record["SavedRevision"]!.GetValue<long>() + 1;
                File.WriteAllText(fixture.RunnerPath, record.ToJsonString()); break;
            case "slot": File.WriteAllText(fixture.RunnerPath + ".slot", Guid.NewGuid().ToString("N")); break;
            case "bytes": File.AppendAllText(fixture.RunnerPath, " "); break;
            case "timestamp": File.SetLastWriteTimeUtc(fixture.RunnerPath, File.GetLastWriteTimeUtc(fixture.RunnerPath).AddSeconds(2)); break;
            case "legacy-plan": fixture.AlterPlan(plan => plan with { OriginalRecordDigest = null }); break;
            case "mismatched-plan": fixture.AlterPlan(plan => plan with { OriginalRecordDigest = "sha256:" + new string('a', 64) }); break;
        }
        if (retained is not null) File.WriteAllText(retained, "unresolved publication evidence");
        string runner = File.ReadAllText(fixture.RunnerPath), archive = File.ReadAllText(fixture.ArchivePath);
        string journal = fixture.JournalBytes();
        using (var cold = fixture.Open())
        {
            if (fault == "owner") cold.Owners.Generation++;
            var result = cold.Play.ResolveInterruptedNaturalRecoveryReservation(OwnerScope.LocalSingleUser,
                fault == "session" ? "unrelated-runner" : fixture.Id,
                fault == "operation" ? Guid.NewGuid() : review.Recovery.Command.Request.OperationId, review, cold.Canonical);
            Assert.IsNotNull(result.Failure, fault);
        }
        Assert.IsNull(fixture.Stored().Single().NoEffect);
        Assert.AreEqual(runner, File.ReadAllText(fixture.RunnerPath));
        Assert.AreEqual(archive, File.ReadAllText(fixture.ArchivePath));
        Assert.AreEqual(journal, fixture.JournalBytes());
        if (retained is not null) Assert.AreEqual("unresolved publication evidence", File.ReadAllText(retained));
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow("before-journal")]
    [DataRow("after-journal")]
    [DataRow("before-archive")]
    [DataRow("after-archive")]
    public void No_effect_resolution_recovers_publication_faults_without_replacing_runner_or_intent(string fault)
    {
        using var fixture = new ReservationResolutionFixture();
        var review = fixture.InterruptReserve();
        string runner = File.ReadAllText(fixture.RunnerPath), intent = File.ReadAllText(fixture.IntentPath);
        if (fault.EndsWith("archive", StringComparison.Ordinal))
            fixture.Fault.Arm(fixture.ArchivePath, fault == "before-archive"
                ? FileWorkspaceStoreFaultStage.AfterTempFileFlushed : FileWorkspaceStoreFaultStage.AfterTargetReplaced);
        using (var interrupted = fixture.Open(fault)) Assert.IsNotNull(interrupted.Resolve(review).Failure);
        Assert.AreEqual(fault != "before-journal", fixture.Stored().Single().NoEffect is not null);
        using (var cold = fixture.Open())
        {
            var result = cold.Resolve(review);
            Assert.IsNull(result.Failure, result.Failure?.Code);
            Assert.AreEqual(Digest(result.Payload), Digest(cold.Resolve(review).Payload));
            Assert.IsNull(cold.Play.GetCharacterProjection(OwnerScope.LocalSingleUser, fixture.Id).Failure);
        }
        Assert.AreEqual(1, fixture.Stored().Count);
        Assert.AreEqual(intent, File.ReadAllText(fixture.IntentPath));
        Assert.AreEqual(runner, File.ReadAllText(fixture.RunnerPath));
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void No_effect_retry_rechecks_canonical_evidence_even_after_archive_acknowledgement(bool acknowledged)
    {
        foreach (string fault in new[] { "postimage", "later-operation", "slot", "incarnation", "restored", "history", "unsaved", "rollback" })
        {
            using var fixture = new ReservationResolutionFixture();
            var review = fixture.InterruptReserve();
            using (var interrupted = fixture.Open(acknowledged ? null : "after-journal"))
            {
                var result = interrupted.Resolve(review);
                Assert.AreEqual(acknowledged, result.Failure is null);
            }
            Assert.IsNotNull(fixture.Stored().Single().NoEffect);
            fixture.ConflictCanonical(fault);
            string runner = File.ReadAllText(fixture.RunnerPath), archive = File.ReadAllText(fixture.ArchivePath);
            string journal = fixture.JournalBytes(), slot = File.ReadAllText(fixture.RunnerPath + ".slot");
            using (var cold = fixture.Open()) Assert.IsNotNull(cold.Resolve(review).Failure, fault);
            Assert.AreEqual(runner, File.ReadAllText(fixture.RunnerPath), fault);
            Assert.AreEqual(archive, File.ReadAllText(fixture.ArchivePath), fault);
            Assert.AreEqual(journal, fixture.JournalBytes(), fault);
            Assert.AreEqual(slot, File.ReadAllText(fixture.RunnerPath + ".slot"), fault);
            Assert.AreEqual(0, fixture.Dice);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void No_effect_retry_allows_later_local_work_in_the_reviewed_lineage(bool advanceRevision)
    {
        using var fixture = new ReservationResolutionFixture();
        var review = fixture.InterruptReserve();
        using (var live = fixture.Open())
        {
            Assert.IsNull(live.Resolve(review).Failure);
            var later = live.Review(fixture.Request());
            Assert.AreEqual(review.Recovery.Command.WorkspaceRevision, later.Recovery.Command.WorkspaceRevision);
            Assert.IsNull(live.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, later, true, live.Canonical).Failure);
            if (advanceRevision)
            {
                var cancel = live.Review(later.Recovery.Command.Request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Cancel });
                Assert.IsNull(live.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, cancel, true, live.Canonical).Failure);
            }
        }
        // Retain the later plan while representing the missing original archive acknowledgement.
        fixture.AlterPlan(plan => plan with { NoEffect = null });
        string runner = File.ReadAllText(fixture.RunnerPath), journal = fixture.JournalBytes();
        using (var cold = fixture.Open())
        {
            var result = cold.Resolve(review);
            Assert.IsNull(result.Failure, result.Failure?.Code);
            Assert.AreEqual(Digest(result.Payload), Digest(cold.Resolve(review).Payload));
        }
        Assert.AreEqual(runner, File.ReadAllText(fixture.RunnerPath));
        Assert.AreEqual(journal, fixture.JournalBytes());
        Assert.AreEqual(advanceRevision ? 3 : 2, fixture.Stored().Count);
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    public void No_effect_retry_consumes_only_the_exact_retained_archive_acknowledgement_after_restart()
    {
        using var fixture = new ReservationResolutionFixture();
        var review = fixture.InterruptReserve();
        string retained = fixture.RetainAcknowledgementTemporary(review);
        byte[] expected = File.ReadAllBytes(retained);
        string runner = File.ReadAllText(fixture.RunnerPath), journal = fixture.JournalBytes();
        using (var cold = fixture.Open())
        {
            var result = cold.Resolve(review);
            Assert.IsNull(result.Failure, result.Failure?.Code);
            Assert.AreEqual(Digest(result.Payload), Digest(cold.Resolve(review).Payload));
            Assert.AreEqual("recovery-reservation-not-applied", cold.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser,
                fixture.Id, review, true, cold.Canonical).Failure!.Code);
        }
        Assert.IsFalse(File.Exists(retained));
        CollectionAssert.AreEqual(expected, File.ReadAllBytes(fixture.ArchivePath));
        Assert.AreEqual(runner, File.ReadAllText(fixture.RunnerPath));
        Assert.AreEqual(journal, fixture.JournalBytes());
        Assert.AreEqual(1, fixture.Stored().Count);
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow("bytes")]
    [DataRow("trailing-bytes")]
    [DataRow("identity")]
    [DataRow("name")]
    [DataRow("permissions")]
    [DataRow("duplicate")]
    [DataRow("workspace-temp")]
    [DataRow("slot-temp")]
    [DataRow("rule-publication")]
    [DataRow("canonical-postimage")]
    [DataRow("canonical-ack")]
    [DataRow("journal-missing")]
    [DataRow("journal-receipt")]
    [DataRow("link")]
    [DataRow("directory")]
    public void No_effect_retry_preserves_retained_archive_bytes_when_evidence_conflicts(string fault)
    {
        if (OperatingSystem.IsWindows() && fault is ("permissions" or "link"))
            Assert.Inconclusive("Unix permission and symbolic-link cases require Unix.");
        using var fixture = new ReservationResolutionFixture();
        var review = fixture.InterruptReserve();
        string retained = fixture.RetainAcknowledgementTemporary(review);
        string? other = null;
        switch (fault)
        {
            case "bytes": File.WriteAllText(retained, "unrelated archive publication"); break;
            case "trailing-bytes": File.AppendAllText(retained, " "); break;
            case "identity":
                var value = JsonNode.Parse(File.ReadAllText(retained))!.AsObject();
                value["Entries"]![0]!["NoEffect"]!["OperationId"] = Guid.NewGuid().ToString();
                File.WriteAllText(retained, value.ToJsonString()); break;
            case "name":
                string renamed = fixture.ArchivePath + ".tmp.unrelated";
                File.Move(retained, renamed); retained = renamed; break;
            case "permissions":
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(retained, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
                break;
            case "duplicate": other = fixture.ArchivePath + ".tmp." + Guid.NewGuid().ToString("N"); break;
            case "workspace-temp": other = fixture.RunnerPath + ".tmp." + Guid.NewGuid().ToString("N"); break;
            case "slot-temp": other = fixture.RunnerPath + ".slot.tmp." + Guid.NewGuid().ToString("N"); break;
            case "rule-publication":
                string branch = Path.Combine(Path.GetDirectoryName(fixture.RunnerPath)!, ".rule-update-branches", fixture.Id);
                Directory.CreateDirectory(branch); other = Path.Combine(branch, "unresolved.pending"); break;
            case "canonical-postimage": fixture.ConflictCanonical("postimage"); break;
            case "canonical-ack": File.WriteAllBytes(fixture.ArchivePath, File.ReadAllBytes(retained)); break;
            case "journal-missing":
                File.Delete(fixture.IntentPath.Replace(".recovery-intent.json", ".recovery-no-effect.json", StringComparison.Ordinal)); break;
            case "journal-receipt":
                var receipt = JsonNode.Parse(File.ReadAllText(fixture.ArchivePath))!["Entries"]![0]!["Receipt"]!
                    .Deserialize<SessionNaturalRecoveryReceipt>(Json)!;
                File.WriteAllText(fixture.IntentPath.Replace(".recovery-intent.json", ".recovery-ack.json", StringComparison.Ordinal),
                    JsonSerializer.Serialize(new { Schema = "chummer.session.local-journal/v1", Digest = Digest(receipt), Payload = receipt }, Json)); break;
            case "link":
                other = Path.Combine(Path.GetDirectoryName(retained)!, "acknowledgement-evidence.bin"); File.Move(retained, other);
                File.CreateSymbolicLink(retained, other); break;
            case "directory":
                File.Delete(retained); Directory.CreateDirectory(retained);
                other = Path.Combine(retained, "evidence"); break;
        }
        if (other is not null && fault != "link")
            File.WriteAllBytes(other, fault == "duplicate" ? File.ReadAllBytes(retained) : new byte[] { 1, 2, 3 });
        byte[]? retainedBytes = Directory.Exists(retained) ? null : File.ReadAllBytes(retained);
        byte[]? otherBytes = other is null ? null : File.ReadAllBytes(other);
        string runner = File.ReadAllText(fixture.RunnerPath), archive = File.ReadAllText(fixture.ArchivePath);
        string journal = fixture.JournalBytes();
        using (var cold = fixture.Open())
        {
            Assert.IsNotNull(cold.Resolve(review).Failure, fault);
            Assert.IsNotNull(cold.Resolve(review).Failure, "Retry must not clean up conflicting evidence: " + fault);
        }
        Assert.AreEqual(runner, File.ReadAllText(fixture.RunnerPath));
        Assert.AreEqual(archive, File.ReadAllText(fixture.ArchivePath));
        Assert.AreEqual(journal, fixture.JournalBytes());
        if (retainedBytes is not null) CollectionAssert.AreEqual(retainedBytes, File.ReadAllBytes(retained));
        else Assert.IsTrue(Directory.Exists(retained));
        if (otherBytes is not null) CollectionAssert.AreEqual(otherBytes, File.ReadAllBytes(other!));
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    public void Retrying_no_effect_acknowledgement_does_not_complete_an_unrelated_pending_play_write()
    {
        using var fixture = new ReservationResolutionFixture();
        var review = fixture.InterruptReserve();
        using (var interrupted = fixture.Open("after-journal")) Assert.IsNotNull(interrupted.Resolve(review).Failure);
        var version = review.Canonical.Authority.Binding.Version;
        var events = new[] { new SessionEventEnvelope("other-event", review.OverlayId, version, "device",
            OwnerScope.LocalSingleUser.NormalizedValue, 1, SessionEventTypes.ResourceSpend,
            new Dictionary<string, RulesetCapabilityValue> { ["tracker"] = new("string", StringValue: "edge"),
                ["amount"] = new("integer", IntegerValue: 1) }, DateTimeOffset.UtcNow) };
        fixture.Journal().Execute(OwnerScope.LocalSingleUser, fixture.Id, tx => tx.Prepare(new("other-pending",
            OperationDigest("apply", review.OverlayId, version, events, null), "apply", review.OverlayId, version, events, null, DateTimeOffset.UtcNow)));
        using (var cold = fixture.Open())
        {
            Assert.IsNull(cold.Resolve(review).Failure);
            Assert.AreEqual("pending-operation-requires-recovery",
                cold.Play.GetCharacterProjection(OwnerScope.LocalSingleUser, fixture.Id).Failure!.Code);
        }
        Assert.IsNull(fixture.Journal().Inspect(OwnerScope.LocalSingleUser, fixture.Id, reader => reader!.ReadOperations().Single()).Result);
    }

    [TestMethod]
    public void Committed_reserve_keeps_receipt_recovery_and_cannot_be_resolved_as_no_effect()
    {
        using var fixture = new ReservationResolutionFixture();
        SessionNaturalRecoveryReview review;
        using (var live = fixture.Open())
        {
            review = live.Review(fixture.Request());
            fixture.Fault.Arm(fixture.RunnerPath, FileWorkspaceStoreFaultStage.AfterTargetReplaced);
            Assert.IsNull(live.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, review, true, live.Canonical).Failure);
        }
        string runner = File.ReadAllText(fixture.RunnerPath), journal = fixture.JournalBytes();
        using (var cold = fixture.Open())
        {
            Assert.IsNotNull(cold.Resolve(review).Failure);
            Assert.IsNull(cold.Play.RecoverNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id,
                review.Recovery.Command.Request.OperationId, cold.Canonical).Failure);
        }
        Assert.AreEqual(runner, File.ReadAllText(fixture.RunnerPath));
        Assert.AreEqual(journal, fixture.JournalBytes());
        Assert.IsNull(fixture.Stored().Single().NoEffect);
    }

    [TestMethod]
    [DataRow("ack")]
    [DataRow("fence")]
    public void No_effect_resolution_refuses_any_existing_receipt_or_fence_evidence(string suffix)
    {
        using var fixture = new ReservationResolutionFixture();
        var review = fixture.InterruptReserve();
        var receipt = JsonNode.Parse(File.ReadAllText(fixture.ArchivePath))!["Entries"]![0]!["Receipt"]!
            .Deserialize<SessionNaturalRecoveryReceipt>(Json)!;
        File.WriteAllText(fixture.IntentPath.Replace(".recovery-intent.json", ".recovery-" + suffix + ".json", StringComparison.Ordinal),
            JsonSerializer.Serialize(new { Schema = "chummer.session.local-journal/v1", Digest = Digest(receipt), Payload = receipt }, Json));
        string runner = File.ReadAllText(fixture.RunnerPath), journal = fixture.JournalBytes();
        using (var cold = fixture.Open()) Assert.IsNotNull(cold.Resolve(review).Failure);
        Assert.AreEqual(runner, File.ReadAllText(fixture.RunnerPath));
        Assert.AreEqual(journal, fixture.JournalBytes());
        Assert.IsFalse(File.Exists(fixture.IntentPath.Replace(".recovery-intent.json", ".recovery-no-effect.json", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow(Sr5RecoveryAction.Start)]
    [DataRow(Sr5RecoveryAction.Cancel)]
    public void Interrupted_non_reserve_actions_remain_fenced(Sr5RecoveryAction action)
    {
        using var fixture = new ReservationResolutionFixture();
        SessionNaturalRecoveryReview review;
        using (var live = fixture.Open())
        {
            var request = fixture.Request();
            var reserve = live.Review(request);
            Assert.IsNull(live.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, reserve, true, live.Canonical).Failure);
            review = live.Review(request with { OperationId = Guid.NewGuid(), Action = action });
            fixture.Fault.Arm(fixture.RunnerPath, FileWorkspaceStoreFaultStage.AfterTempFileFlushed);
            Assert.IsNotNull(live.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, review, true, live.Canonical).Failure);
        }
        string runner = File.ReadAllText(fixture.RunnerPath), journal = fixture.JournalBytes();
        using (var cold = fixture.Open())
        {
            Assert.AreEqual("recovery-reservation-required", cold.Resolve(review).Failure!.Code);
            Assert.IsNotNull(cold.Play.GetCharacterProjection(OwnerScope.LocalSingleUser, fixture.Id).Failure);
        }
        Assert.AreEqual(runner, File.ReadAllText(fixture.RunnerPath));
        Assert.AreEqual(journal, fixture.JournalBytes());
        Assert.IsFalse(fixture.Stored().Last().IsTerminal);
    }

    private sealed class ReviewOwnerProbe(ReadbackOwners1414 inner) : IOwnerContextLeaseAccessor
    {
        internal int CapturesAfterProjection { get; private set; } = -1;
        internal int? ExpireAt { get; set; }
        internal void AfterProjection() => CapturesAfterProjection = 0;
        public OwnerScope Current => inner.Current;
        public OwnerContextStamp Capture()
        {
            if (CapturesAfterProjection >= 0 && ++CapturesAfterProjection == ExpireAt)
                inner.Generation++;
            return inner.Capture();
        }
        public bool TryAcquire(OwnerContextStamp expected,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IOwnerContextLease? lease)
            => inner.TryAcquire(expected, out lease);
    }

    private sealed class ReservationResolutionFixture : IDisposable
    {
        internal readonly CharacterCreationFinalizationServiceTests.ReadyContext Context;
        internal ReservationResolutionFixture(bool stun = false, bool native = false, int stunDamage = 3)
        {
            Context = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true,
                beforeDrafts: xml =>
                {
                    if (native)
                        xml.SetElementValue(CharacterCreationLifestyleMechanicsRules.CapabilityElement,
                            CharacterCreationLifestyleMechanicsRules.Capability);
                    xml.SetElementValue("physicalcmfilled", "3");
                    xml.SetElementValue("stuncmfilled", stun ? stunDamage : 0);
                    // March 21, 2078 is Monday of week 12. The reservation must
                    // fall within a saved week before an interrupted write is possible.
                    xml.Add(new XElement("calendar", new XElement("week",
                        new XElement("guid", "fea3c680-d3c0-4696-9aa4-68fedbdfad83"),
                        new XElement("year", 2078), new XElement("week", 12),
                        new XElement("notes", ""), new XElement("notesColor", CharacterCareerCalendarRules.DefaultNotesColor))));
                });
            InitialEdgeTests.Finalize(Context);
            if (native)
            {
                var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
                var store = FileWorkspaceStore.CreateWithRetainedRuleSources(Context.Directory, Context.Queries);
                var bridge = new WorkspaceRoamingRuleEnvironmentBridge(store, owners, Context.Resolver, Context.Queries);
                using var exported = bridge.Export(owners.Capture(), Context.WorkspaceId);
                using var review = bridge.ReviewLocalCapture(owners.Capture(), exported);
                Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome);
                Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied,
                    bridge.ConfirmLocalCapture(review).Outcome);
            }
        }
        internal readonly ReservationPublicationFault Fault = new();
        private byte[] plannedRunner = [];
        internal int Dice;
        private int generation;
        internal string Id => Context.WorkspaceId.Value;
        internal string RunnerPath => Directory.EnumerateFiles(Context.Directory, Id + ".json", SearchOption.AllDirectories).Single();
        internal string IntentPath => Directory.EnumerateFiles(Context.Directory, "000001.recovery-intent.json", SearchOption.AllDirectories).Single();
        internal string JournalScope => Path.GetDirectoryName(Directory.EnumerateFiles(Context.Directory,
            "origin.json", SearchOption.AllDirectories).Single())!;
        internal string ArchivePath => RunnerPath + ".recovery-continuations.v1.json";
        internal FileSessionLedgerStore Journal() => new(Context.Directory);
        internal IReadOnlyList<SessionNaturalRecoveryStored> Stored() => Journal().Inspect(OwnerScope.LocalSingleUser, Id, r => r!.ReadNaturalRecoveries());
        internal Sr5RecoveryRequest Request(CharacterSr5HealingTrack track = CharacterSr5HealingTrack.Physical) => new(Context.WorkspaceId, Guid.NewGuid(), Guid.NewGuid(),
            Sr5RecoveryAction.Reserve, track,
            new DateTimeOffset(2078, 3, 21, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2078, 3, 21, 0, 0, 0, TimeSpan.Zero));
        internal ReservationSession Open(string? fault = null) => new(this, ++generation, fault);
        internal SessionNaturalRecoveryReview InterruptReserve(int priorTerminalCount = 0)
        {
            using var live = Open();
            var review = live.Review(Request());
            Fault.Arm(RunnerPath, FileWorkspaceStoreFaultStage.AfterTempFileFlushed);
            Assert.IsNotNull(live.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, Id, review, true, live.Canonical).Failure);
            Assert.IsTrue(Fault.Fired, "The fault must follow the actual plan and journal intent publication.");
            plannedRunner = Fault.TemporaryBytes!;
            Assert.IsTrue(File.Exists(ArchivePath));
            var stored = Stored();
            Assert.HasCount(priorTerminalCount + 1, stored);
            var pending = stored.Single(row => !row.IsTerminal);
            Assert.AreEqual(review.Digest, pending.Intent.Review.Digest);
            Assert.AreEqual(stored[^1].Ordinal, pending.Ordinal);
            return review;
        }
        internal string RetainAcknowledgementTemporary(SessionNaturalRecoveryReview review)
        {
            Fault.Arm(ArchivePath, FileWorkspaceStoreFaultStage.AfterTempFileFlushed);
            using (var interrupted = Open()) Assert.IsNotNull(interrupted.Resolve(review).Failure);
            Assert.IsTrue(Fault.Fired);
            Assert.IsNotNull(Stored().Single().NoEffect);
            Assert.IsNull(JsonNode.Parse(File.ReadAllText(ArchivePath))!["Entries"]![0]!["NoEffect"]);
            // The injected exception runs cleanup; restore the actual flushed bytes and name
            // to model a process exit before finally. A fresh store must handle real disk evidence.
            string path = Fault.TemporaryPath!;
            Assert.IsFalse(File.Exists(path));
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(Fault.TemporaryBytes!); stream.Flush(flushToDisk: true);
            }
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            CollectionAssert.AreEqual(Fault.TemporaryBytes!, File.ReadAllBytes(path));
            return path;
        }
        internal void ConflictCanonical(string fault)
        {
            if (fault == "slot") { File.WriteAllText(RunnerPath + ".slot", Guid.NewGuid().ToString("N")); return; }
            if (fault == "postimage") { File.WriteAllBytes(RunnerPath, plannedRunner); return; }
            var record = JsonNode.Parse(fault == "later-operation" ? plannedRunner : File.ReadAllBytes(RunnerPath))!.AsObject();
            long revision = record["ContentRevision"]!.GetValue<long>();
            switch (fault)
            {
                case "later-operation": record["ContentRevision"] = revision + 1; record["SavedRevision"] = revision + 1; break;
                case "incarnation": record["LocalHistory"]!["IncarnationId"] = Guid.NewGuid().ToString("N"); break;
                case "restored":
                    record["ContentRevision"] = revision + 1; record["SavedRevision"] = revision + 1;
                    record["LocalHistory"]!["ImportedThroughRevision"] = revision + 1;
                    record["LocalHistory"]!["ImportedSnapshotDigest"] = "sha256:" + new string('a', 64); break;
                case "history":
                    record["ContentRevision"] = revision + 1; record["SavedRevision"] = revision + 1;
                    record["AuxiliaryState"]!["Sr5NaturalRecovery"] = new JsonObject { ["Operations"] = new JsonArray() }; break;
                case "unsaved": record["SavedRevision"] = revision - 1; break;
                case "rollback": record["ContentRevision"] = revision - 1; record["SavedRevision"] = revision - 1; break;
            }
            File.WriteAllText(RunnerPath, record.ToJsonString());
        }
        internal string JournalBytes() => string.Join("|", Directory.EnumerateFiles(Path.GetDirectoryName(IntentPath)!)
            .Order(StringComparer.Ordinal).Select(p => p + ":" + Convert.ToBase64String(File.ReadAllBytes(p))));
        internal string PersistedBytes() => string.Join("|", Directory.EnumerateFiles(Context.Directory, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(p => p + ":" + Convert.ToBase64String(File.ReadAllBytes(p))));
        // Preserve the typed receipt encoding when resealing a modified archive.
        // A JsonNode round trip can re-escape values inside unrelated receipts.
        internal sealed record StoredPlan(SessionNaturalRecoveryReceipt Receipt, string RecordDigest)
        {
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
            public bool JournalAcknowledged { get; init; }
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string? OriginalRecordDigest { get; init; }
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public SessionNaturalRecoveryNoEffect? NoEffect { get; init; }
        }
        private sealed record StoredArchive(int Schema, StoredPlan[] Entries, string Digest);

        internal void AlterPlan(Func<StoredPlan, StoredPlan> change)
        {
            var archive = JsonSerializer.Deserialize<StoredArchive>(File.ReadAllBytes(ArchivePath), Json)!;
            var unsigned = archive with { Digest = "" };
            Assert.AreEqual(archive.Digest, Digest(unsigned), "Fixture must match the original archive encoding.");
            unsigned.Entries[0] = change(unsigned.Entries[0]);
            var changed = unsigned with { Digest = Digest(unsigned) };
            File.WriteAllBytes(ArchivePath, JsonSerializer.SerializeToUtf8Bytes(changed, Json));
        }
        public void Dispose() => Context.Dispose();
    }

    private sealed class ReservationSession : IDisposable
    {
        private readonly ReservationResolutionFixture fixture;
        internal readonly ReadbackOwners1414 Owners;
        internal readonly IOwnerContextLease Lease;
        internal readonly FileWorkspaceStore Workspace;
        internal readonly DurableSessionPlayService Play;
        internal readonly WorkspaceSessionNaturalRecoveryStore Canonical;
        internal ReservationSession(ReservationResolutionFixture fixture, int generation, string? fault)
        {
            this.fixture = fixture;
            Owners = new() { Generation = generation };
            var stamp = Owners.Capture(); Assert.IsTrue(Owners.TryAcquire(stamp, out var lease)); Lease = lease!;
            Workspace = FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(fixture.Context.Directory,
                fixture.Context.Queries, fixture.Fault, () => { fixture.Dice++; return 4; });
            var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(), new ReadbackProfiles1601(),
                fixture.Context.Resolver, new WorkspaceSessionPlaySource(Workspace, fixture.Context.Resolver));
            ISessionPlayStore journal = fixture.Journal();
            if (fault is "before-journal" or "after-journal" or "lose-roll-ack" or "lose-recovery-ack") journal = new ReservationJournalFault(journal, fault);
            Play = new DurableSessionPlayService(journal, resolver).WithOwnerLease(Owners, stamp, Lease);
            Canonical = new(Workspace, resolver, fixture.Context.Resolver, Owners, stamp, Lease);
        }
        internal SessionNaturalRecoveryReview Review(Sr5RecoveryRequest request)
        {
            var review = Play.ReviewNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, request, Canonical);
            Assert.IsNull(review.Failure, review.Failure?.Code); return review.Payload!;
        }
        internal SessionApiResult<SessionNaturalRecoveryNoEffect> Resolve(SessionNaturalRecoveryReview review)
            => Play.ResolveInterruptedNaturalRecoveryReservation(OwnerScope.LocalSingleUser, fixture.Id,
                review.Recovery.Command.Request.OperationId, review, Canonical);
        internal SessionApiResult<SessionNaturalRecoveryAbsence> InspectAbsence(SessionNaturalRecoveryReview review)
            => Play.InspectUncommittedNaturalRecoveryReservation(OwnerScope.LocalSingleUser, fixture.Id, review, Canonical);
        public void Dispose() => Lease.Dispose();
    }

    private sealed class ReservationPublicationFault : IFileWorkspaceStoreFaultInjector
    {
        private string? target;
        private FileWorkspaceStoreFaultStage stage;
        internal bool Fired;
        internal string? TemporaryPath;
        internal byte[]? TemporaryBytes;
        internal void Arm(string path, FileWorkspaceStoreFaultStage at)
        { target = path; stage = at; Fired = false; TemporaryPath = null; TemporaryBytes = null; }
        public void OnStage(FileWorkspaceStoreFaultStage at, string targetPath, string tempPath)
        {
            if (at != stage || targetPath != target) return;
            TemporaryPath = tempPath;
            TemporaryBytes = File.Exists(tempPath) ? File.ReadAllBytes(tempPath) : null;
            target = null; Fired = true; throw new IOException("Interrupted recovery publication.");
        }
    }

    // Observe only the production Execute call, excluding review, setup and recovery.
    // Attribute imports to their actual retained admission rather than a global count.
    private sealed class ReservationPreparationProbe(WorkspaceSessionNaturalRecoveryStore inner)
        : ISessionNaturalRecoveryStore, ISessionNaturalRecoveryAcknowledgementStore, ISessionNaturalRecoveryNoEffectStore
    {
        internal readonly List<int> Imports = [];
        internal int Executions;
        internal Action? BeforeNestedRead;
        internal Action? AtFirstRevalidation;
        public SessionNaturalRecoveryCanonicalReview Review(OwnerScope owner, string id, Sr5RecoveryRequest request)
            => inner.Review(owner, id, request);
        public Sr5RecoveryResult Lookup(OwnerScope owner, string id, Guid operationId, string digest)
            => inner.Lookup(owner, id, operationId, digest);
        public SessionNaturalRecoveryReceipt ReadCommitted(OwnerScope owner, string id, SessionNaturalRecoveryIntent intent, Sr5RecoveryOperation operation)
            => inner.ReadCommitted(owner, id, intent, operation);
        public void ConfirmAcknowledgement(OwnerScope owner, string id, SessionNaturalRecoveryAcknowledgement acknowledgement)
            => inner.ConfirmAcknowledgement(owner, id, acknowledgement);
        public SessionNaturalRecoveryCanonicalReview InspectUncommittedReservation(OwnerScope owner, string id, Sr5RecoveryCommand command)
            => inner.InspectUncommittedReservation(owner, id, command);
        public void ResolveUncommittedReservation(OwnerScope owner, string id, SessionNaturalRecoveryNoEffectCommit resolution)
            => inner.ResolveUncommittedReservation(owner, id, resolution);
        public void Execute(OwnerScope owner, string id, SessionNaturalRecoveryCommit commit, System.Threading.CancellationToken token)
        {
            Executions++;
            int thread = Environment.CurrentManagedThreadId, revalidations = 0;
            var admissions = new Dictionary<Activity, int>();
            using var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity =>
                {
                    if (Environment.CurrentManagedThreadId != thread) return;
                    if (activity.OperationName == "record-rule-sources")
                    {
                        admissions.Add(activity, Imports.Count);
                        Imports.Add(0);
                        if (Imports.Count == 2) BeforeNestedRead?.Invoke();
                    }
                    if (activity.OperationName == "record-capture-import")
                        for (var parent = activity.Parent; parent is not null; parent = parent.Parent)
                            if (admissions.TryGetValue(parent, out int index)) { Imports[index]++; break; }
                    if (activity.OperationName == "retained-read-revalidation" && ++revalidations == 1)
                        AtFirstRevalidation?.Invoke();
                }
            };
            ActivitySource.AddActivityListener(listener);
            inner.Execute(owner, id, commit, token);
        }
    }

    private sealed class ReservationSplitReadStore(ISessionNaturalRecoveryStore inner) : ISessionNaturalRecoveryStore
    {
        internal int Reads;
        public SessionNaturalRecoveryCanonicalReview Review(OwnerScope owner, string id, Sr5RecoveryRequest request)
        { Reads++; return inner.Review(owner, id, request); }
        public Sr5RecoveryResult Lookup(OwnerScope owner, string id, Guid operationId, string digest)
        { Reads++; return inner.Lookup(owner, id, operationId, digest); }
        public SessionNaturalRecoveryReceipt ReadCommitted(OwnerScope owner, string id, SessionNaturalRecoveryIntent intent, Sr5RecoveryOperation operation)
            => throw new AssertFailedException("Absence inspection cannot recover a receipt.");
        public void Execute(OwnerScope owner, string id, SessionNaturalRecoveryCommit commit, System.Threading.CancellationToken token)
            => throw new AssertFailedException("Absence inspection cannot execute a reservation.");
    }

    private sealed class ReservationJournalFault(ISessionPlayStore inner, string fault) : ISessionPlayStore
    {
        public T Execute<T>(OwnerScope owner, string id, Func<ISessionPlayTransaction, T> action)
            => inner.Execute(owner, id, tx => action(new Transaction(tx, fault)));
        public T Inspect<T>(OwnerScope owner, string id, Func<ISessionPlayReader?, T> action) => inner.Inspect(owner, id, action);
        private sealed class Transaction(ISessionPlayTransaction inner, string fault) : ISessionPlayTransaction
        {
            public bool CanProveNoWriteAttempted => inner.CanProveNoWriteAttempted;
            public SessionPlayOrigin? ReadOrigin() => inner.ReadOrigin();
            public IReadOnlyList<SessionPlayStoredOperation> ReadOperations() => inner.ReadOperations();
            public IReadOnlyList<SessionConditionTransferStored> ReadConditionTransfers() => inner.ReadConditionTransfers();
            public IReadOnlyList<SessionNaturalRecoveryStored> ReadNaturalRecoveries() => inner.ReadNaturalRecoveries();
            public IReadOnlyList<SessionCalendarContinuation> ReadCalendarContinuations() => inner.ReadCalendarContinuations();
            public IReadOnlyList<SessionFocusContinuationStored7490> ReadFocusContinuations7490() => inner.ReadFocusContinuations7490();
            public void CreateOrigin(SessionPlayOrigin origin) => inner.CreateOrigin(origin);
            public SessionPlayStoredOperation Prepare(SessionPlayOperation intent) => inner.Prepare(intent);
            public void Complete(SessionPlayStoredOperation operation, SessionPlayOperationResult result) => inner.Complete(operation, result);
            public void ValidateNaturalRecovery(SessionNaturalRecoveryIntent intent)
                => inner.ValidateNaturalRecovery(intent);
            public SessionNaturalRecoveryStored PrepareNaturalRecovery(SessionNaturalRecoveryIntent intent)
                => inner.PrepareNaturalRecovery(intent);
            public void AcknowledgeNaturalRecovery(SessionNaturalRecoveryStored original, SessionNaturalRecoveryReceipt receipt)
            {
                if (fault == "lose-recovery-ack" || (fault == "lose-roll-ack" && receipt.Operation.Activity.Phase == Sr5RecoveryPhase.Rolled))
                    throw new IOException("After the workspace recovery was committed, before the journal acknowledgement.");
                inner.AcknowledgeNaturalRecovery(original, receipt);
            }
            public void ResolveNaturalRecoveryNoEffect(SessionNaturalRecoveryStored original, SessionNaturalRecoveryNoEffect result)
            {
                if (fault == "before-journal") throw new IOException("Before terminal journal publication.");
                inner.ResolveNaturalRecoveryNoEffect(original, result);
                throw new IOException("After terminal journal publication.");
            }
        }
    }
}
