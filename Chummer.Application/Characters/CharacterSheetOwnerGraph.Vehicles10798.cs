using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private static readonly Guid Growler10798 = Guid.Parse("2df83d3e-78bb-4b42-b19f-78df8588e981");
    private static readonly Guid Suspension10798 = Guid.Parse("5acc99df-ffaf-4c43-93bc-07b552fc4c1c");
    private static readonly Guid Sensor10798 = Guid.Parse("2ca81a10-d0f7-4b39-ac93-a84f2f69f9d9");
    private readonly HashSet<XElement> retainedVehicleMods10798 = [];

    private IEnumerable<XElement> ReadVehicleEntries10798(XElement container, string path)
    {
        if (container.Elements().All(e => e.Name == "vehicle")) return container.Elements();
        // Historical singleton exports placed the vehicle's neutral Matrix tail
        // after </vehicle>. It is not a second owner. Multiple bikes, active
        // personas, bonuses, missing/duplicate fields or other tails stay closed.
        var rows = container.Elements("vehicle").ToArray();
        Need(rows is [_] && container.Elements().First() == rows[0]
            && ReadSavedSourceIdentity10790("Vehicle", rows[0], path) == Growler10798,
            "vehicle-legacy-matrix-envelope-unconsumed", path);
        var expected = new Dictionary<string, string> {
            ["active"] = "False", ["homenode"] = "False", ["devicerating"] = Text(rows[0], "devicerating"),
            ["programlimit"] = "", ["overclocked"] = "None", ["attack"] = "", ["sleaze"] = "",
            ["dataprocessing"] = "", ["firewall"] = "", ["attributearray"] = "", ["modattack"] = "",
            ["modsleaze"] = "", ["moddataprocessing"] = "", ["modfirewall"] = "", ["modattributearray"] = "",
            ["canswapattributes"] = "False" };
        Need(container.Elements().Skip(1).Count() == expected.Count, "vehicle-legacy-matrix-envelope-unconsumed", path);
        foreach (var (field, value) in expected)
            Need(Text(container, field) == value && (Node(rows[0], field) is null || Text(rows[0], field) == value),
                "vehicle-legacy-matrix-envelope-unconsumed", path + "/" + field);
        return rows;
    }

    private void ValidateRetainedVehicle10798(Owner owner, CharacterVehicleWorkshopChassisEntry chassis)
    {
        bool plain = chassis.ProjectionStatus == CharacterVehicleWorkshopProjectionStatus.Exact
            && chassis.Posture == CharacterVehicleChassisPosture.Stock && chassis.FactoryModifications.Count == 0;
        if (!plain && chassis.Kind == CharacterVehicleChassisKind.Drone)
            ValidateStockDroneChassis11123(owner, chassis);
        else if (!plain)
        {
            // This is a calculation of an existing bike, not a workshop quote. The
            // workshop cannot price this factory mod's Vehicle Cost expression.
            // Native Vehicle.GetTotalHandling excludes IncludedInVehicle mods;
            // chassis 4/5 already includes the factory suspension. Never add it
            // to the saved collection or apply its -1/+1 a second time.
            Need(owner.SourceId == Growler10798 && chassis.Posture == CharacterVehicleChassisPosture.Stock
                && chassis.Kind == CharacterVehicleChassisKind.Vehicle && chassis.Category == "Bikes"
                && chassis.GmAuthorityDigest.Length == 0, "vehicle-modified-or-custom-chassis-unconsumed", owner.Path);
            ScalarShape10798(owner.Source, "id name page source accel armor avail body category cost handling pilot sensor speed seats", "gears mods", owner.Path);
            Need(XNode.DeepEquals(Node(owner.Source, "mods"), Parse("<mods><name>Off-Road Suspension</name></mods>"))
                && chassis.FactoryModifications is [var factory] && factory.SourceId.Value == Suspension10798
                && factory.ChassisSourceId.Value == owner.SourceId && factory.Ordinal == 0,
                "vehicle-factory-modification-unconsumed", owner.Path);
            var installed = chassis.FactoryModifications[0];
            var source = ResolveVehicleMod10798(Suspension10798, "Off-Road Suspension", "R5", owner.Path);
            ScalarShape10798(source, "id name page source avail category cost rating slots", "bonus", owner.Path);
            Need(Text(source, "category") == "Powertrain" && Int(source, "rating") == 0
                && Text(source, "slots") == "2" && Text(source, "cost") == "Vehicle Cost * 0.25"
                && XNode.DeepEquals(Node(source, "bonus"), Parse("<bonus><handling>-1</handling><offroadhandling>+1</offroadhandling></bonus>"))
                && VehicleSourceDigest10798("VehicleMod", Suspension10798, source, installed.SourceNodeDigest),
                "vehicle-factory-modification-effect-unconsumed", owner.Path);
            // Validate every chassis scalar used by the sheet against the current
            // raw source too, even though this workshop entry is Unsupported.
            foreach (var (field, value) in new[] { ("body", chassis.Body), ("armor", chassis.Armor), ("pilot", chassis.Pilot),
                ("sensor", chassis.Sensor), ("seats", chassis.Seats) })
                Need(Int(owner.Source, field) == value && value >= 0, "vehicle-chassis-source-mismatch", owner.Path + "/" + field);
            foreach (var (field, on, off) in new[] { ("handling", chassis.Handling, chassis.OffRoadHandling),
                ("speed", chassis.Speed, chassis.OffRoadSpeed), ("accel", chassis.Acceleration, chassis.OffRoadAcceleration) })
                Need(on >= 0 && off >= 0 && Text(owner.Source, field) == (on == off ? on.ToString(CultureInfo.InvariantCulture)
                    : on.ToString(CultureInfo.InvariantCulture) + "/" + off.ToString(CultureInfo.InvariantCulture)),
                    "vehicle-chassis-source-mismatch", owner.Path + "/" + field);
        }

        if (chassis.Kind == CharacterVehicleChassisKind.Drone && !plain)
        {
            BindStockDroneModifications1855(owner);
            return;
        }
        var mods = Node(owner.Saved, "mods");
        if (mods is null) return;
        Need(!mods.HasAttributes && !mods.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)), "vehicle-modification-shape", owner.Path);
        var identities = new HashSet<Guid>();
        foreach (var saved in mods.Elements())
        {
            string path = owner.Path + "/mods/" + identities.Count.ToString(CultureInfo.InvariantCulture);
            Need(saved.Name == "mod", "vehicle-modification-shape", path);
            Guid sourceId = Text(saved, "name", "") switch
            {
                "Anti-Theft System" => Guid.Parse("f2d9840c-22a7-4c70-943d-ffac88fe6120"),
                "Spoof Chips" => Guid.Parse("99f438a6-7543-4bb0-a1dc-4cef3112f003"),
                _ => throw Error("vehicle-modification-unconsumed", path)
            };
            Need(owner.SourceId == Growler10798 && identities.Add(sourceId), "vehicle-modification-unconsumed", path);
            Guid instance = Id(saved, "guid");
            Need(instances.Add(instance), "duplicate-owner-instance", path);
            foreach (string key in new[] { "sourceid", "id" })
                if (Node(saved, key) is not null) Need(Id(saved, key) == sourceId, "vehicle-modification-source-identity", path);
            var source = ResolveVehicleMod10798(sourceId, Text(saved, "name"), Text(saved, "source"), path);
            ScalarShape10798(source, "id name page source avail category cost rating slots", "", path);
            ScalarShape10798(saved, "guid id sourceid name category limit slots capacity rating maxrating conditionmonitor avail cost markup extra source page included equipped wirelesson ammobonus ammoreplace notes discountedcost", "subsystems weaponmountcategories weapons bonus wirelessbonus", path);
            foreach (string field in new[] { "category", "slots", "avail", "cost" })
                Need(Text(saved, field) == Text(source, field), "vehicle-modification-saved-source-mismatch", path + "/" + field);
            int maximum = Int(source, "rating"), rating = Int(saved, "rating");
            Need(maximum >= 0 && Int(saved, "maxrating") == maximum && rating >= (maximum == 0 ? 0 : 1) && rating <= maximum,
                "vehicle-modification-rating-unconsumed", path);
            Need(Int(saved, "conditionmonitor", 0) == 0 && Dec(saved, "ammobonus", 0) == 0
                && !Flag(saved, "included", false) && !Flag(saved, "wirelesson", false), "vehicle-modification-state-unconsumed", path);
            _ = Flag(saved, "equipped", true);
            foreach (string field in new[] { "limit", "capacity", "extra", "ammoreplace", "subsystems", "weaponmountcategories", "weapons", "bonus", "wirelessbonus" })
                Need(Empty3474(saved, field), "vehicle-modification-effect-unconsumed", path + "/" + field);
            // These are installed modifications, not loose inventory. Their exact
            // enabled sources have no chassis/character bonus. Preserve their
            // rating and installed state; do not infer an anti-theft/spoof action.
            Need(!(Node(root, "improvements")?.Elements() ?? []).Any(e => Text(e, "sourcename", "").StartsWith(instance.ToString("D"), StringComparison.OrdinalIgnoreCase)),
                "vehicle-modification-linked-effect-unconsumed", path);
            retainedVehicleMods10798.Add(saved);
        }
    }

    private XElement ResolveVehicleMod10798(Guid id, string name, string book, string path)
    {
        var source = ResolveSource("VehicleMod", id, new XElement("mod", new XElement("name", name), new XElement("source", book)), path);
        Need(source.Name == "mod" && Text(source, "name") == name && Text(source, "source") == "R5", "vehicle-modification-source-identity", path);
        return source;
    }

    private bool VehicleSourceDigest10798(string kind, Guid id, XElement source, string digest)
        => sources!.TryResolveSheetOwnerSource(kind, id, out var receipt) && receipt is not null
            && XNode.DeepEquals(Parse(receipt.SourceXml), source)
            && CharacterVehicleWorkshopRules.ComputeCharacterDigest(receipt.SourceXml) == digest;

    private static void ScalarShape10798(XElement node, string scalars, string containers, string path)
    {
        var scalar = scalars.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var nested = containers.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        Need(!node.HasAttributes && !node.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))
            && node.Elements().GroupBy(e => e.Name).All(g => g.Count() == 1), "vehicle-source-or-saved-shape", path);
        foreach (var field in node.Elements())
            Need(field.Name.Namespace == XNamespace.None && !field.HasAttributes
                && (scalar.Contains(field.Name.LocalName) && !field.HasElements || nested.Contains(field.Name.LocalName)),
                "vehicle-field-unconsumed", path + "/" + field.Name.LocalName);
    }
}
