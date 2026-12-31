using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Rulesets.Sr6;

public sealed class Sr6PlayService(IWorkspaceStore store, IOwnerContextAccessor ownerContext) : ISr6PlayService
{
    public Sr6PlayResult Review(OwnerContextStamp owner, CharacterWorkspaceId workspaceId)
        => WithOwner(owner, () =>
        {
            if (!CharacterAfterRunSettlementServiceIntegrity.IsValidWorkspaceId(workspaceId))
                return Unavailable("sr6_play_workspace_invalid");
            if (store is not ISr6PlayAtomicCommitCapability atomic)
                return Unavailable("sr6_play_atomic_commit_unavailable");
            var read = Read(owner.Owner, workspaceId);
            return read.Success && read.Value is { } saved
                ? Sr6PlayRules.Review(saved, owner.Owner, atomic.Sr6PlayRuntimeDigest)
                : ReadFailure(read);
        });

    public Sr6PlayResult Apply(OwnerContextStamp owner, Sr6PlayCommand command)
        => WithCommand(owner, command, frozen =>
        {
            var prior = LookupCore(owner.Owner, frozen);
            if (prior.Outcome != Sr6PlayOutcome.NotFound) return prior;
            if (store is not ISr6PlayAtomicCommitCapability atomic)
                return Unavailable("sr6_play_atomic_commit_unavailable");
            try
            {
                return atomic.CommitSr6Play(owner.Owner, frozen);
            }
            catch (Exception exception) when (IsStoreFailure(exception))
            {
                // A failed return can follow a successful replacement. Only read
                // back the original operation, never construct another command.
                var recovered = LookupCore(owner.Owner, frozen);
                return recovered.Outcome == Sr6PlayOutcome.NotFound
                    ? Unavailable("sr6_play_commit_unknown") : recovered;
            }
        });

    public Sr6PlayResult Lookup(OwnerContextStamp owner, Sr6PlayCommand command)
        => WithCommand(owner, command, frozen => LookupCore(owner.Owner, frozen));

    private Sr6PlayResult LookupCore(OwnerScope owner, Sr6PlayCommand frozen)
    {
        var read = Read(owner, frozen.Review.WorkspaceId);
        return read.Success && read.Value is { } saved ? Sr6PlayIntegrity.Lookup(saved, frozen) : ReadFailure(read);
    }

    private WorkspaceStoreReadResult Read(OwnerScope owner, CharacterWorkspaceId id)
        => owner.IsLocalSingleUser ? store.Get(id) : store.Get(owner, id);

    private static Sr6PlayResult ReadFailure(WorkspaceStoreReadResult read) => read.Outcome switch
    {
        WorkspaceOperationOutcome.Missing => new(Sr6PlayOutcome.Missing),
        WorkspaceOperationOutcome.Corrupt => new(Sr6PlayOutcome.Corrupt),
        _ => Unavailable("sr6_play_workspace_unavailable")
    };

    private Sr6PlayResult WithCommand(OwnerContextStamp owner, Sr6PlayCommand command, Func<Sr6PlayCommand, Sr6PlayResult> action)
        => WithOwner(owner, () =>
            Sr6PlayIntegrity.TryFreezeCommand(command, out var frozen) && frozen.Review.OwnerId == owner.Owner.NormalizedValue
                ? action(frozen)
                : new(Sr6PlayOutcome.Conflict, Error: "sr6_play_command_invalid"));

    private Sr6PlayResult WithOwner(OwnerContextStamp expected, Func<Sr6PlayResult> action)
    {
        if (!expected.IsValid || ownerContext is not IOwnerContextLeaseAccessor accessor
            || !accessor.TryAcquire(expected, out var lease))
            return Unavailable("sr6_play_owner_unavailable");
        using (lease)
        {
            try { return action(); }
            catch (Exception exception) when (IsStoreFailure(exception))
            { return Unavailable("sr6_play_workspace_unavailable"); }
        }
    }

    private static bool IsStoreFailure(Exception error)
        => error is IOException or UnauthorizedAccessException or InvalidOperationException;

    private static Sr6PlayResult Unavailable(string error) => new(Sr6PlayOutcome.Unavailable, Error: error);
}
