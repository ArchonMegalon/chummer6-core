using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Purchase = Chummer.Application.Characters.CharacterCareerCustomDrugPurchaseTransaction;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    private static void CustomDrugOwner(IOwnerContextLeaseAccessor owners, IOwnerContextLease lease)
    {
        if (!lease.Stamp.IsValid || owners.Capture() != lease.Stamp) throw new IOException("custom_drug_owner_changed");
    }
    private string CustomDrugCurrentBinding(string path, IOwnerContextLease lease)
        => Purchase.Hash(CharacterCreationFinalizationDigest.Compute(new {
            Runtime = CareerCustomDrugPurchaseRuntimeDigest, Owner = lease.Stamp,
            Record = CharacterCreationFinalizationDigest.Compute(ReadPrivateRecord(path)),
            Slot = ReadContinuationSlotUnderLease(path), UpdatedUtc = File.GetLastWriteTimeUtc(path) }));

    private WorkspaceStoreReadResult ReadCustomDrugUnderLease(string path, CharacterWorkspaceId id,
        IOwnerContextLeaseAccessor owners, IOwnerContextLease lease,
        out IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> ledger, out GearCurrentEnvironment? current,
        CancellationToken cancellationToken = default)
    {
        current = null; ledger = []; CustomDrugOwner(owners, lease);
        var record = ReadPrivateRecord(path);
        if (!TryMaterializeRecord(record, out _, out _, out _, out bool migration) || migration
            || record.RetainedRuleSources is { CurrentEnvironment: null }) return UnavailableRead();
        // The catalog, preview and commit preparation bind the complete private record for
        // this synchronous read. Proposed-state and final publication checks run separately.
        return ReadGearWorkspaceCoreUnderLease(lease.Stamp.Owner, id, path, owners, lease, lease.Stamp,
            deferFreeSpriteReadObservation: false, out ledger, out current,
            completeReadObservation: true, cancellationToken: cancellationToken);
    }
    private ICharacterSourceDataResolver CustomDrugSources(GearCurrentEnvironment? current, ICharacterSourceDataResolver ordinary)
        => current is null ? ordinary : current.Capture.CreateCurrentEnvironmentResolution(
            current.Execution.ExecutionProfile, current.Execution.ExecutionProfileFingerprint)?.Resolver
                ?? throw new IOException("custom_drug_current_source_unavailable");
    private void ObserveCustomDrug(string path, string binding, IOwnerContextLeaseAccessor owners,
        IOwnerContextLease lease, GearCurrentEnvironment? current)
    {
        current?.ValidateFreeSpriteReadObservation(); CustomDrugOwner(owners, lease);
        if (CustomDrugCurrentBinding(path, lease) != binding) throw new IOException("custom_drug_current_binding_changed");
    }

    internal CharacterCareerCustomDrugPurchaseCatalogResult QueryCurrentCareerCustomDrugPurchase(IOwnerContextLeaseAccessor owners,
        IOwnerContextLease lease, ICharacterSourceDataResolver sources, ICharacterCareerCustomDrugPurchaseComponentValidator validator, CharacterCareerCustomDrugPurchaseCatalogQuery query)
    {
        if (query is null || !CharacterAfterRunSettlementServiceIntegrity.IsValidWorkspaceId(query.WorkspaceId))
            return new(CharacterCareerCustomDrugPurchaseOutcome.Conflict, null, null, ["custom_drug_catalog_query_invalid"]);
        try
        {
            CustomDrugOwner(owners, lease);
            string? path = TryGetPath(lease.Stamp.Owner, query.WorkspaceId);
            if (path is null || !File.Exists(path)) return new(CharacterCareerCustomDrugPurchaseOutcome.Missing, null, null, []);
            using var operation = AcquireWorkspaceOperation(lease.Stamp.Owner, path, recoverStaleTempFiles: false);
            string binding = CustomDrugCurrentBinding(path, lease);
            var read = ReadCustomDrugUnderLease(path, query.WorkspaceId, owners, lease, out _, out var environment);
            using var current = environment;
            if (!CareerCustomDrugPurchaseGuardsInstalled || !read.Success || read.Value is not { } saved
                || !Purchase.IsValidHistory(saved) || HasPendingGearEquipment(saved))
                return new(CharacterCareerCustomDrugPurchaseOutcome.Unavailable, null, null, ["custom_drug_workspace_unavailable"]);
            if (saved.ContentRevision != query.ExpectedWorkspaceRevision)
                return new(CharacterCareerCustomDrugPurchaseOutcome.Conflict, null, saved.ContentRevision, ["custom_drug_catalog_revision_conflict"]);
            var resolver = CustomDrugSources(current, sources);
            using var scope = (resolver as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
            if (!Purchase.TryReadCatalog(lease.Stamp.Owner, saved, scope ?? resolver, validator, binding, out var catalog, out string error))
                return new(CharacterCareerCustomDrugPurchaseOutcome.Unavailable, null, saved.ContentRevision, [error]);
            ObserveCustomDrug(path, binding, owners, lease, current);
            return new(CharacterCareerCustomDrugPurchaseOutcome.Available, catalog, saved.ContentRevision, []);
        }
        catch (Exception ex) when (CustomDrugExpected(ex))
        { return new(CharacterCareerCustomDrugPurchaseOutcome.Unavailable, null, null, ["custom_drug_current_catalog_unavailable"]); }
    }

    internal CharacterCareerCustomDrugPurchasePreviewResult PreviewCurrentCareerCustomDrugPurchase(IOwnerContextLeaseAccessor owners,
        IOwnerContextLease lease, ICharacterSourceDataResolver sources, ICharacterCareerCustomDrugPurchaseComponentValidator validator, CharacterCareerCustomDrugPurchaseRequest request,
        CharacterCareerCustomDrugPurchaseCatalogSelection? selection)
    {
        if (!Purchase.IsValidRequest(request)) return new(CharacterCareerCustomDrugPurchaseOutcome.Conflict, Error: "custom_drug_request_invalid");
        try
        {
            CustomDrugOwner(owners, lease);
            string? path = TryGetPath(lease.Stamp.Owner, request.WorkspaceId);
            if (path is null || !File.Exists(path)) return new(CharacterCareerCustomDrugPurchaseOutcome.Missing);
            using var operation = AcquireWorkspaceOperation(lease.Stamp.Owner, path, recoverStaleTempFiles: false);
            string binding = CustomDrugCurrentBinding(path, lease);
            var read = ReadCustomDrugUnderLease(path, request.WorkspaceId, owners, lease, out _, out var environment);
            using var current = environment;
            if (!CareerCustomDrugPurchaseGuardsInstalled || !read.Success || read.Value is not { } saved
                || !Purchase.IsValidHistory(saved) || HasPendingGearEquipment(saved))
                return new(CharacterCareerCustomDrugPurchaseOutcome.Unavailable, Error: "custom_drug_workspace_unavailable");
            if (saved.Document.AuxiliaryState.CharacterCareerCustomDrugPurchaseReceipts?.Any(r => r.Command.Request.OperationId == request.OperationId) == true)
                return new(CharacterCareerCustomDrugPurchaseOutcome.IdempotencyConflict);
            var resolver = CustomDrugSources(current, sources);
            using var scope = (resolver as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
            if (!Purchase.TryRead(lease.Stamp.Owner, saved, request.TargetDrugId, scope ?? resolver, validator, binding, out var snapshot, out string error))
                return new(CharacterCareerCustomDrugPurchaseOutcome.Unavailable, Error: error);
            if (selection is not null && (selection.TargetDrugId != request.TargetDrugId || selection.Binding != snapshot!.Binding))
                return new(CharacterCareerCustomDrugPurchaseOutcome.Conflict, Error: "custom_drug_catalog_selection_stale");
            if (!Purchase.TryPreview(snapshot!, request, out var preview, out error))
                return new(CharacterCareerCustomDrugPurchaseOutcome.Unavailable, Error: error);
            if (!Purchase.TryBuild(lease.Stamp.Owner, saved, snapshot!, preview!.Command with { ExplicitlyConfirmed = true }, out var document, out var receipt))
                return new(CharacterCareerCustomDrugPurchaseOutcome.Unavailable, Error: "custom_drug_purchase_unavailable");
            if (current is not null)
            {
                var after = saved with { Document = document!, ContentRevision = receipt!.CommittedWorkspaceRevision, SavedRevision = receipt.CommittedWorkspaceRevision };
                var admission = current.Execution.ReadmitProposedCurrentEnvironment(saved, current.Capture, _retainedCharacterQueries!, after);
                if (admission.AfterCapture is null || admission.AfterExecution is null || admission.Blockers.Count != 0)
                    return new(CharacterCareerCustomDrugPurchaseOutcome.Unavailable, Error: "custom_drug_proposed_environment_unavailable");
            }
            ObserveCustomDrug(path, binding, owners, lease, current);
            return new(CharacterCareerCustomDrugPurchaseOutcome.Available, preview, saved.ContentRevision);
        }
        catch (Exception ex) when (CustomDrugExpected(ex))
        { return new(CharacterCareerCustomDrugPurchaseOutcome.Unavailable, Error: "custom_drug_current_preview_unavailable"); }
    }

    // History lookup never requires replaying the purchase or reopening a now-missing source.
    private CharacterCareerCustomDrugPurchaseResult LookupCustomDrugUnderLease(string path, IOwnerContextLease lease,
        CharacterWorkspaceId id, Guid operation, string digest)
    {
        var record = ReadPrivateRecord(path);
        if (!TryMaterializeRecord(record, out var document, out long revision, out long savedRevision, out bool migration)
            || migration || record.LocalHistory is not { } local || !local.IsValid(revision))
            return new(CharacterCareerCustomDrugPurchaseOutcome.Corrupt, Error: "custom_drug_history_invalid");
        var saved = new WorkspaceStoredDocument(id, document, revision, savedRevision,
            new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero)) { LocalHistory = local };
        return Purchase.Lookup(lease.Stamp.Owner, saved, operation, digest);
    }
    internal CharacterCareerCustomDrugPurchaseResult LookupCurrentCareerCustomDrugPurchase(IOwnerContextLeaseAccessor owners,
        IOwnerContextLease lease, CharacterWorkspaceId id, Guid operationId, string digest)
    {
        if (!CharacterAfterRunSettlementServiceIntegrity.IsValidWorkspaceId(id) || operationId == Guid.Empty || !Purchase.IsDigest(digest))
            return new(CharacterCareerCustomDrugPurchaseOutcome.Conflict);
        try
        {
            CustomDrugOwner(owners, lease);
            string? path = TryGetPath(lease.Stamp.Owner, id);
            if (path is null || !File.Exists(path)) return new(CharacterCareerCustomDrugPurchaseOutcome.Missing);
            using var operation = AcquireWorkspaceOperation(lease.Stamp.Owner, path, recoverStaleTempFiles: false);
            var result = LookupCustomDrugUnderLease(path, lease, id, operationId, digest);
            CustomDrugOwner(owners, lease); return result;
        }
        catch (Exception ex) when (CustomDrugExpected(ex))
        { return new(CharacterCareerCustomDrugPurchaseOutcome.Unavailable, Error: "custom_drug_receipt_observation_unavailable"); }
    }

    internal CharacterCareerCustomDrugPurchaseResult CommitCurrentCareerCustomDrugPurchase(IOwnerContextLeaseAccessor owners,
        IOwnerContextLease lease, ICharacterSourceDataResolver sources, ICharacterCareerCustomDrugPurchaseComponentValidator validator, CharacterCareerCustomDrugPurchaseCommand command, CancellationToken token)
    {
        if (!Purchase.IsConfirmedCommand(command) || command.Binding.OwnerId != lease.Stamp.Owner.NormalizedValue)
            return new(CharacterCareerCustomDrugPurchaseOutcome.Conflict, Error: "custom_drug_confirmation_invalid");
        bool published = false;
        CharacterCareerCustomDrugPurchaseResult result;
        try { result = PublishCurrentCustomDrug(owners, lease, sources, validator, command, token, out published); }
        catch (Exception ex) when (CustomDrugExpected(ex)) { result = new(CharacterCareerCustomDrugPurchaseOutcome.UnknownOutcome); }
        if (result.Outcome is not (CharacterCareerCustomDrugPurchaseOutcome.Applied or CharacterCareerCustomDrugPurchaseOutcome.UnknownOutcome)) return result;
        var recovered = LookupCurrentCareerCustomDrugPurchase(owners, lease, command.Request.WorkspaceId, command.Request.OperationId, Purchase.CommandDigest(command));
        return recovered.Outcome == CharacterCareerCustomDrugPurchaseOutcome.Replayed
            ? recovered with { Outcome = published ? CharacterCareerCustomDrugPurchaseOutcome.Applied : CharacterCareerCustomDrugPurchaseOutcome.Replayed }
            : new(CharacterCareerCustomDrugPurchaseOutcome.UnknownOutcome, Error: "custom_drug_commit_not_observed");
    }
    private CharacterCareerCustomDrugPurchaseResult PublishCurrentCustomDrug(IOwnerContextLeaseAccessor owners,
        IOwnerContextLease lease, ICharacterSourceDataResolver sources, ICharacterCareerCustomDrugPurchaseComponentValidator validator, CharacterCareerCustomDrugPurchaseCommand command,
        CancellationToken token, out bool published)
    {
        published = false; CustomDrugOwner(owners, lease);
        string? path = TryGetPath(lease.Stamp.Owner, command.Request.WorkspaceId);
        if (path is null || !File.Exists(path)) return new(CharacterCareerCustomDrugPurchaseOutcome.Missing);
        using var operation = AcquireWorkspaceOperation(lease.Stamp.Owner, path, recoverStaleTempFiles: false);
        var prior = LookupCustomDrugUnderLease(path, lease, command.Request.WorkspaceId, command.Request.OperationId, Purchase.CommandDigest(command));
        CustomDrugOwner(owners, lease);
        if (prior.Outcome != CharacterCareerCustomDrugPurchaseOutcome.NotFound) return prior;
        if (token.IsCancellationRequested) return new(CharacterCareerCustomDrugPurchaseOutcome.Canceled);
        string binding = CustomDrugCurrentBinding(path, lease);
        if (command.Binding.RuntimeDigest != binding) return new(CharacterCareerCustomDrugPurchaseOutcome.Conflict, Error: "custom_drug_current_binding_conflict");
        var read = ReadCustomDrugUnderLease(path, command.Request.WorkspaceId, owners, lease, out var ledger, out var environment, token);
        using var current = environment;
        if (!CareerCustomDrugPurchaseGuardsInstalled || !read.Success || read.Value is not { } saved || HasPendingGearEquipment(saved))
            return new(CharacterCareerCustomDrugPurchaseOutcome.Unavailable, Error: "custom_drug_workspace_unavailable");
        var resolver = CustomDrugSources(current, sources);
        using var scope = (resolver as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
        resolver = scope ?? resolver;
        if (!Purchase.TryRead(lease.Stamp.Owner, saved, command.Request.TargetDrugId, resolver, validator, binding, out var snapshot, out _)
            || !Purchase.TryBuild(lease.Stamp.Owner, saved, snapshot!, command, out var document, out var receipt))
            return new(CharacterCareerCustomDrugPurchaseOutcome.Conflict, Error: "custom_drug_binding_conflict");
        // The generic transition guard forbids changing this dedicated ledger.
        // TryBuild has source-admitted the exact append; keep every sibling exact
        // and validate the complete resulting auxiliary shape under this lease.
        if (!IsValidAuxiliaryState(saved.Id, receipt!.CommittedWorkspaceRevision, document!.AuxiliaryState, current?.Recovery)
            || !CharacterCareerGearEquipmentTransaction.Same(saved.Document.AuxiliaryState,
                document.AuxiliaryState with { CharacterCareerCustomDrugPurchaseReceipts = saved.Document.AuxiliaryState.CharacterCareerCustomDrugPurchaseReceipts }))
            return new(CharacterCareerCustomDrugPurchaseOutcome.Corrupt, Error: "custom_drug_auxiliary_transition_invalid");
        var after = saved with { Document = document, ContentRevision = receipt.CommittedWorkspaceRevision, SavedRevision = receipt.CommittedWorkspaceRevision };
        var record = BuildPersistedRecord(document, after.ContentRevision, after.SavedRevision, saved.LocalHistory!, ledger, saved.DelegatedGmHistorySegmentStarts);
        CharacterCurrentRuleEnvironmentReadmissionResult? readmission = null;
        if (current is not null)
        {
            readmission = current.Execution.ReadmitProposedCurrentEnvironment(saved, current.Capture, _retainedCharacterQueries!, after, token);
            if (readmission.AfterCapture is not { } capture || readmission.AfterExecution is not { } execution || readmission.Blockers.Count != 0)
                return new(CharacterCareerCustomDrugPurchaseOutcome.Unavailable, Error: "custom_drug_proposed_environment_unavailable");
            current.Recovery.RetainAdmittedCapture(new(capture, _retainedCharacterQueries!), capture.IntegrityDigest);
            var continuation = new WorkspaceContinuationSnapshot(lease.Stamp.Owner.NormalizedValue,
                new(saved.Id, document, after.LastUpdatedUtc, after.ContentRevision, after.SavedRevision), []);
            record = record with { RecordSchemaVersion = RetainedWorkspaceRecordSchemaVersion,
                RetainedRuleSources = current.Record.RetainedRuleSources! with { References = current.Recovery.SnapshotReferences(),
                    CurrentEnvironment = WorkspacePrivateRuleSourceClosure.DescribeCurrentEnvironment(continuation,
                        capture, execution.ExecutionProfile, execution.ExecutionProfileFingerprint, []) } };
        }
        using var admission = new PurchaseWriteAdmission(this, path, record, current, after, readmission);
        WriteRecordAtomically(path, record, WorkspaceWriteDisposition.ReplaceExisting, beforeTargetReplace: () => {
            token.ThrowIfCancellationRequested(); CustomDrugOwner(owners, lease);
            if (CustomDrugCurrentBinding(path, lease) != binding
                || !Purchase.IsSourceCurrent(lease.Stamp.Owner, saved, resolver, validator, command.Request.TargetDrugId, command.Binding, binding)) throw new IOException("custom_drug_source_changed");
            admission.ValidateFinalFence(record);
        });
        published = true; return new(CharacterCareerCustomDrugPurchaseOutcome.Applied);
    }

    private static bool CustomDrugExpected(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidOperationException
        or ArgumentException or FormatException or OverflowException or System.Xml.XmlException or OperationCanceledException;
}
