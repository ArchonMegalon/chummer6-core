using System.Xml.Linq;
using Chummer.Application.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class WorkspaceDrugDoseCalculationTests
{
    // Arithmetic regression only, not a fabricated lifecycle admission. The
    // FileWorkspaceStore tests separately prove which production state may call it.
    [TestMethod]
    public void DrugDose_augmented_custom_channel_keeps_precedence_partition_and_attribute_cap()
    {
        XElement Row(decimal value, string unique = "", bool custom = false) => new("improvement",
            new XElement("improvementttype", "Attribute"), new XElement("improvedname", "WIL"),
            new XElement("val", value), new XElement("unique", unique), new XElement("custom", custom));
        decimal Select(params XElement[] rows) => CharacterCareerReputationProjector.ResolvePhysicalChannel886(
            new XElement("character", new XElement("improvements", rows)), "Attribute", true);
        // Native custom drug inputs do not become ordinary precedence candidates.
        Assert.AreEqual(5m, Select(Row(2), Row(4, "precedence0"), Row(1, custom: true)));
        var before = CharacterCreationEssenceRules1222.Native(new("WIL", true, 1, 6, 10, 2, 0, false,
            AugmentedModifier: 4));
        var active = CharacterCreationEssenceRules1222.Native(new("WIL", true, 1, 6, 10, 2, 0, false,
            AugmentedModifier: Select(Row(2), Row(4, "precedence0"), Row(1, custom: true))));
        Assert.AreEqual(7, before.Current);
        Assert.AreEqual(7, active.Current, "The active +1 cannot bypass the existing +4 augmented cap.");
        Assert.AreEqual(3, active.Value, "An augmented dose cannot buy a base/advancement point.");
        var charisma = CharacterCreationEssenceRules1222.Native(new("CHA", true, 1, 6, 10, 0, 0, false,
            AugmentedModifier: -2));
        Assert.AreEqual(0, charisma.Current);
        Assert.AreEqual(1, charisma.Value);
    }
}
