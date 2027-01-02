using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;
using System.Xml.Linq;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterVehicleWorkshopSourceResolverTests
{
    private const string StandardProfileId = "223a11ff-80e0-428b-89a9-6ef1c243b8b6";
    private const string FullHouseProfileId = "67e25032-2a4e-42ca-97fa-69f7f608236c";
    private const string LegacyFactorySlotsWarning = "A nested factory add-slots instruction is not projected by this increment.";

    [TestMethod]
    public void Repeated_factory_rows_preserve_each_instruction_and_historical_variant()
    {
        var (vehicles, gear, modification) = RepeatedFactorySources();
        CharacterVehicleWorkshopCatalog catalog = ProjectFactorySources(vehicles.Reverse().ToArray(), gear, modification);
        Assert.HasCount(2, catalog.Chassis);
        for (int vehicleIndex = 0; vehicleIndex < vehicles.Length; vehicleIndex++)
        {
            var chassis = catalog.Chassis[vehicleIndex];
            Assert.AreEqual(Guid.Parse(vehicles[vehicleIndex].Element("id")!.Value), chassis.SourceId.Value);
            Assert.AreEqual(chassis with
            {
                ModificationSlots = 6,
                ProjectionStatus = CharacterVehicleWorkshopProjectionStatus.Exact,
                UnsupportedReason = string.Empty,
                LegacyVariantProjection = new(4, CharacterVehicleWorkshopProjectionStatus.Unsupported, LegacyFactorySlotsWarning),
                LegacyCategoryProjection = new(6, CharacterVehicleWorkshopProjectionStatus.Exact, string.Empty)
            }, chassis);
            Assert.HasCount(3, chassis.FactoryGears);
            Assert.HasCount(3, chassis.FactoryModifications);
            XElement[] gearInstructions = vehicles[vehicleIndex].Element("gears")!.Elements().ToArray();
            XElement[] modInstructions = vehicles[vehicleIndex].Element("mods")!.Elements()
                .Where(element => element.Name != "addslots").ToArray();
            for (int ordinal = 0; ordinal < 3; ordinal++)
            {
                bool alternate = ordinal == 2;
                string gearInstructionDigest = XmlDigest(gearInstructions[ordinal]);
                var gearId = new CharacterVehicleFactoryGearSourceId(Guid.Parse(gear.Element("id")!.Value));
                var expectedGear = new CharacterVehicleWorkshopFactoryGearEntry(
                    CharacterVehicleWorkshopRules.DeriveFactoryGearProjectionId(
                        chassis.SourceId, gearId, ordinal, gearInstructionDigest),
                    chassis.SourceId, ordinal, gearId, "Factory Gear", "General",
                    alternate ? "5/[0]" : "8/[2]", alternate ? "[0]" : "[1]", "2", "6",
                    alternate ? 6 : 2, alternate ? 1m : 2m,
                    new(3, CharacterVehicleWorkshopLegality.Restricted, false), "0.25", "SR5", "42",
                    !alternate, XmlDigest(gear), gearInstructionDigest,
                    CharacterVehicleWorkshopProjectionStatus.Exact, string.Empty);
                Assert.AreEqual(expectedGear, chassis.FactoryGears[ordinal]);

                string modInstructionDigest = XmlDigest(modInstructions[ordinal]);
                var modId = new CharacterVehicleFactoryModificationSourceId(Guid.Parse(modification.Element("id")!.Value));
                var expectedMod = new CharacterVehicleWorkshopFactoryModificationEntry(
                    CharacterVehicleWorkshopRules.DeriveFactoryModificationInstructionId(
                        chassis.SourceId, modId, ordinal, modInstructionDigest),
                    chassis.SourceId, ordinal, modId, "Factory Mod", "Body", "", "1", "[1]",
                    alternate ? 4 : 2, "4", "String_Rating", 0,
                    new(2, CharacterVehicleWorkshopLegality.Legal, false), "25", "", "SR5", "43", "", "",
                    0m, 0m, "", false, XmlDigest(modification), modInstructionDigest,
                    CharacterVehicleWorkshopProjectionStatus.Exact, string.Empty);
                Assert.AreEqual(expectedMod, chassis.FactoryModifications[ordinal]);
            }
        }
        Assert.AreEqual(6, catalog.Chassis.SelectMany(row => row.FactoryGears).Select(row => row.ProjectionId).Distinct().Count());
        Assert.AreEqual(6, catalog.Chassis.SelectMany(row => row.FactoryModifications).Select(row => row.InstructionId).Distinct().Count());
        Assert.AreEqual(catalog.DeclaredCatalogDigest, ProjectFactorySources(vehicles, gear, modification).DeclaredCatalogDigest);
    }

    [TestMethod]
    public void Factory_reuse_observes_mutations_between_chassis_callbacks_and_projection_calls()
    {
        var (vehicles, gear, modification) = RepeatedFactorySources();
        var before = ProjectFactorySources(vehicles, gear, modification);
        string originalGearDigest = XmlDigest(gear);
        string originalModDigest = XmlDigest(modification);
        int observations = 0;
        var changed = ProjectFactorySources(vehicles, gear, modification, _ =>
        {
            if (++observations == 4) // Gear, modification, first chassis, second chassis.
            {
                gear.Element("rating")!.Value = "3";
                gear.Element("capacity")!.Value = "9/[3]";
                modification.Element("slots")!.Value = "2";
                modification.Element("rating")!.Value = "1";
                modification.Element("cost")!.Value = "80";
                vehicles[1].Element("gears")!.Elements().First().SetAttributeValue("qty", "4");
            }
            return true;
        });
        Assert.AreEqual(4, observations);
        CollectionAssert.AreEqual(before.Chassis[0].FactoryGears.ToArray(), changed.Chassis[0].FactoryGears.ToArray());
        CollectionAssert.AreEqual(before.Chassis[0].FactoryModifications.ToArray(), changed.Chassis[0].FactoryModifications.ToArray());
        var second = changed.Chassis[1];
        Assert.AreEqual("9/[3]", second.FactoryGears[0].Capacity);
        Assert.AreEqual(4m, second.FactoryGears[0].Quantity);
        Assert.AreEqual(2m, second.FactoryGears[1].Quantity);
        Assert.AreEqual(3, second.FactoryGears[2].Rating);
        Assert.AreNotEqual(before.Chassis[1].FactoryGears[0].InstructionNodeDigest, second.FactoryGears[0].InstructionNodeDigest);
        Assert.AreNotEqual(before.Chassis[1].FactoryGears[0].ProjectionId, second.FactoryGears[0].ProjectionId);
        foreach (var row in second.FactoryModifications)
        {
            Assert.AreEqual("2", row.Slots);
            Assert.AreEqual("80", row.Cost);
            Assert.AreEqual(1, row.Rating);
            Assert.AreEqual(originalModDigest, row.SourceNodeDigest);
        }
        // Source digests are captured at source enumeration, while fields are
        // read after each chassis callback. Preserve that existing distinction.
        foreach (var row in second.FactoryGears) Assert.AreEqual(originalGearDigest, row.SourceNodeDigest);
        var fresh = ProjectFactorySources(vehicles, gear, modification);
        foreach (var chassis in fresh.Chassis)
        {
            Assert.AreEqual("9/[3]", chassis.FactoryGears[0].Capacity);
            foreach (var row in chassis.FactoryGears) Assert.AreEqual(XmlDigest(gear), row.SourceNodeDigest);
            foreach (var row in chassis.FactoryModifications) Assert.AreEqual(XmlDigest(modification), row.SourceNodeDigest);
        }
        Assert.AreNotEqual(originalGearDigest, XmlDigest(gear));
        Assert.AreNotEqual(originalModDigest, XmlDigest(modification));
        foreach (var compute in new Func<CharacterVehicleWorkshopCatalog, string>[]
        {
            CharacterVehicleWorkshopRules.ComputeCatalogDigest,
            CharacterVehicleWorkshopRules.ComputeLegacySlotCatalogDigest,
            CharacterVehicleWorkshopRules.ComputeLegacyVariantCatalogDigest,
            CharacterVehicleWorkshopRules.ComputeLegacyCategoryCatalogDigest
        })
        {
            Assert.AreNotEqual(compute(before), compute(changed));
            Assert.AreNotEqual(compute(changed), compute(fresh));
        }
    }

    [TestMethod]
    public void Repeated_negative_factory_rows_keep_exact_warnings_in_every_variant()
    {
        var (vehicles, gear, modification) = RepeatedFactorySources();
        gear.Element("rating")!.Value = "-1";
        modification.Element("slots")!.Value = "-1";
        foreach (var vehicle in vehicles)
        {
            foreach (var instruction in vehicle.Element("gears")!.Elements().Take(2)) instruction.SetAttributeValue("qty", "-1");
            foreach (var instruction in vehicle.Element("mods")!.Elements("name")) instruction.SetAttributeValue("rating", "-1");
        }
        const string gearReason = "The factory gear maximum rating is not one fixed non-negative integer.";
        const string quantityReason = "The factory gear quantity is not one fixed positive number.";
        const string modReason = "The factory modification slots is not one fixed non-negative integer.";
        const string ratingReason = "The factory modification rating is not one fixed non-negative integer.";
        string[] gearReasons = [gearReason + " " + quantityReason, gearReason + " " + quantityReason, gearReason];
        string[] modReasons = [ratingReason + " " + modReason, ratingReason + " " + modReason, modReason];
        string common = string.Join(" ", gearReasons.Select((reason, index) => $"Factory gear #{index + 1} (Factory Gear) is unsupported: {reason}")
            .Concat(modReasons.Select((reason, index) => $"Factory modification #{index + 1} (Factory Mod) is unsupported: {reason}")));
        foreach (var chassis in ProjectFactorySources(vehicles, gear, modification).Chassis)
        {
            CollectionAssert.AreEqual(gearReasons, chassis.FactoryGears.Select(row => row.UnsupportedReason).ToArray());
            CollectionAssert.AreEqual(modReasons, chassis.FactoryModifications.Select(row => row.UnsupportedReason).ToArray());
            Assert.IsTrue(chassis.FactoryGears.All(row => row.ProjectionStatus == CharacterVehicleWorkshopProjectionStatus.Unsupported));
            Assert.IsTrue(chassis.FactoryModifications.All(row => row.ProjectionStatus == CharacterVehicleWorkshopProjectionStatus.Unsupported));
            Assert.AreEqual(chassis with
            {
                ProjectionStatus = CharacterVehicleWorkshopProjectionStatus.Unsupported,
                UnsupportedReason = common,
                LegacyVariantProjection = new(4, CharacterVehicleWorkshopProjectionStatus.Unsupported, LegacyFactorySlotsWarning + " " + common),
                LegacyCategoryProjection = new(6, CharacterVehicleWorkshopProjectionStatus.Unsupported, common)
            }, chassis);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Invalid_factory_containers_do_not_gain_the_legacy_nested_slots_warning(bool duplicate)
    {
        var (vehicles, gear, modification) = RepeatedFactorySources();
        foreach (var vehicle in vehicles)
        {
            vehicle.Element("gears")!.SetAttributeValue("unexpected", "true");
            if (duplicate) vehicle.Add(new XElement(vehicle.Element("mods")!));
            else vehicle.Element("mods")!.SetAttributeValue("unexpected", "true");
        }
        const string containerWarnings = "The factory gear container is ambiguous or contains unsupported content. "
            + "The factory modification container is ambiguous or contains unsupported content.";
        string legacyReason = (duplicate ? "Source fields are ambiguous because they occur more than once: mods. " : "")
            + containerWarnings;
        foreach (var chassis in ProjectFactorySources(vehicles, gear, modification).Chassis)
        {
            Assert.HasCount(0, chassis.FactoryGears);
            Assert.HasCount(0, chassis.FactoryModifications);
            Assert.AreEqual(chassis with
            {
                ModificationSlots = 4,
                ProjectionStatus = CharacterVehicleWorkshopProjectionStatus.Unsupported,
                UnsupportedReason = legacyReason + " The source mods/addslots container is ambiguous or unsupported.",
                LegacyVariantProjection = new(4, CharacterVehicleWorkshopProjectionStatus.Unsupported, legacyReason),
                LegacyCategoryProjection = new(4, CharacterVehicleWorkshopProjectionStatus.Unsupported,
                    legacyReason + " The source mods/addslots container is ambiguous or unsupported.")
            }, chassis);
        }
    }

    private static (XElement[] Vehicles, XElement Gear, XElement Modification) RepeatedFactorySources()
    {
        XElement first = XElement.Parse("""
            <vehicle><id>11111111-1111-4111-8111-111111111111</id><name>Factory Vehicle</name>
            <page>1</page><source>SR5</source><accel>1</accel><armor>1</armor><avail>0</avail><body>4</body>
            <category>Cars</category><cost>1000</cost><handling>1</handling><pilot>1</pilot><sensor>1</sensor>
            <speed>1</speed><seats>1</seats><gears>
            <gear rating="1" qty="2" consumecapacity="true"><name>Factory Gear</name></gear>
            <gear rating="1" qty="2" consumecapacity="true"><name>Factory Gear</name></gear>
            <gear rating="9"><id>22222222-2222-4222-8222-222222222221</id><capacity>5/[3]</capacity></gear></gears>
            <mods><name rating="2">Factory Mod</name><name rating="2">Factory Mod</name>
            <mod><name>Factory Mod</name><rating>9</rating></mod><addslots>2</addslots></mods></vehicle>
            """);
        XElement second = new(first);
        second.Element("id")!.Value = "11111111-1111-4111-8111-111111111112";
        XElement gear = XElement.Parse("""
            <gear><id>22222222-2222-4222-8222-222222222221</id><name>Factory Gear</name><category>General</category>
            <rating>6</rating><minrating>2</minrating><source>SR5</source><page>42</page><avail>3R</avail>
            <capacity>8/[2]</capacity><armorcapacity>[1]</armorcapacity><cost>10</cost><weight>0.25</weight></gear>
            """);
        XElement modification = XElement.Parse("""
            <mod><id>33333333-3333-4333-8333-333333333331</id><name>Factory Mod</name><page>43</page>
            <source>SR5</source><avail>2</avail><category>Body</category><cost>25</cost><rating>4</rating>
            <slots>1</slots><capacity>[1]</capacity></mod>
            """);
        return ([first, second], gear, modification);
    }

    private static string XmlDigest(XElement element)
        => CharacterVehicleWorkshopRules.ComputeCharacterDigest(element.ToString(SaveOptions.DisableFormatting));

    private static CharacterVehicleWorkshopCatalog ProjectFactorySources(
        XElement[] vehicles, XElement gear, XElement modification, Func<string, bool>? enabled = null)
    {
        string digest = new('a', 64);
        Assert.IsTrue(CharacterVehicleWorkshopCatalogProjector.TryProject(
            "profile", digest, digest, digest, digest, digest, false, false, 1m, false, 1m,
            vehicles, [gear], [modification], [], enabled ?? (_ => true), out var catalog));
        return catalog;
    }

    [TestMethod]
    [DataRow("source")]
    [DataRow("id")]
    [DataRow("name")]
    public void Scalar_identity_reads_keep_exact_names_and_observe_live_source_mutations(string field)
    {
        XElement vehicle = XElement.Parse("""
            <vehicle><id>11111111-1111-4111-8111-111111111111</id><name>Factory Vehicle</name>
            <page>1</page><source>SR5</source><accel>1</accel><armor>1</armor><avail>0</avail><body>4</body>
            <category>Cars</category><cost>1000</cost><handling>1</handling><pilot>1</pilot><sensor>1</sensor>
            <speed>1</speed><seats>1</seats></vehicle>
            """, LoadOptions.PreserveWhitespace);
        XElement scalar = vehicle.Element(field)!;
        string original = scalar.Value;
        XElement lookalike = new(XName.Get(field, "urn:lookalike"), "ignored");
        vehicle.AddFirst(lookalike, new XText("\n"), new XComment("before the exact field"));
        string digest = new('a', 64);
        int observations = 0;
        Action? onSource = null;

        bool Project(out CharacterVehicleWorkshopCatalog catalog)
        {
            observations = 0;
            return CharacterVehicleWorkshopCatalogProjector.TryProject(
                "profile", digest, digest, digest, digest, digest, false,
                false, 1m, false, 1m, [vehicle], [], [], [], book =>
                {
                    Assert.AreEqual("SR5", book);
                    observations++;
                    onSource?.Invoke();
                    return true;
                }, out catalog);
        }

        void RefusesIdentity()
        {
            Assert.IsFalse(Project(out _));
            Assert.AreEqual(field == "source" ? 0 : 1, observations);
        }

        Assert.IsTrue(Project(out var namespaced));
        Assert.AreEqual(1, observations);
        var chassis = namespaced.Chassis.Single();
        Assert.AreEqual(Guid.Parse("11111111-1111-4111-8111-111111111111"), chassis.SourceId.Value);
        Assert.AreEqual("Factory Vehicle", chassis.Name);
        Assert.AreEqual("SR5", chassis.SourceBook);
        Assert.AreEqual(1000m, chassis.Cost);
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Unsupported, chassis.ProjectionStatus);

        scalar.Remove();
        RefusesIdentity(); // A namespaced lookalike cannot supply the missing scalar.
        vehicle.Add(scalar);
        lookalike.Remove();
        Assert.IsTrue(Project(out var exact));
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Exact, exact.Chassis.Single().ProjectionStatus);

        XElement duplicate = new(scalar);
        vehicle.Add(new XComment("between matching fields"), new XText("\n"),
            new XProcessingInstruction("test", "scalar"), duplicate);
        RefusesIdentity();
        duplicate.Remove();

        scalar.SetAttributeValue("unexpected", "1");
        RefusesIdentity();
        scalar.RemoveAttributes();
        scalar.Add(new XElement("nested"));
        RefusesIdentity();
        scalar.Value = " " + original;
        RefusesIdentity();
        scalar.Value = original;

        onSource = () =>
        {
            vehicle.Element("name")!.Value = "Changed Vehicle";
            vehicle.Element("cost")!.Value = "123.50";
        };
        Assert.IsTrue(Project(out var changed));
        Assert.AreEqual(1, observations);
        Assert.AreEqual("Changed Vehicle", changed.Chassis.Single().Name);
        Assert.AreEqual(123.50m, changed.Chassis.Single().Cost);
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Exact, changed.Chassis.Single().ProjectionStatus);

        onSource = () => vehicle.Add(new XElement("name", "Late Duplicate"));
        Assert.IsFalse(Project(out _));
        Assert.AreEqual(1, observations);
    }

    [TestMethod]
    public void Factory_source_digests_preserve_fresh_xml_across_writer_buffer_reuse()
    {
        XElement vehicle = XElement.Parse("""
            <vehicle><id>11111111-1111-4111-8111-111111111111</id><name>Factory Vehicle</name>
            <page>1</page><source>SR5</source><accel>1</accel><armor>1</armor><avail>0</avail><body>4</body>
            <category>Cars</category><cost>1000</cost><handling>1</handling><pilot>1</pilot><sensor>1</sensor>
            <speed>1</speed><seats>1</seats><gears><gear><name>First Gear</name></gear><gear><name>Second Gear</name></gear></gears>
            <mods><name>First Mod</name><name>Second Mod</name></mods></vehicle>
            """);
        XElement Gear(string id, string name) => XElement.Parse($"""
            <gear><id>{id}</id><name>{name}</name><category>General</category><rating>0</rating>
            <source>SR5</source><page>1</page><avail>0</avail><capacity>[0]</capacity><armorcapacity>[0]</armorcapacity><cost>1</cost></gear>
            """, LoadOptions.PreserveWhitespace);
        XElement Mod(string id, string name) => XElement.Parse($"""
            <mod><id>{id}</id><name>{name}</name><page>1</page><source>SR5</source><avail>0</avail>
            <category>Body</category><cost>0</cost><rating>0</rating><slots>0</slots></mod>
            """, LoadOptions.PreserveWhitespace);
        XElement[] gears = [Gear("22222222-2222-4222-8222-222222222221", "First Gear"),
            Gear("22222222-2222-4222-8222-222222222222", "Second Gear")];
        XElement[] mods = [Mod("33333333-3333-4333-8333-333333333331", "First Mod"),
            Mod("33333333-3333-4333-8333-333333333332", "Second Mod")];
        // Namespace scopes, escaping, CDATA, whitespace and a long-then-short
        // value must retain XElement's exact encoding, even for unsupported rows.
        gears[0].Add(new XElement(XName.Get("extra", "urn:first"), new XCData("<&ä\r\n" + new string('x', 8192))));
        gears[1].Add(new XElement(XName.Get("extra", "urn:second"), "\"&<>\r\nä"));
        mods[0].Add(new XComment("first"));
        mods[1].Add(new XElement("extra", new XCData("last")));
        string digest = new('a', 64);
        int observations = 0;
        bool Enabled(string _)
        {
            // A source predicate is a caller callback. Its mutation must be
            // serialized afresh after the predicate, never served from a memo.
            if (++observations == 2) gears[1].Element("cost")!.Value = "2";
            return true;
        }
        Assert.IsTrue(CharacterVehicleWorkshopCatalogProjector.TryProject(
            "profile", digest, digest, digest, digest, digest, false,
            false, 1m, false, 1m, [vehicle], gears, mods, [], Enabled, out var catalog));
        Assert.AreEqual(5, observations);
        var chassis = catalog.Chassis.Single();
        Assert.HasCount(2, chassis.FactoryGears);
        Assert.HasCount(2, chassis.FactoryModifications);
        foreach (var source in gears)
            Assert.AreEqual(CharacterVehicleWorkshopRules.ComputeCharacterDigest(source.ToString(SaveOptions.DisableFormatting)),
                chassis.FactoryGears.Single(row => row.SourceId.Value == Guid.Parse(source.Element("id")!.Value)).SourceNodeDigest);
        foreach (var source in mods)
            Assert.AreEqual(CharacterVehicleWorkshopRules.ComputeCharacterDigest(source.ToString(SaveOptions.DisableFormatting)),
                chassis.FactoryModifications.Single(row => row.SourceId.Value == Guid.Parse(source.Element("id")!.Value)).SourceNodeDigest);
    }

    [TestMethod]
    public void Effective_profile_projects_enabled_vehicle_drone_mod_and_mount_rows_with_exact_binding()
    {
        ICharacterSourceDataContext context = CreateContext(FullHouseCharacterXml());

        Assert.IsTrue(context.TryResolveVehicleWorkshopCatalog(out CharacterVehicleWorkshopCatalog catalog));
        Assert.IsTrue(catalog.Binding.Exact);
        Assert.AreEqual(CharacterVehicleWorkshopRules.RulesetId, catalog.Binding.RulesetId);
        Assert.AreEqual(FullHouseProfileId, catalog.Binding.ProfileId);
        Assert.AreEqual(CharacterVehicleWorkshopRules.SemanticsVersion, catalog.Binding.SemanticsVersion);
        Assert.IsTrue(CharacterVehicleWorkshopRules.IsCanonicalDigest(catalog.Binding.ProfileDigest));
        Assert.IsTrue(CharacterVehicleWorkshopRules.IsCanonicalDigest(catalog.Binding.VehiclesDigest));
        Assert.IsTrue(CharacterVehicleWorkshopRules.IsCanonicalDigest(catalog.Binding.WeaponsDigest));
        Assert.IsTrue(CharacterVehicleWorkshopRules.IsCanonicalDigest(catalog.Binding.GearDigest));
        Assert.IsTrue(CharacterVehicleWorkshopRules.IsCanonicalDigest(catalog.Binding.OverlayDigest));
        Assert.AreEqual(
            CharacterVehicleWorkshopRules.ComputeCatalogDigest(catalog),
            catalog.DeclaredCatalogDigest);
        Assert.IsGreaterThan(100, catalog.Chassis.Count);
        Assert.IsGreaterThan(100, catalog.Modifications.Count);
        Assert.IsGreaterThan(10, catalog.WeaponMountComponents.Count);
        Assert.IsTrue(catalog.Chassis.Any(item => item.Kind == CharacterVehicleChassisKind.Vehicle));
        Assert.IsTrue(catalog.Chassis.Any(item => item.Kind == CharacterVehicleChassisKind.Drone));
        Assert.IsTrue(catalog.Chassis.Any(item =>
            item.ProjectionStatus == CharacterVehicleWorkshopProjectionStatus.Exact));
        Assert.IsTrue(catalog.Modifications.Any(item =>
            item.ProjectionStatus == CharacterVehicleWorkshopProjectionStatus.Exact));
        Assert.IsTrue(catalog.WeaponMountComponents.Any(item =>
            item.ProjectionStatus == CharacterVehicleWorkshopProjectionStatus.Exact));
    }

    [TestMethod]
    public void Supported_factory_children_are_typed_while_prompts_nested_rows_and_mount_constraints_fail_closed()
    {
        ICharacterSourceDataContext context = CreateContext(FullHouseCharacterXml());
        Assert.IsTrue(context.TryResolveVehicleWorkshopCatalog(out CharacterVehicleWorkshopCatalog catalog));

        CharacterVehicleWorkshopChassisEntry scoot = catalog.Chassis.Single(item =>
            item.Name == "Dodge Scoot (Scooter)");
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Exact, scoot.ProjectionStatus,
            scoot.UnsupportedReason);
        Assert.HasCount(1, scoot.FactoryGears);
        CharacterVehicleWorkshopFactoryGearEntry sensor = scoot.FactoryGears.Single();
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Exact, sensor.ProjectionStatus,
            sensor.UnsupportedReason);
        Assert.AreEqual(Guid.Parse("2ca81a10-d0f7-4b39-ac93-a84f2f69f9d9"), sensor.SourceId.Value);
        Assert.AreEqual("Sensor Array", sensor.Name);
        Assert.AreEqual(2, sensor.Rating);
        Assert.AreEqual("8", sensor.MaximumRating);
        Assert.AreEqual("8/[0]", sensor.Capacity);
        Assert.AreEqual("[0]", sensor.ArmorCapacity);
        Assert.IsTrue(CharacterVehicleWorkshopRules.IsCanonicalDigest(sensor.SourceNodeDigest));
        Assert.IsTrue(CharacterVehicleWorkshopRules.IsCanonicalDigest(sensor.InstructionNodeDigest));
        Assert.AreEqual(
            CharacterVehicleWorkshopRules.DeriveFactoryGearProjectionId(
                scoot.SourceId, sensor.SourceId, sensor.Ordinal, sensor.InstructionNodeDigest),
            sensor.ProjectionId);

        Assert.HasCount(1, scoot.FactoryModifications);
        CharacterVehicleWorkshopFactoryModificationEntry economy = scoot.FactoryModifications.Single();
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Exact, economy.ProjectionStatus,
            economy.UnsupportedReason);
        Assert.AreEqual(Guid.Parse("20083c34-5008-4647-9d9e-9ed230e4efe1"), economy.SourceId.Value);
        Assert.AreEqual("Improved Economy", economy.Name);
        Assert.AreEqual("2", economy.Slots);
        Assert.AreEqual(0, economy.Rating);
        Assert.AreEqual("0", economy.MaximumRating);
        Assert.AreEqual("7500", economy.Cost);
        Assert.IsTrue(CharacterVehicleWorkshopRules.IsCanonicalDigest(economy.SourceNodeDigest));
        Assert.IsTrue(CharacterVehicleWorkshopRules.IsCanonicalDigest(economy.InstructionNodeDigest));
        Assert.AreEqual(
            CharacterVehicleWorkshopRules.DeriveFactoryModificationInstructionId(
                scoot.SourceId, economy.SourceId, economy.Ordinal, economy.InstructionNodeDigest),
            economy.InstructionId);

        CharacterVehicleWorkshopFactoryGearEntry promptDriven = catalog.Chassis
            .SelectMany(item => item.FactoryGears)
            .First(item => item.UnsupportedReason.Contains("select", StringComparison.Ordinal));
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Unsupported, promptDriven.ProjectionStatus);

        CharacterVehicleWorkshopFactoryModificationEntry promptModification = catalog.Chassis
            .SelectMany(item => item.FactoryModifications)
            .First(item => item.UnsupportedReason.Contains("select", StringComparison.Ordinal));
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Unsupported, promptModification.ProjectionStatus);

        CharacterVehicleWorkshopFactoryModificationEntry nestedModification = catalog.Chassis
            .SelectMany(item => item.FactoryModifications)
            .First(item => item.UnsupportedReason.Contains("Nested", StringComparison.Ordinal));
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Unsupported, nestedModification.ProjectionStatus);

        CharacterVehicleWorkshopFactoryModificationEntry dynamicModification = catalog.Chassis
            .Single(item => item.Name == "Horizon-Doble Revolution")
            .FactoryModifications.Single(item => item.Name == "Smart Tires");
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Unsupported, dynamicModification.ProjectionStatus);
        StringAssert.Contains(dynamicModification.UnsupportedReason, "rating");
        StringAssert.Contains(dynamicModification.UnsupportedReason, "required");

        CharacterVehicleWorkshopModificationEntry smartTires = catalog.Modifications.Single(item =>
            item.Name == "Smart Tires");
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Unsupported, smartTires.ProjectionStatus);
        StringAssert.Contains(smartTires.UnsupportedReason, "rating");
        StringAssert.Contains(smartTires.UnsupportedReason, "required");

        CharacterVehicleWeaponMountComponentEntry lightMount = catalog.WeaponMountComponents.Single(item =>
            item.Name == "Light" && item.Kind == CharacterVehicleWeaponMountComponentKind.Size);
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Unsupported, lightMount.ProjectionStatus);
        StringAssert.Contains(lightMount.UnsupportedReason, "forbidden");
        StringAssert.Contains(lightMount.UnsupportedReason, "weaponcategories");
    }

    [TestMethod]
    public void Ambiguous_factory_modification_name_reference_is_retained_but_fails_closed()
    {
        XElement vehicle = XElement.Parse("""
            <vehicle><id>11111111-1111-4111-8111-111111111111</id><name>Ambiguous Factory Vehicle</name>
            <page>1</page><source>SR5</source><accel>1</accel><armor>1</armor><avail>0</avail><body>4</body>
            <category>Cars</category><cost>1000</cost><handling>1</handling><pilot>1</pilot><sensor>1</sensor>
            <speed>1</speed><seats>1</seats><mods><name>Duplicate Factory Mod</name></mods></vehicle>
            """);
        XElement first = XElement.Parse("""
            <mod><id>22222222-2222-4222-8222-222222222221</id><name>Duplicate Factory Mod</name><page>1</page>
            <source>SR5</source><avail>0</avail><category>Body</category><cost>0</cost><rating>0</rating><slots>0</slots></mod>
            """);
        XElement second = XElement.Parse("""
            <mod><id>22222222-2222-4222-8222-222222222222</id><name>Duplicate Factory Mod</name><page>1</page>
            <source>SR5</source><avail>0</avail><category>Body</category><cost>0</cost><rating>0</rating><slots>0</slots></mod>
            """);
        string digest = new('a', 64);

        Assert.IsTrue(CharacterVehicleWorkshopCatalogProjector.TryProject(
            "profile", digest, digest, digest, digest, digest, false,
            false, 1m, false, 1m, [vehicle], [], [first, second], [], _ => true,
            out CharacterVehicleWorkshopCatalog catalog));

        CharacterVehicleWorkshopFactoryModificationEntry projected = catalog.Chassis.Single()
            .FactoryModifications.Single();
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Unsupported, projected.ProjectionStatus);
        StringAssert.Contains(projected.UnsupportedReason, "does not resolve to one");
        Assert.AreEqual(Guid.Empty, projected.SourceId.Value);
        Assert.IsTrue(CharacterVehicleWorkshopRules.IsCanonicalDigest(projected.InstructionNodeDigest));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(9)]
    public void Factory_gear_references_use_ordinal_names_and_projection_local_sources(int extraRows)
    {
        const string firstId = "22222222-2222-4222-8222-222222222221";
        const string secondId = "22222222-2222-4222-8222-222222222222";
        XElement vehicle = XElement.Parse($"""
            <vehicle><id>11111111-1111-4111-8111-111111111111</id><name>Factory Vehicle</name>
            <page>1</page><source>SR5</source><accel>1</accel><armor>1</armor><avail>0</avail><body>4</body>
            <category>Cars</category><cost>1000</cost><handling>1</handling><pilot>1</pilot><sensor>1</sensor>
            <speed>1</speed><seats>1</seats><gears><gear><name>Factory Gear</name></gear>
            <gear><name>factory gear</name></gear><gear><id>{secondId}</id></gear></gears></vehicle>
            """);
        XElement first = XElement.Parse($"""
            <gear><id>{firstId}</id><name>Factory Gear</name><category>General</category><rating>0</rating>
            <source>SR5</source><page>1</page><avail>0</avail><capacity>[0]</capacity><armorcapacity>[0]</armorcapacity><cost>1</cost></gear>
            """);
        XElement second = new(first);
        second.Element("id")!.Value = secondId;
        string digest = new('a', 64);

        IReadOnlyList<CharacterVehicleWorkshopFactoryGearEntry> Project(params XElement[] sources)
        {
            // Run the same assertions with the small scan and the indexed catalog.
            var rows = sources.ToList();
            for (int i = 0; i < extraRows; i++)
            {
                XElement other = new(first);
                other.Element("id")!.Value = $"33333333-3333-4333-8333-33333333333{i}";
                other.Element("name")!.Value = $"Other {i}";
                rows.Add(other);
            }

            Assert.IsTrue(CharacterVehicleWorkshopCatalogProjector.TryProject(
                "profile", digest, digest, digest, digest, digest, false,
                false, 1m, false, 1m, [vehicle], rows, [], [], _ => true,
                out CharacterVehicleWorkshopCatalog catalog));
            var gears = catalog.Chassis.Single().FactoryGears;
            Assert.HasCount(3, gears);
            return gears;
        }

        var unique = Project(first);
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Exact, unique[0].ProjectionStatus);
        Assert.AreEqual(Guid.Parse(firstId), unique[0].SourceId.Value);
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Unsupported, unique[1].ProjectionStatus);
        Assert.AreEqual(Guid.Empty, unique[1].SourceId.Value);

        var duplicate = Project(first, second);
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Unsupported, duplicate[0].ProjectionStatus);
        Assert.AreEqual(Guid.Empty, duplicate[0].SourceId.Value);
        StringAssert.Contains(duplicate[0].UnsupportedReason, "does not resolve to one");
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Exact, duplicate[2].ProjectionStatus);
        Assert.AreEqual(Guid.Parse(secondId), duplicate[2].SourceId.Value);

        XElement renamed = new(second);
        renamed.Element("name")!.Value = "factory gear";
        var independent = Project(renamed);
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Unsupported, independent[0].ProjectionStatus);
        Assert.AreEqual(Guid.Empty, independent[0].SourceId.Value);
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Exact, independent[1].ProjectionStatus);
        Assert.AreEqual(Guid.Parse(secondId), independent[1].SourceId.Value);
        Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Exact, independent[2].ProjectionStatus);
        Assert.AreEqual("factory gear", independent[2].Name);
    }

    [TestMethod]
    public void Projected_exact_stock_chassis_can_be_prepared_and_quoted_without_caller_catalog_invention()
    {
        string characterXml = FullHouseCharacterXml(created: true, nuyen: 100_000_000m);
        ICharacterSourceDataContext context = CreateContext(characterXml);
        Assert.IsTrue(context.TryResolveVehicleWorkshopCatalog(out CharacterVehicleWorkshopCatalog catalog));
        CharacterVehicleWorkshopChassisEntry chassis = catalog.Chassis.First(item =>
            item.ProjectionStatus == CharacterVehicleWorkshopProjectionStatus.Exact);
        var authority = new CharacterVehicleWorkshopAuthority();

        CharacterVehicleWorkshopPreparation preparation = authority.Prepare(characterXml, 41, catalog);
        var selection = new CharacterVehicleWorkshopSelection(
            chassis.SourceId,
            new CharacterVehicleInstanceId(Guid.Parse("30000000-0000-4000-8000-000000000041")),
            string.Empty,
            string.Empty,
            [],
            []);
        CharacterVehicleWorkshopQuote quote = authority.Quote(preparation, selection);

        Assert.IsTrue(preparation.Exact, string.Join("; ", preparation.Blockers));
        Assert.IsTrue(quote.Exact, string.Join("; ", quote.Blockers));
        Assert.AreEqual(chassis.Cost, quote.TotalCost);
        Assert.AreEqual(-chassis.Cost, quote.NuyenDelta);
        Assert.AreEqual(chassis.ModificationSlots, quote.SlotsRemaining);
        Assert.IsNotEmpty(preparation.UnsupportedRows);
    }

    [TestMethod]
    public void Disabled_sourcebooks_are_removed_instead_of_becoming_selectable_fallbacks()
    {
        ICharacterSourceDataContext context = CreateContext(CharacterXml(StandardProfileId));

        Assert.IsTrue(context.TryResolveVehicleWorkshopCatalog(out CharacterVehicleWorkshopCatalog catalog));
        Assert.IsFalse(catalog.Chassis.Any(item => item.SourceBook == "R5"));
        Assert.IsFalse(catalog.Modifications.Any(item => item.SourceBook == "R5"));
        Assert.IsFalse(catalog.WeaponMountComponents.Any(item => item.SourceBook == "R5"));
        Assert.IsTrue(catalog.Chassis.Any(item => item.SourceBook == "SR5"));
    }

    private static ICharacterSourceDataContext CreateContext(string characterXml)
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        return resolver.TryCreateContext(characterXml)
            ?? throw new InvalidOperationException("The exact saved source profile did not resolve.");
    }

    private static string CharacterXml(string profileId)
        => $"<character><settings>{profileId}</settings></character>";

    private static string FullHouseCharacterXml(bool created = false, decimal nuyen = 0m)
        => $"""
           <character>
             <settings>{FullHouseProfileId}</settings>
             <created>{created.ToString().ToLowerInvariant()}</created>
             <nuyen>{nuyen.ToString(System.Globalization.CultureInfo.InvariantCulture)}</nuyen>
             <customdatadirectorynames>
               <directoryname>Chrome Flesh Stealth Errata</directoryname>
               <directoryname>Dark Terrors Stealth Errata</directoryname>
               <directoryname>Forbidden Arcana Stealth Errata</directoryname>
               <directoryname>No Future Stealth Errata</directoryname>
             </customdatadirectorynames>
             <improvements />
             <vehicles />
             <expenses />
           </character>
           """;

    private static string FindCoreRoot()
    {
        DirectoryInfo? current = new(AppDomain.CurrentDomain.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Chummer", "data", "settings.xml")))
                return current.FullName;
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate canonical Chummer/data/settings.xml.");
    }
}
