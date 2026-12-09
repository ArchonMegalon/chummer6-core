using System.Xml.Linq;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private static void BindGearReadMetadata10794(Owner owner, HashSet<string> allowed)
    {
        // Gear.AllowRename gates the desktop creation-time rename menu. Read the
        // source Boolean, reconcile its saved copy, and grant no rename authority.
        // Source identity/name resolution remains the ordinary exact owner path.
        bool allowRename = false;
        if (Node(owner.Source, "allowrename") is not null)
        {
            allowRename = Flag(owner.Source, "allowrename");
            allowed.Add("allowrename");
        }
        if (Node(owner.Saved, "allowrename") is not null)
            Need(Flag(owner.Saved, "allowrename") == allowRename,
                "gear-rename-source-mismatch", owner.Path);
        // GearName is only a display alias, independent of the selection in Extra.
        // Never resolve the source or a bonus using this alias.
        if (Node(owner.Saved, "gearname") is { } alias)
            Need(!alias.HasAttributes && !alias.HasElements && alias.Value.Length <= 256
                && alias.Value == alias.Value.Trim() && !alias.Value.Any(char.IsControl),
                "gear-display-name-shape", owner.Path);
    }
}
