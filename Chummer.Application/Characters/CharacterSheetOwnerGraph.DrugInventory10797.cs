using System.Xml.Linq;
using System.Globalization;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private void ValidateDrugInventory10797(Owner owner)
    {
        // Stock gear is inventory. Its active flag is the active commlink, and
        // equipped does not mean a dose was used. No pharmacological effects
        // can be calculated from these gear definitions.
        Need(Text(owner.Source, "category") == "Drugs", "drug-components-unconsumed", owner.Path);
        Need(Text(owner.Saved, "category") == "Drugs", "drug-inventory-category", owner.Path);
        // The legacy Gear serializer has no Use/timing state. Bound this lane to
        // its ordinary fields: future/foreign duration or effect fields must be
        // implemented, not silently treated as inventory.
        const string fields = "guid id sourceid name category capacity armorcapacity minrating maxrating rating qty avail cost extra bonded equipped wirelesson bonus wirelessbonus source page canformpersona devicerating gearname forcedvalue matrixcmfilled matrixcmbonus parentid allowrename children location notes notesColor discountedcost programlimit overclocked attack sleaze dataprocessing firewall attributearray modattack modsleaze moddataprocessing modfirewall modattributearray canswapattributes active homenode ammoforweapontype";
        var allowed = fields.Split(' ').ToHashSet(StringComparer.Ordinal);
        Need(!owner.Saved.HasAttributes && owner.Saved.Elements().All(e => allowed.Contains(e.Name.LocalName)
                && e.Name.Namespace == XNamespace.None && !e.HasAttributes && !e.HasElements)
            && owner.Saved.Elements().GroupBy(e => e.Name).All(g => g.Count() == 1),
            "drug-use-or-timing-state-unconsumed", owner.Path);
        Need(decimal.TryParse(Text(owner.Saved, "qty"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
            out var quantity) && quantity >= 0, "drug-inventory-quantity", owner.Path);
        foreach (string field in new[] { "bonus", "wirelessbonus" })
            Need(Empty3474(owner.Source, field) && Empty3474(owner.Saved, field),
                "drug-effect-unconsumed", owner.Path + "/" + field);
        // Never consume an ordinary linked effect (including a disabled row)
        // as evidence that a carried dose is inactive.
        Need(Node(root, "improvements")?.Elements().Any(e =>
            Text(e, "improvementsource", "") == "Drug"
            || Guid.TryParse(Text(e, "sourcename", ""), out var id) && id == owner.Id
            || Text(e, "sourcename", "").Equals(owner.Id.ToString("D") + "Wireless", StringComparison.OrdinalIgnoreCase)) != true,
            "drug-linked-effect-unconsumed", owner.Path);
        Need(Node(root, "drugs")?.HasElements != true, "drug-use-state-unconsumed", owner.Path);
    }

    private static void BindDrugDeliveryMetadata10797(Owner owner)
    {
        var delivery = Node(owner.Source, "ammoforweapontype")!;
        Need(!delivery.HasElements && delivery.Value == "spraypen"
            && delivery.Attributes().Count() == 1 && delivery.Attribute("noextra")?.Value == "True"
            && Text(owner.Saved, "extra", "") == ""
            && Text(owner.Saved, "ammoforweapontype", "spraypen") == "spraypen",
            "drug-delivery-metadata-unconsumed", owner.Path);
        // This source-owned compatibility label grants no loading, dose/use,
        // duration or effect authority.
    }

    internal static void ReviewDrugInventory10797(XElement root, ICharacterSourceDataContext context,
        List<CharacterLegacyQualityRecovery10790.QualityChange> inventory,
        List<CharacterSheetOwnerSource> receipts, List<Func<bool>> rechecks)
    {
        var graph = new CharacterSheetOwnerGraph(root, context, rechecks, null);
        var candidates = root.Descendants("gear").Where(g => Text(g, "category", "") is "Drugs" or "Drug Components").ToArray();
        if (candidates.Length == 0) return;
        var notes = Node(root, "notes");
        Need(notes is null || !notes.HasAttributes && !notes.HasElements, "drug-copy-notes-shape", "notes");
        foreach (var saved in candidates)
        {
            const string path = "drug-inventory-review";
            Guid sourceId = graph.ReadSavedSourceIdentity10790("Gear", saved, path);
            Need(root.Descendants("guid").Count(e => Guid.TryParse(e.Value, out var id) && id == Id(saved, "guid")) == 1,
                "duplicate-drug-owner-instance", path);
            var source = graph.ResolveSource("Gear", sourceId, saved, path);
            var owner = new Owner("Gear", Id(saved, "guid"), sourceId, saved, source,
                Int(saved, "rating", 0), Text(saved, "extra", ""), Flag(saved, "equipped", true), path);
            graph.ValidateDrugInventory10797(owner);
            graph.ValidateSavedMechanics(owner);
            graph.ValidateSourceShape(owner);
            Need(owner.Rating == Int(source, "rating", 0) && owner.Rating == 0,
                "drug-inventory-rating-unconsumed", path);
            Need(graph.sources!.TryResolveSheetOwnerSource("Gear", sourceId, out var receipt)
                && receipt is not null && XNode.DeepEquals(Parse(receipt.SourceXml), source), "drug-source-drift", path);
            receipts.Add(receipt!);
            inventory.Add(new("Drug inventory", owner.Id, sourceId, Text(source, "name"), Text(source, "source"),
                Text(source, "page", ""),
                $"Carried quantity {Text(saved, "qty")}; rating {owner.Rating}. No saved Use, effect or timing record establishes whether historical effects apply. Equipped and active-commlink flags do not establish drug use.",
                "Choose no active, pending, crash or other drug after-effects for this copy's play state only if that describes the game. Inventory and quantities remain unchanged. Active effects or uncertain timing are not supported here: keep the original and resolve them before play."));
        }
    }
}
