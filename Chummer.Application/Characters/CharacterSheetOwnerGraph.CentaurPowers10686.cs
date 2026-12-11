using System.Xml.Linq;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private bool TryResolveCentaurGrant10686(XElement grant, out CharacterSheetOwnerSource? receipt)
    {
        receipt = null;
        if (context is not ICharacterCreationCentaurSourceContext10680 biological
            || !biological.TryResolveCentaurSource10680(out var centaur) || centaur is null
            || centaur.Source.SourceId != Guid.Parse(CharacterCreationCentaurNaturalWeapon10680.MetatypeId)) return false;
        var matches = centaur.Powers.Where(p => XNode.DeepEquals(Parse(p.DeclarationXml), grant)).ToArray();
        if (matches is not [var reference] || sources is null
            || !sources.TryResolveSheetOwnerSource("CritterPower", reference.Source.SourceId, out var current)
            || current != reference.Source) return false;
        receipt = current;
        return true;
    }

    // Consumes the same saved owners, source checks, grant bindings and bonus
    // compiler as the normal owner graph. This is only the bounded contribution;
    // it cannot admit a partially composed Centaur as a complete character.
    internal static bool TryConsumeCentaurPowers10686(XElement contribution, ICharacterSourceDataContext context,
        Guid parent, out XElement[] effects)
    {
        effects = [];
        if (context is not ICharacterCreationCentaurSourceContext10680 biological
            || !biological.TryResolveCentaurSource10680(out var centaur) || centaur is null || parent == Guid.Empty) return false;
        var checks = new List<Func<bool>>();
        var graph = new CharacterSheetOwnerGraph(contribution, context, checks, null);
        graph.ReadContainer(contribution, "qualities", "Quality", "quality", true, "qualities", 0);
        graph.ReadContainer(contribution, "weapons", "Weapon", "weapon", true, "weapons", 0);
        graph.ReadContainer(contribution, "critterpowers", "CritterPower", "critterpower", true, "critterpowers", 0);
        graph.BindTraitWeapons();
        Need(graph.owners.Count(o => o.Kind == "CritterPower") == 2 && graph.owners.Count(o => o.Kind == "Weapon") == 1
            && graph.owners.Count(o => o.Kind == "Quality") == 1 && graph.owners.All(o => o.Id != parent),
            "centaur-contribution-owner-count-or-parent", "centaur");
        var granted = new HashSet<Guid>();
        foreach (var power in centaur.Powers)
        {
            var owner = graph.BindGrant("CritterPower", Parse(power.DeclarationXml), granted, parent, centaur.Source.SourceId, 0);
            Need(!Flag(owner.Saved, "counttowardslimit", true) && Int(owner.Saved, "grade", 0) == 0
                && Dec(owner.Saved, "points", 0) == 0, "centaur-power-native-state", owner.Path);
            graph.ValidateSavedMechanics(owner);
            graph.ValidateSourceShape(owner);
            graph.CompileContainer(owner, Node(owner.Source, "bonus"), true, "");
            var marker = Improvement(owner, "", true, "CritterPower", owner.Id.ToString("D"), 0, 0, 0, 0, 0, false, "", 1, "", "");
            marker.SetElementValue("sourcename", "");
            marker.SetElementValue("improvementsource", "Metatype");
            graph.expected.Add(marker);
        }
        Need(granted.Count == 2 && graph.GrantedTraits.Count == 2
            && graph.GrantedTraits.All(trait => trait.ParentMetatypeId == parent
                && trait.SelectedMetatypeId == centaur.Source.SourceId && granted.Contains(trait.OwnerId))
            && checks.All(check => check()),
            "centaur-power-source-recheck", "centaur");
        effects = graph.expected.Select(e => new XElement(e)).ToArray();
        return true;
    }
}
