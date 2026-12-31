using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    // Created by ReadInitial for one synchronous projection. The enrollment calls
    // back before disposing its original guarded lease and semantic operation.
    // Only the detached projection escapes; neither admission nor capture does.
    internal sealed class InitialNativePlayProjection1414(FileWorkspaceStore store,
        IOwnerContextLeaseAccessor owners, OwnerContextStamp expected, IOwnerContextLease lease,
        CharacterWorkspaceId id,
        Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
        CancellationToken cancellationToken = default)
    {
        private readonly int thread = Environment.CurrentManagedThreadId;
        private bool attempted;
        internal SessionPlayAuthority? Result { get; private set; }
        internal void ThrowIfCancellationRequested() => cancellationToken.ThrowIfCancellationRequested();

        internal void ReadBack(WorkspaceContinuationRestoreReceipt receipt, RestoreSemanticOperation3287 semantics)
        {
            Conflict(!attempted && thread == Environment.CurrentManagedThreadId, "session-initial-readback-retired");
            attempted = true;
            store.CheckInitialPlayOwner(owners, expected, lease);
            // Unsupported issuers keep the existing independent postcommit read.
            // A mismatch after issuance throws; it cannot choose that fallback.
            if (!semantics.BeginNativeReadback1414()) return;
            string path = store.TryGetPath(expected.Owner, id)
                ?? throw new SessionPlayException(SessionPlayFailures.Unavailable("owner-workspace-unavailable"));
            using var operation = store.AcquireWorkspaceOperation(expected.Owner, path, recoverStaleTempFiles: false);
            var record = store.ReadPrivateRecord(path);
            Conflict(record.LocalHistory?.LastRestore == receipt
                && record.RetainedRuleSources is { PrivateClosureBinding: null, CurrentEnvironment: not null },
                "session-initial-source-capture-readback-changed");
            var environment = record.RetainedRuleSources!.CurrentEnvironment!;
            string digest = CharacterCreationFinalizationDigest.Compute(record);
            string? slot = ReadContinuationSlotUnderLease(path);
            var timestamp = File.GetLastWriteTimeUtc(path);
            var queries = store._retainedCharacterQueries;
            using var readback = new NativePlayReadback1414(expected.Owner, id, digest, semantics);
            // Enrollment changes custody. Only the independent postcommit read
            // can contribute to the equipment display, never the incoming record.
            var display = store.OpeningForPlay(owners, expected, lease, id);
            using var completed = display is null ? null
                : LeasedCompletionProjection.ForSingleRead(store, expected.Owner, id, path);
            var read = store.ReadWorkspaceUnderLease(expected.Owner, id, path, out _, continuationRead: true,
                privateClosureRead: true, reuseCurrentCaptureForRead: true, nativePlayRead: readback,
                completionProjection: completed);
            if (!read.Success || read.Value is not { } saved || HasPendingGearEquipment(saved)
                || saved.LocalHistory?.LastRestore != receipt || readback.Recovery is not { } recovery
                || !recovery.TryRecoverRuleSourceCapture(environment.CaptureDigest, out var capture) || capture is null)
                throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-admission-unavailable"));

            // ReadWorkspace has validated the full stored history, ledger, receipt
            // and custody. Only deterministic mechanics used the identical epoch/
            // no-ledger storage snapshot that enrollment and OpenWriteRuleSources
            // already admitted. No new history is treated as old history.
            void Fence(bool validateSemantics)
            {
                store.CheckInitialPlayOwner(owners, expected, lease);
                Conflict(thread == Environment.CurrentManagedThreadId
                    && ReferenceEquals(queries, store._retainedCharacterQueries)
                    && PathComparer.Equals(store.TryGetPath(expected.Owner, id), path)
                    && ReadContinuationSlotUnderLease(path) == slot
                    && File.GetLastWriteTimeUtc(path) == timestamp
                    && CharacterCreationFinalizationDigest.Compute(store.ReadPrivateRecord(path)) == digest
                    && recovery.ValidateRetainedRuleSources()
                    && (!validateSemantics || semantics.CanReadNativeStorage1414()), "session-initial-source-capture-readback-changed");
                store.CheckInitialPlayOwner(owners, expected, lease);
            }
            Fence(validateSemantics: false); // OpenRecordRuleSources just validated the semantic witness.
            var resolver = capture.CreateCurrentEnvironmentResolution(environment.ExecutionProfile!,
                environment.ExecutionProfileFingerprint!)?.Resolver
                ?? throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-resolution-unavailable"));
            var environmentDigest = Digest(new
            {
                capture.IntegrityDigest, capture.EffectivePolicyDigest,
                environment.ExecutionProfile, environment.ExecutionProfileFingerprint
            });
            CharacterCurrentRuleEnvironmentContext? context = null;
            if (CurrentCharacterRuleSourceSemantics.IsImportedPriorityCareerProfile5667(
                    environment.ExecutionProfile!, environment.ExecutionProfileFingerprint!)
                || CurrentCharacterRuleSourceSemantics.IsImportedAiConditionProfile10990(
                    environment.ExecutionProfile!, environment.ExecutionProfileFingerprint!))
            {
                context = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(saved, capture, queries!);
                if (context is null || context.SemanticsProfile != environment.ExecutionProfile
                    || context.SemanticsFingerprint != environment.ExecutionProfileFingerprint || !context.VerifyRetainedArchive())
                    throw new SessionPlayException(SessionPlayFailures.Unavailable("session-imported-current-context-unavailable"));
            }
            ThrowIfCancellationRequested();
            var result = project(saved, resolver, environmentDigest, context);
            if (context is not null && !context.VerifyRetainedArchive())
                throw new SessionPlayException(SessionPlayFailures.Unavailable("session-imported-current-context-changed"));
            Fence(validateSemantics: true);
            ThrowIfCancellationRequested();
            if (display is not null) completed!.OfferToPlay(display, saved, record);
            Result = result;
        }
    }

    // Explicit, single-use read ownership; never ambient or attached to the store.
    private sealed class NativePlayReadback1414(OwnerScope owner, CharacterWorkspaceId id, string digest,
        RestoreSemanticOperation3287 semantics) : IDisposable
    {
        private bool retired, observed;
        internal RestoreSemanticOperation3287 Semantics => semantics;
        internal RetainedRuleSourceWorkspace? Recovery { get; private set; }

        internal void ValidateRecord(OwnerScope actualOwner, CharacterWorkspaceId actualId, PersistedWorkspaceRecord record,
            PrivateCurrentRuleEnvironmentAdmission.CurrentReadEvaluation? currentRead,
            SessionPlayReadScope? sessionRead, OrdinaryRosterRecordRead? rosterRead)
        {
            if (retired || observed || actualOwner != owner || actualId != id || currentRead is not null
                || sessionRead is not null || rosterRead is not null || CharacterCreationFinalizationDigest.Compute(record) != digest)
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            observed = true;
        }

        internal void RetainRuleSources(RetainedRuleSourceWorkspace? recovery)
        {
            if (retired || !observed || Recovery is not null) throw WorkspacePrivateRuleSourceClosure.Rejected();
            Recovery = recovery;
        }

        public void Dispose() { retired = true; Recovery?.Dispose(); Recovery = null; }
    }
}
