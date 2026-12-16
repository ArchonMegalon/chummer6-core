using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public interface ICharacterCareerSkillGroupAdvanceService
{
    CharacterCareerSkillGroupQuoteResult Quote(
        CharacterCareerSkillGroupQuoteRequest request);

    /// <summary>Preview the saved groups in request order. No purchase is authorized by this read.</summary>
    IReadOnlyList<CharacterCareerSkillGroupQuoteResult> QuoteGroups(
        CharacterWorkspaceId workspaceId, IReadOnlyList<CharacterCareerSkillGroupIdentity> identities,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return identities.Select(identity => Quote(new(workspaceId, identity), token)).ToArray();
    }

    CharacterCareerSkillGroupAdvanceResult Advance(
        CharacterCareerSkillGroupAdvanceCommand command);
    CharacterCareerSkillGroupQuoteResult Quote(CharacterCareerSkillGroupQuoteRequest request, CancellationToken token)
        => Quote(request);
    CharacterCareerSkillGroupAdvanceResult Advance(CharacterCareerSkillGroupAdvanceCommand command, CancellationToken token)
        => Advance(command);
    // Recovery never dispatches an advance. Older services must fail closed.
    CharacterCareerSkillGroupAdvanceResult Lookup(CharacterCareerSkillGroupAdvanceCommand command, CancellationToken token = default)
        => throw new NotSupportedException("Read-only skill-group recovery is unavailable.");
}
