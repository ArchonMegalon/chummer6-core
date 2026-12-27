using Chummer.Contracts.Characters;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Xml;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore : IWorkspaceWizardMutationStoreCapability, IWorkspaceWizardConditionMutationStoreCapability
{
    public WorkspaceWizardResult ObserveConditionCorrection(IOwnerContextAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, WorkspaceWizardRequest request, WorkspaceWizardCommand? command,
        bool preview, IRulesetWorkspaceCodecResolver codecs, CancellationToken cancellationToken)
        => request.Action is WorkspaceConditionCorrection
            ? ObserveWizard(owners, expected, lease, request, command, preview, cancellationToken, codecs)
            : WizardRefused();
    public WorkspaceWizardAdvancementCatalog ReadWizardAdvancement(IOwnerContextAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id, long revision, bool attributes, CancellationToken cancellationToken = default)
    {
        WorkspaceWizardAdvancementCatalog Failed(WorkspaceWizardOutcome outcome = WorkspaceWizardOutcome.Rejected)
            => new(outcome,id,revision,[],[],0,[],0,"The exact current advancement source is unavailable.");
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (!IsCurrentSaveOwner(owners,expected,lease) || TryGetPath(expected.Owner,id) is not { } path
                || !File.Exists(path) || !TrySecureExistingWorkspaceDirectory(expected.Owner, allowLegacyMigration:false)) return Failed();
            using var operation = AcquireWorkspaceOperation(expected.Owner, path, recoverStaleTempFiles: false,
                cancellationToken: cancellationToken);
            // Bind the validated private history before admitting this read. The
            // ordinary reader must still match the complete record; this avoids
            // evaluating the same retained rules again just to add that history.
            var read = ReadGearWorkspaceCoreUnderLease(expected.Owner, id, path, owners, lease, expected,
                deferFreeSpriteReadObservation: false, out _, out var environment,
                completeReadObservation: true, cancellationToken: cancellationToken);
            using var current = environment;
            if (!read.Success || read.Value is not { } saved || saved.ContentRevision != revision) return Failed();
            if (current is null) return Failed(IsCurrentSaveOwner(owners,expected,lease) ? WorkspaceWizardOutcome.Legacy : WorkspaceWizardOutcome.Rejected);
            if (saved.Document.Format != WorkspaceDocumentFormat.NativeXml) return Failed();
            var result = WorkspaceWizardTransaction.ReadAdvancement(saved,WizardSources(current,cancellationToken),attributes);
            current.ValidateReadObservation(); cancellationToken.ThrowIfCancellationRequested();
            return IsCurrentSaveOwner(owners,expected,lease) ? result : Failed();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException
            or ArgumentException or System.Xml.XmlException or OverflowException) { return Failed(); }
    }
    public WorkspaceWizardResult PreviewWizardMutation(IOwnerContextAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, WorkspaceWizardRequest request, CancellationToken cancellationToken = default)
        => ObserveWizard(owners, expected, lease, request, null, preview: true, cancellationToken);
    public WorkspaceWizardResult CommitWizardMutation(IOwnerContextAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, WorkspaceWizardCommand command, CancellationToken cancellationToken = default)
        => command is null ? WizardRefused() : ObserveWizard(owners, expected, lease, command.Request, command, preview: false, cancellationToken);
    public WorkspaceWizardResult LookupWizardMutation(IOwnerContextAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, WorkspaceWizardRequest request, CancellationToken cancellationToken = default)
        => ObserveWizard(owners, expected, lease, request, null, preview: false, cancellationToken);

    private WorkspaceWizardResult ObserveWizard(IOwnerContextAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, WorkspaceWizardRequest request, WorkspaceWizardCommand? command,
        bool preview, CancellationToken cancellationToken, IRulesetWorkspaceCodecResolver? unboundCodecs = null, WorkspaceDrugDoseLifecycle.Admission? admittedDose = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!WorkspaceWizardTransaction.Valid(request) || !IsCurrentSaveOwner(owners, expected, lease)) return WizardRefused();
        bool dispatched = false;
        try
        {
            request = WorkspaceWizardTransaction.Freeze(request);
            string? path = TryGetPath(expected.Owner, request.WorkspaceId);
            // Observation cannot create a foreign-owner migration lock, migrate a
            // legacy directory or discard interrupted owner-migration evidence.
            if (path is null || !File.Exists(path)
                || !TrySecureExistingWorkspaceDirectory(expected.Owner, allowLegacyMigration:false)) return WizardRefused();
            using var operation = AcquireWorkspaceOperation(expected.Owner, path, recoverStaleTempFiles: false,
                cancellationToken: cancellationToken);
            using var completionProjection = new LeasedCompletionProjection(this, owners, expected, lease, request.WorkspaceId, path);
            // Preparation is a read observation, never write authority. Bind the
            // complete record once; proposed-state admission and the live pair
            // immediately before publication remain mandatory below.
            var read = ReadGearWorkspaceCoreUnderLease(expected.Owner, request.WorkspaceId, path, owners, lease, expected,
                deferFreeSpriteReadObservation: false, out var ledger, out var environment,
                completeReadObservation: true, cancellationToken: cancellationToken,
                // The nested read still reopens the private archive and compares
                // every byte. Only this call can borrow the decoded current capture.
                lendCurrentRecoveryCapture: request.Action is WorkspaceConditionCorrection or WorkspaceRunContacts
                    or WorkspaceCalendarAdd, completionProjection: completionProjection);
            using var current = environment;
            if (!read.Success || read.Value is not { } saved || HasPendingGearEquipment(saved)) return WizardRefused();
            // Only a successfully admitted unbound observation can select the old
            // compatibility route. A retained refusal never authorizes that route.
            if (current is null)
            {
                if (WorkspaceDrugDoseLifecycle.IsAction(request.Action))
                    return ObserveUnboundDrugDose(owners, expected, lease, request, command, preview, admittedDose,
                        saved, path, ledger, cancellationToken, ref dispatched);
                if (request.Action is WorkspaceDrugDoseInspect)
                    return WizardRefused("Restore this runner's retained rules before reviewing a dose. No dose was consumed.");
                if (request.Action is WorkspaceConditionCorrection)
                    return CorrectUnboundCondition(owners, expected, lease, request, command, preview,
                        unboundCodecs, saved, path, ledger, cancellationToken, ref dispatched);
                return IsCurrentSaveOwner(owners,expected,lease) ? new(WorkspaceWizardOutcome.Legacy) : WizardRefused();
            }
            void CheckRead()
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (request.Action is WorkspaceRunContacts)
                    current.ValidateCompleteReadObservation(cancellationToken);
                else
                    current.ValidateReadObservation();
                if (!IsCurrentSaveOwner(owners, expected, lease)) throw new IOException("Wizard owner changed.");
            }
            var prior = WorkspaceWizardTransaction.Lookup(saved, expected.Owner.NormalizedValue, request);
            if (prior.Outcome != WorkspaceWizardOutcome.NotFound) { CheckRead(); return prior; }
            if (!preview && command is null) { CheckRead(); return prior; }
            if (saved.ContentRevision != request.ExpectedContentRevision || saved.SavedRevision != saved.ContentRevision)
                return WizardRefused("Save or reopen the exact reviewed runner revision before this action.");
            var original = ReadPrivateRecord(path);
            if (request.Action is not WorkspaceDrugDoseInspect && HasPendingNaturalRecoveryMutation(path, original))
                return WizardRefused("Resolve natural recovery before editing this runner.");
            string before = CharacterCreationFinalizationDigest.Compute(original);
            string? slot = ReadContinuationSlotUnderLease(path);
            string binding = WorkspaceWizardTransaction.Hash(new { before, slot, expected, request,
                current.Capture.IntegrityDigest, current.Execution.ExecutionProfile, current.Execution.ExecutionProfileFingerprint,
                Runtime = typeof(WorkspaceWizardTransaction).Module.ModuleVersionId });
            if (command is not null && command.BindingDigest != binding) return WizardRefused("The reviewed owner, source or character changed.");
            if (request.Action is WorkspaceDrugDoseInspect)
            {
                // A fabricated command cannot turn recipe evidence into apply
                // authority. This branch never calls Build or publishes a receipt.
                WorkspaceDrugDoseReviewProjector.TryReview(expected.Owner, saved, request,
                    WizardSources(current, cancellationToken), out var dose, out var reason);
                CheckRead();
                return new(dose?.CanApply == true ? WorkspaceWizardOutcome.Available : WorkspaceWizardOutcome.Rejected,
                    Error: dose?.CanApply == true ? null : reason) { DrugDose = dose };
            }
            if (request.Action is WorkspaceDrugDoseApply { TableRuling: not null } apply)
            {
                // Recompile from the current retained recipe for both preview and
                // commit. A client digest or confirmation never supplies effects.
                var inspect = request with { Action = new WorkspaceDrugDoseInspect(apply.TargetDrugId, apply.Time, apply.TableRuling) };
                if (!WorkspaceDrugDoseReviewProjector.TryReview(expected.Owner, saved, inspect,
                    WizardSources(current, cancellationToken), out var dose, out var reason)
                    || dose?.Plan is null || dose.ApplyRequest != request)
                    return WizardRefused(reason.Length == 0 ? "The reviewed dose or stable operation identity changed." : reason);
                admittedDose = WorkspaceDrugDoseLifecycle.AdmitResolvedPlan((IOwnerContextLeaseAccessor)owners,
                    expected, lease, saved, dose.Plan);
            }
            // Exact retained source bytes, never an ambient resolver or supplied settings.
            WorkspaceWizardReceipt receipt;
            CharacterConditionMonitorSection? condition = null;
            if (request.Action is WorkspaceConditionCorrection)
            {
                using var projection = completionProjection.Bind(current.Record, saved.Document, current.Recovery, cancellationToken);
                condition = CharacterCurrentConditionMonitorQuery.Project(saved, WizardSources(current, cancellationToken),
                    (ICharacterCreationRuleSourceRecovery?)projection ?? current.Recovery);
            }
            var replacement = admittedDose is not null
                ? WorkspaceDrugDoseLifecycle.BuildAdmitted((IOwnerContextLeaseAccessor)owners, expected, lease, saved, request, admittedDose, out receipt)
                : WorkspaceWizardTransaction.Build(saved, request, expected.Owner.NormalizedValue,
                WizardSources(current,cancellationToken), new XmlCharacterMetadataCommands(new CharacterFileService()),
                _retainedCharacterQueries!, out receipt,
                condition);
            var proposed = saved with { Document = replacement, ContentRevision = receipt.CommittedRevision,
                SavedRevision = receipt.CommittedRevision };
            // History validation belongs to the exact record. A with-expression
            // creates a new record, so validate its history before readmission.
            using (var projection = completionProjection.Bind(current.Record, proposed.Document, current.Recovery, cancellationToken))
                proposed = proposed.WithValidatedCreationReceiptHistory((ICharacterCreationRuleSourceRecovery?)projection ?? current.Recovery);
            // Reuse only reports issued for this transaction's unchanged inputs.
            // Calendar edits still check the reviewed week and source digest
            // above, then freshly admit the resulting document below.
            bool reuseFrozenEvaluation = request.Action is WorkspaceAttributeAdvance
                or WorkspaceConditionCorrection
                or WorkspaceRunContacts
                or WorkspaceCalendarAdd or WorkspaceCalendarEdit or WorkspaceCalendarDelete;
            var readmission = reuseFrozenEvaluation
                ? current.Execution.ReadmitProposedCurrentEnvironmentForTransaction(saved, current.Capture,
                    _retainedCharacterQueries!, proposed, cancellationToken)
                : current.Execution.ReadmitProposedCurrentEnvironment(saved, current.Capture,
                    _retainedCharacterQueries!, proposed, cancellationToken);
            if (readmission.AfterCapture is not { } capture || readmission.AfterExecution is not { } execution
                || readmission.Blockers.Count != 0) return WizardRefused("The resulting runner cannot be admitted by its retained rules.");
            CheckRead();
            if (preview) return new(WorkspaceWizardOutcome.Available, new(request, binding))
            {
                RunContacts = request.Action is WorkspaceRunContacts selection
                    ? CharacterRunContacts.Review(saved, selection) : null
            };
            using (var projection = completionProjection.Bind(current.Record, replacement, current.Recovery, cancellationToken))
                if (!IsValidAuxiliaryState(saved.Id, proposed.ContentRevision, replacement.AuxiliaryState,
                    (ICharacterCreationRuleSourceRecovery?)projection ?? current.Recovery)) return WizardRefused();
            var record = BuildPersistedRecord(replacement, proposed.ContentRevision, proposed.SavedRevision,
                saved.LocalHistory!, ledger, saved.DelegatedGmHistorySegmentStarts);
            current.RetainEditCapture(capture);
            var continuation = new WorkspaceContinuationSnapshot(expected.Owner.NormalizedValue,
                new(saved.Id, proposed.Document, proposed.LastUpdatedUtc, proposed.ContentRevision, proposed.SavedRevision), []);
            record = record with { RecordSchemaVersion = RetainedWorkspaceRecordSchemaVersion,
                RetainedRuleSources = current.Record.RetainedRuleSources! with {
                    References = current.Recovery.SnapshotReferences(),
                    CurrentEnvironment = WorkspacePrivateRuleSourceClosure.DescribeCurrentEnvironment(continuation,
                        capture, execution.ExecutionProfile, execution.ExecutionProfileFingerprint, []) } };
            void Fence()
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsCurrentSaveOwner(owners, expected, lease) || ReadContinuationSlotUnderLease(path) != slot)
                    throw new IOException("Wizard owner or continuation changed.");
                current.ValidateFinalFence(reuseFrozenEvaluation: reuseFrozenEvaluation, cancellationToken: cancellationToken,
                    expectedRecordDigest: before);
                bool afterUnchanged = reuseFrozenEvaluation
                    ? execution.RevalidateFrozenTransaction(proposed, capture, _retainedCharacterQueries!, cancellationToken)
                    : execution.Revalidate(proposed, capture, _retainedCharacterQueries!, cancellationToken);
                if (!afterUnchanged) throw new IOException("Wizard proposed current environment changed.");
            }
            using var admission = new WizardWriteAdmission(this, path, record, Fence, ownsPublication: true,
                observedOwner: expected, conditionBefore: request.Action is WorkspaceConditionCorrection
                    && saved.Document.RulesetId == RulesetDefaults.Sr5
                    && capture.IntegrityDigest != current.Capture.IntegrityDigest ? current.Recovery : null);
            dispatched = true;
            // The writer claims this exact already-admitted record once and owns
            // the mandatory live before/after fence immediately before publication.
            WriteRecordAtomically(path, record, WorkspaceWriteDisposition.ReplaceExisting,
                cancellation: cancellationToken, completionProjection: completionProjection);
            // Publication completed. Do not turn cancellation into permission to retry.
            return new(WorkspaceWizardOutcome.Applied, Receipt: receipt);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or System.Xml.XmlException or System.Text.Json.JsonException or OverflowException or OperationCanceledException)
        {
            if (!dispatched) return WizardRefused("The action was rejected before publication. Reopen the current review.");
        }
        // A writer exception may follow atomic publication. Read only, under the
        // same original owner authority; never call Commit again to find out.
        try
        {
            var recovered = ObserveWizard(owners, expected, lease, request, null, false, CancellationToken.None, unboundCodecs);
            if (recovered.Applied) return recovered;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException) { }
        return new(WorkspaceWizardOutcome.Unknown, Error: "The save result is unknown. Keep this operation identity and recover its receipt before another action.");
    }
    private WorkspaceWizardResult CorrectUnboundCondition(IOwnerContextAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, WorkspaceWizardRequest request, WorkspaceWizardCommand? command, bool preview,
        IRulesetWorkspaceCodecResolver? codecs, WorkspaceStoredDocument saved, string path,
        IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> ledger, CancellationToken token, ref bool dispatched)
    {
        // The caller already holds the workspace lease and has proved absence of
        // a retained environment. Never select this route after a retained refusal.
        if (codecs is null || saved.Document.RulesetId != "sr5" || !IsCurrentSaveOwner(owners, expected, lease))
            return WizardRefused();
        var prior = WorkspaceWizardTransaction.Lookup(saved, expected.Owner.NormalizedValue, request);
        if (prior.Outcome != WorkspaceWizardOutcome.NotFound || !preview && command is null) return prior;
        if (saved.ContentRevision != request.ExpectedContentRevision || saved.SavedRevision != saved.ContentRevision)
            return WizardRefused("Save or reopen the exact reviewed runner revision before this action.");
        var codec = codecs.Resolve(saved.Document.RulesetId);
        CharacterConditionMonitorSection ReadCondition(WorkspaceStoredDocument observation)
            => codec.ParseSection("conditionmonitor", observation) as CharacterConditionMonitorSection
                ?? throw new InvalidOperationException("Current condition authority is unavailable.");
        var monitor = ReadCondition(saved);
        var original = ReadPrivateRecord(path);
        if (HasPendingNaturalRecoveryMutation(path, original))
            return WizardRefused("Resolve natural recovery before editing this runner.");
        string before = CharacterCreationFinalizationDigest.Compute(original);
        string? slot = ReadContinuationSlotUnderLease(path);
        string binding = WorkspaceWizardTransaction.Hash(new { before, slot, expected, request, monitor,
            Runtime = typeof(WorkspaceWizardTransaction).Module.ModuleVersionId });
        if (command is not null && command.BindingDigest != binding) return WizardRefused("The reviewed condition authority changed.");
        var replacement = WorkspaceWizardTransaction.Build(saved, request, expected.Owner.NormalizedValue,
            null!, null, null, out var receipt, monitor);
        var proposed = saved with { Document = replacement, ContentRevision = receipt.CommittedRevision,
            SavedRevision = receipt.CommittedRevision };
        var after = ReadCondition(proposed);
        if (!IsValidAuxiliaryState(saved.Id, proposed.ContentRevision, replacement.AuxiliaryState)) return WizardRefused();
        void Fence()
        {
            token.ThrowIfCancellationRequested();
            if (!IsCurrentSaveOwner(owners, expected, lease) || ReadContinuationSlotUnderLease(path) != slot
                || CharacterCreationFinalizationDigest.Compute(ReadPrivateRecord(path)) != before
                || ReadCondition(saved) != monitor || ReadCondition(proposed) != after)
                throw new IOException("Condition owner, source or saved record changed.");
        }
        Fence();
        if (preview) return new(WorkspaceWizardOutcome.Available, new(request, binding));
        var record = BuildPersistedRecord(replacement, proposed.ContentRevision, proposed.SavedRevision,
            saved.LocalHistory!, ledger, saved.DelegatedGmHistorySegmentStarts);
        dispatched = true;
        WriteRecordAtomically(path, record, WorkspaceWriteDisposition.ReplaceExisting,
            beforeTargetReplace: Fence, cancellation: token);
        return new(WorkspaceWizardOutcome.Applied, Receipt: receipt);
    }

    private static WorkspaceWizardResult WizardRefused(string? error = null) => new(WorkspaceWizardOutcome.Rejected,
        Error: error ?? "The typed action is unavailable for this owner, source or runner.");

    private static ICharacterSourceDataResolver WizardSources(GearCurrentEnvironment current, CancellationToken token)
        => new WizardRetainedSources(current.Capture,current.Execution.ExecutionProfile,
            current.Execution.ExecutionProfileFingerprint,token);

    // The existing editors reproject both reviewed and staged XML. An ordinary
    // replay resolver deliberately accepts only its original character bytes.
    // Rebind through Core's existing closed-capture observation, never ambient
    // files or a new rule engine. This grants no write/admission authority: the
    // complete proposed record still passes ReadmitProposedCurrentEnvironment.
    private sealed class WizardRetainedSources(CharacterCreationRuleSourceCapture original,
        string profile, string fingerprint, CancellationToken token) : ICharacterSourceDataResolver
    {
        public ICharacterSourceDataContext? TryCreateContext(string characterXml)
        {
            token.ThrowIfCancellationRequested();
            var capture = original.MatchesOriginalCharacter(characterXml) ? original
                : original.RecaptureCurrentEnvironment(characterXml,profile,fingerprint,token);
            return capture?.CreateCurrentEnvironmentResolution(profile,fingerprint)?.Resolver.TryCreateContext(characterXml);
        }
    }

    [ThreadStatic] private static WizardWriteAdmission? _wizardWriteAdmission;
    private sealed class WizardWriteAdmission : IDisposable
    {
        private readonly WizardWriteAdmission? previous;
        private readonly string digest;
        private readonly Action fence;
        private bool claimed;
        private bool fenced;
        internal FileWorkspaceStore Store { get; }
        internal string Path { get; }
        internal bool OwnsPublication { get; }
        internal OwnerContextStamp? ObservedOwner { get; }
        internal RetainedRuleSourceWorkspace? ConditionBefore { get; }
        internal WizardWriteAdmission(FileWorkspaceStore store, string path, PersistedWorkspaceRecord record, Action fence,
            bool ownsPublication = false, OwnerContextStamp? observedOwner = null,
            RetainedRuleSourceWorkspace? conditionBefore = null)
        {
            Store = store; Path = System.IO.Path.GetFullPath(path); this.fence = fence;
            OwnsPublication = ownsPublication;
            ObservedOwner = observedOwner;
            ConditionBefore = conditionBefore;
            digest = CharacterCreationFinalizationDigest.Compute(record);
            previous = _wizardWriteAdmission; _wizardWriteAdmission = this;
        }
        internal void Claim(FileWorkspaceStore store, string path, PersistedWorkspaceRecord record,
            WorkspaceWriteDisposition disposition, bool hasCallback)
        {
            if (!OwnsPublication || claimed || !ReferenceEquals(Store, store) || !PathComparer.Equals(Path, System.IO.Path.GetFullPath(path))
                || disposition != WorkspaceWriteDisposition.ReplaceExisting || hasCallback)
                throw new IOException("Wizard publication was not claimed exactly once.");
            ValidateRecord(record);
            claimed = true;
        }
        private void ValidateRecord(PersistedWorkspaceRecord record)
        {
            if (CharacterCreationFinalizationDigest.Compute(record) != digest) throw new IOException("Wizard record changed.");
        }
        // Existing metadata publication keeps its original callback/fence protocol.
        internal void Validate(PersistedWorkspaceRecord record)
        {
            if (OwnsPublication) throw new IOException("Wizard publication requires its claimed final fence.");
            ValidateRecord(record);
            fence();
        }
        internal void ValidateClaimedPreparation(FileWorkspaceStore store, string path, PersistedWorkspaceRecord record)
        {
            if (!claimed || fenced || !ReferenceEquals(Store, store)
                || !PathComparer.Equals(Path, System.IO.Path.GetFullPath(path)))
                throw new IOException("Wizard publication does not own this preparation.");
            ValidateRecord(record);
        }
        internal void ValidateFinalFence(PersistedWorkspaceRecord record)
        {
            ValidateClaimedPreparation(Store, Path, record);
            fenced = true;
            fence();
        }
        public void Dispose() => _wizardWriteAdmission = previous;
    }
    private WizardWriteAdmission? WizardAdmissionFor(string path) => _wizardWriteAdmission is { } admission
        && ReferenceEquals(admission.Store,this) && PathComparer.Equals(admission.Path,System.IO.Path.GetFullPath(path)) ? admission : null;
}
