using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void QualityLoad4798_stock_ambidextrous_accepts_authenticated_equipment_and_round_custody(bool loaded)
    {
        using var fixture = new QualityArmsFixture4777();
        AddQualityLoad4798(fixture, loaded);
        fixture.SetCopies(0);
        var ordinary = fixture.Read();
        Assert.IsNull(ordinary.UnavailableReason, ordinary.UnavailableReason);
        fixture.SetCopies(1);
        string before = fixture.Xml;
        string data = Path.GetDirectoryName(fixture.QualityPath)!;
        string[] paths = [fixture.QualityPath, Path.Combine(data, "weapons.xml"),
            Path.Combine(data, "gear.xml"), Path.Combine(data, "armor.xml")];
        var sourcesBefore = paths.Select(File.ReadAllText).ToArray();

        var actual = fixture.Read();

        Assert.IsNull(actual.UnavailableReason, actual.UnavailableReason);
        Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(actual.AuthorityDigest));
        CollectionAssert.AreEqual(ordinary.Attributes.ToArray(), actual.Attributes.ToArray());
        Assert.AreEqual(actual.AuthorityDigest, fixture.Read().AuthorityDigest,
            "A fresh resolver must reproduce the equipped anatomy proof.");
        var diagnostics = new List<SessionPlayDiagnostic>();
        var physical = CharacterSheetDerivedQuery.ParsePhysicalAmmunition5701(fixture.Xml,
            QualityLoadResolver4798(fixture), diagnostics, out _, out var weapons, out var ammunition);
        Assert.IsNull(physical.UnavailableReason, physical.UnavailableReason);
        Assert.HasCount(1, weapons);
        Assert.IsNotNull(ammunition, string.Join("; ", diagnostics));
        // A successful custody projection always carries the After Run settlement notice.
        Assert.HasCount(1, diagnostics);
        Assert.AreEqual("ammunition-local-custody", diagnostics[0].Code);
        Assert.AreEqual("ammo-reload", diagnostics[0].Capability);
        Assert.IsFalse(diagnostics[0].AuthorizesMutation);
        var weapon = fixture.Character.Element("weapons")!.Element("weapon")!;
        var ammo = fixture.Character.Element("gears")!.Element("gear")!;
        var rounds = ammunition.Inventory.Single();
        var custody = ammunition.Weapons.Single();
        Assert.AreEqual(Guid.Parse(ammo.Element("guid")!.Value), rounds.GearId);
        Assert.AreEqual(Guid.Parse(ammo.Element("sourceid")!.Value), rounds.SourceId);
        Assert.AreEqual(7, rounds.TotalRounds);
        Assert.AreEqual(loaded ? 3 : 7, rounds.AvailableRounds);
        Assert.AreEqual(Guid.Parse(weapon.Element("guid")!.Value), custody.WeaponId);
        Assert.AreEqual(loaded ? rounds.GearId : Guid.Empty, custody.LoadedGearId);
        Assert.AreEqual(loaded ? 4 : 0, custody.LoadedRounds);
        Assert.AreEqual(custody.LoadedRounds, weapons.Single().AmmoRemaining);
        Assert.AreEqual("7", ammo.Element("qty")!.Value,
            "Loaded cartridges remain part of the total owned ammunition.");
        if (loaded)
        {
            var clip = weapon.Element("clips")!.Elements("clip").Single();
            Assert.AreEqual(ammo.Element("guid")!.Value, clip.Element("id")!.Value);
            Assert.AreEqual("4", clip.Element("count")!.Value);
        }
        else Assert.IsNull(weapon.Element("clips"));
        Assert.AreEqual(before, fixture.Xml);
        CollectionAssert.AreEqual(sourcesBefore, paths.Select(File.ReadAllText).ToArray());
    }

    [TestMethod]
    public void QualityLoad4798_mounted_round_custody_is_not_drone_attack_authorization()
    {
        using var fixture = new QualityArmsFixture4777();
        var root = XElement.Load(Path.Combine(CharacterCreationFinalizationServiceTests.ReadyContext.FindCoreRoot(),
            "Chummer.Tests", "TestData", "DroneAttack", "StockLoaded.chum5"));
        Guid weaponId = Guid.Parse(root.Descendants("weapon").Single().Element("guid")!.Value);

        bool CanAttack(out string blocker)
        {
            string xml = root.ToString(SaveOptions.DisableFormatting);
            var context = QualityLoadResolver4798(fixture).TryCreateContext(xml);
            Assert.IsNotNull(context);
            return SessionPlayWeaponAuthority.TryReadLoadedDroneAttack(root, xml, context, weaponId, out blocker);
        }

        Assert.IsTrue(CanAttack(out _), "The unmodified mounted weapon must be eligible.");
        foreach (var section in new[] { "qualities", "improvements" })
        {
            Assert.IsFalse(root.Element(section)!.HasElements);
            root.Element(section)!.Add(new XElement(fixture.Character.Element(section)!.Elements().Single()));
        }
        var diagnostics = new List<SessionPlayDiagnostic>();
        var physical = CharacterSheetDerivedQuery.ParsePhysicalAmmunition5701(
            root.ToString(SaveOptions.DisableFormatting), QualityLoadResolver4798(fixture),
            diagnostics, out _, out _, out var custody);
        Assert.IsNull(physical.UnavailableReason, physical.UnavailableReason);
        Assert.IsNotNull(custody, string.Join("; ", diagnostics));
        Assert.IsTrue(custody.Weapons.Any(w => w.WeaponId == weaponId && w.LoadedRounds > 0));
        Assert.IsFalse(CanAttack(out var blocker), "Authenticated rounds do not authorize an unsupported character effect.");
        Assert.AreEqual("This drone attack cannot account for one or more character effects.", blocker);
    }

    [TestMethod]
    [DataRow(0, false)]
    [DataRow(0, true)]
    [DataRow(1, false)]
    [DataRow(1, true)]
    public void QualityLoad4798_physical_custody_authenticates_rounds_independently_of_the_regular_sheet(
        int copies, bool loaded)
    {
        using var fixture = new QualityArmsFixture4777();
        AddQualityLoad4798(fixture, loaded);
        fixture.SetCopies(copies);

        AssertAuthenticatedQualityLoadCustody4798(fixture, loaded);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void QualityLoad4798_authenticated_inventory_does_not_open_the_trained_attack_effect_gate(bool loaded)
    {
        using var fixture = new QualityArmsFixture4777();
        AddQualityLoad4798(fixture, loaded);
        fixture.SetCopies(0);
        string skillsPath = Path.Combine(Path.GetDirectoryName(fixture.QualityPath)!, "skills.xml");
        var source = XDocument.Load(skillsPath).Root!.Element("skills")!.Elements("skill")
            .Single(row => row.Element("name")?.Value == "Pistols");
        fixture.Character.Element("newskills")!.Element("skills")!.Add(new XElement("skill",
            new XElement("guid", "8e183f7f-c974-4382-ae10-932150f04798"),
            new XElement("suid", source.Element("id")!.Value), new XElement("name", "Pistols"),
            new XElement("isknowledge", false), new XElement("base", 4), new XElement("karma", 0)));
        var weaponId = Guid.Parse(fixture.Character.Element("weapons")!.Element("weapon")!.Element("guid")!.Value);
        var choice = new CharacterSr5RangedAttackChoice("SA", "short", "", true, true, true);
        var ordinary = fixture.Read();
        Assert.IsNull(ordinary.UnavailableReason, ordinary.UnavailableReason);
        var ordinaryAttack = CharacterSr5TableDiceProjection.Project("sr5", ordinary, weaponId, choice).WeaponAttack;
        Assert.IsTrue(ordinaryAttack.CanRoll, ordinaryAttack.UnavailableReason);

        fixture.SetCopies(1);
        string before = fixture.Xml;
        var actual = fixture.Read();
        Assert.IsNull(actual.UnavailableReason, actual.UnavailableReason);
        var trained = actual.Skills.Single(skill => skill.Name == "Pistols");
        Assert.AreEqual(4, trained.EffectiveRating);
        Assert.IsNull(trained.UnavailableReason, trained.UnavailableReason);
        Assert.AreEqual(ordinary.Skills.Single(skill => skill.Name == "Pistols").DicePool, trained.DicePool);
        var attack = CharacterSr5TableDiceProjection.Project("sr5", actual, weaponId, choice).WeaponAttack;
        Assert.IsFalse(attack.CanRoll);
        Assert.IsFalse(string.IsNullOrWhiteSpace(attack.UnavailableReason));
        Assert.AreEqual(before, fixture.Xml);
    }

    [TestMethod]
    public void QualityLoad4798_equipment_does_not_authorize_an_extra_ambidextrous_copy()
    {
        using var fixture = new QualityArmsFixture4777();
        AddQualityLoad4798(fixture, loaded: true);
        Assert.IsNull(fixture.Read().UnavailableReason);

        fixture.SetCopies(2);

        AssertUnavailableQualityArms4777(fixture);
        AssertNoAffectedQualityLoadCustody4798(fixture);
    }

    [TestMethod]
    public void QualityLoad4798_an_authenticated_weapon_cannot_own_the_quality_effect()
    {
        using var fixture = new QualityArmsFixture4777();
        AddQualityLoad4798(fixture, loaded: true);
        Assert.IsNull(fixture.Read().UnavailableReason);
        var improvement = fixture.Character.Element("improvements")!.Elements().Single();
        Assert.AreEqual("Ambidextrous", improvement.Element("improvementttype")!.Value);
        improvement.SetElementValue("sourcename",
            fixture.Character.Element("weapons")!.Element("weapon")!.Element("guid")!.Value);

        AssertUnavailableQualityArms4777(fixture);
        AssertNoAffectedQualityLoadCustody4798(fixture);
    }

    [TestMethod]
    [DataRow("ammunition-source")]
    [DataRow("armor-parent")]
    public void QualityLoad4798_inventory_provenance_cannot_be_ignored_by_the_anatomy_proof(string fault)
    {
        using var fixture = new QualityArmsFixture4777();
        AddQualityLoad4798(fixture, loaded: true);
        Assert.IsNull(fixture.Read().UnavailableReason);
        var weapon = fixture.Character.Element("weapons")!.Element("weapon")!;
        var armor = fixture.Character.Element("armors")!.Element("armor")!;
        if (fault == "ammunition-source")
        {
            // A genuine armor source is not an ammunition source, even though
            // the loaded clip still points to a real saved gear instance.
            fixture.Character.Element("gears")!.Element("gear")!.SetElementValue("sourceid",
                armor.Element("sourceid")!.Value);
        }
        else
        {
            // The equipped extension admits independent, flat purchases only.
            armor.SetElementValue("parentid", weapon.Element("guid")!.Value);
        }

        AssertUnavailableQualityArms4777(fixture);
        AssertNoAffectedQualityLoadCustody4798(fixture);
    }

    [TestMethod]
    [DataRow("duplicate-ammunition-owner")]
    [DataRow("ammunition-parent")]
    [DataRow("unowned-effect")]
    public void QualityLoad4798_physical_custody_requires_authentic_owners_and_effects(string fault)
    {
        using var fixture = new QualityArmsFixture4777();
        AddQualityLoad4798(fixture, loaded: true);
        var effect = new XElement(fixture.Character.Element("improvements")!.Elements().Single());
        fixture.SetCopies(0);
        AssertAuthenticatedQualityLoadCustody4798(fixture, loaded: true);
        var ammo = fixture.Character.Element("gears")!.Element("gear")!;
        switch (fault)
        {
            case "duplicate-ammunition-owner":
                ammo.Parent!.Add(new XElement(ammo));
                break;
            case "ammunition-parent":
                ammo.SetElementValue("parentid", fixture.Character.Element("weapons")!.Element("weapon")!.Element("guid")!.Value);
                break;
            case "unowned-effect":
                effect.SetElementValue("sourcename", "c86e333c-620f-48fa-b629-4d564c644798");
                fixture.Character.Element("improvements")!.Add(effect);
                break;
            default:
                Assert.Fail($"Unknown custody fault: {fault}");
                break;
        }

        AssertNoAffectedQualityLoadCustody4798(fixture);
    }

    [TestMethod]
    [DataRow("duplicate-clip")]
    [DataRow("negative-count")]
    [DataRow("overallocated")]
    public void QualityLoad4798_malformed_clips_cannot_expose_the_affected_weapon_or_rounds(string fault)
    {
        using var fixture = new QualityArmsFixture4777();
        AddQualityLoad4798(fixture, loaded: true);
        fixture.SetCopies(0);
        AssertAuthenticatedQualityLoadCustody4798(fixture, loaded: true);
        var clip = fixture.Character.Element("weapons")!.Element("weapon")!.Element("clips")!.Element("clip")!;
        switch (fault)
        {
            case "duplicate-clip":
                clip.Parent!.Add(new XElement(clip));
                break;
            case "negative-count":
                clip.SetElementValue("count", -1);
                break;
            case "overallocated":
                clip.SetElementValue("count", 8);
                break;
            default:
                Assert.Fail($"Unknown clip fault: {fault}");
                break;
        }

        AssertNoAffectedQualityLoadCustody4798(fixture);
    }

    private static void AssertAuthenticatedQualityLoadCustody4798(QualityArmsFixture4777 fixture, bool loaded)
    {
        string before = fixture.Xml;
        var diagnostics = new List<SessionPlayDiagnostic>();
        var physical = CharacterSheetDerivedQuery.ParsePhysicalAmmunition5701(fixture.Xml,
            QualityLoadResolver4798(fixture), diagnostics, out _, out var weapons, out var ammunition);
        Assert.IsNull(physical.UnavailableReason, physical.UnavailableReason);
        Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(physical.AuthorityDigest));
        Assert.IsNotNull(ammunition, string.Join("; ", diagnostics));
        Assert.HasCount(1, ammunition.Inventory);
        Assert.HasCount(1, ammunition.Weapons);
        Assert.HasCount(1, weapons);
        var weapon = fixture.Character.Element("weapons")!.Element("weapon")!;
        var ammo = fixture.Character.Element("gears")!.Element("gear")!;
        var weaponId = Guid.Parse(weapon.Element("guid")!.Value);
        var gearId = Guid.Parse(ammo.Element("guid")!.Value);
        var rounds = ammunition.Inventory.Single();
        var custody = ammunition.Weapons.Single();
        Assert.AreNotEqual(Guid.Empty, weaponId);
        Assert.AreNotEqual(Guid.Empty, gearId);
        Assert.AreEqual(Guid.Parse("676660a2-3320-4b4a-acaf-f645f2ba6cd7"), Guid.Parse(weapon.Element("sourceid")!.Value));
        Assert.AreEqual(gearId, rounds.GearId);
        Assert.AreEqual(Guid.Parse(ammo.Element("sourceid")!.Value), rounds.SourceId);
        Assert.AreEqual(Guid.Parse("b2a0b340-c793-4322-8422-8b03d18a6fae"), rounds.SourceId);
        Assert.AreEqual(7, rounds.TotalRounds);
        Assert.AreEqual(loaded ? 3 : 7, rounds.AvailableRounds);
        Assert.AreEqual(weaponId, custody.WeaponId);
        CollectionAssert.AreEqual(new[] { gearId }, custody.CompatibleGearIds.ToArray());
        Assert.AreEqual(loaded ? gearId : Guid.Empty, custody.LoadedGearId);
        Assert.AreEqual(loaded ? 4 : 0, custody.LoadedRounds);
        Assert.AreEqual(weaponId, weapons.Single().Identity.WeaponId);
        Assert.AreEqual(custody.LoadedGearId, weapons.Single().Identity.AmmoGearId);
        Assert.AreEqual(custody.LoadedRounds, weapons.Single().AmmoRemaining);
        Assert.AreEqual(before, fixture.Xml);
    }

    private static void AssertNoAffectedQualityLoadCustody4798(QualityArmsFixture4777 fixture)
    {
        string before = fixture.Xml;
        var weaponId = Guid.Parse(fixture.Character.Element("weapons")!.Element("weapon")!.Element("guid")!.Value);
        var gearId = Guid.Parse(fixture.Character.Element("gears")!.Element("gear")!.Element("guid")!.Value);
        var diagnostics = new List<SessionPlayDiagnostic>();
        CharacterSheetDerivedQuery.ParsePhysicalAmmunition5701(fixture.Xml,
            QualityLoadResolver4798(fixture), diagnostics, out _, out var weapons, out var ammunition);
        string reason = string.Join("; ", diagnostics);
        // A whole-ledger refusal or local withholding is valid. Neither may
        // expose the affected weapon, ammunition links or transferable rounds.
        Assert.IsFalse(weapons.Any(value => value.Identity.WeaponId == weaponId || value.Identity.AmmoGearId == gearId), reason);
        Assert.IsFalse(ammunition?.Weapons.Any(value => value.WeaponId == weaponId
            || value.LoadedGearId == gearId || value.CompatibleGearIds.Contains(gearId)) == true, reason);
        Assert.IsFalse(ammunition?.Inventory.Any(value => value.GearId == gearId && value.AvailableRounds > 0) == true, reason);
        Assert.AreEqual(before, fixture.Xml);
    }

    private static ICharacterSourceDataResolver QualityLoadResolver4798(QualityArmsFixture4777 fixture)
    {
        string root = Directory.GetParent(Path.GetDirectoryName(fixture.QualityPath)!)!.FullName;
        return new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
    }

    private static void AddQualityLoad4798(QualityArmsFixture4777 fixture, bool loaded)
    {
        // Reuse QualityArms4777's shipped-source Human/Karma sheet and its
        // source resolver. Build native equipment with the source projectors,
        // as in CharacterSr5RangedTableTests.UseCanonicalLoadout.
        var context = QualityLoadResolver4798(fixture).TryCreateContext(fixture.Xml)!;
        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveCreationLoadoutAuthority(out var loadout));
        var gun = loadout.Options.Single(option => option.IsSelectable
            && option.Kind == CharacterCreationLoadoutKinds.Weapon
            && option.SourceId == Guid.Parse("676660a2-3320-4b4a-acaf-f645f2ba6cd7"));
        var jacket = loadout.Options.Single(option => option.IsSelectable
            && option.Kind == CharacterCreationLoadoutKinds.Armor
            && option.SourceId == Guid.Parse("36a4cd30-c32c-44d0-847a-0c15fb51072a"));
        Assert.IsTrue(CharacterCreationLoadoutRules.TryProjectBasket(
            new([new(gun.OptionId)], [new(jacket.OptionId)]), loadout, out var lines, out _, out var blockers),
            string.Join(",", blockers));
        string seed = CharacterCreationFinalizationDigest.ComputeUtf8("quality-load4798-stock-inventory");
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryBuildGraph(lines, seed, out var weapons, out var armor));
        Assert.HasCount(1, weapons);
        Assert.HasCount(1, armor);

        Assert.IsTrue(context.TryResolveCreationGearAuthority(out var gearAuthority));
        var regular = gearAuthority.Options.Single(option => option.IsSelectable
            && option.SourceId == Guid.Parse("b2a0b340-c793-4322-8422-8b03d18a6fae"));
        Assert.IsTrue(CharacterCreationGearRules.TryProjectBasket([new(regular.OptionId, 7)], gearAuthority,
            10000m, out var gearLines, out _, out var gearBlockers), string.Join(",", gearBlockers));
        Assert.IsTrue(CharacterCreationLegacySourceProjector.TryBuildGear(gearLines.Single(), seed, out var ammo));
        var gunSource = XElement.Parse(gun.SourceNodeXml);
        ammo.SetElementValue("extra", gunSource.Element("ammocategory")?.Value ?? gunSource.Element("category")!.Value);
        Assert.AreEqual("gun", ammo.Element("ammoforweapontype")!.Value);
        Assert.AreEqual("Ambidextrous", XElement.Parse(fixture.SourceXml).Element("name")!.Value);
        Assert.AreEqual("Colt America L36", weapons[0].Element("name")!.Value);
        Assert.AreEqual("Ammo: Regular Ammo", ammo.Element("name")!.Value);
        Assert.AreEqual("Armor Jacket", armor[0].Element("name")!.Value);
        Assert.IsTrue(bool.Parse(weapons[0].Element("equipped")!.Value));
        Assert.IsTrue(bool.Parse(ammo.Element("equipped")!.Value));
        Assert.IsTrue(bool.Parse(armor[0].Element("equipped")!.Value));

        // Modern native Weapon.Save clips, also asserted by ReviewedAmmo4731.
        fixture.Character.SetElementValue("appversion", "5.222.62");
        if (loaded)
            weapons[0].Add(new XElement("clips", new XElement("clip",
                new XElement("id", ammo.Element("guid")!.Value), new XElement("count", 4))));
        fixture.Character.Add(new XElement("weapons", weapons), new XElement("gears", ammo), new XElement("armors", armor));
    }
}
