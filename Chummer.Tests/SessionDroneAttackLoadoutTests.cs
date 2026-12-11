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
    public static string AssignedFixture()
    {
        var root = XElement.Parse(CharacterDroneTargetingTests.Fixture());
        var copy = root.Element("gears")!.Element("gear")!;
        copy.Remove(); root.Element("vehicles")!.Element("vehicle")!.Element("gears")!.Add(copy);
        return root.ToString(SaveOptions.DisableFormatting);
    }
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
        foreach(Action<XElement> edit in new Action<XElement>[] {
            r=>r.Descendants("gear").Single().SetElementValue("equipped",false),
            r=>r.Descendants("gear").Single().SetElementValue("extra","Ares Alpha"),
            r=>r.Descendants("gear").Single().SetElementValue("rating",4),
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
        var xml=AssignedFixture(); var c=Catalog(xml);
        XElement[] Rows(string file,string collection,string entry) => XDocument.Load(Path.Combine(CharacterDroneAutosoftTests.CoreRoot,"Chummer","data",file)).Root!.Element(collection)!.Elements(entry).ToArray();
        var vehicles=Rows("vehicles.xml","vehicles","vehicle");var weapons=Rows("weapons.xml","weapons","weapon");var ranges=Rows("ranges.xml","ranges","range");
        var root=XElement.Parse(xml);root.Descendants("vehicle").Single().SetElementValue("pilot",4);
        vehicles.Single(v=>v.Element("id")!.Value==c.Autosofts!.Drones[0].SourceId.ToString()).SetElementValue("pilot",4);
        weapons.Single(w=>w.Element("id")!.Value==c.Autosofts!.Drones[0].Weapons![0].SourceId.ToString()).SetElementValue("accuracy",9);
        var modifiers=XElement.Parse("<modifiers><short>-2</short><medium>-3</medium><long>-4</long><extreme>-6</extreme></modifiers>");
        var profiles=SessionDroneAttackSources.Capture(root.ToString(),c.Autosofts!,vehicles,weapons,ranges,modifiers);
        var changed=c with {Autosofts=c.Autosofts! with {Attacks=profiles}};
        var r=SessionDroneAttackLoadoutQuery.Review("sr5",changed,Selection(changed));
        Assert.IsTrue(r.CanRoll,r.AttackBlocker);Assert.AreEqual(5,r.DicePool);Assert.AreEqual(9,r.Source!.Accuracy);
        modifiers.Element("short")!.Value="unknown";
        profiles=SessionDroneAttackSources.Capture(root.ToString(),c.Autosofts!,vehicles,weapons,ranges,modifiers);
        Assert.IsFalse(SessionDroneAttackLoadoutQuery.Review("sr5",c with {Autosofts=c.Autosofts! with {Attacks=profiles}},Selection(c)).CanRoll);
    }
}
