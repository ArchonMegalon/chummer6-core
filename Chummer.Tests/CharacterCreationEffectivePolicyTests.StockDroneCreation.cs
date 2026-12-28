using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyStockDrone = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    // Creation checks the whole factory serialization before the Career validators
    // can inspect individual modifications, equipment, or damage.
    private const string CreationDroneMismatch = "vehicle-modified-or-custom-chassis-unconsumed";

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void StockDroneCreation_source_serialized_guppy_enters_owner_graph_with_factory_interface(bool career)
    {
        var fixture = StockDroneCreationFixture(career);
        var factory = fixture.Vehicle.Element("mods")!.Elements("mod").Single();
        Assert.AreEqual("Rigger Interface", factory.Element("name")!.Value);
        Assert.IsTrue(bool.Parse(factory.Element("included")!.Value));
        Assert.AreEqual("0", factory.Element("rating")!.Value);
        Assert.AreEqual("Sensor Array", fixture.Vehicle.Element("gears")!.Elements("gear").Single().Element("name")!.Value);
        Assert.IsTrue(XNode.DeepEquals(fixture.Vehicle,
            CharacterVehicleStockSerializer.Create(fixture.Chassis, new(fixture.VehicleId))));

        AssertStockDroneCreationAccepted(fixture);
    }

    [TestMethod]
    [DataRow(false, "rating")]
    [DataRow(true, "rating")]
    [DataRow(false, "included")]
    [DataRow(true, "included")]
    [DataRow(false, "source")]
    [DataRow(true, "source")]
    [DataRow(false, "extra-detail")]
    [DataRow(true, "extra-detail")]
    [DataRow(false, "extra-modification")]
    [DataRow(true, "extra-modification")]
    [DataRow(false, "missing-modification")]
    [DataRow(true, "missing-modification")]
    public void StockDroneCreation_factory_configuration_must_match_source(bool career, string change)
    {
        var fixture = StockDroneCreationFixture(career);
        AssertStockDroneCreationAccepted(fixture);
        var mods = fixture.Vehicle.Element("mods")!;
        var factory = mods.Elements("mod").Single();
        switch (change)
        {
            case "rating": factory.SetElementValue("rating", 1); break;
            case "included": factory.SetElementValue("included", "False"); break;
            case "source": factory.SetElementValue("sourceid", "5acc99df-ffaf-4c43-93bc-07b552fc4c1c"); break;
            case "extra-detail": factory.Add(new XElement("bonus", new XElement("armor", 1))); break;
            case "extra-modification":
                var extra = new XElement(factory);
                extra.SetElementValue("guid", "1a6dd50b-b180-4f34-8d0d-f4af9dd56fd7");
                mods.Add(extra);
                break;
            case "missing-modification": factory.Remove(); break;
            default: Assert.Fail(change); break;
        }

        AssertStockDroneCreationRejected(fixture, career ? "drone-factory-modification-source-mismatch" : CreationDroneMismatch);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("invalid-boolean")]
    [DataRow("numeric-false")]
    [DataRow("duplicate")]
    [DataRow("attributed")]
    [DataRow("nested")]
    [DataRow("namespaced")]
    [DataRow("non-character-root")]
    public void StockDroneCreation_requires_a_plain_explicit_creation_lifecycle(string change)
    {
        var fixture = StockDroneCreationFixture(false);
        AssertStockDroneCreationAccepted(fixture);
        var created = fixture.Root.Element("created")!;
        switch (change)
        {
            case "missing": created.Remove(); break;
            case "invalid-boolean": created.Value = "unfinished"; break;
            case "numeric-false": created.Value = "0"; break;
            case "duplicate": fixture.Root.Add(new XElement(created)); break;
            case "attributed": created.SetAttributeValue("state", "creation"); break;
            case "nested": created.ReplaceNodes(new XElement("value", "false")); break;
            case "namespaced": created.Name = XName.Get("created", "urn:stock-drone-test"); break;
            case "non-character-root": fixture.Root.Name = "draft"; break;
            default: Assert.Fail(change); break;
        }

        // The scalar reader and chassis admission can reject different malformed
        // shapes. Each case changes only lifecycle data after a successful resolve.
        AssertStockDroneCreationRejected(fixture);
    }

    [TestMethod]
    [DataRow("mount")]
    [DataRow("loaded-mount")]
    [DataRow("autosoft")]
    public void StockDroneCreation_does_not_admit_career_equipment(string equipment)
    {
        var fixture = StockDroneCreationFixture(false);
        AssertStockDroneCreationAccepted(fixture);
        var saved = XElement.Parse(SessionDroneAttackLoadoutTests.AssignedFixture());
        var equipped = saved.Element("vehicles")!.Elements("vehicle").Single();
        if (equipment is "mount" or "loaded-mount")
        {
            var mount = new XElement(equipped.Element("weaponmounts")!.Elements("weaponmount").Single());
            var clip = mount.Element("weapons")!.Elements("weapon").Single().Element("clips")!.Elements("clip").Single();
            Assert.AreEqual("10", clip.Element("count")!.Value);
            if (equipment == "mount")
            {
                clip.SetElementValue("count", 0);
                clip.SetElementValue("id", Guid.Empty);
            }
            fixture.Vehicle.Element("weaponmounts")!.Add(mount);
            AssertStockDroneCreationRejected(fixture, CreationDroneMismatch);
        }
        else
        {
            var autosoft = new XElement(equipped.Element("gears")!.Elements("gear")
                .Single(row => row.Element("category")?.Value == "Autosofts"));
            fixture.Vehicle.Element("gears")!.Add(autosoft);
            AssertStockDroneCreationRejected(fixture, CreationDroneMismatch);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void StockDroneCreation_minor_damage_remains_career_only(bool career)
    {
        var fixture = StockDroneCreationFixture(career);
        AssertStockDroneCreationAccepted(fixture);
        fixture.Vehicle.SetElementValue("physicalcmfilled", 1);
        if (career)
            AssertStockDroneCreationAccepted(fixture);
        else
            AssertStockDroneCreationRejected(fixture, CreationDroneMismatch);
    }

    private static StockDroneCreationCase StockDroneCreationFixture(bool career)
    {
        // Use the maintained native profile and its real HAMG chassis/factory
        // sources. No copied chassis record or guard can make this fixture pass.
        var root = new XElement("character",
            new XElement("name", "Stock drone owner graph"),
            new XElement("settings", NativeSr5CreationProfiles.Priority),
            new XElement("buildmethod", CharacterCreationBuildMethods.Priority),
            new XElement(CharacterCreationLifestyleMechanicsRules.CapabilityElement, CharacterCreationLifestyleMechanicsRules.Capability),
            new XElement("customdatadirectorynames", new XElement("directoryname", NativeSr5CreationProfiles.PackageDirectory)),
            new XElement("metatype", "Human"),
            new XElement("created", career ? "true" : "false"),
            new XElement("improvements"), new XElement("vehicles"));
        string coreRoot = ReadyStockDrone.FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(coreRoot, coreRoot, null));
        var context = resolver.TryCreateContext(root.ToString(SaveOptions.DisableFormatting));
        Assert.IsNotNull(context);
        Assert.IsTrue(context!.TryResolveVehicleWorkshopCatalog(out var catalog));
        Assert.IsTrue(catalog.Binding.Exact);
        Assert.AreEqual(NativeSr5CreationProfiles.Priority, catalog.Binding.ProfileId);
        var chassis = catalog.Chassis.Single(row => row.SourceId.Value == Guid.Parse("79bf8059-3014-48f8-9bb0-ac3f81b732c3"));
        Assert.AreEqual("MCT Guppy", chassis.Name);
        Assert.AreEqual("HAMG", chassis.SourceBook);
        Assert.AreEqual(CharacterVehicleChassisKind.Drone, chassis.Kind);
        Assert.AreEqual(CharacterVehicleChassisPosture.Stock, chassis.Posture);
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Exact, chassis.ProjectionStatus);
        Assert.AreEqual(string.Empty, chassis.GmAuthorityDigest);
        Assert.AreEqual(Guid.Parse("354bd92f-dafc-42a4-979c-e3631be6cf45"), chassis.FactoryModifications.Single().SourceId.Value);
        Assert.IsTrue(context.TryResolveCareerSettingsProfile(out string settings, out _));
        Assert.IsTrue(CharacterSheetDerivedQuery.TryMetatype(root, context, out string metatype, out _, out Guid metatypeId));
        var vehicleId = Guid.Parse("45fe4823-6220-44ed-b964-a73ccfb411bf");
        var vehicle = CharacterVehicleStockSerializer.Create(chassis, new(vehicleId));
        root.Element("vehicles")!.Add(vehicle);
        return new(root, vehicle, context, XElement.Parse(metatype), XElement.Parse(settings), metatypeId, vehicleId, chassis);
    }

    private static void AssertStockDroneCreationAccepted(StockDroneCreationCase fixture)
    {
        string before = fixture.Root.ToString(SaveOptions.DisableFormatting);
        var checks = new List<Func<bool>>();
        var graph = CharacterSheetOwnerGraph.Resolve(fixture.Root, fixture.Context, checks,
            fixture.Metatype, fixture.Settings, fixture.MetatypeId, out var evidence);
        Assert.AreSame(graph, evidence);
        var vehicle = graph.Vehicles3474.Single();
        Assert.AreEqual(fixture.VehicleId, vehicle.OwnerId);
        Assert.AreEqual(fixture.Chassis.SourceId.Value, vehicle.SourceId);
        Assert.AreEqual(fixture.Chassis.Name, vehicle.Name);
        Assert.AreEqual(CharacterVehicleChassisKind.Drone, vehicle.Kind);
        Assert.AreEqual(fixture.Chassis.Handling, vehicle.Handling);
        Assert.AreEqual(fixture.Chassis.OffRoadHandling, vehicle.OffRoadHandling);
        Assert.AreEqual(fixture.Chassis.Body, vehicle.Body);
        Assert.AreEqual(fixture.Chassis.Armor, vehicle.Armor);
        Assert.IsFalse(string.IsNullOrEmpty(vehicle.SourceDigest));
        Assert.IsFalse(string.IsNullOrEmpty(graph.AuthorityDigest));
        Assert.IsTrue(checks.Count > 0);
        Assert.IsTrue(checks.All(check => check()), "The admitted graph must retain current source witnesses.");
        Assert.AreEqual(before, fixture.Root.ToString(SaveOptions.DisableFormatting));
    }

    private static void AssertStockDroneCreationRejected(StockDroneCreationCase fixture, string? code = null)
    {
        string before = fixture.Root.ToString(SaveOptions.DisableFormatting);
        var error = Assert.ThrowsExactly<InvalidDataException>(() =>
            CharacterSheetOwnerGraph.Resolve(fixture.Root, fixture.Context, [], fixture.Metatype,
                fixture.Settings, fixture.MetatypeId, out _));
        StringAssert.StartsWith(error.Message, code is null ? "sheet:" : "sheet:" + code + ":");
        Assert.AreEqual(before, fixture.Root.ToString(SaveOptions.DisableFormatting));
    }

    private sealed record StockDroneCreationCase(XElement Root, XElement Vehicle, ICharacterSourceDataContext Context,
        XElement Metatype, XElement Settings, Guid MetatypeId, Guid VehicleId, CharacterVehicleWorkshopChassisEntry Chassis);
}
