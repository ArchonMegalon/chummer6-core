using System.Security.Cryptography;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

// Generated default contracts for the closed display reader's three roots.
// The auxiliary graph keeps its existing shared/deferred serializer. Resolve it
// as a leaf instead of putting a converter in Options.Converters, so generated
// writers for the containing snapshots remain eligible. No snapshot, digest,
// owner, source, or evaluation result is retained by these metadata objects.
internal sealed class WorkspaceDisplayReadJsonResolver8827
    : System.Text.Json.Serialization.Metadata.IJsonTypeInfoResolver
{
    private readonly WorkspaceDisplayReadJsonContext8827 context = new();

    public System.Text.Json.Serialization.Metadata.JsonTypeInfo? GetTypeInfo(
        Type type, JsonSerializerOptions options)
        => type == typeof(WorkspaceDocumentAuxiliaryState)
            ? System.Text.Json.Serialization.Metadata.JsonMetadataServices.CreateValueInfo<WorkspaceDocumentAuxiliaryState>(
                options, new WorkspaceDocumentAuxiliaryStateJsonConverter())
            : ((System.Text.Json.Serialization.Metadata.IJsonTypeInfoResolver)context).GetTypeInfo(type, options);
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(
    GenerationMode = System.Text.Json.Serialization.JsonSourceGenerationMode.Default)]
[System.Text.Json.Serialization.JsonSerializable(typeof(WorkspaceDocument))]
[System.Text.Json.Serialization.JsonSerializable(typeof(WorkspaceStoredDocument))]
[System.Text.Json.Serialization.JsonSerializable(typeof(WorkspaceCurrentRuleEnvironmentBinding))]
internal sealed partial class WorkspaceDisplayReadJsonContext8827
    : System.Text.Json.Serialization.JsonSerializerContext;

// Typed adapter to the separately owned canonical Application admission. No callback,
// portable digest, importer result or public success DTO can issue this capability.
internal sealed class PrivateCurrentRuleEnvironmentAdmission
{
    private readonly WorkspaceStoredDocument _current;
    private readonly CharacterCreationRuleSourceCapture _capture;
    private readonly ICharacterFileQueries _queries;
    private readonly CharacterCurrentRuleEnvironmentExecution _execution;
    private readonly RestoreSemanticOperation3287.Observation? _operationObservation;
    internal IReadOnlyList<string> Diagnostics { get; }
    internal IReadOnlyList<string> DescribeUpdateFrom(PrivateCurrentRuleEnvironmentAdmission previous)
        => _execution.DescribeUpdateFrom(previous._execution);

    internal CharacterCurrentRuleEffectComparison? CompareCalculatedUpdateFrom(
        PrivateCurrentRuleEnvironmentAdmission previous, CancellationToken cancellationToken)
        => _operationObservation is { } after && previous._operationObservation is { } before
            && ReferenceEquals(after.Operation, before.Operation)
            ? after.Operation.Compare(after, before, cancellationToken)
            : ReferenceEquals(_queries, previous._queries)
            ? _execution.CompareRuleEffectsFrom(previous._execution,
                previous._current, previous._capture, _current, _capture, _queries, cancellationToken)
            : null;

    internal CharacterRuleEffectComparisonDisplay? CompareAmendOnlyFrom(
        PrivateCurrentRuleEnvironmentAdmission? previous, CharacterCurrentRuleEffectComparison? branch,
        out string? unavailableReason, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        unavailableReason = "amend-only-isolated-calculation-unavailable";
        if (previous is null || branch is null
            || _operationObservation is not { } after || previous._operationObservation is not { } before
            || !ReferenceEquals(after.Operation, before.Operation)
            || !Chummer.Infrastructure.Xml.FileSystemCharacterSourceDataResolver.HasIsolatedOperationEnvironment3287)
            return null;
        // Keep the existing operation's exact witnesses, owner and expiry fences.
        // Only its concrete detached issuers can lend retained inputs to this display.
        after.Operation.Validate(after, cancellationToken);
        before.Operation.Validate(before, cancellationToken);
        CharacterCreationRuleSourceCapture? temporaryCapture = null;
        try
        {
            var display = _execution.CompareAmendOnlyFrom(previous._execution, branch,
                out unavailableReason, out temporaryCapture, cancellationToken);
            after.Operation.Validate(after, cancellationToken);
            before.Operation.Validate(before, cancellationToken);
            if (!Chummer.Infrastructure.Xml.FileSystemCharacterSourceDataResolver.HasIsolatedOperationEnvironment3287)
            {
                unavailableReason = "amend-only-isolated-calculation-unavailable";
                return null;
            }
            return display;
        }
        finally
        {
            // A recapture, when needed, owns independent bytes and never escapes the
            // synchronous calculation. Do not retire either admitted branch's capture.
            if (temporaryCapture is not null)
                Chummer.Infrastructure.Xml.FileSystemCharacterSourceDataResolver.RetireOperationInputs3287(temporaryCapture);
        }
    }

    private PrivateCurrentRuleEnvironmentAdmission(WorkspaceStoredDocument current,
        CharacterCreationRuleSourceCapture capture, ICharacterFileQueries queries,
        CharacterCurrentRuleEnvironmentExecution execution, IReadOnlyList<string> diagnostics,
        RestoreSemanticOperation3287.Observation? operationObservation = null)
        => (_current, _capture, _queries, _execution, Diagnostics, _operationObservation)
            = (current, capture, queries, execution, diagnostics.ToArray(), operationObservation);

    internal static bool TryAdmit(WorkspaceContinuationSnapshot snapshot, CharacterCreationRuleSourceCapture capture,
        WorkspaceCurrentRuleEnvironmentBinding environment, ICharacterFileQueries queries,
        CancellationToken cancellationToken, out PrivateCurrentRuleEnvironmentAdmission? admission,
        out IReadOnlyList<string> blockers)
        => TryAdmit(snapshot, capture, environment, queries, cancellationToken, out admission, out blockers, null);

    internal static bool TryAdmit(WorkspaceContinuationSnapshot snapshot, CharacterCreationRuleSourceCapture capture,
        WorkspaceCurrentRuleEnvironmentBinding environment, ICharacterFileQueries queries,
        CancellationToken cancellationToken, out PrivateCurrentRuleEnvironmentAdmission? admission,
        out IReadOnlyList<string> blockers, CurrentReadEvaluation? currentRead,
        RestoreSemanticOperation3287? operation = null, RestoreSemanticRole3287 role = RestoreSemanticRole3287.Incoming,
        ICharacterCreationRuleSourceRecovery? recovery = null)
    {
        try
        {
            bool result = TryAdmitCore3287(snapshot, capture, environment, queries, cancellationToken,
                out admission, out blockers, currentRead, operation, role, recovery);
            if (!result) operation?.Invalidate();
            return result;
        }
        catch { operation?.Invalidate(); throw; }
    }

    private static bool TryAdmitCore3287(WorkspaceContinuationSnapshot snapshot, CharacterCreationRuleSourceCapture capture,
        WorkspaceCurrentRuleEnvironmentBinding environment, ICharacterFileQueries queries,
        CancellationToken cancellationToken, out PrivateCurrentRuleEnvironmentAdmission? admission,
        out IReadOnlyList<string> blockers, CurrentReadEvaluation? currentRead,
        RestoreSemanticOperation3287? operation, RestoreSemanticRole3287 role,
        ICharacterCreationRuleSourceRecovery? recovery)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (currentRead is not null && operation is not null) throw WorkspacePrivateRuleSourceClosure.Rejected();
        admission = null;
        var actual = WorkspacePrivateRuleSourceClosure.DescribeCurrentEnvironment(snapshot, capture,
            environment.ExecutionProfile, environment.ExecutionProfileFingerprint, environment.AdmissionDiagnostics);
        if (!JsonSerializer.SerializeToUtf8Bytes(actual).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(environment)))
            throw WorkspacePrivateRuleSourceClosure.Rejected();
        var workspace = snapshot.Workspace;
        var current = new WorkspaceStoredDocument(workspace.Id, workspace.Document,
            workspace.ContentRevision, workspace.SavedRevision, workspace.LastUpdatedUtc);
        current = currentRead?.BindCompleteReadContext(current) ?? current;
        CharacterCurrentRuleEnvironmentExecution? execution;
        IReadOnlyList<string> diagnostics;
        var observation = operation?.Observe(role, snapshot, capture, environment, queries, recovery);
        if (observation is not null)
        {
            execution = observation.Execution;
            diagnostics = observation.Blockers;
        }
        else
        {
            // An operation evaluates its own detached observation and validates
            // that observation's history. Do not replay an unused second copy
            // before it; direct/display evaluation still validates this copy.
            // Even a read-only ammunition preview can enter a full historical
            // replay here. Let the caller retire it before the owner lease drains.
            current = current.WithValidatedCreationReceiptHistory(recovery, cancellationToken);
            if (currentRead is null)
            {
                var result = CharacterCurrentRuleEnvironmentAdmission.AdmitCurrentEnvironment(current, capture, queries, cancellationToken);
                execution = result.Execution;
                diagnostics = result.Blockers;
            }
            else execution = currentRead.Evaluate(snapshot.OwnerId, current, capture, environment, queries, cancellationToken, out diagnostics);
        }
        if (execution is null)
        {
            blockers = diagnostics.Count == 0 ? ["current-rule-environment-canonical-admission-unavailable"] : diagnostics.ToArray();
            return false;
        }
        if (environment.ExecutionProfile is null || environment.ExecutionProfileFingerprint is null
            || execution.ExecutionProfile != environment.ExecutionProfile
            || execution.ExecutionProfileFingerprint != environment.ExecutionProfileFingerprint
            || execution.CaptureDigest != environment.CaptureDigest
            || execution.CompatibilityProfile != environment.CompatibilityProfile
            || execution.RequiredPackageSetDigest != environment.RequiredPackageSetDigest
            || !diagnostics.SequenceEqual(environment.AdmissionDiagnostics, StringComparer.Ordinal))
        {
            blockers = ["current-rule-environment-interpretation-mismatch"];
            return false;
        }
        cancellationToken.ThrowIfCancellationRequested();
        admission = new(current, capture, queries, execution, diagnostics, observation);
        blockers = diagnostics.ToArray();
        return true;
    }

    internal void Revalidate(CancellationToken cancellationToken)
        => Revalidate(cancellationToken, null);

    internal void Revalidate(CancellationToken cancellationToken, CurrentReadEvaluation? currentRead)
    {
        if (_operationObservation is { } observation)
        {
            observation.Operation.Validate(observation, cancellationToken);
            return;
        }
        if (currentRead is null
            ? !_execution.Revalidate(_current, _capture, _queries, cancellationToken)
            : !currentRead.Revalidate(_execution, _current, _capture, _queries, cancellationToken))
            throw WorkspacePrivateRuleSourceClosure.Rejected();
    }

    internal void ValidateOperationAfterLiveFence3287(CancellationToken cancellationToken)
    {
        if (_operationObservation is { } observation)
            observation.Operation.Validate(observation, cancellationToken);
    }

    internal void InvalidateOperationObservation3287() => _operationObservation?.Operation.Invalidate();

    // Created only by display observations, synchronous previews or retained-resolver reads.
    // Each use remains synchronous under live owner/workspace leases; a chooser may own
    // the exact observation across reads, with fresh source/record fences at each use.
    // Recovery still reads live files at every boundary; no restore/write path receives this.
    internal sealed class CurrentReadEvaluation : IDisposable
    {
        // Metadata only. Every observation still serializes the complete current
        // document and auxiliary graph afresh, with the existing default wire
        // contract. No byte, property, getter or comparison is omitted.
        private static readonly JsonSerializerOptions ReadSnapshotOptions8170 = CreateReadSnapshotOptions8170();

        private static JsonSerializerOptions CreateReadSnapshotOptions8170()
        {
            // Keep the same default wire policy and opaque auxiliary leaf,
            // but do not discover the remaining display graph by reflection on
            // the first owner-bound roster read. Every value is still serialized
            // afresh at every comparison; this resolver retains metadata only.
            return new JsonSerializerOptions
            {
                TypeInfoResolver = new WorkspaceDisplayReadJsonResolver8827()
            };
        }

        private readonly string _owner;
        private readonly string _recordDigest;
        private readonly CharacterWorkspaceId _id;
        private readonly long _revision, _saved;
        private readonly byte[] _document, _environment;
        private readonly ICharacterFileQueries _queries;
        private readonly WorkspaceStoredDocument? _completeRead;
        private readonly CancellationToken _readCancellation;
        private readonly bool _frozenTransaction1139;
        private readonly List<(byte[] Current, CharacterCurrentRuleEnvironmentAdmissionResult Result)> _observations = [];
        private bool _active = true;
        internal DateTimeOffset LastUpdatedUtc { get; }

        // Immutable decoded archives belong only to this display invocation.
        // Every borrower supplies freshly read bytes and the complete validated
        // reference. Before a display loan is attached, retain at most two
        // catalogs, each at most 8 MiB; the loan absorbs these into its budget.
        // Other history, larger archives and sourcebook envelopes keep the
        // ordinary decode path.
        // No resolver or authority is cached, and no lifetime is extended.
        internal FileWorkspaceStore.RetainedRuleSourceWorkspace.ConditionReadCaptureLoan? ConditionLoan { get; set; }
        private const int MaximumDecodedCaptures8168 = 2;
        private const int MaximumDecodedCaptureBytes8168 = 8 * 1024 * 1024;
        private readonly Dictionary<string, (CharacterCreationRetainedRuleSourceReference Reference,
            byte[] Bytes, CharacterCreationRuleSourceCapture Capture)> _decodedCaptures8168 = new(StringComparer.Ordinal);

        private void RequireCaptureOwner8168(string owner, CharacterWorkspaceId id, ICharacterFileQueries queries)
        {
            _readCancellation.ThrowIfCancellationRequested();
            if (_active && owner == _owner && id == _id && ReferenceEquals(queries, _queries)) return;
            Dispose();
            throw WorkspacePrivateRuleSourceClosure.Rejected();
        }

        internal CharacterCreationRuleSourceCapture? BorrowDecodedCapture8168(string owner,
            CharacterWorkspaceId id, ICharacterFileQueries queries,
            CharacterCreationRetainedRuleSourceReference reference, ReadOnlySpan<byte> freshlyReadBytes)
        {
            RequireCaptureOwner8168(owner, id, queries);
            if (!_decodedCaptures8168.TryGetValue(reference.CaptureDigest, out var decoded)) return null;
            if (decoded.Reference == reference
                && freshlyReadBytes.SequenceEqual(decoded.Bytes)
                && decoded.Capture.IntegrityDigest == reference.CaptureDigest)
                return decoded.Capture;
            // A changed observation cannot be refreshed or revived by restoring
            // original bytes. The containing display read also retires on failure.
            Dispose();
            throw WorkspacePrivateRuleSourceClosure.Rejected();
        }

        internal void RememberDecodedCapture8168(string owner, CharacterWorkspaceId id,
            ICharacterFileQueries queries, CharacterCreationRetainedRuleSourceReference reference,
            ReadOnlySpan<byte> freshlyReadBytes, CharacterCreationRuleSourceCapture capture)
        {
            RequireCaptureOwner8168(owner, id, queries);
            // Only the store's closed import factory reaches this method. Keep
            // sourcebook envelopes and large archives on their ordinary path.
            // An owned display loan is the evaluation's sole capture budget.
            if (ConditionLoan is { RetainsDisplayCaptures: true }
                || capture.SourcebookSelection is not null || freshlyReadBytes.Length > MaximumDecodedCaptureBytes8168)
                return;
            if (_decodedCaptures8168.ContainsKey(reference.CaptureDigest) || freshlyReadBytes.Length != reference.ByteLength
                || capture.IntegrityDigest != reference.CaptureDigest)
            {
                Dispose();
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            }
            if (_decodedCaptures8168.Count >= MaximumDecodedCaptures8168) return;
            _decodedCaptures8168.Add(reference.CaptureDigest, (reference, freshlyReadBytes.ToArray(), capture));
        }

        internal void TransferDecodedCaptures8168(FileWorkspaceStore.RetainedRuleSourceWorkspace recovery)
        {
            if (ConditionLoan is not { RetainsDisplayCaptures: true } loan)
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            try
            {
                foreach (var decoded in _decodedCaptures8168.Values)
                    loan.RememberDisplayCapture(recovery, decoded.Reference, decoded.Bytes, decoded.Capture);
            }
            finally { ClearDecodedCapture8168(); }
        }

        private void ClearDecodedCapture8168()
        {
            foreach (var decoded in _decodedCaptures8168.Values)
                CryptographicOperations.ZeroMemory(decoded.Bytes);
            _decodedCaptures8168.Clear();
        }



        internal CurrentReadEvaluation(string owner, WorkspaceDocumentSnapshot workspace,
            WorkspaceCurrentRuleEnvironmentBinding environment, ICharacterFileQueries queries, string recordDigest,
            WorkspaceStoredDocument? completeRead = null, CancellationToken cancellationToken = default, bool frozenTransaction1139 = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _readCancellation = cancellationToken;
            _frozenTransaction1139 = frozenTransaction1139;
            (_owner, _id, _revision, _saved, _queries) = (owner, workspace.Id, workspace.ContentRevision, workspace.SavedRevision, queries);
            _recordDigest = recordDigest;
            _completeRead = completeRead;
            LastUpdatedUtc = workspace.LastUpdatedUtc;
            _document = JsonSerializer.SerializeToUtf8Bytes(workspace.Document, ReadSnapshotOptions8170);
            _environment = JsonSerializer.SerializeToUtf8Bytes(environment, ReadSnapshotOptions8170);
        }

        // Only the store supplies this private record candidate. It grants no
        // read or write authority: the ordinary read validates the ledger and
        // Evaluate later requires the entire final stored result to match.
        internal WorkspaceStoredDocument BindCompleteReadContext(WorkspaceStoredDocument current)
        {
            _readCancellation.ThrowIfCancellationRequested();
            if (_completeRead is null) return current;
            if (!Matches(current, _queries) || !Matches(_completeRead, _queries)
                || current.LocalHistory is not null || current.HasDelegatedGmHistory
                || current.DelegatedGmHistorySegmentStarts.Count != 0)
            {
                Dispose();
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            }
            return _completeRead;
        }

        internal void ValidateRecord(string owner, CharacterWorkspaceId id, string recordDigest)
        {
            _readCancellation.ThrowIfCancellationRequested();
            if (_active && owner == _owner && id == _id && recordDigest == _recordDigest) return;
            Dispose();
            throw WorkspacePrivateRuleSourceClosure.Rejected();
        }

        private bool Matches(WorkspaceStoredDocument current, ICharacterFileQueries queries)
            => _active && ReferenceEquals(_queries, queries) && current.Id == _id
                && current.ContentRevision == _revision && current.SavedRevision == _saved
                && current.LastUpdatedUtc == LastUpdatedUtc
                && _document.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(current.Document, ReadSnapshotOptions8170));

        internal CharacterCurrentRuleEnvironmentExecution? Evaluate(string owner, WorkspaceStoredDocument current,
            CharacterCreationRuleSourceCapture capture, WorkspaceCurrentRuleEnvironmentBinding environment,
            ICharacterFileQueries queries, CancellationToken cancellationToken, out IReadOnlyList<string> blockers)
        {
            using var readLifetime = CancellationTokenSource.CreateLinkedTokenSource(_readCancellation, cancellationToken);
            cancellationToken = readLifetime.Token;
            cancellationToken.ThrowIfCancellationRequested();
            blockers = ["current-rule-environment-display-observation-changed"];
            if (!Matches(current, queries) || owner != _owner
                || !_environment.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(environment, ReadSnapshotOptions8170)))
            { Dispose(); return null; }
            byte[] exactCurrent = JsonSerializer.SerializeToUtf8Bytes(current, ReadSnapshotOptions8170);
            foreach (var observation in _observations)
            {
                if (!exactCurrent.AsSpan().SequenceEqual(observation.Current)) continue;
                if (!RevalidateEvidence1139(observation.Result.Execution!, current, capture, queries, cancellationToken))
                { Dispose(); return null; }
                blockers = observation.Result.Blockers;
                return observation.Result.Execution;
            }
            // Every boundary receives the same exact document, revisions and file
            // timestamp. A second distinct observation is not the same current read.
            if (_observations.Count >= 1) { Dispose(); return null; }
            var result = CharacterCurrentRuleEnvironmentAdmission.AdmitCurrentEnvironment(current, capture, queries, cancellationToken);
            blockers = result.Blockers;
            if (result.Execution is null) { Dispose(); return null; }
            if (capture.SourcebookSelection is null)
                _observations.Add((exactCurrent, result));
            return result.Execution;
        }

        internal bool Revalidate(CharacterCurrentRuleEnvironmentExecution execution, WorkspaceStoredDocument current,
            CharacterCreationRuleSourceCapture capture, ICharacterFileQueries queries, CancellationToken cancellationToken)
        {
            using var readLifetime = CancellationTokenSource.CreateLinkedTokenSource(_readCancellation, cancellationToken);
            cancellationToken = readLifetime.Token;
            cancellationToken.ThrowIfCancellationRequested();
            if (!Matches(current, queries)) { Dispose(); return false; }
            if (capture.SourcebookSelection is not null)
                return execution.Revalidate(current, capture, queries, cancellationToken);
            byte[] exactCurrent = JsonSerializer.SerializeToUtf8Bytes(current, ReadSnapshotOptions8170);
            bool valid = _observations.Any(observation => ReferenceEquals(observation.Result.Execution, execution)
                    && exactCurrent.AsSpan().SequenceEqual(observation.Current))
                && RevalidateEvidence1139(execution, current, capture, queries, cancellationToken);
            if (!valid) Dispose();
            return valid;
        }

        private bool RevalidateEvidence1139(CharacterCurrentRuleEnvironmentExecution execution,
            WorkspaceStoredDocument current, CharacterCreationRuleSourceCapture capture,
            ICharacterFileQueries queries, CancellationToken cancellationToken)
            => _frozenTransaction1139
                ? execution.RevalidateFrozenTransaction(current, capture, queries, cancellationToken)
                : execution.RevalidateDisplayObservation(current, capture, queries, cancellationToken);

        // A condition pair carries only private calculation evidence and detached
        // identity bytes. It never carries this read, its complete record, decoded
        // archive cache or capture loan into the next workspace lease.
        internal ConditionPreviewCalculation? CaptureConditionPreviewCalculation(CancellationToken cancellationToken)
        {
            _readCancellation.ThrowIfCancellationRequested();
            cancellationToken.ThrowIfCancellationRequested();
            if (!_active || _observations.Count != 1) return null;
            var observation = _observations[0];
            return observation.Result.Execution?.CanRetainConditionPreviewCalculation(cancellationToken) == true
                ? new(_owner, _recordDigest, _queries, _environment.ToArray(), observation.Current.ToArray(), observation.Result)
                : null;
        }

        internal sealed class ConditionPreviewCalculation(string owner, string recordDigest, ICharacterFileQueries queries,
            byte[] environment, byte[] current, CharacterCurrentRuleEnvironmentAdmissionResult result)
        {
            internal void LendTo(CurrentReadEvaluation read, CancellationToken cancellationToken)
            {
                read._readCancellation.ThrowIfCancellationRequested();
                cancellationToken.ThrowIfCancellationRequested();
                if (!read._active || read._observations.Count != 0 || read._completeRead is null
                    || owner != read._owner || recordDigest != read._recordDigest || !ReferenceEquals(queries, read._queries)
                    || !environment.AsSpan().SequenceEqual(read._environment)
                    || !current.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(read._completeRead, ReadSnapshotOptions8170)))
                {
                    read.Dispose();
                    throw WorkspacePrivateRuleSourceClosure.Rejected();
                }
                // Evaluate still requires the fresh, fully validated stored result
                // and recovered source bytes, then revalidates the private issuer.
                read._observations.Add((current, result));
            }
        }

        public void Dispose()
        {
            _active = false;
            ConditionLoan?.Dispose();
            _observations.Clear();
            ClearDecodedCapture8168();
        }
    }

    internal CharacterCreationFoundationFinalizationPreview? QuoteLifeModuleFinalization(
        CharacterCreationFoundationFinalizationPreviewRequest request, CancellationToken cancellationToken)
    {
        // QuoteLifeModuleFinalization performs fresh Reevaluate itself, then verifies
        // the retained archive again before returning. The store retains its final
        // owner, source and record checks after the quote.
        return _execution.QuoteLifeModuleFinalization(_current, _capture, _queries, request, cancellationToken);
    }

    internal CharacterCurrentLifeModuleFinalizationPreparation? PrepareLifeModuleFinalization(
        OwnerScope owner, CharacterCreationFoundationFinalizationConfirmRequest request, CancellationToken cancellationToken)
    {
        // The canonical preparation freshly reevaluates this exact context before
        // building the transaction, then revalidates it again before returning.
        // The store still repeats preparation at the final publication fence.
        return _execution.PrepareLifeModuleFinalization(owner, _current, _capture, _queries, request, cancellationToken);
    }

    internal static bool TryAdmit(WorkspacePrivateRuleSourceClosure.Decoded decoded, ICharacterFileQueries queries,
        CancellationToken cancellationToken, out PrivateCurrentRuleEnvironmentAdmission? admission, out IReadOnlyList<string> blockers,
        RestoreSemanticOperation3287? operation = null, RestoreSemanticRole3287 role = RestoreSemanticRole3287.Incoming,
        WorkspacePrivateRuleSourceClosure.IncomingCompletion? incoming = null)
    {
        admission = null;
        blockers = [];
        using var recovery = new WorkspacePrivateRuleSourceClosure.ObservationRecovery(decoded, queries);
        using var projection = incoming?.Bind(decoded, recovery, cancellationToken);
        return decoded.CurrentEnvironment is not { } environment || TryAdmit(decoded.Snapshot,
            decoded.Captures[environment.CaptureDigest], environment, queries, cancellationToken, out admission, out blockers,
            null, operation, role, (ICharacterCreationRuleSourceRecovery?)projection ?? recovery);
    }
}

/// <summary>Single-use, process-local custody review. Never serialize this object as a command.</summary>
public sealed class WorkspacePrivateRuleSourceClosureRestoreReview : IDisposable
{
    private byte[]? _bytes;
    internal object Issuer { get; }
    internal OwnerContextStamp Owner { get; }
    internal string? TargetRecordDigest { get; }
    internal string? RoamingBaseDigest { get; init; }
    internal bool CaptureOnly { get; init; }
    public Guid OperationId { get; }
    public string? AdmissionDigest { get; }
    public WorkspacePrivateRuleSourceClosureBinding Binding { get; }
    public DateTimeOffset ExpiresAtUtc { get; }
    public WorkspaceContinuationRestoreResult Result { get; }
    // Display observations only. Confirm never consumes these caller-visible graphs.
    public WorkspaceContinuationExport? PreviewContinuation { get; internal set; }
    public WorkspaceCurrentRuleEnvironmentBinding? PreviewCurrentEnvironment { get; internal set; }
    public CharacterFileSummary? PreviewCharacter { get; internal set; }
    // Issuer-owned fingerprint of every portable preview observation. Display
    // DTOs remain untrusted; only the private bytes can renew this observation.
    internal string? PortablePreviewDigest { get; set; }
    public WorkspaceRuleUpdatePreview? UpdatePreview { get; internal init; }
    internal PrivateRuleUpdateOriginal? UpdateOriginal { get; init; }
    internal PrivateAuthoredRuleSourceFence? AuthoredSource { get; init; }
    internal PrivateRuleResolution? LocalResolution { get; init; }
    internal Guid? AlternativeOperation { get; init; }
    public WorkspaceContinuationExport? ProposedContinuation => LocalResolution?.Export();
    public WorkspaceRuleEnvironmentTransfer? ProposedTransfer => LocalResolution is { } local
        ? new(WorkspaceRuleEnvironmentTransfer.SchemaV1, local.Binding, local.Length) : null;

    internal WorkspacePrivateRuleSourceClosureRestoreReview(object issuer, OwnerContextStamp owner,
        byte[]? bytes, WorkspacePrivateRuleSourceClosureBinding binding, DateTimeOffset expires,
        WorkspaceContinuationRestoreResult result, string? targetRecordDigest = null,
        Guid operationId = default, string? admissionDigest = null)
    {
        Issuer = issuer; Owner = owner; _bytes = bytes; Binding = binding; ExpiresAtUtc = expires;
        Result = result; TargetRecordDigest = targetRecordDigest;
        OperationId = operationId; AdmissionDigest = admissionDigest;
    }

    internal byte[]? Consume(object issuer) => ReferenceEquals(issuer, Issuer)
        ? Interlocked.Exchange(ref _bytes, null) : null;
    public void Dispose()
    {
        var bytes = Interlocked.Exchange(ref _bytes, null);
        if (bytes is not null) CryptographicOperations.ZeroMemory(bytes);
        UpdateOriginal?.Dispose();
        LocalResolution?.Dispose();
    }
    public override string ToString() => nameof(WorkspacePrivateRuleSourceClosureRestoreReview);
}

// Only the synchronous Core restore/resume paths issue a permit. No callback or wire DTO grants authority.
internal sealed class PrivateClosureReviewExpiredException()
    : InvalidOperationException("private-closure-review-expired");

internal sealed class PrivateClosureRestoreAdmission : IDisposable
{
    private readonly IOwnerContextLease _lease;
    private readonly TimeProvider _clock;
    private readonly CancellationToken _cancellation;
    private readonly DateTimeOffset _expires;
    private bool _disposed;
    // Computation only, confined to this Confirm for a new target or local source capture.
    internal RestoreSemanticOperation3287? NewWorkspaceStorageSemantics { get; init; }
    internal WorkspacePrivateRuleSourceClosure.IncomingCompletion? LocalCompletion { get; init; }
    // Native first-use immediately follows Confirm with its admitted Play read.
    // That read must match Receipt before returning any authority to the caller.
    internal bool DeferLocalCaptureReopen { get; init; }
    internal OwnerContextStamp Owner { get; }
    internal WorkspaceContinuationRestoreTarget Target { get; }
    internal string TargetRecordDigest { get; }
    internal string? RoamingBaseDigest { get; }
    internal bool CaptureOnly { get; }
    internal WorkspacePrivateRuleSourceClosureBinding Binding { get; }
    internal PrivateCurrentRuleEnvironmentAdmission? CurrentEnvironment { get; }
    internal FileWorkspaceStore.PrivateClosureResumeStaging? ResumeStaging { get; }
    internal WorkspaceContinuationRestoreReceipt Receipt { get; }
    internal PrivateRuleUpdateOriginal? UpdateOriginal { get; }
    private readonly PrivateCurrentRuleEnvironmentAdmission? _originalAdmission;
    private readonly PrivateAuthoredRuleSourceFence? _authoredSource;
    private readonly PrivateCurrentRuleEnvironmentAdmission? _chosenAdmission;
    internal WorkspacePrivateRuleSourceClosureBinding? ChosenBinding { get; }
    internal byte[]? ChosenBytes { get; }
    internal Guid? AlternativeOperation { get; }

    internal PrivateClosureRestoreAdmission(WorkspacePrivateRuleSourceClosureRestoreReview review,
        IOwnerContextLease lease, TimeProvider clock, CancellationToken cancellation,
        PrivateCurrentRuleEnvironmentAdmission? currentEnvironment = null,
        PrivateCurrentRuleEnvironmentAdmission? originalAdmission = null,
        PrivateRuleUpdateOriginal? updateOriginal = null,
        PrivateRuleResolution? localResolution = null, byte[]? chosenBytes = null,
        PrivateCurrentRuleEnvironmentAdmission? chosenAdmission = null, DateTimeOffset? publicationExpires = null)
    {
        Owner = review.Owner; Target = review.Result.Target!; TargetRecordDigest = review.TargetRecordDigest!;
        RoamingBaseDigest = review.RoamingBaseDigest;
        CaptureOnly = review.CaptureOnly;
        Binding = localResolution?.Binding ?? review.Binding;
        ChosenBinding = localResolution is null ? null : review.Binding;
        AlternativeOperation = review.AlternativeOperation;
        ChosenBytes = localResolution is null ? null : chosenBytes;
        _chosenAdmission = chosenAdmission;
        if (localResolution is not null && (updateOriginal is null || originalAdmission is null || chosenBytes is null || chosenAdmission is null
            || review.LocalResolution?.Binding != localResolution.Binding)) throw WorkspacePrivateRuleSourceClosure.Rejected();
        _lease = lease; _clock = clock; _cancellation = cancellation;
        _expires = publicationExpires ?? review.ExpiresAtUtc;
        CurrentEnvironment = currentEnvironment;
        UpdateOriginal = updateOriginal;
        _originalAdmission = originalAdmission;
        _authoredSource = review.AuthoredSource;
        if ((UpdateOriginal is null) != (originalAdmission is null)) throw WorkspacePrivateRuleSourceClosure.Rejected();
        Receipt = new(review.OperationId, review.AdmissionDigest!, Binding.ContinuationDigest,
            Binding.ClosureDigest, Guid.NewGuid().ToString("N"), Binding.ContentRevision,
            Binding.SavedRevision, clock.GetUtcNow());
    }

    // Resume uses a NEW live owner/canonical admission for the SAME original
    // receipt. No Review is constructed or consumed and no incarnation is minted.
    internal PrivateClosureRestoreAdmission(OwnerContextStamp owner, IOwnerContextLease lease,
        TimeProvider clock, DateTimeOffset expires, CancellationToken cancellation,
        WorkspaceContinuationRestoreTarget target, WorkspacePrivateRuleSourceClosureBinding binding,
        WorkspaceContinuationRestoreReceipt receipt, PrivateCurrentRuleEnvironmentAdmission current,
        FileWorkspaceStore.PrivateClosureResumeStaging staging)
    {
        if (target.Exists || target.SlotGeneration is not null || target.OwnerId != owner.Owner.NormalizedValue
            || target.WorkspaceId != binding.WorkspaceId || binding.OwnerId != owner.Owner.NormalizedValue
            || receipt.SourceDigest != binding.ClosureDigest || receipt.SnapshotDigest != binding.ContinuationDigest
            || receipt.ContentRevision != binding.ContentRevision || receipt.SavedRevision != binding.SavedRevision)
            throw WorkspacePrivateRuleSourceClosure.Rejected();
        Owner = owner; _lease = lease; _clock = clock; _expires = expires; _cancellation = cancellation;
        Target = target; TargetRecordDigest = CharacterCreationFinalizationDigest.Compute<object?>(null);
        Binding = binding; Receipt = receipt; CurrentEnvironment = current; ResumeStaging = staging;
    }

    internal void ValidateFinalFence()
    {
        try
        {
            _cancellation.ThrowIfCancellationRequested();
            CurrentEnvironment?.Revalidate(_cancellation);
            _originalAdmission?.Revalidate(_cancellation);
            _chosenAdmission?.Revalidate(_cancellation);
            _authoredSource?.Validate(_cancellation);
            if (_disposed || _lease.Stamp != Owner)
                throw new InvalidOperationException("private-closure-admission-no-longer-live");
            if (_clock.GetUtcNow() >= _expires) throw new PrivateClosureReviewExpiredException();
            // The original lease/clock check above may invoke host callbacks.
            // Finish with owned-input checks after those callbacks as well. Cold
            // admissions do no additional work here; their independent path stays.
            CurrentEnvironment?.ValidateOperationAfterLiveFence3287(_cancellation);
            _originalAdmission?.ValidateOperationAfterLiveFence3287(_cancellation);
            _chosenAdmission?.ValidateOperationAfterLiveFence3287(_cancellation);
            ResumeStaging?.ValidateFinalFence();
        }
        catch { InvalidateOperation(); throw; }
    }
    // The resumed writer invokes this AFTER its last retained-source/staging
    // reads, immediately before publication under the existing owner/workspace
    // leases. Keep this fence free of canonical/source/staging I/O.
    internal void ValidateLiveAuthorityFence()
    {
        try
        {
            _cancellation.ThrowIfCancellationRequested();
            // Read the clock before the lease so a clock callback cannot hide a
            // revoked owner. The real owner lease serializes account changes.
            bool expired = _clock.GetUtcNow() >= _expires;
            if (_disposed || _lease.Stamp != Owner)
                throw new InvalidOperationException("private-closure-admission-no-longer-live");
            if (expired) throw new PrivateClosureReviewExpiredException();
            _cancellation.ThrowIfCancellationRequested();
        }
        catch { InvalidateOperation(); throw; }
    }

    private void InvalidateOperation()
    {
        CurrentEnvironment?.InvalidateOperationObservation3287();
        _originalAdmission?.InvalidateOperationObservation3287();
        _chosenAdmission?.InvalidateOperationObservation3287();
    }
    public void Dispose() { _disposed = true; InvalidateOperation(); }
}

/// <summary>
/// Same-owner private restore. V1 remains custody-only; V2 requires typed canonical admission.
/// Neither path grants campaign authority or source-specific copying permission.
/// The host must explicitly enable retained storage and authenticate source-specific copy admission.
/// </summary>
public sealed partial class WorkspacePrivateRuleSourceClosureRestoreService
{
    private static readonly System.Diagnostics.ActivitySource PortableReviewTimings1810 = new("Chummer.Workspaces.PortableReview");
    private readonly FileWorkspaceStore _store;
    private readonly IOwnerContextAccessor _owners;
    private readonly ICharacterFileQueries _queries;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _lifetime;
    private readonly object _issuer = new();

    public WorkspacePrivateRuleSourceClosureRestoreService(FileWorkspaceStore store, IOwnerContextAccessor owners,
        ICharacterFileQueries queries, TimeProvider? clock = null, TimeSpan? reviewLifetime = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _owners = owners ?? throw new ArgumentNullException(nameof(owners));
        _queries = queries ?? throw new ArgumentNullException(nameof(queries));
        _clock = clock ?? TimeProvider.System;
        _lifetime = reviewLifetime ?? TimeSpan.FromMinutes(5);
        if (_lifetime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(reviewLifetime));
    }

    public WorkspacePrivateRuleSourceClosureRestoreReview Review(OwnerContextStamp owner,
        ReadOnlyMemory<byte> bytes, WorkspacePrivateRuleSourceClosureBinding expected,
        CancellationToken cancellationToken = default)
        => ReviewCore(owner, bytes, expected, false, cancellationToken);

    /// <summary>Prepares display metadata from the restore review's verified decode.
    /// Preview graphs never grant admission and Confirm always reads its private bytes again.</summary>
    public WorkspacePrivateRuleSourceClosureRestoreReview ReviewWithPreview(OwnerContextStamp owner,
        ReadOnlyMemory<byte> bytes, WorkspacePrivateRuleSourceClosureBinding expected,
        CancellationToken cancellationToken = default)
    {
        var review = ReviewCore(owner, bytes, expected, false, cancellationToken, includePreview: true);
        if (review.PreviewContinuation is not null) return review;
        // Only the early authority refusal skipped preparation. Do not replay a
        // failed decode/summary merely to fill display metadata.
        if (review.Result.Blockers?.Contains("private-closure-authority-unavailable") != true)
        {
            review.Dispose();
            if (review.Result.Outcome == WorkspaceContinuationRestoreOutcome.Canceled)
                throw new OperationCanceledException(cancellationToken);
            throw WorkspacePrivateRuleSourceClosure.Rejected();
        }
        byte[]? captured = null;
        try
        {
            // Early authority/target-support refusals precede decoding. Preserve the
            // old client's display-only preview for these denials without granting
            // or retrying admission. Invalid carriers still fail like Import did.
            cancellationToken.ThrowIfCancellationRequested();
            if (bytes.IsEmpty || bytes.Length > WorkspacePrivateRuleSourceClosureBinding.MaximumBytes)
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            captured = bytes.ToArray();
            var candidate = WorkspacePrivateRuleSourceClosure.DecodeForRestore(captured, expected, _queries, cancellationToken);
            var environment = candidate.CurrentEnvironment
                ?? throw new InvalidDataException("Current rule environment is required.");
            var summary = _queries.ParseSummary(new(candidate.Snapshot.Workspace.Document.Content));
            cancellationToken.ThrowIfCancellationRequested();
            review.PreviewContinuation = new(candidate.Snapshot, candidate.Binding.ContinuationDigest);
            review.PreviewCurrentEnvironment = environment;
            review.PreviewCharacter = summary;
            return review;
        }
        catch (Exception error) when (WorkspacePrivateRuleSourceClosure.IsFailure(error))
        { review.Dispose(); throw WorkspacePrivateRuleSourceClosure.Rejected(); }
        catch { review.Dispose(); throw; }
        finally { if (captured is not null) CryptographicOperations.ZeroMemory(captured); }
    }

    internal WorkspacePrivateRuleSourceClosureRestoreReview ReviewLocalCapture(OwnerContextStamp owner,
        ReadOnlyMemory<byte> bytes, WorkspacePrivateRuleSourceClosureBinding expected,
        CancellationToken cancellationToken)
        => ReviewCore(owner, bytes, expected, false, cancellationToken, captureOnly: true);

    // First native Play freezes this runner's own sources without presenting a
    // detached review. Keep target/closure checks, then let the ordinary Confirm
    // perform fresh canonical admission before any write. The unadmitted review
    // never escapes this synchronous call or enables a Play control.
    internal WorkspaceContinuationRestoreResult CaptureLocalImmediately(OwnerContextStamp owner,
        ReadOnlyMemory<byte> bytes, WorkspacePrivateRuleSourceClosureBinding expected,
        CancellationToken cancellationToken = default, RestoreSemanticOperation3287? initialSemantics = null)
    {
        initialSemantics?.BeginInitialConfirm(owner);
        using var review = ReviewCore(owner, bytes, expected, false, cancellationToken,
            captureOnly: true, deferLocalCaptureAdmission: true);
        return review.Result.Outcome == WorkspaceContinuationRestoreOutcome.Available
            ? ConfirmCore(review, true, false, cancellationToken, deferLocalCaptureReopen: true,
                initialSemantics: initialSemantics) : review.Result;
    }

    // Only the roaming bridge requests this path. A persisted successful sync base,
    // the exact unchanged local continuation and Core's final record fence are all
    // required. A larger remote revision alone never permits replacement.
    internal WorkspacePrivateRuleSourceClosureRestoreReview ReviewRoaming(OwnerContextStamp owner,
        ReadOnlyMemory<byte> bytes, WorkspacePrivateRuleSourceClosureBinding expected,
        CancellationToken cancellationToken)
        => ReviewCore(owner, bytes, expected, true, cancellationToken);

    private WorkspacePrivateRuleSourceClosureRestoreReview ReviewCore(OwnerContextStamp owner,
        ReadOnlyMemory<byte> bytes, WorkspacePrivateRuleSourceClosureBinding expected, bool roaming,
        CancellationToken cancellationToken, bool captureOnly = false, bool includePreview = false,
        bool deferLocalCaptureAdmission = false)
    {
        using var reviewTiming = PortableReviewTimings1810.StartActivity("portable-core-review");
        ArgumentNullException.ThrowIfNull(expected);
        if (deferLocalCaptureAdmission && (!captureOnly || roaming || includePreview))
            throw WorkspacePrivateRuleSourceClosure.Rejected();
        var expires = _clock.GetUtcNow() + _lifetime;
        byte[]? captured = null;
        bool transferred = false;
        WorkspaceContinuationExport? previewContinuation = null;
        WorkspaceCurrentRuleEnvironmentBinding? previewEnvironment = null;
        CharacterFileSummary? previewCharacter = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_store.SupportsWorkspacePrivateRuleSourceClosureRestore || bytes.IsEmpty
                || bytes.Length > WorkspacePrivateRuleSourceClosureBinding.MaximumBytes
                || expected.ArchiveCount <= 0 || expected.OwnerId != owner.Owner.NormalizedValue
                || !TryAcquire(owner, out var lease))
                return Denied("private-closure-authority-unavailable");
            using (lease)
            {
                using var history = WorkspacePrivateRuleSourceClosureCompletion.BeginHistoryObservation();
                captured = bytes.ToArray();
                WorkspacePrivateRuleSourceClosure.Decoded candidate;
                using var incoming = captureOnly && !roaming && !deferLocalCaptureAdmission
                    ? new WorkspacePrivateRuleSourceClosure.IncomingCompletion(Normalize(owner.Owner), _queries) : null;
                using (PortableReviewTimings1810.StartActivity("portable-core-decode"))
                    candidate = WorkspacePrivateRuleSourceClosure.DecodeForRestore(captured, expected, _queries, cancellationToken, incoming);
                if (includePreview)
                {
                    using var previewTiming = PortableReviewTimings1810.StartActivity("portable-core-preview");
                    // One private decode, under the same owner lease and query instance
                    // as canonical admission. Only metadata escapes after all review
                    // fences finish; no accepted execution or decoded source is cached.
                    previewEnvironment = candidate.CurrentEnvironment
                        ?? throw new InvalidDataException("Current rule environment is required.");
                    previewCharacter = _queries.ParseSummary(new(candidate.Snapshot.Workspace.Document.Content));
                    previewContinuation = new(candidate.Snapshot, candidate.Binding.ContinuationDigest);
                }
                PrivateCurrentRuleEnvironmentAdmission? current = null;
                IReadOnlyList<string> blockers = [];
                if (!deferLocalCaptureAdmission)
                {
                    bool admitted;
                    using (PortableReviewTimings1810.StartActivity("portable-core-admission"))
                        admitted = PrivateCurrentRuleEnvironmentAdmission.TryAdmit(candidate, _queries, cancellationToken, out current, out blockers,
                            incoming: incoming);
                    if (!admitted) return DeniedMany(blockers);
                }
                incoming?.Dispose();
                // This flag selects target policy only. It never grants execution;
                // Confirm always decodes and admits the captured bytes afresh.
                bool hasCurrentEnvironment = deferLocalCaptureAdmission
                    ? candidate.CurrentEnvironment is not null : current is not null;
                // Inspect remains a single read; timing grants no cached authority.
                FileWorkspaceStore.PrivateClosureRestoreTarget observed;
                using (PortableReviewTimings1810.StartActivity("portable-core-target"))
                    observed = _store.InspectPrivateClosureRestoreTarget(Normalize(owner.Owner), expected.WorkspaceId);
                var target = observed.Result with { Blockers = blockers };
                if (target.Outcome != WorkspaceContinuationRestoreOutcome.Available || target.Target is null)
                    return Denied("private-closure-target-unavailable", target);
                if (target.Target.Exists && target.Target.SnapshotDigest == expected.ContinuationDigest
                    && (observed.Binding == expected || captureOnly && observed.HasCurrentEnvironment))
                    return Denied("private-closure-already-current",
                        target with { Outcome = WorkspaceContinuationRestoreOutcome.AlreadyCurrent });
                var sync = roaming ? _store.ReadRoamingConnectionForReview(owner, expected.WorkspaceId) : null;
                string? roamingBase = sync is { CommonBase: not null, Publication: null, Adoption: null, Capture: null }
                    && sync.Owner.Owner == owner.Owner && sync.LocalBaseDigest == target.Target.SnapshotDigest
                    ? sync.LocalBaseDigest : null;
                if (captureOnly)
                {
                    // Persist custody of a NEW local capture without changing a
                    // character or any portable state. Historical/active captures
                    // cannot be relabeled through this entrypoint.
                    if (!target.Target.Exists || observed.HasCurrentEnvironment || observed.Binding is not null
                        || !hasCurrentEnvironment || target.Target.SnapshotDigest != expected.ContinuationDigest)
                        return Denied("private-closure-local-capture-changed");
                    roamingBase = target.Target.SnapshotDigest;
                }
                if (observed.HasUnprovenCurrentEnvironmentBase(hasCurrentEnvironment) && roamingBase is null)
                    return Denied("private-closure-common-base-unproven",
                        target with { Outcome = WorkspaceContinuationRestoreOutcome.Conflict });
                // This path grants custody only. Never retire an existing non-custody workspace
                // without an explicit current-source admission/activation contract.
                if (target.Target.Exists && observed.Binding is null && !hasCurrentEnvironment)
                    return Denied("private-closure-current-source-admission-required",
                        target with { Outcome = WorkspaceContinuationRestoreOutcome.Rejected });
                if (target.Target.Exists && expected.ContentRevision <= target.Target.ContentRevision
                    && !captureOnly && (roamingBase is null || !observed.IsRoamingCheckpointAdvance(candidate.Snapshot)))
                    return Denied("private-closure-target-revision-conflict",
                        target with { Outcome = WorkspaceContinuationRestoreOutcome.Conflict });
                if (candidate.Snapshot.Workspace.LastUpdatedUtc.Offset != TimeSpan.Zero)
                    return Denied("continuation-timestamp-representation-unsupported");
                cancellationToken.ThrowIfCancellationRequested();
                if (lease!.Stamp != owner)
                    return Denied("private-closure-review-expired");
                Guid operation = Guid.NewGuid();
                string digest = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                    new { Contract = !hasCurrentEnvironment ? "chummer.private-closure-custody-restore/v1" : "chummer.current-rule-environment-restore/v1", Operation = operation,
                        Owner = owner, Target = target.Target, observed.RecordDigest, Binding = expected, RoamingBaseDigest = roamingBase, CaptureOnly = captureOnly,
                        ByteLength = captured.Length })));
                // The decision window starts only when the immutable review is ready.
                // Decoding, frozen-rule admission and target/preview preparation are
                // receiver work, before there is a decision the caller can make. This
                // is the sole issuance: Confirm still consumes it once and enforces
                // this same deadline through semantic and publication fences.
                expires = _clock.GetUtcNow() + _lifetime;
                cancellationToken.ThrowIfCancellationRequested();
                if (lease.Stamp != owner)
                    return Denied("private-closure-review-expired");
                transferred = true;
                return WithPreview(new(_issuer, owner, captured, expected, expires, target, observed.RecordDigest, operation, digest)
                    { RoamingBaseDigest = roamingBase, CaptureOnly = captureOnly });
            }
        }
        catch (OperationCanceledException) { return Denied("private-closure-canceled", new(WorkspaceContinuationRestoreOutcome.Canceled)); }
        catch (Exception e) when (IsFailure(e)) { return Denied("private-closure-invalid-or-unavailable"); }
        finally { if (!transferred && captured is not null) CryptographicOperations.ZeroMemory(captured); }

        WorkspacePrivateRuleSourceClosureRestoreReview DeniedMany(IReadOnlyList<string> blockers)
            => WithPreview(new(_issuer, owner, null, expected, expires, new(WorkspaceContinuationRestoreOutcome.Rejected, Blockers: blockers.ToArray())));

        WorkspacePrivateRuleSourceClosureRestoreReview Denied(string blocker, WorkspaceContinuationRestoreResult? result = null)
            => WithPreview(new(_issuer, owner, null, expected, expires,
                (result ?? new(WorkspaceContinuationRestoreOutcome.Rejected)) with { Blockers = [blocker] }));

        WorkspacePrivateRuleSourceClosureRestoreReview WithPreview(WorkspacePrivateRuleSourceClosureRestoreReview review)
        {
            review.PreviewContinuation = previewContinuation;
            review.PreviewCurrentEnvironment = previewEnvironment;
            review.PreviewCharacter = previewCharacter;
            if (includePreview && review.Result.Outcome == WorkspaceContinuationRestoreOutcome.Available
                && previewContinuation is not null && previewEnvironment is not null && previewCharacter is not null)
                review.PortablePreviewDigest = PortablePreviewDigest(review, previewContinuation,
                    previewEnvironment, previewCharacter, review.Result, review.TargetRecordDigest);
            return review;
        }
    }

    public WorkspaceContinuationRestoreResult Confirm(WorkspacePrivateRuleSourceClosureRestoreReview review,
        bool explicitlyConfirmed, CancellationToken cancellationToken = default)
        => ConfirmCore(review, explicitlyConfirmed, false, cancellationToken);

    /// <summary>Revalidates the exact portable preview before its one authorized
    /// mutation. Reading and read-only preparation do not consume the publication
    /// window. Changed observations require a new explicit review.</summary>
    public WorkspaceContinuationRestoreResult ConfirmPortableReview(WorkspacePrivateRuleSourceClosureRestoreReview review,
        bool explicitlyConfirmed, CancellationToken cancellationToken = default)
        => ConfirmCore(review, explicitlyConfirmed, true, cancellationToken);

    private static string PortablePreviewDigest(WorkspacePrivateRuleSourceClosureRestoreReview review,
        WorkspaceContinuationExport? continuation, WorkspaceCurrentRuleEnvironmentBinding? environment,
        CharacterFileSummary? character, WorkspaceContinuationRestoreResult result, string? targetRecordDigest)
        => CharacterCreationFinalizationDigest.Compute(new
        {
            review.Owner, review.Binding, review.OperationId, review.AdmissionDigest,
            TargetRecordDigest = targetRecordDigest, Result = result,
            Continuation = continuation, Environment = environment, Character = character
        });

    private WorkspaceContinuationRestoreResult ConfirmCore(WorkspacePrivateRuleSourceClosureRestoreReview review,
        bool explicitlyConfirmed, bool renewPortablePreview, CancellationToken cancellationToken,
        bool deferLocalCaptureReopen = false, RestoreSemanticOperation3287? initialSemantics = null)
    {
        ArgumentNullException.ThrowIfNull(review);
        if (initialSemantics is not null && !deferLocalCaptureReopen)
            throw WorkspacePrivateRuleSourceClosure.Rejected();
        if (deferLocalCaptureReopen && (!review.CaptureOnly || renewPortablePreview
            || review.UpdateOriginal is not null || review.LocalResolution is not null))
            throw WorkspacePrivateRuleSourceClosure.Rejected();
        if (!explicitlyConfirmed && review.UpdateOriginal is null)
        {
            if (renewPortablePreview)
            {
                var canceled = review.Consume(_issuer);
                if (canceled is null) return new(WorkspaceContinuationRestoreOutcome.ReviewConsumed);
                CryptographicOperations.ZeroMemory(canceled);
                review.Dispose();
                return new(WorkspaceContinuationRestoreOutcome.Canceled);
            }
            return new(WorkspaceContinuationRestoreOutcome.Rejected, Blockers: ["explicit-review-required"]);
        }

        var bytes = review.Consume(_issuer);
        if (bytes is null) return new(WorkspaceContinuationRestoreOutcome.ReviewConsumed);
        if (!explicitlyConfirmed)
        {
            CryptographicOperations.ZeroMemory(bytes);
            review.UpdateOriginal?.Dispose();
            review.LocalResolution?.Dispose();
            return new(WorkspaceContinuationRestoreOutcome.Canceled)
            { RuleUpdate = new(review.OperationId, review.AdmissionDigest!, PrivateRuleUpdateOriginal.Decision, WorkspaceRuleUpdateState.NoMutation) };
        }
        using var originalCopy = review.UpdateOriginal is { } reviewedOriginal
            ? new PrivateRuleUpdateOriginal(reviewedOriginal.Bytes.ToArray(), reviewedOriginal.Binding, reviewedOriginal.LastUpdatedUtc) : null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool renew = renewPortablePreview && review.PortablePreviewDigest is not null
                && review.Result.Outcome == WorkspaceContinuationRestoreOutcome.Available
                && review.UpdateOriginal is null && review.AuthoredSource is null && review.LocalResolution is null
                && !review.CaptureOnly && review.RoamingBaseDigest is null;
            if (!renew && _clock.GetUtcNow() >= review.ExpiresAtUtc)
                return NoWrite(new(WorkspaceContinuationRestoreOutcome.ReviewExpired));
            if (renew && review.PortablePreviewDigest != PortablePreviewDigest(review, review.PreviewContinuation,
                    review.PreviewCurrentEnvironment, review.PreviewCharacter, review.Result, review.TargetRecordDigest))
                return NoWrite(new(WorkspaceContinuationRestoreOutcome.Conflict, Blockers: ["portable-reviewed-content-changed"]));
            if (!_store.SupportsWorkspacePrivateRuleSourceClosureRestore || !TryAcquire(review.Owner, out var lease))
                return NoWrite(new(WorkspaceContinuationRestoreOutcome.Unavailable));
            using (lease)
            {
                // Decode and canonical admission validate the same exact history
                // on this synchronous stack. Reuse its earned prefix only here;
                // Confirm never inherits review-time execution or validation.
                using var history = WorkspacePrivateRuleSourceClosureCompletion.BeginHistoryObservation();
                // First Play has no detached user decision: ReviewCore and Confirm
                // are one synchronous capture. Its source preparation can exceed
                // a review window on a slow device. Keep every fresh admission,
                // then start the bounded write window after that read-only work.
                // Public confirmations always own a new operation. Only the
                // immediate first-origin call can supply its live export stack.
                using var independentSemantics = initialSemantics is null
                    ? new RestoreSemanticOperation3287(lease!, review.Owner, _clock,
                        renew || deferLocalCaptureReopen ? null : review.ExpiresAtUtc, cancellationToken) : null;
                var semantics = initialSemantics ?? independentSemantics!;
                if (review.AuthoredSource is { } authoredSource && !authoredSource.IsCurrent(cancellationToken))
                    return NoWrite(new(WorkspaceContinuationRestoreOutcome.Conflict,
                        Blockers: ["rule-update-staged-source-changed"]));
                using var incoming = review.CaptureOnly && review.UpdateOriginal is null && review.AuthoredSource is null
                    && review.LocalResolution is null && review.RoamingBaseDigest == review.Binding.ContinuationDigest
                    ? new WorkspacePrivateRuleSourceClosure.IncomingCompletion(Normalize(review.Owner.Owner), _queries) : null;
                var candidate = WorkspacePrivateRuleSourceClosure.DecodeForRestore(bytes, review.Binding, _queries, cancellationToken, incoming);
                if (!PrivateCurrentRuleEnvironmentAdmission.TryAdmit(candidate, _queries, cancellationToken, out var current, out var blockers,
                        semantics, incoming: incoming))
                    return NoWrite(new(WorkspaceContinuationRestoreOutcome.Rejected, Blockers: blockers));
                PrivateCurrentRuleEnvironmentAdmission? originalAdmission = null;
                if (originalCopy is { } original)
                {
                    var prior = WorkspacePrivateRuleSourceClosure.DecodeForRestore(original.Bytes, original.Binding, _queries, cancellationToken);
                    if (!PrivateCurrentRuleEnvironmentAdmission.TryAdmit(prior, _queries, cancellationToken, out originalAdmission, out blockers, semantics, RestoreSemanticRole3287.Original)
                        || originalAdmission is null) return NoWrite(new(WorkspaceContinuationRestoreOutcome.Rejected, Blockers: blockers));

                    // Recalculate the exact chosen branch, before preparing any new local
                    // revision. A display DTO (or a digest of one) is never an admission.
                    var calculated = current?.CompareCalculatedUpdateFrom(originalAdmission, cancellationToken);
                    if (calculated is null || review.UpdatePreview?.Calculated is not { } reviewedCalculated
                        || CharacterCreationFinalizationDigest.Compute(calculated.Display)
                            != CharacterCreationFinalizationDigest.Compute(reviewedCalculated))
                        return NoWrite(new(WorkspaceContinuationRestoreOutcome.Conflict,
                            Blockers: ["rule-update-calculated-observation-changed"]));
                    if (review.Result.Target is not { } reviewedTarget
                        || ComputeRuleUpdateReviewDigest(review.OperationId, review.Owner, reviewedTarget,
                            review.TargetRecordDigest, review.Binding, original.Binding, bytes, original.Bytes,
                            review.UpdatePreview, review.LocalResolution?.Binding, review.AlternativeOperation)
                            != review.AdmissionDigest)
                        return NoWrite(new(WorkspaceContinuationRestoreOutcome.Conflict,
                            Blockers: ["rule-update-reviewed-inputs-changed"]));
                }
                using var local = review.LocalResolution is { } prepared
                    ? PrivateRuleResolution.Prepare(candidate, review.Result.Target!, prepared.CreatedAtUtc, _store, _queries, cancellationToken, semantics, prepared)
                    : null;
                var chosenAdmission = local is null ? null : current;
                if (local is not null)
                {
                    if (local.Binding != review.LocalResolution!.Binding)
                        return NoWrite(new(WorkspaceContinuationRestoreOutcome.Conflict, Blockers: ["rule-resolution-source-changed"]));
                    candidate = local.Decode(_queries, cancellationToken);
                    if (!PrivateCurrentRuleEnvironmentAdmission.TryAdmit(candidate, _queries, cancellationToken, out current, out blockers, semantics, RestoreSemanticRole3287.Local)
                        || current is null) return NoWrite(new(WorkspaceContinuationRestoreOutcome.Rejected, Blockers: blockers));
                }
                DateTimeOffset? publicationExpires = null;
                if (renew)
                {
                    // This entire phase is read-only. Compare all displayed data,
                    // the target's record/slot/revisions, and the original owner.
                    // Never reread a picker path or replace the operation identity.
                    var observed = _store.InspectPrivateClosureRestoreTarget(Normalize(review.Owner.Owner), review.Binding.WorkspaceId);
                    var continuation = new WorkspaceContinuationExport(candidate.Snapshot, candidate.Binding.ContinuationDigest);
                    var character = _queries.ParseSummary(new(candidate.Snapshot.Workspace.Document.Content));
                    if (observed.Result.Outcome != WorkspaceContinuationRestoreOutcome.Available
                        || review.PortablePreviewDigest != PortablePreviewDigest(review, review.PreviewContinuation,
                            review.PreviewCurrentEnvironment, review.PreviewCharacter, review.Result, review.TargetRecordDigest)
                        || review.PortablePreviewDigest != PortablePreviewDigest(review, continuation,
                            candidate.CurrentEnvironment, character, review.Result with { Target = observed.Result.Target }, observed.RecordDigest))
                        return NoWrite(new(WorkspaceContinuationRestoreOutcome.Conflict, Blockers: ["portable-reviewed-content-changed"]));
                }
                if (renew || deferLocalCaptureReopen)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    publicationExpires = _clock.GetUtcNow() + _lifetime;
                    if (lease!.Stamp != review.Owner) return NoWrite(new(WorkspaceContinuationRestoreOutcome.Conflict));
                    semantics.BeginPublicationWindow(publicationExpires.Value);
                }
                using var admission = new PrivateClosureRestoreAdmission(review, lease!, _clock, cancellationToken,
                    current, originalAdmission, originalCopy, local, bytes, chosenAdmission, publicationExpires)
                {
                    DeferLocalCaptureReopen = deferLocalCaptureReopen,
                    LocalCompletion = review.Result.Target!.Exists && current is not null ? incoming : null,
                    // A first local source freeze also writes one exact incoming record.
                    // Reuse only that record's deterministic storage calculation between
                    // the write checks; owner, target, archive and publication fences still
                    // run at each boundary. No review-time execution crosses into Confirm.
                    NewWorkspaceStorageSemantics = (!review.Result.Target!.Exists || review.CaptureOnly) && review.UpdateOriginal is null
                        && local is null ? semantics : null
                };
                // The file store revalidates this admission on entry and before publication.
                var result = _store.RestorePrivateClosure(admission, candidate);
                return review.UpdateOriginal is null ? result : result with
                {
                    RuleUpdate = new(review.OperationId, review.AdmissionDigest!, PrivateRuleUpdateOriginal.Decision,
                        result.Outcome == WorkspaceContinuationRestoreOutcome.Applied
                            ? WorkspaceRuleUpdateState.CommittedUpdate
                            : _store.RecoverRuleUpdateProgress(Normalize(review.Owner.Owner), review.Binding.WorkspaceId,
                                review.OperationId, review.AdmissionDigest!)?.State ?? WorkspaceRuleUpdateState.NoMutation)
                };
            }
        }
        catch (OperationCanceledException) { return NoWrite(new(WorkspaceContinuationRestoreOutcome.Canceled)); }
        // Semantic admission can expire before entering the store. The store
        // handles its own publication boundary and retains uncertain outcomes.
        catch (PrivateClosureReviewExpiredException) { return NoWrite(new(WorkspaceContinuationRestoreOutcome.ReviewExpired)); }
        catch (Exception e) when (IsFailure(e))
        {
            // A storage exception may follow rename. Never issue another write from this review.
            return new(WorkspaceContinuationRestoreOutcome.Unavailable, Blockers: ["restore-outcome-requires-recovery"])
            {
                RuleUpdate = review.UpdateOriginal is null ? null
                    : new(review.OperationId, review.AdmissionDigest!, PrivateRuleUpdateOriginal.Decision, WorkspaceRuleUpdateState.Unknown)
            };
        }
        finally { CryptographicOperations.ZeroMemory(bytes); review.UpdateOriginal?.Dispose(); review.LocalResolution?.Dispose(); }

        WorkspaceContinuationRestoreResult NoWrite(WorkspaceContinuationRestoreResult result)
            => review.UpdateOriginal is null ? result : result with
            { RuleUpdate = new(review.OperationId, review.AdmissionDigest!, PrivateRuleUpdateOriginal.Decision, WorkspaceRuleUpdateState.NoMutation) };
    }

    public WorkspaceContinuationRestoreResult ReadCompletedPortableImport(OwnerContextStamp owner,
        WorkspaceRuleEnvironmentTransfer original, Guid operationId, string admissionDigest)
    {
        if (!TryAcquire(owner, out var lease)) return new(WorkspaceContinuationRestoreOutcome.Unavailable);
        using (lease)
            return _store.ReadCompletedPortableImport(Normalize(owner.Owner), original, operationId, admissionDigest);
    }

    public WorkspaceContinuationRestoreResult Recover(OwnerContextStamp owner, CharacterWorkspaceId workspaceId,
        Guid operationId, string admissionDigest)
    {
        if (!TryAcquire(owner, out var lease)) return new(WorkspaceContinuationRestoreOutcome.Unavailable);
        using (lease)
        {
            // Receipt and progress are reconciled together under one workspace lease.
            return _store.RecoverPrivateClosureRestore(Normalize(owner.Owner), workspaceId, operationId, admissionDigest);
        }
    }

    /// <summary>
    /// Resolve only a pending ordinary import of an originally absent target.
    /// Historical metadata binds the original review; a fresh owner lease and
    /// canonical/source validation are mandatory before the original write resumes.
    /// </summary>
    public WorkspaceContinuationRestoreResult ResumeOriginalMissingTarget(OwnerContextStamp owner,
        CharacterWorkspaceId workspaceId, Guid operationId, string admissionDigest, string closureDigest,
        OwnerContextStamp originalOwner, CancellationToken cancellationToken = default)
    {
        if (!TryAcquire(owner, out var lease)) return new(WorkspaceContinuationRestoreOutcome.Unavailable);
        using (lease)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var recovered = _store.RecoverPrivateClosureRestore(Normalize(owner.Owner), workspaceId, operationId, admissionDigest);
                if (recovered.Outcome != WorkspaceContinuationRestoreOutcome.RecoveryProofMissing || recovered.RuleUpdate is not null)
                    return recovered;
                return _store.ResumePrivateClosureMissingTarget(owner, lease!, originalOwner, workspaceId,
                    operationId, admissionDigest, closureDigest, _clock, _clock.GetUtcNow() + _lifetime, cancellationToken);
            }
            catch (Exception error) when (error is OperationCanceledException || IsFailure(error))
            {
                // Includes post-rename durability failures. Preserve the journal:
                // neither cancellation nor a missing acknowledgement permits Confirm.
                return new(WorkspaceContinuationRestoreOutcome.Unavailable, Blockers: ["restore-outcome-requires-recovery"]);
            }
        }
    }

    private bool TryAcquire(OwnerContextStamp expected, out IOwnerContextLease? lease)
    {
        lease = null;
        if (!expected.IsValid || expected.Owner.UsesLocalSingleUserValue && !expected.Owner.IsLocalSingleUser
            || _owners is not IOwnerContextLeaseAccessor authority) return false;
        if (authority.TryAcquire(expected, out lease) && lease is not null && lease.Stamp == expected) return true;
        lease?.Dispose(); lease = null; return false;
    }
    private static OwnerScope Normalize(OwnerScope owner) => owner.IsLocalSingleUser ? owner : new(owner.NormalizedValue);
    private static bool IsFailure(Exception e) => WorkspacePrivateRuleSourceClosure.IsFailure(e)
        || e is WorkspacePrivateRuleSourceClosureLegacyFormatException;
}
