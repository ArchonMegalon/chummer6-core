using System.Xml.Linq;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    internal static bool TryConsumeCentaurBiology10691(XElement contribution, ICharacterSourceDataContext context,
        out XElement[] effects)
    {
        effects = [];
        if (context is not ICharacterCreationCentaurSourceContext10680 biological
            || !biological.TryResolveCentaurSource10680(out var centaur) || centaur is null) return false;
        var checks = new List<Func<bool>>();
        var graph = new CharacterSheetOwnerGraph(contribution, context, checks, null);
        graph.ReadContainer(contribution, "qualities", "Quality", "quality", true, "qualities", 0);
        graph.ReadContainer(contribution, "weapons", "Weapon", "weapon", true, "weapons", 0);
        graph.ReadContainer(contribution, "critterpowers", "CritterPower", "critterpower", true, "critterpowers", 0);
        Need(graph.owners.Count(o => o.Kind == "Quality") == 4 && graph.owners.Count(o => o.Kind == "Weapon") == 1
            && graph.owners.Count(o => o.Kind == "CritterPower") == 2
            && graph.owners.All(o => o.Id != centaur.Source.SourceId), "centaur-biological-owner-count", "centaur");
        graph.BindTraitWeapons();
        graph.BindMetatypeGrants(Parse(centaur.Source.SourceXml), centaur.Source.SourceId);
        foreach (var owner in graph.owners)
        {
            if (owner.Kind == "CritterPower")
                Need(owner.Rating == 0 && Int(owner.Saved, "grade", 0) == 0 && Dec(owner.Saved, "points", 0) == 0
                    && !Flag(owner.Saved, "counttowardslimit", true), "centaur-power-native-state", owner.Path);
            // Metatype source grammar was admitted by the exact biological
            // projector; the general item grammar has no Metatype branch.
            if (owner.Kind != "Metatype")
            {
                graph.ValidateSavedMechanics(owner);
                graph.ValidateSourceShape(owner);
            }
            graph.CompileContainer(owner, Node(owner.Source, "bonus"), true, "");
        }
        Need(checks.All(check => check()), "centaur-biological-source-drift", "centaur");
        effects = graph.expected.Select(e => new XElement(e)).ToArray();
        return true;
    }
}
