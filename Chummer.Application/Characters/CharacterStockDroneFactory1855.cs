using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

/// <summary>Read reconciliation of the stock Rigger Interface, not an installation permission.</summary>
public static class CharacterStockDroneFactory1855
{
    public static bool TryRead(XElement vehicle, ICharacterSourceDataContext context, out XElement[] modifications)
    {
        modifications = [];
        try
        {
            if (context is not ICharacterSheetOwnerSourceContext sources
                || !context.TryResolveVehicleWorkshopCatalog(out var catalog) || !catalog.Binding.Exact
                || !string.Equals(catalog.Binding.RulesetId, "sr5", StringComparison.OrdinalIgnoreCase)) return false;
            Guid id = Guid.Parse(Scalar(vehicle, "guid")), sourceId = Guid.Parse(Scalar(vehicle, "sourceid"));
            var chassis = catalog.Chassis.Single(c => c.SourceId.Value == sourceId);
            Guid rigger = Guid.Parse("354bd92f-dafc-42a4-979c-e3631be6cf45");
            if (id == Guid.Empty || chassis.Kind != CharacterVehicleChassisKind.Drone
                || chassis.Posture != CharacterVehicleChassisPosture.Stock || chassis.GmAuthorityDigest.Length != 0
                || chassis.FactoryModifications is not [var factory] || factory.SourceId.Value != rigger
                || factory.ChassisSourceId.Value != sourceId || factory.Ordinal != 0
                || factory.ProjectionStatus != CharacterVehicleWorkshopProjectionStatus.Exact
                || !sources.TryResolveSheetOwnerSource("Vehicle", sourceId, out var parent) || parent is null
                || !sources.TryResolveSheetOwnerSource("VehicleMod", rigger, out var receipt) || receipt is null
                || CharacterVehicleWorkshopRules.ComputeCharacterDigest(receipt.SourceXml) != factory.SourceNodeDigest)
                return false;
            var declaration = XElement.Parse(parent.SourceXml).Elements("mods").Single();
            if (declaration.HasAttributes || declaration.Elements("name").ToArray() is not [var name]
                || name.Value != receipt.Name || declaration.Elements().Any(n => n.HasAttributes || n.HasElements
                    || n.Name.LocalName is not ("name" or "addslots") || n.Name.Namespace != XNamespace.None)
                || declaration.Elements().GroupBy(n => n.Name).Any(g => g.Count() != 1)
                || declaration.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))) return false;
            var source = XElement.Parse(receipt.SourceXml);
            string[] fields = ["id", "name", "page", "source", "avail", "category", "cost", "rating", "slots"];
            if (source.HasAttributes || source.Elements().Any(e => !fields.Contains(e.Name.LocalName)
                    || e.Name.Namespace != XNamespace.None || e.HasAttributes || e.HasElements)
                || source.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
                || Scalar(source, "category") != "Cosmetic" || Scalar(source, "rating") != "0" || Scalar(source, "slots") != "0")
                return false; // No attack, chassis or character bonus is silently made inert.
            var expected = CharacterVehicleStockSerializer.Create(chassis, new CharacterVehicleInstanceId(id)).Element("mods")!;
            var saved = vehicle.Elements("mods").SingleOrDefault();
            if (saved is null || saved.HasAttributes || saved.Elements().ToArray() is not [var child]
                || child.Name != "mod" || saved.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))
                || Guid.Parse(Scalar(child, "guid")) == Guid.Empty) return false;
            var actual = new XElement(child);
            var canonical = new XElement(expected.Elements().Single());
            foreach (string field in new[] { "guid", "notes", "notesColor", "sortorder" })
            {
                if (actual.Element(field) is not null) _ = Scalar(actual, field);
                actual.Element(field)?.Remove(); canonical.Element(field)?.Remove();
            }
            if (actual.HasAttributes || actual.Elements().Count() != canonical.Elements().Count()
                || actual.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))
                || !canonical.Elements().All(e => XNode.DeepEquals(e, actual.Elements(e.Name).SingleOrDefault()))) return false;
            modifications = [child];
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException or System.Xml.XmlException)
        { return false; }
    }

    private static string Scalar(XElement node, string name)
    {
        var field = node.Elements(name).Single();
        if (field.HasAttributes || field.HasElements) throw new InvalidOperationException("Expected scalar factory configuration.");
        return field.Value;
    }
}
