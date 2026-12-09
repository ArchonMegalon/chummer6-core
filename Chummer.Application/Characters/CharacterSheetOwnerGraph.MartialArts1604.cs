using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    // Owning an art permits later technique acquisition. This slice consumes only
    // the source-validated art inventory; techniques and numerical effects still
    // require their own sheet consumers and must not disappear from calculation.
    private void ReadSavedMartialArts1604()
    {
        var container = Node(root, "martialarts");
        if (container?.HasElements != true) return;
        Need(context is ICharacterCareerMartialAcquisitionSourceContext
            && CharacterCareerMartialAcquisitionTransaction.TryProjectCurrentMartialEffects2438(root, context, out var calculation)
            && XNode.DeepEquals(Node(root, "improvements"), Node(calculation, "improvements")),
            "martial-sheet-effects-unconsumed", "martialarts");
        var sources = (ICharacterCareerMartialAcquisitionSourceContext)context;
        sourceEvidence.Add("chummer.core.sr5-source-owned-martial-art-inventory/v1");
        foreach (var art in container.Elements())
        {
            Need(art.Name == "martialart"
                && Node(art, "martialarttechniques")?.HasElements != true
                && Node(art, "martialartadvantages")?.HasElements != true,
                "martial-sheet-techniques-unconsumed", "martialarts");
            Guid instance = Id(art, "guid"), sourceId = Id(art, "sourceid");
            Need(instances.Add(instance), "owner-instance-ambiguous", "martialarts");
            Need(sources.TryResolveCareerMartialAcquisitionSource(sourceId, CharacterCareerMartialAcquisitionKind.Art,
                out var source) && source is not null && !string.IsNullOrWhiteSpace(source.AuthorityState),
                "martial-source-unavailable", "martialarts");
            savedMartialArts1604.Add(art);
            sourceEvidence.Add(CharacterCreationFinalizationDigest.Compute(new
            {
                Saved = art.ToString(SaveOptions.DisableFormatting), source!.Xml, source.AuthorityState
            }));
            checks.Add(() => sources.TryResolveCareerMartialAcquisitionSource(sourceId, CharacterCareerMartialAcquisitionKind.Art,
                out var final) && final == source);
        }
    }
}
