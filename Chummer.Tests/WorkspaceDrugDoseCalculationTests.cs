using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class WorkspaceDrugDoseCalculationTests
{
    [TestMethod]
    public void DrugDose_personal_tolerance_serializes_stock_source_without_admitting_expression_variants()
    {
        var catalog = XDocument.Load(Path.Combine(AppliedAmendFixtureData.BaseSourcesRoot, "data", "qualities.xml"));
        var source = catalog.Descendants("quality").Single(q => q.Element("name")?.Value == "High Pain Tolerance");
        string xml = source.ToString(SaveOptions.DisableFormatting);
        var id = Guid.Parse(source.Element("id")!.Value);
        Assert.IsTrue(CharacterCreationLegacySourceProjector.TryBuildCareerQualityInstance(xml, id, Guid.NewGuid(),
            null, true, out var definition, out var saved, out var effects, importedCareerEffects5698: true));
        Assert.AreEqual(3, definition.LevelLimit);
        Assert.AreEqual("CMThresholdOffset", effects.Single().Element("improvementttype")!.Value);
        Assert.AreEqual("1", effects.Single().Element("val")!.Value);
        Assert.IsTrue(XNode.DeepEquals(source.Element("bonus"), saved.Element("bonus")));
        Assert.AreEqual(xml, source.ToString(SaveOptions.DisableFormatting));
        Assert.IsFalse(CharacterCreationLegacySourceProjector.TryBuildCareerQualityInstance(xml, id, Guid.NewGuid(),
            null, true, out _, out _, out _), "Ordinary acquisition cannot inherit retained-read requirement recognition.");
        string digest = new('a', 64);
        var bound = new CharacterCareerQualitySource(id, "High Pain Tolerance", "SR5", xml, digest, digest, digest);
        Assert.IsFalse(CharacterCareerQualityGraph.TryProject(
            "<character><created>True</created><karma>100</karma><qualities/><improvements/></character>",
            bound, new(Guid.NewGuid(), id), CharacterCareerQualityOperation.AcquireLevel, null, out _,
            importedCareerEffects5698: true), "The read extension must not bypass acquisition requirements.");
        var unknownRequirement = new XElement(source);
        unknownRequirement.Element("forbidden")!.Descendants("power").Single().Value = "Other Power";
        Assert.IsFalse(CharacterCreationLegacySourceProjector.TryBuildCareerQualityInstance(
            unknownRequirement.ToString(SaveOptions.DisableFormatting), id, Guid.NewGuid(), null, true,
            out _, out _, out _, importedCareerEffects5698: true));
        foreach (string unsupported in new[] {
            "<thresholdoffset>Rating</thresholdoffset>", "<thresholdoffset>1,2</thresholdoffset>",
            "<thresholdoffset precedence=\"0\">1</thresholdoffset>",
            "<sharedthresholdoffset>1</sharedthresholdoffset>", "<thresholdoffset>1</thresholdoffset><thresholdoffset>1</thresholdoffset>" })
        {
            var variant = new XElement(source);
            variant.Element("bonus")!.ReplaceNodes(XElement.Parse("<conditionmonitor>" + unsupported + "</conditionmonitor>"));
            Assert.IsFalse(CharacterCreationLegacySourceProjector.TryBuildCareerQualityInstance(
                variant.ToString(SaveOptions.DisableFormatting), id, Guid.NewGuid(), null, true,
                out _, out _, out _, importedCareerEffects5698: true));
        }
    }

    [TestMethod]
    public void DrugDose_tolerance_uses_existing_channel_shared_offsets_and_track_rounding()
    {
        XElement Row(int value, string unique = "") => new("improvement",
            new XElement("improvementttype", "CMThresholdOffset"), new XElement("val", value),
            new XElement("unique", unique), new XElement("custom", false));
        // Quality bonuses belong to the normal partition: a precedence source
        // can replace them. They are never custom additive Drug attribute rows.
        decimal offset = CharacterCareerReputationProjector.ResolvePhysicalChannel886(
            new XElement("character", new XElement("improvements", Row(1), Row(3), Row(5, "precedence0"))),
            "CMThresholdOffset", true);
        Assert.AreEqual(5m, offset);
        var condition = new CharacterSheetConditionValues(10, 10, 3, 0, 0, 0, 6, 6, 0)
            { ThresholdOffset = 3, SharedThresholdOffset = 2 };
        Assert.AreEqual(-2, condition.WithDamage(6, 8).WoundModifier);
        Assert.AreEqual(3, condition.WithDamage(6, 8).PhysicalThresholdOffset);
        Assert.AreEqual(5, condition.WithDamage(6, 8).StunThresholdOffset);
        Assert.AreEqual(0, condition.WithDamage(5, 5).WoundModifier);
        Assert.AreEqual(-1, (condition with { IgnoreStun = true }).WithDamage(10, 10).WoundModifier,
            "Ignored tracks retain the same existing per-track rounding rule.");
    }

    [TestMethod]
    public void DrugDose_sustaining_recalculates_signed_social_basis_with_tolerance_once()
    {
        // Focused arithmetic over the real sustaining kernel; lifecycle admission
        // is separately exercised by the source-backed saved-runner tests.
        var skills = new[] {
            new CharacterSheetSkillValue("con", "Con", "CHA", 2, 3, null)
                { Specializations = [new("Fast Talk", 2, 5)] },
            new CharacterSheetSkillValue("neg", "Negotiation", "CHA", 4, 5, null),
            new CharacterSheetSkillValue("other", "Sneaking", "AGI", 4, 5, null),
            new CharacterSheetSkillValue("zero", "Con", "CHA", 2, 0, null) };
        var sheet = new CharacterSheetDerivedSection([], skills, null, 5, 5, 5, 4, 6, null);
        var spell = Guid.NewGuid();
        var authority = new SessionPlaySustainingAuthority("", [], [], 2, false, [],
            new(5, [new("con", 3, true), new("neg", 5, true), new("other", 5, true), new("zero", 2, false)], 6, 6));
        authority = authority with { Digest = Chummer.Application.Workspaces.WorkspaceWizardTransaction.Hash(authority) };
        var effects = new[] { new SessionPlayMechanicalEffect("test", spell, "Already resolved spell", 1, 1, true, true, null, "") };
        var sustaining = SessionPlaySustainingEffects.Project(authority, effects);
        Assert.AreEqual(-2, sustaining.DicePoolPenalty);
        // P6/S0 => ordinary -2, tolerance 3 => -1. Add sustaining -2 once,
        // then floor. The +2 specialization is added before that same floor.
        var result = SessionPlaySustainingEffects.Recalculate(sheet, authority, sustaining, -2, -1);
        Assert.AreEqual(0, result.Skills.Single(s => s.Guid == "con").DicePool);
        Assert.AreEqual(2, result.Skills.Single(s => s.Guid == "con").Specializations.Single().DicePool);
        Assert.AreEqual(2, result.Skills.Single(s => s.Guid == "neg").DicePool);
        Assert.AreEqual(1, result.Skills.Single(s => s.Guid == "other").DicePool);
        Assert.AreEqual(0, result.Skills.Single(s => s.Guid == "zero").DicePool);
        Assert.AreEqual(1, result.DefensePool);
        Assert.AreEqual(3, sheet.Skills[0].DicePool);
    }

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
