using System.Xml.Linq;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class SessionDroneAttackLoadoutTests
{
    // A synthetic, saved runner with one assigned Targeting program and a loaded
    // stock mount. Its clip and carried ammunition refer to the same gear instance.
    public static string AssignedFixture() => File.ReadAllText(Path.Combine(
        CharacterDroneAutosoftTests.CoreRoot, "Chummer.Tests", "TestData", "DroneAttack", "StockLoaded.chum5"));

    public static CharacterCareerGearEquipmentCatalog Catalog(string xml)
    {
        var context = CharacterDroneAutosoftTests.Resolver().TryCreateContext(xml)!;
        Assert.IsTrue(context.TryResolveDroneAutosoftCatalog(xml, out var autosofts));
        return new(new("test", false, new CharacterWorkspaceId("drone-review"), 1, 1,
            new('a',64),new('b',64),new('c',64),new('d',64),"incarnation","slot"), []) { Autosofts = autosofts };
    }
    public static SessionDroneAttackSelection Selection(CharacterCareerGearEquipmentCatalog c)
        => new(c.Autosofts!.Drones[0].Id, c.Autosofts.Drones[0].Weapons![0].Id, CharacterDroneAutosoftTests.GearId)
            { RunLocallyAlone = true, Range = "short" };

    [TestMethod]
    public void Accepted_stock_fixture_uses_pilot_targeting_accuracy_and_source_range_modifiers()
    {
        var xml = AssignedFixture(); var c = Catalog(xml); var s = Selection(c);
        var r = SessionDroneAttackLoadoutQuery.Review("sr5", c, s);
        Assert.IsTrue(r.CanRoll, r.AttackBlocker);
        Assert.AreEqual(6, r.DicePool); Assert.AreEqual(7, r.Source!.Accuracy);
        Assert.AreEqual(5, r.Source.Ranges[0].Maximum);
        Assert.AreEqual(5, SessionDroneAttackLoadoutQuery.Review("sr5",c,s with { Range="medium" }).DicePool);
        Assert.AreEqual(3, SessionDroneAttackLoadoutQuery.Review("sr5",c,s with { Range="long" }).DicePool);
        Assert.IsFalse(SessionDroneAttackLoadoutQuery.Review("sr5",c,s with { Range="extreme" }).CanRoll);
        Assert.IsFalse(SessionDroneAttackLoadoutQuery.Review("sr5",c,s with { Range=null }).CanRoll);
    }
    [TestMethod]
    public void Equipped_does_not_mean_running_and_other_editions_or_dirty_revisions_cannot_roll()
    {
        var c=Catalog(AssignedFixture());var s=Selection(c);
        Assert.IsFalse(SessionDroneAttackLoadoutQuery.Review("sr5",c,s with {RunLocallyAlone=false}).CanRoll);
        Assert.IsFalse(SessionDroneAttackLoadoutQuery.Review("sr6",c,s).CanRoll);
        Assert.IsFalse(SessionDroneAttackLoadoutQuery.Review("sr5",c with {Binding=c.Binding with {ContentRevision=2}},s).CanRoll);
        Assert.IsFalse(SessionDroneAttackLoadoutQuery.Review("sr5",c,s with {DroneId=Guid.NewGuid()}).CanRoll);
        Assert.IsFalse(SessionDroneAttackLoadoutQuery.Review("sr5",c,s with {WeaponId=Guid.NewGuid()}).CanRoll);
        Assert.IsFalse(SessionDroneAttackLoadoutQuery.Review("sr5",c,s with {ProgramId=Guid.NewGuid()}).CanRoll);
    }
    [TestMethod]
    public void Inventory_mismatch_equipped_rating_and_unsupported_saved_modifiers_fail_closed()
    {
        var inventory=Catalog(CharacterDroneTargetingTests.Fixture());
        Assert.IsFalse(SessionDroneAttackLoadoutQuery.Review("sr5",inventory,Selection(inventory)).CanRoll);
        static XElement Targeting(XElement runner) => runner.Descendants("gear").Single(gear =>
            (string?)gear.Element("guid") == CharacterDroneAutosoftTests.GearId.ToString());
        foreach(Action<XElement> edit in new Action<XElement>[] {
            r=>Targeting(r).SetElementValue("equipped",false),
            r=>Targeting(r).SetElementValue("extra","Ares Alpha"),
            r=>Targeting(r).SetElementValue("rating",4),
            r=>r.Descendants("vehicle").Single().SetElementValue("pilot",6),
            r=>r.Descendants("vehicle").Single().SetElementValue("programlimit",99),
            r=>r.Descendants("vehicle").Single().SetElementValue("physicalcmfilled",3),
            r=>r.Descendants("weaponmount").Single().SetElementValue("equipped",false),
            r=>r.Descendants("vehicle").Single().Descendants("weapon").Single().SetElementValue("accuracy",99),
            r=>r.Descendants("vehicle").Single().Descendants("weapon").Single().SetElementValue("accuracybonus",1),
            r=>r.Descendants("vehicle").Single().Descendants("weapon").Single().SetElementValue("range","Sniper Rifles"),
            r=>r.Descendants("vehicle").Single().Descendants("weapon").Single().SetElementValue("rangemultiply",2),
            r=>r.Descendants("vehicle").Single().Descendants("weapon").Single().Element("accessories")!.Add(new XElement("accessory"))
        }) {
            var root=XElement.Parse(AssignedFixture());edit(root);var c=Catalog(root.ToString());
            Assert.IsFalse(SessionDroneAttackLoadoutQuery.Review("sr5",c,Selection(c)).CanRoll,root.ToString());
        }
    }
    [TestMethod]
    public void Effective_source_facts_change_the_pool_limit_and_range_without_defaults()
    {
        var root = XElement.Parse(AssignedFixture());
        var catalog = Catalog(AssignedFixture());
        var drone = catalog.Autosofts!.Drones.Single();
        var savedVehicle = root.Descendants("vehicle").Single();
        savedVehicle.SetElementValue("pilot", 4);
        savedVehicle.SetElementValue("devicerating", 4);
        var directory = Directory.CreateTempSubdirectory("chummer-drone-attack-");
        try
        {
            // The equipment owner and range calculation must read the same effective
            // source rows, including changes to the chassis and mounted weapon.
            string data = Directory.CreateDirectory(Path.Combine(directory.FullName, "Chummer", "data")).FullName;
            string source = Path.Combine(CharacterDroneAutosoftTests.CoreRoot, "Chummer", "data");
            foreach (var file in Directory.EnumerateFiles(source, "*.xml"))
                File.Copy(file, Path.Combine(data, Path.GetFileName(file)));

            XElement[] ChangeRow(string file, string collection, string element, Guid id, string field, int value)
            {
                string path = Path.Combine(data, file);
                var document = XDocument.Load(path);
                var rows = document.Root!.Element(collection)!.Elements(element).ToArray();
                rows.Single(row => (string?)row.Element("id") == id.ToString()).SetElementValue(field, value);
                document.Save(path);
                return rows;
            }
            var vehicles = ChangeRow("vehicles.xml", "vehicles", "vehicle", drone.SourceId, "pilot", 4);
            var weapons = ChangeRow("weapons.xml", "weapons", "weapon", drone.Weapons!.Single().SourceId, "accuracy", 9);
            var ranges = XDocument.Load(Path.Combine(data, "ranges.xml")).Root!.Element("ranges")!.Elements("range").ToArray();
            var modifiers = XElement.Parse("<modifiers><short>-2</short><medium>-3</medium><long>-4</long><extreme>-6</extreme></modifiers>");
            string xml = root.ToString(SaveOptions.DisableFormatting);
            var context = CharacterDroneAutosoftTests.Resolver(directory.FullName).TryCreateContext(xml)!;
            CharacterCareerGearEquipmentCatalog Capture() => catalog with
            {
                Autosofts = catalog.Autosofts with
                {
                    Attacks = SessionDroneAttackSources.Capture(xml, catalog.Autosofts, vehicles, weapons, ranges, modifiers, context)
                }
            };
            var changed = Capture();
            var review = SessionDroneAttackLoadoutQuery.Review("sr5", changed, Selection(changed));
            Assert.IsTrue(review.CanRoll, review.AttackBlocker);
            Assert.AreEqual(5, review.DicePool);
            Assert.AreEqual(9, review.Source!.Accuracy);
            modifiers.Element("short")!.Value = "unknown";
            var invalid = Capture();
            Assert.IsFalse(SessionDroneAttackLoadoutQuery.Review("sr5", invalid, Selection(invalid)).CanRoll);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
