using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public sealed partial class CharacterCreationFoundationService
{
    // Preserve the source's dormant RES tuple in the choice preview. This does
    // not activate RES; the Centaur talent/attribute planners refuse activation.
    private static bool IsDormantCentaurRange10691(CharacterCreationMetatypeOptionProjection option,
        CharacterCreationMetatypeAttributeProjection attribute)
        => option.OptionId == CharacterCreationCentaurNaturalWeapon10680.MetatypeId
            && option.Label == "Centaur" && option.Category == "Metasapient" && option.MetatypeIdentity is null
            && attribute is { AttributeId: "RES", Minimum: 1, Maximum: 6, AugmentedMaximum: 0 };
}
