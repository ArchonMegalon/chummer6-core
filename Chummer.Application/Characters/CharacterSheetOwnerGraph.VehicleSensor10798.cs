using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private (XElement Saved, Dictionary<string, string> Expected) RetainedVehicleSensor10798(Owner owner,
        CharacterVehicleWorkshopChassisEntry chassis)
    {
        string path = owner.Path + "/gears/0";
        // The retained workshop projection does not consume the instruction's
        // maximum-rating override. Read that override from the bound raw source,
        // rather than silently accepting its generic gear maximum of eight.
        Need(XNode.DeepEquals(Node(owner.Source, "gears"), Parse("<gears><gear><name>Sensor Array</name><rating>2</rating><maxrating>6</maxrating></gear></gears>"))
            && chassis.FactoryGears is [var factory] && factory.SourceId.Value == Sensor10798
            && factory.ProjectionStatus == CharacterVehicleWorkshopProjectionStatus.Exact,
            "vehicle-sensor-instruction-unconsumed", path);
        var projection = chassis.FactoryGears[0];
        var container = Node(owner.Saved, "gears");
        Need(container is not null && !container.HasAttributes && container.Elements().ToArray() is [var child]
            && child.Name == "gear", "vehicle-factory-gear-closure", owner.Path);
        var saved = container!.Elements().Single();
        ScalarShape10798(saved, "guid id sourceid name category capacity armorcapacity minrating maxrating rating qty avail cost extra bonded equipped wirelesson source page canformpersona devicerating gearname forcedvalue matrixcmfilled matrixcmbonus parentid allowrename location notes discountedcost programlimit overclocked attack sleaze dataprocessing firewall attributearray modattack modsleaze moddataprocessing modfirewall modattributearray canswapattributes active homenode", "bonus wirelessbonus children", path);
        Need(ReadSavedSourceIdentity10790("Gear", saved, path) == Sensor10798, "vehicle-factory-gear-identity", path);
        var source = ResolveSource("Gear", Sensor10798, saved, path);
        Need(Text(source, "name") == "Sensor Array" && Text(source, "category") == "Sensors"
            && Int(source, "rating") == 8 && Int(source, "minrating") == 2
            && Text(source, "capacity") == "8/[6]" && Text(source, "armorcapacity") == "[6]"
            && Text(source, "cost") == "Rating * 1000"
            && source.Elements("addoncategory").Select(e => e.Value).SequenceEqual(new[] { "Sensor Functions", "Custom" })
            && source.Elements("addoncategory").All(e => !e.HasAttributes && !e.HasElements)
            && Node(source, "requireparent") is not null && Empty3474(source, "requireparent")
            && VehicleSourceDigest10798("Gear", Sensor10798, source, projection.SourceNodeDigest),
            "vehicle-sensor-source-unconsumed", path);
        var shape = new XElement(source); shape.Elements("addoncategory").Remove();
        ScalarShape10798(shape, "id name category rating source page avail armorcapacity capacity requireparent cost minrating", "", path);
        Need(Text(saved, "name") == "Sensor Array" && Text(saved, "category") == "Sensors" && Int(saved, "minrating") == 2
            && Dec(saved, "qty") == 1 && Dec(saved, "cost") == 0 && Text(saved, "avail") == Text(source, "avail")
            && !Flag(saved, "active", false) && !Flag(saved, "homenode", false) && !Flag(saved, "bonded", false)
            && Flag(saved, "equipped", true) && !Flag(saved, "wirelesson", false), "vehicle-sensor-state-unconsumed", path);
        foreach (string field in new[] { "children", "bonus", "wirelessbonus", "weaponbonus", "flechetteweaponbonus", "extra", "forcedvalue" })
            Need(Empty3474(saved, field), "vehicle-sensor-effect-unconsumed", path + "/" + field);
        Need(Int(saved, "matrixcmfilled", 0) == 0 && Int(saved, "matrixcmbonus", 0) == 0
            && Text(saved, "overclocked", "None") is "" or "None" && !Flag(saved, "canswapattributes", false),
            "vehicle-sensor-matrix-unconsumed", path);
        foreach (string field in new[] { "canformpersona", "devicerating", "programlimit", "attack", "sleaze", "dataprocessing", "firewall",
            "attributearray", "modattack", "modsleaze", "moddataprocessing", "modfirewall", "modattributearray" })
            Need(Empty3474(saved, field), "vehicle-sensor-matrix-unconsumed", path + "/" + field);
        Need(projection.Capacity == "8/[0]" && projection.ArmorCapacity == "[0]" && projection.Rating == 2
            && projection.Quantity == 1 && !projection.ConsumeCapacity, "vehicle-sensor-projection-unconsumed", path);
        return (saved, new() {
            ["rating"] = Text(Node(owner.Source, "gears")!.Element("gear")!, "rating"),
            ["maxrating"] = Text(Node(owner.Source, "gears")!.Element("gear")!, "maxrating"),
            ["capacity"] = projection.Capacity, ["armorcapacity"] = projection.ArmorCapacity,
            ["parentid"] = owner.Id.ToString("D") });
    }

    internal static void ReviewVehicleSensor10798(XElement root, ICharacterSourceDataContext context,
        List<CharacterLegacyQualityRecovery10790.QualityChange> changes,
        List<CharacterSheetOwnerSource> receipts, List<Func<bool>> rechecks)
    {
        var candidates = Node(root, "vehicles")?.Elements("vehicle").ToArray() ?? [];
        if (candidates.Length == 0) return;
        var graph = new CharacterSheetOwnerGraph(root, context, rechecks, null);
        foreach (var saved in candidates)
        {
            const string path = "vehicle-sensor-review";
            Guid id = graph.ReadSavedSourceIdentity10790("Vehicle", saved, path);
            if (id != Growler10798) continue;
            var source = graph.ResolveSource("Vehicle", id, saved, path);
            var owner = new Owner("Vehicle", Id(saved, "guid"), id, saved, source, 0, "", true, path);
            Need(context.TryResolveVehicleWorkshopCatalog(out var catalog) && catalog.Binding.Exact
                && catalog.Binding.RulesetId.Equals("sr5", StringComparison.OrdinalIgnoreCase)
                && catalog.Binding.ProfileId == Text(root, "settings"), "vehicle-current-catalog-unavailable", path);
            var chassis = catalog.Chassis.Where(c => c.SourceId.Value == id).ToArray();
            Need(chassis is [_], "vehicle-source-identity", path);
            graph.ValidateRetainedVehicle10798(owner, chassis[0]);
            var (sensor, expected) = graph.RetainedVehicleSensor10798(owner, chassis[0]);
            if (expected.All(pair => Text(sensor, pair.Key) == pair.Value)) continue;
            string parent = Text(sensor, "parentid");
            Need(Text(sensor, "rating") == "1" && Text(sensor, "maxrating") == "1"
                && Text(sensor, "capacity") == "[0]" && Text(sensor, "armorcapacity") == "[6]"
                && Guid.TryParse(parent, out var orphan) && orphan != Guid.Empty
                && !root.Descendants("guid").Any(g => Guid.TryParse(g.Value, out var other) && other == orphan),
                "vehicle-sensor-history-unconsumed", path);
            var instances = root.Descendants("guid").Select(g => Guid.Parse(g.Value)).ToArray();
            Need(instances.All(g => g != Guid.Empty) && instances.Distinct().Count() == instances.Length,
                "duplicate-owner-instance", path);
            string digest = CharacterCreationFinalizationDigest.Compute(catalog);
            rechecks.Add(() => context.TryResolveVehicleWorkshopCatalog(out var final) && CharacterCreationFinalizationDigest.Compute(final) == digest);
            foreach (var (kind, key) in new[] { ("Vehicle", id), ("Gear", Sensor10798), ("VehicleMod", Suspension10798),
                ("VehicleMod", Guid.Parse("f2d9840c-22a7-4c70-943d-ffac88fe6120")), ("VehicleMod", Guid.Parse("99f438a6-7543-4bb0-a1dc-4cef3112f003")) })
            {
                Need(graph.sources!.TryResolveSheetOwnerSource(kind, key, out var receipt) && receipt is not null,
                    "vehicle-review-source-unavailable", path);
                receipts.Add(receipt!);
            }
            string before = string.Join("; ", expected.Select(pair => pair.Key + " " + Text(sensor, pair.Key)));
            foreach (var (field, value) in expected) Node(sensor, field)!.Value = value;
            new CharacterSheetOwnerGraph(root, context, rechecks, null).ValidateVehicle3474(owner);
            changes.Add(new("Gear", Id(sensor, "guid"), Sensor10798, "Sensor Array (Yamaha Growler)", "SR5", "445",
                "Saved installed Sensor Array: " + before + ". Its parent reference does not identify a saved owner.",
                "Stock-copy option: use the enabled bike's Sensor Array instruction: rating 2; maximum rating 6; capacity 8/[0]; armorcapacity [0]; parentid " + owner.Id.ToString("D")
                + ". This changes sensor rating and capacity behavior and binds it to the containing bike. Chassis sensor remains 1; handling remains source-backed 4/5. "
                + "Anti-Theft System rating 2 and Spoof Chips, their identities and equipped state remain unchanged. No Off-Road Suspension instance is added and no factory modifier is applied twice. "
                + "Choose this only to adopt the installed stock instruction on a separate local copy; cancel and keep the original to retain the saved settings. Other unsupported rules may still block Before Run."));
        }
    }
}
