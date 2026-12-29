using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    // One ID-route invocation, under its original owner lease. The initial
    // workspace read owns its recovery; the semantic borrower opens another.
    // Only the detached selected calculation survives between those recoveries.
    // This holder is never attached to a record, admission, or readback.
    private sealed class InitialNativePlayCompletion(FileWorkspaceStore store, IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, CharacterWorkspaceId id, string path) : IDisposable
    {
        private readonly int thread = Environment.CurrentManagedThreadId;
        private CharacterCreationCompletionTransaction.CompletionArchiveDisplayObservation? calculation;
        private string? recordDigest, documentDigest, campaignDigest, incarnation, slot;
        private long revision, savedRevision;
        private int busy, retired;
        private bool bound, sealedRead;

        internal bool Ready => sealedRead && Volatile.Read(ref retired) == 0;

        internal CharacterCreationCompletionTransaction.CompletionArchiveDisplayObservation.Recovery? BindInitial(
            PersistedWorkspaceRecord record, WorkspaceDocument document, RetainedRuleSourceWorkspace? recovery,
            CancellationToken cancellation, bool migration)
            => Guard(() =>
            {
                cancellation.ThrowIfCancellationRequested();
                if (bound) throw Refuse();
                bound = true;
                // Ineligibility stays on the original independent path. In
                // particular, no imported, migrated, supplied-document, SR6 or
                // already-enrolled read can seed this slot.
                if (migration || record.RecordSchemaVersion != RetainedWorkspaceRecordSchemaVersion
                    || recovery is null || document.Format != WorkspaceDocumentFormat.NativeXml || document.RulesetId != "sr5"
                    || store._retainedCharacterQueries is not ICompletionArchiveQueries { IsStatelessParser: true }
                    || record.RetainedRuleSources is not { CurrentEnvironment: null, PrivateClosureBinding: null,
                        ActivatedClosureBinding: null, RestoreReceipts: null, RestoreEvidence: null, LifeModuleOriginal: null } manifest
                    || record.LocalHistory is not { ImportedThroughRevision: 0, LastRestore: null, LocalAdoption: null } history
                    || record.ContentRevision is not > 0 || record.SavedRevision != record.ContentRevision
                    || document.AuxiliaryState is not
                    {
                        CharacterCreationFoundationDraft: null, CharacterCreationPrerequisiteDraft: null,
                        CharacterCreationAttributesDraft: null, CharacterCreationSkillsDraft: null,
                        CharacterCreationMagicResonanceDraft: null, CharacterCreationQualitiesDraft: null,
                        CharacterCreationResourcesDraft: null, CharacterCreationGearDraft: null,
                        CharacterCreationContactsDraft: null, CharacterCreationLifestylesDraft: null,
                        CharacterCreationLoadoutDraft: null, CharacterCreationAugmentationDraft: null,
                        CharacterCreationCompletionDrafts: null or { Count: 0 }, Sr6CreationFinalizationArchive: null
                    }
                    || document.AuxiliaryState.CharacterCreationFinalizationReceipts is not { Count: 1 } receipts
                    || receipts[0]?.Receipt is not { CharacterCreated: true, CompletionAuthorityDigest: not null } receipt
                    || receipt.WorkspaceId != id || receipt.ContentRevision <= 0 || receipt.ContentRevision > record.ContentRevision
                    || receipt.BuildMethod is not (CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen)
                    || document.AuxiliaryState.CharacterCreationFinalizationArchive is not
                        { State: not null, CompletionAuthority: { SelectedReplay: not null } authority }
                    || authority.Schema is not (CharacterCreationCompletionAuthority.SchemaV3 or CharacterCreationCompletionAuthority.SchemaV4)
                    || authority.Proposal.RuleSourceExecutionSchema != CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                    || receipt.CompletionAuthorityDigest != authority.AuthorityDigest)
                    return null;

                if (manifest.OwnerId != expected.Owner.NormalizedValue || manifest.WorkspaceId != id.Value
                    || manifest.IncarnationId != history.IncarnationId) throw Refuse();
                incarnation = history.IncarnationId;
                revision = record.ContentRevision.Value;
                savedRevision = record.SavedRevision!.Value;
                recordDigest = CharacterCreationFinalizationDigest.Compute(record);
                documentDigest = CharacterCreationFinalizationDigest.Compute(document);
                campaignDigest = CharacterCreationFinalizationDigest.Compute(manifest.CommittedCampaign);
                slot = ReadContinuationSlotUnderLease(path);
                RequireRecovery(recovery);
                calculation = new(store._retainedCharacterQueries!, expected.Owner, id);
                return calculation.Bind(recovery, authority, receipt, cancellation);
            });

        // Still inside the initial workspace lease. A refused/incomplete read
        // cannot turn a partially populated calculation into a borrower.
        internal void SealInitial(PersistedWorkspaceRecord record, WorkspaceStoredDocument saved)
        {
            if (calculation is null) return;
            Guard(() =>
            {
                if (sealedRead || !calculation.HasProjection || saved.Id != id
                    || saved.ContentRevision != revision || saved.SavedRevision != savedRevision
                    || CharacterCreationFinalizationDigest.Compute(saved.Document) != documentDigest
                    || CharacterCreationFinalizationDigest.Compute(record) != recordDigest) throw Refuse();
                RequireCurrentRecord();
                sealedRead = true;
                return true;
            });
        }

        // Called once, only by the first native semantic evaluation. Keep the
        // fresh recovery's complete history validation and the Application
        // wrapper's exact source/authority/receipt/committed-campaign checks.
        internal WorkspaceStoredDocument ValidateHistory(WorkspaceStoredDocument current,
            ICharacterCreationRuleSourceRecovery? recovery, CancellationToken cancellation)
        {
            try
            {
                return Guard(() =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!sealedRead || calculation is null || !calculation.HasProjection || current.Id != id
                        || current.ContentRevision != revision || current.SavedRevision != savedRevision
                        || CharacterCreationFinalizationDigest.Compute(current.Document) != documentDigest
                        || recovery is not RetainedRuleSourceWorkspace fresh) throw Refuse();
                    sealedRead = false;
                    using var operation = store.AcquireWorkspaceOperation(expected.Owner, path, recoverStaleTempFiles: false);
                    RequireCurrentRecord();
                    RequireRecovery(fresh);
                    var state = current.Document.AuxiliaryState;
                    using var projection = calculation.Bind(fresh, state.CharacterCreationFinalizationArchive!.CompletionAuthority!,
                        state.CharacterCreationFinalizationReceipts![0].Receipt, cancellation);
                    var validated = current.WithValidatedCreationReceiptHistory(projection);
                    RequireRecovery(fresh);
                    RequireCurrentRecord();
                    cancellation.ThrowIfCancellationRequested();
                    return validated;
                });
            }
            finally { Dispose(); }
        }

        private void RequireRecovery(RetainedRuleSourceWorkspace recovery)
        {
            if (incarnation is null || !recovery.IsInitialNativeCompletionRecovery(store, expected.Owner, id,
                    incarnation, store._retainedCharacterQueries)
                || CharacterCreationFinalizationDigest.Compute(recovery.CommittedCampaign) != campaignDigest
                || !recovery.ValidateRetainedRuleSources()) throw Refuse();
        }

        // Invoked only with a workspace lease. Reopen current custody, including
        // the committed campaign, instead of trusting the initial record object.
        private void RequireCurrentRecord()
        {
            Authority();
            if (!store.TrySecureExistingWorkspaceDirectory(expected.Owner, allowLegacyMigration: false)
                || ReadContinuationSlotUnderLease(path) != slot
                || CharacterCreationFinalizationDigest.Compute(store.ReadPrivateRecord(path)) != recordDigest) throw Refuse();
            Authority();
        }

        private void Authority()
        {
            if (Volatile.Read(ref retired) != 0 || thread != Environment.CurrentManagedThreadId || !expected.IsValid
                || !PathComparer.Equals(store.TryGetPath(expected.Owner, id), path)
                || owners.Capture() != expected || lease.Stamp != expected
                || Volatile.Read(ref retired) != 0) throw Refuse();
        }

        private T Guard<T>(Func<T> action)
        {
            if (thread != Environment.CurrentManagedThreadId || Interlocked.CompareExchange(ref busy, 1, 0) != 0)
                throw Refuse();
            try
            {
                Authority();
                var result = action();
                Authority();
                return result;
            }
            catch { Interlocked.Exchange(ref retired, 1); throw; }
            finally
            {
                Volatile.Write(ref busy, 0);
                if (Volatile.Read(ref retired) != 0) Dispose();
            }
        }

        private IOException Refuse()
        {
            Interlocked.Exchange(ref retired, 1);
            return new("Initial native completion inputs changed.");
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref retired, 1);
            // Foreign/reentrant calls poison; the owning stack clears on unwind.
            if (thread != Environment.CurrentManagedThreadId || Volatile.Read(ref busy) != 0) return;
            calculation?.Dispose();
            calculation = null;
            recordDigest = documentDigest = campaignDigest = incarnation = slot = null;
            sealedRead = false;
        }
    }
}
