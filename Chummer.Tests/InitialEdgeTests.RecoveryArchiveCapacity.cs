using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    private const int RecoveryArchiveLimit = 16 * 1024 * 1024;
    private sealed record CapacityArchive(int Schema, ReservationResolutionFixture.StoredPlan[] Entries, string Digest);

    [TestMethod]
    public void Recovery_archive_lifecycle_budget_checks_bytes_rows_and_invalid_arithmetic()
    {
        const int futureBytes = 1000;
        Assert.IsTrue(FileWorkspaceStore.RecoveryArchiveFits5472(RecoveryArchiveLimit - futureBytes,
            0, 0, RecoveryArchiveLimit, 509, 3, futureBytes));
        Assert.IsFalse(FileWorkspaceStore.RecoveryArchiveFits5472(RecoveryArchiveLimit - futureBytes + 1,
            0, 0, RecoveryArchiveLimit, 509, 3, futureBytes));
        Assert.IsFalse(FileWorkspaceStore.RecoveryArchiveFits5472(0, 0, 0, RecoveryArchiveLimit, 510, 3, futureBytes));
        Assert.IsTrue(FileWorkspaceStore.RecoveryArchiveFits5472(RecoveryArchiveLimit, 0, 0, RecoveryArchiveLimit, 512, 0, 0));
        Assert.IsFalse(FileWorkspaceStore.RecoveryArchiveFits5472(-1, 0, 0, RecoveryArchiveLimit, 0, 0, 0));
        Assert.IsFalse(FileWorkspaceStore.RecoveryArchiveFits5472(0, 0, 1, RecoveryArchiveLimit, 0, 0, 0));
        Assert.IsFalse(FileWorkspaceStore.RecoveryArchiveFits5472(0, 0, 0, RecoveryArchiveLimit, -1, 0, 0));
        Assert.IsFalse(FileWorkspaceStore.RecoveryArchiveFits5472(0, 0, 0, RecoveryArchiveLimit, 0, -1, 0));
        Assert.IsFalse(FileWorkspaceStore.RecoveryArchiveFits5472(0, 0, 0, RecoveryArchiveLimit, 0, 0, -1));
        Assert.IsFalse(FileWorkspaceStore.RecoveryArchiveFits5472(int.MaxValue, int.MaxValue, int.MaxValue,
            int.MaxValue, 0, 0, long.MaxValue));
    }

    [TestMethod]
    public void Recovery_archive_refuses_reserve_before_runner_or_journal_publication_when_only_markers_fit()
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        SeedRecoveryArchiveNoEffects(fixture, 2);
        FillRecoveryArchiveTo(fixture, RecoveryArchiveLimit - 1024 * 1024);
        byte[] runner = File.ReadAllBytes(fixture.RunnerPath);
        byte[] archive = File.ReadAllBytes(fixture.ArchivePath);
        string journal = fixture.JournalBytes();
        using var live = fixture.Open();
        var review = live.Review(fixture.Request());
        var result = live.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, review, true, live.Canonical);
        Assert.IsNotNull(result.Failure);
        CollectionAssert.AreEqual(runner, File.ReadAllBytes(fixture.RunnerPath));
        CollectionAssert.AreEqual(archive, File.ReadAllBytes(fixture.ArchivePath));
        Assert.AreEqual(journal, fixture.JournalBytes());
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow(-1)] // Complete after the atomic roll.
    [DataRow(0)] // Cancel from Reserved.
    [DataRow(1)] // Cancel from Started.
    [DataRow(2)] // Cancel from Rolled.
    public void Recovery_archive_protected_bytes_carry_the_real_lifecycle_through_terminal_ack(int cancelAfter)
    {
        using var fixture = new ReservationResolutionFixture(stun: true, native: true);
        SeedRecoveryArchiveNoEffects(fixture, 1);
        var request = fixture.Request(CharacterSr5HealingTrack.Stun);
        var receipt = ExecuteRecoveryArchiveStep(fixture, request);
        var initial = ReadCapacityArchive(fixture);
        int nonterminal = FileWorkspaceStore.RecoveryNonterminalEntryBytes5472(receipt);
        long future = 2L * nonterminal + FileWorkspaceStore.RecoveryTerminalEntryBytes5472;
        int markers = ArchiveMarkerBytes(initial);
        FillRecoveryArchiveTo(fixture, checked(RecoveryArchiveLimit - (int)future - markers));
        var charged = ReadCapacityArchive(fixture);
        Assert.IsTrue(FileWorkspaceStore.RecoveryArchiveFits5472(File.ReadAllBytes(fixture.ArchivePath).Length,
            1, 1, RecoveryArchiveLimit, charged.Entries.Length, 3, future));
        Assert.IsFalse(FileWorkspaceStore.RecoveryArchiveFits5472(File.ReadAllBytes(fixture.ArchivePath).Length + 1,
            1, 1, RecoveryArchiveLimit, charged.Entries.Length, 3, future),
            "A competing append cannot consume the admitted interval's last byte.");

        int remaining = 2;
        foreach (var action in new[] { Sr5RecoveryAction.Start, Sr5RecoveryAction.Roll, Sr5RecoveryAction.Complete })
        {
            bool cancel = cancelAfter == 2 - remaining;
            var nextAction = cancel ? Sr5RecoveryAction.Cancel : action;
            long before = new FileInfo(fixture.ArchivePath).Length;
            request = request with { OperationId = Guid.NewGuid(), Action = nextAction,
                GameTimeUtc = action is Sr5RecoveryAction.Roll or Sr5RecoveryAction.Complete
                    ? receipt.Operation.Activity.Started!.EligibleCompletionUtc : request.GameTimeUtc };
            receipt = ExecuteRecoveryArchiveStep(fixture, request);
            var after = ReadCapacityArchive(fixture);
            if (nextAction is Sr5RecoveryAction.Complete or Sr5RecoveryAction.Cancel)
            {
                Assert.IsTrue(new FileInfo(fixture.ArchivePath).Length - before <= FileWorkspaceStore.RecoveryTerminalEntryBytes5472);
                Assert.IsTrue(after.Entries[^1].JournalAcknowledged, "The terminal archive ACK must fit too.");
                Assert.IsTrue(new FileInfo(fixture.ArchivePath).Length + ArchiveMarkerBytes(after) <= RecoveryArchiveLimit);
                break;
            }
            Assert.IsTrue(new FileInfo(fixture.ArchivePath).Length - before <= nonterminal,
                "The actual Start/Roll receipt must fit its admitted serialization envelope.");
            remaining--;
            future = (long)remaining * nonterminal + FileWorkspaceStore.RecoveryTerminalEntryBytes5472;
            Assert.IsTrue(new FileInfo(fixture.ArchivePath).Length + ArchiveMarkerBytes(after) + future <= RecoveryArchiveLimit);
        }
        Assert.AreEqual(cancelAfter is 0 or 1 ? 0 : receipt.Operation.Activity.Quote.DicePool, fixture.Dice);
        using var reopened = fixture.Open();
        var original = reopened.Play.RecoverNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id,
            receipt.Intent.Command.Request.OperationId, reopened.Canonical);
        Assert.IsNull(original.Failure, original.Failure?.Code);
        Assert.AreEqual(receipt.Digest, original.Payload!.Digest);
        Assert.AreEqual(cancelAfter is 0 or 1 ? 0 : receipt.Operation.Activity.Quote.DicePool, fixture.Dice,
            "Observing a terminal original must not draw again.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Recovery_archive_legacy_reservation_can_cancel_when_bytes_fit_without_new_lifecycle_room(bool omitPreimage)
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        SeedRecoveryArchiveNoEffects(fixture, 2);
        var request = fixture.Request();
        _ = ExecuteRecoveryArchiveStep(fixture, request);
        if (omitPreimage)
        {
            var old = ReadCapacityArchive(fixture) with { Digest = "" };
            old.Entries[^1] = old.Entries[^1] with { OriginalRecordDigest = null };
            File.WriteAllBytes(fixture.ArchivePath, JsonSerializer.SerializeToUtf8Bytes(
                old with { Digest = SessionPlayEncoding.Digest(old) }, SessionPlayEncoding.Json));
        }
        // Model an old admitted archive that never held the new lifecycle allowance.
        FillRecoveryArchiveTo(fixture, RecoveryArchiveLimit - 1024 * 1024);
        var result = ExecuteRecoveryArchiveStep(fixture, request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Cancel });
        Assert.AreEqual(Sr5RecoveryPhase.Cancelled, result.Operation.Activity.Phase);
        Assert.IsTrue(ReadCapacityArchive(fixture).Entries[^1].JournalAcknowledged);
        Assert.AreEqual(0, fixture.Dice);
    }

    private static SessionNaturalRecoveryReceipt ExecuteRecoveryArchiveStep(ReservationResolutionFixture fixture, Sr5RecoveryRequest request)
    {
        using var cold = fixture.Open();
        var review = cold.Review(request);
        var result = cold.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, review, true, cold.Canonical);
        Assert.IsNull(result.Failure, result.Failure?.Code);
        return result.Payload!;
    }

    private static void SeedRecoveryArchiveNoEffects(ReservationResolutionFixture fixture, int count)
    {
        for (int i = 0; i < count; i++)
        {
            var review = fixture.InterruptReserve(priorTerminalCount: i);
            using var cold = fixture.Open();
            var resolved = cold.Resolve(review);
            Assert.IsNull(resolved.Failure, resolved.Failure?.Code);
        }
    }

    private static CapacityArchive ReadCapacityArchive(ReservationResolutionFixture fixture)
    {
        var archive = JsonSerializer.Deserialize<CapacityArchive>(File.ReadAllBytes(fixture.ArchivePath), SessionPlayEncoding.Json)!;
        Assert.AreEqual(archive.Digest, SessionPlayEncoding.Digest(archive with { Digest = "" }));
        foreach (var entry in archive.Entries)
        {
            SessionNaturalRecoveryRules.ValidateReceipt(entry.Receipt, entry.Receipt.Intent);
            if (entry.NoEffect is { } noEffect) SessionNaturalRecoveryRules.ValidateNoEffect(noEffect, entry.Receipt.Intent);
        }
        return archive;
    }

    private static int ArchiveMarkerBytes(CapacityArchive archive)
    {
        int ack = JsonSerializer.SerializeToUtf8Bytes(new { JournalAcknowledged = true }, SessionPlayEncoding.Json).Length - 1;
        var shape = archive.Entries.First(x => x.NoEffect is not null).NoEffect!;
        int noEffect = JsonSerializer.SerializeToUtf8Bytes(new { NoEffect = shape }, SessionPlayEncoding.Json).Length - 1;
        return archive.Entries.Where(x => !x.JournalAcknowledged && x.NoEffect is null)
            .Sum(x => x.OriginalRecordDigest is null ? ack : Math.Max(ack, noEffect));
    }

    private static void FillRecoveryArchiveTo(ReservationResolutionFixture fixture, int target)
    {
        var archive = ReadCapacityArchive(fixture);
        var entries = archive.Entries.ToArray();
        int[] historical = Enumerable.Range(0, entries.Length).Where(i => entries[i].NoEffect is not null).ToArray();
        // Retired no-effect plans are valid old entries, with no live runner or
        // journal operation to mutate. Pad only their frozen diagnostic text.
        foreach (int i in historical) entries[i] = Pad(entries[i], 0);
        var prepared = archive with { Entries = entries, Digest = "" };
        int gap = target - JsonSerializer.SerializeToUtf8Bytes(prepared with { Digest = new string('f', 64) }, SessionPlayEncoding.Json).Length;
        Assert.IsTrue(gap >= 0);
        for (int n = 0; n < historical.Length; n++)
        {
            int length = gap / (historical.Length - n);
            entries[historical[n]] = Pad(entries[historical[n]], length);
            gap -= length;
            Assert.IsTrue(JsonSerializer.SerializeToUtf8Bytes(entries[historical[n]].Receipt, SessionPlayEncoding.Json).Length
                < SessionPlayLimits.MaxRecordBytes, "Each historical receipt also stays below the journal record bound.");
        }
        var sealedArchive = prepared with { Digest = SessionPlayEncoding.Digest(prepared) };
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(sealedArchive, SessionPlayEncoding.Json);
        Assert.AreEqual(target, bytes.Length);
        File.WriteAllBytes(fixture.ArchivePath, bytes);
        _ = ReadCapacityArchive(fixture);

        static ReservationResolutionFixture.StoredPlan Pad(ReservationResolutionFixture.StoredPlan item, int length)
        {
            var authority = item.Receipt.ContinuedAuthority with
                { Diagnostics = [new("capacity-history", "display", new string('x', length))] };
            authority = authority with { Binding = authority.Binding with { AuthorityDigest = SessionPlayEncoding.Digest(
                authority with { Binding = authority.Binding with { AuthorityDigest = "" } }) } };
            var receipt = item.Receipt with { ContinuedAuthority = authority, Digest = "" };
            return item with { Receipt = receipt with { Digest = SessionPlayEncoding.Digest(receipt) } };
        }
    }
}
