using System.Xml.Linq;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterDroneAutosoftTests
{
    private static string? _coreRoot;
    public static string CoreRoot { get => _coreRoot ?? CharacterOwnedWeaponSwapTests.CoreRoot; set => _coreRoot = value; }
    public static string? ReopenStateDirectory;
    public static readonly Guid GearId = Guid.Parse("12222222-2222-4222-8222-222222222222");
    public static readonly Guid VehicleId = CharacterOwnedWeaponSwapTests.VehicleId;
    private static XElement[] Rows(string file, string collection, string entry) => XDocument.Load(Path.Combine(CoreRoot, "Chummer", "data", file)).Root!.Element(collection)!.Elements(entry).ToArray();
    public static string Fixture()
    {
        CharacterOwnedWeaponSwapTests.CoreRoot = CoreRoot;
        var root = XDocument.Parse(CharacterOwnedWeaponSwapTests.Fixture(standard: true)).Root!;
        root.Element("name")!.Value = "Synthetic Windows-shaped rigger";
        // Deliberately unarmed: live capture must include drone sources even without a mount.
        Drone(root).Element("weaponmounts")!.RemoveNodes();
        Drone(root).Add(new XElement("gears"));
        var source = Rows("gear.xml", "gears", "gear").Single(g => g.Element("name")?.Value == "[Model] Maneuvering Autosoft");
        var copy = new XElement("gear", new XElement("sourceid", source.Element("id")!.Value),
            new XElement("guid", GearId), new XElement("name", source.Element("name")!.Value), new XElement("category", "Autosofts"),
            new XElement("rating", 3), new XElement("qty", "1.0"), new XElement("minrating", 0), new XElement("maxrating", 6),
            new XElement("extra", Drone(root).Element("name")!.Value), new XElement("equipped", "True"), new XElement("bonded", "False"),
            new XElement("parentid"), new XElement("location"), new XElement("children"), new XElement("bonus", source.Element("bonus")!.Elements()),
            new XElement("wirelessbonus"), new XElement("weaponbonus"), new XElement("flechetteweaponbonus"),
            new XElement("notes", "synthetic sentinel"), new XElement("source", "SR5"), new XElement("page", "269"),
            new XElement("cost", "Rating * 500"), new XElement("avail", "Rating * 2"), new XElement("unknown-state", "retain"));
        root.Element("gears")!.Add(copy);
        return root.ToString(SaveOptions.DisableFormatting);
    }
    private static XElement Drone(XElement root) => root.Element("vehicles")!.Element("vehicle")!;
    private static XElement Gear(XElement root) => root.Element("gears")!.Element("gear")!;
    public static FileSystemCharacterSourceDataResolver Resolver(string? root = null) => new(new FileSystemContentOverlayCatalogService(root ?? CoreRoot, root ?? CoreRoot, null));
    private static CharacterDroneAutosoftCatalog Capture(string xml, XElement[]? gears = null) => CharacterDroneAutosoftTransaction.Capture(xml, gears ?? Rows("gear.xml", "gears", "gear"), Rows("vehicles.xml", "vehicles", "vehicle"));
    private static CharacterDroneAutosoftSelection Selection() => new(VehicleId, GearId);

    private static XElement OwnedProgram(XElement template, XElement source, string? model)
    {
        var copy = new XElement(template);
        copy.SetElementValue("guid", Guid.NewGuid().ToString());
        copy.SetElementValue("name", source.Element("name")!.Value);
        copy.SetElementValue("sourceid", source.Element("id")!.Value);
        copy.SetElementValue("extra", model);
        copy.Element("bonus")!.ReplaceWith(new XElement("bonus", source.Element("bonus")?.Elements()));
        return copy;
    }

    [TestMethod]
    public void Standard_programs_keep_their_source_selection_and_reject_unknown_effects()
    {
        var root = XElement.Parse(Fixture());
        var model = Drone(root).Element("name")!.Value;
        var sources = Rows("gear.xml", "gears", "gear");
        foreach (var (name, choice, legal) in new (string, string?, bool)[]
        {
            ("Clearsight Autosoft", null, true), ("Electronic Warfare Autosoft", "", true),
            ("Clearsight Autosoft", model, false),
            ("[Model] Stealth Autosoft", model, true), ("[Model] Maneuvering Autosoft", model, true),
            ("[Model] Evasion Autosoft", model, true), ("[Model] Evasion Autosoft", "Another model", false),
            ("[Model] Stealth Autosoft", null, false), ("[Weapon] Targeting Autosoft", "Rifle", false)
        })
        {
            var source = sources.Single(x => x.Element("name")?.Value == name);
            Gear(root).ReplaceWith(OwnedProgram(Gear(root), source, choice));
            var catalog = Capture(root.ToString(), sources);
            var drone = catalog.Drones.Single();
            var copy = catalog.Inventory.Single();
            Assert.AreEqual(legal, CharacterDroneAutosoftTransaction.Blocker(drone, copy) is null, name + " / " + choice);
        }
        var clear = sources.Single(x => x.Element("name")?.Value == "Clearsight Autosoft");
        Gear(root).ReplaceWith(OwnedProgram(Gear(root), clear, null));
        clear.Add(new XElement("bonus", new XElement("selecttext")));
        Assert.IsNotNull(Capture(root.ToString(), sources).Inventory.Single().Blocker);
        clear.Element("bonus")!.Remove();
        Gear(root).Element("bonus")!.Add(new XElement("unsupported-saved-effect"));
        Assert.IsNotNull(Capture(root.ToString(), sources).Inventory.Single().Blocker);
    }

    [TestMethod]
    public void Different_programs_coexist_after_the_runner_is_saved_and_reopened()
    {
        string directory = Path.Combine(Path.GetTempPath(), "drone-programs-" + Guid.NewGuid().ToString("N"));
        try
        {
            var root = XElement.Parse(Fixture());
            root.SetElementValue("nuyen", "750");
            root.SetElementValue("karma", "22");
            var owned = root.Element("gears")!;
            var model = Drone(root).Element("name")!.Value;
            var template = Gear(root);
            var stock = Rows("gear.xml", "gears", "gear");
            var programs = new List<XElement> { template };
            foreach (var name in new[] { "Clearsight Autosoft", "Electronic Warfare Autosoft", "[Model] Evasion Autosoft", "[Model] Stealth Autosoft" })
            {
                var source = stock.Single(x => x.Element("name")?.Value == name);
                var copy = OwnedProgram(template, source, source.Element("bonus") is null ? null : model);
                owned.Add(copy);
                programs.Add(copy);
            }
            var owner = new OwnerScope("standard-autosofts");
            var resolver = Resolver();
            var store = new FileWorkspaceStore(directory);
            var created = store.CreateWorkspaceDocument(owner, new WorkspaceDocument(root.ToString(), "sr5"));
            Assert.IsTrue(created.Success, created.Error);
            var id = created.Entry!.Value.Id;
            Assert.IsTrue(store.SaveCheckpoint(owner, id, created.Entry.Value.ContentRevision).Success);
            foreach (var gear in programs)
            {
                var catalog = store.ReadCareerGearEquipment(owner, id, resolver).Catalog!;
                var selection = new CharacterDroneAutosoftSelection(VehicleId, Guid.Parse(gear.Element("guid")!.Value));
                var request = new CharacterCareerGearEquipmentRequest(id, Guid.NewGuid(), new([]), "", false, Autosoft: selection);
                var preview = store.PreviewCareerGearEquipment(owner, catalog.Binding, request, resolver);
                Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Available, preview.Outcome, preview.Error);
                var command = preview.Command! with { ExplicitlyConfirmed = true };
                Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Applied, store.CommitCareerGearEquipment(owner, command, resolver).Outcome);
                store = new FileWorkspaceStore(directory);
                Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Recorded, store.CommitCareerGearEquipment(owner, command, resolver).Outcome);
            }
            var saved = store.Get(owner, id).Value!;
            var stored = XElement.Parse(saved.Document.Content);
            Assert.AreEqual(5, saved.Document.AuxiliaryState.CharacterCareerGearEquipmentReceipts!.Count);
            Assert.AreEqual(0, stored.Element("gears")!.Elements("gear").Count());
            CollectionAssert.AreEquivalent(programs.Select(g => g.ToString()).ToArray(),
                Drone(stored).Element("gears")!.Elements("gear").Select(g => g.ToString()).ToArray());
            Assert.AreEqual(root.Element("nuyen")?.Value, stored.Element("nuyen")?.Value);
            Assert.AreEqual(root.Element("karma")?.Value, stored.Element("karma")?.Value);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [TestMethod]
    public void Replace_and_return_move_only_the_reviewed_whole_copies()
    {
        var root = XElement.Parse(Fixture());
        var incoming = Gear(root);
        var outgoing = new XElement(incoming);
        Guid outgoingId = Guid.NewGuid();
        outgoing.Element("guid")!.Value = outgoingId.ToString();
        outgoing.Element("rating")!.Value = "2";
        outgoing.Add(new XElement("old-copy-detail", "retained"));
        Drone(root).Element("gears")!.Add(outgoing);
        var document = new WorkspaceDocument(root.ToString(SaveOptions.DisableFormatting), "sr5");
        var initial = Capture(document.Content);
        var drone = initial.Drones.Single();
        var copy = initial.Inventory.Single();
        Assert.IsNotNull(CharacterDroneAutosoftTransaction.Blocker(drone, copy));
        var replace = new CharacterDroneAutosoftSelection(drone.Id, copy.Id)
        {
            Action = CharacterDroneAutosoftAction.Replace, ReplacedGearId = outgoingId
        };
        Assert.IsNull(CharacterDroneAutosoftTransaction.Blocker(drone, copy, replace));
        var swapped = CharacterDroneAutosoftTransaction.Apply(document, new(replace, drone, copy));
        var expected = new XElement(root);
        var inventoryCopy = Gear(expected);
        var assignedCopy = Drone(expected).Element("gears")!.Element("gear")!;
        inventoryCopy.ReplaceWith(new XElement(outgoing));
        assignedCopy.ReplaceWith(new XElement(incoming));
        Assert.IsTrue(XNode.DeepEquals(expected, XElement.Parse(swapped.Content)));
        Assert.AreEqual(document.AuxiliaryStateDigest, swapped.AuxiliaryStateDigest);

        var after = Capture(swapped.Content);
        var assigned = after.Drones.Single().Assigned.Single();
        var release = new CharacterDroneAutosoftSelection(drone.Id, assigned.Id)
        {
            Action = CharacterDroneAutosoftAction.ReturnToInventory
        };
        var returned = CharacterDroneAutosoftTransaction.Apply(swapped, new(release, after.Drones.Single(), assigned));
        var returnedRoot = XElement.Parse(returned.Content);
        Assert.IsFalse(Drone(returnedRoot).Element("gears")!.Elements("gear").Any());
        Assert.IsTrue(XNode.DeepEquals(outgoing, returnedRoot.Element("gears")!.Elements("gear").First()));
        Assert.IsTrue(XNode.DeepEquals(incoming, returnedRoot.Element("gears")!.Elements("gear").Last()));
        var completelyExpected = new XElement(expected);
        var moved = Drone(completelyExpected).Element("gears")!.Element("gear")!;
        moved.Remove();
        completelyExpected.Element("gears")!.Add(moved);
        Assert.IsTrue(XNode.DeepEquals(completelyExpected, returnedRoot));
    }

    [TestMethod]
    public void Nested_integral_stale_and_ambiguous_copies_cannot_be_exchanged()
    {
        var root = XElement.Parse(Fixture());
        var incoming = Gear(root);
        var installed = new XElement(incoming);
        Guid installedId = Guid.NewGuid();
        installed.Element("guid")!.Value = installedId.ToString();
        var droneGears = Drone(root).Element("gears")!;
        droneGears.Add(installed);
        var first = Capture(root.ToString());
        var drone = first.Drones.Single();
        var copy = first.Inventory.Single();
        var replace = new CharacterDroneAutosoftSelection(drone.Id, copy.Id)
            { Action = CharacterDroneAutosoftAction.Replace, ReplacedGearId = installedId };
        Assert.IsNotNull(CharacterDroneAutosoftTransaction.Blocker(drone, copy, replace with { ReplacedGearId = Guid.NewGuid() }));
        Assert.IsNotNull(CharacterDroneAutosoftTransaction.Blocker(drone, copy, replace with { Action = (CharacterDroneAutosoftAction)99 }));
        installed.Element("rating")!.Value = "2";
        var stale = new WorkspaceDocument(root.ToString(), "sr5");
        Assert.ThrowsExactly<InvalidOperationException>(() => CharacterDroneAutosoftTransaction.Apply(stale, new(replace, drone, copy)));
        installed.Add(new XElement("includedinparent", "true"));
        var integral = Capture(root.ToString()).Drones.Single();
        Assert.IsNotNull(CharacterDroneAutosoftTransaction.Blocker(integral, copy, replace));
        installed.Element("includedinparent")!.Remove();
        installed.Remove();
        droneGears.Add(new XElement("gear", new XElement("guid", Guid.NewGuid()), new XElement("category","Component"),
            new XElement("children", installed)));
        var nested = Capture(root.ToString()).Drones.Single();
        var release = new CharacterDroneAutosoftSelection(nested.Id, installedId) { Action = CharacterDroneAutosoftAction.ReturnToInventory };
        Assert.IsNotNull(CharacterDroneAutosoftTransaction.Blocker(nested, nested.Assigned.Single(), release));
        Assert.IsNotNull(CharacterDroneAutosoftTransaction.Blocker(nested, copy, replace));
    }

    [TestMethod]
    public void Confirmed_exchange_and_return_survive_reopen_with_one_receipt_each()
    {
        string directory = Path.Combine(Path.GetTempPath(), "autosoft-exchange-" + Guid.NewGuid().ToString("N"));
        try
        {
            var root = XElement.Parse(Fixture());
            var outgoing = new XElement(Gear(root));
            var outgoingId = Guid.NewGuid();
            outgoing.Element("guid")!.Value = outgoingId.ToString();
            outgoing.Element("rating")!.Value = "2";
            Drone(root).Element("gears")!.Add(outgoing);
            var owner = new OwnerScope("autosoft-test");
            var store = new FileWorkspaceStore(directory);
            var resolver = Resolver();
            var created = store.CreateWorkspaceDocument(owner, new WorkspaceDocument(root.ToString(SaveOptions.DisableFormatting), "sr5"));
            Assert.IsTrue(created.Success, created.Error);
            var id = created.Entry!.Value.Id;
            Assert.IsTrue(store.SaveCheckpoint(owner,id,created.Entry.Value.ContentRevision).Success);
            var selections = new[]
            {
                Selection() with { Action = CharacterDroneAutosoftAction.Replace, ReplacedGearId = outgoingId },
                Selection() with { Action = CharacterDroneAutosoftAction.ReturnToInventory }
            };
            for (int step = 0; step < selections.Length; step++)
            {
                var catalog = store.ReadCareerGearEquipment(owner,id,resolver).Catalog!;
                var request = new CharacterCareerGearEquipmentRequest(id,Guid.NewGuid(),new([]),"",false,Autosoft:selections[step]);
                var current = store.Get(owner,id).Value!;
                var preview = store.PreviewCareerGearEquipment(owner,catalog.Binding,request,resolver);
                Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Available,preview.Outcome,preview.Error);
                // Preview and a canceled review must leave both records and the receipt log intact.
                var pending = store.Get(owner,id).Value!;
                Assert.AreEqual(current.ContentRevision,pending.ContentRevision);
                Assert.AreEqual(current.Document.Content,pending.Document.Content);
                Assert.AreEqual(current.Document.AuxiliaryStateDigest,pending.Document.AuxiliaryStateDigest);
                var confirmed = preview.Command! with { ExplicitlyConfirmed=true };
                Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Applied,store.CommitCareerGearEquipment(owner,confirmed,resolver).Outcome);
                store = new FileWorkspaceStore(directory);
                Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Recorded,store.CommitCareerGearEquipment(owner,confirmed,resolver).Outcome);
                var saved = store.Get(owner,id).Value!;
                Assert.AreEqual(step+1,saved.Document.AuxiliaryState.CharacterCareerGearEquipmentReceipts!.Count);
                var read = Capture(saved.Document.Content);
                if (step==0)
                {
                    Assert.AreEqual(GearId,read.Drones.Single().Assigned.Single().Id);
                    Assert.AreEqual(outgoingId,read.Inventory.Single().Id);
                }
                else
                {
                    Assert.AreEqual(0,read.Drones.Single().Assigned.Count);
                    CollectionAssert.AreEquivalent(new[]{GearId,outgoingId},read.Inventory.Select(g=>g.Id).ToArray());
                }
            }
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory,true); }
    }

    [TestMethod]
    public void Existing_assignment_command_keeps_its_serialization()
    {
        var selection = Selection();
        string original = System.Text.Json.JsonSerializer.Serialize(new { selection.VehicleId, selection.GearId });
        Assert.AreEqual(original, System.Text.Json.JsonSerializer.Serialize(selection));
        Assert.AreEqual(selection, System.Text.Json.JsonSerializer.Deserialize<CharacterDroneAutosoftSelection>(original));
        var returned = selection with { Action = CharacterDroneAutosoftAction.ReturnToInventory };
        Assert.AreNotEqual(original, System.Text.Json.JsonSerializer.Serialize(returned));
        var replacement = selection with { Action = CharacterDroneAutosoftAction.Replace, ReplacedGearId = Guid.NewGuid() };
        Assert.AreEqual(replacement, System.Text.Json.JsonSerializer.Deserialize<CharacterDroneAutosoftSelection>(
            System.Text.Json.JsonSerializer.Serialize(replacement)));
    }

    [TestMethod]
    public void Canonical_direct_model_assignment_preserves_exact_owned_record_and_source_option()
    {
        string xml = Fixture(); var catalog = Capture(xml); var drone = catalog.Drones.Single(); var copy = catalog.Inventory.Single();
        Assert.IsNull(CharacterDroneAutosoftTransaction.Blocker(drone, copy), copy.Blocker ?? drone.Blocker);
        var original = new WorkspaceDocument(xml, "sr5");
        var after = CharacterDroneAutosoftTransaction.Apply(original, new(Selection(), drone, copy));
        var before = XDocument.Parse(xml); var next = XDocument.Parse(after.Content);
        var moved = Drone(next.Root!).Element("gears")!.Element("gear")!;
        Assert.IsTrue(XNode.DeepEquals(Gear(before.Root!), moved));
        moved.Remove(); next.Root!.Element("gears")!.Add(moved);
        Assert.IsTrue(XNode.DeepEquals(before, next), "Only containment may change.");
        Assert.AreEqual(original.AuxiliaryStateDigest, after.AuxiliaryStateDigest);
        var current = Capture(after.Content);
        Assert.AreEqual(0, current.Inventory.Count); Assert.AreEqual(GearId, current.Drones.Single().Assigned.Single().Id);
        Assert.IsNull(current.Drones.Single().Assigned.Single().Blocker);
        var resolver = Resolver();
        Assert.IsTrue(resolver.TryCreateContext(xml)!.TryResolveDroneAutosoftCatalog(xml, out var resolved));
        string? blocker = CharacterDroneAutosoftTransaction.Blocker(resolved!.Drones.Single(), resolved.Inventory.Single());
        Assert.IsNull(blocker, blocker);
    }

    [TestMethod]
    public void Incompatible_models_other_autosofts_duplicate_ownership_and_source_effects_refuse()
    {
        string xml = Fixture();
        foreach (Action<XElement> mutate in new Action<XElement>[] {
            r => Gear(r).Element("extra")!.Value = "MCT Fly-Spy (Minidrone)",
            r => Gear(r).Element("qty")!.Value = "2",
            r => Gear(r).Element("rating")!.Value = "7",
            r => Gear(r).Element("parentid")!.Value = Guid.NewGuid().ToString(),
            r => Gear(r).Element("sourceid")!.Value = Guid.NewGuid().ToString(),
            r => Gear(r).Add(new XElement("weaponguid", Guid.NewGuid())),
            r => Gear(r).Element("wirelessbonus")!.Add(new XElement("selecttext", new XAttribute("value", "x"))),
            r => Gear(r).Element("name")!.Value = "[Weapon] Targeting Autosoft",
            r => Drone(r).Element("category")!.Value = "Bikes",
            r => { var other = new XElement(Gear(r)); other.Element("guid")!.Value=Guid.NewGuid().ToString(); Drone(r).Element("gears")!.Add(other); }
        }) {
            var root = XDocument.Parse(xml).Root!; mutate(root); var c = Capture(root.ToString());
            Assert.IsNotNull(CharacterDroneAutosoftTransaction.Blocker(c.Drones.Single(), c.Inventory.Single()));
        }
        var duplicate = XDocument.Parse(xml); Drone(duplicate.Root!).Element("gears")!.Add(new XElement(Gear(duplicate.Root!)));
        Assert.ThrowsExactly<InvalidOperationException>(() => Capture(duplicate.ToString()));
        var rows = Rows("gear.xml", "gears", "gear"); var source = rows.Single(g => g.Element("name")?.Value == "[Model] Maneuvering Autosoft");
        source.Element("rating")!.Value = "2";
        Assert.IsNotNull(Capture(xml, rows).Inventory.Single().Blocker);
        source.Element("rating")!.Value = "6"; source.Add(new XElement("wirelessbonus", new XElement("initiative", 1)));
        Assert.IsNotNull(Capture(xml, rows).Inventory.Single().Blocker);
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
            void Amend(int rating) => File.WriteAllText(amendment, $"<chummer><gears><gear><id>9d81218f-ee70-4304-9a09-ac865d84b8e0</id><rating>{rating}</rating></gear></gears></chummer>");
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

    [TestMethod]
    public void File_store_cancel_confirm_once_stale_owner_source_and_cold_reopen()
    {
        string directory = ReopenStateDirectory ?? Path.Combine(Path.GetTempPath(), "autosoft-" + Guid.NewGuid().ToString("N"));
        try
        {
            var owner = new OwnerScope("autosoft-test"); var store = new FileWorkspaceStore(directory); var resolver = Resolver();
            var document = new WorkspaceDocument(Fixture(), "sr5");
            var created = store.CreateWorkspaceDocument(owner, document); Assert.IsTrue(created.Success, created.Error);
            var id = created.Entry!.Value.Id; Assert.IsTrue(store.SaveCheckpoint(owner, id, created.Entry.Value.ContentRevision).Success);
            var read = store.ReadCareerGearEquipment(owner, id, resolver);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Available, read.Outcome, read.Error);
            Assert.IsNotNull(read.Catalog!.Autosofts, read.Catalog.AutosoftError);
            var preset = store.PreviewCareerGearEquipment(owner,read.Catalog.Binding,
                new(id,Guid.NewGuid(),new([]),"",false,Loadout:new(CharacterCareerLoadoutAction.Save,Guid.NewGuid(),"Windows configuration")),resolver);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Available,preset.Outcome);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Applied,store.CommitCareerGearEquipment(owner,preset.Command! with { ExplicitlyConfirmed=true },resolver).Outcome);
            var before = store.Get(owner,id).Value!; document=before.Document;
            read=store.ReadCareerGearEquipment(owner,id,resolver);
            var request = new CharacterCareerGearEquipmentRequest(id, Guid.NewGuid(), new([]), "", false, Autosoft: Selection());
            var preview = store.PreviewCareerGearEquipment(owner, read.Catalog.Binding, request, resolver);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Available, preview.Outcome, read.Catalog.Autosofts.Inventory.Single().Blocker);
            var canceled = new FileWorkspaceStore(directory).Get(owner, id).Value!;
            Assert.AreEqual(before.Document.Content, canceled.Document.Content); Assert.AreEqual(before.ContentRevision, canceled.ContentRevision);
            Assert.AreEqual(before.Document.AuxiliaryStateDigest, canceled.Document.AuxiliaryStateDigest);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Unavailable, store.CommitCareerGearEquipment(owner, preview.Command!, resolver).Outcome);
            var confirmed = preview.Command! with { ExplicitlyConfirmed = true };
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Unavailable, store.CommitCareerGearEquipment(new OwnerScope("other-owner"), confirmed, resolver).Outcome);
            Assert.AreEqual(before.Document.Content, store.Get(owner, id).Value!.Document.Content);
            Assert.IsFalse(CharacterCareerGearEquipmentTransaction.TryBuild(before, read.Catalog with { Binding = read.Catalog.Binding with { EnvironmentDigest = new string('a',64) } }, confirmed, out _, out _));
            var forged = confirmed with { Autosoft = confirmed.Autosoft! with { Copy = confirmed.Autosoft!.Copy with { Model = "other" } } };
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Unavailable, store.CommitCareerGearEquipment(owner, forged, resolver).Outcome);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Applied, store.CommitCareerGearEquipment(owner, confirmed, resolver).Outcome);
            var cold = new FileWorkspaceStore(directory); var after = cold.Get(owner, id).Value!;
            Assert.AreEqual(before.ContentRevision + 1, after.ContentRevision); Assert.AreEqual(after.ContentRevision, after.SavedRevision);
            Assert.IsTrue(XNode.DeepEquals(XDocument.Parse(CharacterDroneAutosoftTransaction.Apply(document, confirmed.Autosoft!).Content), XDocument.Parse(after.Document.Content)));
            Assert.AreEqual(2, after.Document.AuxiliaryState.CharacterCareerGearEquipmentReceipts!.Count);
            Assert.IsTrue(CharacterCareerGearEquipmentTransaction.Same(document.AuxiliaryState, after.Document.AuxiliaryState with { CharacterCareerGearEquipmentReceipts = after.Document.AuxiliaryState.CharacterCareerGearEquipmentReceipts.SkipLast(1).ToArray() }));
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Recorded, cold.CommitCareerGearEquipment(owner, confirmed, resolver).Outcome);
            Assert.AreEqual(after.ContentRevision, cold.Get(owner,id).Value!.ContentRevision);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Conflict, cold.PreviewCareerGearEquipment(owner, read.Catalog.Binding, request with { OperationId = Guid.NewGuid() }, resolver).Outcome);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Rejected, cold.CommitCareerGearEquipment(owner, confirmed with { Request = request with { OperationId = Guid.NewGuid() } }, resolver).Outcome);
            var current = cold.ReadCareerGearEquipment(owner,id,resolver);
            Assert.AreEqual(GearId, current.Catalog!.Autosofts!.Drones.Single().Assigned.Single().Id);
            if (ReopenStateDirectory is not null) File.WriteAllText(Path.Combine(directory,"probe.json"),JsonSerializer.Serialize(new { Workspace=id.Value, Revision=after.ContentRevision, Payload=CharacterCareerGearEquipmentTransaction.Hash(after.Document.Content) }));
        }
        finally { if (ReopenStateDirectory is null && Directory.Exists(directory)) Directory.Delete(directory,true); }
    }
}
