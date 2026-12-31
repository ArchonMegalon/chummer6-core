#nullable enable annotations

using System;
using System.IO;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class SharedWorkbenchSectionTests
{
    [TestMethod]
    public void Parse_section_projects_typed_sr5_sections_for_representative_workbench_families()
    {
        string overviewXml = File.ReadAllText(FindTestFilePath("BLUE.chum5"));
        string supportXml = File.ReadAllText(FindTestFilePath("Draught.chum5"));
        string timelineXml = File.ReadAllText(FindTestFilePath("Mittens Chargen.chum5"));
        foreach (string xml in new[] { overviewXml, supportXml, timelineXml })
            Assert.AreEqual("SR5", System.Xml.Linq.XDocument.Parse(xml).Root!.Element("gameedition")!.Value);
        Sr5WorkspaceCodec codec = new(
            new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService()),
            new XmlCharacterMetadataCommands(new CharacterFileService()));

        WorkspacePayloadEnvelope overviewEnvelope = new(RulesetDefaults.Sr5, 1, Sr5WorkspaceCodec.Sr5PayloadKind, overviewXml);
        WorkspacePayloadEnvelope supportEnvelope = new(RulesetDefaults.Sr5, 1, Sr5WorkspaceCodec.Sr5PayloadKind, supportXml);
        WorkspacePayloadEnvelope timelineEnvelope = new(RulesetDefaults.Sr5, 1, Sr5WorkspaceCodec.Sr5PayloadKind, timelineXml);

        CharacterAttributesSection? attributes = codec.ParseSection("attributes", overviewEnvelope) as CharacterAttributesSection;
        CharacterSkillsSection? skills = codec.ParseSection("skills", overviewEnvelope) as CharacterSkillsSection;
        CharacterInventorySection? inventory = codec.ParseSection("inventory", overviewEnvelope) as CharacterInventorySection;
        CharacterQualitiesSection? qualities = codec.ParseSection("qualities", overviewEnvelope) as CharacterQualitiesSection;
        CharacterContactsSection? contacts = codec.ParseSection("contacts", overviewEnvelope) as CharacterContactsSection;
        CharacterContactsSection? relationships = codec.ParseSection("relationships", overviewEnvelope) as CharacterContactsSection;
        CharacterContactsSection? enemies = codec.ParseSection("enemies", overviewEnvelope) as CharacterContactsSection;
        CharacterContactsSection? pets = codec.ParseSection("pets", overviewEnvelope) as CharacterContactsSection;
        CharacterProgressSection? karmaSummary = codec.ParseSection("karmasummary", overviewEnvelope) as CharacterProgressSection;
        CharacterConditionMonitorSection? conditionMonitor = codec.ParseSection("conditionmonitor", overviewEnvelope) as CharacterConditionMonitorSection;
        CharacterSpellDefenseSection? spellDefense = codec.ParseSection("spelldefense", overviewEnvelope) as CharacterSpellDefenseSection;
        CharacterLifestylesSection? lifestyles = codec.ParseSection("lifestyles", overviewEnvelope) as CharacterLifestylesSection;
        CharacterImprovementsSection? improvements = codec.ParseSection("improvements", supportEnvelope) as CharacterImprovementsSection;
        CharacterCalendarSection? calendar = codec.ParseSection("calendar", timelineEnvelope) as CharacterCalendarSection;

        Assert.IsNotNull(attributes);
        Assert.IsNotNull(skills);
        Assert.IsNotNull(inventory);
        Assert.IsNotNull(qualities);
        Assert.IsNotNull(contacts);
        Assert.IsNotNull(relationships);
        Assert.IsNotNull(enemies);
        Assert.IsNotNull(pets);
        Assert.IsNotNull(karmaSummary);
        Assert.IsNotNull(conditionMonitor);
        Assert.IsNotNull(spellDefense);
        Assert.IsNotNull(lifestyles);
        Assert.IsNotNull(improvements);
        Assert.IsNotNull(calendar);

        Assert.IsGreaterThan(0, attributes!.Count);
        Assert.IsGreaterThan(0, skills!.Count);
        Assert.IsGreaterThanOrEqualTo(0, inventory!.GearCount);
        Assert.IsGreaterThan(0, qualities!.Count);
        Assert.IsGreaterThan(0, contacts!.Count);
        Assert.IsGreaterThanOrEqualTo(0, relationships!.Count);
        Assert.IsGreaterThanOrEqualTo(0, enemies!.Count);
        Assert.IsGreaterThanOrEqualTo(0, pets!.Count);
        Assert.IsGreaterThanOrEqualTo(0m, karmaSummary!.Karma);
        Assert.IsGreaterThanOrEqualTo(0, conditionMonitor!.PhysicalTrack);
        Assert.AreEqual(17, spellDefense!.Count);
        Assert.IsGreaterThan(0, lifestyles!.Count);
        Assert.IsGreaterThan(0, improvements!.Count);
        Assert.IsGreaterThanOrEqualTo(0, calendar!.Count);
    }

    private static string FindTestFilePath(string fileName)
    {
        DirectoryInfo current = new(AppDomain.CurrentDomain.BaseDirectory);
        while (true)
        {
            string candidate = Path.Combine(current.FullName, "Chummer.Tests", "TestFiles", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            if (current.Parent == null)
            {
                break;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException("Could not locate test character file.", fileName);
    }

}
