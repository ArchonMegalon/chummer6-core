using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal static partial class CharacterCreationLifeModuleMetatypeWritePlanner
{
    private static bool TryCentaur10691(ICharacterSourceDataContext context, string seed,
        CharacterCreationMetatypeOptionProjection metatype, IReadOnlyList<CharacterCreationTalentQualitySource> sources,
        out CharacterCreationCentaurBiologyPlan10691? plan, out XElement? contribution)
    {
        contribution = null;
        if (!CharacterCreationCentaurBiology10691.TryBuild(context, seed, out plan) || plan is null
            || metatype.OptionId != plan.NaturalWeapon.Centaur.Metatype.OptionId
            || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(
                metatype with { IsEnabled = false, Blockers = [CharacterCreationMetatypeCatalogBlockers.SpecialSemanticsUnsupported] },
                plan.NaturalWeapon.Centaur.Metatype)
            || sources.Count != plan.QualitySources.Count) return false;
        for (int index = 0; index < sources.Count; index++)
            if (sources[index].SourceId != plan.QualitySources[index].SourceId.ToString("D")
                || !XNode.DeepEquals(XElement.Parse(sources[index].CanonicalSourceXml), XElement.Parse(plan.QualitySources[index].SourceXml)))
                return false;
        return CharacterCreationCentaurBiology10691.TryConsume(context, seed, plan, out contribution);
    }
}
