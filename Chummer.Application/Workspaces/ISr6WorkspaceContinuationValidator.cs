using Chummer.Contracts.Owners;

namespace Chummer.Application.Workspaces;

/// <summary>Current SR6 authority for an ordinary finalized portable continuation.</summary>
public interface ISr6WorkspaceContinuationValidator
{
    /// <summary>
    /// Re-evaluates an owner-admitted candidate without granting local receipt replay.
    /// Successful validation returns a SHA256 observation of the candidate and current
    /// rule authority for comparison when validation is repeated before publication.
    /// Failure leaves <paramref name="authorityDigest"/> null.
    /// </summary>
    bool TryValidate(WorkspaceStoredDocument candidate, OwnerScope owner, out string? authorityDigest);
}
