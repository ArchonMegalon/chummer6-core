using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void QualityAnatomy_wounded_runner_keeps_saved_source_and_projects_damage_once(bool equipped)
    {
        using var fixture = new QualityArmsFixture4777();
        if (equipped) AddQualityLoad4798(fixture, true);
        fixture.Character.SetElementValue("physicalcmfilled", 3);
        fixture.Character.SetElementValue("stuncmfilled", 2);
        var original = fixture.Xml;
        string originalSource = File.ReadAllText(fixture.QualityPath);
        var saved = new WorkspaceStoredDocument(new CharacterWorkspaceId("quality-condition"),
            new WorkspaceDocument(original, "sr5"), 1, 1, DateTimeOffset.UnixEpoch);
        var resolver = QualityLoadResolver4798(fixture);
        var neutral = CharacterSheetDerivedQuery.ParseUninjured3659(saved, resolver);
        Assert.IsNull(neutral.UnavailableReason, neutral.UnavailableReason);
        Assert.IsNotNull(neutral.Condition);
        Assert.AreEqual(0, neutral.Condition.WoundModifier);
        var actual = fixture.Read();
        Assert.IsNull(actual.UnavailableReason, actual.UnavailableReason);
        Assert.AreEqual(neutral.Condition.WithDamage(3, 2), actual.Condition);
        var monitor = CharacterCurrentConditionMonitorQuery.Project(saved, resolver);
        Assert.IsTrue(monitor.SourceDerivedEditAvailable);
        Assert.AreEqual(3, monitor.PhysicalFilled);
        Assert.AreEqual(2, monitor.StunFilled);
        Assert.AreEqual(neutral.Condition.PhysicalMaximum, monitor.PhysicalTrack);
        Assert.AreEqual(neutral.Condition.StunMaximum, monitor.StunTrack);
        Assert.AreEqual(original, fixture.Xml);
        Assert.AreEqual(original, saved.Document.Content);
        Assert.AreEqual(originalSource, File.ReadAllText(fixture.QualityPath));

        fixture.SetLimit("{arm} + 1");
        Assert.ThrowsExactly<InvalidDataException>(() =>
            CharacterCurrentConditionMonitorQuery.Project(saved, QualityLoadResolver4798(fixture)));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void QualityAnatomy_only_compiled_equipment_accepts_equivalent_native_effect_rows(bool equipped)
    {
        using var fixture = new QualityArmsFixture4777();
        if (equipped) AddQualityLoad4798(fixture, loaded: false);
        var original = fixture.Read();
        Assert.IsNull(original.UnavailableReason, original.UnavailableReason);
        ReserializeQualityAnatomyEffects(fixture);
        if (!equipped)
        {
            AssertUnavailableQualityArms4777(fixture);
            return;
        }
        string before = fixture.Xml;
        string sourceBefore = File.ReadAllText(fixture.QualityPath);

        var actual = fixture.Read();

        Assert.IsNull(actual.UnavailableReason, actual.UnavailableReason);
        Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(actual.AuthorityDigest));
        CollectionAssert.AreEqual(original.Attributes.ToArray(), actual.Attributes.ToArray());
        Assert.AreEqual(actual.AuthorityDigest, fixture.Read().AuthorityDigest);
        Assert.AreEqual(before, fixture.Xml);
        Assert.AreEqual(sourceBefore, File.ReadAllText(fixture.QualityPath));
    }

    [TestMethod]
    [DataRow("effect-value")]
    [DataRow("effect-owner")]
    [DataRow("duplicate-field")]
    [DataRow("container-attribute")]
    [DataRow("container-text")]
    [DataRow("row-text")]
    [DataRow("row-attribute")]
    [DataRow("copy-limit")]
    [DataRow("source-limit")]
    [DataRow("inventory")]
    [DataRow("inventory-shape")]
    public void QualityAnatomy_native_serialization_does_not_authorize_unproved_graphs(string mutation)
    {
        using var fixture = new QualityArmsFixture4777();
        AddQualityLoad4798(fixture, loaded: false);
        ReserializeQualityAnatomyEffects(fixture);
        Assert.IsNull(fixture.Read().UnavailableReason);
        var effect = fixture.Character.Element("improvements")!.Elements().Single();
        switch (mutation)
        {
            case "effect-value": effect.SetElementValue("val", 1); break;
            case "effect-owner": effect.SetElementValue("sourcename", Guid.NewGuid().ToString("D")); break;
            case "duplicate-field": effect.Add(new XElement("enabled", "1")); break;
            case "container-attribute": effect.Parent!.SetAttributeValue("unproved", true); break;
            case "container-text": effect.Parent!.Add("unproved"); break;
            case "row-text": effect.Add("unproved"); break;
            case "row-attribute": effect.SetAttributeValue("unproved", true); break;
            case "copy-limit": fixture.SetCopies(2); ReserializeQualityAnatomyEffects(fixture); break;
            case "source-limit": fixture.SetLimit("{arm} + 1"); break;
            case "inventory": fixture.Character.Add(new XElement("cyberwares", new XElement("cyberware"))); break;
            case "inventory-shape": fixture.Character.Add(new XElement("gears", new XAttribute("unproved", true))); break;
        }
        AssertUnavailableQualityArms4777(fixture);
    }

    private static void ReserializeQualityAnatomyEffects(QualityArmsFixture4777 fixture)
    {
        foreach (var effect in fixture.Character.Element("improvements")!.Elements())
        {
            // These are native-equivalent values already consumed by the sheet's
            // complete source/owner reconciliation, not new effects or authority.
            effect.SetElementValue("enabled", "True");
            effect.SetElementValue("custom", "0");
            effect.SetElementValue("unique", string.Empty);
            effect.ReplaceNodes(effect.Elements().Reverse().Select(node => new XElement(node)).ToArray());
        }
    }
}
