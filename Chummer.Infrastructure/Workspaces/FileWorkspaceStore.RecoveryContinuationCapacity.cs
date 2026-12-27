using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    private readonly record struct RecoveryArchiveCapacity5472(int Bytes, int Pending, int Reservations,
        int Entries, int FutureEntries, long FutureBytes)
    {
        internal bool Fits => RecoveryArchiveFits5472(Bytes, Pending, Reservations, 16 * 1024 * 1024,
            Entries, FutureEntries, FutureBytes);
        internal long ChargedBytes => Bytes + FutureBytes + (long)(Pending - Reservations) * RecoveryAckBytes5472
            + (long)Reservations * Math.Max(RecoveryAckBytes5472, RecoveryNoEffectBytes5472);
    }

    private static void RequireRecoveryArchiveAppendCapacity5472(RecoveryContinuationArchive5472 before,
        RecoveryContinuationArchive5472 after, RecoveryContinuationOriginal5472 appended)
    {
        // A terminal receipt already has to fit the journal's record cap. Include
        // its archive wrapper separately; never enlarge either storage boundary.
        if (JsonSerializer.SerializeToUtf8Bytes(appended.Receipt, SessionPlayEncoding.Json).Length > SessionPlayLimits.MaxRecordBytes)
            throw new IOException("recovery_original_capacity");
        var next = RecoveryArchiveCapacity5472For(after);
        if (next.Fits) return;

        // Old archives did not promise lifecycle room. They remain readable, and
        // a continuation may consume an existing obligation if the real bytes
        // fit and both outstanding byte/row obligations decrease. This cannot
        // admit a competing reservation or spend another activity's allowance.
        var prior = RecoveryArchiveCapacity5472For(before);
        if (appended.Receipt.Operation.Command.Request.Action != Sr5RecoveryAction.Reserve
            && next.Entries <= 512 && next.Entries + next.FutureEntries <= prior.Entries + prior.FutureEntries
            && next.ChargedBytes <= prior.ChargedBytes
            && RecoveryArchiveFits5472(next.Bytes, next.Pending, next.Reservations, 16 * 1024 * 1024)) return;
        throw new IOException("recovery_original_capacity");
    }

    private static RecoveryArchiveCapacity5472 RecoveryArchiveCapacity5472For(RecoveryContinuationArchive5472 archive)
    {
        int pending = 0, reservations = 0, futureEntries = 0;
        long futureBytes = 0;
        var activities = new Dictionary<(string Owner, string Workspace, string Incarnation, string Slot, Guid Activity),
            (SessionNaturalRecoveryReceipt First, SessionNaturalRecoveryReceipt Last)>();
        foreach (var item in archive.Entries)
        {
            if (item.NoEffect is not null) continue;
            if (!item.JournalAcknowledged)
            {
                pending++;
                if (item.OriginalRecordDigest is not null) reservations++;
            }
            var receipt = item.Receipt;
            var canonical = receipt.Intent.Review.Canonical;
            var request = receipt.Operation.Command.Request;
            var key = (receipt.Intent.Review.OwnerId, request.WorkspaceId.Value,
                canonical.IncarnationId, canonical.SlotGeneration, request.ActivityId);
            if (activities.TryGetValue(key, out var previous))
            {
                if (previous.Last.Operation.Activity.Quote.QuoteDigest != receipt.Operation.Activity.Quote.QuoteDigest
                    || SessionPlayEncoding.Digest(previous.Last.Operation.Activity.Reservation)
                        != SessionPlayEncoding.Digest(receipt.Operation.Activity.Reservation))
                    throw new IOException("recovery_original_plan_changed");
                activities[key] = (previous.First, receipt);
            }
            else activities.Add(key, (receipt, receipt));
        }
        foreach (var activity in activities.Values)
        {
            int nonterminal = activity.Last.Operation.Activity.Phase switch
            {
                Sr5RecoveryPhase.Reserved => 2,
                Sr5RecoveryPhase.Started or Sr5RecoveryPhase.RollUnresolved => 1,
                Sr5RecoveryPhase.Rolled => 0,
                Sr5RecoveryPhase.Completed or Sr5RecoveryPhase.Cancelled => -1,
                _ => throw new IOException("recovery_original_corrupt")
            };
            if (nonterminal < 0) continue;
            // New rolls publish entropy and result atomically. An old unresolved
            // fence still owns room for its original result; this never replays it.
            futureEntries += nonterminal + 1;
            futureBytes += RecoveryTerminalEntryBytes5472
                + (long)nonterminal * RecoveryNonterminalEntryBytes5472(activity.First);
        }
        return new(JsonSerializer.SerializeToUtf8Bytes(archive, SessionPlayEncoding.Json).Length,
            pending, reservations, archive.Entries.Count, futureEntries, futureBytes);
    }

    private static readonly int RecoveryEntryWrapperBytes5472 = JsonSerializer.SerializeToUtf8Bytes(
        new { Receipt = (object?)null, RecordDigest = "sha256:" + new string('f', 64) }, SessionPlayEncoding.Json).Length - 4 + 1;
    internal static int RecoveryTerminalEntryBytes5472
        => SessionPlayLimits.MaxRecordBytes + RecoveryEntryWrapperBytes5472 + RecoveryAckBytes5472;

    internal static int RecoveryNonterminalEntryBytes5472(SessionNaturalRecoveryReceipt receipt)
    {
        // Start/Roll preserve the runner payload and its admitted authority. Only
        // the bounded command/activity, session counters, condition and digests
        // grow. Measure a serialization envelope, never a quote or a dice result.
        var activity = receipt.Operation.Activity;
        if (activity.Quote.DicePool is < 0 or > CharacterSr5DowntimeHealingRules.MaximumDicePool)
            throw new IOException("recovery_original_corrupt");
        const int number = int.MaxValue;
        const long revision = long.MaxValue;
        string digest = new('f', 64);
        var time = DateTimeOffset.MaxValue;
        var command = receipt.Operation.Command with
        {
            Request = receipt.Operation.Command.Request with { Action = (Sr5RecoveryAction)number,
                Track = (CharacterSr5HealingTrack)number, StartsAtUtc = time, GameTimeUtc = time },
            WorkspaceRevision = revision, AuxiliaryDigest = digest, LedgerDigest = digest, QuoteDigest = digest,
            ActivityDigest = digest, ExplicitlyConfirmed = false, ReviewDigest = digest,
            CurrentEnvironmentDigest = digest, LocalIncarnationId = new string('f', 32)
        };
        activity = activity with
        {
            Phase = (Sr5RecoveryPhase)number,
            Started = new(number, activity.Reservation, time, time, digest),
            Roll = new(command.Request.OperationId, command.Request.ActivityId, number,
                Enumerable.Repeat(6, activity.Quote.DicePool).ToArray(), number, number, false, false, time, digest, digest)
        };
        var condition = new SessionPlayConditionState5412(number, number, number, number, number, number, number,
            false, (SessionPlayCrashHealth)number) { ExcessStunRemainder = number };
        var review = receipt.Intent.Review with
        {
            Recovery = new(command, activity, null, null), Cursor = "local:" + digest, OriginDigest = digest,
            PlayOrdinal = revision, EventCount = number, Digest = digest,
            Condition = new(digest, condition, digest),
            Canonical = receipt.Intent.Review.Canonical with
            {
                ContentRevision = revision, SavedRevision = revision, AuxiliaryDigest = digest, OwnerAuthorityDigest = digest
            }
        };
        var bound = receipt with
        {
            Intent = new(review, command, time),
            Operation = new(command, digest, activity, revision, digest, digest, digest), Condition = condition, Digest = digest
        };
        var entry = new RecoveryContinuationOriginal5472(bound, "sha256:" + digest);
        return JsonSerializer.SerializeToUtf8Bytes(entry, SessionPlayEncoding.Json).Length + 1 + RecoveryAckBytes5472;
    }
}
