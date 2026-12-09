using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private readonly HashSet<Guid> checkedRccSelections11177 = [];
    private static bool IsCatalogAutosoftSelection11177(Owner owner) => owner.Kind == "Gear"
        && (owner.SourceId == Guid.Parse("0949997a-acb7-49d9-9905-5ae2cd35626f")
            || owner.SourceId == Guid.Parse("9d81218f-ee70-4304-9a09-ac865d84b8e0"));

    private void BindCatalogAutosoftSelection11177(Owner owner, XElement selector)
    {
        bool weapon = owner.SourceId == Guid.Parse("0949997a-acb7-49d9-9905-5ae2cd35626f");
        string kind = weapon ? "Weapon" : "Vehicle";
        string catalog = weapon ? "weapons.xml" : "vehicles.xml";
        string filter = weapon ? "/chummer/weapons/weapon[type = 'Ranged']" : "/chummer/vehicles/vehicle";
        // Closed stock vocabulary: never evaluate XPath or use these as paths.
        // Resolve through the current enabled/amended owner context and checks.
        Need(IsCatalogAutosoftSelection11177(owner) && Text(owner.Source, "category") == "Autosofts"
            && ReferenceEquals(selector.Parent, Node(owner.Source, "bonus"))
            && selector.Name == "selecttext" && !selector.HasElements && string.IsNullOrWhiteSpace(selector.Value)
            && selector.Attributes().Count() == 3 && selector.Attribute("xml")?.Value == catalog
            && selector.Attribute("xpath")?.Value == filter && selector.Attribute("allowedit")?.Value == "True",
            "autosoft-selection-filter-unconsumed", owner.Path);
        Need(owner.Extra.Length is > 0 and <= 256 && owner.Extra == owner.Extra.Trim()
            && !owner.Extra.Any(char.IsControl), "autosoft-selection-value-unresolved", owner.Path);

        // allowedit permits desktop prompt entry, not arbitrary saved text proof.
        CharacterSheetOwnerSource? receipt = null;
        Need(sources is not null && sources.TryResolveSheetNamedSource(kind, owner.Extra, out receipt)
            && receipt is not null, "autosoft-selection-source-unavailable", owner.Path);
        var selected = receipt!;
        Need(selected.Kind == kind && selected.Name == owner.Extra && selected.SourceId != Guid.Empty
            && sources!.TryResolveSheetOwnerSource(kind, selected.SourceId, out var byId) && byId == selected,
            "autosoft-selection-source-identity", owner.Path);
        sourceEvidence.Add(CharacterCreationFinalizationDigest.Compute(selected));
        checks.Add(() => sources!.TryResolveSheetNamedSource(kind, owner.Extra, out var final) && final == selected);
        var source = ResolveSource(kind, selected.SourceId,
            new XElement("selected", new XElement("name", owner.Extra), new XElement("source", selected.SourceBook)),
            owner.Path + "/selected-" + kind.ToLowerInvariant());
        Need(!weapon || Text(source, "type") == "Ranged", "autosoft-selection-source-filter", owner.Path);
        // Ordinary gear emits Text. Direct RCC copies instead require the same
        // device-owned selection proof used by the existing autosoft catalog.
    }

    private bool TryBindRccAutosoftOwner11177(Owner owner)
    {
        var parent = owner.Saved.Parent?.Parent;
        if (owner.Saved.Parent?.Name != "children" || parent?.Name != "gear"
            || !ReferenceEquals(parent.Parent, Node(root, "gears"))
            || Text(parent, "category", "") != "Rigger Command Consoles") return false;
        var bonus = Node(owner.Source, "bonus")!;
        Need(!bonus.HasAttributes && bonus.Elements().Count() == 1,
            "autosoft-console-effects-unconsumed", owner.Path);
        Guid consoleId = Id(parent, "guid"), consoleSourceId = Id(parent, "sourceid");
        var consoleSource = ResolveSource("Gear", consoleSourceId, parent, owner.Path + "/console");
        Need(Text(consoleSource, "category") == "Rigger Command Consoles", "autosoft-console-source-mismatch", owner.Path);
        string xml = root.ToString(SaveOptions.DisableFormatting);
        Need(context.TryResolveDroneEquipmentCatalog(xml, out var catalog) && catalog is not null,
            "autosoft-console-catalog-unavailable", owner.Path);
        var bound = catalog!;
        var consoles = bound.Consoles?.Where(c => c.Id == consoleId).ToArray() ?? [];
        Need(consoles is [var console] && console.Blocker is null && console.SourceId == consoleSourceId
            && console.Fingerprint == CharacterCareerGearEquipmentTransaction.Hash(parent.ToString(SaveOptions.DisableFormatting)),
            "autosoft-console-owner-mismatch", owner.Path);
        var copies = consoles[0].Copies.Where(c => c.Id == owner.Id).ToArray();
        Need(copies is [var copy] && copy.Blocker is null && copy.SourceId == owner.SourceId
            && copy.Model == owner.Extra && copy.Rating == owner.Rating
            && copy.Fingerprint == CharacterCareerGearEquipmentTransaction.Hash(owner.Saved.ToString(SaveOptions.DisableFormatting)),
            "autosoft-console-copy-mismatch", owner.Path);
        string digest = CharacterCreationFinalizationDigest.Compute(bound);
        sourceEvidence.Add(digest);
        checks.Add(() => context.TryResolveDroneEquipmentCatalog(xml, out var final)
            && CharacterCreationFinalizationDigest.Compute(final) == digest);
        checkedRccSelections11177.Add(owner.Id);
        // Native PickGear can retain the selecttext Text row on an equipped RCC.
        // The catalog admits only that exact inert row. Let CompileContainer emit
        // its expected Text and the ordinary graph reconcile its count and enabled
        // state. Device-only copies without a character row keep their old path.
        return !(Node(root, "improvements")?.Elements() ?? [])
            .Any(e => Text(e, "sourcename", "").StartsWith(owner.Id.ToString("D"), StringComparison.OrdinalIgnoreCase));
    }
}
