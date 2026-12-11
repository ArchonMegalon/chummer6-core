using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private const string ClipFilter10797 = "(contains(ammo, '(c)') or contains(ammo, '(d)')) and name != 'HK Urban Fighter'";
    private static bool ClipSelector10797(XElement selector) => selector.Name == "selectweapon"
        && !selector.HasElements && string.IsNullOrWhiteSpace(selector.Value)
        && selector.Attributes().Count() == 1 && selector.Attribute("weapondetails")?.Value == ClipFilter10797;

    private void BindSpareClipSelection10797(Owner clip, XElement selector)
    {
        Need(clip.Kind == "Gear" && clip.SourceId == Guid.Parse("75ccb148-e774-429c-b854-a27816439626")
            && Text(clip.Source, "category") == "Ammunition" && ClipSelector10797(selector),
            "weapon-selection-filter-unconsumed", clip.Path);
        // Native selectweapon filters owned weapons against their enabled source
        // node. The historical selection is a display name; ambiguity must block.
        var weapons = Node(root, "weapons")?.Elements("weapon").Where(w => Text(w, "name", "") == clip.Extra).ToArray() ?? [];
        Need(weapons is [_] && !string.IsNullOrWhiteSpace(clip.Extra), "clip-weapon-selection-unresolved", clip.Path);
        var saved = weapons[0];
        Guid id = ReadSavedSourceIdentity10790("Weapon", saved, clip.Path);
        var weapon = ResolveSource("Weapon", id, saved, clip.Path + "/selected-weapon");
        string ammo = Text(weapon, "ammo"), name = Text(weapon, "name");
        Need(name == clip.Extra && name is not ("Unarmed Attack" or "HK Urban Fighter")
            && (ammo.Contains("(c)", StringComparison.Ordinal) || ammo.Contains("(d)", StringComparison.Ordinal)),
            "clip-weapon-selection-source-filter", clip.Path);
    }

    internal static bool ReviewSpareClip10797(XElement root, ICharacterSourceDataContext context,
        XElement saved, XElement source, List<CharacterSheetOwnerSource> receipts, List<Func<bool>> rechecks)
    {
        if (Id(source, "id") != Guid.Parse("75ccb148-e774-429c-b854-a27816439626")) return false;
        var old = Node(saved, "bonus"); var next = Node(source, "bonus");
        if (old is null || old.HasAttributes || next is null || next.HasAttributes
            || old.Elements().Count() != 1 || next.Elements().Count() != 1
            || old.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))
            || next.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))) return false;
        var historical = old.Elements().Single(); var selected = next.Elements().Single();
        if (historical.Name != "selectweapon" || historical.HasElements
            || !string.IsNullOrWhiteSpace(historical.Value) || historical.Attributes().Count() != 1
            || historical.Attribute("excludecategory")?.Value != "Melee"
            || !ClipSelector10797(selected)) return false;
        var graph = new CharacterSheetOwnerGraph(root, context, rechecks, null);
        var owner = new Owner("Gear", Id(saved, "guid"), Id(source, "id"), saved, source,
            Int(saved, "rating", 0), Text(saved, "extra", ""), Flag(saved, "equipped", true), "spare-clip-review");
        graph.BindSpareClipSelection10797(owner, selected);
        var weapon = Node(root, "weapons")!.Elements("weapon").Single(w => Text(w, "name", "") == owner.Extra);
        Guid weaponId = graph.ReadSavedSourceIdentity10790("Weapon", weapon, owner.Path);
        Need(graph.sources!.TryResolveSheetOwnerSource("Weapon", weaponId, out var receipt) && receipt is not null,
            "clip-weapon-selection-source-unavailable", owner.Path);
        receipts.Add(receipt!);
        return true;
    }
}
