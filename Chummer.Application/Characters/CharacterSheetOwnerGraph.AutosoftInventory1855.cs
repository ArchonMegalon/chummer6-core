using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private bool TryBindInventoryAutosoft1855(Owner owner)
    {
        if (!ReferenceEquals(owner.Saved.Parent, Node(root, "gears"))) return false;
        // Native PickGear can already have retained a Text improvement. Preserve
        // that existing exact graph reconciliation instead of treating it as a
        // transferable effect-free copy or hiding another linked effect.
        if ((Node(root, "improvements")?.Elements() ?? []).Any(e =>
            Text(e, "sourcename", "").StartsWith(owner.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))) return false;
        var bonus = Node(owner.Source, "bonus")!;
        Need(!bonus.HasAttributes && bonus.Elements().Count() == 1,
            "autosoft-inventory-effects-unconsumed", owner.Path);
        string xml = root.ToString(SaveOptions.DisableFormatting);
        // The existing move/return domain owns independent copies with no linked
        // character effects. A returned program retains its model selection but
        // does not acquire a Text improvement merely by moving into inventory.
        Need(context.TryResolveDroneEquipmentCatalog(xml, out var catalog) && catalog is not null,
            "autosoft-inventory-catalog-unavailable", owner.Path);
        var bound = catalog!;
        var matches = bound.Inventory.Where(c => c.Id == owner.Id).ToArray();
        Need(matches is [var copy] && copy.Blocker is null && copy.SourceId == owner.SourceId
            && copy.Model == owner.Extra && copy.Rating == owner.Rating
            && copy.Fingerprint == CharacterCareerGearEquipmentTransaction.Hash(owner.Saved.ToString(SaveOptions.DisableFormatting)),
            "autosoft-inventory-copy-mismatch", owner.Path);
        string digest = CharacterCreationFinalizationDigest.Compute(bound);
        sourceEvidence.Add(digest);
        checks.Add(() => context.TryResolveDroneEquipmentCatalog(xml, out var final)
            && CharacterCreationFinalizationDigest.Compute(final) == digest);
        return true;
    }
}
