using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyMixedVehicles = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MixedStockVehicles_preserve_drone_limits_and_account_for_transport_capacity_in_both_orders(bool droneFirst)
    {
        var fixture = MixedStockVehiclesFixture(droneFirst);
        string before = fixture.Root.ToString(SaveOptions.DisableFormatting);
        var owners = ResolveMixedStockVehicles(fixture);
        Assert.AreEqual(2, owners.Vehicles3474.Count);
        Assert.AreEqual(4, (int)fixture.Transport.Element("seats")!);

        var native = owners.CurrentStockDroneNative11124(fixture.Root, fixture.Policy);
        Assert.IsNotNull(native);
        var limit = native.Limits.Single();
        Assert.AreEqual((Guid)fixture.Drone.Element("guid")!, limit.InstanceId);
        Assert.AreEqual(fixture.DroneChassis.Pilot, limit.Pilot);
        Assert.AreEqual(fixture.DroneChassis.Armor, limit.Armor);
        foreach (string field in new[] { "dronearmormultiplierenabled", "dronearmorflatnumber", "dronemods", "dronemodsmaximumpilot" })
            Assert.IsTrue(native.Consumes(field), field);

        var baseline = fixture with { Root = new XElement(fixture.Root) };
        baseline.Root.Element("vehicles")!.Elements("vehicle")
            .Single(v => (Guid)v.Element("guid")! == (Guid)fixture.Transport.Element("guid")!).Remove();
        var droneOwners = ResolveMixedStockVehicles(baseline);
        Assert.AreEqual(droneOwners.CurrentStockDroneNative11124(baseline.Root, baseline.Policy)!.Limits.Single(), limit);
        var capacity = owners.CurrentStockDroneCapacity11124(fixture.Root, out var consumed);
        var droneCapacity = droneOwners.CurrentStockDroneCapacity11124(baseline.Root, out _);
        var droneIds = fixture.Drone.DescendantsAndSelf().Elements("guid").Select(id => (Guid)id).ToHashSet();
        CollectionAssert.AreEquivalent(droneCapacity.ToArray(), capacity.Where(row => droneIds.Contains(row.InstanceId)).ToArray());

        var transportSlots = capacity.Where(row => row.InstanceId == (Guid)fixture.Transport.Element("guid")!).ToArray();
        bool rigger = fixture.Settings.Element("books")!.Elements("book").Any(book => book.Value == "R5");
        Assert.AreEqual(rigger ? Enum.GetValues<CharacterVehicleModificationCategory>().Length : 1, transportSlots.Length);
        Assert.IsTrue(transportSlots.All(row => row.Kind.StartsWith("Transport", StringComparison.Ordinal)
            && row.Available == 11 && row.Used == 0 && row.Remaining == 11));
        Assert.IsTrue(consumed.Contains(fixture.Transport));
        Assert.IsTrue(consumed.Contains(fixture.Transport.Element("armor")!));
        Assert.IsTrue(fixture.Transport.Element("gears")!.Elements("gear").All(consumed.Contains));
        Assert.IsTrue(owners.IsCurrentStockVehicleArmor11124(fixture.Root, fixture.Transport.Element("armor")!));
        Assert.IsTrue(owners.IsCurrentStockVehicleArmor11124(fixture.Root, fixture.Drone.Element("armor")!));

        Assert.IsTrue(CharacterCreationOriginalLoadout3478.TryEvaluateImported5696(fixture.Root, owners, out var stock));
        Assert.IsTrue(stock!.CapacityComplete);
        var evaluated = EvaluateMixedStockVehicles(fixture, owners);
        Assert.AreEqual(CharacterCreationCapacityBranch1432.SourceProvenStockCapacity, evaluated.CapacityBranch);
        Assert.AreEqual(CharacterCreationArmorEncumbranceBranch1432.NoEquippedArmor, evaluated.ArmorEncumbranceBranch);
        Assert.AreEqual(before, fixture.Root.ToString(SaveOptions.DisableFormatting));
    }

    [TestMethod]
    [DataRow("seats")]
    [DataRow("armor")]
    [DataRow("sourceid")]
    [DataRow("duplicate-id")]
    [DataRow("armor-attribute")]
    [DataRow("armor-namespace")]
    [DataRow("armor-duplicate")]
    [DataRow("factory-capacity")]
    [DataRow("modification")]
    public void MixedStockVehicles_reject_transport_owner_and_source_tampering(string change)
    {
        var fixture = MixedStockVehiclesFixture(false);
        _ = ResolveMixedStockVehicles(fixture);
        switch (change)
        {
            case "seats": fixture.Transport.SetElementValue("seats", 3); break;
            case "armor": fixture.Transport.SetElementValue("armor", 99); break;
            case "sourceid": fixture.Transport.SetElementValue("sourceid", Guid.NewGuid()); break;
            case "duplicate-id": fixture.Transport.SetElementValue("guid", fixture.Drone.Element("guid")!.Value); break;
            case "armor-attribute": fixture.Transport.Element("armor")!.SetAttributeValue("trusted", true); break;
            case "armor-namespace": fixture.Transport.Element("armor")!.Name = XName.Get("armor", "urn:tampered"); break;
            case "armor-duplicate": fixture.Transport.Add(new XElement(fixture.Transport.Element("armor")!)); break;
            case "factory-capacity": fixture.Transport.Element("gears")!.Elements("gear").First().SetElementValue("capacity", "999"); break;
            case "modification": fixture.Transport.Element("mods")!.Add(new XElement("mod", new XElement("name", "Spoof Chips"))); break;
        }
        string changed = fixture.Root.ToString(SaveOptions.DisableFormatting);
        Assert.ThrowsExactly<InvalidDataException>(() => ResolveMixedStockVehicles(fixture));
        Assert.AreEqual(changed, fixture.Root.ToString(SaveOptions.DisableFormatting));
    }

    [TestMethod]
    [DataRow("transport-slots")]
    [DataRow("transport-nested-armor")]
    [DataRow("transport-nested-gear")]
    [DataRow("unowned-armor")]
    public void MixedStockVehicles_do_not_consume_unproved_transport_capacity_or_nested_objects(string change)
    {
        var fixture = MixedStockVehiclesFixture(true);
        XElement? nestedArmor = null;
        switch (change)
        {
            case "transport-slots": fixture.Transport.SetElementValue("addslots", 999); break;
            case "transport-nested-armor":
                nestedArmor = new XElement("armor", 0);
                fixture.Transport.Add(new XElement("unclaimed", nestedArmor));
                break;
            case "transport-nested-gear": fixture.Transport.Add(new XElement("unclaimed", new XElement("gear"))); break;
            case "unowned-armor":
                nestedArmor = new XElement("armor", 0);
                fixture.Root.Add(new XElement("unclaimed", nestedArmor));
                break;
        }
        var owners = ResolveMixedStockVehicles(fixture);
        Assert.IsFalse(CharacterCreationOriginalLoadout3478.TryEvaluateImported5696(fixture.Root, owners, out _));
        if (change != "unowned-armor")
        {
            Assert.IsNull(owners.CurrentStockDroneNative11124(fixture.Root, fixture.Policy));
            _ = owners.CurrentStockDroneCapacity11124(fixture.Root, out var consumed);
            Assert.IsFalse(consumed.Contains(fixture.Transport));
            Assert.IsFalse(owners.IsCurrentStockVehicleArmor11124(fixture.Root, fixture.Transport.Element("armor")!));
        }
        if (nestedArmor is not null)
        {
            Assert.IsFalse(owners.IsCurrentStockVehicleArmor11124(fixture.Root, nestedArmor));
            var armor = CharacterCreationNativeLoadout1432.EvaluateGraph(fixture.Root, fixture.Policy, true,
                NativeSr5CreationProfiles.Priority, "", "", sourceOwners5925: owners);
            Assert.AreEqual(CharacterCreationArmorEncumbranceBranch1432.Unsupported, armor.ArmorEncumbranceBranch);
        }
    }

    [TestMethod]
    [DataRow("remove-transport")]
    [DataRow("remove-drone")]
    [DataRow("duplicate-transport")]
    [DataRow("extra-transport")]
    [DataRow("transport-slots")]
    [DataRow("drone-pilot")]
    [DataRow("replace-drone")]
    public void MixedStockVehicles_require_the_complete_unchanged_owned_vehicle_set(string change)
    {
        var fixture = MixedStockVehiclesFixture(false);
        var owners = ResolveMixedStockVehicles(fixture);
        Assert.IsNotNull(owners.CurrentStockDroneNative11124(fixture.Root, fixture.Policy));
        switch (change)
        {
            case "remove-transport": fixture.Transport.Remove(); break;
            case "remove-drone": fixture.Drone.Remove(); break;
            case "duplicate-transport": fixture.Root.Element("vehicles")!.Add(new XElement(fixture.Transport)); break;
            case "extra-transport":
                var extra = new XElement(fixture.Transport);
                extra.SetElementValue("guid", Guid.NewGuid());
                fixture.Root.Element("vehicles")!.Add(extra);
                break;
            case "transport-slots": fixture.Transport.SetElementValue("addslots", 999); break;
            case "drone-pilot": fixture.Drone.SetElementValue("pilot", 99); break;
            case "replace-drone":
                var replacement = new XElement(fixture.Drone);
                replacement.SetElementValue("sourceid", Guid.NewGuid());
                fixture.Drone.ReplaceWith(replacement);
                break;
        }
        Assert.IsNull(owners.CurrentStockDroneNative11124(fixture.Root, fixture.Policy));
        if (change == "transport-slots")
        {
            var error = Assert.ThrowsExactly<InvalidDataException>(() => owners.CurrentStockDroneCapacity11124(fixture.Root, out _));
            StringAssert.StartsWith(error.Message, "sheet:transport-capacity-owner-graph-mismatch:");
        }
    }

    [TestMethod]
    public void MixedStockVehicles_retain_drone_capacity_tamper_refusal()
    {
        var fixture = MixedStockVehiclesFixture(false);
        fixture.Drone.SetElementValue("addslots", 999);
        var owners = ResolveMixedStockVehicles(fixture);
        var error = Assert.ThrowsExactly<InvalidDataException>(() => owners.CurrentStockDroneCapacity11124(fixture.Root, out _));
        StringAssert.StartsWith(error.Message, "sheet:drone-capacity-saved-source-mismatch:");
    }

    [TestMethod]
    public void MixedStockVehicles_refuse_changed_calculations_and_expired_source_witnesses()
    {
        var fixture = MixedStockVehiclesFixture(true);
        var checks = new List<Func<bool>>();
        var owners = ResolveMixedStockVehicles(fixture, checks);
        var changed = new XElement(fixture.Root);
        var transport = changed.Element("vehicles")!.Elements("vehicle")
            .Single(v => (Guid)v.Element("guid")! == (Guid)fixture.Transport.Element("guid")!);
        transport.SetElementValue("seats", 3);
        Assert.IsFalse(owners.IsCurrentStockVehicleArmor11124(changed, transport.Element("armor")!));
        Assert.ThrowsExactly<InvalidDataException>(() => owners.CurrentStockDroneNative11124(changed, fixture.Policy));
        Assert.ThrowsExactly<InvalidDataException>(() => owners.CurrentStockDroneCapacity11124(changed, out _));

        checks.Add(() => false);
        Assert.IsFalse(owners.IsCurrentStockVehicleArmor11124(fixture.Root, fixture.Transport.Element("armor")!));
        Assert.ThrowsExactly<InvalidDataException>(() => owners.CurrentStockDroneNative11124(fixture.Root, fixture.Policy));
        Assert.ThrowsExactly<InvalidDataException>(() => owners.CurrentStockDroneCapacity11124(fixture.Root, out _));
    }

    [TestMethod]
    public void MixedStockVehicles_do_not_bypass_native_policy_or_ignore_rules_fences()
    {
        var fixture = MixedStockVehiclesFixture(false);
        var owners = ResolveMixedStockVehicles(fixture);
        var unresolved = fixture.Policy with { DroneMods = null };
        var error = Assert.ThrowsExactly<InvalidDataException>(() => owners.CurrentStockDroneNative11124(fixture.Root, unresolved));
        StringAssert.StartsWith(error.Message, "sheet:drone-native-policy-unresolved:");
        fixture.Root.SetElementValue("ignorerules", true);
        error = Assert.ThrowsExactly<InvalidDataException>(() => owners.CurrentStockDroneNative11124(fixture.Root, fixture.Policy));
        StringAssert.StartsWith(error.Message, "sheet:drone-native-owner-graph-mismatch:");
    }

    private static CharacterCreationNativeLoadoutProjection1432 EvaluateMixedStockVehicles(
        MixedStockVehiclesCase fixture, CharacterSheetOwnerGraph owners)
        => CharacterCreationNativeLoadout1432.EvaluateGraph(fixture.Root, fixture.Policy, true,
            NativeSr5CreationProfiles.Priority, "", "", importedOwners5696: owners, sourceOwners5925: owners);

    private static CharacterSheetOwnerGraph ResolveMixedStockVehicles(MixedStockVehiclesCase fixture, List<Func<bool>>? checks = null)
        => CharacterSheetOwnerGraph.Resolve(fixture.Root, fixture.Context, checks ?? [],
            fixture.Metatype, fixture.Settings, fixture.MetatypeId, out _);

    private static MixedStockVehiclesCase MixedStockVehiclesFixture(bool droneFirst)
    {
        var root = new XElement("character", new XElement("name", "Mixed stock vehicles"),
            new XElement("settings", NativeSr5CreationProfiles.Priority),
            new XElement("buildmethod", CharacterCreationBuildMethods.Priority),
            new XElement(CharacterCreationLifestyleMechanicsRules.CapabilityElement, CharacterCreationLifestyleMechanicsRules.Capability),
            new XElement("customdatadirectorynames", new XElement("directoryname", NativeSr5CreationProfiles.PackageDirectory)),
            new XElement("metatype", "Human"), new XElement("created", true),
            // The live stock evaluator appends reconciled effects after the
            // inventory. Preserve that order in its structural calculation graph.
            new XElement("vehicles"), new XElement("improvements"));
        string coreRoot = ReadyMixedVehicles.FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(coreRoot, coreRoot, null));
        var context = resolver.TryCreateContext(root.ToString(SaveOptions.DisableFormatting));
        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveVehicleWorkshopCatalog(out var catalog));
        Assert.IsTrue(catalog.Binding.Exact);
        var transportChassis = catalog.Chassis.Single(row => row.SourceId.Value == Guid.Parse("898906ec-f2b9-43a4-98ad-6f79230b9a0c"));
        var droneChassis = catalog.Chassis.Single(row => row.SourceId.Value == Guid.Parse("79bf8059-3014-48f8-9bb0-ac3f81b732c3"));
        Assert.AreEqual(4, transportChassis.Seats);
        Assert.AreEqual("Ford Americar (Sedan)", transportChassis.Name);
        Assert.AreEqual("SR5", transportChassis.SourceBook);
        Assert.AreEqual(CharacterVehicleChassisKind.Vehicle, transportChassis.Kind);
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Exact, transportChassis.ProjectionStatus);
        Assert.AreEqual("MCT Guppy", droneChassis.Name);
        Assert.AreEqual("HAMG", droneChassis.SourceBook);
        Assert.AreEqual(2, droneChassis.Pilot);
        Assert.AreEqual(CharacterVehicleChassisKind.Drone, droneChassis.Kind);
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Exact, droneChassis.ProjectionStatus);
        var transport = CharacterVehicleStockSerializer.Create(transportChassis, new(Guid.Parse("d867b80c-6719-4cec-8c43-138b919f4f04")));
        var drone = CharacterVehicleStockSerializer.Create(droneChassis, new(Guid.Parse("cc1da8b1-10cd-4bcc-9040-31c55cafef8e")));
        root.Element("vehicles")!.Add(droneFirst ? new[] { drone, transport } : new[] { transport, drone });
        Assert.IsTrue(context.TryResolveCareerSettingsProfile(out string settingsXml, out _));
        Assert.IsTrue(CharacterSheetDerivedQuery.TryMetatype(root, context, out string metatype, out _, out Guid metatypeId));
        var settings = XElement.Parse(settingsXml);
        Assert.IsTrue(CharacterCreationNativeLoadout1432.TryReadPolicy(new XElement("setting", settings.Nodes()), out var policy));
        Assert.AreEqual(false, policy!.NoArmorEncumbrance);
        Assert.AreEqual(true, policy.EnforceCapacity);
        return new(root, transport, drone, droneChassis, context, XElement.Parse(metatype), settings, metatypeId, policy);
    }

    private sealed record MixedStockVehiclesCase(XElement Root, XElement Transport, XElement Drone,
        CharacterVehicleWorkshopChassisEntry DroneChassis, ICharacterSourceDataContext Context,
        XElement Metatype, XElement Settings, Guid MetatypeId, CharacterCreationNativeLoadoutPolicy1432 Policy);
}
