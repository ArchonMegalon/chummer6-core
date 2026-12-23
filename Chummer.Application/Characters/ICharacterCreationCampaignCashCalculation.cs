using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public interface ICharacterCreationCampaignCashCalculation
{
    CharacterCreationFoundationResult<CharacterCreationStartingCashComputation> PrepareStartingCashWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationCampaignExecutionContext campaign,
        CancellationToken cancellationToken = default);

    CharacterCreationFoundationResult<CharacterCreationStartingNuyenSource> CompleteStartingCashWithCampaign(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId workspaceId,
        CharacterCreationStartingCashComputation computation, CharacterCreationCampaignExecutionContext campaign,
        CancellationToken cancellationToken = default);
}
