using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    private sealed class EquipmentCalculation(FileWorkspaceStore store, IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, CharacterWorkspaceId id, string path, string digest, string? slot, DateTimeOffset timestamp,
        CharacterCreationCompletionTransaction.CompletionArchiveDisplayObservation calculation,
        EquipmentDisplay? display = null) : WorkspaceAmmunitionPreviewRead
    {
        private CharacterCreationCompletionTransaction.CompletionArchiveDisplayObservation? pending = calculation;

        public override void Dispose()
        {
            Interlocked.Exchange(ref pending, null)?.Dispose();
            display?.Release(this);
        }

        internal bool IsDisplayCurrent => display is null || display.IsActive(this);

        public override WorkspaceAmmunitionPreviewDisplay OpenDisplay()
        {
            // A read issued by a display can never seed another display.
            if (display is not null) throw WorkspacePrivateRuleSourceClosure.Rejected();
            var seed = Interlocked.Exchange(ref pending, null) ?? throw WorkspacePrivateRuleSourceClosure.Rejected();
            return new EquipmentDisplay(seed, (copy, source) => new EquipmentCalculation(
                store, owners, expected, id, path, digest, slot, timestamp, copy, source));
        }

        internal CharacterCreationCompletionTransaction.CompletionArchiveDisplayObservation Take(
            FileWorkspaceStore currentStore, IOwnerContextLeaseAccessor currentOwners, OwnerContextStamp currentOwner,
            CharacterWorkspaceId currentId, string currentPath, DateTimeOffset currentTime, string currentDigest, string? currentSlot)
        {
            if (!ReferenceEquals(store, currentStore) || !ReferenceEquals(owners, currentOwners) || expected != currentOwner
                || currentId != id || !PathComparer.Equals(path, currentPath) || timestamp != currentTime
                || digest != currentDigest || slot != currentSlot)
            {
                Dispose();
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            }
            return Interlocked.Exchange(ref pending, null) ?? throw WorkspacePrivateRuleSourceClosure.Rejected();
        }
    }

    private sealed class EquipmentDisplay(
        CharacterCreationCompletionTransaction.CompletionArchiveDisplayObservation seed,
        Func<CharacterCreationCompletionTransaction.CompletionArchiveDisplayObservation,
            EquipmentDisplay, EquipmentCalculation> issue) : WorkspaceAmmunitionPreviewDisplay
    {
        private readonly object gate = new();
        private EquipmentCalculation? active;
        private bool retired;

        public override WorkspaceAmmunitionPreviewRead BeginRead()
        {
            lock (gate)
            {
                if (retired || active is not null) throw WorkspacePrivateRuleSourceClosure.Rejected();
                // Each new read will still pass through Take, AcceptEquipment and
                // Bind under new leases. Never recycle a failed or cancelled read.
                return active = issue(seed.CopyForPreview(), this);
            }
        }

        internal bool IsActive(EquipmentCalculation read)
        {
            lock (gate) return !retired && ReferenceEquals(active, read);
        }

        internal void Release(EquipmentCalculation read)
        {
            lock (gate)
            {
                if (ReferenceEquals(active, read)) active = null;
            }
        }

        public override void Dispose()
        {
            lock (gate)
            {
                retired = true;
                seed.Dispose();
                active?.Dispose();
            }
        }
    }

    // Owned by one synchronous operation inside its existing
    // workspace lease. Explicit parameters lend the calculation to validators;
    // neither a returned environment nor an ambient write admission retains it.
    // This substitutes only ProjectSelected. Every borrower still recovers and
    // validates sources, campaign authority, archive and current native identity.
    private sealed class LeasedCompletionProjection : IDisposable
    {
        private readonly FileWorkspaceStore store;
        private readonly OwnerScope owner;
        private readonly CharacterWorkspaceId id;
        private readonly string path;
        private readonly Func<bool>? mutationOwnerIsCurrent;
        private PersistedWorkspaceRecord? readRecord;
        private RetainedRuleSourceWorkspace? readRecovery;

        private LeasedCompletionProjection(FileWorkspaceStore store, OwnerScope owner, CharacterWorkspaceId id, string path)
            => (this.store, this.owner, this.id, this.path) = (store, owner, id, path);

        internal LeasedCompletionProjection(FileWorkspaceStore store, IOwnerContextAccessor owners,
            OwnerContextStamp expected, IOwnerContextLease lease, CharacterWorkspaceId id, string path)
            : this(store, expected.Owner, id, path)
            => mutationOwnerIsCurrent = () => IsCurrentSaveOwner(owners, expected, lease);

        internal static LeasedCompletionProjection ForSingleRead(FileWorkspaceStore store, OwnerScope owner,
            CharacterWorkspaceId id, string path) => new(store, owner, id, path);

        private readonly int thread = Environment.CurrentManagedThreadId;
        private CharacterCreationCompletionTransaction.CompletionArchiveDisplayObservation? calculation;
        private string? incarnation;
        private string? slot;
        private string? equipmentDigest;
        private DateTimeOffset equipmentTimestamp;

        internal void AcceptEquipment(WorkspaceAmmunitionPreviewRead preview, IOwnerContextLeaseAccessor owners,
            OwnerContextStamp expected, PersistedWorkspaceRecord record, WorkspaceStoredDocument saved)
        {
            if (disposed || disabled || thread != Environment.CurrentManagedThreadId || mutationOwnerIsCurrent is not null
                || readRecord is not null || calculation is not null || preview is not EquipmentCalculation equipment
                || expected.Owner != owner || saved.Id != id || saved.ContentRevision != saved.SavedRevision
                || saved.LocalHistory is not { } history || saved.LastUpdatedUtc.UtcDateTime != File.GetLastWriteTimeUtc(path))
                throw Refuse();
            incarnation = history.IncarnationId;
            slot = ReadContinuationSlotUnderLease(path);
            equipmentTimestamp = saved.LastUpdatedUtc;
            equipmentDigest = CharacterCreationFinalizationDigest.Compute(record, WorkspaceRecordJsonContext.Default.PersistedWorkspaceRecord);
            calculation = equipment.Take(store, owners, expected, id, path, equipmentTimestamp, equipmentDigest, slot);
        }

        private bool disabled;
        private bool disposed;

        internal CharacterCreationCompletionTransaction.CompletionArchiveDisplayObservation.Recovery? Bind(
            PersistedWorkspaceRecord record, WorkspaceDocument document, RetainedRuleSourceWorkspace? recovery,
            CancellationToken cancellationToken, bool requiresLegacyMigration = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (disposed || thread != Environment.CurrentManagedThreadId) throw Refuse();
            if (disabled) return null;
            // Bind the inner, separately decoded record as well as the outer
            // capture. This includes local history even when the file time is unchanged.
            if (equipmentDigest is not null && (equipmentTimestamp.UtcDateTime != File.GetLastWriteTimeUtc(path)
                || equipmentDigest != CharacterCreationFinalizationDigest.Compute(record,
                    WorkspaceRecordJsonContext.Default.PersistedWorkspaceRecord))) throw Refuse();
            if (requiresLegacyMigration || record.RecordSchemaVersion != RetainedWorkspaceRecordSchemaVersion
                || record.RetainedRuleSources is not { CurrentEnvironment: not null, PrivateClosureBinding: null } manifest
                || recovery is null || document.Format != WorkspaceDocumentFormat.NativeXml || document.RulesetId != "sr5"
                || store._retainedCharacterQueries is not ICompletionArchiveQueries { IsStatelessParser: true }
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
                || receipts[0]?.Receipt is not { CompletionAuthorityDigest: not null } receipt || receipt.WorkspaceId != id
                || document.AuxiliaryState.CharacterCreationFinalizationArchive is not
                    { State: not null, CompletionAuthority: { } authority }
                // Reviewed Apply can retain V3 authority without ordered skill
                // compensation. Both supported histories must use execution V4.
                || authority.Schema is not (CharacterCreationCompletionAuthority.SchemaV3 or CharacterCreationCompletionAuthority.SchemaV4)
                || authority.SelectedReplay is null
                || authority.Proposal.RuleSourceExecutionSchema != CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                || receipt.CompletionAuthorityDigest != authority.AuthorityDigest)
            {
                if (equipmentDigest is not null) throw Refuse();
                calculation?.Dispose();
                calculation = null;
                disabled = true;
                return null;
            }

            if (owner.NormalizedValue != manifest.OwnerId || manifest.WorkspaceId != id.Value
                || record.LocalHistory?.IncarnationId != manifest.IncarnationId
                || !PathComparer.Equals(store.TryGetPath(owner, id), path)) throw Refuse();
            if (mutationOwnerIsCurrent is not null)
            {
                if (!mutationOwnerIsCurrent()) throw Refuse();
            }
            else
            {
                // Both validators of a single target read must share the very
                // same record and recovery. No second read or write can borrow it.
                readRecord ??= record;
                readRecovery ??= recovery;
                if (!ReferenceEquals(readRecord, record) || !ReferenceEquals(readRecovery, recovery)) throw Refuse();
            }
            string? observedSlot = ReadContinuationSlotUnderLease(path);
            if (incarnation is null)
            {
                incarnation = manifest.IncarnationId;
                slot = observedSlot;
            }
            else if (incarnation != manifest.IncarnationId || slot != observedSlot) throw Refuse();

            calculation ??= new(store._retainedCharacterQueries!, owner, id);
            // The Application wrapper compares detached authority/receipt JSON,
            // recovered input bytes and freshly revalidated committed campaign
            // data before reading its detached, digest-checked projection.
            return calculation.Bind(recovery, authority, receipt, cancellationToken);
        }

        // The opening is still under the same owner and workspace leases. Only
        // detached calculation bytes can move, never a record, recovery or lease.
        internal void OfferToPlay(CurrentDisplayObservation6178 display, WorkspaceStoredDocument saved,
            PersistedWorkspaceRecord outerRecord)
        {
            if (disposed || disabled || mutationOwnerIsCurrent is not null || thread != Environment.CurrentManagedThreadId
                || calculation is not { HasProjection: true } ready || readRecord is null || readRecovery is null
                || saved.Id != id || incarnation is null || saved.LocalHistory?.IncarnationId != incarnation
                || saved.ContentRevision != saved.SavedRevision || saved.ContentRevision != readRecord.ContentRevision
                || readRecord.SavedRevision != saved.SavedRevision || slot != ReadContinuationSlotUnderLease(path)
                || saved.LastUpdatedUtc.UtcDateTime != File.GetLastWriteTimeUtc(path)) return;
            var metadata = WorkspaceRecordJsonContext.Default.PersistedWorkspaceRecord;
            string digest = CharacterCreationFinalizationDigest.Compute(readRecord, metadata);
            if (digest != CharacterCreationFinalizationDigest.Compute(outerRecord, metadata)) return;
            if (display.AcceptPlayCalculation(digest, slot, saved.LastUpdatedUtc, ready)) calculation = null;
        }

        private IOException Refuse()
        {
            Dispose();
            return new("Leased completion calculation changed.");
        }

        public void Dispose()
        {
            disposed = true;
            readRecord = null;
            readRecovery = null;
            calculation?.Dispose();
            calculation = null;
        }
    }
}
