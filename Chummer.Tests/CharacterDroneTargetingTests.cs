using System.Xml.Linq;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed partial class CharacterDroneTargetingTests
{
    public static string CoreRoot { get => CharacterDroneAutosoftTests.CoreRoot; set => CharacterDroneAutosoftTests.CoreRoot = value; }
    public static string? ReopenStateDirectory;
    private static XElement[] Rows(string file, string list, string entry) => XDocument.Load(Path.Combine(CoreRoot,"Chummer","data",file)).Root!.Element(list)!.Elements(entry).ToArray();
    private static XElement Drone(XElement r) => r.Element("vehicles")!.Element("vehicle")!;
    private static XElement Gear(XElement r) => r.Element("gears")!.Element("gear")!;
    private static XElement Weapon(XElement r) => Drone(r).Element("weaponmounts")!.Element("weaponmount")!.Element("weapons")!.Element("weapon")!;
    public static string Fixture()
    {
        var root = XElement.Parse(CharacterDroneAutosoftTests.Fixture());
        var armed = XElement.Parse(CharacterOwnedWeaponSwapTests.Fixture(standard: true));
        Drone(root).Element("weaponmounts")!.ReplaceWith(new XElement(Drone(armed).Element("weaponmounts")!));
        var source = Rows("gear.xml","gears","gear").Single(g => g.Element("id")?.Value == CharacterDroneAutosoftTransaction.TargetingSourceId.ToString());
        var gear = Gear(root);
        gear.SetElementValue("sourceid",source.Element("id")!.Value);
        gear.SetElementValue("name",source.Element("name")!.Value);
        gear.SetElementValue("page",source.Element("page")!.Value);
        gear.SetElementValue("extra",Weapon(root).Element("name")!.Value);
        gear.Element("bonus")!.ReplaceWith(new XElement(source.Element("bonus")!));
        return root.ToString(SaveOptions.DisableFormatting);
    }
    private static CharacterDroneAutosoftSelection Selection() => new(CharacterDroneAutosoftTests.VehicleId,CharacterDroneAutosoftTests.GearId) { WeaponId = CharacterOwnedWeaponSwapTests.MountedId };
    private static FileSystemCharacterSourceDataResolver Resolver(string? root = null) => CharacterDroneAutosoftTests.Resolver(root);
    private static CharacterDroneAutosoftCatalog Capture(string xml, XElement[]? gears = null, XElement[]? weapons = null) => CharacterDroneAutosoftTransaction.Capture(xml,
        gears ?? Rows("gear.xml","gears","gear"), Rows("vehicles.xml","vehicles","vehicle"),
        weapons ?? Rows("weapons.xml","weapons","weapon"),Rows("vehicles.xml","weaponmounts","weaponmount"));
    private static string? Blocker(XElement root, CharacterDroneAutosoftSelection? selection = null)
    {
        var c = Capture(root.ToString());
        return CharacterDroneAutosoftTransaction.Blocker(c.Drones.First(),c.Inventory.First(),selection ?? Selection());
    }

    [TestMethod]
    public void Stock_targeting_requires_exact_source_specialization_and_installed_owned_weapon()
    {
        var root = XElement.Parse(Fixture());
        Assert.IsNull(Blocker(root));
        Assert.IsTrue(Resolver().TryCreateContext(root.ToString())!.TryResolveDroneAutosoftCatalog(root.ToString(),out var resolved));
        Assert.IsNull(CharacterDroneAutosoftTransaction.Blocker(resolved!.Drones.Single(),resolved.Inventory.Single(),Selection()));
        foreach (Action<XElement> change in new Action<XElement>[] {
            r => Gear(r).SetElementValue("extra","Colt"),
            r => Gear(r).SetElementValue("extra","colt america l36"),
            r => Gear(r).SetElementValue("extra","Colt America L36 "),
            r => Gear(r).SetElementValue("extra","Fichetti Security 600"),
            r => Gear(r).SetElementValue("sourceid",Guid.NewGuid()),
            r => Gear(r).SetElementValue("rating",7),
            r => Gear(r).SetElementValue("qty",2),
            r => Gear(r).SetElementValue("equipped","invalid"),
            r => Gear(r).Element("bonus")!.Element("selecttext")!.SetAttributeValue("xpath","/chummer/weapons/weapon"),
            r => Weapon(r).SetElementValue("equipped",false),
            r => Weapon(r).SetElementValue("sourceid",Guid.NewGuid()),
            r => Weapon(r).SetElementValue("name","Colt America L36 altered"),
            r => Drone(r).Element("weaponmounts")!.Element("weaponmount")!.SetElementValue("equipped",false),
            r => Drone(r).Element("weaponmounts")!.Element("weaponmount")!.SetElementValue("weaponcapacity",0),
            r => Drone(r).Element("weaponmounts")!.Element("weaponmount")!.SetElementValue("weaponmountcategories","Shotguns"),
            r => { var extra = new XElement(Weapon(r)); extra.SetElementValue("guid",Guid.NewGuid()); Drone(r).Element("weaponmounts")!.Element("weaponmount")!.Element("weapons")!.Add(extra); }
        }) {
            var changed = new XElement(root); change(changed);
            try { Assert.IsNotNull(Blocker(changed),changed.ToString()); }
            catch (InvalidOperationException) { /* Duplicate equipment identities are a capture refusal. */ }
        }
        Assert.IsNotNull(Blocker(root,Selection() with { WeaponId = null }));
        Assert.IsNotNull(Blocker(root,Selection() with { WeaponId = CharacterOwnedWeaponSwapTests.InventoryId }));
        var duplicateSources = Rows("weapons.xml","weapons","weapon");
        var duplicate = new XElement(duplicateSources.Single(w=>w.Element("name")?.Value=="Colt America L36"));
        duplicate.SetElementValue("id",Guid.NewGuid());
        var c = Capture(root.ToString(),weapons:duplicateSources.Append(duplicate).ToArray());
        Assert.IsNotNull(CharacterDroneAutosoftTransaction.Blocker(c.Drones.Single(),c.Inventory.Single(),Selection()));
        var sources=Rows("gear.xml","gears","gear");
        sources.Single(g=>g.Element("id")?.Value==CharacterDroneAutosoftTransaction.TargetingSourceId.ToString()).SetElementValue("rating",2);
        Assert.IsNotNull(Capture(root.ToString(),sources).Inventory.Single().Blocker);
        // A loaded mounted weapon remains selectable: no ammunition or weapon is being moved.
        Weapon(root).Element("clips")!.Element("clip")!.SetElementValue("id",Guid.NewGuid());
        Assert.IsNull(Blocker(root));
        Gear(root).SetElementValue("equipped",false);
        c=Capture(root.ToString());
        Assert.IsNull(CharacterDroneAutosoftTransaction.Blocker(c.Drones.Single(),c.Inventory.Single(),Selection()));
        var moved=CharacterDroneAutosoftTransaction.Apply(new(root.ToString(),"sr5"),new(Selection(),c.Drones.Single(),c.Inventory.Single()));
        Assert.IsTrue(XNode.DeepEquals(Gear(root),Drone(XElement.Parse(moved.Content)).Element("gears")!.Element("gear")));
    }

    [TestMethod]
    public void Duplicate_names_bind_owned_ids_and_specializations_do_not_share_a_replacement_slot()
    {
        var root=XElement.Parse(Fixture());
        var other=new XElement(Drone(root));
        foreach(var id in other.DescendantsAndSelf().Elements("guid")) id.Value=Guid.NewGuid().ToString();
        root.Element("vehicles")!.Add(other);
        var c=Capture(root.ToString());
        Assert.AreEqual(c.Drones[0].Name,c.Drones[1].Name);
        Assert.IsNotNull(CharacterDroneAutosoftTransaction.Blocker(c.Drones[1],c.Inventory.Single(),Selection() with { VehicleId=c.Drones[1].Id }));
        var correct=Selection() with { VehicleId=c.Drones[1].Id,WeaponId=c.Drones[1].Weapons!.Single().Id };
        Assert.IsNull(CharacterDroneAutosoftTransaction.Blocker(c.Drones[1],c.Inventory.Single(),correct));
        var otherProgram=new XElement(Gear(root));otherProgram.SetElementValue("guid",Guid.NewGuid());otherProgram.SetElementValue("extra","Ares Alpha");
        Drone(root).Element("gears")!.Add(otherProgram);
        Assert.IsNull(Blocker(root));
        c=Capture(root.ToString());
        Assert.IsNotNull(CharacterDroneAutosoftTransaction.Blocker(c.Drones[0],c.Inventory.Single(),Selection() with { Action=CharacterDroneAutosoftAction.Replace,ReplacedGearId=c.Drones[0].Assigned.Single().Id }));
        var same=new XElement(Gear(root));same.SetElementValue("guid",Guid.NewGuid());same.SetElementValue("rating",2);
        Drone(root).Element("gears")!.Add(same);
        c=Capture(root.ToString());var drone=c.Drones[0];var incoming=c.Inventory.Single();
        Assert.IsNotNull(Blocker(root));
        var replacement=Selection() with { Action=CharacterDroneAutosoftAction.Replace,ReplacedGearId=Guid.Parse(same.Element("guid")!.Value) };
        Assert.IsNull(CharacterDroneAutosoftTransaction.Blocker(drone,incoming,replacement));
        var result=CharacterDroneAutosoftTransaction.Apply(new(root.ToString(),"sr5"),new(replacement,drone,incoming));
        var saved=XElement.Parse(result.Content);
        Assert.IsTrue(XNode.DeepEquals(same,Gear(saved)));
        Assert.IsTrue(XNode.DeepEquals(Gear(root),Drone(saved).Element("gears")!.Elements("gear").Single(g=>g.Element("guid")!.Value==incoming.Id.ToString())));
        Assert.IsTrue(XNode.DeepEquals(otherProgram,Drone(saved).Element("gears")!.Elements("gear").First()));
        // Return remains available even after the original installed weapon has been removed.
        Drone(saved).Element("weaponmounts")!.RemoveNodes();
        c=Capture(saved.ToString());var copy=c.Drones[0].Assigned.Single(g=>g.Id==incoming.Id);
        Assert.IsNull(CharacterDroneAutosoftTransaction.Blocker(c.Drones[0],copy,new(c.Drones[0].Id,copy.Id) { Action=CharacterDroneAutosoftAction.ReturnToInventory }));
    }

    [TestMethod]
    public void Stock_targeting_save_confirmation_owner_stale_revision_recovery_and_reopen()
    {
        string directory=ReopenStateDirectory ?? Path.Combine(Path.GetTempPath(),"targeting-"+Guid.NewGuid().ToString("N"));
        try {
            var owner=new OwnerScope("targeting-test");var store=new FileWorkspaceStore(directory);var resolver=Resolver();
            var xml=Fixture();var made=store.CreateWorkspaceDocument(owner,new WorkspaceDocument(xml,"sr5"));Assert.IsTrue(made.Success,made.Error);
            var id=made.Entry!.Value.Id;Assert.IsTrue(store.SaveCheckpoint(owner,id,made.Entry.Value.ContentRevision).Success);
            var before=store.Get(owner,id).Value!;
            var catalog=store.ReadCareerGearEquipment(owner,id,resolver).Catalog!;
            var request=new CharacterCareerGearEquipmentRequest(id,Guid.NewGuid(),new([]),"",false,Autosoft:Selection());
            var preview=store.PreviewCareerGearEquipment(owner,catalog.Binding,request,resolver);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Available,preview.Outcome,preview.Error);
            Assert.AreEqual(before.Document.Content,new FileWorkspaceStore(directory).Get(owner,id).Value!.Document.Content);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Unavailable,store.CommitCareerGearEquipment(owner,preview.Command!,resolver).Outcome);
            var confirmed=preview.Command! with { ExplicitlyConfirmed=true };
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Unavailable,store.CommitCareerGearEquipment(new OwnerScope("wrong-owner"),confirmed,resolver).Outcome);
            Assert.IsFalse(CharacterCareerGearEquipmentTransaction.TryBuild(before,catalog,confirmed with { Binding=confirmed.Binding with { EnvironmentDigest=new string('a',64) } },out _,out _));
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Applied,store.CommitCareerGearEquipment(owner,confirmed,resolver).Outcome);
            var cold=new FileWorkspaceStore(directory);var saved=cold.Get(owner,id).Value!;
            Assert.AreEqual(before.ContentRevision+1,saved.ContentRevision);Assert.AreEqual(saved.ContentRevision,saved.SavedRevision);
            var expected=CharacterDroneAutosoftTransaction.Apply(before.Document,confirmed.Autosoft!);
            Assert.IsTrue(XNode.DeepEquals(XElement.Parse(expected.Content),XElement.Parse(saved.Document.Content)));
            // Recover the original outcome after a lost reply without another revision or mutation.
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Recorded,cold.CommitCareerGearEquipment(owner,confirmed,resolver).Outcome);
            Assert.AreEqual(saved.ContentRevision,cold.Get(owner,id).Value!.ContentRevision);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Conflict,cold.PreviewCareerGearEquipment(owner,catalog.Binding,request with { OperationId=Guid.NewGuid() },resolver).Outcome);
            var read=cold.ReadCareerGearEquipment(owner,id,resolver).Catalog!.Autosofts!;
            Assert.AreEqual(CharacterDroneAutosoftTransaction.TargetingSourceId,read.Drones.Single().Assigned.Single().SourceId);
            Assert.AreEqual("Colt America L36",read.Drones.Single().Assigned.Single().Model);
            Assert.AreEqual(true,read.Drones.Single().Assigned.Single().Equipped);
            Assert.AreEqual(0,read.Inventory.Count);
            if(ReopenStateDirectory is not null) File.WriteAllText(Path.Combine(directory,"targeting-probe.json"),JsonSerializer.Serialize(new { Workspace=id.Value,Revision=saved.ContentRevision,Payload=CharacterCareerGearEquipmentTransaction.Hash(saved.Document.Content),Command=confirmed }));
        } finally { if(ReopenStateDirectory is null && Directory.Exists(directory)) Directory.Delete(directory,true); }
    }
    [TestMethod]
    public void Character_selected_amendment_is_retained_and_changed_source_refuses_commit()
    {
        string directory = Path.Combine(Path.GetTempPath(), "autosoft-amend-" + Guid.NewGuid().ToString("N"));
        try
        {
            string rules = Path.Combine(directory, "rules");
            Directory.CreateDirectory(Path.Combine(rules, "Chummer"));
            string data = Path.Combine(rules, "Chummer", "data"); Directory.CreateDirectory(data);
            foreach (string path in Directory.EnumerateFileSystemEntries(Path.Combine(CoreRoot, "Chummer", "data")))
            {
                string target = Path.Combine(data, Path.GetFileName(path));
                if (Directory.Exists(path)) Directory.CreateSymbolicLink(target, path); else File.CreateSymbolicLink(target, path);
            }
            string settingsFile = Path.Combine(data,"settings.xml"); var settings = XDocument.Load(settingsFile);
            var profile = settings.Descendants("setting").Single(s => s.Element("id")?.Value == "223a11ff-80e0-428b-89a9-6ef1c243b8b6");
            profile.SetElementValue("customdatadirectorynames", "");
            profile.Element("customdatadirectorynames")!.Add(new XElement("customdatadirectoryname",
                new XElement("directoryname","31111111-1111-4111-8111-111111111111>1"), new XElement("enabled","True"),new XElement("order",0)));
            File.Delete(settingsFile); settings.Save(settingsFile);
            string custom = Path.Combine(rules, "Chummer", "customdata", "Synthetic Autosoft");
            Directory.CreateDirectory(custom);
            File.WriteAllText(Path.Combine(custom, "manifest.xml"), "<manifest><guid>31111111-1111-4111-8111-111111111111</guid><version>1</version><authors><author><name>synthetic</name><main>true</main></author></authors><descriptions><description><text>Synthetic regression fixture</text><lang>en-us</lang></description></descriptions></manifest>");
            string amendment = Path.Combine(custom, "amend_autosoft_gear.xml");
            void Amend(int rating) => File.WriteAllText(amendment, $"<chummer><gears><gear><id>0949997a-acb7-49d9-9905-5ae2cd35626f</id><rating>{rating}</rating></gear></gears></chummer>");
            Amend(4);
            var xml = XDocument.Parse(Fixture());
            xml.Root!.Element("customdatadirectorynames")!.Add(new XElement("directoryname", "Synthetic Autosoft"));
            var owner = new OwnerScope("autosoft-amend-test"); var store = new FileWorkspaceStore(Path.Combine(directory,"state"));
            var made = store.CreateWorkspaceDocument(owner,new WorkspaceDocument(xml.ToString(SaveOptions.DisableFormatting),"sr5"));
            Assert.IsTrue(made.Success,made.Error); var id=made.Entry!.Value.Id;
            Assert.IsTrue(store.SaveCheckpoint(owner,id,made.Entry.Value.ContentRevision).Success);
            var before=store.Get(owner,id).Value!; var resolver=Resolver(rules);
            Assert.IsNotNull(resolver.TryCreateContext(before.Document.Content), "Amended settings context unavailable.");
            Assert.IsTrue(resolver.TryCaptureRuleSources(before.Document.Content,out var probe), "Amended rule capture unavailable.");
            Assert.IsNotNull(probe!.CreateReplayResolver().TryCreateContext(before.Document.Content), "Amended replay context unavailable.");
            Assert.IsTrue(CharacterCareerGearEquipmentTransaction.TryEnvironment(resolver,before.Document.Content,out _), "Amended environment unavailable.");
            var read=store.ReadCareerGearEquipment(owner,id,resolver);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Available,read.Outcome,read.Error);
            Assert.IsNotNull(read.Catalog!.Autosofts,read.Catalog.AutosoftError);
            var request=new CharacterCareerGearEquipmentRequest(id,Guid.NewGuid(),new([]),"",false,Autosoft:Selection());
            var preview=store.PreviewCareerGearEquipment(owner,read.Catalog.Binding,request,resolver);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Available,preview.Outcome,read.Catalog.Autosofts.Inventory.Single().Blocker);
            Assert.IsTrue(resolver.TryCaptureRuleSources(before.Document.Content,out var captured));
            Amend(2);
            // The captured character-bound amendment remains 4 despite a different ambient file.
            Assert.IsTrue(captured!.CreateReplayResolver().TryCreateContext(before.Document.Content)!.TryResolveDroneAutosoftCatalog(before.Document.Content,out var retained));
            Assert.IsNull(retained!.Inventory.Single().Blocker,retained.Inventory.Single().Blocker);
            var fresh=Resolver(rules);
            Assert.IsTrue(fresh.TryCreateContext(before.Document.Content)!.TryResolveDroneAutosoftCatalog(before.Document.Content,out var changed));
            Assert.IsNotNull(changed!.Inventory.Single().Blocker,"The selected rating amendment was not applied.");
            var refused=store.CommitCareerGearEquipment(owner,preview.Command! with { ExplicitlyConfirmed=true },fresh);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Rejected,refused.Outcome);
            var after=store.Get(owner,id).Value!;
            Assert.AreEqual(before.ContentRevision,after.ContentRevision); Assert.AreEqual(before.Document.Content,after.Document.Content);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory,true); }
    }

}
