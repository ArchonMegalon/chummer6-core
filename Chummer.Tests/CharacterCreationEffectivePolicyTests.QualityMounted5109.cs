using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void QualityMounted5109_stock_ambidextrous_retains_native_simple_lifestyle_inventory_and_rounds(bool loaded)
    {
        using var fixture = new QualityArmsFixture4777();
        var lifestyles = AddStockLifestyleLoad5109(fixture, loaded);
        var lifestyle = lifestyles.Elements("lifestyle").Single();
        Assert.AreEqual("Standard", lifestyle.Element("type")!.Value);
        Assert.IsFalse(lifestyle.Element("lifestylequalities")!.HasElements);
        fixture.SetCopies(0);
        var ordinary = fixture.Read();
        Assert.IsNull(ordinary.UnavailableReason, ordinary.UnavailableReason);
        AssertAuthenticatedQualityLoadCustody4798(fixture, loaded);

        fixture.SetCopies(1);
        Assert.AreEqual("Ambidextrous", XElement.Parse(fixture.SourceXml).Element("name")!.Value);
        Assert.AreEqual("{arm} - 1", XElement.Parse(fixture.SourceXml).Element("limit")!.Value);
        string before = fixture.Xml;
        string data = Path.GetDirectoryName(fixture.QualityPath)!;
        string[] paths = [fixture.QualityPath, Path.Combine(data, "lifestyles.xml"),
            Path.Combine(data, "weapons.xml"), Path.Combine(data, "gear.xml"), Path.Combine(data, "armor.xml")];
        var sourcesBefore = paths.Select(File.ReadAllText).ToArray();
        var actual = fixture.Read();
        Assert.IsNull(actual.UnavailableReason, actual.UnavailableReason);
        Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(actual.AuthorityDigest));
        CollectionAssert.AreEqual(ordinary.Attributes.ToArray(), actual.Attributes.ToArray());
        CollectionAssert.AreEqual(ordinary.Skills.Select(skill => (skill.Guid, skill.EffectiveRating, skill.DicePool, skill.UnavailableReason)).ToArray(),
            actual.Skills.Select(skill => (skill.Guid, skill.EffectiveRating, skill.DicePool, skill.UnavailableReason)).ToArray());
        Assert.AreEqual(actual.AuthorityDigest, fixture.Read().AuthorityDigest);
        AssertAuthenticatedQualityLoadCustody4798(fixture, loaded);
        Assert.IsTrue(XNode.DeepEquals(ReadQualityMountedStock5109().Element("lifestyles"), lifestyles));
        Assert.AreEqual(before, fixture.Xml);
        CollectionAssert.AreEqual(sourcesBefore, paths.Select(File.ReadAllText).ToArray());
    }

    [TestMethod]
    [DataRow("duplicate-owner")]
    [DataRow("malformed-owner")]
    [DataRow("ammunition-source")]
    [DataRow("duplicate-base")]
    [DataRow("quality-owned-by-lifestyle")]
    public void QualityMounted5109_native_lifestyle_does_not_relax_owner_reconciliation(string fault)
    {
        using var fixture = new QualityArmsFixture4777();
        AddStockLifestyleLoad5109(fixture, loaded: true);
        var baseline = fixture.Read();
        Assert.IsNull(baseline.UnavailableReason, baseline.UnavailableReason);
        AssertAuthenticatedQualityLoadCustody4798(fixture, loaded: true);
        var lifestyle = fixture.Character.Element("lifestyles")!.Element("lifestyle")!;
        switch (fault)
        {
            case "duplicate-owner":
                lifestyle.Parent!.Add(new XElement(lifestyle));
                break;
            case "malformed-owner":
                lifestyle.SetElementValue("guid", "not-a-guid");
                break;
            case "ammunition-source":
                lifestyle.SetElementValue("sourceid", fixture.Character.Element("gears")!.Element("gear")!.Element("sourceid")!.Value);
                break;
            case "duplicate-base":
                lifestyle.Add(new XElement(lifestyle.Element("baselifestyle")!));
                break;
            case "quality-owned-by-lifestyle":
                fixture.Character.Element("improvements")!.Elements().Single()
                    .SetElementValue("sourcename", lifestyle.Element("guid")!.Value);
                break;
            default:
                Assert.Fail($"Unknown lifestyle fault: {fault}");
                break;
        }
        AssertUnavailableQualityArms4777(fixture);
        AssertNoAffectedQualityLoadCustody4798(fixture);
    }

    [TestMethod]
    [DataRow("malformed-weapon-owner")]
    [DataRow("duplicate-weapon-owner")]
    [DataRow("mixed-gear-ownership")]
    [DataRow("weapon-parent")]
    [DataRow("quality-owned-by-vehicle")]
    [DataRow("spoofed-vehicle-source")]
    [DataRow("spoofed-vehicle-body")]
    [DataRow("mount-capacity")]
    [DataRow("mount-option-source")]
    [DataRow("duplicate-mount-option")]
    [DataRow("loaded-sensor")]
    [DataRow("fractional-clip")]
    public void QualityMounted5109_malformed_mounted_graphs_withhold_affected_rounds(string fault)
    {
        using var fixture = new QualityArmsFixture4777();
        var root = ReadQualityMountedCharacter5109(fixture);
        var (weaponId, gearId) = AssertQualityMountedCustodyPrecondition5109(fixture, root);
        var vehicle = root.Element("vehicles")!.Element("vehicle")!;
        var mount = vehicle.Element("weaponmounts")!.Element("weaponmount")!;
        var weapon = mount.Element("weapons")!.Element("weapon")!;
        var ammo = root.Element("gears")!.Element("gear")!;
        var options = mount.Element("weaponmountoptions")!;
        switch (fault)
        {
            case "malformed-weapon-owner":
                weapon.SetElementValue("guid", "not-a-guid");
                break;
            case "duplicate-weapon-owner":
                root.Add(new XElement("weapons", new XElement(weapon)));
                break;
            case "mixed-gear-ownership":
                var secondAmmo = new XElement(ammo);
                secondAmmo.SetElementValue("guid", "1eed8688-cfc4-4898-86c0-6c8c0fbc5109");
                root.Add(new XElement("gear", secondAmmo));
                break;
            case "weapon-parent":
                weapon.SetElementValue("parentid", ammo.Element("guid")!.Value);
                break;
            case "quality-owned-by-vehicle":
                root.Element("improvements")!.Elements().Single()
                    .SetElementValue("sourcename", vehicle.Element("guid")!.Value);
                break;
            case "spoofed-vehicle-source":
                vehicle.SetElementValue("sourceid", weapon.Element("sourceid")!.Value);
                break;
            case "spoofed-vehicle-body":
                vehicle.SetElementValue("body", (int)vehicle.Element("body")! + 1);
                break;
            case "mount-capacity":
                mount.SetElementValue("weaponcapacity", (int)mount.Element("weaponcapacity")! + 1);
                break;
            case "mount-option-source":
                options.Elements("weaponmountoption").Single(row => row.Element("category")!.Value == "Control")
                    .SetElementValue("sourceid", weapon.Element("sourceid")!.Value);
                break;
            case "duplicate-mount-option":
                options.Add(new XElement(options.Elements().First()));
                break;
            case "loaded-sensor":
                var sensor = vehicle.Element("gears")!.Elements("gear")
                    .Single(row => row.Element("name")!.Value == "Sensor Array");
                weapon.Element("clips")!.Element("clip")!.SetElementValue("id", sensor.Element("guid")!.Value);
                break;
            case "fractional-clip":
                weapon.Element("clips")!.Element("clip")!.SetElementValue("count", "1.5");
                break;
            default:
                Assert.Fail($"Unknown mounted graph fault: {fault}");
                break;
        }
        AssertNoQualityMountedCustody5109(fixture, root, weaponId, gearId);
    }

    [TestMethod]
    public void QualityMounted5109_vehicle_and_lifestyle_do_not_supply_an_extra_arm_for_quality_copies()
    {
        using var fixture = new QualityArmsFixture4777();
        var root = ReadQualityMountedCharacter5109(fixture);
        var (weaponId, gearId) = AssertQualityMountedCustodyPrecondition5109(fixture, root);
        fixture.SetCopies(2);
        foreach (string section in new[] { "qualities", "improvements" })
            root.Element(section)!.ReplaceWith(new XElement(fixture.Character.Element(section)!));
        Assert.HasCount(2, root.Element("qualities")!.Elements()
            .Select(row => row.Element("guid")!.Value).Distinct().ToArray());
        AssertNoQualityMountedCustody5109(fixture, root, weaponId, gearId);
    }

    [TestMethod]
    [DataRow("Armor")]
    [DataRow("AddLimb")]
    public void QualityMounted5109_mounted_ownership_does_not_authorize_an_active_bonus_or_limb(string type)
    {
        using var fixture = new QualityArmsFixture4777();
        var root = ReadQualityMountedCharacter5109(fixture);
        var (weaponId, gearId) = AssertQualityMountedCustodyPrecondition5109(fixture, root);
        var weapon = root.Descendants("weapon").Single();
        string path = Path.Combine(Path.GetDirectoryName(fixture.QualityPath)!, "weapons.xml");
        var document = XDocument.Load(path);
        var source = document.Descendants("weapon")
            .Single(row => row.Element("id")?.Value == weapon.Element("sourceid")!.Value);
        var bonus = new XElement("bonus", type == "AddLimb"
            ? new XElement("addlimb", new XElement("limbslot", "arm"), new XElement("val", 2))
            : new XElement("armor", 1));
        Assert.IsFalse(source.Element("bonus")?.HasElements == true);
        source.SetElementValue("bonus", null);
        source.Add(bonus);
        document.Save(path);
        weapon.Add(new XElement(bonus));
        string sourceBefore = File.ReadAllText(path);

        // Keep the native source, saved bonus and enabled effect together. A
        // mounted owner cannot make this unsupported character mechanic inert.
        var effect = new XElement(root.Element("improvements")!.Elements().Single());
        effect.SetElementValue("improvementsource", "Weapon");
        effect.SetElementValue("sourcename", weapon.Element("guid")!.Value);
        effect.SetElementValue("improvementttype", type);
        effect.SetElementValue("improvedname", type == "AddLimb" ? "arm" : "");
        effect.SetElementValue("val", type == "AddLimb" ? "2" : "1");
        Assert.AreEqual("1", effect.Element("enabled")!.Value);
        root.Element("improvements")!.Add(effect);
        AssertNoQualityMountedCustody5109(fixture, root, weaponId, gearId);
        Assert.AreEqual(sourceBefore, File.ReadAllText(path));
    }

    [TestMethod]
    [DataRow("vehicle", "vehicles.xml", "bonus", false)]
    [DataRow("weaponmount", "vehicles.xml", "bonus", false)]
    [DataRow("weapon", "weapons.xml", "bonus", false)]
    [DataRow("weapon", "weapons.xml", "wirelessbonus", false)]
    [DataRow("gear", "gear.xml", "bonus", false)]
    [DataRow("lifestyle", "lifestyles.xml", "bonus", false)]
    [DataRow("vehicle", "vehicles.xml", "bonus", true)]
    [DataRow("lifestyle", "lifestyles.xml", "bonus", true)]
    public void QualityMounted5109_authenticated_inventory_cannot_launder_unsupported_source_mechanics(
        string kind, string file, string field, bool limb)
    {
        using var fixture = new QualityArmsFixture4777();
        var root = ReadQualityMountedCharacter5109(fixture);
        var (weaponId, gearId) = AssertQualityMountedCustodyPrecondition5109(fixture, root);
        var saved = kind == "gear" ? root.Element("gears")!.Element("gear")! : root.Descendants(kind).Single();
        string path = Path.Combine(Path.GetDirectoryName(fixture.QualityPath)!, file);
        var document = XDocument.Load(path);
        var source = document.Descendants(kind).Single(row => row.Element("id")?.Value == saved.Element("sourceid")!.Value);
        var bonus = source.Element(field);
        if (bonus is null) source.Add(bonus = new XElement(field));
        Assert.IsFalse(bonus.HasElements);
        bonus.Add(limb ? new XElement("addlimb", new XElement("limbslot", "arm"), new XElement("val", 2))
            : new XElement("armor", 1));
        document.Save(path);
        string sourceBefore = File.ReadAllText(path);

        // Recreate the resolver after editing real fixture source bytes. A known
        // owner identity, or wireless being off, cannot erase an unknown mechanic.
        AssertNoQualityMountedCustody5109(fixture, root, weaponId, gearId);
        Assert.AreEqual(sourceBefore, File.ReadAllText(path));
    }

    private static XElement AddStockLifestyleLoad5109(QualityArmsFixture4777 fixture, bool loaded)
    {
        // Match the saved Street row's lack of a grid subscription while keeping
        // the fixture's Karma build method. All-sources Karma enables HT grids.
        fixture.Character.SetElementValue("settings", CharacterCreationBootstrapProfiles.LegacyKarmaSettingsProfileId);
        AddQualityLoad4798(fixture, loaded);
        var context = QualityLoadResolver4798(fixture).TryCreateContext(fixture.Xml);
        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveCreationLifestylesAuthority(out var authority));
        Assert.IsFalse(authority.FreeGridsEnabled);
        var lifestyles = new XElement(ReadQualityMountedStock5109().Element("lifestyles")!);
        fixture.Character.Add(lifestyles);
        return lifestyles;
    }

    private static XElement ReadQualityMountedStock5109() => XElement.Load(Path.Combine(
        CharacterCreationFinalizationServiceTests.ReadyContext.FindCoreRoot(),
        "Chummer.Tests", "TestData", "DroneAttack", "StockLoaded.chum5"));

    private static XElement ReadQualityMountedCharacter5109(QualityArmsFixture4777 fixture)
    {
        var root = ReadQualityMountedStock5109();
        foreach (string section in new[] { "qualities", "improvements" })
        {
            Assert.IsFalse(root.Element(section)!.HasElements);
            root.Element(section)!.ReplaceWith(new XElement(fixture.Character.Element(section)!));
        }
        return root;
    }

    private static (Guid WeaponId, Guid GearId) AssertQualityMountedCustodyPrecondition5109(
        QualityArmsFixture4777 fixture, XElement root)
    {
        Guid weaponId = Guid.Parse(root.Descendants("weapon").Single().Element("guid")!.Value);
        Guid gearId = Guid.Parse(root.Element("gears")!.Element("gear")!.Element("guid")!.Value);
        string before = root.ToString(SaveOptions.DisableFormatting);
        var diagnostics = new List<SessionPlayDiagnostic>();
        var physical = CharacterSheetDerivedQuery.ParsePhysicalAmmunition5701(before,
            QualityLoadResolver4798(fixture), diagnostics, out _, out _, out var custody);
        Assert.IsNull(physical.UnavailableReason, physical.UnavailableReason);
        Assert.IsNotNull(custody, string.Join("; ", diagnostics));
        Assert.IsTrue(custody.Weapons.Any(row => row.WeaponId == weaponId
            && row.LoadedGearId == gearId && row.LoadedRounds > 0));
        Assert.AreEqual(before, root.ToString(SaveOptions.DisableFormatting));
        return (weaponId, gearId);
    }

    private static void AssertNoQualityMountedCustody5109(QualityArmsFixture4777 fixture,
        XElement root, Guid weaponId, Guid gearId)
    {
        string before = root.ToString(SaveOptions.DisableFormatting);
        var diagnostics = new List<SessionPlayDiagnostic>();
        CharacterSheetDerivedQuery.ParsePhysicalAmmunition5701(before,
            QualityLoadResolver4798(fixture), diagnostics, out _, out var weapons, out var custody);
        string reason = string.Join("; ", diagnostics);
        // Either complete refusal or local withholding is valid. Neither may
        // expose the affected weapon, its ammunition links, or transferable rounds.
        Assert.IsFalse(weapons.Any(row => row.Identity.WeaponId == weaponId || row.Identity.AmmoGearId == gearId), reason);
        Assert.IsFalse(custody?.Weapons.Any(row => row.WeaponId == weaponId
            || row.LoadedGearId == gearId || row.CompatibleGearIds.Contains(gearId)) == true, reason);
        Assert.IsFalse(custody?.Inventory.Any(row => row.GearId == gearId && row.AvailableRounds > 0) == true, reason);
        Assert.AreEqual(before, root.ToString(SaveOptions.DisableFormatting));
    }
}
