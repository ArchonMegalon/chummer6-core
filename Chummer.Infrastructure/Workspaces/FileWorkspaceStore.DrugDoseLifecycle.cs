using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Workspaces;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    // In-process Core owner seam. Admission is never a request/command field.
    // There is deliberately no stock/custom pharmacology provider registered.
    internal WorkspaceWizardResult ObserveAdmittedDrugDose(IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, WorkspaceWizardRequest request,
        WorkspaceWizardCommand? command, bool preview, WorkspaceDrugDoseLifecycle.Admission admission,
        CancellationToken cancellationToken = default)
        => request.Action is WorkspaceDrugDoseApply
            ? ObserveWizard(owners, expected, lease, request, command, preview, cancellationToken,
                admittedDose: admission) : WizardRefused();

    private WorkspaceWizardResult ObserveUnboundDrugDose(IOwnerContextAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, WorkspaceWizardRequest request,
        WorkspaceWizardCommand? command, bool preview, WorkspaceDrugDoseLifecycle.Admission? admission,
        WorkspaceStoredDocument saved, string path, IReadOnlyList<DelegatedGmCharacterEditLedgerEntry> ledger,
        CancellationToken token, ref bool dispatched)
    {
        // Only reached after a successful unbound read, never after refusal to
        // admit retained sources. A trusted rule owner supplies the plan for
        // this reusable primitive; ordinary Apply remains explicitly blocked.
        var prior = WorkspaceDrugDoseLifecycle.Lookup(saved, expected.Owner, request);
        if (prior.Outcome != WorkspaceWizardOutcome.NotFound || !preview && command is null) return prior;
        if (request.Action is WorkspaceDrugDoseApply && admission is null)
            return WizardRefused(WorkspaceDrugDoseLifecycle.MissingAuthority);
        string before = CharacterCreationFinalizationDigest.Compute(ReadPrivateRecord(path));
        string? slot = ReadContinuationSlotUnderLease(path);
        string binding = WorkspaceWizardTransaction.Hash(new { before, slot, expected,
            Request = WorkspaceDrugDoseLifecycle.RequestDigest(request),
            Runtime = typeof(WorkspaceDrugDoseLifecycle).Module.ModuleVersionId });
        if (command is not null && command.BindingDigest != binding)
            return WizardRefused("The reviewed dose, clock, owner or runner changed.");
        WorkspaceWizardReceipt receipt;
        var replacement = admission is null
            ? WorkspaceDrugDoseLifecycle.Build(saved, request, expected.Owner, out receipt)
            : WorkspaceDrugDoseLifecycle.BuildAdmitted((IOwnerContextLeaseAccessor)owners, expected, lease,
                saved, request, admission, out receipt);
        var proposed = saved with { Document = replacement, ContentRevision = receipt.CommittedRevision,
            SavedRevision = receipt.CommittedRevision };
        if (!IsValidAuxiliaryState(saved.Id, proposed.ContentRevision, replacement.AuxiliaryState)
            || !WorkspaceDrugDoseLifecycle.IsValidState(proposed, expected.Owner)) return WizardRefused();
        void Fence()
        {
            token.ThrowIfCancellationRequested();
            if (!IsCurrentSaveOwner(owners, expected, lease) || ReadContinuationSlotUnderLease(path) != slot
                || CharacterCreationFinalizationDigest.Compute(ReadPrivateRecord(path)) != before)
                throw new IOException("Dose owner, clock or saved runner changed.");
        }
        Fence();
        if (preview) return new(WorkspaceWizardOutcome.Available, new(request, binding));
        var record = BuildPersistedRecord(replacement, proposed.ContentRevision, proposed.SavedRevision,
            saved.LocalHistory!, ledger, saved.DelegatedGmHistorySegmentStarts);
        using var write = new WizardWriteAdmission(this, path, record, Fence,
            ownsPublication: true, observedOwner: expected);
        dispatched = true;
        WriteRecordAtomically(path, record, WorkspaceWriteDisposition.ReplaceExisting, cancellation: token);
        return new(WorkspaceWizardOutcome.Applied, Receipt: receipt);
    }
}
