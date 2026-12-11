using System.Xml.Linq;
using Chummer.Application.Characters;

namespace Chummer.Application.Workspaces.TypedWizard;

internal static partial class CareerAttributeAdvanceEditorProjector
{
    private static XElement? CentaurAttributeEffects10691(XElement root, XElement settings,
        ICharacterSourceDataContext? source, XElement? improvements, bool requireSavedTotalValueMatch)
    {
        if (improvements is null
            || !CharacterCareerMagicEvaluator.TryGetBiologicalAttributeEnable10724(root, settings, source, requireSavedTotalValueMatch, out var marker))
            return improvements;
        // The actual biological graph proves this exact zero-valued enable
        // marker. Keep the original graph in rawRuleState and remove the marker
        // only from the local numerical projection; it grants no rating.
        return new XElement("improvements", improvements.Elements().Where(effect => effect != marker));
    }
}
