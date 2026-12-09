using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    internal ISessionPlayOperationAuthority1139 BeginSessionOperation1139(IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, CharacterWorkspaceId id,
        ICharacterSourceDataResolver sources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        Action<SessionPlayAuthority>? validateRuntime = null)
        => new PlayOperationRead1139(this, owners, expected, lease, id, sources, project, validateRuntime);

    // Not ambient, serialized, or shared with a later command. This object is
    // created inside one durable journal transaction under its original lease.
    // Its admitted snapshot never outlives that transaction or workspace lock.
    private sealed class PlayOperationRead1139(FileWorkspaceStore store, IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, CharacterWorkspaceId id,
        ICharacterSourceDataResolver sources,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        Action<SessionPlayAuthority>? validateRuntime)
        : ISessionPlayOperationAuthority1139
    {
        private readonly ICharacterFileQueries? queries = store._retainedCharacterQueries;
        private readonly int thread = Environment.CurrentManagedThreadId;
        private PrivateCurrentRuleEnvironmentAdmission.CurrentReadEvaluation? evaluation;
        private PlayOperationSnapshot? snapshot;
        private string? path, slot, completeDigest, authorityDigest;
        private bool disposed;

        private void Check()
        {
            Conflict(!disposed, "session-operation-observation-retired");
            Conflict(thread == Environment.CurrentManagedThreadId, "session-operation-thread-changed");
            Conflict(ReferenceEquals(queries, store._retainedCharacterQueries), "session-operation-query-changed");
            Conflict(expected.IsValid && owners.Capture() == expected && lease.Stamp == expected,
                "session-owner-lease-changed");
        }

        internal PrivateCurrentRuleEnvironmentAdmission.CurrentReadEvaluation Bind(string currentPath,
            PersistedWorkspaceRecord record, WorkspaceStoredDocument saved,
            WorkspaceCurrentRuleEnvironmentBinding environment, CancellationToken cancellationToken)
        {
            Check();
            string? currentSlot = ReadContinuationSlotUnderLease(currentPath);
            string digest = CharacterCreationFinalizationDigest.Compute(saved);
            string recordDigest = CharacterCreationFinalizationDigest.Compute(record);
            if (evaluation is null)
            {
                path = Path.GetFullPath(currentPath); slot = currentSlot; completeDigest = digest;
                evaluation = new(expected.Owner.NormalizedValue,
                    new(id, saved.Document, saved.LastUpdatedUtc, saved.ContentRevision, saved.SavedRevision),
                    environment, store._retainedCharacterQueries!, recordDigest, saved, cancellationToken,
                    frozenTransaction1139: true);
            }
            else
            {
                Conflict(PathComparer.Equals(path, Path.GetFullPath(currentPath))
                    && slot == currentSlot && completeDigest == digest, "session-operation-source-changed");
                evaluation.ValidateRecord(expected.Owner.NormalizedValue, id, recordDigest);
            }
            return evaluation;
        }

        public SessionPlayAuthority Resolve()
        {
            try
            {
                Check();
                // Repeated live fences still import freshly verified archive bytes.
                // Lend the existing bounded exact-byte XML preparation to this
                // synchronous read, never selected rules or an admission. Keep
                // thread-local preparation lexical, even if a caller retires the
                // operation on another thread after this Resolve returns.
                using var preparedInputs = Xml.RetainedCharacterRuleSourceInputs.BeginNativePlayInputPreparation(
                    () => { Check(); return true; });
                // Admit the complete record/history/source closure once. Repeated
                // fences retain its workspace lock and recheck live storage/source
                // custody before using the same immutable inputs.
                var result = snapshot?.Resolve(project, validateRuntime) ?? store.ReadSessionObservation5485(owners, expected, lease, id, sources,
                    (saved, resolver, environment, _, current) => project(saved, resolver, environment, current),
                    playOperation: this);
                Check();
                string digest = Digest(result);
                Conflict(authorityDigest is null || authorityDigest == digest,
                    "session-operation-authority-changed");
                authorityDigest = digest;
                return result;
            }
            catch { Dispose(); throw; }
        }

        internal void Retain(PlayOperationSnapshot value)
        {
            Check();
            Conflict(snapshot is null, "session-operation-observation-already-retained");
            snapshot = value;
        }

        public void Dispose()
        {
            disposed = true;
            try { snapshot?.Dispose(); }
            finally
            {
                snapshot = null;
                try { evaluation?.Dispose(); }
                finally
                {
                    evaluation = null;
                    path = slot = completeDigest = authorityDigest = null;
                }
            }
        }
    }

    private sealed class PlayOperationSnapshot(IDisposable workspaceLease, SessionPlayReadScope read,
        GearCurrentEnvironment environment, WorkspaceStoredDocument saved, ICharacterSourceDataResolver sources,
        string? environmentDigest, CharacterCurrentRuleEnvironmentContext? context, SessionPlayAuthority? projection) : IDisposable
    {
        private readonly System.Globalization.CultureInfo culture = System.Globalization.CultureInfo.CurrentCulture;
        private readonly System.Globalization.CultureInfo uiCulture = System.Globalization.CultureInfo.CurrentUICulture;

        internal SessionPlayAuthority Resolve(
            Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
            Action<SessionPlayAuthority>? validateRuntime)
        {
            Validate();
            var result = projection is not null && validateRuntime is not null && culture.IsReadOnly && uiCulture.IsReadOnly
                ? projection : project(saved, sources, environmentDigest, context);
            validateRuntime?.Invoke(result);
            Validate();
            return result;
        }

        private void Validate()
        {
            Conflict(ReferenceEquals(culture, System.Globalization.CultureInfo.CurrentCulture)
                && ReferenceEquals(uiCulture, System.Globalization.CultureInfo.CurrentUICulture), "session-operation-culture-changed");
            Conflict(context is null || context.VerifyRetainedArchive(), "session-imported-current-context-changed");
            environment.ValidateCompleteReadObservation();
        }

        public void Dispose()
        {
            try { environment.Dispose(); }
            finally { try { read.Dispose(); } finally { workspaceLease.Dispose(); } }
        }
    }
}
