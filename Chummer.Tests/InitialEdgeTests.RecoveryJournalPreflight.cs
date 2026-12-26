using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Infrastructure.Files;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public void Recovery_reserve_journal_rejection_precedes_canonical_plan_publication(int priorTerminalCount)
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        RetireRecoveryPreflightReservations(fixture, priorTerminalCount);
        using var live = fixture.Open();
        var review = live.Review(fixture.Request());
        // This was enough for an intent and its acknowledgement, but cannot
        // accommodate the full lifecycle now protected by journal admission.
        FillRecoveryJournal(fixture, SessionPlayLimits.MaxCharacterBytes - SessionPlayLimits.MaxRecordBytes
            - CapacityRecord(CapacityIntent(review)).Length);
        var journal = RecoveryPreflightJournalFiles(fixture);
        byte[] runner = File.ReadAllBytes(fixture.RunnerPath);
        byte[]? archive = File.Exists(fixture.ArchivePath) ? File.ReadAllBytes(fixture.ArchivePath) : null;
        var canonical = new ReservationPreparationProbe(live.Canonical);

        var result = live.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, review, true, canonical);

        Assert.AreEqual("journal-storage-capacity-reached", result.Failure?.Code);
        Assert.IsNull(result.Payload);
        Assert.AreEqual(0, canonical.Executions, "An ordinary journal refusal must not dispatch the canonical commit.");
        Assert.AreEqual(0, fixture.Dice);
        CollectionAssert.AreEqual(runner, File.ReadAllBytes(fixture.RunnerPath));
        AssertRecoveryPreflightArchiveUnchanged(fixture, archive);
        CollectionAssert.AreEqual(journal, RecoveryPreflightJournalFiles(fixture));
        var rows = fixture.Stored(); // Reopen the real journal after rejection.
        Assert.HasCount(priorTerminalCount, rows);
        Assert.IsTrue(rows.All(x => x.IsTerminal && x.Intent.Command.Request.OperationId != review.Recovery.Command.Request.OperationId),
            "No new identity may be left waiting for a missing journal acknowledgement.");
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public void Recovery_reserve_preflight_is_nonpublishing_and_success_keeps_the_original_intent(int priorTerminalCount)
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        RetireRecoveryPreflightReservations(fixture, priorTerminalCount);
        using var live = fixture.Open();
        var review = live.Review(fixture.Request());
        var journal = RecoveryPreflightJournalFiles(fixture);
        byte[] runner = File.ReadAllBytes(fixture.RunnerPath);
        byte[]? archive = File.Exists(fixture.ArchivePath) ? File.ReadAllBytes(fixture.ArchivePath) : null;
        fixture.Journal().Execute(OwnerScope.LocalSingleUser, fixture.Id, tx =>
        {
            Assert.IsTrue(tx.CanProveNoWriteAttempted);
            tx.ValidateNaturalRecovery(CapacityIntent(review));
            Assert.IsTrue(tx.CanProveNoWriteAttempted, "Validation must not consume the no-write evidence.");
            return true;
        });
        CollectionAssert.AreEqual(journal, RecoveryPreflightJournalFiles(fixture));
        CollectionAssert.AreEqual(runner, File.ReadAllBytes(fixture.RunnerPath));
        AssertRecoveryPreflightArchiveUnchanged(fixture, archive);

        var canonical = new ReservationPreparationProbe(live.Canonical);
        var result = live.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, review, true, canonical);
        Assert.IsNull(result.Failure, result.Failure?.Code);
        Assert.IsNotNull(result.Payload);
        Assert.AreEqual(Sr5RecoveryPhase.Reserved, result.Payload.Operation.Activity.Phase);
        Assert.AreEqual(1, canonical.Executions);
        Assert.AreEqual(0, fixture.Dice);
        Assert.IsTrue(File.Exists(fixture.ArchivePath));
        Assert.IsFalse(runner.SequenceEqual(File.ReadAllBytes(fixture.RunnerPath)));
        var rows = fixture.Stored();
        Assert.HasCount(priorTerminalCount + 1, rows);
        var stored = rows[^1];
        Assert.AreEqual(priorTerminalCount + 1L, stored.Ordinal);
        Assert.IsNotNull(stored.Receipt);
        Assert.IsNull(stored.NoEffect);
        Assert.AreEqual(SessionPlayEncoding.Digest(result.Payload), SessionPlayEncoding.Digest(stored.Receipt));
        Assert.AreEqual(SessionPlayEncoding.Digest(result.Payload.Intent), SessionPlayEncoding.Digest(stored.Intent),
            "Canonical and journal custody must retain the identical timestamp and intent.");
        string path = Path.Combine(fixture.JournalScope,
            stored.Ordinal.ToString("D6", System.Globalization.CultureInfo.InvariantCulture) + ".recovery-intent.json");
        CollectionAssert.AreEqual(CapacityRecord(stored.Intent), File.ReadAllBytes(path));

        // A later inspection or same-command retry returns the saved original;
        // it must not dispatch or publish a second reservation.
        string persisted = fixture.PersistedBytes();
        var repeated = live.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, review, true, canonical);
        Assert.IsNull(repeated.Failure, repeated.Failure?.Code);
        Assert.AreEqual(SessionPlayEncoding.Digest(result.Payload), SessionPlayEncoding.Digest(repeated.Payload));
        Assert.AreEqual(1, canonical.Executions);
        using var cold = fixture.Open();
        var recovered = cold.Play.RecoverNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id,
            review.Recovery.Command.Request.OperationId, cold.Canonical);
        Assert.IsNull(recovered.Failure, recovered.Failure?.Code);
        Assert.AreEqual(SessionPlayEncoding.Digest(result.Payload), SessionPlayEncoding.Digest(recovered.Payload));
        Assert.AreEqual(persisted, fixture.PersistedBytes());
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow(0, true)]
    [DataRow(1, false)]
    public void Recovery_journal_preflight_and_publish_use_the_same_exact_byte_boundary(int extraByte, bool admitted)
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        using var live = fixture.Open();
        var intent = CapacityIntent(live.Review(fixture.Request())) with
        {
            PreparedAtUtc = new DateTimeOffset(2078, 3, 21, 0, 0, 0, TimeSpan.Zero).AddTicks(1234567)
        };
        var expected = new SessionNaturalRecoveryStored(1, intent, null, null);
        byte[] record = CapacityRecord(intent);
        var allowance = FileSessionLedgerStore.NaturalRecoveryAllowance([expected]);
        FillRecoveryJournal(fixture, SessionPlayLimits.MaxCharacterBytes - record.Length - allowance.Bytes + extraByte);
        var journal = RecoveryPreflightJournalFiles(fixture);
        byte[] runner = File.ReadAllBytes(fixture.RunnerPath);
        fixture.Journal().Execute(OwnerScope.LocalSingleUser, fixture.Id, tx =>
        {
            if (admitted) tx.ValidateNaturalRecovery(intent);
            else
            {
                var rejection = Assert.ThrowsExactly<SessionPlayException>(() => tx.ValidateNaturalRecovery(intent));
                Assert.AreEqual("journal-storage-capacity-reached", rejection.Failure.Code);
            }
            CollectionAssert.AreEqual(journal, RecoveryPreflightJournalFiles(fixture));
            Assert.HasCount(0, tx.ReadNaturalRecoveries());
            if (admitted)
            {
                Assert.AreEqual(expected, tx.PrepareNaturalRecovery(intent));
                CollectionAssert.AreEqual(record, File.ReadAllBytes(Path.Combine(fixture.JournalScope, "000001.recovery-intent.json")));
                Assert.AreEqual(SessionPlayLimits.MaxCharacterBytes, RecoveryJournalBytes(fixture) + allowance.Bytes);
            }
            else
            {
                Assert.ThrowsExactly<SessionPlayException>(() => tx.PrepareNaturalRecovery(intent));
                CollectionAssert.AreEqual(journal, RecoveryPreflightJournalFiles(fixture));
            }
            return true;
        });
        CollectionAssert.AreEqual(runner, File.ReadAllBytes(fixture.RunnerPath));
        Assert.IsFalse(File.Exists(fixture.ArchivePath));
        Assert.AreEqual(0, fixture.Dice);
    }

    private static void RetireRecoveryPreflightReservations(ReservationResolutionFixture fixture, int count)
    {
        for (int i = 0; i < count; i++)
        {
            var review = fixture.InterruptReserve(priorTerminalCount: i);
            using var cold = fixture.Open();
            var resolved = cold.Resolve(review);
            Assert.IsNull(resolved.Failure, resolved.Failure?.Code);
        }
    }

    private static string[] RecoveryPreflightJournalFiles(ReservationResolutionFixture fixture)
        => Directory.GetFiles(fixture.JournalScope).Order(StringComparer.Ordinal).Select(path =>
        {
            // Hash sparse retained files through a stream, without loading the
            // character quota into memory just to assert that it was preserved.
            using var stream = File.OpenRead(path);
            return path + ":" + stream.Length + ":" + Convert.ToHexString(SHA256.HashData(stream));
        }).ToArray();

    private static void AssertRecoveryPreflightArchiveUnchanged(ReservationResolutionFixture fixture, byte[]? archive)
    {
        if (archive is null) Assert.IsFalse(File.Exists(fixture.ArchivePath));
        else CollectionAssert.AreEqual(archive, File.ReadAllBytes(fixture.ArchivePath));
    }
}
