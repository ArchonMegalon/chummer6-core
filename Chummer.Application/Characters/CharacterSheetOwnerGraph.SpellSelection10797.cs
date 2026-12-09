using System.Xml.Linq;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private static void ValidateSpellSelection10797(Owner owner)
    {
        var bonus = Node(owner.Source, "bonus");
        if (bonus?.HasElements != true) return;
        var choices = bonus.Elements().ToArray();
        Need(!bonus.HasAttributes && choices is [_] && choices[0].Name == "selectattribute"
            && !choices[0].HasAttributes
            && bonus.Nodes().OfType<XText>().All(t => string.IsNullOrWhiteSpace(t.Value))
            && choices[0].Nodes().OfType<XText>().All(t => string.IsNullOrWhiteSpace(t.Value)),
            "spell-bonus-unconsumed", owner.Path);
        var excluded = choices[0].Elements().ToArray();
        Need(excluded.Length > 0 && excluded.All(e => e.Name == "excludeattribute" && !e.HasAttributes && !e.HasElements
                && e.Value is "BOD" or "AGI" or "REA" or "STR" or "CHA" or "INT" or "LOG" or "WIL" or "INI" or "MAG" or "RES" or "EDG" or "DEP")
            && excluded.Select(e => e.Value).Distinct(StringComparer.Ordinal).Count() == excluded.Length
            && owner.Extra is "BOD" or "AGI" or "REA" or "STR" or "CHA" or "INT" or "LOG" or "WIL"
            && excluded.All(e => e.Value != owner.Extra), "spell-attribute-selection-unconsumed", owner.Path);
        Need(Empty3474(owner.Source, "wirelessbonus") && Empty3474(owner.Saved, "wirelessbonus"),
            "spell-active-effect-unconsumed", owner.Path);
        // A native learned-spell selector emits a zero-valued Attribute row. It
        // identifies the learned variant; it neither casts nor sustains a spell
        // and supplies no Force, hits, duration or attribute increase.
    }
}
