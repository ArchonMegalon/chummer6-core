using System.Security.Cryptography;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.LifeModules;
using Chummer.Application.Owners;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Workspaces;

/// <summary>
/// An ephemeral, single-use review owned by one service instance. It is deliberately
/// not a serializable restore command. Hosts exposing HTTP must retain this object
/// behind their own opaque review reference rather than accepting its fields back.
/// After any attempted confirmation, recovery is lookup-only. A new review gets a
/// fresh operation identity; retrying a lost create cannot resurrect a deleted runner.
/// </summary>
public sealed class WorkspaceContinuationRestoreReview : IDisposable
{
    private byte[]? _bytes;
    internal object Issuer { get; }
    internal OwnerContextStamp Owner { get; }
    internal int MaximumBytes { get; }
    public Guid OperationId { get; }
    public string? AdmissionDigest { get; }
    public string? SnapshotDigest { get; }
    public string? SourceDigest { get; }
    public DateTimeOffset ExpiresAtUtc { get; }
    public WorkspaceContinuationRestoreResult Result { get; }

    internal WorkspaceContinuationRestoreReview(object issuer, OwnerContextStamp owner,
        byte[]? bytes, Guid operationId, string? admissionDigest, string? snapshotDigest,
        string? sourceDigest, DateTimeOffset expiresAtUtc, WorkspaceContinuationRestoreResult result,
        int maximumBytes = 0)
    {
        Issuer = issuer; Owner = owner; _bytes = bytes; OperationId = operationId;
        AdmissionDigest = admissionDigest; SnapshotDigest = snapshotDigest;
        SourceDigest = sourceDigest; ExpiresAtUtc = expiresAtUtc; Result = result;
        MaximumBytes = maximumBytes;
    }

    internal byte[]? Consume(object issuer) => ReferenceEquals(Issuer, issuer)
        ? Interlocked.Exchange(ref _bytes, null) : null;

    public void Dispose()
    {
        byte[]? bytes = Interlocked.Exchange(ref _bytes, null);
        if (bytes is not null) CryptographicOperations.ZeroMemory(bytes);
    }
}

/// <summary>
/// Store-facing Core permit. Construction is internal; invocation is single-use
/// and bound to a live owner lease. No caller-supplied callback can authorize a
/// replacement. Dispose/expiry revoke the permit even if a store retained it.
/// </summary>
public sealed class WorkspaceContinuationRestoreAdmission : IDisposable
{
    private byte[]? _bytes;
    private readonly int _maximumBytes;
    private readonly IOwnerContextLease _lease;
    private readonly Func<bool> _sourcesCurrent;
    private readonly TimeProvider _clock;
    private readonly CancellationToken _cancellation;
    private readonly DateTimeOffset _expires;
    private int _disposed;
    public OwnerContextStamp Owner { get; }
    public WorkspaceContinuationRestoreTarget Target { get; }
    public WorkspaceContinuationRestoreReceipt Receipt { get; }

    internal WorkspaceContinuationRestoreAdmission(WorkspaceContinuationRestoreReview review,
        byte[] bytes, int maximumBytes, IOwnerContextLease lease, Func<bool> sourcesCurrent,
        TimeProvider clock, CancellationToken cancellation, long contentRevision, long savedRevision)
    {
        _bytes = bytes.ToArray(); _maximumBytes = maximumBytes; _lease = lease;
        _sourcesCurrent = sourcesCurrent; _clock = clock; _cancellation = cancellation;
        _expires = review.ExpiresAtUtc; Owner = review.Owner; Target = review.Result.Target!;
        Receipt = new(review.OperationId, review.AdmissionDigest!, review.SnapshotDigest!,
            review.SourceDigest!, Guid.NewGuid().ToString("N"), contentRevision, savedRevision,
            clock.GetUtcNow());
    }

    public bool TryOpenSnapshot(out WorkspaceContinuationSnapshot? snapshot)
    {
        snapshot = null;
        byte[]? bytes = Interlocked.Exchange(ref _bytes, null);
        if (bytes is null) return false;
        try
        {
            EnsureLive();
            if (!WorkspaceContinuationCodec.TryDecodeCandidate(bytes, _maximumBytes, out var candidate)
                || candidate.SnapshotDigest != Receipt.SnapshotDigest
                || candidate.Snapshot.OwnerId != Owner.Owner.NormalizedValue
                || candidate.Snapshot.Workspace.Id != Target.WorkspaceId)
                return false;
            snapshot = candidate.Snapshot;
            return true;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void ValidateFinalFence()
    {
        EnsureLive();
        if (!_sourcesCurrent()) throw new InvalidOperationException("continuation-sources-changed");
        EnsureLive();
    }

    private void EnsureLive()
    {
        _cancellation.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _disposed) != 0 || _lease.Stamp != Owner
            || _clock.GetUtcNow() >= _expires)
            throw new InvalidOperationException("continuation-admission-no-longer-live");
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
        byte[]? bytes = Interlocked.Exchange(ref _bytes, null);
        if (bytes is not null) CryptographicOperations.ZeroMemory(bytes);
    }
}

public sealed class WorkspaceContinuationRestoreService
{
    private readonly IWorkspaceStore _store;
    private readonly IOwnerContextAccessor _owners;
    private readonly ICharacterSourceDataResolver _sources;
    private readonly ILifeModulesCatalogService _lifeModules;
    private readonly ISr6WorkspaceContinuationValidator? _sr6Validator;
    private readonly WorkspaceContinuationCandidateEvaluator _evaluator;
    private readonly int _maximumBytes;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _reviewLifetime;
    private readonly object _issuer = new();

    // Keep the original constructor for clients compiled before SR6 import.
    // A caller which does not supply a validator retains the SR5-only boundary.
    public WorkspaceContinuationRestoreService(IWorkspaceStore store, IOwnerContextAccessor owners,
        ICharacterSourceDataResolver sources, ICharacterFileQueries queries,
        ILifeModulesCatalogService lifeModules, int maximumBytes, TimeProvider? clock, TimeSpan? reviewLifetime)
        : this(store, owners, sources, queries, lifeModules, maximumBytes, clock, reviewLifetime, null) { }

    public WorkspaceContinuationRestoreService(IWorkspaceStore store, IOwnerContextAccessor owners,
        ICharacterSourceDataResolver sources, ICharacterFileQueries queries,
        ILifeModulesCatalogService lifeModules, int maximumBytes,
        TimeProvider? clock = null, TimeSpan? reviewLifetime = null,
        ISr6WorkspaceContinuationValidator? sr6Validator = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
        _store = store; _owners = owners; _sources = sources; _lifeModules = lifeModules;
        _sr6Validator = sr6Validator;
        _evaluator = new(owners, sources, queries, lifeModules, sr6Validator: sr6Validator); _maximumBytes = maximumBytes;
        _clock = clock ?? TimeProvider.System;
        _reviewLifetime = reviewLifetime ?? TimeSpan.FromMinutes(5);
        if (_reviewLifetime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(reviewLifetime));
    }

    public WorkspaceContinuationRestoreReview Review(OwnerContextStamp owner, ReadOnlyMemory<byte> bytes)
        => ReviewCaptured(owner, bytes.IsEmpty || bytes.Length > _maximumBytes ? [] : bytes.ToArray(), _maximumBytes);

    /// <summary>Explicit bounded carrier admission. Ordinary Review retains its original limit.</summary>
    public WorkspaceContinuationRestoreReview ReviewTransport(OwnerContextStamp owner, ReadOnlyMemory<byte> wire)
    {
        if (!WorkspaceContinuationTransport.TryDecodeCanonical(wire,
                Math.Min(_maximumBytes, WorkspaceContinuationTransport.MaximumWireBytes), out _, out var canonical))
            return Review(owner, ReadOnlyMemory<byte>.Empty);
        // Transfer the decoded bytes directly into review custody; no re-encoding or second copy.
        // Evaluation and confirmation still authenticate owner, sources, drafts and target revision.
        return ReviewCaptured(owner, canonical, WorkspaceContinuationTransport.MaximumCanonicalBytes);
    }

    private WorkspaceContinuationRestoreReview ReviewCaptured(OwnerContextStamp owner, byte[] captured, int maximumBytes)
    {
        DateTimeOffset expires = _clock.GetUtcNow() + _reviewLifetime;
        if (captured.Length == 0)
            return Denied("continuation-wire-size-invalid");
        bool transferred = false;
        try
        {
            // Evaluator owns its own lease. Reacquire afterward, never nest leases
            // on an accessor whose exclusion need not be reentrant.
            var evaluated = _evaluator.Evaluate(owner, captured, maximumBytes);
            if (!evaluated.CurrentDraftChecksPassed || evaluated.Candidate is null)
                return Denied("continuation-candidate-rejected");
            var candidate = evaluated.Candidate;
            if (candidate.Snapshot.Workspace.LastUpdatedUtc.Offset != TimeSpan.Zero)
                return Denied("continuation-timestamp-representation-unsupported");
            if (_store is not IWorkspaceContinuationRestoreCapability { SupportsWorkspaceContinuationRestore: true } capability
                || !OwnerContextAdmission.TryAcquire(_owners, owner, out var lease))
                return Denied("continuation-restore-authority-unavailable");
            using (lease)
            {
                var target = capability.InspectRestoreTarget(owner.Owner, candidate.Snapshot.Workspace.Id);
                if (target.Outcome != WorkspaceContinuationRestoreOutcome.Available || target.Target is null)
                    return Denied("continuation-target-unavailable", target);
                if (target.Target.Exists && target.Target.SnapshotDigest == candidate.SnapshotDigest)
                    return Denied("continuation-already-current",
                        target with { Outcome = WorkspaceContinuationRestoreOutcome.AlreadyCurrent });
                if (target.Target.Exists && candidate.Snapshot.Workspace.ContentRevision <= target.Target.ContentRevision)
                    return Denied("continuation-target-revision-conflict",
                        target with { Outcome = WorkspaceContinuationRestoreOutcome.Conflict });
                if (!SourcesMatch(owner.Owner, candidate.Snapshot.Workspace, evaluated.SourceDigest!))
                    return Denied("continuation-sources-changed");
                Guid operation = Guid.NewGuid();
                string digest = BuildAdmissionDigest(operation, owner, target.Target,
                    candidate.SnapshotDigest, evaluated.SourceDigest!);
                transferred = true;
                return new(_issuer, owner, captured, operation, digest, candidate.SnapshotDigest,
                    evaluated.SourceDigest, expires, target, maximumBytes);
            }
        }
        finally { if (!transferred) CryptographicOperations.ZeroMemory(captured); }

        WorkspaceContinuationRestoreReview Denied(string blocker, WorkspaceContinuationRestoreResult? result = null)
            => new(_issuer, owner, null, Guid.Empty, null, null, null, expires,
                result is null ? new(WorkspaceContinuationRestoreOutcome.Rejected, Blockers: [blocker])
                    : result with { Blockers = [blocker] });
    }

    public WorkspaceContinuationRestoreResult Confirm(WorkspaceContinuationRestoreReview review,
        bool explicitlyConfirmed, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(review);
        if (!explicitlyConfirmed) return new(WorkspaceContinuationRestoreOutcome.Rejected,
            Blockers: ["explicit-review-required"]);
        byte[]? captured = review.Consume(_issuer);
        if (captured is null) return new(WorkspaceContinuationRestoreOutcome.ReviewConsumed);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_clock.GetUtcNow() >= review.ExpiresAtUtc)
                return new(WorkspaceContinuationRestoreOutcome.ReviewExpired);
            // Recompute all present drafts at confirmation; a review's hashes
            // are not authority for a changed rule environment.
            var evaluated = _evaluator.Evaluate(review.Owner, captured, review.MaximumBytes);
            if (!evaluated.CurrentDraftChecksPassed || evaluated.Candidate is null
                || evaluated.Candidate.SnapshotDigest != review.SnapshotDigest
                || evaluated.SourceDigest != review.SourceDigest)
                return new(WorkspaceContinuationRestoreOutcome.Rejected, Blockers: ["continuation-review-stale"]);
            if (_store is not IWorkspaceContinuationRestoreCapability { SupportsWorkspaceContinuationRestore: true } capability
                || !OwnerContextAdmission.TryAcquire(_owners, review.Owner, out var lease))
                return new(WorkspaceContinuationRestoreOutcome.Unavailable);
            using (lease)
            using (var admission = new WorkspaceContinuationRestoreAdmission(review, captured, review.MaximumBytes, lease,
                       () => SourcesMatch(review.Owner.Owner, evaluated.Candidate.Snapshot.Workspace, review.SourceDigest!),
                       _clock, cancellationToken, evaluated.Candidate.Snapshot.Workspace.ContentRevision,
                       evaluated.Candidate.Snapshot.Workspace.SavedRevision))
                return capability.RestoreContinuation(admission);
        }
        catch (OperationCanceledException) { return new(WorkspaceContinuationRestoreOutcome.Canceled); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // No automatic second write. An unobserved result is recovered only
            // through the local operation receipt, even if the target is missing.
            return new(WorkspaceContinuationRestoreOutcome.Unavailable, Blockers: ["restore-outcome-requires-recovery"]);
        }
        finally { CryptographicOperations.ZeroMemory(captured); }
    }

    public WorkspaceContinuationRestoreResult Recover(OwnerContextStamp owner, CharacterWorkspaceId id,
        Guid operationId, string admissionDigest)
    {
        if (_store is not IWorkspaceContinuationRestoreCapability { SupportsWorkspaceContinuationRestore: true } capability
            || operationId == Guid.Empty || !DelegatedGmCharacterEditLedgerValidator.IsSha256(admissionDigest)
            || !OwnerContextAdmission.TryAcquire(_owners, owner, out var lease))
            return new(WorkspaceContinuationRestoreOutcome.Unavailable);
        using (lease) return capability.RecoverContinuationRestore(owner.Owner, id, operationId, admissionDigest);
    }

    /// <summary>
    /// Matches an already recovered local receipt to its exact reviewed existing predecessor.
    /// This is structural proof matching, not owner admission or permission to restore again.
    /// </summary>
    public static bool MatchesReviewedPredecessor(OwnerContextStamp originalOwner,
        WorkspaceContinuationRestoreTarget predecessor, WorkspaceContinuationRestoreReceipt receipt)
    {
        if (!originalOwner.IsValid
            || originalOwner.Owner.UsesLocalSingleUserValue && !originalOwner.Owner.IsLocalSingleUser
            || predecessor is null || receipt is null || !predecessor.Exists
            || predecessor.OwnerId != originalOwner.Owner.NormalizedValue
            || string.IsNullOrWhiteSpace(predecessor.WorkspaceId.Value)
            || predecessor.WorkspaceId.Value.Any(character => !(char.IsLetterOrDigit(character) || character is '-' or '_'))
            || !Guid.TryParseExact(predecessor.IncarnationId, "N", out var incarnation)
            || incarnation == Guid.Empty || incarnation.ToString("N") != predecessor.IncarnationId
            || predecessor.ContentRevision <= 0
            || predecessor.SavedRevision < 0 || predecessor.SavedRevision > predecessor.ContentRevision
            || !DelegatedGmCharacterEditLedgerValidator.IsSha256(predecessor.SnapshotDigest)
            || predecessor.SlotGeneration is not null
                && (!Guid.TryParseExact(predecessor.SlotGeneration, "N", out var generation)
                    || generation == Guid.Empty || generation.ToString("N") != predecessor.SlotGeneration)
            || receipt.IncarnationId == predecessor.IncarnationId
            || receipt.ContentRevision <= predecessor.ContentRevision
            || receipt.SnapshotDigest == predecessor.SnapshotDigest)
            return false;

        // Keep every ordinary durable receipt guard, including the canonical sha256:
        // source digest, revision bounds and nondefault UTC timestamp.
        var history = new WorkspaceLocalHistory(receipt.IncarnationId, receipt.ContentRevision, receipt.SnapshotDigest)
            { LastRestore = receipt };
        // Hash the original target verbatim; the successful restore rotates its live slot.
        return history.IsValid(receipt.ContentRevision)
            && receipt.AdmissionDigest == BuildAdmissionDigest(receipt.OperationId, originalOwner, predecessor,
                receipt.SnapshotDigest, receipt.SourceDigest);
    }

    private static string BuildAdmissionDigest(Guid operation, OwnerContextStamp owner,
        WorkspaceContinuationRestoreTarget target, string candidate, string source)
        => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { Contract = "chummer.local-continuation-restore-admission/v1", Operation = operation,
                Owner = owner, Target = target, Candidate = candidate, Source = source })));

    private bool SourcesMatch(OwnerScope owner, WorkspaceDocumentSnapshot snapshot, string expectedDigest)
    {
        try
        {
            var workspace = new WorkspaceStoredDocument(snapshot.Id, snapshot.Document,
                snapshot.ContentRevision, snapshot.SavedRevision, snapshot.LastUpdatedUtc);
            WorkspaceDocument document = workspace.Document;
            if (string.Equals(document.RulesetId, "sr6", StringComparison.Ordinal))
                return WorkspaceContinuationCandidateEvaluator.TryCaptureSr6Authority(
                    workspace, owner, _sr6Validator, out var authorityDigest) && authorityDigest == expectedDigest;
            ICharacterSourceDataContext? current = _sources.TryCreateContext(document.Content);
            return current is not null && WorkspaceContinuationSourceCapture.TryCapture(current, document.Content, _lifeModules,
                out var observed, document.AuxiliaryState.CharacterCreationPrerequisiteDraft, workspace, _sources)
                && observed.Digest == expectedDigest;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException
            or UnauthorizedAccessException or System.Xml.XmlException or JsonException or FormatException
            or OverflowException or NullReferenceException or NotSupportedException) { return false; }
    }
}
