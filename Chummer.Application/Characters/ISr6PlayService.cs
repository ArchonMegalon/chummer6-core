using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public interface ISr6PlayService
{
    Sr6PlayResult Review(OwnerContextStamp owner, CharacterWorkspaceId workspaceId);
    Sr6PlayResult Apply(OwnerContextStamp owner, Sr6PlayCommand command);
    Sr6PlayResult Lookup(OwnerContextStamp owner, Sr6PlayCommand command);
}

public interface ISr6PlayAtomicCommitCapability
{
    string Sr6PlayRuntimeDigest { get; }
    Sr6PlayResult CommitSr6Play(OwnerScope owner, Sr6PlayCommand command);
}
