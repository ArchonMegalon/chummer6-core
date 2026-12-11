using System.Xml.Linq;
using Chummer.Contracts.Characters;
namespace Chummer.Application.Characters;

// Shared dispatch only; each species retains its own exact source and owner grammar.
public static class CharacterCreationBiologicalMetatype10724
{
    public static bool IsSupported(string? id) => id is CharacterCreationCentaurNaturalWeapon10680.MetatypeId
        or CharacterCreationSasquatch10724.MetatypeId;
    internal static bool HasInnateMagic(CharacterCreationLifeModuleMetatypeWritePlan racial)
        => CharacterCreationCentaurBiology10691.HasInnateMagic(racial) || CharacterCreationSasquatch10724.HasInnateMagic(racial);
    public static bool ValidateQuality(CharacterCreationMetatypeOptionProjection metatype, CharacterCreationTalentQualitySource source)
        => metatype.OptionId == CharacterCreationSasquatch10724.MetatypeId
            ? CharacterCreationSasquatch10724.ValidateQuality(metatype, source) : CharacterCreationCentaurBiology10691.ValidateQuality(metatype, source);
    internal static bool TryReadCurrent(XElement character, ICharacterSourceDataContext context, out XElement? contribution)
        => character.Element("metatypeid")?.Value == CharacterCreationSasquatch10724.MetatypeId
            ? CharacterCreationSasquatch10724.TryReadCurrent(character, context, out contribution)
            : CharacterCreationCentaurBiology10691.TryReadCurrent(character, context, out contribution);
    internal static void CheckRestrictions(CharacterCreationMetatypeOptionProjection metatype, CharacterCreationTalentQualitySource source,
        XElement other, IReadOnlyList<XElement> qualities, IReadOnlySet<string> flags)
    {
        if (metatype.OptionId != CharacterCreationSasquatch10724.MetatypeId)
            CharacterCreationCentaurBiology10691.CheckRestrictions(metatype, source, other, qualities, flags);
        else
        {
            if (!ValidateQuality(metatype, source)) throw new InvalidDataException("Unbound Sasquatch racial requirement.");
            CharacterCreationAwakenedLegacyProjector.CheckRestrictions(XElement.Parse(source.CanonicalSourceXml), other, qualities, flags);
        }
    }
}
