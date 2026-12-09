using System.Xml.Linq;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private readonly HashSet<XElement> factoryUnderbarrels1855 = [];

    private void BindUnderbarrelWeapons1855(Owner owner)
    {
        // Consume the same source-backed firing/magazine configuration used for
        // stock mounted weapons. A child owner is not a cache of saved totals.
        if (factoryUnderbarrels1855.Contains(owner.Saved)) _ = StockMagazine11124(owner);
        var declaration = Node(owner.Source, "underbarrels");
        var saved = Node(owner.Saved, "underbarrel");
        Need(declaration is null || !declaration.HasAttributes
            && declaration.Nodes().All(n => n is XElement || n is XComment
                || n is XText t && string.IsNullOrWhiteSpace(t.Value))
            && declaration.Elements().All(n => n.Name == "underbarrel" && !n.HasAttributes
                && !n.HasElements && !string.IsNullOrWhiteSpace(n.Value) && n.Value == n.Value.Trim()),
            "underbarrel-source-shape", owner.Path);
        var claimed = new HashSet<XElement>();
        foreach (var instruction in declaration?.Elements() ?? [])
        {
            // Same effective, edition-amended source and final drift checks as every
            // other owned weapon. A saved included flag never supplies authority.
            var bound = ResolveGeneratedSource1807(owner, "Weapon", instruction.Value, out var parents);
            var matches = (saved?.Elements("weapon") ?? []).Where(w =>
                ReadSavedSourceIdentity10790("Weapon", w, owner.Path) == bound.SourceId
                && Flag(w, "included", false)).ToArray();
            Need(matches is [_] && claimed.Add(matches[0]),
                "underbarrel-child-missing-or-duplicate", owner.Path);
            var child = matches[0];
            // Weapon.Create writes one zero-cost child with this exact ParentID;
            // Weapon.Save retains it in the singular underbarrel container.
            Need(Id(child, "parentid") == owner.Id && Dec(child, "cost", -1) == 0
                && Dec(child, "qty", 1) == 1, "underbarrel-parent-or-quantity", owner.Path);
            BindInstalledSource1807(child, parents, bound, owner.Path);
            factoryUnderbarrels1855.Add(child);
        }
        // Separately acquired attachments are not factory children. Their mount
        // compatibility needs its own authority; do not launder them via this read.
        Need(saved is null || !saved.HasAttributes
            && saved.Nodes().All(n => n is XElement || n is XComment
                || n is XText t && string.IsNullOrWhiteSpace(t.Value))
            && saved.Elements().All(claimed.Contains), "underbarrel-addition-unconsumed", owner.Path);
    }
}
