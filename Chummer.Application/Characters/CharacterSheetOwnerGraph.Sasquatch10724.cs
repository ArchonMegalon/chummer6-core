using Chummer.Contracts.Characters;
using System.Xml.Linq;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private bool TryResolveSasquatchGrant10724(XElement grant, out CharacterSheetOwnerSource? receipt)
    {
        receipt = null;
        if (context is not ICharacterCreationSasquatchSourceContext10724 biological
            || !biological.TryResolveSasquatchSource10724(out var species) || species is null
            || species.Source.SourceId != Guid.Parse(CharacterCreationSasquatch10724.MetatypeId)) return false;
        var matches = species.Powers.Where(p => XNode.DeepEquals(Parse(p.DeclarationXml), grant)).ToArray();
        if (matches is not [var reference] || sources is null
            || !sources.TryResolveSheetOwnerSource("CritterPower", reference.Source.SourceId, out var current)
            || current != reference.Source) return false;
        receipt = current;
        return true;
    }

    private void BindSasquatchWeapon10724(XElement metatype, Guid parentId)
    {
        if (Id(metatype, "id") != Guid.Parse(CharacterCreationSasquatch10724.MetatypeId)) return;
        Need(parentId == Guid.Parse(CharacterCreationSasquatch10724.MetatypeId)
            && Node(metatype, "addweapon") is { HasElements: false, HasAttributes: false, Value: "Claws (Sasquatch)" },
            "sasquatch-direct-weapon-declaration", "metatype/addweapon");
        CharacterSheetOwnerSource? receipt = null;
        Need(sources is not null && sources.TryResolveSheetNamedSource("Weapon", "Claws (Sasquatch)", out receipt)
            && receipt is not null && receipt.SourceId == Guid.Parse(CharacterCreationSasquatch10724.WeaponId),
            "sasquatch-direct-weapon-source", "metatype/addweapon");
        var captured = receipt!;
        var candidates = owners.Where(o => o.Kind == "Weapon" && (o.SourceId == captured.SourceId
            || Text(o.Saved, "parentid", "") == parentId.ToString("D"))).ToArray();
        Need(candidates is [var weapon] && weapon.SourceId == captured.SourceId && weapon.Rating == 0
            && weapon.Id != parentId && Text(weapon.Saved, "parentid", "") == parentId.ToString("D")
            && Dec(weapon.Saved, "cost") == 0 && XNode.DeepEquals(weapon.Source, Parse(captured.SourceXml)),
            "sasquatch-direct-weapon-owner", "metatype/addweapon");
        checks.Add(() => sources!.TryResolveSheetNamedSource("Weapon", captured.Name, out var current) && current == captured);
        sourceEvidence.Add(CharacterCreationFinalizationDigest.Compute(captured));
    }

    internal static bool TryConsumeSasquatch10724(XElement contribution, ICharacterSourceDataContext context,
        out XElement[] effects)
    {
        effects = [];
        if (context is not ICharacterCreationSasquatchSourceContext10724 biological
            || !biological.TryResolveSasquatchSource10724(out var sasquatch) || sasquatch is null) return false;
        var checks = new List<Func<bool>>();
        var graph = new CharacterSheetOwnerGraph(contribution, context, checks, null);
        graph.ReadContainer(contribution, "qualities", "Quality", "quality", true, "qualities", 0);
        graph.ReadContainer(contribution, "weapons", "Weapon", "weapon", true, "weapons", 0);
        graph.ReadContainer(contribution, "critterpowers", "CritterPower", "critterpower", true, "critterpowers", 0);
        Need(graph.owners.Count(o => o.Kind == "Quality") == (Flag(contribution, "created", false) ? 0 : 1) && graph.owners.Count(o => o.Kind == "Weapon") == 1
            && graph.owners.Count(o => o.Kind == "CritterPower") == 3
            && graph.owners.All(o => o.Id != sasquatch.Source.SourceId), "sasquatch-biological-owner-count", "sasquatch");
        graph.BindTraitWeapons();
        graph.BindMetatypeGrants(Parse(sasquatch.Source.SourceXml), sasquatch.Source.SourceId);
        foreach (var owner in graph.owners)
        {
            if (owner.Kind == "CritterPower")
                Need(owner.Rating == 0 && Int(owner.Saved, "grade", 0) == 0 && Dec(owner.Saved, "points", 0) == 0
                    && !Flag(owner.Saved, "counttowardslimit", true), "sasquatch-power-native-state", owner.Path);
            // Metatype source grammar was admitted by the exact biological
            // projector; the general item grammar has no Metatype branch.
            if (owner.Kind != "Metatype")
            {
                graph.ValidateSavedMechanics(owner);
                graph.ValidateSourceShape(owner);
            }
            graph.CompileContainer(owner, Node(owner.Source, "bonus"), true, "");
        }
        Need(checks.All(check => check()), "sasquatch-biological-source-drift", "sasquatch");
        effects = graph.expected.Select(e => new XElement(e)).ToArray();
        return true;
    }
}
