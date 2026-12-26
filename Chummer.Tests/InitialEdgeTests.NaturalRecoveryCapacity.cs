using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    [TestMethod]
    public void Recovery_journal_refuses_reserve_at_the_old_ack_only_boundary()
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        using var live = fixture.Open();
        var review = live.Review(fixture.Request());
        var intent = CapacityIntent(review);
        int intentBytes = CapacityRecord(intent).Length;
        Assert.AreEqual(intentBytes - JsonSerializer.SerializeToUtf8Bytes(intent, SessionPlayEncoding.Json).Length,
            FileSessionLedgerStore.MaximumRecoveryIntentRecordBytes - FileSessionLedgerStore.MaximumRecoveryIntentPayloadBytes,
            "Future intent bounds must include the same envelope as actual admission.");
        long boundary = SessionPlayLimits.MaxCharacterBytes - SessionPlayLimits.MaxRecordBytes - intentBytes;
        FillRecoveryJournal(fixture, boundary);
        var files = Directory.GetFiles(fixture.JournalScope);

        Assert.ThrowsExactly<SessionPlayException>(() => fixture.Journal().Execute(OwnerScope.LocalSingleUser, fixture.Id,
            tx => tx.PrepareNaturalRecovery(intent)));
        Assert.AreEqual(0, fixture.Stored().Count, "Capacity refusal must precede publication of the identity.");
        CollectionAssert.AreEquivalent(files, Directory.GetFiles(fixture.JournalScope));
        Assert.AreEqual(boundary, RecoveryJournalBytes(fixture));
    }

    [TestMethod]
    [DataRow(0, true)]
    [DataRow(1, false)]
    public void Recovery_journal_reserve_admission_uses_the_full_lifecycle_byte_boundary(int extraByte, bool admitted)
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        using var live = fixture.Open();
        var intent = CapacityIntent(live.Review(fixture.Request()));
        var expected = new SessionNaturalRecoveryStored(1, intent, null, null);
        var allowance = FileSessionLedgerStore.NaturalRecoveryAllowance([expected]);
        long boundary = SessionPlayLimits.MaxCharacterBytes - CapacityRecord(intent).Length - allowance.Bytes;
        FillRecoveryJournal(fixture, boundary + extraByte);
        if (admitted)
        {
            var actual = fixture.Journal().Execute(OwnerScope.LocalSingleUser, fixture.Id, tx => tx.PrepareNaturalRecovery(intent));
            Assert.AreEqual(expected, actual);
            Assert.AreEqual(SessionPlayLimits.MaxCharacterBytes, RecoveryJournalBytes(fixture) + allowance.Bytes);
            Assert.AreEqual(allowance, FileSessionLedgerStore.NaturalRecoveryAllowance(fixture.Stored()));
        }
        else
        {
            Assert.ThrowsExactly<SessionPlayException>(() => fixture.Journal().Execute(OwnerScope.LocalSingleUser, fixture.Id,
                tx => tx.PrepareNaturalRecovery(intent)));
            Assert.AreEqual(0, fixture.Stored().Count);
            Assert.AreEqual(boundary + extraByte, RecoveryJournalBytes(fixture));
        }
    }

    [TestMethod]
    [DataRow(Sr5RecoveryPhase.Reserved)]
    [DataRow(Sr5RecoveryPhase.Started)]
    [DataRow(Sr5RecoveryPhase.Rolled)]
    [DataRow(Sr5RecoveryPhase.Completed)]
    public void Recovery_journal_holds_bytes_and_rows_through_cold_lifecycle_and_competing_appends(Sr5RecoveryPhase finish)
    {
        using var fixture = new ReservationResolutionFixture(stun: true, native: true);
        var request = fixture.Request(CharacterSr5HealingTrack.Stun);
        var reserved = Execute(request);
        Assert.AreEqual(Sr5RecoveryPhase.Reserved, reserved.Operation.Activity.Phase);
        var actions = finish switch
        {
            Sr5RecoveryPhase.Reserved => new[] { Sr5RecoveryAction.Cancel },
            Sr5RecoveryPhase.Started => new[] { Sr5RecoveryAction.Start, Sr5RecoveryAction.Cancel },
            Sr5RecoveryPhase.Rolled => new[] { Sr5RecoveryAction.Start, Sr5RecoveryAction.Roll, Sr5RecoveryAction.Cancel },
            _ => new[] { Sr5RecoveryAction.Start, Sr5RecoveryAction.Roll, Sr5RecoveryAction.Complete }
        };
        var previous = reserved;
        foreach (var action in actions)
        {
            var before = FileSessionLedgerStore.NaturalRecoveryAllowance(fixture.Stored());
            Assert.IsTrue(before.Bytes > 0 && before.Files > 0, "An acknowledged command still owns its continuation.");
            FillRecoveryJournal(fixture, SessionPlayLimits.MaxCharacterBytes - before.Bytes);
            long used = RecoveryJournalBytes(fixture);
            int files = Directory.GetFiles(fixture.JournalScope).Length;
            var retained = Directory.GetFiles(fixture.JournalScope, ".pending-*.tmp");
            var competing = CapacityPlayOperation(fixture);
            // A fresh store must reconstruct the hold, even after the ack and without
            // a pending recovery command. This is an actual ordinary append admission.
            Assert.ThrowsExactly<SessionPlayException>(() => fixture.Journal().Execute(OwnerScope.LocalSingleUser, fixture.Id,
                tx => tx.Prepare(competing)));
            Assert.AreEqual(used, RecoveryJournalBytes(fixture));

            request = request with { OperationId = Guid.NewGuid(), Action = action,
                GameTimeUtc = action is Sr5RecoveryAction.Roll or Sr5RecoveryAction.Complete
                    || previous.Operation.Activity.Phase == Sr5RecoveryPhase.Rolled
                        ? previous.Operation.Activity.Started!.EligibleCompletionUtc : request.GameTimeUtc };
            previous = Execute(request);
            var after = FileSessionLedgerStore.NaturalRecoveryAllowance(fixture.Stored());
            long written = RecoveryJournalBytes(fixture) - used;
            int published = Directory.GetFiles(fixture.JournalScope).Length - files;
            Assert.IsTrue(written + after.Bytes <= before.Bytes, "The admitted lifecycle must fit its protected bytes.");
            Assert.IsTrue(published + after.Files <= before.Files, "The admitted lifecycle must fit its protected rows.");
            // These are the same predicates used by Write, with real transition
            // sizes. Check both character/store byte caps and the global row cap.
            foreach (long limit in new[] { SessionPlayLimits.MaxCharacterBytes, SessionPlayLimits.MaxStoreBytes })
            {
                Assert.IsTrue(FileSessionLedgerStore.JournalBytesFit(limit - before.Bytes, written, after.Bytes, limit));
                Assert.IsTrue(FileSessionLedgerStore.JournalBytesFit(limit - written - after.Bytes, written, after.Bytes, limit));
                Assert.IsFalse(FileSessionLedgerStore.JournalBytesFit(limit - written - after.Bytes + 1, written, after.Bytes, limit));
            }
            Assert.IsTrue(FileSessionLedgerStore.JournalFilesFit(FileSessionLedgerStore.MaximumJournalFiles - 1 - after.Files, after.Files));
            Assert.IsFalse(FileSessionLedgerStore.JournalFilesFit(FileSessionLedgerStore.MaximumJournalFiles - after.Files, after.Files));
            foreach (string path in retained)
            {
                Assert.IsTrue(File.Exists(path), "Uncertain publications must survive continuation admission.");
                using var stream = File.OpenRead(path);
                Assert.AreEqual(0x5b, stream.ReadByte());
            }
            long acknowledged = RecoveryJournalBytes(fixture);
            var stored = fixture.Stored()[^1];
            fixture.Journal().Execute(OwnerScope.LocalSingleUser, fixture.Id, tx =>
            {
                tx.AcknowledgeNaturalRecovery(stored, previous);
                return true;
            });
            Assert.AreEqual(acknowledged, RecoveryJournalBytes(fixture), "Acknowledgement retries remain idempotent.");
        }
        Assert.AreEqual(default(FileSessionLedgerStore.JournalAllowance), FileSessionLedgerStore.NaturalRecoveryAllowance(fixture.Stored()));
        // Terminal resolution releases the hold; ordinary supported work can proceed.
        var terminalAppend = CapacityPlayOperation(fixture);
        var admitted = fixture.Journal().Execute(OwnerScope.LocalSingleUser, fixture.Id, tx => tx.Prepare(terminalAppend));
        Assert.IsNull(admitted.Result);
        fixture.Journal().Execute(OwnerScope.LocalSingleUser, fixture.Id, tx =>
        {
            tx.Complete(admitted, new(admitted.Intent.OperationId, admitted.Intent.PayloadDigest, null, null,
                SessionPlayFailures.Conflict("capacity-control"), admitted.Intent.PreparedAtUtc));
            return true;
        });

        SessionNaturalRecoveryReceipt Execute(Sr5RecoveryRequest value)
        {
            using var cold = fixture.Open();
            var result = cold.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, cold.Review(value), true, cold.Canonical);
            Assert.IsNull(result.Failure, result.Failure?.Code);
            return result.Payload!;
        }
    }

    [TestMethod]
    public void Recovery_journal_releases_only_the_no_effect_reservation_without_replay()
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        var review = fixture.InterruptReserve();
        var pending = fixture.Stored().Single();
        var held = FileSessionLedgerStore.NaturalRecoveryAllowance([pending]);
        Assert.AreEqual(8L, held.Files);
        using (var cold = fixture.Open())
            Assert.IsNull(cold.Resolve(review).Failure);
        Assert.AreEqual(default(FileSessionLedgerStore.JournalAllowance), FileSessionLedgerStore.NaturalRecoveryAllowance(fixture.Stored()));
        Assert.AreEqual(0, fixture.Dice);
        // Independent unresolved intervals must keep their own allowance. A no-effect
        // record has no authority to release another operation's reservation.
        using var otherFixture = new ReservationResolutionFixture(native: true);
        otherFixture.InterruptReserve();
        var other = otherFixture.Stored().Single();
        Assert.AreEqual(held, FileSessionLedgerStore.NaturalRecoveryAllowance([fixture.Stored().Single(), other]));
    }

    [TestMethod]
    public void Recovery_journal_keeps_completion_allowance_after_a_legacy_roll_fence()
    {
        using var fixture = new ReservationResolutionFixture(stun: true);
        var owner = OwnerScope.LocalSingleUser;
        var request = fixture.Request(CharacterSr5HealingTrack.Stun);
        using (var live = fixture.Open())
        {
            var reserved = live.Play.ExecuteNaturalRecovery(owner, fixture.Id, live.Review(request), true, live.Canonical);
            Assert.IsNull(reserved.Failure, reserved.Failure?.Code);
            request = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Start };
            var started = live.Play.ExecuteNaturalRecovery(owner, fixture.Id, live.Review(request), true, live.Canonical);
            Assert.IsNull(started.Failure, started.Failure?.Code);
            request = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Roll,
                GameTimeUtc = started.Payload!.Operation.Activity.Started!.EligibleCompletionUtc };
        }
        using (var interrupted = fixture.Open("lose-roll-ack"))
            Assert.IsNotNull(interrupted.Play.ExecuteNaturalRecovery(owner, fixture.Id, interrupted.Review(request), true, interrupted.Canonical).Failure);
        var pending = fixture.Stored()[^1];
        var before = FileSessionLedgerStore.NaturalRecoveryAllowance(fixture.Stored());
        Assert.AreEqual(4L, before.Files);
        int draws = fixture.Dice;
        SessionNaturalRecoveryReceipt committed;
        using (var cold = fixture.Open())
        {
            var operation = cold.Canonical.Lookup(owner, fixture.Id, request.OperationId,
                CharacterSr5NaturalRecoveryTransaction.Digest(pending.Intent.Command)).Operation!;
            committed = cold.Canonical.ReadCommitted(owner, fixture.Id, pending.Intent, operation);
        }
        // A legacy writer could have durably fenced this same draw before the
        // original final receipt. Use the reviewed Started activity, never new dice.
        var fencedOperation = committed.Operation with
        {
            Activity = pending.Intent.Review.Recovery.Activity with { Phase = Sr5RecoveryPhase.RollUnresolved }, Digest = ""
        };
        fencedOperation = fencedOperation with { Digest = CharacterSr5NaturalRecoveryTransaction.OperationDigest(fencedOperation) };
        var fence = committed with { Operation = fencedOperation, Digest = "" };
        fence = fence with { Digest = SessionPlayEncoding.Digest(fence) };
        SessionNaturalRecoveryRules.ValidateReceipt(fence, pending.Intent);
        FillRecoveryJournal(fixture, SessionPlayLimits.MaxCharacterBytes - before.Bytes);
        fixture.Journal().Execute(owner, fixture.Id, tx => { tx.AcknowledgeNaturalRecovery(pending, fence); return true; });
        var fenced = FileSessionLedgerStore.NaturalRecoveryAllowance(fixture.Stored());
        Assert.AreEqual(3L, fenced.Files);
        Assert.AreEqual((long)SessionPlayLimits.MaxRecordBytes, before.Bytes - fenced.Bytes);
        FillRecoveryJournal(fixture, SessionPlayLimits.MaxCharacterBytes - fenced.Bytes);
        using (var cold = fixture.Open())
        {
            var recovered = cold.Play.RecoverNaturalRecovery(owner, fixture.Id, request.OperationId, cold.Canonical);
            Assert.IsNull(recovered.Failure, recovered.Failure?.Code);
            Assert.AreEqual(committed.Digest, recovered.Payload!.Digest);
        }
        var rolled = FileSessionLedgerStore.NaturalRecoveryAllowance(fixture.Stored());
        Assert.AreEqual(2L, rolled.Files);
        Assert.AreEqual((long)SessionPlayLimits.MaxRecordBytes, fenced.Bytes - rolled.Bytes);
        Assert.AreEqual(draws, fixture.Dice);
    }

    [TestMethod]
    public void Recovery_journal_does_not_release_capacity_for_an_unvalidated_ack_file()
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        SessionNaturalRecoveryIntent intent;
        using (var live = fixture.Open())
        {
            intent = CapacityIntent(live.Review(fixture.Request()));
            fixture.Journal().Execute(OwnerScope.LocalSingleUser, fixture.Id, tx => tx.PrepareNaturalRecovery(intent));
        }
        // A file name is not a receipt. Test another scope's append so no current
        // scope predecessor check can mask the global reservation validator.
        File.WriteAllText(Path.Combine(fixture.JournalScope, "000001.recovery-ack.json"), "{}");
        var origin = fixture.Journal().Inspect(OwnerScope.LocalSingleUser, fixture.Id, r => r!.ReadOrigin())!;
        string otherId = Guid.NewGuid().ToString("D");
        var authority = origin.Authority with { Binding = origin.Authority.Binding with
            { Version = origin.Authority.Binding.Version with { CharacterId = otherId } } };
        authority = authority with { Binding = authority.Binding with
            { AuthorityDigest = SessionPlayEncoding.Digest(authority with { Binding = authority.Binding with { AuthorityDigest = "" } }) } };
        var other = origin with { Authority = authority, OverlayId = SessionPlayEncoding.OverlayId(authority.Binding) };
        Assert.ThrowsExactly<SessionPlayException>(() => fixture.Journal().Execute(OwnerScope.LocalSingleUser, otherId,
            tx => { tx.CreateOrigin(other); return true; }));
        Assert.AreEqual("{}", File.ReadAllText(Path.Combine(fixture.JournalScope, "000001.recovery-ack.json")));
    }

    private static SessionNaturalRecoveryIntent CapacityIntent(SessionNaturalRecoveryReview review)
        => new(review, review.Recovery.Command with { ExplicitlyConfirmed = true }, review.Recovery.Command.Request.GameTimeUtc);

    private static byte[] CapacityRecord<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(
        new { Schema = "chummer.session.local-journal/v1", Digest = SessionPlayEncoding.Digest(value), Payload = value }, SessionPlayEncoding.Json);

    private static long RecoveryJournalBytes(ReservationResolutionFixture fixture)
        => Directory.GetFiles(fixture.JournalScope).Sum(path => new FileInfo(path).Length);

    private static void FillRecoveryJournal(ReservationResolutionFixture fixture, long target)
    {
        // Sparse retained flushes model reachable interrupted publications, bounded
        // by the production per-record cap. Never allocate a 64 MiB payload in RAM.
        long remaining = target - RecoveryJournalBytes(fixture);
        Assert.IsTrue(remaining >= 0);
        while (remaining > 0)
        {
            long length = Math.Min(remaining, SessionPlayLimits.MaxRecordBytes);
            using var stream = new FileStream(Path.Combine(fixture.JournalScope, ".pending-" + Guid.NewGuid().ToString("N") + ".tmp"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.WriteByte(0x5b); stream.SetLength(length);
            remaining -= length;
        }
    }

    private static SessionPlayOperation CapacityPlayOperation(ReservationResolutionFixture fixture)
    {
        var origin = fixture.Journal().Inspect(OwnerScope.LocalSingleUser, fixture.Id, reader => reader!.ReadOrigin())!;
        return new(Guid.NewGuid().ToString("D"), SessionPlayEncoding.Digest("capacity-append"), "capacity-append",
            origin.OverlayId, origin.Authority.Binding.Version, [], null, origin.CreatedAtUtc);
    }

    [TestMethod]
    [DataRow(252, true)]
    [DataRow(253, false)]
    [DataRow(255, false)]
    public void Recovery_journal_reserves_operation_capacity_before_publishing_an_intent(int count, bool admitted)
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        using var live = fixture.Open();
        var source = live.Review(fixture.Request());
        // Valid older terminal no-effect records fill only the journal. They do
        // not create a canonical interval or a pending predecessor to mask the
        // operation-capacity boundary under test.
        for (int i = 1; i <= count; i++)
        {
            var intent = Intent();
            var result = new SessionNaturalRecoveryNoEffect(intent.Command.Request.OperationId,
                SessionPlayEncoding.Digest(intent), "sha256:" + new string('a', 64), "sha256:" + new string('b', 64), "");
            result = result with { Digest = SessionPlayEncoding.Digest(result) };
            SessionNaturalRecoveryRules.ValidateNoEffect(result, intent);
            Write(i, ".recovery-intent.json", intent);
            Write(i, ".recovery-no-effect.json", result);
        }
        Assert.AreEqual(count, fixture.Stored().Count);
        string before = fixture.JournalBytes();
        var incoming = Intent();
        if (admitted)
        {
            var prepared = fixture.Journal().Execute(OwnerScope.LocalSingleUser, fixture.Id,
                tx => tx.PrepareNaturalRecovery(incoming));
            Assert.AreEqual(count + 1L, prepared.Ordinal);
            Assert.AreEqual(incoming.Command, fixture.Stored()[^1].Intent.Command);
        }
        else
        {
            Assert.ThrowsExactly<SessionPlayException>(() => fixture.Journal().Execute(OwnerScope.LocalSingleUser, fixture.Id,
                tx => tx.PrepareNaturalRecovery(incoming)));
            Assert.AreEqual(before, fixture.JournalBytes());
            Assert.AreEqual(count, fixture.Stored().Count);
        }

        SessionNaturalRecoveryIntent Intent()
        {
            var request = source.Recovery.Command.Request with { OperationId = Guid.NewGuid() };
            var activity = source.Recovery.Activity;
            Assert.IsTrue(CharacterSr5DowntimeHealingRules.TryCreatePlan(activity.Quote, request.OperationId, request.StartsAtUtc, out var plan));
            Assert.IsTrue(CharacterSr5DowntimeHealingRules.TryReserve(activity.Quote, plan, activity.Quote.QuoteDigest, plan.PlanDigest,
                activity.Quote.WorkspaceRevision, activity.Quote.CalendarRevision, request.GameTimeUtc, true, out var reservation));
            var command = source.Recovery.Command with { Request = request, ReviewDigest = "" };
            command = command with { ReviewDigest = CharacterSr5NaturalRecoveryTransaction.ReviewDigest(command) };
            var review = source with { Recovery = source.Recovery with
                { Command = command, Activity = activity with { Reservation = reservation } }, Digest = "" };
            review = review with { Digest = SessionPlayEncoding.Digest(review) };
            SessionNaturalRecoveryRules.ValidateReview(review, OwnerScope.LocalSingleUser, fixture.Id);
            return new(review, command with { ExplicitlyConfirmed = true }, DateTimeOffset.UtcNow);
        }
        void Write<T>(int ordinal, string suffix, T value) => File.WriteAllBytes(Path.Combine(fixture.JournalScope,
            ordinal.ToString("D6", System.Globalization.CultureInfo.InvariantCulture) + suffix),
            JsonSerializer.SerializeToUtf8Bytes(new { Schema = "chummer.session.local-journal/v1", Digest = SessionPlayEncoding.Digest(value), Payload = value },
                SessionPlayEncoding.Json));
    }

    [TestMethod]
    public void Recovery_archive_preserves_space_for_unresolved_reservations_before_publication()
    {
        using var fixture = new ReservationResolutionFixture();
        var review = fixture.InterruptReserve();
        long prepared = new FileInfo(fixture.ArchivePath).Length;
        using (var cold = fixture.Open())
        {
            var resolved = cold.Resolve(review);
            Assert.IsNull(resolved.Failure, resolved.Failure?.Code);
        }
        // Measure the actual terminal change written by the store, including the
        // property name and punctuation. The archive digest stays fixed-width.
        int growth = checked((int)(new FileInfo(fixture.ArchivePath).Length - prepared));
        int ack = JsonSerializer.SerializeToUtf8Bytes(new { JournalAcknowledged = true }, SessionPlayEncoding.Json).Length - 1;
        const int limit = 16 * 1024 * 1024;
        Assert.IsTrue(growth > ack);
        Assert.IsTrue(FileWorkspaceStore.RecoveryArchiveFits5472(limit - growth, 1, 1, limit));
        Assert.IsFalse(FileWorkspaceStore.RecoveryArchiveFits5472(limit - growth + 1, 1, 1, limit));
        Assert.IsTrue(FileWorkspaceStore.RecoveryArchiveFits5472(limit, 0, 0, limit));
        Assert.IsTrue(FileWorkspaceStore.RecoveryArchiveFits5472(limit - 2 * growth - ack, 3, 2, limit));
        Assert.IsFalse(FileWorkspaceStore.RecoveryArchiveFits5472(limit - 2 * growth - ack + 1, 3, 2, limit));
        Assert.IsTrue(FileWorkspaceStore.RecoveryArchiveFits5472(limit - growth - ack, 2, 1, limit));
    }
}
