using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Xml;

namespace Chummer.Infrastructure.Workspaces;

internal enum RestoreSemanticRole3287 { Incoming, Original, Local, StoredNewWorkspace }

// A synchronous service stack local, never attached to a review, store, receipt,
// resolver, AsyncLocal or static cache. It replaces deterministic computation only.
internal sealed class RestoreSemanticOperation3287 : IDisposable
{
    private const int MaximumRoles = 3;
    private const int MaximumSnapshotBytes = 32 * 1024 * 1024;
    private const long MaximumRetainedInputBytes = 256L * 1024 * 1024;
    private readonly IOwnerContextLease lease;
    private readonly OwnerContextStamp owner;
    private readonly TimeProvider clock;
    private DateTimeOffset? expires;
    private readonly CancellationToken cancellation;
    private readonly int thread = Environment.CurrentManagedThreadId;
    private readonly CultureInfo culture = CultureInfo.CurrentCulture, uiCulture = CultureInfo.CurrentUICulture;
    private readonly Dictionary<RestoreSemanticRole3287, Observation> observations = [];
    private readonly HashSet<RestoreSemanticRole3287> cold = [];
    private int poisoned, busy;
    private long retainedBytes;
    private CharacterWorkspaceId? workspaceId;
    private bool initialExport, initialConfirm, nativeStorage, nativeReadback;
    internal int SemanticEvaluations { get; private set; }

    internal RestoreSemanticOperation3287(IOwnerContextLease lease, OwnerContextStamp owner,
        TimeProvider clock, DateTimeOffset? expires, CancellationToken cancellation)
        => (this.lease, this.owner, this.clock, this.expires, this.cancellation)
            = (lease, owner, clock, expires, cancellation);

    // Portable confirmation and immediate first-Play source preparation may have no deadline.
    // Enter one bounded publication window before granting store admission.
    internal void BeginPublicationWindow(DateTimeOffset deadline)
    {
        if (expires is not null) throw WorkspacePrivateRuleSourceClosure.Rejected();
        expires = deadline;
        Guard(() => true);
    }

    internal Observation? Observe(RestoreSemanticRole3287 role, WorkspaceContinuationSnapshot snapshot,
        CharacterCreationRuleSourceCapture capture, WorkspaceCurrentRuleEnvironmentBinding environment,
        ICharacterFileQueries queries, ICharacterCreationRuleSourceRecovery? recovery = null)
        => ObserveCore(role, snapshot, capture, environment, queries, recovery, allowInitialExport: false);

    // The export has no execution descriptor until it has earned its evaluation.
    // Seal that descriptor from the owned execution, never from a caller's DTO.
    internal Observation? ObserveInitialExport(WorkspaceContinuationSnapshot snapshot,
        CharacterCreationRuleSourceCapture capture, ICharacterFileQueries queries,
        ICharacterCreationRuleSourceRecovery? recovery)
        => ObserveCore(RestoreSemanticRole3287.Incoming, snapshot, capture, null, queries, recovery, allowInitialExport: true);

    // Existing native enrollment never creates an incoming/import execution.
    // Its first evaluation is already the exact mechanics-only storage snapshot
    // consumed by OpenWriteRuleSources. No observation crosses semantic roles.
    internal Observation? ObserveNativeStorage(WorkspaceContinuationSnapshot snapshot,
        CharacterCreationRuleSourceCapture capture, ICharacterFileQueries queries,
        ICharacterCreationRuleSourceRecovery? recovery = null,
        Func<WorkspaceStoredDocument, ICharacterCreationRuleSourceRecovery?, CancellationToken, WorkspaceStoredDocument>? initialCompletion = null)
    {
        var result = ObserveCore(RestoreSemanticRole3287.StoredNewWorkspace, snapshot, capture,
            null, queries, recovery, allowInitialExport: true, initialCompletion: initialCompletion);
        nativeStorage = true;
        BeginInitialConfirm(owner);
        return result;
    }

    internal void BeginInitialConfirm(OwnerContextStamp expected) => Guard(() =>
    {
        // A preexisting retained environment never offered an export evaluation;
        // it keeps the ordinary independent confirmation path in this operation.
        if (expected != owner || initialConfirm)
            throw WorkspacePrivateRuleSourceClosure.Rejected();
        initialConfirm = true;
        return true;
    });

    // Guard checks the original lease, thread, expiry, all witnesses and issuer
    // reports. Readback can borrow only an already-issued native storage observation.
    private bool HasNativeStorage1414() => nativeStorage && initialConfirm
        && observations.TryGetValue(RestoreSemanticRole3287.StoredNewWorkspace, out var stored)
        && stored.Execution is not null && stored.Blockers.Count == 0;

    internal bool CanReadNativeStorage1414() => Guard(HasNativeStorage1414);

    // Called only by the definite commit's immediate readback. Native enrollment
    // already owns four witnesses: sealed capture, fresh recapture, write-open
    // and final publication fence. Keep all four and allow this one new witness;
    // imports and ordinary enrollment retain their existing four-witness bound.
    internal bool BeginNativeReadback1414() => Guard(() =>
    {
        if (nativeReadback) throw WorkspacePrivateRuleSourceClosure.Rejected();
        if (!HasNativeStorage1414()) return false;
        nativeReadback = true;
        return true;
    });

    internal void ValidateInitialExport(Observation observation, WorkspaceContinuationSnapshot snapshot,
        CharacterCreationRuleSourceCapture freshCapture, WorkspaceCurrentRuleEnvironmentBinding environment,
        ICharacterFileQueries queries, CancellationToken ct) => Guard(() =>
    {
        ct.ThrowIfCancellationRequested();
        if (!initialExport || initialConfirm) throw WorkspacePrivateRuleSourceClosure.Rejected();
        RequireOwned(observation);
        // The exporter still recaptures live files independently. Match every
        // byte and metadata field to this operation's detached evaluation.
        observation.AddWitness(snapshot, freshCapture, environment, queries);
        return true;
    });

    private Observation? ObserveCore(RestoreSemanticRole3287 role, WorkspaceContinuationSnapshot snapshot,
        CharacterCreationRuleSourceCapture capture, WorkspaceCurrentRuleEnvironmentBinding? environment,
        ICharacterFileQueries queries, ICharacterCreationRuleSourceRecovery? recovery, bool allowInitialExport,
        Func<WorkspaceStoredDocument, ICharacterCreationRuleSourceRecovery?, CancellationToken, WorkspaceStoredDocument>? initialCompletion = null) => Guard(() =>
    {
        if (environment is null)
        {
            if (!allowInitialExport || initialExport || initialConfirm || observations.Count != 0 || cold.Count != 0)
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            initialExport = true;
        }
        else if (initialExport && !initialConfirm) throw WorkspacePrivateRuleSourceClosure.Rejected();
        if (!Enum.IsDefined(role) || snapshot.OwnerId != owner.Owner.NormalizedValue
            || workspaceId is { } id && id != snapshot.Workspace.Id) throw WorkspacePrivateRuleSourceClosure.Rejected();
        workspaceId ??= snapshot.Workspace.Id;
        if (cold.Contains(role)) return null;
        if (observations.TryGetValue(role, out var existing))
        {
            existing.AddWitness(snapshot, capture, environment!, queries);
            return existing;
        }
        // Ineligibility chooses the original independent path BEFORE issuance.
        // An issued observation may never fall back after a mismatch.
        if (!FileSystemCharacterSourceDataResolver.CanOwnOperationInputs3287(capture, queries)
            || !FileSystemCharacterSourceDataResolver.HasIsolatedOperationEnvironment3287
            || !ImmutableCulture(culture) || !ImmutableCulture(uiCulture))
        { cold.Add(role); return null; }
        byte[] snapshotBytes = [], archive = [], metadata = [], environmentBytes = [];
        Observation? observation = null;
        bool retained = false;
        try
        {
            snapshotBytes = JsonSerializer.SerializeToUtf8Bytes(snapshot);
            archive = capture.ExportPrivateInputs();
            metadata = Metadata(capture);
            environmentBytes = environment is null ? [] : JsonSerializer.SerializeToUtf8Bytes(environment);
            long bytes = (long)snapshotBytes.Length + archive.Length + metadata.Length + environmentBytes.Length;
            if (snapshotBytes.Length > MaximumSnapshotBytes || observations.Count >= MaximumRoles
                || bytes > MaximumRetainedInputBytes - retainedBytes)
            {
                cold.Add(role);
                return null;
            }
            observation = new(this, snapshot, capture, environment, queries,
                snapshotBytes, archive, metadata, environmentBytes);
            observation.ValidateInputs();
            if (!ReferenceEquals(culture, CultureInfo.CurrentCulture) || !ReferenceEquals(uiCulture, CultureInfo.CurrentUICulture))
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            observation.Evaluate(recovery, initialCompletion);
            if (environment is null)
            {
                bytes += observation.SealInitialExportEnvironment();
                if (bytes > MaximumRetainedInputBytes - retainedBytes)
                    throw WorkspacePrivateRuleSourceClosure.Rejected();
            }
            observation.ValidateInputs();
            observations.Add(role, observation);
            retainedBytes += bytes;
            retained = true;
            return observation;
        }
        finally
        {
            if (!retained)
            {
                observation?.Dispose();
                Clear(snapshotBytes, archive, metadata, environmentBytes);
            }
        }
    });

    internal void Validate(Observation observation, CancellationToken ct) => Guard(() =>
    {
        ct.ThrowIfCancellationRequested();
        RequireOwned(observation);
        return true;
    });

    internal CharacterCurrentRuleEffectComparison? Compare(Observation after, Observation before,
        CancellationToken ct) => Guard(() =>
    {
        ct.ThrowIfCancellationRequested();
        RequireOwned(after); RequireOwned(before);
        if (!FileSystemCharacterSourceDataResolver.HasIsolatedOperationEnvironment3287)
            throw WorkspacePrivateRuleSourceClosure.Rejected();
        return after.Execution?.CompareOwnedOperationEffects3287(before.Execution!, ct)
            ?? throw WorkspacePrivateRuleSourceClosure.Rejected();
    });

    private void RequireOwned(Observation observation)
    {
        if (!observations.Values.Any(value => ReferenceEquals(value, observation)))
            throw WorkspacePrivateRuleSourceClosure.Rejected();
    }

    private T Guard<T>(Func<T> action)
    {
        if (Volatile.Read(ref poisoned) != 0 || thread != Environment.CurrentManagedThreadId
            || Interlocked.CompareExchange(ref busy, 1, 0) != 0)
        { Poison(); throw WorkspacePrivateRuleSourceClosure.Rejected(); }
        try
        {
            Authority();
            foreach (var value in observations.Values) value.Validate();
            var result = action();
            Authority();
            foreach (var value in observations.Values) value.Validate();
            cancellation.ThrowIfCancellationRequested();
            if (Volatile.Read(ref poisoned) != 0 || thread != Environment.CurrentManagedThreadId
                || observations.Count != 0 && (!ReferenceEquals(culture, CultureInfo.CurrentCulture)
                    || !ReferenceEquals(uiCulture, CultureInfo.CurrentUICulture)))
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            return result;
        }
        catch { Poison(); throw; }
        finally { Volatile.Write(ref busy, 0); }
    }

    private void Authority()
    {
        cancellation.ThrowIfCancellationRequested();
        if (Volatile.Read(ref poisoned) != 0 || thread != Environment.CurrentManagedThreadId || !owner.IsValid
            || observations.Count != 0 && (!ReferenceEquals(culture, CultureInfo.CurrentCulture)
                    || !ReferenceEquals(uiCulture, CultureInfo.CurrentUICulture)))
            throw WorkspacePrivateRuleSourceClosure.Rejected();
        // Preserve expiry through the semantic check that runs before the store's
        // live fence. A generic rejection here incorrectly becomes a conflict.
        var now = clock.GetUtcNow();
        if (expires is { } deadline && now >= deadline) throw new PrivateClosureReviewExpiredException();
        if (lease.Stamp != owner) throw WorkspacePrivateRuleSourceClosure.Rejected();
        // Lease and TimeProvider are live, possibly callback-capable observations.
        cancellation.ThrowIfCancellationRequested();
        if (Volatile.Read(ref poisoned) != 0) throw WorkspacePrivateRuleSourceClosure.Rejected();
    }

    private static bool ImmutableCulture(CultureInfo value) => value.GetType() == typeof(CultureInfo)
        && value.IsReadOnly && value.NumberFormat.IsReadOnly && value.DateTimeFormat.IsReadOnly
        && value.DateTimeFormat.Calendar.IsReadOnly;
    internal void Invalidate() => Poison();
    private void Poison() => Interlocked.Exchange(ref poisoned, 1);
    public void Dispose()
    {
        Poison();
        // A foreign/reentrant call only poisons. The owning stack clears graphs on
        // unwind; never mutate its collection while it may be enumerating it.
        if (thread != Environment.CurrentManagedThreadId || Volatile.Read(ref busy) != 0) return;
        foreach (var value in observations.Values) value.Dispose();
        observations.Clear(); cold.Clear(); retainedBytes = 0;
    }
    private static byte[] Metadata(CharacterCreationRuleSourceCapture capture) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        capture.IntegrityDigest, capture.EffectivePolicyDigest, capture.CompatibilityProfile,
        capture.CompatibilityStatus, capture.RequiredPackageSetDigest, capture.RequiredRulePacks,
        capture.RequiredAssets, capture.OrderedCustomSources, capture.CompatibilityDiagnostics, capture.SourcebookSelection
    });
    private static void Clear(params byte[][] arrays)
    { foreach (var bytes in arrays) CryptographicOperations.ZeroMemory(bytes); }

    internal sealed class Observation : IDisposable
    {
        private readonly RestoreSemanticOperation3287 operation;
        private readonly ICharacterFileQueries queries;
        private readonly byte[] snapshotBytes, archive, metadata;
        private byte[] environmentBytes;
        private readonly List<(WorkspaceContinuationSnapshot Snapshot, CharacterCreationRuleSourceCapture Capture,
            WorkspaceCurrentRuleEnvironmentBinding? Environment)> witnesses = [];
        private WorkspaceContinuationSnapshot? owned;
        private CharacterCreationRuleSourceCapture? ownedCapture;
        internal CharacterCurrentRuleEnvironmentExecution? Execution { get; private set; }
        internal IReadOnlyList<string> Blockers { get; private set; } = [];
        internal RestoreSemanticOperation3287 Operation => operation;

        internal Observation(RestoreSemanticOperation3287 operation, WorkspaceContinuationSnapshot snapshot,
            CharacterCreationRuleSourceCapture capture, WorkspaceCurrentRuleEnvironmentBinding? environment,
            ICharacterFileQueries queries, byte[] snapshotBytes, byte[] archive, byte[] metadata, byte[] environmentBytes)
        {
            (this.operation, this.queries, this.snapshotBytes, this.archive, this.metadata, this.environmentBytes)
                = (operation, queries, snapshotBytes, archive, metadata, environmentBytes);
            witnesses.Add((snapshot, capture, environment));
            // Construct sealed outer records explicitly (WorkspaceDocument has
            // multiple constructors). JSON materializes every nested auxiliary and
            // receipt collection; no caller list, array, converter or resolver is retained.
            var source = snapshot.Workspace;
            var state = source.Document.State;
            var auxiliaryBytes = JsonSerializer.SerializeToUtf8Bytes(state.AuxiliaryState);
            var receiptBytes = JsonSerializer.SerializeToUtf8Bytes(snapshot.DelegatedGmCharacterEdits);
            try
            {
                var auxiliary = JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>(auxiliaryBytes)
                    ?? throw WorkspacePrivateRuleSourceClosure.Rejected();
                var receipts = JsonSerializer.Deserialize<DelegatedGmCharacterEditAuditReceipt[]>(receiptBytes)
                    ?? throw WorkspacePrivateRuleSourceClosure.Rejected();
                var document = new WorkspaceDocument(new WorkspaceDocumentState(state.RulesetId,
                    state.SchemaVersion, state.PayloadKind, state.Payload) { AuxiliaryState = auxiliary }, source.Document.Format);
                owned = new(snapshot.OwnerId, new(source.Id, document, source.LastUpdatedUtc,
                    source.ContentRevision, source.SavedRevision), receipts)
                { DelegatedGmHistorySegmentStarts = snapshot.DelegatedGmHistorySegmentStarts.ToArray() };
            }
            finally { Clear(auxiliaryBytes, receiptBytes); }
            ownedCapture = FileSystemCharacterSourceDataResolver.OwnOperationInputs3287(capture, queries, archive);
        }

        internal void AddWitness(WorkspaceContinuationSnapshot snapshot, CharacterCreationRuleSourceCapture capture,
            WorkspaceCurrentRuleEnvironmentBinding environment, ICharacterFileQueries queries)
        {
            int maximumWitnesses = operation.nativeReadback
                && operation.observations.TryGetValue(RestoreSemanticRole3287.StoredNewWorkspace, out var stored)
                && ReferenceEquals(stored, this) ? 5 : 4;
            if (!ReferenceEquals(queries, this.queries) || witnesses.Count >= maximumWitnesses)
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            Check(snapshot, capture, environment);
            // Native preparation seals its first descriptor after evaluation.
            // Upgrade that same exact input witness, retaining the stronger
            // descriptor check, instead of occupying a second witness slot.
            // The prepublication four-witness bound and all import behavior remain unchanged.
            if (operation.nativeStorage && witnesses.Count == 1
                && ReferenceEquals(witnesses[0].Snapshot, snapshot)
                && ReferenceEquals(witnesses[0].Capture, capture) && witnesses[0].Environment is null)
            {
                witnesses[0] = (snapshot, capture, environment);
                return;
            }
            if (!witnesses.Any(w => ReferenceEquals(w.Snapshot, snapshot) && ReferenceEquals(w.Capture, capture)
                && ReferenceEquals(w.Environment, environment))) witnesses.Add((snapshot, capture, environment));
        }

        internal void Evaluate(ICharacterCreationRuleSourceRecovery? recovery,
            Func<WorkspaceStoredDocument, ICharacterCreationRuleSourceRecovery?, CancellationToken, WorkspaceStoredDocument>? initialCompletion = null)
        {
            var snapshot = owned ?? throw WorkspacePrivateRuleSourceClosure.Rejected();
            var workspace = snapshot.Workspace;
            var current = new WorkspaceStoredDocument(workspace.Id, workspace.Document,
                workspace.ContentRevision, workspace.SavedRevision, workspace.LastUpdatedUtc);
            current = initialCompletion is null ? current.WithValidatedCreationReceiptHistory(recovery)
                : initialCompletion(current, recovery, operation.cancellation);
            operation.SemanticEvaluations++;
            var result = CharacterCurrentRuleEnvironmentAdmission.AdmitCurrentEnvironment(
                current, ownedCapture!, queries, operation.cancellation);
            Execution = result.Execution;
            Blockers = result.Blockers;
        }

        internal int SealInitialExportEnvironment()
        {
            if (environmentBytes.Length != 0 || owned is null || ownedCapture is null)
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            environmentBytes = JsonSerializer.SerializeToUtf8Bytes(
                WorkspacePrivateRuleSourceClosure.DescribeCurrentEnvironment(owned, ownedCapture,
                    Execution?.ExecutionProfile, Execution?.ExecutionProfileFingerprint, Blockers));
            return environmentBytes.Length;
        }

        private void Check(WorkspaceContinuationSnapshot snapshot, CharacterCreationRuleSourceCapture capture,
            WorkspaceCurrentRuleEnvironmentBinding? environment)
        {
            if (!FileSystemCharacterSourceDataResolver.CanOwnOperationInputs3287(capture, queries)
                || !snapshotBytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(snapshot))
                || !FileSystemCharacterSourceDataResolver.MatchesOperationInputs3287(capture, archive)
                || !metadata.AsSpan().SequenceEqual(Metadata(capture))
                || environment is not null
                    && !environmentBytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(environment)))
                throw WorkspacePrivateRuleSourceClosure.Rejected();
        }
        internal void ValidateInputs()
        {
            if (owned is null || ownedCapture is null
                || !snapshotBytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(owned))
                || !FileSystemCharacterSourceDataResolver.MatchesOperationInputs3287(ownedCapture, archive)
                || !metadata.AsSpan().SequenceEqual(Metadata(ownedCapture)))
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            foreach (var witness in witnesses) Check(witness.Snapshot, witness.Capture, witness.Environment);
        }
        internal void Validate()
        {
            ValidateInputs();
            if (Execution is not null && !Execution.ValidateOwnedOperationObservation3287(operation.cancellation))
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            ValidateInputs();
        }
        public void Dispose()
        {
            Clear(snapshotBytes, archive, metadata, environmentBytes);
            if (ownedCapture is not null) FileSystemCharacterSourceDataResolver.RetireOperationInputs3287(ownedCapture);
            Execution = null; Blockers = []; owned = null; ownedCapture = null; witnesses.Clear();
        }
    }
}
