using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private sealed record InstalledSource1807(CharacterSheetOwnerSource[] Parents, CharacterSheetOwnerSource Source);
    private readonly Dictionary<XElement, CharacterSheetOwnerSource[]> ownerSourceLineages1807 = [];
    private readonly Dictionary<XElement, InstalledSource1807> installedSources1807 = [];

    private CharacterSheetOwnerSource ResolveGeneratedSource1807(Owner owner, string kind, string name,
        out CharacterSheetOwnerSource[]? parents)
    {
        parents = null;
        // Same-book resolution retains the existing admission and recheck path.
        if (sources!.TryResolveSheetNamedSource(kind, name, out var ordinary) && ordinary is not null)
        {
            var bound = ordinary;
            checks.Add(() => sources.TryResolveSheetNamedSource(kind, name, out var final) && final == bound);
            sourceEvidence.Add(CharacterCreationFinalizationDigest.Compute(bound));
            return bound;
        }
        Need(ownerSourceLineages1807.TryGetValue(owner.Saved, out var lineage)
            && lineage.Length <= 16, "installed-parent-source-unavailable", owner.Path);
        CharacterSheetOwnerSource? receipt = null;
        Need(sources.TryResolveSheetInstalledSource(lineage!, kind, name, out receipt) && receipt is not null,
            "gear-generated-source-unavailable", owner.Path);
        var installed = receipt!;
        parents = lineage!;
        checks.Add(() => sources.TryResolveSheetInstalledSource(lineage!, kind, name, out var final) && final == installed);
        sourceEvidence.Add(CharacterCreationFinalizationDigest.Compute(installed));
        return installed;
    }

    private void BindInstalledSource1807(XElement saved, CharacterSheetOwnerSource[]? parents,
        CharacterSheetOwnerSource source, string path)
    {
        if (parents is null) return;
        // Only a child already reconciled to a mandatory source instruction gets
        // this path. Saved included flags, labels and parent IDs cannot grant it.
        Need(source.Kind != "Gear" || Dec(saved, "qty", 1) == 1, "installed-gear-quantity", path);
        Need(installedSources1807.TryAdd(saved, new(parents, source)), "duplicate-installed-source", path);
    }
}
