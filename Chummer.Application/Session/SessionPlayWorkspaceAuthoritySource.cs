using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Application.Session;

// One synchronous projection within the original owner's existing lease. The
// store retains ownership of source admission and its lifetime; no archive escapes.
public interface ISessionPlayWorkspaceAuthoritySource
{
    // Sources may reuse a complete projection only inside a continuously held,
    // immutable workspace observation, after revalidating its external runtime.
    // Older implementations keep their existing independent projection path.
    ISessionPlayOperationAuthority1139? BeginOperation1139(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        Action<SessionPlayAuthority> validateRuntime)
        => BeginOperation1139(owners, expected, lease, characterId, project);

    ISessionPlayOperationAuthority1139? BeginOperation1139(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => null;
    SessionPlayAuthority ReadInitial(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => ReadCurrent5699(owners, expected, lease, characterId, project);
    SessionPlayAuthority ReadInitial(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = ReadInitial(owners, expected, lease, characterId, project);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }
    SessionConditionTransferBinding ReadRecoveryCurrent(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("recovery-current-source-unavailable"));
    SessionCalendarContinuation ReadCalendarContinuation(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId, SessionPlayAuthority before,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("calendar-continuation-source-unavailable"));
    // Explicit current context travels only inside the existing synchronous lease.
    // Older sources keep native behavior and cannot invent an imported context.
    SessionPlayAuthority ReadCurrent5699(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => Read(owners, expected, lease, characterId, (saved, sources, environment) => project(saved, sources, environment, null));

    SessionPlayAuthority ReadCurrent5699(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = ReadCurrent5699(owners, expected, lease, characterId, project);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    SessionConditionTransferBinding ReadContinuationCurrent5699(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        => ReadContinuation(owners, expected, lease, characterId,
            (saved, sources, environment) => project(saved, sources, environment, null));

    SessionConditionTransferBinding ReadContinuationCurrent5699(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = ReadContinuationCurrent5699(owners, expected, lease, characterId, project);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    SessionConditionTransferBinding ReadContinuation(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, SessionPlayAuthority> project)
        => throw new SessionPlayException(SessionPlayFailures.Unavailable("session-continuation-custody-unavailable"));
    SessionPlayAuthority Read(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected, IOwnerContextLease lease,
        string characterId, Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, SessionPlayAuthority> project);
}

// This path still projects under the same current-source fences as ReadCurrent5699.
// Only the file store can issue and consume the optional equipment calculation.
internal interface IAmmunitionPreviewSource
{
    SessionPlayAuthority ReadAmmunitionPreview(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId, WorkspaceAmmunitionPreviewRead preview,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        CancellationToken cancellationToken);

    SessionConditionTransferBinding ReadContinuedAmmunitionPreview(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, string characterId, WorkspaceAmmunitionPreviewRead preview,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        CancellationToken cancellationToken);
}

public sealed partial class DurableSessionPlayService
{
    public DurableSessionPlayService WithOwnerLease(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected, IOwnerContextLease lease)
        => new(new LeaseBoundJournal5472(store, owners, expected, lease), new LeaseBoundAuthority5262(authority, owners, expected, lease));

    // Original-only reads deliberately skip source resolution, but never skip actual owner/lease validation.
    private sealed class LeaseBoundJournal5472(ISessionPlayStore inner, IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease) : ISessionPlayStore
    {
        private void Check(OwnerScope owner) => Conflict(expected.IsValid && owner == expected.Owner
            && owners.Capture() == expected && lease.Stamp == expected, "session-owner-lease-changed");
        public T Execute<T>(OwnerScope owner, string characterId, Func<ISessionPlayTransaction, T> action)
        {
            Check(owner);
            return inner.Execute(owner, characterId, tx => { Check(owner); var result = action(tx); Check(owner); return result; });
        }
        public T Inspect<T>(OwnerScope owner, string characterId, Func<ISessionPlayReader?, T> action)
        {
            Check(owner);
            return inner.Inspect(owner, characterId, reader => { Check(owner); var result = action(reader); Check(owner); return result; });
        }
    }

    private sealed class LeaseBoundAuthority5262(ISessionPlayAuthorityResolver inner, IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease) : ISessionPlayAuthorityResolver
    {
        public ISessionPlayOperationAuthority1139? BeginOperation1139(OwnerScope owner, string characterId)
        {
            CheckOperationOwner();
            Conflict(owner == expected.Owner, "session-owner-lease-changed");
            var operation = inner.BeginOperationWithOwnerLease1139(owners, expected, lease, characterId);
            try { CheckOperationOwner(); return operation is null ? null : new CheckedOperation1139(operation, CheckOperationOwner); }
            catch { operation?.Dispose(); throw; }
        }
        private void CheckOperationOwner() => Conflict(expected.IsValid && owners.Capture() == expected
            && lease.Stamp == expected, "session-owner-lease-changed");
        private sealed class CheckedOperation1139(ISessionPlayOperationAuthority1139 inner, Action check)
            : ISessionPlayOperationAuthority1139
        {
            private bool disposed;
            public SessionPlayAuthority Resolve()
            {
                try
                {
                    Conflict(!disposed, "session-operation-observation-retired");
                    check(); var result = inner.Resolve(); check(); return result;
                }
                catch { Dispose(); throw; }
            }
            public void Dispose() { disposed = true; inner.Dispose(); }
        }

        public SessionPlayAuthority ResolveInitial(OwnerScope owner, string characterId)
            => ResolveInitial(owner, characterId, CancellationToken.None);

        public SessionPlayAuthority ResolveInitial(OwnerScope owner, string characterId, CancellationToken cancellationToken)
        {
            void Check() => Conflict(expected.IsValid && owner == expected.Owner
                && owners.Capture() == expected && lease.Stamp == expected, "session-owner-lease-changed");
            cancellationToken.ThrowIfCancellationRequested();
            Check();
            var value = inner.ResolveInitialWithOwnerLease(owners, expected, lease, characterId, cancellationToken);
            Check();
            cancellationToken.ThrowIfCancellationRequested();
            return value;
        }

        public SessionConditionTransferBinding ResolveRecoveryCurrent(OwnerScope owner, string characterId)
        {
            Conflict(expected.IsValid && owner == expected.Owner && owners.Capture() == expected && lease.Stamp == expected,
                "session-owner-lease-changed");
            var value = inner.ResolveRecoveryCurrentWithOwnerLease(owners, expected, lease, characterId);
            Conflict(owners.Capture() == expected && lease.Stamp == expected, "session-owner-lease-changed");
            return value;
        }
        public SessionFocusCurrent7490 ResolveFocusCurrent7490(OwnerScope owner, string characterId)
        {
            Conflict(expected.IsValid && owner == expected.Owner && owners.Capture() == expected && lease.Stamp == expected,
                "session-owner-lease-changed");
            var value = inner.ResolveFocusCurrentWithOwnerLease7490(owners, expected, lease, characterId);
            Conflict(owners.Capture() == expected && lease.Stamp == expected, "session-owner-lease-changed");
            return value;
        }
        public SessionFocusSourceObservation7490 ObserveFocusSource7490(OwnerScope owner, WorkspaceStoredDocument saved,
            ICharacterSourceDataResolver sources, string? environment, CharacterCurrentRuleEnvironmentContext? context)
        {
            Conflict(expected.IsValid && owner == expected.Owner && owners.Capture() == expected && lease.Stamp == expected,
                "session-owner-lease-changed");
            var value = inner.ObserveFocusSource7490(owner, saved, sources, environment, context);
            Conflict(owners.Capture() == expected && lease.Stamp == expected, "session-owner-lease-changed");
            return value;
        }
        public SessionCalendarContinuation ResolveCalendarContinuation(OwnerScope owner, string characterId, SessionPlayAuthority before)
        {
            Conflict(expected.IsValid && owner == expected.Owner && owners.Capture() == expected && lease.Stamp == expected, "session-owner-lease-changed");
            var result = inner.ResolveCalendarContinuationWithOwnerLease(owners, expected, lease, characterId, before);
            Conflict(owners.Capture() == expected && lease.Stamp == expected, "session-owner-lease-changed");
            return result;
        }
        public SessionConditionTransferBinding ResolveContinuation(OwnerScope owner, string characterId)
            => ResolveContinuation(owner, characterId, CancellationToken.None);

        public SessionConditionTransferBinding ResolveContinuation(OwnerScope owner, string characterId, CancellationToken cancellationToken)
            => ResolveContinuation(owner, characterId, cancellationToken, null);

        internal SessionConditionTransferBinding ResolveContinuation(OwnerScope owner, string characterId,
            CancellationToken cancellationToken, WorkspaceAmmunitionPreviewRead? preview)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Conflict(expected.IsValid && owner == expected.Owner && owners.Capture() == expected && lease.Stamp == expected,
                "session-owner-lease-changed");
            var result = preview is null
                ? inner.ResolveContinuationWithOwnerLease(owners, expected, lease, characterId, cancellationToken)
                : inner is WorkspaceSessionPlayAuthorityResolver workspace
                    ? workspace.ResolveContinuedAmmunitionPreview(owners, expected, lease, characterId, preview, cancellationToken)
                    : throw new SessionPlayException(SessionPlayFailures.Unavailable("session-continuation-custody-unavailable"));
            Conflict(owners.Capture() == expected && lease.Stamp == expected, "session-owner-lease-changed");
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        public SessionPlayAuthority Resolve(OwnerScope owner, string characterId)
            => Resolve(owner, characterId, CancellationToken.None);

        public SessionPlayAuthority Resolve(OwnerScope owner, string characterId, CancellationToken cancellationToken)
            => Resolve(owner, characterId, cancellationToken, null);

        internal SessionPlayAuthority Resolve(OwnerScope owner, string characterId, CancellationToken cancellationToken,
            WorkspaceAmmunitionPreviewRead? preview)
        {
            cancellationToken.ThrowIfCancellationRequested();
            void Check() => Conflict(expected.IsValid && owner == expected.Owner && owners.Capture() == expected && lease.Stamp == expected,
                "session-owner-lease-changed");
            Check();
            var result = preview is null
                ? inner.ResolveWithOwnerLease(owners, expected, lease, characterId, cancellationToken)
                : inner is WorkspaceSessionPlayAuthorityResolver workspace
                    ? workspace.ResolveAmmunitionPreview(owners, expected, lease, characterId, preview, cancellationToken)
                    : throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-store-unavailable"));
            Check();
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
    }
}
