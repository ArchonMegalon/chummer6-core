using Chummer.Contracts.Owners;
using Chummer.Application.Owners;
using Chummer.Contracts.Session;

namespace Chummer.Application.Session;

// One durable dispatch owns this scope. It is never a transferable admission:
// every Resolve guards the original source. A continuously locked immutable
// observation may reuse its projection after live source and runtime fences.
public interface ISessionPlayOperationAuthority1139 : IDisposable
{
    SessionPlayAuthority Resolve();
}

public interface ISessionPlayAuthorityResolver
{
    ISessionPlayOperationAuthority1139? BeginOperation1139(OwnerScope owner, string characterId) => null;
    ISessionPlayOperationAuthority1139? BeginOperationWithOwnerLease1139(IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, string characterId) => null;
    SessionConditionTransferBinding ResolveRecoveryCurrent(OwnerScope owner, string characterId)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("recovery-current-source-unavailable"));
    SessionConditionTransferBinding ResolveRecoveryCurrentWithOwnerLease(IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, string characterId)
        => ResolveRecoveryCurrent(expected.Owner, characterId);
    SessionFocusCurrent7490 ResolveFocusCurrent7490(OwnerScope owner, string characterId)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("focus-continuation-current-source-unavailable"));
    SessionFocusCurrent7490 ResolveFocusCurrentWithOwnerLease7490(IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, string characterId)
        => ResolveFocusCurrent7490(expected.Owner, characterId);
    SessionFocusSourceObservation7490 ObserveFocusSource7490(OwnerScope owner,
        Chummer.Application.Workspaces.WorkspaceStoredDocument saved,
        Chummer.Application.Characters.ICharacterSourceDataResolver sources, string? environment,
        Chummer.Application.Characters.CharacterCurrentRuleEnvironmentContext? context)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("focus-continuation-source-unavailable"));
    SessionCalendarContinuation ResolveCalendarContinuationWithOwnerLease(IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, string characterId, SessionPlayAuthority before)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("calendar-continuation-source-unavailable"));
    SessionCalendarContinuation ResolveCalendarContinuation(OwnerScope owner, string characterId, SessionPlayAuthority before)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("calendar-continuation-source-unavailable"));
    SessionPlayAuthority Resolve(OwnerScope owner, string characterId);
    // Compatibility implementations cooperate at the read boundaries. Sources
    // with cancellable admission override these overloads to stop inside it.
    SessionPlayAuthority Resolve(OwnerScope owner, string characterId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = Resolve(owner, characterId);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }
    // Called only inside an empty journal's exclusive transaction. Existing
    // origins and pending histories must never acquire a new initial authority.
    SessionPlayAuthority ResolveInitial(OwnerScope owner, string characterId) => Resolve(owner, characterId);
    SessionPlayAuthority ResolveInitialWithOwnerLease(IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, string characterId)
        => ResolveWithOwnerLease(owners, expected, lease, characterId);
    SessionPlayAuthority ResolveInitial(OwnerScope owner, string characterId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = ResolveInitial(owner, characterId);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }
    SessionPlayAuthority ResolveInitialWithOwnerLease(IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, string characterId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = ResolveInitialWithOwnerLease(owners, expected, lease, characterId);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }
    SessionConditionTransferBinding ResolveContinuation(OwnerScope owner, string characterId)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("session-continuation-custody-unavailable"));
    SessionConditionTransferBinding ResolveContinuation(OwnerScope owner, string characterId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = ResolveContinuation(owner, characterId);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }
    SessionConditionTransferBinding ResolveContinuationWithOwnerLease(IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, string characterId)
        => ResolveContinuation(expected.Owner, characterId);
    SessionConditionTransferBinding ResolveContinuationWithOwnerLease(IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, string characterId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = ResolveContinuationWithOwnerLease(owners, expected, lease, characterId);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }
    SessionPlayAuthority ResolveWithOwnerLease(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected, IOwnerContextLease lease, string characterId)
        => Resolve(expected.Owner, characterId);
    SessionPlayAuthority ResolveWithOwnerLease(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = ResolveWithOwnerLease(owners, expected, lease, characterId);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }
}

/// <summary>One exclusive, owner/character scoped transaction. The lock spans durable intent and result.</summary>
public interface ISessionPlayStore
{
    // Reading an absent scope returns empty history; only a durable write allocates character storage.
    // Keep the exclusive lock across that first write and any subsequent intent/result publication.
    T Execute<T>(OwnerScope owner, string characterId, Func<ISessionPlayTransaction, T> action);
    T Inspect<T>(OwnerScope owner, string characterId, Func<ISessionPlayReader?, T> action)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("read-only-inspection-unavailable"));
}
public interface ISessionPlayReader
{
    // Read-only evidence under the journal lease; unsupported stores fail closed.
    bool CanExcludePendingPublications => false;
    IReadOnlyList<SessionCalendarContinuation> ReadCalendarContinuations() => [];
    IReadOnlyList<SessionFocusContinuationStored7490> ReadFocusContinuations7490() => [];
    SessionPlayOrigin? ReadOrigin();
    IReadOnlyList<SessionPlayStoredOperation> ReadOperations();
    IReadOnlyList<SessionConditionTransferStored> ReadConditionTransfers() => [];
    IReadOnlyList<SessionNaturalRecoveryStored> ReadNaturalRecoveries() => [];
}
public interface ISessionPlayTransaction : ISessionPlayReader
{
    // Evidence only about this active writable lifetime, never an old PreparedOnly record.
    // Stores without write-attempt tracking must fail closed.
    bool CanProveNoWriteAttempted => false;
    // Under the writer lock, prove the exact pending intent is the only unfinished
    // publication in a known local journal. This is not permission to replay an
    // external/mechanical command or evidence that an arbitrary old intent had no effect.
    bool CanReconcilePreparedLocal(SessionPlayStoredOperation operation) => false;
    ISessionPlayReader AsReadOnly() => new SessionPlayReadOnlyReader(this);
    void AcknowledgeCalendarContinuation(SessionCalendarContinuation value)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("calendar-continuation-store-unavailable"));
    SessionFocusContinuationStored7490 PrepareFocusContinuation7490(SessionFocusContinuationIntent7490 intent)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("focus-continuation-store-unavailable"));
    void PrepareFocusRetirement7490(SessionFocusContinuationStored7490 original, SessionFocusContinuationIntent7490 intent)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("focus-continuation-store-unavailable"));
    void AcknowledgeFocusContinuation7490(SessionFocusContinuationStored7490 original,
        SessionFocusContinuationReceipt7490 receipt)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("focus-continuation-store-unavailable"));
    SessionConditionTransferStored PrepareConditionTransfer(SessionConditionTransferIntent intent)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("condition-transfer-store-unavailable"));
    void AcknowledgeConditionTransfer(SessionConditionTransferStored original, SessionConditionTransferReceipt receipt)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("condition-transfer-store-unavailable"));
    // Validate the exact prospective journal publication under this transaction,
    // without publishing bytes or marking a write attempt. Unsupported stores fail
    // closed before canonical dispatch; PrepareNaturalRecovery repeats all guards.
    void ValidateNaturalRecovery(SessionNaturalRecoveryIntent intent)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("natural-recovery-store-unavailable"));
    SessionNaturalRecoveryStored PrepareNaturalRecovery(SessionNaturalRecoveryIntent intent)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("natural-recovery-store-unavailable"));
    void AcknowledgeNaturalRecovery(SessionNaturalRecoveryStored original, SessionNaturalRecoveryReceipt receipt)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("natural-recovery-store-unavailable"));
    void ResolveNaturalRecoveryNoEffect(SessionNaturalRecoveryStored original, SessionNaturalRecoveryNoEffect result)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("natural-recovery-store-unavailable"));
    void CreateOrigin(SessionPlayOrigin origin);
    // Stores that cannot atomically prove the journal is unused preserve the original.
    bool TryReplaceUnusedOrigin(SessionPlayOrigin expected, SessionPlayOrigin replacement) => false;
    SessionPlayStoredOperation Prepare(SessionPlayOperation intent);
    void Complete(SessionPlayStoredOperation operation, SessionPlayOperationResult result);
}

// Deliberately does not implement ISessionPlayTransaction: projection code cannot
// acquire write authority by casting its reader. The owning store controls lifetime.
internal sealed class SessionPlayReadOnlyReader(ISessionPlayReader reader) : ISessionPlayReader
{
    public bool CanExcludePendingPublications => reader.CanExcludePendingPublications;
    public SessionPlayOrigin? ReadOrigin() => reader.ReadOrigin();
    public IReadOnlyList<SessionPlayStoredOperation> ReadOperations() => reader.ReadOperations();
    public IReadOnlyList<SessionConditionTransferStored> ReadConditionTransfers() => reader.ReadConditionTransfers();
    public IReadOnlyList<SessionNaturalRecoveryStored> ReadNaturalRecoveries() => reader.ReadNaturalRecoveries();
    public IReadOnlyList<SessionCalendarContinuation> ReadCalendarContinuations() => reader.ReadCalendarContinuations();
    public IReadOnlyList<SessionFocusContinuationStored7490> ReadFocusContinuations7490() => reader.ReadFocusContinuations7490();
}
public sealed class SessionPlayException : Exception
{
    public SessionPlayException(SessionPlayFailure failure) : base(failure.Code) { Failure = failure; }
    public SessionPlayFailure Failure { get; }
}
public static class SessionPlayLimits
{
    // Storage/transport budgets, not game rules. Reaching a budget never removes an only copy.
    public const int MaxBatchEvents = 64;
    public const int MaxEvents = 2048;
    public const int MaxOperations = 1024;
    public const int MaxRequestBytes = 65536;
    public const int MaxRecordBytes = 8 * 1024 * 1024;
    public const long MaxCharacterBytes = 64L * 1024 * 1024;
    public const long MaxStoreBytes = 512L * 1024 * 1024;
    public const int MaxCharacters = 1024;
    public const int MaxNoteLength = 2048;
}
