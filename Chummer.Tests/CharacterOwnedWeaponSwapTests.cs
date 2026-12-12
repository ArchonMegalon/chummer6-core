using System.Xml.Linq;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterOwnedWeaponSwapTests
{
    private static string? _coreRoot;
    public static string CoreRoot
    {
        get
        {
            if (_coreRoot is not null) return _coreRoot;
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, "Chummer", "data", "settings.xml"))) return _coreRoot = directory.FullName;
            throw new DirectoryNotFoundException("Canonical Chummer/data/settings.xml is required.");
        }
        set => _coreRoot = value;
    }
    public static string? ReopenStateDirectory;
    public static readonly Guid VehicleId = Guid.Parse("44444444-4444-4444-8444-444444444444");
    public static readonly Guid MountId = Guid.Parse("55555555-5555-4555-8555-555555555555");
    public static readonly Guid MountedId = Guid.Parse("66666666-6666-4666-8666-666666666666");
    public static readonly Guid InventoryId = Guid.Parse("77777777-7777-4777-8777-777777777777");
    private static readonly Guid BadId = Guid.Parse("88888888-8888-4888-8888-888888888888");
    private static XElement[] Rows(string file, string collection, string entry) => XDocument.Load(Path.Combine(CoreRoot, "Chummer", "data", file)).Root!.Element(collection)!.Elements(entry).ToArray();
    public static string Fixture(bool standard = false)
    {
        var vehicles = Rows("vehicles.xml", "vehicles", "vehicle");
        var mounts = Rows("vehicles.xml", "weaponmounts", "weaponmount");
        var weapons = Rows("weapons.xml", "weapons", "weapon");
        XElement Row(XElement[] rows, string name) => rows.Single(r => r.Element("name")?.Value == name);
        XElement Owned(string element, XElement source, Guid id) => new(element, new XElement("guid", id),
            new XElement("sourceid", source.Element("id")!.Value), new XElement("name", source.Element("name")!.Value),
            new XElement("category", source.Element("category")!.Value), new XElement("source", source.Element("source")!.Value));
        XElement Weapon(string name, Guid id)
        {
            var w = Owned("weapon", Row(weapons, name), id);
            w.Add(new XElement("equipped", "True"), new XElement("parentid", ""), new XElement("ammo", "10(c)"),
                new XElement("clips", new XElement("clip", new XElement("count", 0), new XElement("id", Guid.Empty))),
                new XElement("firingmode", "DogBrain"), new XElement("location", "locker"), new XElement("notes", "owned-sentinel"),
                new XElement("accessories", new XElement("accessory", new XElement("guid", Guid.NewGuid()), new XElement("name", "Scope"), new XElement("custom", "retain"))),
                new XElement("underbarrel", new XElement("weapon", new XElement("guid", Guid.NewGuid()), new XElement("name", "Child"), new XElement("parentid", id))),
                new XElement("unknown-state", new XAttribute("flag", "retain"), "opaque"));
            if (standard) { w.Element("underbarrel")!.RemoveNodes(); w.Element("accessories")!.RemoveNodes(); }
            return w;
        }
        var drone = Owned("vehicle", Row(vehicles, "MCT-Nissan Roto-drone (Medium)"), VehicleId);
        var light = Row(mounts, standard ? "Standard [SR5]" : "Light");
        var mount = Owned("weaponmount", light, MountId);
        var options = new XElement("weaponmountoptions");
        foreach (string name in standard ? new[] { "External [SR5]", "Flexible [SR5]", "Remote [SR5]" } : new[] { "External", "Fixed", "Remote" }) options.Add(Owned("weaponmountoption", Row(mounts, name), Guid.NewGuid()));
        mount.Add(new XElement("equipped", "True"), new XElement("weaponcapacity", 1),
            new XElement("weaponmountcategories", light.Element("weaponcategories")!.Value),
            new XElement("weapons", Weapon("Colt America L36", MountedId)), options, new XElement("mods"));
        drone.Add(new XElement("body", 4), new XElement("armor", 4), new XElement("pilot", 3),
            new XElement("physicalcmfilled", 2), new XElement("weaponmounts", mount), new XElement("sentinel", "vehicle-data"));
        return new XElement("character", new XElement("name", "Owned weapon swap fixture"),
            new XElement("gameedition", "SR5"), new XElement("metatype", "Human"), new XElement("buildmethod", "Priority"),
            new XElement("createdversion", "5.225.0"), new XElement("appversion", "5.225.0"), new XElement("settings", standard ? "223a11ff-80e0-428b-89a9-6ef1c243b8b6" : "67e25032-2a4e-42ca-97fa-69f7f608236c"),
            new XElement("customdatadirectorynames", (standard ? Array.Empty<string>() : new[] { "Chrome Flesh Stealth Errata", "Dark Terrors Stealth Errata", "Forbidden Arcana Stealth Errata", "No Future Stealth Errata" }).Select(n => new XElement("directoryname", n))),
            new XElement("created", "True"), new XElement("nuyen", "12500"), new XElement("karma", 12),
            new XElement("gears"), new XElement("armors"), new XElement("improvements"), new XElement("expenses", new XElement("sentinel", "ledger")),
            new XElement("weapons", Weapon("Fichetti Security 600", InventoryId), Weapon("Ares Alpha", BadId)),
            new XElement("vehicles", drone), new XElement("unknown-character", "preserved")).ToString(SaveOptions.DisableFormatting);
    }
    public static CharacterOwnedWeaponSwapCatalog Capture(string xml) => CharacterOwnedWeaponSwapTransaction.Capture(xml,
        Rows("vehicles.xml", "weaponmounts", "weaponmount"), Rows("weapons.xml", "weapons", "weapon"), Rows("vehicles.xml", "vehicles", "vehicle"));
    private static CharacterOwnedWeaponSwapSelection Selection(Guid? incoming = null) => new(VehicleId, MountId, MountedId, incoming ?? InventoryId);
    private static FileSystemCharacterSourceDataResolver Resolver() => new(new FileSystemContentOverlayCatalogService(CoreRoot, CoreRoot, null));
    private static XElement Mount(XDocument doc) => doc.Root!.Element("vehicles")!.Element("vehicle")!.Element("weaponmounts")!.Element("weaponmount")!;
    private static XElement Weapon(XElement container, Guid id) => container.Elements("weapon").Single(w => w.Element("guid")!.Value == id.ToString());
    private static XElement Row(XElement[] rows, string name) => rows.Single(r => r.Element("name")?.Value == name);

    public static string CommonStockFixture()
    {
        var document = XDocument.Parse(Fixture(standard: true));
        ReplaceSource(Weapon(Mount(document).Element("weapons")!, MountedId),
            Row(Rows("weapons.xml", "weapons", "weapon"), "AK-97"));
        ReplaceSource(Weapon(document.Root!.Element("weapons")!, InventoryId),
            Row(Rows("weapons.xml", "weapons", "weapon"), "Ingram Smartgun X"));
        ReplaceSource(Weapon(document.Root.Element("weapons")!, BadId),
            Row(Rows("weapons.xml", "weapons", "weapon"), "Ares Desert Strike"));
        return document.ToString(SaveOptions.DisableFormatting);
    }

    private static void ReplaceSource(XElement saved, XElement source)
    {
        saved.SetElementValue("sourceid", source.Element("id")!.Value);
        foreach (string field in new[] { "name", "category", "source", "ammo" })
            if (source.Element(field) is { } value) saved.SetElementValue(field, value.Value);
    }

    [TestMethod]
    public void Stock_roto_drone_standard_mount_swaps_assault_rifle_for_owned_smg()
    {
        string xml = CommonStockFixture();
        var context = Resolver().TryCreateContext(xml)!;
        Assert.IsTrue(context.TryResolveOwnedWeaponSwapCatalog(xml, out var catalog));
        var mount = catalog!.Mounts.Single();
        var incoming = catalog.Inventory.Single(w => w.Id == InventoryId);
        Assert.IsNull(CharacterOwnedWeaponSwapTransaction.Blocker(mount, mount.Weapons.Single(), incoming));
        Assert.AreEqual(1, mount.Capacity);
        var original = XDocument.Parse(xml);
        var result = CharacterOwnedWeaponSwapTransaction.Apply(new WorkspaceDocument(xml, "sr5"),
            new(Selection(), mount, mount.Weapons.Single(), incoming));
        var saved = XDocument.Parse(result.Content);
        Assert.IsTrue(XNode.DeepEquals(Weapon(original.Root!.Element("weapons")!, InventoryId),
            Weapon(Mount(saved).Element("weapons")!, InventoryId)));
        Assert.IsTrue(XNode.DeepEquals(Weapon(Mount(original).Element("weapons")!, MountedId),
            Weapon(saved.Root!.Element("weapons")!, MountedId)));
    }

    [TestMethod]
    public void Retained_mount_amendment_controls_admission_and_saved_restriction_mismatch_is_refused()
    {
        var document = XDocument.Parse(CommonStockFixture());
        ReplaceSource(Weapon(document.Root!.Element("weapons")!, BadId),
            Row(Rows("weapons.xml", "weapons", "weapon"), "Colt America L36"));
        var stock = Capture(document.ToString(SaveOptions.DisableFormatting));
        var stockMount = stock.Mounts.Single();
        Assert.IsNull(CharacterOwnedWeaponSwapTransaction.Blocker(stockMount, stockMount.Weapons.Single(),
            stock.Inventory.Single(w => w.Id == BadId)), "The stock mount must admit the weapon excluded by the amendment.");
        var source = Row(Rows("vehicles.xml", "weaponmounts", "weaponmount"), "Standard [SR5]");
        var mount = Mount(document);
        const string directory = "Mount category regression";
        const string manifestId = "31111111-1111-4111-8111-111111111112";
        const string categories = "Assault Rifles,Submachine Guns";
        mount.SetElementValue("weaponmountcategories", categories);
        document.Root!.Element("customdatadirectorynames")!.Add(new XElement("directoryname", directory));
        string xml = document.ToString(SaveOptions.DisableFormatting);
        // A narrow test amendment over the real stock mount. Admission must come from
        // these frozen bytes, including after the temporary live source tree is gone.
        string temporary = Path.Combine(Path.GetTempPath(), "mount-amend-" + Guid.NewGuid().ToString("N"));
        CharacterCreationRuleSourceCapture? capture;
        CharacterCreationRuleSourceCapture? changedCapture;
        try
        {
            string data = Path.Combine(temporary, "Chummer", "data");
            Directory.CreateDirectory(data);
            foreach (string path in Directory.EnumerateFileSystemEntries(Path.Combine(CoreRoot, "Chummer", "data")))
            {
                if (Path.GetFileName(path) == "settings.xml") continue;
                string target = Path.Combine(data, Path.GetFileName(path));
                if (Directory.Exists(path)) Directory.CreateSymbolicLink(target, path);
                else File.CreateSymbolicLink(target, path);
            }
            string custom = Path.Combine(temporary, "Chummer", "customdata", directory);
            Directory.CreateDirectory(custom);
            File.WriteAllText(Path.Combine(custom, "manifest.xml"),
                $"<manifest><guid>{manifestId}</guid><version>1</version><authors><author><name>test</name><main>true</main></author></authors><descriptions><description><text>Mount admission regression fixture</text><lang>en-us</lang></description></descriptions></manifest>");
            new XDocument(new XElement("chummer", new XElement("weaponmounts", new XElement("weaponmount",
                new XElement("id", source.Element("id")!.Value), new XElement("weaponcategories", categories)))))
                .Save(Path.Combine(custom, "amend_mount_vehicles.xml"));
            var settings = XDocument.Load(Path.Combine(CoreRoot, "Chummer", "data", "settings.xml"));
            var profile = settings.Descendants("setting").Single(n => n.Element("id")?.Value == document.Root.Element("settings")!.Value);
            profile.Element("customdatadirectorynames")!.Add(new XElement("customdatadirectoryname",
                new XElement("directoryname", manifestId + ">1"), new XElement("enabled", "True"), new XElement("order", 0)));
            settings.Save(Path.Combine(data, "settings.xml"));
            var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(temporary, temporary, temporary));
            Assert.IsNotNull(resolver.TryCreateContext(xml), "Amended mount settings context unavailable.");
            Assert.IsTrue(resolver.TryCaptureRuleSources(xml, out capture));
            // Capture retains selected inputs without granting every consumer execution authority.
            // This range input changes the capture, but mount eligibility consumes vehicles/weapons.
            File.WriteAllText(Path.Combine(custom, "amend_fixture_ranges.xml"),
                "<chummer><modifiers><short>-2</short></modifiers></chummer>");
            var changedResolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(temporary, temporary, temporary));
            Assert.IsTrue(changedResolver.TryCaptureRuleSources(xml, out changedCapture));
            Assert.AreNotEqual(capture!.IntegrityDigest, changedCapture!.IntegrityDigest,
                "The added selected range input must be retained, not silently discarded.");
        }
        finally { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); }
        foreach (var retained in new[] { capture!, changedCapture! })
        {
            Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
                retained.ExportPrivateInputs(), retained.IntegrityDigest, out var restored));
            var context = restored!.CreateReplayResolver().TryCreateContext(xml);
            Assert.IsNotNull(context, "Retained mount settings must replay without the live source tree.");
            Assert.IsTrue(context.TryResolveOwnedWeaponSwapCatalog(xml, out var catalog));
            var selected = catalog!.Mounts.Single();
            var incoming = catalog.Inventory.Single(w => w.Id == InventoryId);
            Assert.IsNull(CharacterOwnedWeaponSwapTransaction.Blocker(selected, selected.Weapons.Single(), incoming));
            Assert.AreEqual(1, selected.Capacity);
            CollectionAssert.AreEquivalent(new[] { "Assault Rifles", "Submachine Guns" }, selected.AllowedCategories.ToArray());
            var swapped = CharacterOwnedWeaponSwapTransaction.Apply(new WorkspaceDocument(xml, "sr5"),
                new(Selection(), selected, selected.Weapons.Single(), incoming));
            Assert.IsNotNull(Weapon(Mount(XDocument.Parse(swapped.Content)).Element("weapons")!, InventoryId));

            // A valid owned weapon admitted by stock is refused by the retained mount amendment.
            var excluded = catalog.Inventory.Single(w => w.Id == BadId);
            Assert.IsNull(excluded.Blocker, excluded.Blocker);
            Assert.AreEqual("This weapon category or model is not allowed in the selected mount.",
                CharacterOwnedWeaponSwapTransaction.Blocker(selected, selected.Weapons.Single(), excluded));

            // Saved labels cannot broaden the retained amendment's admission list.
            var mismatched = XDocument.Parse(xml);
            Mount(mismatched).SetElementValue("weaponmountcategories", source.Element("weaponcategories")!.Value);
            Assert.IsTrue(context.TryResolveOwnedWeaponSwapCatalog(mismatched.ToString(SaveOptions.DisableFormatting), out var mismatch));
            var blocked = mismatch!.Mounts.Single();
            Assert.AreEqual("Saved mount category restrictions differ from the current source.", blocked.Blocker);
            foreach (Guid candidate in new[] { InventoryId, BadId })
                Assert.AreEqual(blocked.Blocker, CharacterOwnedWeaponSwapTransaction.Blocker(blocked,
                    blocked.Weapons.Single(), mismatch.Inventory.Single(w => w.Id == candidate)));
        }
    }

    [TestMethod]
    public void Canonical_mount_constraints_children_and_complete_exchange_are_preserved()
    {
        string xml = Fixture();
        var catalog = Capture(xml); var mount = catalog.Mounts.Single();
        Assert.IsNull(mount.Blocker, mount.Blocker);
        var incoming = catalog.Inventory.Single(w => w.Id == InventoryId);
        Assert.IsNull(CharacterOwnedWeaponSwapTransaction.Blocker(mount, mount.Weapons.Single(), incoming));
        var plan = new CharacterOwnedWeaponSwapPlan(Selection(), mount, mount.Weapons.Single(), incoming);
        var document = new WorkspaceDocument(xml, "sr5");
            document = document with { State = document.State with { AuxiliaryState = new WorkspaceDocumentAuxiliaryState
            {
                CharacterCareerLoadoutPresets = [new(Guid.NewGuid(), "Windows configuration", [])],
                ExtensionData = new Dictionary<string, JsonElement> { ["externalState"] = JsonDocument.Parse("{\"sentinel\":42}").RootElement.Clone() }
            } } };

        var after = CharacterOwnedWeaponSwapTransaction.Apply(document, plan);
        var old = XDocument.Parse(xml); var next = XDocument.Parse(after.Content);
        Assert.IsTrue(XNode.DeepEquals(Weapon(old.Root!.Element("weapons")!, InventoryId), Weapon(Mount(next).Element("weapons")!, InventoryId)));
        Assert.IsTrue(XNode.DeepEquals(Weapon(Mount(old).Element("weapons")!, MountedId), Weapon(next.Root!.Element("weapons")!, MountedId)));
        // Reverse the containment change; every other element, attribute and child must match.
        var a = Weapon(Mount(next).Element("weapons")!, InventoryId); var b = Weapon(next.Root!.Element("weapons")!, MountedId);
        a.ReplaceWith(new XElement(b)); b.ReplaceWith(new XElement(a));
        Assert.IsTrue(XNode.DeepEquals(old, next), "Ancillary XML changed.");
        Assert.AreEqual(document.AuxiliaryStateDigest, after.AuxiliaryStateDigest);
        Assert.IsNull(Capture(after.Content).Mounts.Single().Blocker);
        var context = Resolver().TryCreateContext(xml);
        Assert.IsNotNull(context, "Source context unavailable.");
        Assert.IsTrue(context.TryResolveOwnedWeaponSwapCatalog(xml, out var projected));
        Assert.IsNull(projected!.Mounts.Single().Blocker);
    }

    [TestMethod]
    public void Incompatible_category_capacity_components_and_identity_are_refused()
    {
        string xml = Fixture(); var catalog = Capture(xml); var mount = catalog.Mounts.Single();
        Assert.IsNotNull(CharacterOwnedWeaponSwapTransaction.Blocker(mount, mount.Weapons.Single(), catalog.Inventory.Single(w => w.Id == BadId)));
        var capacity = XDocument.Parse(xml); Mount(capacity).Element("weaponcapacity")!.Value = "2";
        Assert.IsNotNull(Capture(capacity.ToString()).Mounts.Single().Blocker);
        var options = XDocument.Parse(xml); var option = Mount(options).Element("weaponmountoptions")!.Elements().Last();
        var disallowed = Rows("vehicles.xml", "weaponmounts", "weaponmount").Single(r => r.Element("name")?.Value == "Remote [SR5]");
        option.Element("sourceid")!.Value = disallowed.Element("id")!.Value; option.Element("name")!.Value = "Remote [SR5]";
        Assert.IsNotNull(Capture(options.ToString()).Mounts.Single().Blocker);
        var duplicate = XDocument.Parse(xml); duplicate.Root!.Element("weapons")!.Add(new XElement(duplicate.Root.Element("weapons")!.Elements().First()));
        Assert.ThrowsExactly<InvalidOperationException>(() => Capture(duplicate.ToString()));
        var disabled = XDocument.Parse(xml); Mount(disabled).Element("equipped")!.Value = "False";
        Assert.IsNotNull(Capture(disabled.ToString()).Mounts.Single().Blocker);
        var disabledBook = XDocument.Parse(xml);
        disabledBook.Root!.Element("settings")!.Value = "223a11ff-80e0-428b-89a9-6ef1c243b8b6";
        disabledBook.Root.Element("customdatadirectorynames")!.RemoveNodes();
        var context = Resolver().TryCreateContext(disabledBook.ToString())!;
        Assert.IsTrue(context.TryResolveOwnedWeaponSwapCatalog(disabledBook.ToString(), out var disabledCatalog));
        Assert.IsNotNull(disabledCatalog!.Mounts.Single().Blocker);
        var loaded = XDocument.Parse(xml); loaded.Root!.Element("weapons")!.Elements().First().Element("clips")!.Element("clip")!.Element("id")!.Value = Guid.NewGuid().ToString();
        Assert.IsNotNull(Capture(loaded.ToString()).Inventory.First().Blocker);
        var installed = XDocument.Parse(xml); Mount(installed).Element("mods")!.Add(new XElement("mod", new XElement("guid", Guid.NewGuid())));
        Assert.IsNotNull(Capture(installed.ToString()).Mounts.Single().Blocker);
    }

    [TestMethod]
    public void Actual_file_store_preview_cancel_stale_confirm_reopen_and_replay()
    {
        string directory = ReopenStateDirectory ?? Path.Combine(Path.GetTempPath(), "owned-swap-" + Guid.NewGuid().ToString("N"));
        try
        {
            var owner = new OwnerScope("weapon-swap-test");
            var resolver = Resolver(); var store = new FileWorkspaceStore(directory);
            var document = new WorkspaceDocument(CommonStockFixture(), "sr5");
            var created = store.CreateWorkspaceDocument(owner, document);
            Assert.IsTrue(created.Success, created.Error); var id = created.Entry!.Value.Id;
            Assert.IsTrue(store.SaveCheckpoint(owner, id, created.Entry.Value.ContentRevision).Success);
            var saved = store.Get(owner, id).Value!;
            Assert.IsTrue(resolver.TryCaptureRuleSources(document.Content, out var capture), "Rules capture unavailable.");
            Assert.IsTrue(CharacterCareerGearEquipmentTransaction.TryEnvironment(resolver, document.Content, out _), "Environment unavailable.");
            var read = store.ReadCareerGearEquipment(owner, id, resolver);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Available, read.Outcome, read.Error);
            Assert.IsNotNull(read.Catalog!.WeaponSwaps, read.Catalog.WeaponSwapError);
            var directLoadout = CharacterCareerLoadoutTransaction.Capture(document.Content, null, CharacterGearEquipmentCapture.ProjectAll(document.Content));
            Assert.IsNotNull(read.Catalog.Loadouts, read.Catalog.LoadoutError);
            var presetRequest = new CharacterCareerGearEquipmentRequest(id, Guid.NewGuid(), new([]), "", false,
                Loadout: new(CharacterCareerLoadoutAction.Save, Guid.NewGuid(), "Windows configuration"));
            Assert.IsTrue(CharacterCareerGearEquipmentTransaction.TryPlan(read.Catalog, presetRequest, out var pp), "Preset direct plan unavailable.");
            Assert.IsTrue(CharacterCareerGearEquipmentTransaction.TryBuild(saved, read.Catalog, pp! with { ExplicitlyConfirmed = true }, out _, out _), "Preset direct build unavailable.");
            var presetPreview = store.PreviewCareerGearEquipment(owner, read.Catalog.Binding, presetRequest, resolver);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Available, presetPreview.Outcome);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Applied, store.CommitCareerGearEquipment(owner,
                presetPreview.Command! with { ExplicitlyConfirmed = true }, resolver).Outcome);
            saved = store.Get(owner, id).Value!;
            document = saved.Document;
            read = store.ReadCareerGearEquipment(owner, id, resolver);
            var request = new CharacterCareerGearEquipmentRequest(id, Guid.NewGuid(), new([]), "", false, WeaponSwap: Selection());
            var preview = store.PreviewCareerGearEquipment(owner, read.Catalog.Binding, request, resolver);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Available, preview.Outcome);
            Assert.IsNotNull(preview.Command?.WeaponSwap);
            // Cancel is abandoning the unconfirmed preview: no receipt, debit or revision.
            var canceled = new FileWorkspaceStore(directory).Get(owner, id).Value!;
            Assert.AreEqual(saved.ContentRevision, canceled.ContentRevision);
            Assert.AreEqual(saved.Document.Content, canceled.Document.Content);
            Assert.AreEqual(saved.Document.AuxiliaryStateDigest, canceled.Document.AuxiliaryStateDigest);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Unavailable, store.CommitCareerGearEquipment(owner, preview.Command!, resolver).Outcome);
            var confirmed = preview.Command! with { ExplicitlyConfirmed = true };
            var result = store.CommitCareerGearEquipment(owner, confirmed, resolver);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Applied, result.Outcome);
            var cold = new FileWorkspaceStore(directory); var reopened = cold.Get(owner, id).Value!;
            Assert.AreEqual(saved.ContentRevision + 1, reopened.ContentRevision); Assert.AreEqual(reopened.ContentRevision, reopened.SavedRevision);
            var expected = CharacterOwnedWeaponSwapTransaction.Apply(document, confirmed.WeaponSwap!);
            Assert.IsTrue(XNode.DeepEquals(XDocument.Parse(expected.Content), XDocument.Parse(reopened.Document.Content)));
            Assert.IsTrue(CharacterCareerGearEquipmentTransaction.Same(document.AuxiliaryState,
                reopened.Document.AuxiliaryState with { CharacterCareerGearEquipmentReceipts = reopened.Document.AuxiliaryState.CharacterCareerGearEquipmentReceipts!.SkipLast(1).ToArray() }), "Ancillary workspace state changed.");
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Recorded, cold.CommitCareerGearEquipment(owner, confirmed, resolver).Outcome);
            Assert.AreEqual(reopened.ContentRevision, cold.Get(owner, id).Value!.ContentRevision);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Conflict, cold.PreviewCareerGearEquipment(owner, read.Catalog.Binding,
                request with { OperationId = Guid.NewGuid() }, resolver).Outcome);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Unavailable, cold.CommitCareerGearEquipment(new OwnerScope("another-owner"), confirmed, resolver).Outcome);
            var current = cold.ReadCareerGearEquipment(owner, id, resolver);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Available, current.Outcome);
            Assert.AreEqual(InventoryId, current.Catalog!.WeaponSwaps!.Mounts.Single().Weapons.Single().Id);
            // A separate stale confirmation is rejected without moving or charging anything.
            var stale = confirmed with { Request = confirmed.Request with { OperationId = Guid.NewGuid() } };
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Rejected, cold.CommitCareerGearEquipment(owner, stale, resolver).Outcome);
            Assert.AreEqual(reopened.Document.Content, cold.Get(owner, id).Value!.Document.Content);
            if (ReopenStateDirectory is not null)
                File.WriteAllText(Path.Combine(directory, "probe.json"), JsonSerializer.Serialize(new
                {
                    Workspace = id.Value, Revision = reopened.ContentRevision,
                    Payload = CharacterCareerGearEquipmentTransaction.Hash(reopened.Document.Content)
                }));
        }
        finally { if (ReopenStateDirectory is null && Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
