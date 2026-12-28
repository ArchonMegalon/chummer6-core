using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    private static readonly Guid QualityGridSourceId = Guid.Parse("adaf6b3d-874a-42e5-b08b-37adf1222f23");

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void QualityGrid_stock_ambidextrous_accepts_the_native_generated_public_grid(bool equipped, bool loaded)
    {
        using var fixture = new QualityArmsFixture4777();
        if (equipped) AddQualityLoad4798(fixture, loaded);
        var lifestyle = AddQualityGridLifestyle(fixture);
        var grid = lifestyle.Element("lifestylequalities")!.Elements().Single();
        Assert.AreEqual("Street", lifestyle.Element("baselifestyle")!.Value);
        Assert.AreEqual(QualityGridSourceId.ToString("D"), grid.Element("sourceid")!.Value);
        Assert.AreEqual("Grid Subscription", grid.Element("name")!.Value);
        Assert.AreEqual("Public Grid", grid.Element("extra")!.Value);
        Assert.AreEqual("BuiltIn", grid.Element("lifestylequalitysource")!.Value);
        Assert.IsTrue(bool.Parse(grid.Element("isfreegrid")!.Value));

        fixture.SetCopies(0);
        var ordinary = fixture.Read();
        Assert.IsNull(ordinary.UnavailableReason, ordinary.UnavailableReason);
        fixture.SetCopies(1);
        Assert.AreEqual("{arm} - 1", XElement.Parse(fixture.SourceXml).Element("limit")!.Value);
        Assert.HasCount(1, fixture.Character.Element("improvements")!.Elements().ToArray());
        string before = fixture.Xml;
        string[] paths = [fixture.QualityPath, QualityGridDataPath(fixture)];
        var sourcesBefore = paths.Select(File.ReadAllText).ToArray();

        var actual = fixture.Read();

        Assert.IsNull(actual.UnavailableReason, actual.UnavailableReason);
        Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(actual.AuthorityDigest));
        CollectionAssert.AreEqual(ordinary.Attributes.ToArray(), actual.Attributes.ToArray());
        CollectionAssert.AreEqual(ordinary.Skills.Select(skill => (skill.Guid, skill.EffectiveRating, skill.DicePool, skill.UnavailableReason)).ToArray(),
            actual.Skills.Select(skill => (skill.Guid, skill.EffectiveRating, skill.DicePool, skill.UnavailableReason)).ToArray());
        Assert.AreEqual(actual.AuthorityDigest, fixture.Read().AuthorityDigest);
        if (equipped) AssertAuthenticatedQualityLoadCustody4798(fixture, loaded);
        Assert.AreEqual(before, fixture.Xml);
        CollectionAssert.AreEqual(sourcesBefore, paths.Select(File.ReadAllText).ToArray());
    }

    [TestMethod]
    public void QualityGrid_generated_child_identity_is_bound_to_its_own_current_parent()
    {
        using var fixture = new QualityArmsFixture4777();
        var first = AddQualityGridLifestyle(fixture);
        var second = AddQualityGridLifestyle(fixture, Guid.Parse("8e5b3b34-f3d2-4734-9a5c-1d0f9f982032"));
        var firstGrid = first.Element("lifestylequalities")!.Elements().Single();
        var secondGrid = second.Element("lifestylequalities")!.Elements().Single();
        Assert.AreNotEqual(firstGrid.Element("guid")!.Value, secondGrid.Element("guid")!.Value);
        string before = fixture.Xml;
        var accepted = fixture.Read();
        Assert.IsNull(accepted.UnavailableReason, accepted.UnavailableReason);
        Assert.AreEqual(accepted.AuthorityDigest, fixture.Read().AuthorityDigest);
        Assert.AreEqual(before, fixture.Xml);

        var copy = new XElement(firstGrid);
        firstGrid.ReplaceWith(new XElement(secondGrid));
        secondGrid.ReplaceWith(copy);
        AssertUnavailableQualityArms4777(fixture);
    }

    [TestMethod]
    public void QualityGrid_even_a_reconciled_selected_subscription_is_outside_the_anatomy_extension()
    {
        using var fixture = new QualityArmsFixture4777();
        fixture.SetCopies(0);
        var lifestyle = AddQualityGridLifestyle(fixture);
        var context = QualityLoadResolver4798(fixture).TryCreateContext(fixture.Xml);
        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveCreationLifestylesAuthority(out var authority));
        Assert.IsTrue(CharacterCreationLifestylesService.TryReadConfiguration(lifestyle,
            Guid.Parse(lifestyle.Element("guid")!.Value), authority, out var configuration, out var readBlockers),
            string.Join(",", readBlockers));
        var option = authority.QualityOptions.Single(item => item.SourceId == QualityGridSourceId);
        var selected = new CharacterCreationLifestyleQualitySelection(
            Guid.Parse("aa38ec30-0530-4dca-8527-26948c119732"), option.OptionId, "Private Grid",
            UseLifestylePoints: false, IsFree: false, IsBuiltIn: false)
        {
            TextSelection = authority.Mechanics is null ? null : new("custom", null)
        };
        Assert.IsTrue(CharacterCreationLifestylesRules.TryProject(
            configuration with { Qualities = [.. configuration.Qualities, selected] }, authority,
            out var projection, out var blockers), string.Join(",", blockers));
        Assert.HasCount(2, projection.Configuration.Qualities);
        lifestyle.ReplaceWith(CharacterCreationLifestylesService.BuildLifestyleElement(projection, null, authority));
        var ordinary = fixture.Read();
        Assert.IsNull(ordinary.UnavailableReason, ordinary.UnavailableReason);

        // The extra selection is a valid native owner, but is not a generated
        // child. Its successful ordinary read must not expand the anatomy gate.
        fixture.SetCopies(1);
        AssertUnavailableQualityArms4777(fixture);
    }

    [TestMethod]
    [DataRow("child-id")]
    [DataRow("parent-id")]
    [DataRow("source-id")]
    [DataRow("selection")]
    [DataRow("selected-flags")]
    [DataRow("paid-grid")]
    [DataRow("extra-child")]
    [DataRow("child-attribute")]
    [DataRow("child-bonus")]
    [DataRow("unknown-xml")]
    [DataRow("dropped-child")]
    [DataRow("dropped-container")]
    [DataRow("legacy-freegrids")]
    [DataRow("effect-owner")]
    [DataRow("extra-effect")]
    [DataRow("limb-effect")]
    [DataRow("copy-limit")]
    public void QualityGrid_generated_subscription_does_not_authorize_mutated_owners_or_effects(string fault)
    {
        using var fixture = new QualityArmsFixture4777();
        AddQualityLoad4798(fixture, loaded: true);
        var lifestyle = AddQualityGridLifestyle(fixture);
        var container = lifestyle.Element("lifestylequalities")!;
        var grid = container.Elements().Single();
        var baseline = fixture.Read();
        Assert.IsNull(baseline.UnavailableReason, baseline.UnavailableReason);
        AssertAuthenticatedQualityLoadCustody4798(fixture, loaded: true);
        var effect = fixture.Character.Element("improvements")!.Elements().Single();
        switch (fault)
        {
            case "child-id":
                grid.SetElementValue("guid", "1aa89c73-ed5c-4846-93d6-7dc5c9436701");
                break;
            case "parent-id":
                lifestyle.SetElementValue("guid", "1aa89c73-ed5c-4846-93d6-7dc5c9436701");
                break;
            case "source-id":
                grid.SetElementValue("sourceid", lifestyle.Element("sourceid")!.Value);
                break;
            case "selection":
                grid.SetElementValue("extra", "Local Grid");
                break;
            case "selected-flags":
                grid.SetElementValue("lifestylequalitysource", "Selected");
                grid.SetElementValue("isfreegrid", false);
                break;
            case "paid-grid":
                grid.SetElementValue("free", false);
                break;
            case "extra-child":
                var extra = new XElement(grid);
                extra.SetElementValue("guid", "1aa89c73-ed5c-4846-93d6-7dc5c9436701");
                container.Add(extra);
                break;
            case "child-attribute":
                grid.SetAttributeValue("unproved", true);
                break;
            case "child-bonus":
                grid.Add(new XElement("bonus", new XElement("addlimb", new XAttribute("limbtype", "arm"), 2)));
                break;
            case "unknown-xml":
                container.Add(new XElement("unproved", "retained"));
                break;
            case "dropped-child":
                grid.Remove();
                break;
            case "dropped-container":
                container.Remove();
                break;
            case "legacy-freegrids":
                container.Name = "freegrids";
                break;
            case "effect-owner":
                effect.SetElementValue("sourcename", grid.Element("guid")!.Value);
                break;
            case "extra-effect":
            case "limb-effect":
                var forged = new XElement(effect);
                forged.SetElementValue("sourcename", grid.Element("guid")!.Value);
                if (fault == "limb-effect")
                {
                    forged.SetElementValue("improvementttype", "AddLimb");
                    forged.SetElementValue("improvedname", "arm");
                    forged.SetElementValue("val", 2);
                }
                fixture.Character.Element("improvements")!.Add(forged);
                break;
            case "copy-limit":
                fixture.SetCopies(2);
                break;
            default:
                Assert.Fail($"Unknown grid fault: {fault}");
                break;
        }
        AssertUnavailableQualityArms4777(fixture);
        AssertNoAffectedQualityLoadCustody4798(fixture);
    }

    [TestMethod]
    [DataRow("selection")]
    [DataRow("grid-bonus")]
    [DataRow("grid-limb")]
    [DataRow("grid-wireless")]
    [DataRow("lifestyle-limb")]
    public void QualityGrid_generated_child_requires_current_sources_without_unconsumed_effects(string fault)
    {
        using var fixture = new QualityArmsFixture4777();
        AddQualityGridLifestyle(fixture);
        var baseline = fixture.Read();
        Assert.IsNull(baseline.UnavailableReason, baseline.UnavailableReason);
        string path = QualityGridDataPath(fixture);
        var document = XDocument.Load(path);
        var street = document.Root!.Element("lifestyles")!.Elements("lifestyle")
            .Single(row => row.Element("name")?.Value == "Street");
        var grid = document.Root!.Element("qualities")!.Elements("quality")
            .Single(row => row.Element("id")?.Value == QualityGridSourceId.ToString("D"));
        switch (fault)
        {
            case "selection":
                street.Element("freegrids")!.Element("freegrid")!.SetAttributeValue("select", "Local Grid");
                break;
            case "grid-bonus":
                grid.Element("bonus")!.Add(new XElement("armor", 1));
                break;
            case "grid-limb":
                grid.Element("bonus")!.Add(new XElement("addlimb", new XAttribute("limbtype", "arm"), 2));
                break;
            case "grid-wireless":
                grid.Add(new XElement("wirelessbonus", new XElement("armor", 1)));
                break;
            case "lifestyle-limb":
                street.Add(new XElement("bonus", new XElement("addlimb", new XAttribute("limbtype", "arm"), 2)));
                break;
            default:
                Assert.Fail($"Unknown grid source fault: {fault}");
                break;
        }
        document.Save(path);
        string sourceBefore = File.ReadAllText(path);
        // Read creates a fresh resolver after changing these fixture source bytes.
        AssertUnavailableQualityArms4777(fixture);
        Assert.AreEqual(sourceBefore, File.ReadAllText(path));
    }

    private static XElement AddQualityGridLifestyle(QualityArmsFixture4777 fixture, Guid? lifestyleId = null)
    {
        // Use the unchanged shipped sources and the production native writer.
        // Like QualityArms4777, this exercises sheet proof, not completion authority.
        var context = QualityLoadResolver4798(fixture).TryCreateContext(fixture.Xml);
        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveCreationLifestylesAuthority(out var authority));
        Assert.IsTrue(authority.FreeGridsEnabled);
        var street = authority.LifestyleOptions.Single(option => option.Name == "Street" && option.IsSelectable);
        var configuration = new CharacterCreationLifestyleConfiguration(
            lifestyleId ?? Guid.Parse("e4e6d9cd-137c-4c3a-a751-e02a198fa521"), street.OptionId, "Street",
            CharacterCreationLifestyleStyleIds.Standard, street.DefaultIncrementId, 1, 100m, 0,
            false, false, 0, 0, 0, 0, "", "", "", []);
        Assert.IsTrue(CharacterCreationLifestylesRules.TryProject(configuration, authority, out var projection, out var blockers),
            string.Join(",", blockers));
        var selection = projection.Configuration.Qualities.Single();
        Assert.IsTrue(selection.IsBuiltIn);
        Assert.AreEqual("Public Grid", selection.Extra);
        Assert.AreEqual(QualityGridSourceId,
            authority.QualityOptions.Single(option => option.OptionId == selection.OptionId).SourceId);
        var lifestyle = CharacterCreationLifestylesService.BuildLifestyleElement(projection, null, authority);
        Assert.AreEqual(selection.InstanceId.ToString("D"),
            lifestyle.Element("lifestylequalities")!.Elements().Single().Element("guid")!.Value);
        if (fixture.Character.Element("lifestyles") is not { } container)
        {
            container = new XElement("lifestyles");
            fixture.Character.Add(container);
        }
        container.Add(lifestyle);
        return lifestyle;
    }

    private static string QualityGridDataPath(QualityArmsFixture4777 fixture)
        => Path.Combine(Path.GetDirectoryName(fixture.QualityPath)!, "lifestyles.xml");
}
