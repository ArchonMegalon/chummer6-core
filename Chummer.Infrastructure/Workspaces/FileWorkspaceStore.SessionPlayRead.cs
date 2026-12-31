using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    private SessionPlayReadScope? BeginSessionPlayReadScope(IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, CharacterWorkspaceId id, string path,
        PersistedWorkspaceRecord record, PlayOperationRead1139? playOperation, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Only the closed immutable query implementation can lend its admitted
        // recovery through this synchronous Play read. Other readers keep their
        // ordinary independent admission. Nothing crosses the workspace lease.
        if (_retainedCharacterQueries is not Xml.XmlCharacterFileQueries { HasImmutableEvaluationQueries2764: true }
            || record.RetainedRuleSources is not { CurrentEnvironment: { } environment, PrivateClosureBinding: null }
            || !TryMaterializeRecord(record, out var document, out var revision, out var savedRevision, out bool migration)
            || migration || record.LocalHistory is not { } history || !history.IsValid(revision)) return null;
        CheckInitialPlayOwner(owners, expected, lease);
        // This is the same complete context as the ordinary reader. Check raw
        // ledger segments before exposing them to a semantic observation.
        if (!TryMaterializeDelegatedEditLedger(expected.Owner, id, revision, record.DelegatedGmCharacterEdits,
                record.RecordSchemaVersion >= 4 ? record.DelegatedGmHistorySegmentStarts : [], out var ledger)
            || !HasValidLocalDelegatedEditSegments(ledger, record.DelegatedGmHistorySegmentStarts ?? [], history)) return null;
        var saved = new WorkspaceStoredDocument(id, document, revision, savedRevision,
            new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero))
        {
            LocalHistory = history,
            DelegatedGmHistorySegmentStarts = record.DelegatedGmHistorySegmentStarts ?? [],
            HasDelegatedGmHistory = ledger.Count > 0
        };
        var evaluation = playOperation?.Bind(path, record, saved, environment, cancellationToken)
            ?? new PrivateCurrentRuleEnvironmentAdmission.CurrentReadEvaluation(expected.Owner.NormalizedValue,
                new(id, document, saved.LastUpdatedUtc, revision, savedRevision), environment,
                _retainedCharacterQueries, CharacterCreationFinalizationDigest.Compute(record), saved, cancellationToken);
        return new(this, owners, expected, lease, path, record, saved, environment, evaluation, playOperation is null);
    }

    // The full ordinary store reader owns all record/history/source admission.
    // Keep that very recovery alive until the projection's final live fence,
    // instead of opening and admitting a second recovery before the same read.
    private sealed class SessionPlayReadScope(FileWorkspaceStore store, IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, string path, PersistedWorkspaceRecord record,
        WorkspaceStoredDocument captured, WorkspaceCurrentRuleEnvironmentBinding environment,
        PrivateCurrentRuleEnvironmentAdmission.CurrentReadEvaluation evaluation, bool ownsEvaluation) : IDisposable
    {
        private RetainedRuleSourceWorkspace? recovery;
        private bool retired, readStarted;

        internal void RetainRuleSources(RetainedRuleSourceWorkspace? value)
        {
            if (retired || !readStarted || recovery is not null || value is null)
            {
                value?.Dispose();
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            }
            recovery = value;
        }

        internal WorkspaceStoreReadResult Read(out GearCurrentEnvironment? current, CancellationToken cancellationToken = default,
            WorkspaceAmmunitionPreviewRead? preview = null)
        {
            current = null;
            cancellationToken.ThrowIfCancellationRequested();
            if (retired || readStarted) throw WorkspacePrivateRuleSourceClosure.Rejected();
            readStarted = true;
            store.CheckInitialPlayOwner(owners, expected, lease);
            // Share only the selected replay for the freshly decoded record.
            // The leased holder retires here. Only a scoped Play display can take
            // the detached calculation, pending all outer fences and a successful dashboard.
            WorkspaceStoreReadResult read;
            using (var completionProjection = LeasedCompletionProjection.ForSingleRead(store, expected.Owner, captured.Id, path))
            {
                if (preview is not null)
                {
                    if (!ownsEvaluation) throw WorkspacePrivateRuleSourceClosure.Rejected();
                    completionProjection.AcceptEquipment(preview, owners, expected, record, captured);
                }
                read = store.ReadWorkspaceUnderLease(expected.Owner, captured.Id, path, out _, privateClosureRead: true,
                    reuseCurrentCaptureForRead: true, currentRead: evaluation, cancellation: cancellationToken, sessionPlayRead: this,
                    completionProjection: completionProjection);
                if (preview is null && ownsEvaluation && read.Success && read.Value is { } opened
                    && store.OpeningForPlay(owners, expected, lease, captured.Id) is { } display)
                    completionProjection.OfferToPlay(display, opened, record);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!read.Success || read.Value is not { } saved || recovery is null
                || saved.LastUpdatedUtc != captured.LastUpdatedUtc || saved.ContentRevision != captured.ContentRevision
                || saved.SavedRevision != captured.SavedRevision
                || CharacterCreationFinalizationDigest.Compute(saved.Document) != CharacterCreationFinalizationDigest.Compute(captured.Document)
                || !recovery.TryRecoverRuleSourceCapture(environment.CaptureDigest, out var capture) || capture is null)
                return UnavailableRead();
            var execution = evaluation.Evaluate(expected.Owner.NormalizedValue, saved, capture, environment,
                store._retainedCharacterQueries!, cancellationToken, out var blockers);
            if (execution is null || blockers.Count != 0) return UnavailableRead();
            current = new(store, path, owners, lease, expected, record, saved, recovery, capture, execution);
            // Same pre-projection live source/owner/record fence as before. The
            // caller also retains ValidateCompleteReadObservation after projecting.
            current.ValidateReadObservation(cancellationToken);
            return read;
        }

        public void Dispose()
        {
            retired = true;
            recovery?.Dispose(); recovery = null;
            if (ownsEvaluation) evaluation.Dispose();
        }
    }
}
