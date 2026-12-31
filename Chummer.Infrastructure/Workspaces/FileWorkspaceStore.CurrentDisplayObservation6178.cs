using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Infrastructure.Xml;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    // Scoped to this store and the actual session lease by reference. Publication
    // is synchronous and one-way. No read can look up an earlier calculation here.
    private sealed record PlayOpening(CurrentDisplayObservation6178 Display, IOwnerContextLeaseAccessor Owners,
        OwnerContextStamp Expected, CharacterWorkspaceId Id, int Thread);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<IOwnerContextLease, PlayOpening> playOpenings =
        new(ReferenceEqualityComparer.Instance);

    private CurrentDisplayObservation6178? OpeningForPlay(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id)
        => playOpenings.TryGetValue(lease, out var opening) && opening.Thread == Environment.CurrentManagedThreadId
            && ReferenceEquals(opening.Owners, owners) && opening.Expected == expected && opening.Id == id
            && expected.Owner == NormalizeCurrentDisplayStorageOwner(expected.Owner)
            ? opening.Display : null;

    public IWorkspaceCurrentDisplayObservation? BeginCurrentDisplayObservation(
        IOwnerContextAccessor owners, OwnerContextStamp expectedOwner, CharacterWorkspaceId id,
        IRulesetWorkspaceCodecResolver unboundCodecs)
        => _retainedCharacterQueries is XmlCharacterFileQueries { HasImmutableEvaluationQueries2764: true }
            ? new CurrentDisplayObservation6178(this, owners, expectedOwner, id, unboundCodecs)
            : null;

    public IWorkspaceStartupDisplayObservation? BeginWorkspaceRefreshObservation(
        IOwnerContextAccessor owners, OwnerContextStamp expectedOwner,
        IRulesetWorkspaceCodecResolver unboundCodecs, CharacterWorkspaceId id)
        => _retainedCharacterQueries is XmlCharacterFileQueries { HasImmutableEvaluationQueries2764: true }
            ? new StartupDisplayObservation8159(this, owners, expectedOwner, unboundCodecs,
                id, selectedWorkspaceFirst: true)
            : null;

    public IWorkspaceStartupDisplayObservation? BeginStartupDisplayObservation(
        IOwnerContextAccessor owners, OwnerContextStamp expectedOwner,
        IRulesetWorkspaceCodecResolver unboundCodecs, CharacterWorkspaceId? preferredId = null)
        => _retainedCharacterQueries is XmlCharacterFileQueries { HasImmutableEvaluationQueries2764: true }
            ? new StartupDisplayObservation8159(this, owners, expectedOwner, unboundCodecs, preferredId)
            : null;

    // This object is owned by one chooser invocation, never a store/global/TTL
    // cache. Only display reads can receive it. The existing CurrentReadEvaluation
    // also binds the exact character, environment, pure queries and retained archive.
    private sealed class CurrentDisplayObservation6178(
        FileWorkspaceStore store, IOwnerContextAccessor owners, OwnerContextStamp expectedOwner,
        CharacterWorkspaceId id, IRulesetWorkspaceCodecResolver codecs) : IWorkspaceCurrentDisplayObservation,
        IWorkspaceCurrentConditionMonitorObservation, IWorkspaceCurrentWeaponsObservation,
        IWorkspacePlayEquipmentObservation
    {
        private readonly object gate = new();
        private bool retired;
        private bool denialRecorded;
        private int reads;
        private string? recordDigest;
        private string? continuation;
        private DateTimeOffset timestamp;
        private PrivateCurrentRuleEnvironmentAdmission.CurrentReadEvaluation? evaluation;
        private CharacterCreationCompletionTransaction.CompletionArchiveDisplayObservation? completionArchive;
        private const int MaximumReadsPerEvaluation = 128;
        private bool openingPlay, playEquipment;

        public bool ObservePlayOpening(IOwnerContextLeaseAccessor openingOwners, OwnerContextStamp expected,
            IOwnerContextLease lease, CharacterWorkspaceId workspace, Func<bool> project, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(project);
            lock (gate)
            {
                if (retired || openingPlay || playEquipment || reads != 0 || expected != expectedOwner
                    || !ReferenceEquals(owners, openingOwners) || id != workspace
                    || !IsCurrentDisplayOwner(owners, expected, lease))
                {
                    Retire();
                    return false;
                }

                // Only this synchronous session read can offer its detached calculation.
                // Neither the lease nor the registration may survive the callback.
                openingPlay = true;
                var opening = new PlayOpening(this, openingOwners, expected, id, Environment.CurrentManagedThreadId);
                bool registered = store.playOpenings.TryAdd(lease, opening);
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!registered || !project() || retired || !IsCurrentDisplayOwner(owners, expected, lease))
                    {
                        Retire();
                        return false;
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    playEquipment = true;
                    return true;
                }
                catch { Retire(); throw; }
                finally
                {
                    if (registered) store.playOpenings.TryRemove(lease, out _);
                    openingPlay = false;
                }
            }
        }

        internal bool AcceptPlayCalculation(string digest, string? slot, DateTimeOffset savedAt,
            CharacterCreationCompletionTransaction.CompletionArchiveDisplayObservation calculation)
        {
            if (!Monitor.IsEntered(gate) || !openingPlay || retired || recordDigest is not null
                || completionArchive is not null || !calculation.HasProjection) return false;
            recordDigest = digest;
            continuation = slot;
            timestamp = savedAt;
            completionArchive = calculation;
            return true;
        }

        internal PrivateCurrentRuleEnvironmentAdmission.CurrentReadEvaluation? BindRecord(
            string record, string? slot, WorkspaceDocumentSnapshot snapshot,
            WorkspaceCurrentRuleEnvironmentBinding? environment, ICharacterFileQueries? queries)
        {
            // Called synchronously under gate and the actual owner/workspace leases.
            if (retired || snapshot.Id != id) throw WorkspacePrivateRuleSourceClosure.Rejected();
            if (recordDigest is null)
            {
                recordDigest = record;
                continuation = slot;
                timestamp = snapshot.LastUpdatedUtc;
            }
            else if (recordDigest != record || continuation != slot || timestamp != snapshot.LastUpdatedUtc)
            {
                Retire();
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            }
            if (evaluation is null && environment is not null && queries is not null)
                evaluation = new(expectedOwner.Owner.NormalizedValue, snapshot, environment, queries, record);
            evaluation?.ValidateRecord(expectedOwner.Owner.NormalizedValue, id, record);
            return evaluation;
        }

        internal void RetainDecodedCaptures(RetainedRuleSourceWorkspace? recovery)
        {
            // Called only after this read's final source, owner and exact record fences.
            // The evaluation owns the detached loan, including renewal and retirement.
            if (retired) throw WorkspacePrivateRuleSourceClosure.Rejected();
            if (evaluation is { ConditionLoan: null } read)
                recovery?.LendDisplayCapturesTo(read);
        }

        internal CharacterCreationCompletionTransaction.CompletionArchiveDisplayObservation.Recovery? BindCompletionArchive(
            OwnerScope owner, PersistedWorkspaceRecord record, WorkspaceDocument document,
            RetainedRuleSourceWorkspace? recovery, bool requiresLegacyMigration, CancellationToken cancellationToken)
        {
            // BindRecord ran under this observation's gate and the live leases.
            // This call's independently read record must still be that same record.
            // Each admission/validation borrows a new wrapper; only the detached
            // archive calculation survives between uses, never a history proof.
            if (retired || owner != NormalizeCurrentDisplayStorageOwner(expectedOwner.Owner) || recordDigest is null
                || recordDigest != CharacterCreationFinalizationDigest.Compute(record,
                    WorkspaceRecordJsonContext.Default.PersistedWorkspaceRecord))
            {
                Retire();
                throw WorkspacePrivateRuleSourceClosure.Rejected();
            }
            if (requiresLegacyMigration || record.RecordSchemaVersion != RetainedWorkspaceRecordSchemaVersion
                || record.RetainedRuleSources is null || recovery is null || document.State.RulesetId != "sr5"
                || store._retainedCharacterQueries is not { } queries
                || queries is not ICompletionArchiveQueries { IsStatelessParser: true }
                || document.AuxiliaryState is not
                {
                    CharacterCreationFoundationDraft: null, CharacterCreationPrerequisiteDraft: null,
                    CharacterCreationAttributesDraft: null, CharacterCreationSkillsDraft: null,
                    CharacterCreationMagicResonanceDraft: null, CharacterCreationQualitiesDraft: null,
                    CharacterCreationResourcesDraft: null, CharacterCreationGearDraft: null,
                    CharacterCreationContactsDraft: null, CharacterCreationLifestylesDraft: null,
                    CharacterCreationLoadoutDraft: null, CharacterCreationAugmentationDraft: null,
                    CharacterCreationCompletionDrafts: null or { Count: 0 }
                }
                || document.AuxiliaryState.CharacterCreationFinalizationReceipts is not { Count: 1 } receipts
                || receipts[0]?.Receipt is not { } receipt
                || document.AuxiliaryState.CharacterCreationFinalizationArchive is not
                    { State: not null, CompletionAuthority: { } authority }
                || authority.Schema is not (CharacterCreationCompletionAuthority.SchemaV3
                    or CharacterCreationCompletionAuthority.SchemaV4)
                || authority.SelectedReplay is null || authority.Proposal.RuleSourceExecutionSchema is null)
            {
                completionArchive?.Dispose();
                return null;
            }
            completionArchive ??= new(queries, owner, id);
            return completionArchive.Bind(recovery, authority, receipt, cancellationToken);
        }

        public CommandResult<WorkspaceDocumentSnapshot> GetWorkspace(
            IOwnerContextLease ownerLease, CancellationToken cancellationToken = default)
            => Read(ownerLease, new(DisplayPart.Workspace), cancellationToken);

        public CommandResult<WorkspaceOverviewProjection> GetOverview(
            IOwnerContextLease ownerLease, CancellationToken cancellationToken = default)
        {
            var projection = new DisplayRead(DisplayPart.Overview);
            var result = Read(ownerLease, projection, cancellationToken);
            return result.Success && projection.Overview is { } overview
                ? new(true, overview, null, WorkspaceOperationOutcome.Success)
                : new(false, null, result.Error, result.Outcome);
        }

        public bool SupportsConditionMonitor => true;

        public CommandResult<CharacterConditionMonitorSection> GetConditionMonitor(
            IOwnerContextLease lease, CancellationToken cancellationToken = default)
        {
            var projection = new DisplayRead(DisplayPart.ConditionMonitor);
            var result = Read(lease, projection, cancellationToken);
            return result.Success && projection.ConditionMonitor is { } monitor
                ? new(true, monitor, null, WorkspaceOperationOutcome.Success)
                : new(false, null, result.Error, result.Outcome);
        }

        public bool SupportsWeapons => true;

        public CommandResult<CharacterWeaponsSection> GetWeapons(
            IOwnerContextLease lease, CancellationToken cancellationToken = default)
        {
            var projection = new DisplayRead(DisplayPart.Weapons);
            var result = Read(lease, projection, cancellationToken);
            return result.Success && projection.Weapons is { } weapons
                ? new(true, weapons, null, WorkspaceOperationOutcome.Success)
                : new(false, null, result.Error, result.Outcome);
        }

        public CommandResult<WorkspaceWeaponsSnapshot> GetWeaponsSnapshot(
            IOwnerContextLease lease, CancellationToken cancellationToken = default)
            => WeaponsSnapshot(lease, cancellationToken, false, out _);

        public CommandResult<WorkspaceWeaponsSnapshot> GetWeaponsForPreview(IOwnerContextLease lease,
            out WorkspaceAmmunitionPreviewRead? next, CancellationToken cancellationToken = default)
            => WeaponsSnapshot(lease, cancellationToken, true, out next);

        private CommandResult<WorkspaceWeaponsSnapshot> WeaponsSnapshot(IOwnerContextLease lease,
            CancellationToken cancellationToken, bool offerPreview, out WorkspaceAmmunitionPreviewRead? next)
        {
            var projection = new DisplayRead(DisplayPart.Weapons);
            var result = Read(lease, projection, cancellationToken, true, offerPreview, out next);
            return result.Success && result.Value is { } snapshot && projection.Weapons is { } weapons
                ? new(true, new(snapshot, weapons), null, WorkspaceOperationOutcome.Success)
                : new(false, null, result.Error, result.Outcome);
        }

        internal CommandResult<WorkspaceDocumentSnapshot> GetRosterRow8159(IOwnerContextLease ownerLease,
            CancellationToken cancellationToken, out WorkspaceListItem? row)
        {
            var projection = new DisplayRead(DisplayPart.Roster);
            var result = Read(ownerLease, projection, cancellationToken);
            row = result.Success ? projection.RosterItem : null;
            return result;
        }

        private CommandResult<WorkspaceDocumentSnapshot> Read(IOwnerContextLease ownerLease,
            DisplayRead projection, CancellationToken cancellationToken)
            => Read(ownerLease, projection, cancellationToken, false, false, out _);

        private CommandResult<WorkspaceDocumentSnapshot> Read(IOwnerContextLease ownerLease, DisplayRead projection,
            CancellationToken cancellationToken, bool equipmentSnapshot, bool offerPreview, out WorkspaceAmmunitionPreviewRead? next)
        {
            next = null;
            lock (gate)
            {
                if (openingPlay || playEquipment && (!equipmentSnapshot || reads != 0)) Retire();
                if (retired)
                {
                    RecordDenial(RecoveryPhase.DisplayObservationRetired);
                    return new(false, null, WorkspaceDisplayRefusal.ObservationEnded, WorkspaceOperationOutcome.Unavailable);
                }
                try
                {
                    // Bound the immutable calculations' lifetime, not the number of live
                    // display requests. Renew BEFORE any failed read, preserving the original
                    // owner, id, digest, continuation and timestamp. The next store read
                    // reacquires both leases and admits live sources; BindRecord still rejects
                    // changed inputs. A refused or disposed observation can never renew.
                    if (reads == MaximumReadsPerEvaluation)
                    {
                        evaluation?.Dispose();
                        evaluation = null;
                        completionArchive?.Dispose();
                        completionArchive = null;
                        reads = 0;
                    }
                    ++reads;
                    var result = store.ReadCurrentDisplay(owners, expectedOwner, ownerLease, id, codecs,
                        projection, cancellationToken, observation: this);
                    if (!result.Success || result.Value is null || result.Outcome != WorkspaceOperationOutcome.Success
                        || !projection.HasRequestedValue)
                    {
                        // Inner refusals already record their first cutoff. Only an incomplete
                        // successful projection is an unmeasured cutoff here.
                        if (result.Success && !denialRecorded)
                        {
                            RecordDenial(RecoveryPhase.DisplayObservationProjection);
                            // Diagnose only these already-returned outputs, before clearing them.
                            // Fixed companion codes use the existing opt-in bounded denial stream.
                            if (result.Value is null)
                                RecoveryPhaseMeasurement.RecordDenial(RecoveryPhase.DisplayProjectionSnapshotMissing);
                            if (result.Outcome != WorkspaceOperationOutcome.Success)
                                RecoveryPhaseMeasurement.RecordDenial(RecoveryPhase.DisplayProjectionOutcomeUnsuccessful);
                            if (projection.Part == DisplayPart.Overview && projection.Overview is null)
                                RecoveryPhaseMeasurement.RecordDenial(RecoveryPhase.DisplayProjectionOverviewMissing);
                            if (projection.Part == DisplayPart.Roster && projection.RosterItem is null)
                                RecoveryPhaseMeasurement.RecordDenial(RecoveryPhase.DisplayProjectionRosterMissing);
                            if (projection.Part == DisplayPart.ConditionMonitor && projection.ConditionMonitor is null)
                                RecoveryPhaseMeasurement.RecordDenial(RecoveryPhase.DisplayProjectionConditionMissing);
                            if (projection.Part == DisplayPart.Weapons && projection.Weapons is null)
                                RecoveryPhaseMeasurement.RecordDenial(RecoveryPhase.DisplayProjectionWeaponsMissing);
                        }
                        else denialRecorded = true;
                        Retire();
                        return result.Success
                            ? new(false, null, WorkspaceDisplayRefusal.IncompleteProjection, WorkspaceOperationOutcome.Unavailable)
                            : result;
                    }
                    // Move only the detached calculation. Retire still destroys the
                    // equipment observation and its evaluation before we return.
                    if (offerPreview && playEquipment && !retired && reads == 1 && projection.Weapons is not null
                        && recordDigest is not null && completionArchive is { HasProjection: true } ready
                        && owners is IOwnerContextLeaseAccessor accessor && result.Value.LastUpdatedUtc == timestamp
                        && store.TryGetPath(expectedOwner.Owner, id) is { } path)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        next = new EquipmentCalculation(store, accessor, expectedOwner, id, path, recordDigest,
                            continuation, timestamp, ready);
                        completionArchive = null;
                    }
                    return result;
                }
                catch (OperationCanceledException) { Retire(); throw; }
                catch { RecordDenial(RecoveryPhase.DisplayObservationException); Retire(); throw; }
                finally { if (playEquipment) Retire(); }
            }
        }

        private void RecordDenial(RecoveryPhase phase)
        {
            if (denialRecorded) return;
            denialRecorded = true;
            RecoveryPhaseMeasurement.RecordDenial(phase);
        }

        private void Retire()
        {
            retired = true;
            evaluation?.Dispose();
            evaluation = null;
            completionArchive?.Dispose();
            completionArchive = null;
        }

        public void Dispose()
        {
            lock (gate) Retire();
        }
    }
    // One startup/refresh invocation owns at most one workspace evaluation.
    // Startup uses the first live roster admission. Explicit refresh may instead
    // start with its selected workspace's live display read. Other workspaces
    // retain the ordinary closed read path.
    private sealed class StartupDisplayObservation8159(
        FileWorkspaceStore store, IOwnerContextAccessor owners, OwnerContextStamp expectedOwner,
        IRulesetWorkspaceCodecResolver codecs, CharacterWorkspaceId? preferredId,
        bool selectedWorkspaceFirst = false)
        : IWorkspaceStartupDisplayObservation
    {
        private readonly object gate = new();
        private bool retired;
        private int rosterReads;
        // Construction admits no data: the first borrowed read must bind the
        // actual record, owner, continuation and source through ReadCurrentDisplay.
        // Startup keeps its existing first-successful-roster semantics.
        private CharacterWorkspaceId? selectedId = selectedWorkspaceFirst ? preferredId : null;
        private CurrentDisplayObservation6178? selected = selectedWorkspaceFirst && preferredId is { } id
            ? new CurrentDisplayObservation6178(store, owners, expectedOwner, id, codecs) : null;
        private const int MaximumRosterReads = 8;

        public CommandResult<IReadOnlyList<WorkspaceListItem>> ListWorkspaces(
            IOwnerContextLease ownerLease, int? maxCount = null, CancellationToken cancellationToken = default)
        {
            lock (gate)
            {
                try
                {
                    RequireActive();
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++rosterReads > MaximumRosterReads)
                        throw new InvalidOperationException("The startup display observation read limit was reached.");
                    var result = store.ListCurrentDisplayWorkspaces8159(owners, expectedOwner, ownerLease,
                        codecs, maxCount, cancellationToken, this);
                    if (!result.Success || result.Value is null || result.Outcome != WorkspaceOperationOutcome.Success)
                        Retire();
                    else RequireActive();
                    return result;
                }
                catch { Retire(); throw; }
            }
        }

        internal CommandResult<WorkspaceDocumentSnapshot> ReadRosterRow(
            CharacterWorkspaceId id, IOwnerContextLease ownerLease,
            CancellationToken cancellationToken, out WorkspaceListItem? row)
        {
            lock (gate)
            {
                RequireActive();
                // A first-successful-row candidate is not yet the selection.
                // Report unknown until the existing selected/preferred input is known.
                var diagnosticSelection = selectedId ?? preferredId;
                using var rosterTiming = StartupActivities8910.StartActivity(diagnosticSelection is null
                    ? "roster-selection-unknown-read" : diagnosticSelection == id
                        ? "roster-selected-read" : "roster-non-selected-read");
                if (selected is not null && selectedId != id
                    || selected is null && preferredId is { } preferred && preferred != id)
                    return store.ReadCurrentRosterRow(owners, expectedOwner, ownerLease, id, codecs,
                        cancellationToken, out row);

                var candidate = selected ?? new CurrentDisplayObservation6178(store, owners, expectedOwner, id, codecs);
                try
                {
                    var result = candidate.GetRosterRow8159(ownerLease, cancellationToken, out row);
                    if (result.Success && result.Value is not null && row is not null
                        && result.Outcome == WorkspaceOperationOutcome.Success)
                    {
                        selected = candidate;
                        selectedId = id;
                    }
                    else if (selected is not null)
                        Retire();
                    else
                    {
                        // No shared result has been issued. Preserve the roster's
                        // existing exclusion of an unreadable row, without retrying
                        // it or retaining its failed candidate as another authority.
                        candidate.Dispose();
                    }
                    return result;
                }
                catch { candidate.Dispose(); Retire(); throw; }
            }
        }

        public IWorkspaceCurrentDisplayObservation? BorrowWorkspace(CharacterWorkspaceId id)
        {
            lock (gate)
            {
                RequireActive();
                return selected is not null && selectedId == id ? new BorrowedDisplay(this) : null;
            }
        }

        private CommandResult<WorkspaceDocumentSnapshot> ReadWorkspace(
            IOwnerContextLease ownerLease, CancellationToken cancellationToken)
        {
            lock (gate)
            {
                try
                {
                    RequireActive();
                    var result = selected!.GetWorkspace(ownerLease, cancellationToken);
                    if (!result.Success || result.Value is null || result.Outcome != WorkspaceOperationOutcome.Success)
                        Retire();
                    return result;
                }
                catch { Retire(); throw; }
            }
        }

        private CommandResult<WorkspaceOverviewProjection> ReadOverview(
            IOwnerContextLease ownerLease, CancellationToken cancellationToken)
        {
            lock (gate)
            {
                try
                {
                    RequireActive();
                    var result = selected!.GetOverview(ownerLease, cancellationToken);
                    if (!result.Success || result.Value is null || result.Outcome != WorkspaceOperationOutcome.Success)
                        Retire();
                    return result;
                }
                catch { Retire(); throw; }
            }
        }

        private sealed class BorrowedDisplay(StartupDisplayObservation8159 parent) : IWorkspaceCurrentDisplayObservation
        {
            private int retired;

            public CommandResult<WorkspaceDocumentSnapshot> GetWorkspace(
                IOwnerContextLease ownerLease, CancellationToken cancellationToken = default)
            {
                RequireActive();
                return parent.ReadWorkspace(ownerLease, cancellationToken);
            }

            public CommandResult<WorkspaceOverviewProjection> GetOverview(
                IOwnerContextLease ownerLease, CancellationToken cancellationToken = default)
            {
                RequireActive();
                return parent.ReadOverview(ownerLease, cancellationToken);
            }

            private void RequireActive()
            {
                if (Volatile.Read(ref retired) != 0)
                    throw new InvalidOperationException("The borrowed display observation has ended.");
            }

            // End only this borrowed view. The startup owner keeps its bounded
            // evaluation for the final fresh roster read, then disposes the root.
            public void Dispose() => Interlocked.Exchange(ref retired, 1);
        }

        private void RequireActive()
        {
            if (retired) throw new InvalidOperationException("The startup display observation has ended.");
        }

        private void Retire()
        {
            retired = true;
            selected?.Dispose();
            selected = null;
        }

        public void Dispose()
        {
            lock (gate) Retire();
        }
    }

}
