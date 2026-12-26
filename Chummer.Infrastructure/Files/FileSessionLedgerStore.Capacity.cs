using System.Text.Json;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Infrastructure.Files;

public sealed partial class FileSessionLedgerStore
{
    internal const int MaximumJournalFiles = 16384;
    // PrepareNaturalRecovery enforces payload * 3 + 8192 < MaxRecordBytes.
    // Include the actual v1 envelope as well as that payload. Receipts retain
    // the full record allowance, including their continued authority snapshot.
    internal const int MaximumRecoveryIntentPayloadBytes = (SessionPlayLimits.MaxRecordBytes - 8193) / 3;
    internal static readonly int MaximumRecoveryIntentRecordBytes = MaximumRecoveryIntentPayloadBytes
        + JsonSerializer.SerializeToUtf8Bytes(new Record<object?>(Schema, Digest<object?>(null), null), Json).Length - 4;

    internal readonly record struct JournalAllowance(long Bytes, long Files)
    {
        public static JournalAllowance operator +(JournalAllowance a, JournalAllowance b)
            => new(a.Bytes + b.Bytes, a.Files + b.Files);
        public static JournalAllowance operator -(JournalAllowance a, JournalAllowance b)
            => new(a.Bytes - b.Bytes, a.Files - b.Files);
    }

    internal static bool JournalBytesFit(long used, long appended, long reserved, long limit)
        => used >= 0 && appended >= 0 && reserved >= 0 && used <= limit
            && appended <= limit - used && reserved <= limit - used - appended;

    internal static bool JournalFilesFit(long used, long reserved)
        => JournalBytesFit(used, 1, reserved, MaximumJournalFiles);

    // Rows come from ReadNaturalRecoveries (or its validated prospective write).
    // A receipt acknowledges a command; only Complete/Cancel resolves its interval.
    internal static JournalAllowance NaturalRecoveryAllowance(IReadOnlyList<SessionNaturalRecoveryStored> rows)
    {
        var latest = new Dictionary<Guid, SessionNaturalRecoveryStored>();
        foreach (var row in rows)
        {
            // This resolves only its own uncommitted Reserve, never another interval.
            if (row.NoEffect is not null) continue;
            Guid activity = row.Intent.Command.Request.ActivityId;
            if (latest.TryGetValue(activity, out var previous))
                Conflict(previous.Receipt is not null && row.Intent.Command.Request.Action != Sr5RecoveryAction.Reserve
                    && previous.Intent.Command.LocalIncarnationId == row.Intent.Command.LocalIncarnationId
                    && Digest(previous.Receipt.Operation.Activity.Reservation) == Digest(row.Intent.Review.Recovery.Activity.Reservation)
                    && previous.Receipt.Operation.Activity.Quote.QuoteDigest == row.Intent.Review.Recovery.Activity.Quote.QuoteDigest,
                    "recovery-continuation-divergence");
            latest[activity] = row;
        }
        JournalAllowance total = default;
        foreach (var row in latest.Values)
        {
            // The longest remaining path includes the legacy RollUnresolved fence.
            // Atomic roll acknowledgement releases that unused fence allowance too.
            (int intents, int receipts) = row.Receipt is { } receipt
                ? receipt.Operation.Activity.Phase switch
                {
                    Sr5RecoveryPhase.Reserved => (3, 4),
                    Sr5RecoveryPhase.Started => (2, 3),
                    Sr5RecoveryPhase.Rolled => (1, 1),
                    Sr5RecoveryPhase.Completed or Sr5RecoveryPhase.Cancelled => (0, 0),
                    _ => throw new SessionPlayException(SessionPlayFailures.Conflict("recovery-terminal-invalid"))
                }
                : row.Intent.Command.Request.Action switch
                {
                    Sr5RecoveryAction.Reserve => (3, 5),
                    Sr5RecoveryAction.Start => (2, 4),
                    Sr5RecoveryAction.Roll => (1, row.Unresolved is null ? 3 : 2),
                    Sr5RecoveryAction.Complete or Sr5RecoveryAction.Cancel => (0, 1),
                    _ => throw new SessionPlayException(SessionPlayFailures.Conflict("recovery-action-invalid"))
                };
            total += new JournalAllowance((long)intents * MaximumRecoveryIntentRecordBytes
                + (long)receipts * SessionPlayLimits.MaxRecordBytes, intents + receipts);
        }
        return total;
    }
}
