using System.Diagnostics;

namespace Chummer.Application.Workspaces;

// Fixed local measurements only. No listener, delegate, payload or I/O.
// Explicit Home recovery and Career loading supply immutable numeric async attempt contexts.
// The Android diagnostic sink alone drains this process-wide bounded buffer.
public enum RecoveryPhase
{
    ActivationWait = 1, ReceiptQueue, ReceiptCore, ResumeQueue, ResumeCore,
    StageValidation, Reconstruction, CurrentAdmission, Writer, JournalRetirement,
    // Additive fixed Career phases; existing recovery values and numeric sidecar schema stay stable.
    CareerLoad = 100, CareerAuthority, CareerFirstProof, CareerQuality,
    CareerKarma, CareerNuyen, CareerKarmaExpense, CareerNuyenExpense,
    CareerAttribute, CareerActiveSkill, CareerKnowledgeSkill, CareerSkillGroup,
    CareerSpecialization, CareerBeforeRun, CareerPlaytime, CareerCalendar,
    CareerFinalProof, CareerProjection, CareerAdmission, CareerCheckpoint,
    CareerMagic, CareerRefresh, CareerCanceled, CareerSuperseded, CareerFailed,
    // Fixed first-denial codes. These are local diagnostics, never authority or user identifiers.
    DisplayOwner = 200, DisplayOwnerPath, DisplayDirectory, DisplayMissingRecord,
    DisplayMaterializeRecord, DisplayOrdinaryRead, DisplayOrdinaryChanged, DisplayRetainedMigration,
    DisplayObservedRead, DisplayObservedChanged, DisplayClosureBinding, DisplayContinuation,
    DisplayCapture, DisplayAdmission, DisplayEnvelope, DisplayValidation, DisplayResolution,
    DisplayCodec, DisplayCodecValidation, DisplayCondition, DisplaySourceFence,
    DisplayOwnerFence, DisplayTimestampFence, DisplayContinuationFence, DisplayRecordFence,
    DisplayWorkspaceCapability = 230, DisplayOverviewCapability, DisplayRosterCapability,
    DisplayConditionCapability, DisplayServiceResult,
    DisplayExceptionOwner = 240, DisplayExceptionDirectory, DisplayExceptionLease,
    DisplayExceptionRecord, DisplayExceptionOrdinary, DisplayExceptionTimestamp,
    DisplayExceptionObservation, DisplayExceptionObserved, DisplayExceptionSources,
    DisplayExceptionProjection, DisplayExceptionFences,
    DisplayObservationRetired = 260, DisplayObservationProjection, DisplayObservationException,
    ContentExceptionAssets = 270, ContentExceptionManifest, ContentExceptionContainer,
    ContentExceptionExisting, ContentExceptionQuarantine, ContentExceptionStaging,
    ContentExceptionCopy, ContentExceptionVerify, ContentExceptionPublish,
    // Companion denials for the failed outputs of an otherwise successful display read.
    // Keep DisplayObservationProjection and every existing numeric value stable.
    DisplayProjectionSnapshotMissing = 280, DisplayProjectionOutcomeUnsuccessful,
    DisplayProjectionOverviewMissing, DisplayProjectionRosterMissing, DisplayProjectionConditionMissing,
    // Add weapons without renumbering existing diagnostic values.
    DisplayWeapons = 290, DisplayWeaponsCapability, DisplayProjectionWeaponsMissing
}
public enum RecoveryPhaseState { Enter = 1, Returned, Incomplete, Denied }
public readonly record struct RecoveryPhaseEntry(long AtUnixMilliseconds, long Sequence, long AttemptSequence,
    RecoveryPhase Phase, RecoveryPhaseState State, long ElapsedMilliseconds);

public static class RecoveryPhaseMeasurement
{
    public const int MaximumEntries = 128;
    private static readonly object Gate = new();
    private static readonly Queue<RecoveryPhaseEntry> Pending = new();
    private static readonly AsyncLocal<AttemptContext?> CurrentAttempt = new();
    private static readonly HashSet<long> ActiveAttempts = new();
    private static bool _enabled; // Fail closed until the saved diagnostic choice is read.
    private static long _generation, _sequence;

    public static void SetEnabled(bool enabled, long afterSequence = 0)
    {
        try
        {
            lock (Gate)
            {
                if (_enabled != enabled) { ++_generation; Pending.Clear(); ActiveAttempts.Clear(); }
                _sequence = Math.Max(_sequence, afterSequence);
                _enabled = enabled;
            }
        }
        catch (Exception) { /* Diagnostic failure never changes recovery. */ }
    }

    // Shares the retained phase-sequence seed; no owner/workspace/process identifier.
    // The active set also fences execution contexts captured by detached/late work.
    public static AttemptScope? BeginAttempt()
    {
        try
        {
            lock (Gate)
            {
                var previous = CurrentAttempt.Value;
                AttemptContext? context = _enabled && _sequence < long.MaxValue
                    && ActiveAttempts.Count < MaximumEntries ? new(++_sequence, _generation) : null;
                var scope = new AttemptScope(context, previous);
                if (context is not null) ActiveAttempts.Add(context.Sequence);
                CurrentAttempt.Value = context;
                return scope;
            }
        }
        catch (Exception) { return null; }
    }

    public static Scope? Begin(RecoveryPhase phase)
    {
        try
        {
            lock (Gate)
            {
                var attempt = CurrentAttempt.Value;
                if (!IsActive(attempt) || !Enum.IsDefined(phase) || _sequence == long.MaxValue) return null;
                var scope = new Scope(phase, ++_sequence, attempt!, Stopwatch.GetTimestamp());
                Append(scope, RecoveryPhaseState.Enter, 0);
                return scope;
            }
        }
        catch (Exception) { return null; }
    }

    // One numeric observation at the first actual refusal/exception in a call.
    // It needs no caller-supplied attempt/identity and cannot enable collection.
    public static void RecordDenial(RecoveryPhase phase)
    {
        try
        {
            lock (Gate)
            {
                if (!_enabled || !IsDenialPhase(phase) || _sequence > long.MaxValue - 2) return;
                long attempt = ++_sequence;
                if (Pending.Count == MaximumEntries) Pending.Dequeue();
                Pending.Enqueue(new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ++_sequence, attempt,
                    phase, RecoveryPhaseState.Denied, 0));
            }
        }
        catch (Exception) { /* Diagnostics must never replace the original result. */ }
    }

    public static bool IsDenialPhase(RecoveryPhase phase)
        => Enum.IsDefined(phase) && phase is
            (>= RecoveryPhase.DisplayOwner and <= RecoveryPhase.DisplayRecordFence) or
            (>= RecoveryPhase.DisplayWorkspaceCapability and <= RecoveryPhase.DisplayServiceResult) or
            (>= RecoveryPhase.DisplayExceptionOwner and <= RecoveryPhase.DisplayExceptionFences) or
            (>= RecoveryPhase.DisplayObservationRetired and <= RecoveryPhase.DisplayObservationException) or
            (>= RecoveryPhase.ContentExceptionAssets and <= RecoveryPhase.ContentExceptionPublish) or
            (>= RecoveryPhase.DisplayProjectionSnapshotMissing and <= RecoveryPhase.DisplayProjectionConditionMissing);

    public static RecoveryPhaseEntry[] Drain()
    {
        try
        {
            lock (Gate)
            {
                var rows = Pending.ToArray();
                Pending.Clear();
                return rows;
            }
        }
        catch (Exception) { return []; }
    }

    private static bool IsActive(AttemptContext? attempt)
        => _enabled && attempt is not null && attempt.Generation == _generation
            && ActiveAttempts.Contains(attempt.Sequence);

    private static void Append(Scope scope, RecoveryPhaseState state, long elapsed)
    {
        if (!IsActive(scope.Attempt)) return;
        if (Pending.Count == MaximumEntries) Pending.Dequeue();
        Pending.Enqueue(new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), scope.Sequence, scope.Attempt.Sequence,
            scope.Phase, state, Math.Clamp(elapsed, 0, 86400000)));
    }

    internal sealed record AttemptContext(long Sequence, long Generation);

    public sealed class AttemptScope : IDisposable
    {
        private readonly AttemptContext? _context, _previous;
        private int _finished;
        internal AttemptScope(AttemptContext? context, AttemptContext? previous)
            => (_context, _previous) = (context, previous);
        public void Dispose()
        {
            try
            {
                if (Interlocked.Exchange(ref _finished, 1) != 0) return;
                lock (Gate)
                {
                    if (_context is not null) ActiveAttempts.Remove(_context.Sequence);
                    if (ReferenceEquals(CurrentAttempt.Value, _context)) CurrentAttempt.Value = _previous;
                }
            }
            catch (Exception) { /* Diagnostic failure never changes recovery. */ }
        }
    }

    public sealed class Scope : IDisposable
    {
        internal readonly RecoveryPhase Phase;
        internal readonly long Sequence;
        internal readonly AttemptContext Attempt;
        private readonly long _started;
        private int _finished;
        internal Scope(RecoveryPhase phase, long sequence, AttemptContext attempt, long started)
            => (Phase, Sequence, Attempt, _started) = (phase, sequence, attempt, started);
        // Returned means the measured call/segment returned, never product acceptance.
        public void Returned() => Finish(RecoveryPhaseState.Returned);
        public void Dispose() => Finish(RecoveryPhaseState.Incomplete);
        private void Finish(RecoveryPhaseState state)
        {
            try
            {
                if (Interlocked.Exchange(ref _finished, 1) != 0) return;
                lock (Gate) Append(this, state, (long)Stopwatch.GetElapsedTime(_started).TotalMilliseconds);
            }
            catch (Exception) { /* No exception classification or text is captured. */ }
        }
    }
}
