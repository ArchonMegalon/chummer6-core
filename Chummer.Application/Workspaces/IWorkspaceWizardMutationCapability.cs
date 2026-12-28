using Chummer.Application.Owners;
using Chummer.Contracts.Workspaces;
namespace Chummer.Application.Workspaces;

public interface IWorkspaceWizardMutationCapability
{
    Chummer.Contracts.Characters.CharacterRunContactsReadResult ReadWizardRunContacts(IOwnerContextAccessor owners,
        OwnerContextStamp expectedOwner, IOwnerContextLease lease, CharacterWorkspaceId id, long revision,
        CancellationToken cancellationToken = default)
        => new(WorkspaceWizardOutcome.Rejected, Error: "Run contact preparation is unavailable.");
    WorkspaceWizardAdvancementCatalog ReadWizardAdvancement(IOwnerContextAccessor owners, OwnerContextStamp expectedOwner,
        IOwnerContextLease lease, CharacterWorkspaceId id, long revision, bool attributes, CancellationToken cancellationToken = default);
    WorkspaceWizardResult PreviewWizardMutation(IOwnerContextAccessor owners, OwnerContextStamp expectedOwner,
        IOwnerContextLease lease, WorkspaceWizardRequest request, CancellationToken cancellationToken = default);
    WorkspaceWizardResult CommitWizardMutation(IOwnerContextAccessor owners, OwnerContextStamp expectedOwner,
        IOwnerContextLease lease, WorkspaceWizardCommand command, CancellationToken cancellationToken = default);
    WorkspaceWizardResult LookupWizardMutation(IOwnerContextAccessor owners, OwnerContextStamp expectedOwner,
        IOwnerContextLease lease, WorkspaceWizardRequest request, CancellationToken cancellationToken = default);
}
// The service delegates only closed commands; no replacement or mutation callback.
public interface IWorkspaceWizardMutationStoreCapability : IWorkspaceWizardMutationCapability { }

// Optional, synchronous, single-use pair. Keep the original command and dispose
// the pair when review is abandoned. No workspace lock spans these two calls.
public interface IWorkspaceConditionPreviewCapability
{
    IWorkspaceConditionPreview? BeginConditionPreview(IOwnerContextAccessor owners, OwnerContextStamp owner,
        IOwnerContextLease lease, WorkspaceWizardRequest request, CancellationToken cancellationToken = default);
}

public interface IWorkspaceConditionPreview : IDisposable
{
    WorkspaceWizardResult Preview(CancellationToken cancellationToken = default);
    WorkspaceWizardResult Commit(WorkspaceWizardCommand command, CancellationToken cancellationToken = default);
}

// Only this closed action can use the ordinary saved-workspace codec under the
// store's owner/record lease. Other unbound wizard actions keep their own routes.
public interface IWorkspaceWizardConditionMutationStoreCapability
{
    IWorkspaceConditionPreview? BeginConditionPreview(IOwnerContextAccessor owners, OwnerContextStamp owner,
        IOwnerContextLease lease, WorkspaceWizardRequest request, IRulesetWorkspaceCodecResolver codecs,
        CancellationToken cancellationToken = default) => null;

    WorkspaceWizardResult ObserveConditionCorrection(IOwnerContextAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, WorkspaceWizardRequest request, WorkspaceWizardCommand? command,
        bool preview, IRulesetWorkspaceCodecResolver codecs, CancellationToken cancellationToken);
}
