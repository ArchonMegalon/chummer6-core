using Chummer.Application.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Workspaces;

public enum WorkspaceLocalAdoptionCandidateKind { ReviewRequired, FrozenRulesUnsupported }

/// <summary>Display metadata and a store-issued refusal, never adoption authority.</summary>
public sealed record WorkspaceLocalAdoptionCandidate(
    WorkspaceListItem Runner, WorkspaceLocalAdoptionCandidateKind Kind);

/// <summary>
/// Installation-local adoption listing under the actual linked account's lease.
/// No document, retained source, receipt or mutation authority is returned.
/// A ReviewRequired row must still pass WorkspaceLocalAdoptionService.Review.
/// </summary>
public interface IWorkspaceLocalAdoptionReadCapability
{
    CommandResult<IReadOnlyList<WorkspaceLocalAdoptionCandidate>> ListLocalAdoptionCandidates(
        IOwnerContextAccessor owners, OwnerContextStamp expectedOwner, IOwnerContextLease ownerLease,
        CancellationToken cancellationToken = default);
}
