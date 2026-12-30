using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Chummer.Application.Characters;
using Chummer.Application.LifeModules;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.LifeModules;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Rulesets.Sr6;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore :
    IWorkspaceStore,
    IWorkspaceStoreProjection,
    IWorkspaceStoreInventory,
    IWorkspaceStoreReadinessProbe,
    IWorkspaceAuxiliaryStateAtomicCommitCapability,
    ICharacterCreationBootstrapAtomicCreateCapability,
    ICharacterCareerReputationAtomicCommitCapability,
    ICharacterCareerQualityAtomicCommitCapability,
    ICharacterCareerInitiationAtomicCommitCapability,
    ICharacterCareerPowerAtomicCommitCapability,
    ICharacterCreationKarmaMetatypeAtomicCommitCapability, ICharacterCreationKarmaFinalizationAtomicCommitCapability,
    ICharacterCreationCompletionAtomicCommitCapability,
    ICharacterCreationLifeModuleFinalizationAtomicCommitCapability,
    ISr6CareerAttributeAtomicCommitCapability,
    ISr6PlayAtomicCommitCapability,
    ISr6CreationFoundationAtomicCommitCapability, ISr6CreationFinalizationAtomicCommitCapability, ISr6LifePathAtomicCommitCapability
{
    // Enable only together with the shape and generic-transition ledger guards below.
    static partial void VerifyNaturalRecoveryGuards(ref bool installed) { installed = true; }
    static partial void VerifyNaturalRecoveryRetainedGuards(ref bool installed) { installed = true; }
    static partial void VerifyCareerContactsGuards(ref bool installed) { installed = true; }
    static partial void VerifyCareerGearSaleGuards(ref bool installed) { installed = true; }
    static partial void VerifyCareerSpecializationGuards(ref bool installed) { installed = true; }
    static partial void VerifyCareerGearEquipmentGuards(ref bool installed) { installed = true; }
    static partial void VerifyCareerGearPurchaseGuards(ref bool installed) { installed = true; }
    static partial void VerifyCareerImplantCommerceGuards(ref bool installed) { installed = true; }
    static partial void VerifyCareerCustomDrugPurchaseGuards(ref bool installed) { installed = true; }
    static partial void VerifyCareerSpiritFetteringGuards(ref bool installed) { installed = true; }
    static partial void VerifyCareerFreeSpriteConversionGuards(ref bool installed) { installed = true; }
    static partial void VerifyCareerFocusBondingGuards(ref bool installed) { installed = true; }
    static partial void VerifyCareerMartialAcquisitionGuards(ref bool installed) { installed = true; }
    static partial void VerifyCareerSpellLearningGuards(ref bool installed) { installed = true; }
    static partial void VerifyCareerComplexFormLearningGuards(ref bool installed) { installed = true; }

    private const int CurrentWorkspaceSchemaVersion = 1;
    private const int CurrentWorkspaceRecordSchemaVersion = 4;
    // Published Windows format fence. Older readers must not erase SR6 receipts.
    private const int Sr6CareerAttributeRecordSchemaVersion = 6;
    private const int Sr6PlayRecordSchemaVersion = 7;
    private const string WorkspacePayloadKind = "workspace";
    private const long InitialContentRevision = 1;
    private const long InitialSavedRevision = 0;
    private const long LegacyMigratedRevision = 1;
    private const string LockFileSuffix = ".lock";
    private const string TempFileMarker = ".tmp.";
    private const int FileBufferSize = 16 * 1024;
    private const int MaximumDelegatedEditAuditEntries = 4096;
    private static readonly TimeSpan DefaultWorkspaceOperationTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CrossProcessLeaseRetryDelay = TimeSpan.FromMilliseconds(25);
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
    private static readonly object GateRegistrySync = new();
    private static readonly Dictionary<string, WorkspaceGate> GateRegistry = new(PathComparer);
    private static readonly UnixFileMode SecureDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private static readonly UnixFileMode SecureFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static readonly byte[] ReadinessProbePayload = "chummer-workspace-readiness-v1"u8.ToArray();

    internal static int ActiveGateCount
    {
        get
        {
            lock (GateRegistrySync)
            {
                return GateRegistry.Count;
            }
        }
    }

    public bool SupportsWorkspaceAuxiliaryStateAtomicCommit => true;

    public bool SupportsCharacterCreationBootstrapAtomicCreate => true;

    private readonly string _stateDirectory;
    private readonly string? _ruleUpdateDurabilityBoundary;
    private readonly IFileWorkspaceStoreFaultInjector _faultInjector;
    private readonly TimeSpan _workspaceOperationTimeout;

    public FileWorkspaceStore(string? stateDirectory = null, OriginTrustDomain? originTrust = null)
        : this(stateDirectory, FileWorkspaceStoreFaultInjector.None, DefaultWorkspaceOperationTimeout)
    {
        if (originTrust is not null) _originTrust = new(() => originTrust);
    }

    internal FileWorkspaceStore(
        string? stateDirectory,
        IFileWorkspaceStoreFaultInjector faultInjector,
        TimeSpan? workspaceOperationTimeout = null)
    {
        string configuredDirectory = stateDirectory ?? Path.Combine(Path.GetTempPath(), "chummer-state");
        _stateDirectory = Path.GetFullPath(configuredDirectory);
        _originTrust = new(() => new OriginTrustDomain(Path.Combine(_stateDirectory, ".workspace-origin-custody")));
        _ruleUpdateDurabilityBoundary = FindRuleUpdateDurabilityBoundary(_stateDirectory);
        _faultInjector = faultInjector ?? throw new ArgumentNullException(nameof(faultInjector));
        _workspaceOperationTimeout = workspaceOperationTimeout ?? DefaultWorkspaceOperationTimeout;
        if (_workspaceOperationTimeout <= TimeSpan.Zero
            || _workspaceOperationTimeout.TotalMilliseconds > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(workspaceOperationTimeout),
                "The workspace operation timeout must be positive and fit in a platform wait interval.");
        }

        ValidateStaticAncestorChain(_stateDirectory);
        RejectDetectedNfsStateRoot(_stateDirectory);
        EnsureWorkspaceDirectory(OwnerScope.LocalSingleUser);
    }

    public void Probe(OwnerScope owner)
    {
        if (IsInvalidScopedOwner(owner))
        {
            throw new ArgumentException(
                "A non-local owner scope is required for workspace readiness.",
                nameof(owner));
        }

        EnsureWorkspaceDirectory(owner);
        string workspaceDirectory = Path.GetFullPath(GetWorkspaceDirectory(owner));
        string probePath = Path.GetFullPath(Path.Combine(
            workspaceDirectory,
            $".readiness-{Environment.ProcessId}-{Guid.NewGuid():N}.probe"));
        EnsurePathContained(workspaceDirectory, probePath, "workspace readiness probe");

        try
        {
            ThrowIfLinkOrReparsePoint(probePath, "workspace readiness probe");
            using (var stream = new FileStream(
                       probePath,
                       FileMode.CreateNew,
                       FileAccess.ReadWrite,
                       FileShare.None,
                       FileBufferSize,
                       FileOptions.None))
            {
                stream.Write(ReadinessProbePayload);
                stream.Flush(flushToDisk: true);
                SetSecureFileMode(probePath);
                stream.Position = 0;
                byte[] observed = new byte[ReadinessProbePayload.Length];
                stream.ReadExactly(observed);
                if (!ReadinessProbePayload.AsSpan().SequenceEqual(observed))
                {
                    throw new IOException("Workspace readiness probe verification failed.");
                }
            }

            ThrowIfLinkOrReparsePoint(probePath, "workspace readiness probe");
            File.Delete(probePath);
            if (File.Exists(probePath))
            {
                throw new IOException("Workspace readiness probe cleanup failed.");
            }
        }
        finally
        {
            if (File.Exists(probePath))
            {
                ThrowIfLinkOrReparsePoint(probePath, "workspace readiness probe");
                File.Delete(probePath);
            }
        }
    }

    [Obsolete("Use CreateWorkspaceDocument to receive revision metadata and typed storage outcomes.")]
    public CharacterWorkspaceId Create(WorkspaceDocument document)
    {
        WorkspaceStoreMutationResult result = CreateWorkspaceDocument(document);
        return result.Entry?.Id
            ?? throw new IOException(result.Error ?? "Workspace could not be created.");
    }

    [Obsolete("Use CreateWorkspaceDocument to receive revision metadata and typed storage outcomes.")]
    public CharacterWorkspaceId Create(OwnerScope owner, WorkspaceDocument document)
    {
        WorkspaceStoreMutationResult result = CreateWorkspaceDocument(owner, document);
        if (!result.Success || result.Entry is not WorkspaceStoreEntry entry)
        {
            throw new IOException(result.Error ?? "Workspace could not be created.");
        }

        return entry.Id;
    }

    public WorkspaceStoreMutationResult CreateWorkspaceDocument(WorkspaceDocument document)
    {
        return CreateWorkspaceDocumentCore(
            OwnerScope.LocalSingleUser,
            new CharacterWorkspaceId(Guid.NewGuid().ToString("N")),
            document);
    }

    public WorkspaceStoreMutationResult CreateWorkspaceDocument(OwnerScope owner, WorkspaceDocument document)
    {
        return IsInvalidScopedOwner(owner)
            ? InvalidOwnerMutation()
            : CreateWorkspaceDocumentCore(
                owner,
                new CharacterWorkspaceId(Guid.NewGuid().ToString("N")),
                document);
    }

    public WorkspaceStoreMutationResult CreateWorkspaceDocument(
        CharacterWorkspaceId id,
        WorkspaceDocument document)
    {
        return CreateWorkspaceDocumentCore(OwnerScope.LocalSingleUser, id, document);
    }

    public WorkspaceStoreMutationResult CreateWorkspaceDocument(
        OwnerScope owner,
        CharacterWorkspaceId id,
        WorkspaceDocument document)
    {
        return IsInvalidScopedOwner(owner)
            ? InvalidOwnerMutation()
            : CreateWorkspaceDocumentCore(owner, id, document);
    }

    public WorkspaceStoreMutationResult CreateCharacterCreationBootstrapWorkspaceDocument(
        CharacterWorkspaceId id,
        WorkspaceDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return CharacterCreationBootstrapStoreIntegrity.IsValidInitialState(id, document)
            ? CreateWorkspaceDocumentCore(
                OwnerScope.LocalSingleUser,
                id,
                document,
                allowBootstrapAuxiliaryState: true)
            : UnavailableMutation("Character creation bootstrap state is invalid.");
    }

    private WorkspaceStoreMutationResult CreateWorkspaceDocumentCore(
        OwnerScope owner,
        CharacterWorkspaceId workspaceId,
        WorkspaceDocument document,
        bool allowBootstrapAuxiliaryState = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!document.AuxiliaryState.IsEmpty && !allowBootstrapAuxiliaryState)
        {
            return UnavailableMutation(
                "Workspace auxiliary state can only be created by an explicit creation-authority commit.");
        }

        string? path = TryGetPath(owner, workspaceId);
        if (path is null)
        {
            return UnavailableMutation("Workspace id contains unsupported characters.");
        }

        try
        {
            EnsureWorkspaceDirectory(owner);
            using WorkspaceOperationLease operation = AcquireWorkspaceOperation(owner, path);
            ThrowIfLinkOrReparsePoint(path, "workspace target");
            if (File.Exists(path))
            {
                return new WorkspaceStoreMutationResult(
                    WorkspaceOperationOutcome.Conflict,
                    Error: "Workspace already exists.");
            }

            PersistedWorkspaceRecord record = BuildPersistedRecord(
                document,
                InitialContentRevision,
                InitialSavedRevision,
                CreateLocalHistory());
            RotateContinuationSlotUnderLease(path);
            DateTimeOffset committedAtUtc = WriteRecordAtomically(
                path,
                record,
                WorkspaceWriteDisposition.CreateNew);
            return SuccessfulMutation(
                workspaceId,
                committedAtUtc,
                InitialContentRevision,
                InitialSavedRevision);
        }
        catch (IOException)
        {
            return UnavailableMutation("Workspace storage is unavailable.");
        }
        catch (UnauthorizedAccessException)
        {
            return UnavailableMutation("Workspace storage is unavailable.");
        }
    }

    public IReadOnlyList<WorkspaceStoreEntry> List()
    {
        return ListCore(OwnerScope.LocalSingleUser);
    }

    public IReadOnlyList<WorkspaceStoreEntry> List(OwnerScope owner)
    {
        return IsInvalidScopedOwner(owner) ? [] : ListCore(owner);
    }

    private IReadOnlyList<WorkspaceStoreEntry> ListCore(OwnerScope owner)
        => ListProjectedCore(owner, ToEntry, maxCount: null);

    public IReadOnlyList<T> ListProjected<T>(
        Func<WorkspaceStoredDocument, T> projection,
        int? maxCount = null)
        => ListProjectedCore(OwnerScope.LocalSingleUser, projection, maxCount);

    public IReadOnlyList<T> ListProjected<T>(
        OwnerScope owner,
        Func<WorkspaceStoredDocument, T> projection,
        int? maxCount = null)
        => IsInvalidScopedOwner(owner) ? [] : ListProjectedCore(owner, projection, maxCount);

    private IReadOnlyList<T> ListProjectedCore<T>(
        OwnerScope owner,
        Func<WorkspaceStoredDocument, T> projection,
        int? maxCount)
    {
        ArgumentNullException.ThrowIfNull(projection);
        string workspaceDirectory = GetWorkspaceDirectory(owner);
        if (!TrySecureExistingWorkspaceDirectory(owner))
        {
            return [];
        }

        List<(DateTimeOffset LastUpdatedUtc, T? Value, ExceptionDispatchInfo? Error)> entries = [];
        foreach (string path in RunnerPaths(workspaceDirectory))
        {
            string fileName = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                continue;
            }

            CharacterWorkspaceId id = new(fileName);
            if (TryGetPath(owner, id) is null)
            {
                continue;
            }

            WorkspaceStoreReadResult read = GetCore(owner, id);
            if (read.Success && read.Value is WorkspaceStoredDocument value)
            {
                // GetCore performs all normal validation/migration and releases
                // its lease before invoking application projection code. Retain
                // only the small display row, never a roster of full documents.
                try
                {
                    entries.Add((value.LastUpdatedUtc, projection(value), null));
                }
                catch (Exception exception)
                {
                    // Preserve List(maxCount): an invalid older row must not
                    // break a request that selects only newer rows.
                    entries.Add((value.LastUpdatedUtc, default, ExceptionDispatchInfo.Capture(exception)));
                }
            }
        }

        return entries
            .OrderByDescending(entry => entry.LastUpdatedUtc)
            .Take(maxCount is > 0 ? maxCount.Value : entries.Count)
            .Select(entry =>
            {
                entry.Error?.Throw();
                return entry.Value!;
            })
            .ToArray();
    }

    [Obsolete("Use Get to distinguish missing, corrupt, and unavailable workspace state.")]
    public bool TryGet(CharacterWorkspaceId id, out WorkspaceDocument document)
    {
        WorkspaceStoreReadResult result = Get(id);
        if (result.Success && result.Value is WorkspaceStoredDocument value)
        {
            document = value.Document;
            return true;
        }

        document = null!;
        return false;
    }

    [Obsolete("Use Get to distinguish missing, corrupt, and unavailable workspace state.")]
    public bool TryGet(OwnerScope owner, CharacterWorkspaceId id, out WorkspaceDocument document)
    {
        WorkspaceStoreReadResult result = Get(owner, id);
        if (result.Success && result.Value is WorkspaceStoredDocument value)
        {
            document = value.Document;
            return true;
        }

        document = null!;
        return false;
    }

    public WorkspaceStoreReadResult Get(CharacterWorkspaceId id)
    {
        return GetCore(OwnerScope.LocalSingleUser, id);
    }

    public WorkspaceStoreReadResult Get(OwnerScope owner, CharacterWorkspaceId id)
    {
        return IsInvalidScopedOwner(owner)
            ? InvalidOwnerRead()
            : GetCore(owner, id);
    }

    private WorkspaceStoreReadResult GetCore(OwnerScope owner, CharacterWorkspaceId id)
    {
        string? path = TryGetPath(owner, id);
        if (path is null)
        {
            return MissingRead();
        }

        try
        {
            if (!TrySecureExistingWorkspaceDirectory(owner, recoverStaleTempFiles: false))
            {
                return MissingRead();
            }

            return ReadWorkspaceWithSharedLease(owner, id, path);
        }
        catch (IOException)
        {
            return UnavailableRead();
        }
        catch (UnauthorizedAccessException)
        {
            return UnavailableRead();
        }
    }

    [Obsolete("Use ReplaceWorkspaceDocument with an expected content revision.")]
    public void Save(CharacterWorkspaceId id, WorkspaceDocument document)
    {
        SaveCompatibility(OwnerScope.LocalSingleUser, id, document, trustedLocalScope: true);
    }

    [Obsolete("Use ReplaceWorkspaceDocument with an expected content revision.")]
    public void Save(OwnerScope owner, CharacterWorkspaceId id, WorkspaceDocument document)
    {
        SaveCompatibility(owner, id, document, trustedLocalScope: false);
    }

    private void SaveCompatibility(
        OwnerScope owner,
        CharacterWorkspaceId id,
        WorkspaceDocument document,
        bool trustedLocalScope)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!trustedLocalScope && IsInvalidScopedOwner(owner))
        {
            throw new IOException("Owner scope is invalid.");
        }

        WorkspaceStoreReadResult read = trustedLocalScope ? Get(id) : Get(owner, id);
        if (read.Outcome == WorkspaceOperationOutcome.Missing)
        {
            throw new FileNotFoundException("Workspace does not exist and cannot be replaced.");
        }

        if (!read.Success || read.Value is not WorkspaceStoredDocument current)
        {
            throw new IOException(read.Error ?? "Workspace could not be read before replacement.");
        }

        WorkspaceStoreMutationResult result = trustedLocalScope
            ? ReplaceWorkspaceDocument(id, current.ContentRevision, document)
            : ReplaceWorkspaceDocument(owner, id, current.ContentRevision, document);
        if (!result.Success)
        {
            throw result.Outcome == WorkspaceOperationOutcome.Conflict
                ? new InvalidOperationException("Workspace changed before compatibility replacement completed.")
                : new IOException(result.Error ?? "Workspace could not be replaced.");
        }
    }

    public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(
        CharacterWorkspaceId id,
        long expectedContentRevision,
        WorkspaceDocument document)
    {
        return ReplaceWorkspaceDocumentCore(
            OwnerScope.LocalSingleUser,
            id,
            expectedContentRevision,
            document);
    }

    public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long expectedContentRevision,
        WorkspaceDocument document)
    {
        return IsInvalidScopedOwner(owner)
            ? InvalidOwnerMutation()
            : ReplaceWorkspaceDocumentCore(owner, id, expectedContentRevision, document);
    }

    private WorkspaceStoreMutationResult ReplaceWorkspaceDocumentCore(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long expectedContentRevision,
        WorkspaceDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        string? path = TryGetPath(owner, id);
        if (path is null)
        {
            return new WorkspaceStoreMutationResult(WorkspaceOperationOutcome.Missing);
        }

        try
        {
            EnsureWorkspaceDirectory(owner);
            using WorkspaceOperationLease operation = AcquireWorkspaceOperation(owner, path);
            WorkspaceStoreReadResult read = ReadWorkspaceUnderLease(
                owner,
                id,
                path,
                out IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> delegatedEditLedger);
            if (!read.Success || read.Value is not WorkspaceStoredDocument current)
            {
                return MutationFromRead(read);
            }

            if (current.ContentRevision != expectedContentRevision)
            {
                return ConflictMutation(current);
            }

            if (!HasSameAuxiliaryState(current.Document, document))
            {
                return AuxiliaryStateConflictMutation(current);
            }

            if (current.ContentRevision == long.MaxValue)
            {
                return UnavailableMutation("Workspace content revision is exhausted.");
            }

            long nextContentRevision = current.ContentRevision + 1;
            PersistedWorkspaceRecord record = BuildPersistedRecord(
                document,
                nextContentRevision,
                current.SavedRevision,
                current.LocalHistory!,
                delegatedEditLedger,
                current.DelegatedGmHistorySegmentStarts);
            DateTimeOffset committedAtUtc = WriteRecordAtomically(
                path,
                record,
                WorkspaceWriteDisposition.ReplaceExisting);
            return SuccessfulMutation(
                id,
                committedAtUtc,
                nextContentRevision,
                current.SavedRevision);
        }
        catch (IOException)
        {
            return UnavailableMutation("Workspace storage is unavailable.");
        }
        catch (UnauthorizedAccessException)
        {
            return UnavailableMutation("Workspace storage is unavailable.");
        }
    }

    public WorkspaceStoreMutationResult ReplaceWorkspaceDocumentAndCheckpoint(
        CharacterWorkspaceId id,
        long expectedContentRevision,
        WorkspaceDocument document)
    {
        return ReplaceWorkspaceDocumentAndCheckpointCore(
            OwnerScope.LocalSingleUser,
            id,
            expectedContentRevision,
            document);
    }

    public WorkspaceStoreMutationResult ReplaceWorkspaceDocumentAndCheckpoint(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long expectedContentRevision,
        WorkspaceDocument document)
    {
        return IsInvalidScopedOwner(owner)
            ? InvalidOwnerMutation()
            : ReplaceWorkspaceDocumentAndCheckpointCore(
                owner,
                id,
                expectedContentRevision,
                document);
    }

    private WorkspaceStoreMutationResult ReplaceWorkspaceDocumentAndCheckpointCore(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long expectedContentRevision,
        WorkspaceDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        string? path = TryGetPath(owner, id);
        if (path is null)
        {
            return new WorkspaceStoreMutationResult(WorkspaceOperationOutcome.Missing);
        }

        try
        {
            EnsureWorkspaceDirectory(owner);
            using WorkspaceOperationLease operation = AcquireWorkspaceOperation(owner, path);
            WorkspaceStoreReadResult read = ReadWorkspaceUnderLease(
                owner,
                id,
                path,
                out IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> delegatedEditLedger);
            if (!read.Success || read.Value is not WorkspaceStoredDocument current)
            {
                return MutationFromRead(read);
            }

            if (current.ContentRevision != expectedContentRevision)
            {
                return ConflictMutation(current);
            }

            if (!HasSameAuxiliaryState(current.Document, document))
            {
                return AuxiliaryStateConflictMutation(current);
            }

            if (current.ContentRevision == long.MaxValue)
            {
                return UnavailableMutation("Workspace content revision is exhausted.");
            }

            long nextContentRevision = current.ContentRevision + 1;
            PersistedWorkspaceRecord record = BuildPersistedRecord(
                document,
                nextContentRevision,
                nextContentRevision,
                current.LocalHistory!,
                delegatedEditLedger,
                current.DelegatedGmHistorySegmentStarts);
            DateTimeOffset committedAtUtc = WriteRecordAtomically(
                path,
                record,
                WorkspaceWriteDisposition.ReplaceExisting);
            return SuccessfulMutation(
                id,
                committedAtUtc,
                nextContentRevision,
                nextContentRevision);
        }
        catch (IOException)
        {
            return UnavailableMutation("Workspace storage is unavailable.");
        }
        catch (UnauthorizedAccessException)
        {
            return UnavailableMutation("Workspace storage is unavailable.");
        }
    }

    public WorkspaceStoreMutationResult ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(
        CharacterWorkspaceId id,
        long expectedContentRevision,
        string expectedAuxiliaryStateDigest,
        WorkspaceDocument document)
    {
        return ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpointCore(
            OwnerScope.LocalSingleUser,
            id,
            expectedContentRevision,
            expectedAuxiliaryStateDigest,
            document);
    }

    public WorkspaceStoreMutationResult ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long expectedContentRevision,
        string expectedAuxiliaryStateDigest,
        WorkspaceDocument document)
    {
        return IsInvalidScopedOwner(owner)
            ? InvalidOwnerMutation()
            : ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpointCore(
                owner,
                id,
                expectedContentRevision,
                expectedAuxiliaryStateDigest,
                document);
    }

    private WorkspaceStoreMutationResult ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpointCore(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long expectedContentRevision,
        string expectedAuxiliaryStateDigest,
        WorkspaceDocument document,
        Action<WorkspaceStoredDocument>? admitCurrentSources = null,
        bool admitsLifestyleAuthorityReview = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!IsSha256(expectedAuxiliaryStateDigest))
        {
            return UnavailableMutation("Expected workspace auxiliary-state digest is invalid.");
        }

        string? path = TryGetPath(owner, id);
        if (path is null)
        {
            return new WorkspaceStoreMutationResult(WorkspaceOperationOutcome.Missing);
        }

        try
        {
            EnsureWorkspaceDirectory(owner);
            using WorkspaceOperationLease operation = AcquireWorkspaceOperation(owner, path);
            WorkspaceStoreReadResult read = ReadWorkspaceUnderLease(
                owner,
                id,
                path,
                out IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> delegatedEditLedger);
            if (!read.Success || read.Value is not WorkspaceStoredDocument current)
            {
                return MutationFromRead(read);
            }

            if (current.ContentRevision != expectedContentRevision)
            {
                return ConflictMutation(current);
            }

            if (!string.Equals(
                    current.Document.AuxiliaryStateDigest,
                    expectedAuxiliaryStateDigest,
                    StringComparison.Ordinal))
            {
                return AuxiliaryStateConflictMutation(current);
            }

            if (current.ContentRevision == long.MaxValue)
            {
                return UnavailableMutation("Workspace content revision is exhausted.");
            }

            using var recovery = OpenSavedRuleSources(owner, id, path, current);
            using var historyValidation = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
            long nextContentRevision = current.ContentRevision + 1;
            if (!IsValidAuxiliaryStateTransition(
                    id,
                    current.ContentRevision,
                    current.SavedRevision,
                    nextContentRevision,
                    current.Document.AuxiliaryState,
                    document.AuxiliaryState,
                    current.Document,
                    document, recovery))
            {
                return UnavailableMutation("Workspace auxiliary state is invalid.");
            }

            if (admitCurrentSources is null
                && CharacterCreationCompositeStageCommitAdmission.RequiresTypedSourceAdmission(
                    current.Document.AuxiliaryState, document.AuxiliaryState))
                return UnavailableMutation("Composite stage edits require typed final source admission.");

            if (!admitsLifestyleAuthorityReview
                && CharacterCreationLifestyleReceiptLedgerIntegrity.RequiresAuthorityReviewSourceAdmission(
                    current.Document.AuxiliaryState, document.AuxiliaryState))
                return UnavailableMutation("Lifestyle authority review requires typed final source admission.");
            admitCurrentSources?.Invoke(current);
            PersistedWorkspaceRecord record = BuildPersistedRecord(
                document,
                nextContentRevision,
                nextContentRevision,
                current.LocalHistory!,
                delegatedEditLedger,
                current.DelegatedGmHistorySegmentStarts);
            DateTimeOffset committedAtUtc = WriteRecordAtomically(
                path,
                record,
                WorkspaceWriteDisposition.ReplaceExisting,
                beforeTargetReplace: admitCurrentSources is null ? null : () => admitCurrentSources(current));
            return SuccessfulMutation(
                id,
                committedAtUtc,
                nextContentRevision,
                nextContentRevision);
        }
        catch (IOException)
        {
            return UnavailableMutation("Workspace storage is unavailable.");
        }
        catch (UnauthorizedAccessException)
        {
            return UnavailableMutation("Workspace storage is unavailable.");
        }
    }

    public WorkspaceStoreMutationResult SaveCheckpoint(
        CharacterWorkspaceId id,
        long expectedContentRevision)
    {
        return SaveCheckpointCore(OwnerScope.LocalSingleUser, id, expectedContentRevision);
    }

    public WorkspaceStoreMutationResult SaveCheckpoint(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long expectedContentRevision)
    {
        return IsInvalidScopedOwner(owner)
            ? InvalidOwnerMutation()
            : SaveCheckpointCore(owner, id, expectedContentRevision);
    }

    private WorkspaceStoreMutationResult SaveCheckpointCore(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long expectedContentRevision)
    {
        string? path = TryGetPath(owner, id);
        if (path is null)
        {
            return new WorkspaceStoreMutationResult(WorkspaceOperationOutcome.Missing);
        }

        try
        {
            EnsureWorkspaceDirectory(owner);
            using WorkspaceOperationLease operation = AcquireWorkspaceOperation(owner, path);
            WorkspaceStoreReadResult read = ReadWorkspaceForCheckpointUnderLease(
                owner,
                id,
                path,
                out IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> delegatedEditLedger);
            if (!read.Success || read.Value is not WorkspaceStoredDocument current)
            {
                return MutationFromRead(read);
            }

            if (current.ContentRevision != expectedContentRevision)
            {
                return ConflictMutation(current);
            }

            DateTimeOffset lastUpdatedUtc = current.LastUpdatedUtc;
            if (current.SavedRevision != current.ContentRevision)
            {
                PersistedWorkspaceRecord record = BuildPersistedRecord(
                    current.Document,
                    current.ContentRevision,
                    current.ContentRevision,
                    current.LocalHistory!,
                    delegatedEditLedger,
                    current.DelegatedGmHistorySegmentStarts);
                lastUpdatedUtc = WriteRecordAtomically(
                    path,
                    record,
                    WorkspaceWriteDisposition.ReplaceExisting);
            }

            return SuccessfulMutation(
                id,
                lastUpdatedUtc,
                current.ContentRevision,
                current.ContentRevision);
        }
        catch (IOException)
        {
            return UnavailableMutation("Workspace storage is unavailable.");
        }
        catch (UnauthorizedAccessException)
        {
            return UnavailableMutation("Workspace storage is unavailable.");
        }
    }

    private DateTimeOffset WriteRecordAtomically(
        string path,
        PersistedWorkspaceRecord record,
        WorkspaceWriteDisposition disposition,
        DateTimeOffset? logicalLastUpdatedUtc = null,
        Action? beforeTargetReplace = null,
        CharacterAugmentationPurchaseReceipt? admittedAugmentationReceipt = null,
        CharacterCareerImplantCommerceReceipt? admittedImplantCommerceReceipt = null,
        CharacterCareerSpiritFetteringReceipt? admittedSpiritFetteringReceipt = null,
        CharacterCareerFocusBondingReceipt? admittedFocusBondingReceipt = null,
        PrivateClosureRestoreAdmission? closureAdmission = null,
        CharacterCareerMartialAcquisitionReceipt? admittedMartialAcquisitionReceipt = null,
        CharacterCareerFreeSpriteConversionReceipt? admittedFreeSpriteConversionReceipt = null,
        FreeSpriteConversionWriteAdmission5732? freeSpriteConversionAdmission = null,
        CancellationToken cancellation = default,
        RewardWriteAdmission? rewardAdmission = null,
        CharacterCreationAugmentationReceipt? admittedCreationAugmentationReceipt = null,
        WorkspaceContinuationRestoreAdmission? continuationAdmission = null,
        StarterDraftWriteAdmission? starterDraft = null,
        InitiationWriteAdmission5722? initiationAdmission = null,
        CharacterCreationCampaignExecutionContext? completionCampaign = null,
        CompletionReadbackHandoff? completionReadback = null,
        LeasedCompletionProjection? completionProjection = null,
        ConditionTransferWriteAdmission? conditionTransferAdmission = null,
        CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion? completionReview = null,
        Sr6PlayCommand? admittedSr6PlayCommand = null)
    {
        cancellation.ThrowIfCancellationRequested();
        string normalizedPath = Path.GetFullPath(path);
        EnsurePathContained(_stateDirectory, normalizedPath, "workspace target");
        if (ConditionTransferAdmissionFor(normalizedPath) is { } activeCondition
            && !ReferenceEquals(activeCondition, conditionTransferAdmission))
            throw new IOException("condition_transfer_write_admission_not_owned");
        conditionTransferAdmission?.Claim(this, normalizedPath, record, disposition, beforeTargetReplace is not null);
        var wizardAdmission = WizardAdmissionFor(normalizedPath) is { OwnsPublication: true } wizard ? wizard : null;
        wizardAdmission?.Claim(this, normalizedPath, record, disposition, beforeTargetReplace is not null);
        freeSpriteConversionAdmission?.Claim(this, normalizedPath, record, disposition, admittedFreeSpriteConversionReceipt);
        rewardAdmission?.Claim(this, normalizedPath, record, disposition, beforeTargetReplace is not null);
        initiationAdmission?.Claim(this, normalizedPath, record, disposition, beforeTargetReplace is not null);
        using var windowsPublicationLease = OperatingSystem.IsWindows() && closureAdmission?.UpdateOriginal is not null
            ? PinWindowsRuleUpdateDirectory(RuleUpdateDirectory(closureAdmission.Owner.Owner,
                closureAdmission.Target.WorkspaceId, create: false)) : null;
        record = PreserveRetainedRuleSources(normalizedPath, record, disposition, closureAdmission,
            freeSpriteConversionAdmission, starterDraft, initiationAdmission, conditionTransferAdmission);
        ValidateConditionTransferWrite(normalizedPath, record, disposition, conditionTransferAdmission);
        ValidateAugmentationWrite(normalizedPath, record, disposition, admittedAugmentationReceipt);
        ValidateCreationAugmentationWrite(normalizedPath, record, disposition, admittedCreationAugmentationReceipt,
            logicalLastUpdatedUtc, continuationAdmission, closureAdmission);
        // These adjacent checks share only the private workspace original under this
        // write lease. Keep independent archive/binding reads and final fences fresh;
        // do not carry this original across source recovery or publication callbacks.
        var careerOriginal = disposition == WorkspaceWriteDisposition.ReplaceExisting
            ? ReadPrivateRecord(normalizedPath) : null;
        var sr6Continuation = AdmitSr6ContinuationWrite(normalizedPath, careerOriginal, record,
            disposition, logicalLastUpdatedUtc, continuationAdmission);
        ValidateSr6PlayWrite(normalizedPath, careerOriginal, record, admittedSr6PlayCommand, sr6Continuation);
        string? sr6PlayOriginalDigest = admittedSr6PlayCommand is not null || careerOriginal?.AuxiliaryState?.Sr6PlayReceipts is not null
            ? Sr6PlayIntegrity.Digest(careerOriginal) : null;
        ValidateNaturalRecoveryMutation(normalizedPath, careerOriginal, record);
        ValidateImplantCommerceWrite(careerOriginal, record, admittedImplantCommerceReceipt);
        ValidateSpiritFetteringWrite(careerOriginal, record, admittedSpiritFetteringReceipt);
        ValidateFreeSpriteConversionWrite(careerOriginal, record, admittedFreeSpriteConversionReceipt);
        ValidateFocusBondingWrite(careerOriginal, record, admittedFocusBondingReceipt);
        ValidateMartialAcquisitionWrite(careerOriginal, record, admittedMartialAcquisitionReceipt);
        ValidateGearEquipmentWrite(normalizedPath, careerOriginal, record);
        ValidateSustainedWrite(normalizedPath, careerOriginal, record);
        ValidateGearSaleWrite(normalizedPath, careerOriginal, record);
        ValidateSpecializationWrite(normalizedPath, careerOriginal, record);
        using var recovery = OpenWriteRuleSources(normalizedPath, record, cancellation, rewardAdmission, wizardAdmission,
            closureAdmission?.NewWorkspaceStorageSemantics, closureAdmission?.LocalCompletion, completionProjection);
        bool campaignTagged = record.AuxiliaryState?.CharacterCreationFinalizationArchive?.CompletionAuthority?.Proposal.CampaignAuthority is not null;
        ICharacterCreationRuleSourceRecovery? authorityRecovery =
            CharacterCreationCompletionTransaction.BindCompletionWriteRecovery(this, completionCampaign, recovery);
        // Historical validation always uses the private committed observation.
        // Live Apply authority is checked by the caller's precommit callback.
        using var historyValidation = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        if (!TryMaterializeRecord(record, out var candidate, out var candidateRevision, out var candidateSaved, out bool candidateMigration))
            throw new IOException("Completion result does not match its archived identity.");
        using var storedProjection = ReferenceEquals(authorityRecovery, recovery)
            ? recovery?.BindLocalProjection(closureAdmission?.LocalCompletion, candidate, candidateRevision, candidateSaved, cancellation)
            : null;
        if (storedProjection is not null) authorityRecovery = storedProjection;
        // Verified Apply/readback and local-capture authority keep precedence.
        // This explicitly supplied calculation grants no publication authority.
        using (var leasedProjection = ReferenceEquals(authorityRecovery, recovery)
            ? completionProjection?.Bind(record, candidate, recovery, cancellation, candidateMigration) : null)
        {
            var validationRecovery = (ICharacterCreationRuleSourceRecovery?)leasedProjection ?? authorityRecovery;
            bool validateShape = recovery is not null || campaignTagged;
            // Only a later native V4 completion can share this call's archive
            // projection with its current identity check. The combined validator
            // still binds the exact document, archive and receipt on every call.
            bool validateTogether = validateShape && disposition == WorkspaceWriteDisposition.ReplaceExisting
                && candidate.RulesetId == "sr5"
                && candidate.AuxiliaryState is
                {
                    CharacterCreationFinalizationArchive.CompletionAuthority.Schema: CharacterCreationCompletionAuthority.SchemaV4,
                    CharacterCreationFinalizationReceipts: { Count: 1 } completionReceipts,
                    CharacterCreationCompletionDrafts: null,
                    CharacterCreationFoundationDraft: null,
                    CharacterCreationPrerequisiteDraft: null,
                    CharacterCreationAttributesDraft: null,
                    CharacterCreationSkillsDraft: null,
                    CharacterCreationMagicResonanceDraft: null,
                    CharacterCreationQualitiesDraft: null,
                    CharacterCreationResourcesDraft: null,
                    CharacterCreationGearDraft: null,
                    CharacterCreationContactsDraft: null,
                    CharacterCreationLifestylesDraft: null,
                    CharacterCreationLoadoutDraft: null,
                    CharacterCreationAugmentationDraft: null,
                    Sr6CreationFinalizationArchive: null
                }
                && completionReceipts[0]?.Receipt is { CompletionAuthorityDigest: not null } completionReceipt
                && candidateRevision > completionReceipt.ContentRevision;
            if ((!validateTogether && !CharacterCreationCompletionTransaction.IsValidCurrentDocument(candidate, candidateRevision, validationRecovery))
                || !CharacterCreationCompletionDraftTransaction.IsValidCurrentDocument(candidate, candidateRevision))
                throw new IOException("Completion result does not match its archived identity.");
            if (validateShape)
            {
                var workspaceId = record.RetainedRuleSources is { } manifest ? new CharacterWorkspaceId(manifest.WorkspaceId)
                    : candidate.AuxiliaryState.CharacterCreationFinalizationReceipts!.Single().Receipt.WorkspaceId;
                if (!(validateTogether
                        ? WorkspaceAuxiliaryStateIntegrity.IsValidShapeAndCurrentCompletion(
                            workspaceId, candidateRevision, candidate, validationRecovery, cancellation)
                        : WorkspaceAuxiliaryStateIntegrity.IsValidShape(
                            workspaceId, candidateRevision, candidate.AuxiliaryState, validationRecovery, cancellation, completionReview)))
                    throw new IOException("Completion result does not match its archived identity.");
            }
        }
        using var completionObservation = completionReadback is null
            || disposition != WorkspaceWriteDisposition.ReplaceExisting || beforeTargetReplace is null ? null
            : CharacterCreationCompletionTransaction.ObserveCompletionWrite(this, completionCampaign, authorityRecovery, candidate);
        cancellation.ThrowIfCancellationRequested();
        // Admission fences still see their exact proposed record. History is an
        // immutable publication-only extension of those same document/auxiliary bytes.
        var publicationRecord = PreserveAuthenticatedHistory(normalizedPath, record, disposition, closureAdmission, admittedMartialAcquisitionReceipt);
        byte[] serialized = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(publicationRecord));
        if (record.RetainedRuleSources is not null && serialized.Length > MaximumRetainedWorkspaceRecordBytes)
            throw RetainedRuleSourceRejected();
        // Exact natural-recovery continuation intent includes the final authenticated-history publication.
        RecoveryPublicationFor5472(normalizedPath)?.Prepare(publicationRecord);
        var resume = closureAdmission?.ResumeStaging;
        string tempPath = resume?.Path ?? Path.GetFullPath($"{normalizedPath}{TempFileMarker}{Guid.NewGuid():N}");
        // V1 custody rotates its slot. A missing V2 target also needs a durable
        // slot before the record becomes usable; existing V2 targets retain theirs.
        string? stagedClosureSlot = closureAdmission is not null
            && (closureAdmission.CurrentEnvironment is null || !closureAdmission.Target.Exists)
                ? tempPath + ".slot" : null;
        EnsurePathContained(_stateDirectory, tempPath, "workspace temporary file");
        if (!PathComparer.Equals(Path.GetDirectoryName(normalizedPath), Path.GetDirectoryName(tempPath)))
        {
            throw new IOException("The workspace temporary file must share the target directory.");
        }

        DateTimeOffset committedAtUtc = logicalLastUpdatedUtc?.ToUniversalTime()
            ?? DateTimeOffset.UtcNow;
        bool targetReplaced = false;

        try
        {
            if (resume is null)
            {
                ThrowIfLinkOrReparsePoint(tempPath, "workspace temporary file");
                using (FileStream stream = OpenNewSecureFile(
                           tempPath,
                           FileAccess.Write,
                           FileShare.None,
                           FileOptions.WriteThrough))
                {
                    stream.Write(serialized);
                    stream.Flush(flushToDisk: true);
                }

                ThrowIfLinkOrReparsePoint(tempPath, "workspace temporary file");
                SetSecureFileMode(tempPath);
                File.SetLastWriteTimeUtc(tempPath, committedAtUtc.UtcDateTime);
                // The logical time is part of continuation identity. A content flush
                // preceding this mutation does not acknowledge its inode metadata.
                if (closureAdmission?.UpdateOriginal is not null || RecoveryPublicationFor5472(normalizedPath) is not null)
                {
                    _faultInjector.OnStage(FileWorkspaceStoreFaultStage.BeforeRuleUpdateTimestampFlush, normalizedPath, tempPath);
                    FlushRuleUpdateFile(tempPath);
                }
                // A continuation digest includes logical checkpoint time. Refuse a
                // filesystem that cannot preserve it before replacing the target.
                if (logicalLastUpdatedUtc is not null
                    && File.GetLastWriteTimeUtc(tempPath) != committedAtUtc.UtcDateTime)
                    throw new IOException("Workspace checkpoint timestamp cannot round-trip on this filesystem.");
                if (stagedClosureSlot is not null) RotateContinuationSlotUnderLease(tempPath);
            }
            else
            {
                // All normal publication validators above still run. Reuse only
                // the selected exact record; never rewrite or clean its evidence.
                if (disposition != WorkspaceWriteDisposition.CreateNew || stagedClosureSlot is null)
                    throw RetainedRuleSourceRejected();
                resume.ValidatePublication(serialized, committedAtUtc);
            }
            _faultInjector.OnStage(FileWorkspaceStoreFaultStage.AfterTempFileFlushed, normalizedPath, tempPath);

            ThrowIfLinkOrReparsePoint(normalizedPath, "workspace target");
            // Private owner-supplied final fence. Never a serialized command or
            // a caller-provided replacement-document authorization callback.
            if (recovery is not null && !recovery.ValidateRetainedRuleSources()) throw RetainedRuleSourceRejected();
            // Generic/other typed writes keep their existing gate. Claimed Free Sprite
            // and exact reward writes receive their mandatory fresh pair below;
            // evaluating the proposed reward environment here as well is redundant.
            if (freeSpriteConversionAdmission is null && rewardAdmission?.Current is null && wizardAdmission is null)
                RevalidateCurrentEnvironmentForWrite(record, recovery, cancellation,
                    closureAdmission?.NewWorkspaceStorageSemantics, closureAdmission?.LocalCompletion, completionProjection);
            PreserveGearOriginalsBeforeReplacement(normalizedPath, record, disposition);
            PreserveGearSaleOriginalsBeforeReplacement(normalizedPath, record, disposition);
            PreserveSpecializationOriginalsBeforeReplacement(normalizedPath, record, disposition);
            beforeTargetReplace?.Invoke();
            if (sr6PlayOriginalDigest is not null
                && sr6PlayOriginalDigest != Sr6PlayIntegrity.Digest(ReadPrivateRecord(normalizedPath)))
                throw new IOException("SR6 play workspace changed before replacement.");
            // This single-use store-owned claim always freshly evaluates both
            // environments after staging/flush callbacks, before target replacement.
            wizardAdmission?.ValidateFinalFence(record);
            // Store-owned and mandatory for the single claimed reward publication.
            // This still freshly evaluates both before and after environments.
            rewardAdmission?.ValidateFinalFence(record);
            conditionTransferAdmission?.ValidateFinalFence(record);
            ConditionHealingAdmissionFor5460(normalizedPath)?.Validate(record);
            RevalidateGearEquipmentForWrite(normalizedPath, record);
            SustainedAdmissionFor(normalizedPath)?.ValidateFinalFence(record);
            RevalidateGearSaleForWrite(normalizedPath, record);
            RevalidateSpecializationForWrite(normalizedPath, record);
            LifeModuleAdmissionFor(normalizedPath)?.ValidateFinalFence(record);
            closureAdmission?.ValidateFinalFence();
            if (stagedClosureSlot is not null)
            {
                ThrowIfLinkOrReparsePoint(stagedClosureSlot, "workspace staged closure slot");
                if (resume is null) File.Move(stagedClosureSlot, normalizedPath + ".slot", overwrite: true);
                else resume.PublishSlot(this);
                _ = FlushRetainedDirectoryChain(Path.GetDirectoryName(normalizedPath)!);
                // A published slot is only an ABA fence, never a restore receipt.
                // An interruption here leaves no evidence that the record was restored.
                _faultInjector.OnStage(FileWorkspaceStoreFaultStage.AfterTargetReplaced,
                    normalizedPath + ".slot", stagedClosureSlot);
                closureAdmission!.ValidateFinalFence();
            }
            // Current character + environment + receipt share this single record publication.
            if (disposition == WorkspaceWriteDisposition.ReplaceExisting)
            {
                // File.Replace requires the destination to still exist, so a delete that wins the
                // workspace lease cannot be undone by a later replacement save.
                // The private lifestyle admission is checked after every caller hook,
                // immediately before publishing the exact admitted replacement.
                RevalidateLifestyleCurrentForWrite(normalizedPath, record);
                starterDraft?.ValidateFinalFence(this, normalizedPath, record, cancellation);
                ReputationAdmissionFor(normalizedPath)?.ValidateFinalFence(record);
                if (closureAdmission?.UpdateOriginal is not null)
                    FenceRuleUpdatePublication(normalizedPath, tempPath, closureAdmission, record);
                freeSpriteConversionAdmission?.ValidateFinalFence(this, normalizedPath, record, recovery);
                if (initiationAdmission is not null)
                {
                    initiationAdmission.ValidateFinalFence(record);
                    cancellation.ThrowIfCancellationRequested();
                }
                sr6Continuation?.ValidateFinalFence(publicationRecord, committedAtUtc, tempPath, serialized);
                // Recovery's source/record callbacks can cancel after its opening
                // fence. Observe that cancellation before the atomic commit only.
                NaturalRecoveryAdmissionFor(normalizedPath)?.ThrowIfCancellationRequested();
                // Invariant: after the last owner callback, verify live storage
                // and the exact serialized publication, then replace without a hook.
                if (conditionTransferAdmission is not null)
                {
                    conditionTransferAdmission.ValidatePublicationFence(record);
                    ValidateConditionTransferStagedFile(tempPath, serialized, committedAtUtc);
                }
                File.Replace(tempPath, normalizedPath, destinationBackupFileName: null);
            }
            else
            {
                if (resume is not null)
                {
                    // The slot diagnostic/owner fence above may have invoked a
                    // callback. Reopen live sources after it, then check the exact
                    // staged bytes/slot again immediately before no-overwrite rename.
                    if (recovery is null || !recovery.ValidateRetainedRuleSources()) throw RetainedRuleSourceRejected();
                    resume.ValidateFinalFence();
                    // Source/staging reads above may outlive cancellation or the
                    // admission. Finish with current authority only; do not start
                    // another source/staging reread after this live fence.
                    closureAdmission!.ValidateLiveAuthorityFence();
                }
                else if (closureAdmission is { CurrentEnvironment: not null })
                {
                    // Ordinary new-target imports have the same retained-source
                    // requirement as resumes. Reopen after publication/slot hooks;
                    // a prior byte check cannot authorize sources changed by them.
                    if (recovery is null || !recovery.ValidateRetainedRuleSources()) throw RetainedRuleSourceRejected();
                    closureAdmission.ValidateLiveAuthorityFence();
                }
                sr6Continuation?.ValidateFinalFence(publicationRecord, committedAtUtc, tempPath, serialized);
                File.Move(tempPath, normalizedPath, overwrite: false);
            }

            targetReplaced = true;
            try
            {
                _faultInjector.OnStage(FileWorkspaceStoreFaultStage.AfterTargetReplaced, normalizedPath, tempPath);
            }
            catch (Exception)
            {
                // The atomic rename already committed the exact, flushed record and inherited the
                // temp file's restrictive mode. A diagnostic hook cannot turn that known commit
                // into a reported failure and induce an unsafe caller retry.
            }

            if (closureAdmission?.UpdateOriginal is not null)
                FlushRuleUpdateRecordDirectory(closureAdmission.Owner.Owner, normalizedPath);
            else if (record.RetainedRuleSources is not null)
                _ = FlushRetainedDirectoryChain(Path.GetDirectoryName(normalizedPath)!);
            // Flush(true) above persists the file contents before the atomic same-directory rename.
            // System.IO does not expose a safely portable directory fsync primitive; persistence of
            // the renamed directory entry across sudden power loss remains platform-dependent.
            completionReadback?.Publish(this, normalizedPath, publicationRecord, serialized, completionObservation);
            return committedAtUtc;
        }
        finally
        {
            if (!targetReplaced && resume is null)
            {
                DeleteRegularFileIfPresent(tempPath, "workspace temporary file");
                if (stagedClosureSlot is not null)
                    DeleteRegularFileIfPresent(stagedClosureSlot, "workspace staged closure slot");
            }
        }
    }

    private static void ValidateConditionTransferStagedFile(string path, byte[] serialized, DateTimeOffset committedAtUtc)
    {
        // Inspect only: rewriting bytes or repairing metadata here could modify
        // another file through a substituted hardlink. Portable path checks do
        // not prove inode identity/link count or close concurrent same-UID races.
        ThrowIfLinkOrReparsePoint(path, "workspace temporary file");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length != serialized.LongLength)
            throw new IOException("condition_transfer_staged_record_changed");
        byte[] bytes = new byte[serialized.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1 || stream.Length != serialized.LongLength
            || !bytes.AsSpan().SequenceEqual(serialized)
            || File.GetLastWriteTimeUtc(path) != committedAtUtc.UtcDateTime
            || (!OperatingSystem.IsWindows() && File.GetUnixFileMode(path) != SecureFileMode))
            throw new IOException("condition_transfer_staged_record_changed");
        ThrowIfLinkOrReparsePoint(path, "workspace temporary file");
    }

    [Obsolete("Use Delete with an expected content revision.")]
    public bool Delete(CharacterWorkspaceId id)
    {
        WorkspaceStoreReadResult read = Get(id);
        return read.Success
               && read.Value is WorkspaceStoredDocument current
               && Delete(id, current.ContentRevision).Success;
    }

    [Obsolete("Use Delete with an expected content revision.")]
    public bool Delete(OwnerScope owner, CharacterWorkspaceId id)
    {
        if (IsInvalidScopedOwner(owner))
        {
            return false;
        }

        WorkspaceStoreReadResult read = Get(owner, id);
        if (!read.Success || read.Value is not WorkspaceStoredDocument current)
        {
            return false;
        }

        return Delete(owner, id, current.ContentRevision).Success;
    }

    public WorkspaceStoreMutationResult Delete(
        CharacterWorkspaceId id,
        long expectedContentRevision)
    {
        return DeleteCore(OwnerScope.LocalSingleUser, id, expectedContentRevision);
    }

    public WorkspaceStoreMutationResult Delete(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long expectedContentRevision)
    {
        return IsInvalidScopedOwner(owner)
            ? InvalidOwnerMutation()
            : DeleteCore(owner, id, expectedContentRevision);
    }

    public DelegatedGmCharacterEditStoreResult LookupDelegatedGmCharacterEdit(
        OwnerScope owner,
        CharacterWorkspaceId id,
        string idempotencyKeySha256,
        string commandSha256)
    {
        if (IsInvalidScopedOwner(owner))
        {
            return DelegatedEditUnavailable("Owner scope is invalid.");
        }

        if (!IsSha256(idempotencyKeySha256) || !IsSha256(commandSha256))
        {
            return DelegatedEditUnavailable("Delegated GM character-edit hashes are invalid.");
        }

        string? path = TryGetPath(owner, id);
        if (path is null)
        {
            return DelegatedEditWorkspaceMissing();
        }

        try
        {
            if (!TrySecureExistingWorkspaceDirectory(owner))
            {
                return DelegatedEditWorkspaceMissing();
            }

            using WorkspaceOperationLease operation = AcquireWorkspaceOperation(owner, path);
            WorkspaceStoreReadResult read = ReadWorkspaceUnderLease(
                owner,
                id,
                path,
                out IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> ledger);
            if (!read.Success || read.Value is not WorkspaceStoredDocument current)
            {
                return DelegatedEditFromRead(read);
            }

            return ResolveDelegatedEditReplay(
                ledger,
                owner,
                id,
                idempotencyKeySha256,
                commandSha256,
                current.ContentRevision,
                current.LocalHistory);
        }
        catch (IOException)
        {
            return DelegatedEditUnavailable("Workspace storage is unavailable.");
        }
        catch (UnauthorizedAccessException)
        {
            return DelegatedEditUnavailable("Workspace storage is unavailable.");
        }
    }

    public DelegatedGmCharacterEditStoreResult ApplyDelegatedGmCharacterEdit(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long expectedContentRevision,
        WorkspaceDocument document,
        DelegatedGmCharacterEditLedgerEntry ledgerEntry)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(ledgerEntry);
        if (IsInvalidScopedOwner(owner))
        {
            return DelegatedEditUnavailable("Owner scope is invalid.");
        }

        if (!IsSha256(ledgerEntry.IdempotencyKeySha256)
            || !IsSha256(ledgerEntry.CommandSha256))
        {
            return DelegatedEditUnavailable("Delegated GM character-edit hashes are invalid.");
        }

        string? path = TryGetPath(owner, id);
        if (path is null)
        {
            return DelegatedEditWorkspaceMissing();
        }

        try
        {
            EnsureWorkspaceDirectory(owner);
            using WorkspaceOperationLease operation = AcquireWorkspaceOperation(owner, path);
            WorkspaceStoreReadResult read = ReadWorkspaceUnderLease(
                owner,
                id,
                path,
                out IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> ledger);
            if (!read.Success || read.Value is not WorkspaceStoredDocument current)
            {
                return DelegatedEditFromRead(read);
            }

            DelegatedGmCharacterEditStoreResult replay = ResolveDelegatedEditReplay(
                ledger,
                owner,
                id,
                ledgerEntry.IdempotencyKeySha256,
                ledgerEntry.CommandSha256,
                current.ContentRevision,
                current.LocalHistory);
            if (replay.Outcome != DelegatedGmCharacterEditStoreOutcome.NotFound)
            {
                return replay;
            }

            if (current.ContentRevision != expectedContentRevision)
            {
                return new DelegatedGmCharacterEditStoreResult(
                    DelegatedGmCharacterEditStoreOutcome.RevisionConflict,
                    CurrentRevision: current.ContentRevision,
                    Error: "Workspace content revision does not match the expected revision.");
            }

            if (!HasSameAuxiliaryState(current.Document, document))
            {
                return DelegatedEditUnavailable(
                    "Generic delegated editing cannot change workspace auxiliary state.");
            }

            if (current.ContentRevision == long.MaxValue
                || ledger.Count >= MaximumDelegatedEditAuditEntries
                || !IsValidDelegatedEditLedgerEntry(owner, id, expectedContentRevision, ledgerEntry))
            {
                return DelegatedEditUnavailable(
                    "Delegated GM character-edit commit is invalid or its immutable audit ledger is full.");
            }

            long nextContentRevision = current.ContentRevision + 1;
            DelegatedGmCharacterEditLedgerEntry[] updatedLedger =
            [
                .. ledger,
                ledgerEntry
            ];
            // Only the store's private import floor opens a local execution
            // segment. Portable boundaries themselves never grant this ability.
            IReadOnlyList<int> segmentStarts = current.DelegatedGmHistorySegmentStarts;
            if (ledger.Count > 0
                && current.LocalHistory!.IsImportedRevision(ledger[^1].Receipt.NewRevision))
                segmentStarts = [.. segmentStarts, ledger.Count];
            if (!DelegatedGmCharacterEditLedgerValidator.IsValidSegmentedLedger(
                    owner,
                    id,
                    nextContentRevision,
                    updatedLedger,
                    segmentStarts))
            {
                return DelegatedEditUnavailable(
                    "Delegated GM character-edit commit would corrupt the immutable audit ledger.");
            }

            PersistedWorkspaceRecord record = BuildPersistedRecord(
                document,
                nextContentRevision,
                current.SavedRevision,
                current.LocalHistory!,
                updatedLedger,
                segmentStarts);
            _ = WriteRecordAtomically(
                path,
                record,
                WorkspaceWriteDisposition.ReplaceExisting);
            return new DelegatedGmCharacterEditStoreResult(
                DelegatedGmCharacterEditStoreOutcome.Applied,
                ledgerEntry.Receipt,
                nextContentRevision);
        }
        catch (IOException)
        {
            return DelegatedEditUnavailable("Workspace storage is unavailable.");
        }
        catch (UnauthorizedAccessException)
        {
            return DelegatedEditUnavailable("Workspace storage is unavailable.");
        }
    }

    private WorkspaceStoreMutationResult DeleteCore(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long expectedContentRevision)
    {
        string? path = TryGetPath(owner, id);
        if (path is null)
        {
            return new WorkspaceStoreMutationResult(WorkspaceOperationOutcome.Missing);
        }

        try
        {
            if (!TrySecureExistingWorkspaceDirectory(owner))
            {
                return new WorkspaceStoreMutationResult(WorkspaceOperationOutcome.Missing);
            }

            using WorkspaceOperationLease operation = AcquireWorkspaceOperation(owner, path);
            WorkspaceStoreReadResult read = ReadWorkspaceUnderLease(owner, id, path);
            if (!read.Success || read.Value is not WorkspaceStoredDocument current)
            {
                return MutationFromRead(read);
            }

            if (current.ContentRevision != expectedContentRevision)
            {
                return ConflictMutation(current);
            }

            if (HasPendingGearEquipment(current))
                return UnavailableMutation("Resolve the original pending Gear operation before deleting this runner.");
            PreserveConditionOriginalsBeforeDelete5472(owner, id, path, current);
            PreserveGearOriginalsBeforeDelete(owner, id, path, current);
            PreserveGearSaleOriginalsBeforeDelete(owner, id, path, current);
            PreserveSpecializationOriginalsBeforeDelete(owner, id, path, current);

            RotateContinuationSlotUnderLease(path);
            File.Delete(path);
            return new WorkspaceStoreMutationResult(
                WorkspaceOperationOutcome.Success,
                ToEntry(current));
        }
        catch (IOException)
        {
            return UnavailableMutation("Workspace storage is unavailable.");
        }
        catch (UnauthorizedAccessException)
        {
            return UnavailableMutation("Workspace storage is unavailable.");
        }
    }

    private WorkspaceStoreReadResult ReadWorkspaceUnderLease(
        OwnerScope owner,
        CharacterWorkspaceId id,
        string path)
    {
        return ReadWorkspaceUnderLease(owner, id, path, out _);
    }

    private WorkspaceStoreReadResult ReadWorkspaceUnderLease(
        OwnerScope owner,
        CharacterWorkspaceId id,
        string path,
        out IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> delegatedEditLedger,
        bool continuationRead = false,
        bool localAdoptionRead = false,
        bool reuseReadValidation = false,
        bool privateClosureRead = false,
        bool reuseCurrentCaptureForRead = false,
        PrivateCurrentRuleEnvironmentAdmission.CurrentReadEvaluation? currentRead = null,
        CancellationToken cancellation = default,
        OrdinaryRosterRecordRead? ordinaryRosterRead = null,
        bool sharedRead = false,
        SessionPlayReadScope? sessionPlayRead = null,
        NativePlayReadback1414? nativePlayRead = null,
        bool checkpointRead = false,
        CompletionReadbackHandoff? completionReadback = null,
        CurrentDisplayObservation6178? displayObservation = null,
        PrivateClosureRestoreAdmission? localCapture = null,
        LeasedCompletionProjection? completionProjection = null,
        InitialNativePlayCompletion? initialNativeCompletion = null)
    {
        using var openTiming = StartupActivities8910.StartActivity("workspace-open");
        using var completionRead = completionReadback?.Open(this, owner, id, path);
        delegatedEditLedger = [];
        ThrowIfLinkOrReparsePoint(path, "workspace target");
        if (!File.Exists(path))
        {
            return MissingRead();
        }

        SetSecureFileMode(path);
        DateTimeOffset persistedLastUpdatedUtc = new(
            File.GetLastWriteTimeUtc(path),
            TimeSpan.Zero);
        PersistedWorkspaceRecord? record;
        string? recordDigest = null;
        using var decodeTiming = StartupActivities8910.StartActivity("record-read-decode");
        try
        {
            using FileStream stream = new(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                FileBufferSize,
                FileOptions.SequentialScan);
            if (_retainedRuleSourcesEnabled && stream.Length > MaximumRetainedWorkspaceRecordBytes)
                return CorruptRead();
            if (ordinaryRosterRead is not null
                && (localAdoptionRead
                    || continuationRead != ordinaryRosterRead.ExactContinuation
                    || privateClosureRead != ordinaryRosterRead.ExactContinuation
                    || reuseReadValidation == ordinaryRosterRead.ExactContinuation))
                return CorruptRead();
            record = completionRead is not null
                ? completionRead.ReadRecord(stream)
                : ordinaryRosterRead is not null
                ? ordinaryRosterRead.Read(stream, out recordDigest)
                : continuationRead
                    ? ReadExactContinuationRecord(stream)
                    : reuseReadValidation && !localAdoptionRead
                        ? ReadRecordWithDigest(stream, out recordDigest)
                        : ReadAdmittedWorkspaceRecord(stream);
            // Retained display reuse is operation-local; it must not seed the
            // store's ordinary byte-keyed historical validation cache.
            if (continuationRead) recordDigest = null;
        }
        catch (JsonException)
        {
            return CorruptRead();
        }
        decodeTiming?.Stop();

        using var materializeTiming = StartupActivities8910.StartActivity("record-materialize");
        if (record is null
            || !TryMaterializeDisplayRecord(
                record,
                ordinaryRosterRead,
                out WorkspaceDocument document,
                out long contentRevision,
                out long savedRevision,
                out bool requiresLegacyMigration))
        {
            return CorruptRead();
        }
        // Migration writes a new record. Restart from fresh bytes under the writer
        // lease; never upgrade a live shared lease or publish from its snapshot.
        if (sharedRead && requiresLegacyMigration)
            throw new WorkspaceReadRequiresExclusiveLeaseException();
        materializeTiming?.Stop();

        using var historyTiming = StartupActivities8910.StartActivity("record-history-ledger");
        if (!TryMaterializeDelegatedEditLedger(
                owner,
                id,
                contentRevision,
                record.DelegatedGmCharacterEdits,
                record.RecordSchemaVersion >= 4 ? record.DelegatedGmHistorySegmentStarts : [],
                out delegatedEditLedger))
        {
            return CorruptRead();
        }

        // Version 3 made local provenance mandatory. Version 4 additionally
        // preserves portable GM execution segments so an older binary cannot
        // silently flatten history while writing a version-3 record.
        WorkspaceLocalHistory? localHistory = record.LocalHistory;
        if (record.RecordSchemaVersion >= 3)
        {
            if (localHistory is null || !localHistory.IsValid(contentRevision))
                return CorruptRead();
        }
        else
        {
            if (localHistory is not null)
                return CorruptRead();
            localHistory = CreateLocalHistory();
        }
        historyTiming?.Stop();
        if (!IsValidSr6PlayIdentity(owner, id, localHistory, document.AuxiliaryState))
            return CorruptRead();

        // Reference-bearing variants cannot be exported, adopted or restored
        // until an authorized private-byte copy protocol exists. Legacy paths keep working.
        // Current calculations must enter WithCurrentRuleEnvironment with retained sources.
        // Custody alone never authorizes normal reads or computations.
        if (!privateClosureRead && (record.RetainedRuleSources?.PrivateClosureBinding is not null
            || record.RetainedRuleSources?.CurrentEnvironment is not null)) return UnavailableRead();
        // Only the ordinary canonical continuation lane admits finalized SR6.
        // It validates the exact current observation without issuing replay authority.
        bool ordinarySr6Continuation = continuationRead && !privateClosureRead && !localAdoptionRead
            && document.RulesetId == RulesetDefaults.Sr6;
        if (ordinarySr6Continuation && !new Sr6WorkspaceContinuationValidator().TryValidate(
                new(id, document, contentRevision, savedRevision, persistedLastUpdatedUtc)
                {
                    HasDelegatedGmHistory = delegatedEditLedger.Count > 0,
                    DelegatedGmHistorySegmentStarts = record.DelegatedGmHistorySegmentStarts ?? []
                }, owner, out _))
            return UnavailableRead();
        // A plain local checkpoint preserves SR6 receipts in the same record.
        // Adoption and retained-rule reads still require their own support.
        if ((continuationRead || localAdoptionRead || privateClosureRead && (!checkpointRead || record.RetainedRuleSources is not null))
            && (record.AuxiliaryState?.Sr6CareerAttributeReceipts is not null
                || record.AuxiliaryState?.Sr6PlayReceipts is not null)
            && !ordinarySr6Continuation)
            return UnavailableRead();
        if (((continuationRead && !privateClosureRead) || localAdoptionRead) && record.RetainedRuleSources is not null)
            return UnavailableRead();
        RetainedRuleSourceWorkspace? recovered;
        nativePlayRead?.ValidateRecord(owner, id, record, currentRead, sessionPlayRead, ordinaryRosterRead);
        try { recovered = OpenRecordRuleSources(owner, id, record, reuseCurrentCaptureForRead: reuseCurrentCaptureForRead,
            currentRead: currentRead, cancellation: cancellation, newWorkspaceStorageSemantics: nativePlayRead?.Semantics,
            completionProjection: completionProjection, displayObservation: displayObservation); }
        catch (Exception error) when (IsRetainedRuleSourceFailure(error)) { return CorruptRead(); }
        // Only the closed display operation may extend this recovery lifetime
        // through projection. Other readers retain their existing ownership.
        using var recoveryLifetime = ordinaryRosterRead is { CanReuse: true } || sessionPlayRead is not null || nativePlayRead is not null ? null : recovered;
        if (ordinaryRosterRead is { CanReuse: true }) ordinaryRosterRead.RetainRuleSources(recovered);
        sessionPlayRead?.RetainRuleSources(recovered);
        nativePlayRead?.RetainRuleSources(recovered);
        var recovery = recovered;
        bool campaignTagged = document.AuxiliaryState.CharacterCreationFinalizationArchive?.CompletionAuthority?.Proposal.CampaignAuthority is not null;
        using var completionRecovery = requiresLegacyMigration ? null : completionRead?.Bind(record, recovery);
        using var displayRecovery = displayObservation?.BindCompletionArchive(owner, record, document, recovery,
            requiresLegacyMigration, cancellation);
        using var localProjection = !requiresLegacyMigration && privateClosureRead && continuationRead
            && localCapture is { CaptureOnly: true, LocalCompletion: { } local, Target: { Exists: true } target }
            && record.RetainedRuleSources is { CurrentEnvironment: null, PrivateClosureBinding: null }
            && target.WorkspaceId == id && target.IncarnationId == localHistory.IncarnationId
            && target.SlotGeneration == ReadContinuationSlotUnderLease(path)
            && local.MatchesTimestamp(persistedLastUpdatedUtc)
            && CharacterCreationFinalizationDigest.Compute(record) == localCapture.TargetRecordDigest
                ? local.BindLocalRecord(owner, id, _retainedCharacterQueries, document, contentRevision, savedRevision, recovery, cancellation)
                : null;
        ICharacterCreationRuleSourceRecovery? authorityRecovery =
            (ICharacterCreationRuleSourceRecovery?)completionRecovery ?? (ICharacterCreationRuleSourceRecovery?)displayRecovery
            ?? (ICharacterCreationRuleSourceRecovery?)localProjection ?? recovery;
        using var augmentationTiming = StartupActivities8910.StartActivity("record-augmentation-ledger");
        using var historyValidation = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        if (!TryReadAugmentationLedger(document.Content, contentRevision, out _, id.Value))
            return CorruptRead();
        augmentationTiming?.Stop();
        ReadValidationKey? validationKey = recordDigest is not null && !requiresLegacyMigration
            ? new(owner.NormalizedValue, id, recordDigest)
            : null;
        // A reference-bearing read must also seed the current operation's exact
        // draft-prefix memo for nested ordinary readers. The record-only cache
        // has no replay inputs and cannot stand in for that validation.
        bool validateHistory = campaignTagged || recovery is not null || !HasReadValidation(validationKey);
        // A nonmigrating completed read already has every field of the final
        // observation. Validate its detached graph once and retain only the
        // existing object-bound history proof through the remaining read gates.
        WorkspaceStoredDocument? completedObservation = validateHistory && !requiresLegacyMigration
            && record.RecordSchemaVersion >= 4
            && CharacterCreationReceiptHistory3659.CanValidateCompletedRead(document, _retainedCharacterQueries)
            ? new(id, document, contentRevision, savedRevision, persistedLastUpdatedUtc)
            {
                LocalHistory = localHistory,
                DelegatedGmHistorySegmentStarts = record.DelegatedGmHistorySegmentStarts!,
                HasDelegatedGmHistory = delegatedEditLedger.Count > 0
            }
            : null;
        WorkspaceStoredDocument? provenObservation = null;
        using (var leasedProjection = validateHistory && ReferenceEquals(authorityRecovery, recovery)
            ? completionProjection?.Bind(record, document, recovery, cancellation, requiresLegacyMigration) : null)
        using (var nativeProjection = validateHistory && ReferenceEquals(authorityRecovery, recovery) && leasedProjection is null
            ? initialNativeCompletion?.BindInitial(record, document, recovery, cancellation, requiresLegacyMigration) : null)
        {
            var validationRecovery = (ICharacterCreationRuleSourceRecovery?)nativeProjection
                ?? (ICharacterCreationRuleSourceRecovery?)leasedProjection ?? authorityRecovery;
            if (validateHistory
                && (!WorkspaceDrugDoseLifecycle.IsValidState(new(id, document, contentRevision, savedRevision, persistedLastUpdatedUtc), owner)
                    || !IsValidAuxiliaryStateAndCompletion(id, contentRevision, document, validationRecovery,
                        completedObservation, out provenObservation, cancellation)
                    || !CharacterCareerCustomDrugPurchaseTransaction.IsValidHistory(id, document, contentRevision, savedRevision)
                    || !Sr6CreationFinalizationIntegrity.IsValidCurrentDocument(document, contentRevision)
                    || !CharacterCreationCompletionDraftTransaction.IsValidCurrentDocument(document, contentRevision)))
            {
                return CorruptRead();
            }
        }

        if (localHistory.LocalAdoption is { } adoption)
        {
            if (adoption.WorkspaceId != id) return CorruptRead();
            // A durable claim retires local access even before its file has
            // reached the account directory. Unlinking or a second account must
            // not make the claimed runner available for another adoption.
            if (adoption.OwnerId != owner.NormalizedValue
                && !(localAdoptionRead && owner.IsLocalSingleUser))
                return MissingRead();
        }

        IReadOnlyList<int> segmentStarts;
        if (record.RecordSchemaVersion >= 4)
        {
            segmentStarts = record.DelegatedGmHistorySegmentStarts!;
        }
        else
        {
            // Legacy records must pass the old whole-ledger constraints before
            // migration supplies an explicit boundary for an existing local suffix.
            if (record.DelegatedGmHistorySegmentStarts is not null)
                return CorruptRead();
            int firstLocal = FindFirstLocalDelegatedEdit(delegatedEditLedger, localHistory);
            segmentStarts = firstLocal > 0 && firstLocal < delegatedEditLedger.Count ? [firstLocal] : [];
        }
        if (!HasValidLocalDelegatedEditSegments(delegatedEditLedger, segmentStarts, localHistory))
            return CorruptRead();

        DateTimeOffset? migratedAtUtc = null;
        if (continuationRead && requiresLegacyMigration)
        {
            // Export must not rewrite the source or invent revision authority.
            // An ordinary local read may migrate the legacy record first.
            return UnavailableRead();
        }
        if (continuationRead && record.Envelope != document.PayloadEnvelope)
            return CorruptRead();
        if (requiresLegacyMigration)
        {
            // Records without revisions predate dirty-state tracking and are treated as an
            // existing checkpoint at revision 1. Version-1 records retain their existing
            // revisions while being rewritten into the typed auxiliary-state envelope.
            PersistedWorkspaceRecord migrated = BuildPersistedRecord(
                document,
                contentRevision,
                savedRevision,
                localHistory,
                delegatedEditLedger,
                segmentStarts);
            migratedAtUtc = WriteRecordAtomically(
                path,
                migrated,
                WorkspaceWriteDisposition.ReplaceExisting,
                persistedLastUpdatedUtc);
        }

        DateTimeOffset lastUpdatedUtc = migratedAtUtc ?? persistedLastUpdatedUtc;
        // ActivityStopped runs synchronously. Finish the open span before
        // rechecking the retained sources used to acknowledge this save.
        openTiming?.Stop();
        // A synchronous validation observer must not mutate the shared graph
        // and seed the existing byte-keyed history cache with that new graph.
        ordinaryRosterRead?.RevalidateMaterialization();
        if (provenObservation is not null
            && (authorityRecovery is not null && !authorityRecovery.ValidateRetainedRuleSources()
                || provenObservation.CreationReceiptHistory3659 is not { } proof
                || !proof.IsBoundTo(provenObservation)))
            return CorruptRead();
        RememberReadValidation(validationKey);
        var result = new WorkspaceStoreReadResult(
            WorkspaceOperationOutcome.Success,
            provenObservation ?? new WorkspaceStoredDocument(
                id,
                document,
                contentRevision,
                savedRevision,
                lastUpdatedUtc)
            {
                LocalHistory = localHistory,
                DelegatedGmHistorySegmentStarts = segmentStarts,
                HasDelegatedGmHistory = delegatedEditLedger.Count > 0
            }.WithValidatedCreationReceiptHistory(authorityRecovery, cancellation));
        completionRead?.Complete(completionRecovery);
        return result;
    }

    private static bool TryMaterializeRecord(
        PersistedWorkspaceRecord record,
        out WorkspaceDocument document,
        out long contentRevision,
        out long savedRevision,
        out bool requiresLegacyMigration)
    {
        if (!HasSupportedSr6RecordSchema(record))
        {
            document = null!;
            contentRevision = 0;
            savedRevision = 0;
            requiresLegacyMigration = false;
            return false;
        }

        bool revisionsRequireMigration = record.ContentRevision is null && record.SavedRevision is null;
        if (revisionsRequireMigration && record.RecordSchemaVersion is >= 2)
        {
            document = null!;
            contentRevision = 0;
            savedRevision = 0;
            requiresLegacyMigration = false;
            return false;
        }
        bool recordEnvelopeRequiresMigration = record.RecordSchemaVersion is null
                                               || record.RecordSchemaVersion < CurrentWorkspaceRecordSchemaVersion;
        requiresLegacyMigration = revisionsRequireMigration || recordEnvelopeRequiresMigration;
        if ((record.RecordSchemaVersion is null or < 2) && record.AuxiliaryState is not null)
        {
            document = null!;
            contentRevision = 0;
            savedRevision = 0;
            return false;
        }

        if (revisionsRequireMigration)
        {
            contentRevision = LegacyMigratedRevision;
            savedRevision = LegacyMigratedRevision;
        }
        else if (record.ContentRevision is not long persistedContentRevision
                 || record.SavedRevision is not long persistedSavedRevision
                 || persistedContentRevision < InitialContentRevision
                 || persistedSavedRevision < InitialSavedRevision
                 || persistedSavedRevision > persistedContentRevision)
        {
            document = null!;
            contentRevision = 0;
            savedRevision = 0;
            return false;
        }
        else
        {
            contentRevision = persistedContentRevision;
            savedRevision = persistedSavedRevision;
        }

        string? content = ResolveContent(record);
        if (string.IsNullOrWhiteSpace(content))
        {
            document = null!;
            return false;
        }

        if (!TryParseFormat(record.Format, out WorkspaceDocumentFormat format))
        {
            document = null!;
            return false;
        }

        string rulesetId = ResolveRulesetId(record, content);
        if (string.IsNullOrWhiteSpace(rulesetId))
        {
            document = null!;
            return false;
        }

        WorkspaceDocumentState state = ResolveState(record, content, rulesetId);
        document = new WorkspaceDocument(state, format);
        if (state.AuxiliaryState.Sr6PlayReceipts is { } play
            && (play.Count == 0 || play[0]?.Command?.Review is not { } review
                || !IsValidSr6PlayDocument(review.WorkspaceId, contentRevision, document)))
        {
            document = null!;
            return false;
        }
        return true;
    }

    private static WorkspaceLocalHistory CreateLocalHistory() => new(Guid.NewGuid().ToString("N"), 0, null);

    private static PersistedWorkspaceRecord BuildPersistedRecord(
        WorkspaceDocument document,
        long contentRevision,
        long savedRevision,
        WorkspaceLocalHistory localHistory,
        IReadOnlyList<DelegatedGmCharacterEditLedgerEntry>? delegatedEditLedger = null,
        IReadOnlyList<int>? segmentStarts = null)
    {
        if (!Sr6CreationFinalizationIntegrity.IsValidCurrentDocument(document, contentRevision))
            throw new IOException("SR6 finalized character state is inconsistent.");
        if (!Sr6PlayIntegrity.MatchesCurrentState(document.Content, document.AuxiliaryState))
            throw new IOException("SR6 play counters do not match their history.");
        if (document.AuxiliaryState.Sr6PlayReceipts is { } play
            && (play.Count == 0 || play[0]?.Command?.Review is not { } review
                || !IsValidSr6PlayDocument(review.WorkspaceId, contentRevision, document)))
            throw new IOException("SR6 play state is inconsistent.");
        // Completion validation runs in WriteRecordAtomically after private references
        // have been preserved and independently restored from the leased record.
        if (localHistory is null || !localHistory.IsValid(contentRevision))
            throw new InvalidOperationException("Workspace local history is invalid.");
        segmentStarts ??= [];
        if (!HasValidLocalDelegatedEditSegments(delegatedEditLedger ?? [], segmentStarts, localHistory))
            throw new InvalidOperationException("Workspace GM execution segments are invalid.");
        return new PersistedWorkspaceRecord(document.Format.ToString())
        {
            RecordSchemaVersion = document.AuxiliaryState.Sr6PlayReceipts is { Count: > 0 }
                ? Sr6PlayRecordSchemaVersion
                : document.AuxiliaryState.Sr6CareerAttributeReceipts is { Count: > 0 }
                    ? Sr6CareerAttributeRecordSchemaVersion : CurrentWorkspaceRecordSchemaVersion,
            LocalHistory = localHistory,
            DelegatedGmHistorySegmentStarts = segmentStarts.ToArray(),
            Envelope = NormalizeEnvelope(document.State),
            ContentRevision = contentRevision,
            SavedRevision = savedRevision,
            AuxiliaryState = document.AuxiliaryState.IsEmpty
                ? null
                : document.AuxiliaryState,
            DelegatedGmCharacterEdits = delegatedEditLedger is { Count: > 0 }
                ? delegatedEditLedger.ToArray()
                : null
        };
    }

    private static bool TryMaterializeDelegatedEditLedger(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long currentContentRevision,
        DelegatedGmCharacterEditLedgerEntry[]? persisted,
        IReadOnlyList<int>? segmentStarts,
        out IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> ledger)
    {
        ledger = [];
        persisted ??= [];

        if (persisted.Length > MaximumDelegatedEditAuditEntries)
        {
            return false;
        }

        if (!DelegatedGmCharacterEditLedgerValidator.IsValidSegmentedLedger(
                owner,
                id,
                currentContentRevision,
                persisted,
                segmentStarts))
        {
            return false;
        }

        ledger = persisted;
        return true;
    }

    private static int FindFirstLocalDelegatedEdit(
        IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> ledger,
        WorkspaceLocalHistory localHistory)
    {
        int firstLocal = 0;
        while (firstLocal < ledger.Count
               && localHistory.IsImportedRevision(ledger[firstLocal].Receipt.NewRevision))
            firstLocal++;
        return firstLocal;
    }

    private static bool HasValidLocalDelegatedEditSegments(
        IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> ledger,
        IReadOnlyList<int> segmentStarts,
        WorkspaceLocalHistory localHistory)
    {
        int firstLocal = FindFirstLocalDelegatedEdit(ledger, localHistory);
        int previousStart = 0;
        bool startsLocalSuffix = firstLocal == 0 || firstLocal == ledger.Count;
        foreach (int start in segmentStarts)
        {
            // No uploaded or accidental boundary can reset the already-local
            // authority epoch. Historical boundaries remain fully portable.
            if (start <= previousStart || start >= ledger.Count || start > firstLocal)
                return false;
            if (start == firstLocal)
                startsLocalSuffix = true;
            previousStart = start;
        }
        return startsLocalSuffix;
    }

    private static WorkspaceStoreEntry ToEntry(WorkspaceStoredDocument document)
    {
        return new WorkspaceStoreEntry(
            document.Id,
            document.LastUpdatedUtc,
            document.ContentRevision,
            document.SavedRevision);
    }

    private static WorkspaceStoreMutationResult SuccessfulMutation(
        CharacterWorkspaceId id,
        DateTimeOffset lastUpdatedUtc,
        long contentRevision,
        long savedRevision)
    {
        return new WorkspaceStoreMutationResult(
            WorkspaceOperationOutcome.Success,
            new WorkspaceStoreEntry(
                id,
                lastUpdatedUtc,
                contentRevision,
                savedRevision));
    }

    private static WorkspaceStoreMutationResult ConflictMutation(WorkspaceStoredDocument current)
    {
        return new WorkspaceStoreMutationResult(
            WorkspaceOperationOutcome.Conflict,
            ToEntry(current),
            "Workspace content revision does not match the expected revision.");
    }

    private static WorkspaceStoreMutationResult AuxiliaryStateConflictMutation(
        WorkspaceStoredDocument current)
    {
        return new WorkspaceStoreMutationResult(
            WorkspaceOperationOutcome.Conflict,
            ToEntry(current),
            "Workspace auxiliary state does not match the expected authoritative state.");
    }

    private static bool HasSameAuxiliaryState(
        WorkspaceDocument current,
        WorkspaceDocument replacement)
    {
        return string.Equals(
            current.AuxiliaryStateDigest,
            replacement.AuxiliaryStateDigest,
            StringComparison.Ordinal);
    }

    private static bool IsValidAuxiliaryStateAndCompletion(CharacterWorkspaceId id, long revision,
        WorkspaceDocument document, ICharacterCreationRuleSourceRecovery? recovery,
        WorkspaceStoredDocument? completedObservation, out WorkspaceStoredDocument? provenObservation,
        CancellationToken cancellationToken)
    {
        using var auxiliaryTiming = StartupActivities8910.StartActivity("auxiliary-validation");
        using var predecode8991 = CharacterCreationValidationTiming8991.Begin(auxiliaryTiming);
        provenObservation = null;
        if (!IsValidSr6PlayDocument(id, revision, document)) return false;
        if (completedObservation is null)
            return WorkspaceAuxiliaryStateIntegrity.IsValidShapeAndCurrentCompletion(id, revision, document, recovery, cancellationToken);
        provenObservation = CharacterCreationReceiptHistory3659.ValidateCompletedRead(completedObservation, recovery, cancellationToken);
        return provenObservation is not null;
    }

    private static bool IsValidAuxiliaryState(
        CharacterWorkspaceId workspaceId,
        long currentContentRevision,
        WorkspaceDocumentAuxiliaryState state,
        ICharacterCreationRuleSourceRecovery? recovery = null)
    {
        using var auxiliaryTiming = StartupActivities8910.StartActivity("auxiliary-validation");
        using var predecode8991 = CharacterCreationValidationTiming8991.Begin(auxiliaryTiming);
        return Sr6PlayIntegrity.IsValidLedger(workspaceId, currentContentRevision, state)
            && WorkspaceAuxiliaryStateIntegrity.IsValidShape(workspaceId, currentContentRevision, state, recovery);
    }

    private static bool IsValidAuxiliaryStateTransition(
        CharacterWorkspaceId workspaceId,
        long previousContentRevision,
        long previousSavedRevision,
        long nextContentRevision,
        WorkspaceDocumentAuxiliaryState currentState,
        WorkspaceDocumentAuxiliaryState replacementState,
        WorkspaceDocument currentDocument,
        WorkspaceDocument replacementDocument,
        ICharacterCreationRuleSourceRecovery? recovery = null)
    {
        if (!IsValidAuxiliaryState(workspaceId, nextContentRevision, replacementState, recovery))
        {
            return false;
        }

        // Only the leased dose lifecycle writer may change its persisted state.
        if (!WorkspaceDrugDoseLifecycle.SameState(currentState, replacementState)) return false;
        if (!CharacterCareerGearEquipmentTransaction.Same(currentState.CharacterCareerLoadoutPresets,
                replacementState.CharacterCareerLoadoutPresets)) return false;
        if (!CharacterCareerGearEquipmentTransaction.Same(currentState.RunContactPlan,
                replacementState.RunContactPlan)) return false;
        if (!CharacterCareerGearEquipmentTransaction.Same(currentState.CharacterSustainedSpellReceipts,
                replacementState.CharacterSustainedSpellReceipts)) return false;
        if (!Chummer.Application.Characters.CharacterCareerGearEquipmentTransaction.Same(currentState.SessionConditionTransfers, replacementState.SessionConditionTransfers)
            || !Chummer.Application.Characters.CharacterCareerGearEquipmentTransaction.Same(currentState.SessionCondition, replacementState.SessionCondition)) return false;
        // Natural recovery owns this ledger, including unresolved roll fences.
        if (!string.Equals(JsonSerializer.Serialize(currentState.Sr5NaturalRecovery),
                JsonSerializer.Serialize(replacementState.Sr5NaturalRecovery), StringComparison.Ordinal))
            return false;

        // Composite commands may be issued only by CommitCompletionDraft.
        // Generic mutations must retain every historical composite receipt.
        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCreationCompletionDrafts),
                JsonSerializer.Serialize(replacementState.CharacterCreationCompletionDrafts), StringComparison.Ordinal))
            return false;
        // SR6 choices have their own source-validated transaction. No generic
        // writer, including an unrelated lane, can replace or discard them.
        if (!string.Equals(JsonSerializer.Serialize(currentState.Sr6LifePathReceipts),
                JsonSerializer.Serialize(replacementState.Sr6LifePathReceipts), StringComparison.Ordinal))
            return false;
        if (!string.Equals(JsonSerializer.Serialize(currentState.Sr6LifePathPlayerStoryReceipts),
                JsonSerializer.Serialize(replacementState.Sr6LifePathPlayerStoryReceipts), StringComparison.Ordinal))
            return false;
        if (!string.Equals(JsonSerializer.Serialize(currentState.Sr6LifePathProfileReceipts),
                JsonSerializer.Serialize(replacementState.Sr6LifePathProfileReceipts), StringComparison.Ordinal))
            return false;
        if (!string.Equals(JsonSerializer.Serialize(currentState.Sr6CareerAttributeReceipts),
                JsonSerializer.Serialize(replacementState.Sr6CareerAttributeReceipts), StringComparison.Ordinal))
            return false;
        if (Sr6PlayIntegrity.Digest(currentState.Sr6PlayReceipts)
                != Sr6PlayIntegrity.Digest(replacementState.Sr6PlayReceipts))
            return false;

        if (!string.Equals(JsonSerializer.Serialize(currentState.Sr6CreationFinalizationArchive),
                JsonSerializer.Serialize(replacementState.Sr6CreationFinalizationArchive), StringComparison.Ordinal))
            return false;

        // Manual typed purchases are issued only by CommitLoadout. Hashing a
        // caller-built draft/receipt is not authority, including sibling writes.
        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCreationLoadoutDraft),
                JsonSerializer.Serialize(replacementState.CharacterCreationLoadoutDraft), StringComparison.Ordinal)
            || !string.Equals(JsonSerializer.Serialize(currentState.CharacterCreationLoadoutReceipts),
                JsonSerializer.Serialize(replacementState.CharacterCreationLoadoutReceipts), StringComparison.Ordinal))
            return false;
        if (!string.Equals(JsonSerializer.Serialize(currentState.Sr6CreationFoundationDecisions),
                JsonSerializer.Serialize(replacementState.Sr6CreationFoundationDecisions), StringComparison.Ordinal))
            return false;

        if (!string.Equals(
                JsonSerializer.Serialize(currentState.CharacterCreationFinalizationArchive),
                JsonSerializer.Serialize(replacementState.CharacterCreationFinalizationArchive),
                StringComparison.Ordinal)
            && (currentState.CharacterCreationFinalizationReceipts is not null
                || replacementState.CharacterCreationFinalizationReceipts is not { Count: 1 }))
        {
            // A completed Creation history cannot be replaced or removed by a
            // later Career mutation, including lanes with early returns below.
            return false;
        }

        // Commerce receipts cannot be forged, removed or rewritten by generic mutations.
        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerImplantCommerceReceipts),
                JsonSerializer.Serialize(replacementState.CharacterCareerImplantCommerceReceipts), StringComparison.Ordinal))
            return false;

        // Additional-dose receipts are immutable outside the dedicated leased transaction.
        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerCustomDrugPurchaseReceipts),
                JsonSerializer.Serialize(replacementState.CharacterCareerCustomDrugPurchaseReceipts), StringComparison.Ordinal))
            return false;

        // Complex-form receipts can only change through the dedicated leased transaction.
        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerComplexFormLearningReceipts),
                JsonSerializer.Serialize(replacementState.CharacterCareerComplexFormLearningReceipts), StringComparison.Ordinal))
            return false;

        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerFreeSpriteConversionReceipts),
                JsonSerializer.Serialize(replacementState.CharacterCareerFreeSpriteConversionReceipts), StringComparison.Ordinal)) return false;
        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerSpiritFetteringReceipts),
                JsonSerializer.Serialize(replacementState.CharacterCareerSpiritFetteringReceipts), StringComparison.Ordinal)) return false;
        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerMartialAcquisitionReceipts),
                JsonSerializer.Serialize(replacementState.CharacterCareerMartialAcquisitionReceipts), StringComparison.Ordinal))
            return false;
        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerFocusBondingReceipts),
                JsonSerializer.Serialize(replacementState.CharacterCareerFocusBondingReceipts), StringComparison.Ordinal)) return false;
        if (!string.Equals(JsonSerializer.Serialize(currentState.WorkspaceWizardReceipts),
                JsonSerializer.Serialize(replacementState.WorkspaceWizardReceipts), StringComparison.Ordinal)) return false;
        // Gear and spell receipts are issued only by their dedicated source-admitted transactions.
        // Check before every generic lane early return so none can append, replace or remove history.
        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerGearPurchaseReceipts),
                JsonSerializer.Serialize(replacementState.CharacterCareerGearPurchaseReceipts), StringComparison.Ordinal)
            || !string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerSpellLearningReceipts),
                JsonSerializer.Serialize(replacementState.CharacterCareerSpellLearningReceipts), StringComparison.Ordinal))
            return false;

        // Contact history is issued only by CommitCareerContacts under the workspace lease.
        // Check before every generic lane's early return, preserving all other ledgers.
        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerContactsReceipts),
                JsonSerializer.Serialize(replacementState.CharacterCareerContactsReceipts), StringComparison.Ordinal))
            return false;

        // Maintenance receipts are issued only under the dedicated workspace lease.
        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerLifestyleMaintenanceReceipts),
                JsonSerializer.Serialize(replacementState.CharacterCareerLifestyleMaintenanceReceipts), StringComparison.Ordinal))
            return false;

        // Lifestyle payments must be appended only by the dedicated leased transaction.
        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerLifestylePaymentReceipts),
                JsonSerializer.Serialize(replacementState.CharacterCareerLifestylePaymentReceipts), StringComparison.Ordinal))
            return false;

        // Only CommitCareerReputation may append this ledger after reading its
        // real source context inside the workspace lease. A rehashed receipt
        // supplied to the generic auxiliary writer is never authorization.
        if (!string.Equals(
                JsonSerializer.Serialize(currentState.CharacterCareerReputationReceipts),
                JsonSerializer.Serialize(replacementState.CharacterCareerReputationReceipts),
                StringComparison.Ordinal))
            return false;

        // Power receipts may only be appended by the power-specific transaction.
        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerPowerTransactions),
                JsonSerializer.Serialize(replacementState.CharacterCareerPowerTransactions), StringComparison.Ordinal))
            return false;

        // Only the source-admitted initiation transaction can change this ledger.
        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerInitiationTransactions),
                JsonSerializer.Serialize(replacementState.CharacterCareerInitiationTransactions), StringComparison.Ordinal))
            return false;

        // Career quality history also has a dedicated source-admitted writer.
        // Check before every lane-specific early return below.
        if (!string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerQualityTransactions),
                JsonSerializer.Serialize(replacementState.CharacterCareerQualityTransactions), StringComparison.Ordinal)
            || !string.Equals(JsonSerializer.Serialize(currentState.CharacterCareerQualityCorrections),
                JsonSerializer.Serialize(replacementState.CharacterCareerQualityCorrections), StringComparison.Ordinal))
            return false;

        // Karma selections are admitted only by their typed transaction, with
        // source revalidation under this same workspace lease. Generic edits
        // cannot append, replace, remove or smuggle this history via another lane.
        if (!string.Equals(
                JsonSerializer.Serialize(currentState.CharacterCreationKarmaMetatypeDecisions),
                JsonSerializer.Serialize(replacementState.CharacterCreationKarmaMetatypeDecisions),
                StringComparison.Ordinal))
            return false;

        bool rewardLedgerChanged = !string.Equals(
            WorkspaceDocumentAuxiliaryStateDigest.Compute(new WorkspaceDocumentAuxiliaryState(
                CharacterAfterRunRewardReceipts: currentState.CharacterAfterRunRewardReceipts)),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(new WorkspaceDocumentAuxiliaryState(
                CharacterAfterRunRewardReceipts: replacementState.CharacterAfterRunRewardReceipts)),
            StringComparison.Ordinal);
        if (rewardLedgerChanged)
        {
            // This independent career lane may advance only its own append-only
            // receipt history. Check every sibling, including lanes with early
            // returns below, before validating the exact reward payload change.
            return string.Equals(
                       WorkspaceDocumentAuxiliaryStateDigest.Compute(currentState with
                       {
                           CharacterAfterRunRewardReceipts = null
                       }),
                       WorkspaceDocumentAuxiliaryStateDigest.Compute(replacementState with
                       {
                           CharacterAfterRunRewardReceipts = null
                       }),
                       StringComparison.Ordinal)
                   && CharacterAfterRunRewardReceiptLedgerIntegrity.IsValidAppendTransition(
                       workspaceId,
                       previousContentRevision,
                       previousSavedRevision,
                       nextContentRevision,
                       currentDocument,
                       replacementDocument);
        }

        bool finalizationLedgerChanged = !string.Equals(
            WorkspaceDocumentAuxiliaryStateDigest.Compute(new WorkspaceDocumentAuxiliaryState(
                CharacterCreationFinalizationReceipts:
                    currentState.CharacterCreationFinalizationReceipts)),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(new WorkspaceDocumentAuxiliaryState(
                CharacterCreationFinalizationReceipts:
                    replacementState.CharacterCreationFinalizationReceipts)),
            StringComparison.Ordinal);
        if (finalizationLedgerChanged)
        {
            return CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidTransition(
                workspaceId,
                previousContentRevision,
                previousSavedRevision,
                nextContentRevision,
                currentDocument,
                replacementDocument);
        }

        CharacterCreationFoundationDraftLedger? replacementFoundation =
            replacementState.CharacterCreationFoundationDraft;
        CharacterCreationFoundationDraftLedger? currentFoundation =
            currentState.CharacterCreationFoundationDraft;
        IReadOnlyList<LifeModuleDecisionAcceptance>? replacementLifeModuleAcceptances =
            replacementState.LifeModuleDecisionAcceptances;
        IReadOnlyList<LifeModuleDecisionAcceptance>? currentLifeModuleAcceptances =
            currentState.LifeModuleDecisionAcceptances;
        CharacterCreationPrerequisiteDraft? replacementPrerequisite =
            replacementState.CharacterCreationPrerequisiteDraft;
        CharacterCreationPrerequisiteDraft? currentPrerequisite =
            currentState.CharacterCreationPrerequisiteDraft;
        CharacterCreationAttributesDraft? replacementAttributes =
            replacementState.CharacterCreationAttributesDraft;
        CharacterCreationAttributesDraft? currentAttributes =
            currentState.CharacterCreationAttributesDraft;
        CharacterCreationSkillsDraft? replacementSkills =
            replacementState.CharacterCreationSkillsDraft;
        CharacterCreationSkillsDraft? currentSkills =
            currentState.CharacterCreationSkillsDraft;
        IReadOnlyList<CharacterCreationSkillsReceipt>? replacementSkillReceipts =
            replacementState.CharacterCreationSkillsReceipts;
        IReadOnlyList<CharacterCreationSkillsReceipt>? currentSkillReceipts =
            currentState.CharacterCreationSkillsReceipts;
        CharacterCreationMagicResonanceDraft? replacementMagicResonance =
            replacementState.CharacterCreationMagicResonanceDraft;
        CharacterCreationMagicResonanceDraft? currentMagicResonance =
            currentState.CharacterCreationMagicResonanceDraft;
        IReadOnlyList<CharacterCreationMagicResonanceReceipt>? replacementMagicResonanceReceipts =
            replacementState.CharacterCreationMagicResonanceReceipts;
        IReadOnlyList<CharacterCreationMagicResonanceReceipt>? currentMagicResonanceReceipts =
            currentState.CharacterCreationMagicResonanceReceipts;
        IReadOnlyList<CharacterCreationContactReceiptLedgerEntry>? replacementContactReceipts =
            replacementState.CharacterCreationContactReceipts;
        IReadOnlyList<CharacterCreationContactReceiptLedgerEntry>? currentContactReceipts =
            currentState.CharacterCreationContactReceipts;
        IReadOnlyList<CharacterCreationLifestyleReceiptLedgerEntry>? replacementLifestyleReceipts =
            replacementState.CharacterCreationLifestyleReceipts;
        IReadOnlyList<CharacterCreationLifestyleReceiptLedgerEntry>? currentLifestyleReceipts =
            currentState.CharacterCreationLifestyleReceipts;
        CharacterCreationResourcesDraft? replacementResourcesDraft =
            replacementState.CharacterCreationResourcesDraft;
        CharacterCreationResourcesDraft? currentResourcesDraft =
            currentState.CharacterCreationResourcesDraft;
        IReadOnlyList<CharacterCreationResourcesReceiptLedgerEntry>? replacementResourcesReceipts =
            replacementState.CharacterCreationResourcesReceipts;
        IReadOnlyList<CharacterCreationResourcesReceiptLedgerEntry>? currentResourcesReceipts =
            currentState.CharacterCreationResourcesReceipts;
        CharacterCreationGearDraft? replacementGearDraft =
            replacementState.CharacterCreationGearDraft;
        CharacterCreationGearDraft? currentGearDraft =
            currentState.CharacterCreationGearDraft;
        IReadOnlyList<CharacterCreationGearReceiptLedgerEntry>? replacementGearReceipts =
            replacementState.CharacterCreationGearReceipts;
        IReadOnlyList<CharacterCreationGearReceiptLedgerEntry>? currentGearReceipts =
            currentState.CharacterCreationGearReceipts;
        CharacterCreationQualitiesDraft? replacementQualities =
            replacementState.CharacterCreationQualitiesDraft;
        CharacterCreationQualitiesDraft? currentQualities =
            currentState.CharacterCreationQualitiesDraft;
        IReadOnlyList<CharacterCreationQualitiesDraftReceipt>? replacementQualityReceipts =
            replacementState.CharacterCreationQualitiesReceipts;
        IReadOnlyList<CharacterCreationQualitiesDraftReceipt>? currentQualityReceipts =
            currentState.CharacterCreationQualitiesReceipts;
        IReadOnlyList<CharacterAfterRunSettlementReceiptLedgerEntry>? replacementAfterRunReceipts =
            replacementState.CharacterAfterRunSettlementReceipts;
        IReadOnlyList<CharacterAfterRunSettlementReceiptLedgerEntry>? currentAfterRunReceipts =
            currentState.CharacterAfterRunSettlementReceipts;
        CharacterCreationBootstrapBinding? replacementBootstrap =
            replacementState.CharacterCreationBootstrapBinding;
        CharacterCreationBootstrapBinding? currentBootstrap =
            currentState.CharacterCreationBootstrapBinding;

        bool foundationUnchanged = HasSameFoundationLane(
            currentFoundation,
            currentLifeModuleAcceptances,
            replacementFoundation,
            replacementLifeModuleAcceptances);
        bool prerequisiteUnchanged = HasSamePrerequisiteDraft(
            currentPrerequisite,
            replacementPrerequisite);
        bool attributesUnchanged = HasSameAttributesDraft(
            currentAttributes,
            replacementAttributes);
        bool skillsUnchanged = HasSameSkillsLane(
            currentSkills,
            currentSkillReceipts,
            replacementSkills,
            replacementSkillReceipts);
        bool magicResonanceUnchanged = HasSameMagicResonanceLane(
            currentMagicResonance,
            currentMagicResonanceReceipts,
            replacementMagicResonance,
            replacementMagicResonanceReceipts);
        bool contactReceiptsUnchanged = HasSameContactReceiptLedger(
            currentContactReceipts,
            replacementContactReceipts)
            && string.Equals(JsonSerializer.Serialize(currentState.CharacterCreationContactsDraft),
                JsonSerializer.Serialize(replacementState.CharacterCreationContactsDraft), StringComparison.Ordinal);
        bool lifestyleReceiptsUnchanged = HasSameLifestyleReceiptLedger(
            currentLifestyleReceipts,
            replacementLifestyleReceipts)
            && string.Equals(JsonSerializer.Serialize(currentState.CharacterCreationLifestylesDraft),
                JsonSerializer.Serialize(replacementState.CharacterCreationLifestylesDraft), StringComparison.Ordinal);
        bool resourcesUnchanged = HasSameResourcesLane(
            currentResourcesDraft,
            currentResourcesReceipts,
            replacementResourcesDraft,
            replacementResourcesReceipts);
        bool gearUnchanged = HasSameGearLane(
            currentGearDraft,
            currentGearReceipts,
            replacementGearDraft,
            replacementGearReceipts);
        bool qualitiesUnchanged = HasSameQualitiesLane(
            currentQualities,
            currentQualityReceipts,
            replacementQualities,
            replacementQualityReceipts);
        bool afterRunReceiptsUnchanged = HasSameAfterRunReceiptLedger(
            currentAfterRunReceipts,
            replacementAfterRunReceipts);
        bool bootstrapUnchanged = HasSameBootstrapBinding(
            currentBootstrap,
            replacementBootstrap);
        int changedLaneCount = (foundationUnchanged ? 0 : 1)
                               + (prerequisiteUnchanged ? 0 : 1)
                               + (attributesUnchanged ? 0 : 1)
                               + (skillsUnchanged ? 0 : 1)
                               + (magicResonanceUnchanged ? 0 : 1)
                               + (contactReceiptsUnchanged ? 0 : 1)
                               + (lifestyleReceiptsUnchanged ? 0 : 1)
                               + (resourcesUnchanged ? 0 : 1)
                               + (gearUnchanged ? 0 : 1)
                               + (qualitiesUnchanged ? 0 : 1)
                               + (afterRunReceiptsUnchanged ? 0 : 1)
                               + (bootstrapUnchanged ? 0 : 1);
        if (changedLaneCount != 1)
        {
            // The authority must advance exactly one typed lane. This prevents
            // a caller from smuggling a sibling draft change into the same CAS.
            return false;
        }

        if (!foundationUnchanged)
        {
            return IsValidFoundationTransition(
                currentFoundation,
                replacementFoundation,
                currentLifeModuleAcceptances,
                replacementLifeModuleAcceptances,
                workspaceId,
                previousContentRevision,
                nextContentRevision);
        }
        if (!prerequisiteUnchanged)
        {
            return IsValidPrerequisiteTransition(
                currentPrerequisite,
                replacementPrerequisite,
                previousContentRevision);
        }
        if (!attributesUnchanged)
        {
            return IsValidAttributesTransition(
                currentAttributes,
                replacementAttributes,
                previousContentRevision);
        }
        if (!skillsUnchanged)
        {
            return IsValidSkillsTransition(
                workspaceId,
                currentSkills,
                currentSkillReceipts,
                replacementSkills,
                replacementSkillReceipts,
                previousContentRevision,
                nextContentRevision);
        }
        if (!magicResonanceUnchanged)
        {
            return IsValidMagicResonanceTransition(
                workspaceId,
                currentMagicResonance,
                currentMagicResonanceReceipts,
                replacementMagicResonance,
                replacementMagicResonanceReceipts,
                previousContentRevision,
                nextContentRevision);
        }
        if (!bootstrapUnchanged)
        {
            return IsValidBootstrapTransition(
                currentBootstrap,
                replacementBootstrap,
                currentDocument,
                replacementDocument);
        }
        if (!qualitiesUnchanged)
        {
            return CharacterCreationQualitiesReceiptLedgerIntegrity.IsValidAppendTransition(
                workspaceId,
                previousContentRevision,
                previousSavedRevision,
                nextContentRevision,
                currentQualities,
                currentQualityReceipts,
                replacementQualities,
                replacementQualityReceipts,
                currentDocument,
                replacementDocument);
        }
        if (!afterRunReceiptsUnchanged)
        {
            return CharacterAfterRunSettlementReceiptLedgerIntegrity
                .IsValidAppendTransition(
                    workspaceId,
                    previousContentRevision,
                    nextContentRevision,
                    currentAfterRunReceipts,
                    replacementAfterRunReceipts,
                    currentDocument.Content,
                    replacementDocument.Content);
        }
        if (!lifestyleReceiptsUnchanged)
        {
            return CharacterCreationLifestyleReceiptLedgerIntegrity.IsValidAppendTransition(
                       workspaceId,
                       previousContentRevision,
                       previousSavedRevision,
                       nextContentRevision,
                       currentLifestyleReceipts,
                       replacementLifestyleReceipts)
                   && replacementLifestyleReceipts is { Count: > 0 }
                   && CharacterCreationLifestyleReceiptLedgerIntegrity.HasValidContentTransition(
                       replacementLifestyleReceipts[^1],
                       currentDocument,
                       replacementDocument);
        }
        if (!resourcesUnchanged)
        {
            return CharacterCreationResourcesReceiptLedgerIntegrity.IsValidAppendTransition(
                workspaceId,
                previousContentRevision,
                previousSavedRevision,
                nextContentRevision,
                currentResourcesDraft,
                currentResourcesReceipts,
                replacementResourcesDraft,
                replacementResourcesReceipts,
                currentDocument,
                replacementDocument);
        }
        if (!gearUnchanged)
        {
            return CharacterCreationGearReceiptLedgerIntegrity.IsValidAppendTransition(
                workspaceId,
                previousContentRevision,
                previousSavedRevision,
                nextContentRevision,
                currentGearDraft,
                currentGearReceipts,
                replacementGearDraft,
                replacementGearReceipts,
                currentDocument,
                replacementDocument);
        }
        return CharacterCreationContactReceiptLedgerIntegrity.IsValidAppendTransition(
                   workspaceId,
                   previousContentRevision,
                   previousSavedRevision,
                   nextContentRevision,
                   currentContactReceipts,
                   replacementContactReceipts)
               && replacementContactReceipts is { Count: > 0 }
               && CharacterCreationContactReceiptLedgerIntegrity.HasValidContentTransition(
                   replacementContactReceipts[^1],
                   currentDocument,
                   replacementDocument);
    }

    private static bool IsValidBootstrapTransition(
        CharacterCreationBootstrapBinding? current,
        CharacterCreationBootstrapBinding? replacement,
        WorkspaceDocument currentDocument,
        WorkspaceDocument replacementDocument)
    {
        _ = current;
        _ = replacement;
        _ = currentDocument;
        _ = replacementDocument;
        // Clearing the bootstrap binding must be part of the future resolver-bound
        // metatype/finalization authority. A generic auxiliary-state CAS cannot prove
        // the selected source row or all required creation effects, so it fails closed.
        return false;
    }

    private static bool IsValidFoundationTransition(
        CharacterCreationFoundationDraftLedger? current,
        CharacterCreationFoundationDraftLedger? replacement,
        IReadOnlyList<LifeModuleDecisionAcceptance>? currentAcceptances,
        IReadOnlyList<LifeModuleDecisionAcceptance>? replacementAcceptances,
        CharacterWorkspaceId workspaceId,
        long previousContentRevision,
        long nextContentRevision)
    {
        if (replacement is null)
            return current is not null;
        bool draftValid = current is null
            ? replacement.DraftRevision == 1
              && replacement.BaseContentRevision == previousContentRevision
            : current.DraftRevision < long.MaxValue
              && replacement.DraftRevision == current.DraftRevision + 1
              && replacement.BaseContentRevision == previousContentRevision;
        if (!draftValid)
            return false;
        if (HasSameLifeModuleAcceptanceLedger(currentAcceptances, replacementAcceptances))
            return true;
        int previousCount = currentAcceptances?.Count ?? 0;
        if (replacementAcceptances is null || replacementAcceptances.Count != previousCount + 1
            || (previousCount > 0 && !HasSameLifeModuleAcceptanceLedger(currentAcceptances,
                replacementAcceptances.Take(previousCount).ToArray()))
            || nextContentRevision != previousContentRevision + 1)
            return false;
        return LifeModuleDecisionAcceptanceIntegrity.TryValidateLedger(
            workspaceId,
            nextContentRevision,
            replacementAcceptances)
               && replacementAcceptances[^1].Receipt.PreviousWorkspaceRevision
               == previousContentRevision;
    }

    private static bool IsValidPrerequisiteTransition(
        CharacterCreationPrerequisiteDraft? current,
        CharacterCreationPrerequisiteDraft? replacement,
        long previousContentRevision)
    {
        if (replacement is null)
            return current is not null;
        return current is null
            ? replacement.DraftRevision == 1
              && replacement.BaseContentRevision == previousContentRevision
            : current.DraftRevision < long.MaxValue
              && replacement.DraftRevision == current.DraftRevision + 1
              && replacement.BaseContentRevision == previousContentRevision;
    }

    private static bool IsValidAttributesTransition(
        CharacterCreationAttributesDraft? current,
        CharacterCreationAttributesDraft? replacement,
        long previousContentRevision)
    {
        if (replacement is null)
            return current is not null;
        return current is null
            ? replacement.DraftRevision == 1
              && replacement.BaseContentRevision == previousContentRevision
            : current.DraftRevision < long.MaxValue
              && replacement.DraftRevision == current.DraftRevision + 1
              && replacement.BaseContentRevision == previousContentRevision;
    }

    private static bool IsValidSkillsTransition(
        CharacterWorkspaceId workspaceId,
        CharacterCreationSkillsDraft? current,
        IReadOnlyList<CharacterCreationSkillsReceipt>? currentReceipts,
        CharacterCreationSkillsDraft? replacement,
        IReadOnlyList<CharacterCreationSkillsReceipt>? replacementReceipts,
        long previousContentRevision,
        long nextContentRevision)
    {
        if (replacement is null
            || replacementReceipts is null
            || nextContentRevision != previousContentRevision + 1
            || replacement.BaseContentRevision != previousContentRevision
            || replacement.DraftRevision != (current?.DraftRevision + 1 ?? 1)
            || replacementReceipts.Count != (currentReceipts?.Count ?? 0) + 1)
            return false;
        if (currentReceipts is not null
            && !currentReceipts.Zip(replacementReceipts.Take(currentReceipts.Count))
                .All(pair => CharacterCreationSkillsDigest.EqualsFixedTime(
                    pair.First.ReceiptDigest,
                    pair.Second.ReceiptDigest)))
            return false;
        CharacterCreationSkillsReceipt receipt = replacementReceipts[^1];
        return receipt.WorkspaceId == workspaceId
               && receipt.PreviousContentRevision == previousContentRevision
               && receipt.ContentRevision == nextContentRevision
               && receipt.DraftRevision == replacement.DraftRevision
               && CharacterCreationSkillsDigest.EqualsFixedTime(receipt.DraftDigest, replacement.DraftDigest)
               && CharacterCreationSkillsDigest.EqualsFixedTime(
                   receipt.IdempotencyKeyDigest,
                   replacement.LastIdempotencyKeyDigest)
               && CharacterCreationSkillsDigest.EqualsFixedTime(
                   receipt.PreviewDigest,
                   replacement.LastPreviewDigest)
               && CharacterCreationSkillsDigest.EqualsFixedTime(
                   receipt.CommandDigest,
                   replacement.LastCommandDigest)
               && CharacterCreationSkillsDigest.EqualsFixedTime(
                   receipt.PreviousReceiptDigest,
                   currentReceipts is { Count: > 0 }
                       ? currentReceipts[^1].ReceiptDigest
                       : CharacterCreationSkillsDigest.ReceiptLedgerRootDigest)
               && receipt.ActivePointsRemaining == replacement.ActivePointTotal - replacement.ActivePointUsed
               && receipt.SkillGroupPointsRemaining == replacement.SkillGroupPointTotal - replacement.SkillGroupPointUsed
               && receipt.KnowledgePointsRemaining == replacement.KnowledgePointTotal - replacement.KnowledgePointUsed
               && receipt.KnowledgePointOverflowToActive == replacement.KnowledgePointOverflowToActive
               && (currentReceipts is null
                   || currentReceipts.All(existing => !CharacterCreationSkillsDigest.EqualsFixedTime(
                       existing.IdempotencyKeyDigest,
                       receipt.IdempotencyKeyDigest)));
    }

    private static bool IsValidMagicResonanceTransition(
        CharacterWorkspaceId workspaceId,
        CharacterCreationMagicResonanceDraft? current,
        IReadOnlyList<CharacterCreationMagicResonanceReceipt>? currentReceipts,
        CharacterCreationMagicResonanceDraft? replacement,
        IReadOnlyList<CharacterCreationMagicResonanceReceipt>? replacementReceipts,
        long previousContentRevision,
        long nextContentRevision)
    {
        if (replacement is null
            || replacementReceipts is null
            || nextContentRevision != previousContentRevision + 1
            || replacement.BaseContentRevision != previousContentRevision
            || replacement.DraftRevision != (current?.DraftRevision + 1 ?? 1)
            || replacementReceipts.Count != (currentReceipts?.Count ?? 0) + 1)
            return false;
        if (currentReceipts is not null
            && !currentReceipts.Zip(replacementReceipts.Take(currentReceipts.Count))
                .All(pair => CharacterCreationMagicResonanceDigest.EqualsFixedTime(
                    pair.First.ReceiptDigest,
                    pair.Second.ReceiptDigest)))
            return false;
        CharacterCreationMagicResonanceReceipt receipt = replacementReceipts[^1];
        return receipt.WorkspaceId == workspaceId
               && receipt.PreviousContentRevision == previousContentRevision
               && receipt.ContentRevision == nextContentRevision
               && receipt.DraftRevision == replacement.DraftRevision
               && CharacterCreationMagicResonanceDigest.EqualsFixedTime(
                   receipt.DraftDigest, replacement.DraftDigest)
               && CharacterCreationMagicResonanceDigest.EqualsFixedTime(
                   receipt.IdempotencyKeyDigest, replacement.LastIdempotencyKeyDigest)
               && CharacterCreationMagicResonanceDigest.EqualsFixedTime(
                   receipt.PreviewDigest, replacement.LastPreviewDigest)
               && CharacterCreationMagicResonanceDigest.EqualsFixedTime(
                   receipt.CommandDigest, replacement.LastCommandDigest)
               && CharacterCreationMagicResonanceDigest.EqualsFixedTime(
                   receipt.PreviousReceiptDigest,
                   currentReceipts is { Count: > 0 }
                       ? currentReceipts[^1].ReceiptDigest
                       : CharacterCreationMagicResonanceDigest.ReceiptLedgerRootDigest)
               && CharacterCreationMagicResonanceDigest.EqualsFixedTime(
                   receipt.AuthorityDigest, replacement.AuthorityDigest)
               && CharacterCreationMagicResonanceDigest.EqualsFixedTime(
                   receipt.SourceInputsDigest, replacement.SourceInputsDigest)
               && CharacterCreationMagicResonanceDigest.EqualsFixedTime(
                   receipt.CustomDataInputsDigest, replacement.CustomDataInputsDigest)
               && CharacterCreationMagicResonanceDigest.EqualsFixedTime(
                   receipt.GmPolicyDigest, replacement.GmPolicyDigest)
               && CharacterCreationMagicResonanceDigest.EqualsFixedTime(
                   receipt.RuntimeDigest, replacement.RuntimeDigest)
               && receipt.TalentKind == replacement.TalentKind
               && receipt.AdeptPowerPointsRemaining == replacement.AdeptPowerPointBudget.Remaining
               && receipt.SpellsRemaining == replacement.SpellBudget.Remaining
               && receipt.ComplexFormsRemaining == replacement.ComplexFormBudget.Remaining
               && !receipt.CharacterDocumentChanged
               && (currentReceipts is null
                   || currentReceipts.All(existing =>
                       !CharacterCreationMagicResonanceDigest.EqualsFixedTime(
                           existing.IdempotencyKeyDigest,
                           receipt.IdempotencyKeyDigest)));
    }

    private static bool HasSameFoundationLane(
        CharacterCreationFoundationDraftLedger? left,
        IReadOnlyList<LifeModuleDecisionAcceptance>? leftAcceptances,
        CharacterCreationFoundationDraftLedger? right,
        IReadOnlyList<LifeModuleDecisionAcceptance>? rightAcceptances) =>
        string.Equals(
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationFoundationDraft: left,
                    LifeModuleDecisionAcceptances: leftAcceptances)),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationFoundationDraft: right,
                    LifeModuleDecisionAcceptances: rightAcceptances)),
            StringComparison.Ordinal);

    private static bool HasSameLifeModuleAcceptanceLedger(
        IReadOnlyList<LifeModuleDecisionAcceptance>? left,
        IReadOnlyList<LifeModuleDecisionAcceptance>? right) =>
        string.Equals(
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(LifeModuleDecisionAcceptances: left)),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(LifeModuleDecisionAcceptances: right)),
            StringComparison.Ordinal);

    private static bool HasSamePrerequisiteDraft(
        CharacterCreationPrerequisiteDraft? left,
        CharacterCreationPrerequisiteDraft? right) =>
        string.Equals(
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationFoundationDraft: null,
                    CharacterCreationPrerequisiteDraft: left)),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationFoundationDraft: null,
                    CharacterCreationPrerequisiteDraft: right)),
            StringComparison.Ordinal);

    private static bool HasSameAttributesDraft(
        CharacterCreationAttributesDraft? left,
        CharacterCreationAttributesDraft? right) =>
        string.Equals(
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationFoundationDraft: null,
                    CharacterCreationPrerequisiteDraft: null,
                    CharacterCreationAttributesDraft: left)),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationFoundationDraft: null,
                    CharacterCreationPrerequisiteDraft: null,
                    CharacterCreationAttributesDraft: right)),
            StringComparison.Ordinal);

    private static bool HasSameSkillsLane(
        CharacterCreationSkillsDraft? leftDraft,
        IReadOnlyList<CharacterCreationSkillsReceipt>? leftReceipts,
        CharacterCreationSkillsDraft? rightDraft,
        IReadOnlyList<CharacterCreationSkillsReceipt>? rightReceipts) =>
        string.Equals(
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationSkillsDraft: leftDraft,
                    CharacterCreationSkillsReceipts: leftReceipts)),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationSkillsDraft: rightDraft,
                    CharacterCreationSkillsReceipts: rightReceipts)),
            StringComparison.Ordinal);

    private static bool HasSameMagicResonanceLane(
        CharacterCreationMagicResonanceDraft? leftDraft,
        IReadOnlyList<CharacterCreationMagicResonanceReceipt>? leftReceipts,
        CharacterCreationMagicResonanceDraft? rightDraft,
        IReadOnlyList<CharacterCreationMagicResonanceReceipt>? rightReceipts) =>
        string.Equals(
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationMagicResonanceDraft: leftDraft,
                    CharacterCreationMagicResonanceReceipts: leftReceipts)),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationMagicResonanceDraft: rightDraft,
                    CharacterCreationMagicResonanceReceipts: rightReceipts)),
            StringComparison.Ordinal);

    private static bool HasSameContactReceiptLedger(
        IReadOnlyList<CharacterCreationContactReceiptLedgerEntry>? left,
        IReadOnlyList<CharacterCreationContactReceiptLedgerEntry>? right) =>
        string.Equals(
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationContactReceipts: left)),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationContactReceipts: right)),
            StringComparison.Ordinal);

    private static bool HasSameLifestyleReceiptLedger(
        IReadOnlyList<CharacterCreationLifestyleReceiptLedgerEntry>? left,
        IReadOnlyList<CharacterCreationLifestyleReceiptLedgerEntry>? right) =>
        string.Equals(
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationLifestyleReceipts: left)),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationLifestyleReceipts: right)),
            StringComparison.Ordinal);

    private static bool HasSameResourcesLane(
        CharacterCreationResourcesDraft? leftDraft,
        IReadOnlyList<CharacterCreationResourcesReceiptLedgerEntry>? leftReceipts,
        CharacterCreationResourcesDraft? rightDraft,
        IReadOnlyList<CharacterCreationResourcesReceiptLedgerEntry>? rightReceipts) =>
        string.Equals(
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationResourcesDraft: leftDraft,
                    CharacterCreationResourcesReceipts: leftReceipts)),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationResourcesDraft: rightDraft,
                    CharacterCreationResourcesReceipts: rightReceipts)),
            StringComparison.Ordinal);

    private static bool HasSameGearLane(
        CharacterCreationGearDraft? leftDraft,
        IReadOnlyList<CharacterCreationGearReceiptLedgerEntry>? leftReceipts,
        CharacterCreationGearDraft? rightDraft,
        IReadOnlyList<CharacterCreationGearReceiptLedgerEntry>? rightReceipts) =>
        string.Equals(
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationGearDraft: leftDraft,
                    CharacterCreationGearReceipts: leftReceipts)),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationGearDraft: rightDraft,
                    CharacterCreationGearReceipts: rightReceipts)),
            StringComparison.Ordinal);

    private static bool HasSameQualitiesLane(
        CharacterCreationQualitiesDraft? leftDraft,
        IReadOnlyList<CharacterCreationQualitiesDraftReceipt>? leftReceipts,
        CharacterCreationQualitiesDraft? rightDraft,
        IReadOnlyList<CharacterCreationQualitiesDraftReceipt>? rightReceipts) =>
        string.Equals(
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationQualitiesDraft: leftDraft,
                    CharacterCreationQualitiesReceipts: leftReceipts)),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationQualitiesDraft: rightDraft,
                    CharacterCreationQualitiesReceipts: rightReceipts)),
            StringComparison.Ordinal);

    private static bool HasSameAfterRunReceiptLedger(
        IReadOnlyList<CharacterAfterRunSettlementReceiptLedgerEntry>? left,
        IReadOnlyList<CharacterAfterRunSettlementReceiptLedgerEntry>? right) =>
        string.Equals(
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterAfterRunSettlementReceipts: left)),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterAfterRunSettlementReceipts: right)),
            StringComparison.Ordinal);

    private static bool HasSameBootstrapBinding(
        CharacterCreationBootstrapBinding? left,
        CharacterCreationBootstrapBinding? right) =>
        string.Equals(
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationBootstrapBinding: left)),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                new WorkspaceDocumentAuxiliaryState(
                    CharacterCreationBootstrapBinding: right)),
            StringComparison.Ordinal);

    private static DelegatedGmCharacterEditStoreResult ResolveDelegatedEditReplay(
        IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> ledger,
        OwnerScope owner,
        CharacterWorkspaceId id,
        string idempotencyKeySha256,
        string commandSha256,
        long currentRevision,
        WorkspaceLocalHistory? localHistory)
    {
        DelegatedGmCharacterEditLedgerEntry? existing = ledger.FirstOrDefault(entry =>
            string.Equals(
                entry.IdempotencyKeySha256,
                idempotencyKeySha256,
                StringComparison.Ordinal));
        if (existing is null)
        {
            return new DelegatedGmCharacterEditStoreResult(
                DelegatedGmCharacterEditStoreOutcome.NotFound,
                CurrentRevision: currentRevision);
        }

        if (!DelegatedGmCharacterEditLedgerValidator.IsValidPersistedEntry(
                owner,
                id,
                currentRevision,
                existing))
        {
            return new DelegatedGmCharacterEditStoreResult(
                DelegatedGmCharacterEditStoreOutcome.Corrupt,
                CurrentRevision: currentRevision,
                Error: "Delegated GM character-edit audit ledger is corrupt.");
        }

        // A historical match is not NotFound (the key stays reserved), but is
        // also not proof that this store executed the command. Check inside
        // BOTH lookup and the atomic apply lease; service ordering cannot fence
        // a competing restore on its own.
        if (localHistory is null || !localHistory.IsValid(currentRevision)
            || localHistory.IsImportedRevision(existing.Receipt.NewRevision))
            return new(DelegatedGmCharacterEditStoreOutcome.IdempotencyConflict,
                CurrentRevision: currentRevision,
                Error: "The idempotency key belongs to unverified imported history.");

        return string.Equals(existing.CommandSha256, commandSha256, StringComparison.Ordinal)
            ? new DelegatedGmCharacterEditStoreResult(
                DelegatedGmCharacterEditStoreOutcome.Replayed,
                existing.Receipt,
                currentRevision)
            : new DelegatedGmCharacterEditStoreResult(
                DelegatedGmCharacterEditStoreOutcome.IdempotencyConflict,
                CurrentRevision: currentRevision,
                Error: "Idempotency key was already used for a different command.");
    }

    private static bool IsValidDelegatedEditLedgerEntry(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long expectedContentRevision,
        DelegatedGmCharacterEditLedgerEntry entry)
    {
        return DelegatedGmCharacterEditLedgerValidator.IsValidForCommit(
            owner,
            id,
            expectedContentRevision,
            entry);
    }

    private static bool IsSha256(string? value)
    {
        return DelegatedGmCharacterEditLedgerValidator.IsSha256(value);
    }

    private static DelegatedGmCharacterEditStoreResult DelegatedEditFromRead(
        WorkspaceStoreReadResult read)
    {
        return read.Outcome switch
        {
            WorkspaceOperationOutcome.Missing => DelegatedEditWorkspaceMissing(),
            WorkspaceOperationOutcome.Corrupt => new DelegatedGmCharacterEditStoreResult(
                DelegatedGmCharacterEditStoreOutcome.Corrupt,
                Error: read.Error),
            _ => DelegatedEditUnavailable(read.Error ?? "Workspace storage is unavailable.")
        };
    }

    private static DelegatedGmCharacterEditStoreResult DelegatedEditWorkspaceMissing()
    {
        return new DelegatedGmCharacterEditStoreResult(
            DelegatedGmCharacterEditStoreOutcome.WorkspaceMissing,
            Error: "Workspace not found.");
    }

    private static DelegatedGmCharacterEditStoreResult DelegatedEditUnavailable(string error)
    {
        return new DelegatedGmCharacterEditStoreResult(
            DelegatedGmCharacterEditStoreOutcome.Unavailable,
            Error: error);
    }

    private static WorkspaceStoreMutationResult MutationFromRead(WorkspaceStoreReadResult read)
    {
        return new WorkspaceStoreMutationResult(read.Outcome, Error: read.Error);
    }

    private static WorkspaceStoreReadResult MissingRead()
    {
        return new WorkspaceStoreReadResult(
            WorkspaceOperationOutcome.Missing,
            Error: "Workspace not found.");
    }

    private static WorkspaceStoreReadResult CorruptRead()
    {
        return new WorkspaceStoreReadResult(
            WorkspaceOperationOutcome.Corrupt,
            Error: "Workspace data is corrupt.");
    }

    private static WorkspaceStoreReadResult UnavailableRead()
    {
        return new WorkspaceStoreReadResult(
            WorkspaceOperationOutcome.Unavailable,
            Error: "Workspace storage is unavailable.");
    }

    private static WorkspaceStoreMutationResult UnavailableMutation(string error)
    {
        return new WorkspaceStoreMutationResult(
            WorkspaceOperationOutcome.Unavailable,
            Error: error);
    }

    private static WorkspaceStoreReadResult InvalidOwnerRead()
    {
        return new WorkspaceStoreReadResult(
            WorkspaceOperationOutcome.Unavailable,
            Error: "Owner scope is invalid.");
    }

    private static WorkspaceStoreMutationResult InvalidOwnerMutation()
    {
        return UnavailableMutation("Owner scope is invalid.");
    }

    private static bool IsInvalidScopedOwner(OwnerScope owner)
    {
        return string.IsNullOrWhiteSpace(owner.NormalizedValue) || owner.UsesLocalSingleUserValue;
    }

    private string? TryGetPath(OwnerScope owner, CharacterWorkspaceId id)
    {
        if (string.IsNullOrWhiteSpace(id.Value))
            return null;

        foreach (char character in id.Value)
        {
            if (!(char.IsLetterOrDigit(character) || character is '-' or '_'))
                return null;
        }

        string workspaceDirectory = Path.GetFullPath(GetWorkspaceDirectory(owner));
        string candidate = Path.GetFullPath(Path.Combine(workspaceDirectory, $"{id.Value}.json"));
        return IsPathContained(workspaceDirectory, candidate) ? candidate : null;
    }

    private string GetWorkspaceDirectory(OwnerScope owner)
    {
        string ownerDirectory = OwnerScopedStatePath.ResolveWorkspaceOwnerDirectory(_stateDirectory, owner);
        return Path.Combine(ownerDirectory, "workspaces");
    }

    private void EnsureWorkspaceDirectory(OwnerScope owner)
    {
        ValidateStaticAncestorChain(_stateDirectory);
        EnsureSecureDirectory(_stateDirectory, "workspace state root");
        VerifyPrivateStateRoot(_stateDirectory);
        string ownerDirectory = EnsureOwnerDirectory(owner);

        EnsureSecureDirectory(Path.Combine(ownerDirectory, "workspaces"), "workspace directory");
    }

    private bool TrySecureExistingWorkspaceDirectory(OwnerScope owner, bool allowLegacyMigration = true,
        bool recoverStaleTempFiles = true)
    {
        ThrowIfLinkOrReparsePoint(_stateDirectory, "workspace state root");
        if (!Directory.Exists(_stateDirectory))
            return false;
        SetSecureDirectoryMode(_stateDirectory);

        string? ownerDirectory = TrySecureExistingOwnerDirectory(owner, allowLegacyMigration, recoverStaleTempFiles);
        if (ownerDirectory is null)
            return false;

        return TrySecureExistingDirectory(
            Path.Combine(ownerDirectory, "workspaces"),
            "workspace directory");
    }

    private string EnsureOwnerDirectory(OwnerScope owner)
    {
        string ownerDirectory = OwnerScopedStatePath.ResolveWorkspaceOwnerDirectory(_stateDirectory, owner);
        if (PathComparer.Equals(ownerDirectory, _stateDirectory))
        {
            return ownerDirectory;
        }

        string ownersDirectory = Path.GetFullPath(Path.Combine(_stateDirectory, "owners"));
        EnsurePathContained(_stateDirectory, ownersDirectory, "workspace owners directory");
        EnsureSecureDirectory(ownersDirectory, "workspace owners directory");
        using WorkspaceOperationLease migration = AcquireOwnerMigrationOperation(owner, ownerDirectory);
        MigrateLegacyWorkspaceDirectoryUnderLease(owner, ownerDirectory);
        EnsureSecureDirectory(ownerDirectory, "workspace owner directory");
        return ownerDirectory;
    }

    private string? TrySecureExistingOwnerDirectory(OwnerScope owner, bool allowLegacyMigration = true,
        bool recoverStaleTempFiles = true)
    {
        string ownerDirectory = OwnerScopedStatePath.ResolveWorkspaceOwnerDirectory(_stateDirectory, owner);
        if (PathComparer.Equals(ownerDirectory, _stateDirectory))
        {
            return ownerDirectory;
        }

        string ownersDirectory = Path.GetFullPath(Path.Combine(_stateDirectory, "owners"));
        EnsurePathContained(_stateDirectory, ownersDirectory, "workspace owners directory");
        if (!TrySecureExistingDirectory(ownersDirectory, "workspace owners directory"))
        {
            return null;
        }

        // A migration lease creates a permanent lock file. Reject malformed paths and
        // answer an empty lookup without allocating state for an unrelated owner.
        // Observe the legacy source before the destination so a concurrent move
        // cannot make both appear absent. Recheck under the lease before any use.
        bool legacyMissing = !OwnerScopedStatePath.TryResolveContainedLegacyOwnerDirectory(
                _stateDirectory, owner, out string legacyOwner)
            || PathComparer.Equals(legacyOwner, ownerDirectory)
            || IsConfirmedMissingInventoryDirectory(Path.Combine(legacyOwner, "workspaces"));
        if (IsConfirmedMissingInventoryDirectory(ownerDirectory) && legacyMissing)
            return null;

        using WorkspaceOperationLease migration = AcquireOwnerMigrationOperation(owner, ownerDirectory,
            recoverStaleTempFiles: allowLegacyMigration && recoverStaleTempFiles);
        if (allowLegacyMigration)
            MigrateLegacyWorkspaceDirectoryUnderLease(owner, ownerDirectory);
        else
            RefuseLegacyContinuationDirectory(owner, ownerDirectory);
        return TrySecureExistingDirectory(ownerDirectory, "workspace owner directory")
            ? ownerDirectory
            : null;
    }

    private WorkspaceOperationLease AcquireOwnerMigrationOperation(OwnerScope owner, string ownerDirectory, bool recoverStaleTempFiles = true)
    {
        string migrationKey = Path.GetFullPath(ownerDirectory + ".owner-migration");
        EnsurePathContained(
            Path.Combine(_stateDirectory, "owners"),
            migrationKey,
            "workspace owner migration key");
        return AcquireWorkspaceOperation(owner, migrationKey, recoverStaleTempFiles);
    }

    private void MigrateLegacyWorkspaceDirectoryUnderLease(OwnerScope owner, string ownerDirectory)
    {
        ThrowIfLinkOrReparsePoint(ownerDirectory, "workspace owner directory");
        bool ownerDirectoryExists = Directory.Exists(ownerDirectory);
        if (File.Exists(ownerDirectory) && !ownerDirectoryExists)
        {
            throw new IOException("The workspace owner path must be a directory.");
        }

        if (!OwnerScopedStatePath.TryResolveContainedLegacyOwnerDirectory(
                _stateDirectory,
                owner,
                out string legacyOwnerDirectory)
            || PathComparer.Equals(legacyOwnerDirectory, ownerDirectory))
        {
            return;
        }

        ThrowIfLinkOrReparsePoint(legacyOwnerDirectory, "legacy workspace owner directory");
        bool legacyDirectoryExists = Directory.Exists(legacyOwnerDirectory);
        if (File.Exists(legacyOwnerDirectory) && !legacyDirectoryExists)
        {
            throw new IOException("The legacy workspace owner path must be a directory.");
        }

        if (!legacyDirectoryExists)
        {
            return;
        }

        string legacyWorkspaceDirectory = Path.GetFullPath(
            Path.Combine(legacyOwnerDirectory, "workspaces"));
        EnsurePathContained(
            legacyOwnerDirectory,
            legacyWorkspaceDirectory,
            "legacy workspace directory");
        ThrowIfLinkOrReparsePoint(legacyWorkspaceDirectory, "legacy workspace directory");
        bool legacyWorkspaceDirectoryExists = Directory.Exists(legacyWorkspaceDirectory);
        if (File.Exists(legacyWorkspaceDirectory) && !legacyWorkspaceDirectoryExists)
        {
            throw new IOException("The legacy workspace path must be a directory.");
        }

        if (!legacyWorkspaceDirectoryExists)
        {
            return;
        }

        string workspaceDirectory = Path.GetFullPath(Path.Combine(ownerDirectory, "workspaces"));
        EnsurePathContained(ownerDirectory, workspaceDirectory, "workspace directory");
        ThrowIfLinkOrReparsePoint(workspaceDirectory, "workspace directory");
        bool workspaceDirectoryExists = Directory.Exists(workspaceDirectory);
        if (File.Exists(workspaceDirectory) && !workspaceDirectoryExists)
        {
            throw new IOException("The workspace path must be a directory.");
        }

        if (workspaceDirectoryExists)
        {
            throw new IOException(
                "Both canonical and legacy workspace directories exist; automatic migration is unsafe.");
        }

        if (!ownerDirectoryExists)
        {
            EnsureSecureDirectory(ownerDirectory, "workspace owner directory");
        }

        SetSecureDirectoryMode(legacyOwnerDirectory);
        SetSecureDirectoryMode(legacyWorkspaceDirectory);
        Directory.Move(legacyWorkspaceDirectory, workspaceDirectory);
        ThrowIfLinkOrReparsePoint(ownerDirectory, "workspace owner directory");
        SetSecureDirectoryMode(ownerDirectory);
        SetSecureDirectoryMode(workspaceDirectory);
    }

    private WorkspaceOperationLease AcquireWorkspaceOperation(OwnerScope owner, string path, bool recoverStaleTempFiles = true,
        CancellationToken cancellationToken = default, bool sharedRead = false, bool recoverWindowsPublication = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string normalizedPath = Path.GetFullPath(path);
        EnsurePathContained(_stateDirectory, normalizedPath, "workspace operation target");
        Stopwatch deadline = Stopwatch.StartNew();
        // File sharing also arbitrates independent opens in this process. Keep the
        // existing semaphore for writers; readers must not queue behind readers.
        InProcessGateLease? processGate = sharedRead ? null : AcquireInProcessGate(
            normalizedPath,
            deadline,
            _workspaceOperationTimeout, cancellationToken);
        try
        {
            string lockPath = Path.GetFullPath(normalizedPath + LockFileSuffix);
            EnsurePathContained(_stateDirectory, lockPath, "workspace lock file");
            FileStream fileLease = AcquireCrossProcessLease(
                lockPath,
                deadline,
                _workspaceOperationTimeout, cancellationToken, sharedRead);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (OperatingSystem.IsWindows() && _retainedRuleSourcesEnabled)
                {
                    if (sharedRead)
                        RefuseSharedWindowsRuleUpdateRecovery(normalizedPath);
                    else if (recoverWindowsPublication)
                        RecoverWindowsRuleUpdatePublicationUnderLease(owner, normalizedPath);
                }
                if (!sharedRead && recoverStaleTempFiles)
                    RemoveStaleTempFiles(normalizedPath);
                return new WorkspaceOperationLease(processGate, fileLease);
            }
            catch
            {
                fileLease.Dispose();
                throw;
            }
        }
        catch
        {
            processGate?.Dispose();
            throw;
        }
    }

    private static InProcessGateLease AcquireInProcessGate(
        string key,
        Stopwatch deadline,
        TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        WorkspaceGate gate;
        lock (GateRegistrySync)
        {
            if (!GateRegistry.TryGetValue(key, out gate!))
            {
                gate = new WorkspaceGate();
                GateRegistry.Add(key, gate);
            }

            gate.ReferenceCount++;
        }

        try
        {
            TimeSpan remaining = GetRemaining(deadline, timeout);
            if (remaining <= TimeSpan.Zero || !gate.Semaphore.Wait(remaining, cancellationToken))
            {
                throw new IOException("Timed out waiting for the workspace operation lease.");
            }

            return new InProcessGateLease(key, gate);
        }
        catch
        {
            ReleaseGateReference(key, gate, releaseSemaphore: false);
            throw;
        }
    }

    private static void ReleaseGateReference(string key, WorkspaceGate gate, bool releaseSemaphore)
    {
        if (releaseSemaphore)
        {
            gate.Semaphore.Release();
        }

        lock (GateRegistrySync)
        {
            gate.ReferenceCount--;
            if (gate.ReferenceCount == 0)
            {
                GateRegistry.Remove(key);
                gate.Semaphore.Dispose();
            }
        }
    }

    private static FileStream AcquireCrossProcessLease(
        string lockPath,
        Stopwatch deadline,
        TimeSpan timeout, CancellationToken cancellationToken = default, bool sharedRead = false)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfLinkOrReparsePoint(lockPath, "workspace lock file");
            try
            {
                FileStream stream = OpenSecureFile(
                    lockPath,
                    FileMode.OpenOrCreate,
                    sharedRead ? FileAccess.Read : FileAccess.ReadWrite,
                    sharedRead ? FileShare.Read : FileShare.None,
                    FileOptions.WriteThrough);
                try
                {
                    ThrowIfLinkOrReparsePoint(lockPath, "workspace lock file");
                    SetSecureFileMode(lockPath);
                    return stream;
                }
                catch
                {
                    stream.Dispose();
                    throw;
                }
            }
            catch (IOException exception)
            {
                TimeSpan remaining = GetRemaining(deadline, timeout);
                if (remaining <= TimeSpan.Zero)
                {
                    throw new IOException(
                        "Timed out waiting for the workspace cross-process lease.",
                        exception);
                }

                Thread.Sleep(remaining < CrossProcessLeaseRetryDelay
                    ? remaining
                    : CrossProcessLeaseRetryDelay);
            }
        }
    }

    private static TimeSpan GetRemaining(Stopwatch deadline, TimeSpan timeout)
    {
        TimeSpan remaining = timeout - deadline.Elapsed;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    static partial void GuardPendingRecoveryTempCleanup(string path)
    {
        RequirePendingRecoveryTempCleanup(path);
    }

    private static void RemoveStaleTempFiles(string path)
    {
        string directory = Path.GetDirectoryName(path)!;
        string pattern = Path.GetFileName(path) + TempFileMarker + "*";
        string[] temporaries = Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly)
            .OrderBy(candidate => candidate, PathComparer).ToArray();
        if (temporaries.Length == 0) return;
        // Classify the whole publication before deleting even the first file.
        // The caller already holds the workspace lease, including display reads
        // and auxiliary writers that bypass acquisition-time cleanup.
        GuardPendingRecoveryTempCleanup(path);
        foreach (string tempPath in temporaries)
        {
            ThrowIfLinkOrReparsePoint(tempPath, "workspace temporary file");
            File.Delete(tempPath);
        }
    }

    private static FileStream OpenNewSecureFile(
        string path,
        FileAccess access,
        FileShare share,
        FileOptions options)
    {
        return OpenSecureFile(path, FileMode.CreateNew, access, share, options);
    }

    private static FileStream OpenSecureFile(
        string path,
        FileMode mode,
        FileAccess access,
        FileShare share,
        FileOptions options)
    {
        FileStreamOptions streamOptions = new()
        {
            Mode = mode,
            Access = access,
            Share = share,
            Options = options,
            BufferSize = FileBufferSize
        };
        if (!OperatingSystem.IsWindows()
            && mode is FileMode.CreateNew or FileMode.Create or FileMode.OpenOrCreate or FileMode.Append)
        {
            streamOptions.UnixCreateMode = SecureFileMode;
        }

        return new FileStream(path, streamOptions);
    }

    private static void EnsureSecureDirectory(string path, string description)
    {
        ThrowIfLinkOrReparsePoint(path, description);
        if (File.Exists(path) && !Directory.Exists(path))
        {
            throw new IOException($"The {description} must be a directory.");
        }

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, SecureDirectoryMode);
        }

        ThrowIfLinkOrReparsePoint(path, description);
        SetSecureDirectoryMode(path);
    }

    private static bool TrySecureExistingDirectory(string path, string description)
    {
        ThrowIfLinkOrReparsePoint(path, description);
        if (!Directory.Exists(path))
            return false;

        SetSecureDirectoryMode(path);
        return true;
    }

    private static void EnsurePathContained(string root, string candidate, string description)
    {
        if (!IsPathContained(root, candidate))
        {
            throw new IOException($"The {description} escapes its storage root.");
        }
    }

    private static bool IsPathContained(string root, string candidate)
    {
        string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string normalizedCandidate = Path.GetFullPath(candidate);
        if (PathComparer.Equals(normalizedRoot, normalizedCandidate))
        {
            return true;
        }

        string prefix = normalizedRoot + Path.DirectorySeparatorChar;
        return normalizedCandidate.StartsWith(
            prefix,
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);
    }

    private static void ValidateStaticAncestorChain(string path)
    {
        string fullPath = Path.GetFullPath(path);

        if (OperatingSystem.IsAndroid())
        {
            // Android owns the app-data ancestors and may expose them through storage aliases that
            // System.IO reports as reparse points. The application cannot replace those ancestors;
            // its trust boundary starts at the private state root. Keep rejecting a linked state
            // root here, and keep the existing pre/post link checks for every owned descendant.
            ThrowIfLinkOrReparsePoint(fullPath, "workspace state root");
            return;
        }

        string pathRoot = Path.GetPathRoot(fullPath)
            ?? throw new IOException("The workspace state root has no filesystem root.");
        string current = pathRoot;
        ThrowIfLinkOrReparsePoint(current, "workspace filesystem root");

        string relative = Path.GetRelativePath(pathRoot, fullPath);
        foreach (string component in relative.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            ThrowIfLinkOrReparsePoint(current, "workspace state ancestor");
        }
    }

    private static void VerifyPrivateStateRoot(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            // The portable lane rejects reparse points but cannot prove an owner-only Windows ACL.
            // Deployments must provision and audit the configured root ACL outside this component.
            return;
        }

        UnixFileMode mode = File.GetUnixFileMode(path);
        UnixFileMode nonOwnerPermissions =
            UnixFileMode.GroupRead
            | UnixFileMode.GroupWrite
            | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead
            | UnixFileMode.OtherWrite
            | UnixFileMode.OtherExecute;
        if ((mode & nonOwnerPermissions) != 0)
        {
            throw new IOException("The workspace state root must be private to its owning user.");
        }
    }

    private static void RejectDetectedNfsStateRoot(string path)
    {
        // File.Replace/rename, advisory sharing, and durability semantics are not strong enough for
        // this protocol on NFS. DriveInfo is a best-effort portable detector; deployments must also
        // keep the configured root off NFS bind mounts that the runtime cannot identify.
        DriveInfo? containingDrive;
        try
        {
            containingDrive = DriveInfo.GetDrives()
                .Where(drive => drive.IsReady && IsPathContained(drive.RootDirectory.FullName, path))
                .OrderByDescending(drive => drive.RootDirectory.FullName.Length)
                .FirstOrDefault();
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        string format;
        try
        {
            format = containingDrive?.DriveFormat ?? string.Empty;
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        if (format.StartsWith("nfs", StringComparison.OrdinalIgnoreCase))
        {
            throw new PlatformNotSupportedException(
                "FileWorkspaceStore does not support NFS-backed state roots.");
        }
    }

    private static void ThrowIfLinkOrReparsePoint(string path, string description)
    {
        // These portable pre/post checks reject links at each trust boundary, but System.IO does
        // not bind the path lookup and later open/rename to the same directory handle. A same-UID
        // attacker could still race a path swap between checks. Unix mode 0700 limits cross-user
        // exposure; fully closing that residual race requires a native handle-relative no-follow
        // lane (openat/O_NOFOLLOW on Unix and equivalent reparse-safe handles on Windows).
        FileSystemInfo info = Directory.Exists(path)
            ? new DirectoryInfo(path)
            : new FileInfo(path);
        info.Refresh();

        string? linkTarget = null;
        try
        {
            linkTarget = info.LinkTarget;
        }
        catch (FileNotFoundException)
        {
            // A genuinely absent path is safe to create. Broken links report a LinkTarget.
        }

        if (linkTarget is not null
            || (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0))
        {
            throw new IOException($"The {description} cannot be a symbolic link or reparse point.");
        }
    }

    private static void DeleteRegularFileIfPresent(string path, string description)
    {
        ThrowIfLinkOrReparsePoint(path, description);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static void SetSecureDirectoryMode(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, SecureDirectoryMode);
        }
    }

    private static void SetSecureFileMode(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, SecureFileMode);
        }
    }

    private static bool TryParseFormat(
        string? format,
        out WorkspaceDocumentFormat parsed)
    {
        if (string.IsNullOrWhiteSpace(format))
        {
            parsed = WorkspaceDocumentFormat.NativeXml;
            return true;
        }

        return Enum.TryParse(format, ignoreCase: true, out parsed)
            && Enum.IsDefined(typeof(WorkspaceDocumentFormat), parsed);
    }

    private static string? ResolveContent(PersistedWorkspaceRecord record)
    {
        if (!string.IsNullOrWhiteSpace(record.Envelope?.Payload))
        {
            return record.Envelope.Payload;
        }

        if (!string.IsNullOrWhiteSpace(record.Content))
        {
            return record.Content;
        }

        return record.Xml;
    }

    private static string ResolveRulesetId(
        PersistedWorkspaceRecord record,
        string content)
    {
        return RulesetDefaults.NormalizeOptional(record.Envelope?.RulesetId)
            ?? RulesetDefaults.NormalizeOptional(record.RulesetId)
            ?? WorkspaceRulesetDetection.Detect(record.Envelope?.PayloadKind, content)
            ?? string.Empty;
    }

    private static WorkspaceDocumentState ResolveState(
        PersistedWorkspaceRecord record,
        string content,
        string fallbackRulesetId)
    {
        WorkspacePayloadEnvelope? envelope = record.Envelope;
        string normalizedRulesetId = RulesetDefaults.NormalizeOptional(envelope?.RulesetId)
            ?? RulesetDefaults.NormalizeOptional(fallbackRulesetId)
            ?? WorkspaceRulesetDetection.Detect(envelope?.PayloadKind, content)
            ?? string.Empty;
        int schemaVersion = envelope?.SchemaVersion is > 0
            ? envelope.SchemaVersion
            : CurrentWorkspaceSchemaVersion;
        string payloadKind = string.IsNullOrWhiteSpace(envelope?.PayloadKind)
            ? WorkspacePayloadKind
            : envelope.PayloadKind;
        return new WorkspaceDocumentState(
            rulesetId: normalizedRulesetId,
            schemaVersion: schemaVersion,
            payloadKind: payloadKind,
            payload: content)
        {
            AuxiliaryState = record.AuxiliaryState ?? WorkspaceDocumentAuxiliaryState.Empty
        };
    }

    private static WorkspacePayloadEnvelope NormalizeEnvelope(WorkspaceDocumentState state)
    {
        int schemaVersion = state.SchemaVersion > 0
            ? state.SchemaVersion
            : CurrentWorkspaceSchemaVersion;
        string payloadKind = string.IsNullOrWhiteSpace(state.PayloadKind)
            ? WorkspacePayloadKind
            : state.PayloadKind;
        return new WorkspacePayloadEnvelope(
            RulesetId: state.RulesetId,
            SchemaVersion: schemaVersion,
            PayloadKind: payloadKind,
            Payload: state.Payload);
    }

    // Android's first reflection-based read constructs metadata for the entire
    // auxiliary-state graph before it can show even one runner. Generate that
    // metadata at build time; retain the default wire contract and every normal
    // post-read integrity check. This is not a document or authority cache.
    // Display digests use the same generated default wire contract so their
    // first serialization does not rebuild the auxiliary graph by reflection.
    // Register the shared converter only on this default-policy context.
    // The separate strict continuation reader and ordinary writer keep their
    // own options; a property attribute here would also alter those paths.
    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata,
        Converters = new[] { typeof(WorkspaceDocumentAuxiliaryStateJsonConverter) })]
    [JsonSerializable(typeof(PersistedWorkspaceRecord))]
    [JsonSerializable(typeof(WorkspaceDocument))]
    private partial class WorkspaceRecordJsonContext : JsonSerializerContext;

    private sealed record PersistedWorkspaceRecord(string Format)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public WorkspaceAuthenticatedHistory? AuthenticatedHistory { get; init; }

        public int? RecordSchemaVersion { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public RetainedRuleSourceManifest? RetainedRuleSources { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public WorkspaceLocalHistory? LocalHistory { get; init; }

        // Required even when empty in schema 4; null distinguishes legacy data.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int[]? DelegatedGmHistorySegmentStarts { get; init; }

        public WorkspacePayloadEnvelope? Envelope { get; init; }

        public long? ContentRevision { get; init; }

        public long? SavedRevision { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public WorkspaceDocumentAuxiliaryState? AuxiliaryState { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DelegatedGmCharacterEditLedgerEntry[]? DelegatedGmCharacterEdits { get; init; }

        // Backward compatibility for older persisted payloads.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Content { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? RulesetId { get; init; }

        // Backward compatibility for legacy persisted payloads.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Xml { get; init; }
    }

    private enum WorkspaceWriteDisposition
    {
        CreateNew,
        ReplaceExisting
    }

    private sealed class WorkspaceGate
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public int ReferenceCount { get; set; }
    }

    private sealed class InProcessGateLease : IDisposable
    {
        private readonly string _key;
        private WorkspaceGate? _gate;

        public InProcessGateLease(string key, WorkspaceGate gate)
        {
            _key = key;
            _gate = gate;
        }

        public void Dispose()
        {
            WorkspaceGate? gate = Interlocked.Exchange(ref _gate, null);
            if (gate is not null)
            {
                ReleaseGateReference(_key, gate, releaseSemaphore: true);
            }
        }
    }

    private sealed class WorkspaceOperationLease : IDisposable
    {
        private InProcessGateLease? _processGate;
        private FileStream? _fileLease;

        public WorkspaceOperationLease(InProcessGateLease? processGate, FileStream fileLease)
        {
            _processGate = processGate;
            _fileLease = fileLease;
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _fileLease, null)?.Dispose();
            Interlocked.Exchange(ref _processGate, null)?.Dispose();
        }
    }
}

internal enum FileWorkspaceStoreFaultStage
{
    AfterTempFileFlushed,
    AfterTargetReplaced,
    AfterLocalAdoptionClaimed,
    AfterLocalAdoptionMoved,
    AfterCreationReservationPrepared,
    AfterCreationRecordCommitted,
    AfterCreationReservationCommitted,
    BeforeCompletionDraftRead,
    BeforeBoundDisplayProjection,
    AfterRuleUpdateAttemptFlushed,
    BeforeRuleUpdateNativeProbe,
    BeforeRuleUpdateDirectorySync,
    BeforeRuleUpdateRecordDirectorySync,
    BeforeRuleUpdateTimestampFlush,
    BeforeRuleUpdateFilePublished,
    BeforeWindowsRuleUpdateJournalPublished,
    AfterWindowsRuleUpdateJournalPublished,
    BeforeWindowsRuleUpdateCommitPublished,
    AfterWindowsRuleUpdateCommitPublished,
    BeforeWindowsRuleUpdateRecoveryReplace,
    AfterRuleUpdateClosurePublished,
    BeforeLocalRosterPublication
}

internal interface IFileWorkspaceStoreFaultInjector
{
    void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath);
    void BeforePrivateRecordRead() { }
}

internal sealed class FileWorkspaceStoreFaultInjector : IFileWorkspaceStoreFaultInjector
{
    public static IFileWorkspaceStoreFaultInjector None { get; } = new FileWorkspaceStoreFaultInjector();

    private FileWorkspaceStoreFaultInjector()
    {
    }

    public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
    {
    }
}
