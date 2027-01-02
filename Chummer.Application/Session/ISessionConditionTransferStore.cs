using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;

namespace Chummer.Application.Session;

/// <summary>Called only while holding the journal lease. Implementations must never acquire the journal.</summary>
public interface ISessionConditionTransferStore
{
    SessionConditionTransferBinding Read(OwnerScope owner, string characterId);
    // Original lookup must not read current rules or execute another mutation.
    SessionConditionTransferCanonicalReceipt? Lookup(OwnerScope owner, string characterId, string operationId);
    SessionConditionTransferCanonicalReceipt Commit(OwnerScope owner, string characterId, SessionConditionTransferCommit admission);
    SessionPlayAuthority ReadCommittedAuthority(OwnerScope owner, string characterId, SessionConditionTransferCanonicalReceipt receipt);
}

/// <summary>Project the current state and issue the one-use commit under the same workspace lease.</summary>
public interface ISessionConditionTransferPreflightStore : ISessionConditionTransferStore
{
    SessionConditionTransferCanonicalReceipt CommitReviewed(OwnerScope owner, string characterId,
        SessionConditionTransferPreflight preflight);
}

/// <summary>Bound to a synchronous journal transaction. Only the domain can issue a preflight.</summary>
public sealed class SessionConditionTransferPreflight
{
    private readonly System.Threading.Thread _thread = System.Threading.Thread.CurrentThread;
    private Func<SessionConditionTransferBinding, SessionConditionTransferCommit>? _prepare;
    private SessionConditionTransferCommit? _issued;
    private int _closed;
    public string OperationId { get; }

    internal SessionConditionTransferPreflight(string operationId,
        Func<SessionConditionTransferBinding, SessionConditionTransferCommit> prepare)
    {
        OperationId = operationId;
        _prepare = prepare;
    }

    public SessionConditionTransferCommit Admit(SessionConditionTransferBinding current)
    {
        SessionPlayEncoding.Conflict(System.Threading.Thread.CurrentThread == _thread, "condition-transfer-preflight-inactive");
        var prepare = Interlocked.Exchange(ref _prepare, null)
            ?? throw new SessionPlayException(SessionPlayFailures.Conflict("condition-transfer-preflight-inactive"));
        var issued = prepare(current);
        Interlocked.Exchange(ref _issued, issued);
        if (Volatile.Read(ref _closed) != 0)
        {
            Interlocked.Exchange(ref _issued, null)?.Close();
            throw new SessionPlayException(SessionPlayFailures.Conflict("condition-transfer-preflight-inactive"));
        }
        return issued;
    }

    internal void Close()
    {
        Interlocked.Exchange(ref _closed, 1);
        Interlocked.Exchange(ref _prepare, null);
        Interlocked.Exchange(ref _issued, null)?.Close();
    }
}

/// <summary>Optional strict inspection. A missing lookup receipt is never an absence proof.</summary>
public interface ISessionConditionTransferInspection
{
    SessionConditionTransferBinding InspectUnpublished(OwnerScope owner, string characterId, string operationId);
}

/// <summary>Read-only observation of one exact unpublished review. Never an authorization to commit.</summary>
public sealed record SessionConditionTransferAbsence(string OperationId, string ReviewDigest);

/// <summary>Issued only by the domain after live replay/CAS under the journal lease. Not a caller-built command.</summary>
public sealed class SessionConditionTransferCommit
{
    private readonly System.Threading.Thread _thread = System.Threading.Thread.CurrentThread;
    private readonly string _intent;
    private Action<SessionConditionTransferIntent>? _publish;
    private readonly string? _continuation;
    internal SessionConditionTransferCommit(SessionConditionTransferIntent intent, Action<SessionConditionTransferIntent> publish,
        SessionPlaySettlementContinuation5712? continuation = null)
    {
        _intent = System.Text.Json.JsonSerializer.Serialize(intent, SessionPlayEncoding.Json); _publish = publish;
        _continuation = continuation is null ? null : System.Text.Json.JsonSerializer.Serialize(continuation, SessionPlayEncoding.Json);
    }
    public SessionPlaySettlementContinuation5712? Continuation5712 => _continuation is null ? null
        : System.Text.Json.JsonSerializer.Deserialize<SessionPlaySettlementContinuation5712>(_continuation, SessionPlayEncoding.Json);
    // Invoked once after canonical preflight, before target replacement; uses the already-held journal transaction.
    public void PublishIntent()
    {
        SessionPlayEncoding.Conflict(System.Threading.Thread.CurrentThread == _thread, "condition-transfer-intent-inactive");
        var publish = Interlocked.Exchange(ref _publish, null)
            ?? throw new SessionPlayException(SessionPlayFailures.Conflict("condition-transfer-intent-already-published"));
        publish(Intent);
    }
    internal void Close() => Interlocked.Exchange(ref _publish, null);
    public SessionConditionTransferIntent Intent => System.Text.Json.JsonSerializer.Deserialize<SessionConditionTransferIntent>(
        _intent, SessionPlayEncoding.Json)!;
}
