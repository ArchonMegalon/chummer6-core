using Chummer.Contracts.Characters;
namespace Chummer.Application.Characters;
public static partial class CharacterCurrentRuleEnvironmentConsumers
{
    internal static IReadOnlyList<CharacterCareerSkillGroupAdvanceInput>? ReadCurrentSkillGroupInputs6494(
        CharacterCurrentRuleEnvironmentContext current, CharacterCurrentRuleCatalogValidation catalog,
        ICharacterSourceDataContext source, CancellationToken cancellationToken)
        => ReadCareerSkills1949(current, catalog, source, cancellationToken)?.GroupInputs;
}
