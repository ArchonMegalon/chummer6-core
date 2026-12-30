using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class Sr6CreationFoundationTests
{
    [TestMethod]
    [DataRow("basic", 0)]
    [DataRow("specialist", 2)]
    [DataRow("expert", 3)]
    public void Finalized_sr6_skill_quality_values_reach_codec_sections_and_structured_export(string level, int bonus)
    {
        using var fixture = new Fixture();
        var selection = KarmaSeed("Priority") with
        {
            MetatypeId = "troll",
            Attributes = Spend(EmptyAttributes(), "Logic", 3, 0),
            Skills = new([new("Athletics", 1, ["Climbing"])]),
            Karma = new([], [new("Athletics", 1), new("ExoticWeapons", 1, "Whip")], 0),
            Knowledge = new("German", [new(Guid.NewGuid(), "Seattle")], [new(Guid.NewGuid(), "English", level)]),
            Qualities = new(["built-tough-3", "dependents-2", "analytical-mind"]),
            Contacts = new([]), Gear = new([]), Lifestyle = new("street", 1)
        };
        var preview = fixture.Preview(selection);
        var confirmed = fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection));
        Assert.IsNotNull(confirmed.Value, string.Join(",", confirmed.Blockers));
        var review = fixture.Service.ReviewFinalization(fixture.Stamp, fixture.Binding);
        Assert.IsNotNull(review.Value, string.Join(",", review.Blockers));
        Assert.IsTrue(review.Value.CanFinalize, string.Join(",", review.Value.Blockers));
        var finalized = fixture.Service.ConfirmFinalization(fixture.Stamp,
            new(review.Value.Binding, review.Value.ReviewDigest, Guid.NewGuid(), true, true));
        Assert.IsNotNull(finalized.Value, string.Join(",", finalized.Blockers));

        var saved = new FileWorkspaceStore(fixture.Directory).Get(fixture.Id).Value!;
        string xml = saved.Document.Content;
        string digest = Sr6CreationFoundationIntegrity.Digest(saved);
        Assert.AreEqual("true", XDocument.Parse(xml).Root!.Element("created")!.Value);
        var codec = SkillQualityCodec();
        var envelope = SkillQualityEnvelope(xml);
        var skills = (CharacterSkillsSection)codec.ParseSection("skills", envelope);
        var qualities = (CharacterQualitiesSection)codec.ParseSection("qualities", envelope);
        var document = new CharacterDocument(xml) { ProjectionRulesetId = RulesetDefaults.Sr6 };
        var sectionService = new CharacterSectionService(new RejectSr5SourceResolver());
        var overviewQueries = new XmlCharacterOverviewQueries(sectionService);
        var socialQueries = new XmlCharacterSocialNarrativeQueries(sectionService);
        var sectionQueries = new XmlCharacterSectionQueries(sectionService);
        Assert.AreEqual(JsonSerializer.Serialize(skills), JsonSerializer.Serialize(overviewQueries.ParseSkills(document)));
        Assert.AreEqual(JsonSerializer.Serialize(skills), JsonSerializer.Serialize(sectionQueries.ParseOverview(document).Skills));
        Assert.AreEqual(JsonSerializer.Serialize(qualities), JsonSerializer.Serialize(socialQueries.ParseQualities(document)));

        var athletics = skills.Skills.Single(row => row.Name == "Athletics");
        Assert.AreEqual(1, athletics.BaseValue);
        Assert.AreEqual(1, athletics.KarmaValue);
        Assert.AreEqual(2, athletics.Sr6!.Rating);
        CollectionAssert.AreEqual(new[] { "Climbing" }, athletics.Specializations.ToArray());
        Assert.AreEqual(new CharacterSr6SkillSpecialization("Climbing", 2), athletics.Sr6.Specializations.Single());
        var exotic = skills.Skills.Single(row => row.Name == "ExoticWeapons");
        Assert.AreEqual(1, exotic.Sr6!.Rating);
        Assert.AreEqual(new CharacterSr6SkillSpecialization("Whip", 0), exotic.Sr6.Specializations.Single());
        Assert.AreEqual(0, skills.Skills.Single(row => row.Name == "Biotech").Sr6!.Rating);
        Assert.AreEqual(3, skills.KnowledgeCount);
        var native = skills.Skills.Single(row => row.Name == "German");
        Assert.IsTrue(native.IsKnowledge);
        Assert.AreEqual("Native", native.Sr6!.LanguageLevel);
        Assert.IsNull(native.Sr6.ComprehensionBonus);
        Assert.IsNull(native.Sr6.Rating);
        var language = skills.Skills.Single(row => row.Name == "English");
        Assert.AreEqual(level, language.Sr6!.LanguageLevel);
        Assert.AreEqual(bonus, language.Sr6.ComprehensionBonus);
        Assert.IsNull(language.Sr6.Rating);
        var topic = skills.Skills.Single(row => row.Name == "Seattle");
        Assert.IsTrue(topic.Sr6!.Unrated == true);
        Assert.IsNull(topic.Sr6.Rating);
        Assert.IsNull(topic.Sr6.LanguageLevel);

        Assert.AreEqual(3, qualities.Count);
        foreach (var expected in preview.Qualities!.Values)
        {
            var actual = qualities.Qualities.Single(row => row.Sr6!.Id == expected.Id);
            Assert.AreEqual(expected.Name, actual.Name);
            Assert.AreEqual(expected.SourceAnchorId, actual.Source);
            Assert.AreEqual(expected.FamilyId, actual.Sr6!.FamilyId);
            Assert.AreEqual(expected.KarmaCost, actual.Sr6.KarmaCost);
            Assert.AreEqual(0, actual.BP, "A native Karma cost must not be written into legacy BP.");
            Assert.IsNull(actual.LevelSemantics, "SR5 maximum/rank semantics do not describe an SR6 quality.");
        }
        var builtTough = qualities.Qualities.Single(row => row.Sr6!.Id == "built-tough-3").Sr6!;
        Assert.AreEqual(4, builtTough.KarmaCost);
        Assert.AreEqual(new CharacterSr6QualityRating(3, 2, 1), builtTough.Rating);
        var dependents = qualities.Qualities.Single(row => row.Sr6!.Id == "dependents-2").Sr6!;
        Assert.AreEqual(-8, dependents.KarmaCost);
        Assert.AreEqual(new CharacterSr6QualityRating(2, 0, 2), dependents.Rating);
        Assert.IsNull(qualities.Qualities.Single(row => row.Sr6!.Id == "analytical-mind").Sr6!.Rating);

        var bundle = codec.BuildExportBundle(envelope);
        Assert.AreEqual(JsonSerializer.Serialize(skills), JsonSerializer.Serialize(bundle.Skills));
        Assert.AreEqual(JsonSerializer.Serialize(qualities), JsonSerializer.Serialize(bundle.Qualities));
        using var exported = JsonDocument.Parse(JsonSerializer.Serialize(bundle));
        var exportedAthletics = exported.RootElement.GetProperty("Skills").GetProperty("Skills").EnumerateArray()
            .Single(row => row.GetProperty("Name").GetString() == "Athletics");
        Assert.AreEqual(2, exportedAthletics.GetProperty("Sr6").GetProperty("Specializations")[0].GetProperty("DicePoolBonus").GetInt32());
        var exportedDependents = exported.RootElement.GetProperty("Qualities").GetProperty("Qualities").EnumerateArray()
            .Single(row => row.GetProperty("Sr6").GetProperty("Id").GetString() == "dependents-2");
        Assert.AreEqual(-8, exportedDependents.GetProperty("Sr6").GetProperty("KarmaCost").GetInt32());
        var download = codec.BuildDownload(fixture.Id, envelope, WorkspaceDocumentFormat.NativeXml);
        Assert.AreEqual(xml, Encoding.UTF8.GetString(Convert.FromBase64String(download.ContentBase64)).TrimStart('\uFEFF'));
        Assert.AreEqual(xml, envelope.Payload);
        Assert.AreEqual(digest, Sr6CreationFoundationIntegrity.Digest(new FileWorkspaceStore(fixture.Directory).Get(fixture.Id).Value!));
    }

    [TestMethod]
    public void Sr6_optional_values_stay_unknown_and_legacy_fields_are_not_repurposed()
    {
        const string xml = """
            <character><gameedition>SR6</gameedition><newskills><skills>
              <skill><name>Unknown</name></skill>
              <skill><name>Incomplete active</name><base>2</base><specs><spec><name>Subject</name></spec></specs></skill>
              <skill><name>Language</name><isknowledge>true</isknowledge><base>9</base><karma>8</karma><sr6level>future-level</sr6level></skill>
              <skill><name>Knowledge</name><sr6unrated>true</sr6unrated><base>4</base><karma>3</karma></skill>
            </skills></newskills><qualities>
              <quality><name>Unknown</name><bp>-7</bp></quality>
              <quality><name>Partial</name><bp>11</bp><sr6id>partial</sr6id><sr6rating total="2"/></quality>
              <quality><name>Free</name><sr6karmacost>0</sr6karmacost></quality>
            </qualities></character>
            """;
        var codec = SkillQualityCodec();
        var envelope = SkillQualityEnvelope(xml);
        var skills = ((CharacterSkillsSection)codec.ParseSection("skills", envelope)).Skills;
        Assert.IsNull(skills[0].Sr6);
        Assert.IsNull(skills[1].Sr6!.Rating);
        Assert.IsNull(skills[1].Sr6!.Specializations.Single().DicePoolBonus);
        Assert.AreEqual("future-level", skills[2].Sr6!.LanguageLevel);
        Assert.IsNull(skills[2].Sr6!.Rating);
        Assert.IsNull(skills[2].Sr6!.ComprehensionBonus);
        Assert.IsNull(skills[3].Sr6!.Rating);
        var qualities = ((CharacterQualitiesSection)codec.ParseSection("qualities", envelope)).Qualities;
        Assert.IsNull(qualities[0].Sr6);
        Assert.AreEqual(-7, qualities[0].BP);
        Assert.AreEqual(11, qualities[1].BP);
        Assert.IsNull(qualities[1].Sr6!.KarmaCost);
        Assert.AreEqual(new CharacterSr6QualityRating(2, null, null), qualities[1].Sr6!.Rating);
        Assert.AreEqual(0, qualities[2].Sr6!.KarmaCost);
        Assert.AreEqual(xml, envelope.Payload);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(" \t\r\n ")]
    public void Empty_native_display_metadata_keeps_mixed_named_sections_in_export_and_html(string empty)
    {
        string xml = $"""
            <character><gameedition>SR6</gameedition><name>Saved runner</name><newskills><skills>
              <skill><name>Language</name><guid>language-id</guid><base>3</base><karma>1</karma><sr6level>{empty}</sr6level></skill>
              <skill><name>Athletics</name><guid>athletics-id</guid><base>3</base><karma>1</karma></skill>
            </skills></newskills><qualities>
              <quality><name>Unknown cost</name><guid>unknown-cost-id</guid><bp>9</bp><sr6id>unknown-cost</sr6id><sr6karmacost>{empty}</sr6karmacost></quality>
              <quality><name>Dependents</name><guid>dependents-id</guid><sr6karmacost>-8</sr6karmacost><sr6rating total="2" innate="0" purchased="2"/></quality>
            </qualities></character>
            """;
        var codec = SkillQualityCodec();
        var envelope = SkillQualityEnvelope(xml);
        var skills = (CharacterSkillsSection)codec.ParseSection("skills", envelope);
        var qualities = (CharacterQualitiesSection)codec.ParseSection("qualities", envelope);
        CollectionAssert.AreEqual(new[] { "Language", "Athletics" }, skills.Skills.Select(row => row.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "language-id", "athletics-id" }, skills.Skills.Select(row => row.Guid).ToArray());
        Assert.IsNull(skills.Skills[0].Sr6?.LanguageLevel);
        Assert.IsNull(skills.Skills[0].Sr6?.Rating, "An empty language level must not authorize base plus Karma.");
        Assert.IsNull(skills.Skills[0].Sr6?.Unrated);
        Assert.AreEqual(4, skills.Skills[1].Sr6!.Rating);
        CollectionAssert.AreEqual(new[] { "Unknown cost", "Dependents" }, qualities.Qualities.Select(row => row.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "unknown-cost-id", "dependents-id" }, qualities.Qualities.Select(row => row.Guid).ToArray());
        Assert.AreEqual("unknown-cost", qualities.Qualities[0].Sr6!.Id);
        Assert.IsNull(qualities.Qualities[0].Sr6!.KarmaCost);
        Assert.AreEqual(9, qualities.Qualities[0].BP);
        Assert.AreEqual(-8, qualities.Qualities[1].Sr6!.KarmaCost);
        Assert.AreEqual(new CharacterSr6QualityRating(2, 0, 2), qualities.Qualities[1].Sr6!.Rating);

        var document = new CharacterDocument(xml) { ProjectionRulesetId = RulesetDefaults.Sr6 };
        var service = new CharacterSectionService(new RejectSr5SourceResolver());
        Assert.AreEqual(JsonSerializer.Serialize(skills), JsonSerializer.Serialize(new XmlCharacterOverviewQueries(service).ParseSkills(document)));
        Assert.AreEqual(JsonSerializer.Serialize(skills), JsonSerializer.Serialize(new XmlCharacterSectionQueries(service).ParseOverview(document).Skills));
        Assert.AreEqual(JsonSerializer.Serialize(qualities), JsonSerializer.Serialize(new XmlCharacterSocialNarrativeQueries(service).ParseQualities(document)));
        var bundle = codec.BuildExportBundle(envelope);
        Assert.AreEqual(JsonSerializer.Serialize(skills), JsonSerializer.Serialize(bundle.Skills));
        Assert.AreEqual(JsonSerializer.Serialize(qualities), JsonSerializer.Serialize(bundle.Qualities));

        XDocument sheet = SkillQualitySheet(codec, envelope);
        AssertSkillQualitySheetField(SkillQualitySheetRow(sheet, "Skills and ratings", "Language"), "Rating", SkillQualityUnavailable);
        XElement athletics = SkillQualitySheetRow(sheet, "Skills and ratings", "Athletics");
        AssertSkillQualitySheetField(athletics, "Rating", "4");
        AssertSkillQualitySheetField(athletics, "Dice pool", SkillQualityUnavailable);
        AssertSkillQualitySheetField(SkillQualitySheetRow(sheet, "Qualities", "Unknown cost"), "Karma cost (positive spends, negative grants)", SkillQualityUnavailable);
        XElement dependents = SkillQualitySheetRow(sheet, "Qualities", "Dependents");
        AssertSkillQualitySheetField(dependents, "Karma cost (positive spends, negative grants)", "-8");
        AssertSkillQualitySheetField(dependents, "Rating", "2");
        var download = codec.BuildDownload(new CharacterWorkspaceId("empty-optional-metadata"), envelope, WorkspaceDocumentFormat.NativeXml);
        Assert.AreEqual(xml, Encoding.UTF8.GetString(Convert.FromBase64String(download.ContentBase64)).TrimStart('\uFEFF'));
        Assert.AreEqual(xml, envelope.Payload);
    }

    [TestMethod]
    public void Single_empty_native_scalar_keeps_each_named_row_without_other_native_metadata()
    {
        const string xml = """
            <character><gameedition>SR6</gameedition><newskills><skills>
              <skill><name>Only skill</name><base>3</base><karma>1</karma><sr6level/></skill>
            </skills></newskills><qualities><quality><name>Only quality</name><bp>9</bp><sr6karmacost/></quality></qualities></character>
            """;
        var codec = SkillQualityCodec();
        var envelope = SkillQualityEnvelope(xml);
        var skill = ((CharacterSkillsSection)codec.ParseSection("skills", envelope)).Skills.Single();
        var quality = ((CharacterQualitiesSection)codec.ParseSection("qualities", envelope)).Qualities.Single();
        Assert.AreEqual("Only skill", skill.Name);
        Assert.AreEqual("Only quality", quality.Name);
        Assert.IsNull(skill.Sr6);
        Assert.IsNull(quality.Sr6);
        var bundle = codec.BuildExportBundle(envelope);
        Assert.AreEqual(JsonSerializer.Serialize(skill), JsonSerializer.Serialize(bundle.Skills!.Skills.Single()));
        Assert.AreEqual(JsonSerializer.Serialize(quality), JsonSerializer.Serialize(bundle.Qualities!.Qualities.Single()));
        XDocument sheet = SkillQualitySheet(codec, envelope);
        AssertSkillQualitySheetField(SkillQualitySheetRow(sheet, "Skills and ratings", skill.Name), "Rating", SkillQualityUnavailable);
        AssertSkillQualitySheetField(SkillQualitySheetRow(sheet, "Qualities", quality.Name), "Karma cost (positive spends, negative grants)", SkillQualityUnavailable);
        Assert.AreEqual(xml, envelope.Payload);
    }

    [TestMethod]
    [DataRow("sr6level", "Rating", false)]
    [DataRow("sr6unrated", "Rating", false)]
    [DataRow("base", "Rating", false)]
    [DataRow("karma", "Rating", false)]
    [DataRow("sr6comprehensionbonus", "Comprehension bonus", false)]
    [DataRow("sr6dicebonus", "Specialization dice bonus", true)]
    public void Single_empty_skill_scalar_preserves_identity_and_independent_display_values(string field, string label, bool rated)
    {
        foreach (string empty in new[] { "", " \t\r\n " })
        {
            XElement skill = XElement.Parse("""
                <skill><name>Named skill</name><guid>skill-id</guid><suid>saved-skill-id</suid><base>3</base><karma>1</karma>
                <specs><spec><name>Climbing</name><sr6dicebonus>2</sr6dicebonus></spec></specs></skill>
                """);
            if (field == "sr6dicebonus") skill.Element("specs")!.Element("spec")!.SetElementValue(field, empty);
            else skill.SetElementValue(field, empty);
            if (field == "sr6comprehensionbonus") skill.SetElementValue("sr6level", "expert");
            string xml = $"<character><gameedition>SR6</gameedition><newskills><skills>{skill}</skills></newskills></character>";
            var codec = SkillQualityCodec();
            var envelope = SkillQualityEnvelope(xml);
            var actual = ((CharacterSkillsSection)codec.ParseSection("skills", envelope)).Skills.Single();
            Assert.AreEqual("Named skill", actual.Name);
            Assert.AreEqual("skill-id", actual.Guid);
            Assert.AreEqual("saved-skill-id", actual.Suid);
            Assert.AreEqual(rated ? (int?)4 : null, actual.Sr6!.Rating);
            Assert.IsNull(actual.Sr6.Unrated, "An empty flag is neither false nor unrated.");
            Assert.IsNull(actual.Sr6.ComprehensionBonus);
            Assert.AreEqual(field == "sr6comprehensionbonus" ? "expert" : null, actual.Sr6.LanguageLevel);
            Assert.AreEqual(new CharacterSr6SkillSpecialization("Climbing", field == "sr6dicebonus" ? null : 2), actual.Sr6.Specializations.Single());
            Assert.AreEqual(JsonSerializer.Serialize(actual), JsonSerializer.Serialize(codec.BuildExportBundle(envelope).Skills!.Skills.Single()));
            XElement row = SkillQualitySheetRow(SkillQualitySheet(codec, envelope), "Skills and ratings", actual.Name);
            AssertSkillQualitySheetField(row, label, SkillQualityUnavailable);
            AssertSkillQualitySheetField(row, "Specialization", "Climbing");
            if (rated) AssertSkillQualitySheetField(row, "Rating", "4");
            Assert.AreEqual(xml, envelope.Payload);
        }
    }

    [TestMethod]
    [DataRow("sr6id", "Quality ID")]
    [DataRow("sr6family", "Family ID")]
    [DataRow("sr6karmacost", "Karma cost (positive spends, negative grants)")]
    public void Single_empty_quality_scalar_preserves_identity_and_independent_display_values(string field, string label)
    {
        foreach (string empty in new[] { "", " \t\r\n " })
        {
            XElement quality = XElement.Parse("""
                <quality><name>Named quality</name><guid>quality-id</guid><bp>7</bp><sr6id>quality</sr6id>
                <sr6family>family</sr6family><sr6karmacost>-8</sr6karmacost><sr6rating total="2" innate="0" purchased="2"/></quality>
                """);
            quality.SetElementValue(field, empty);
            string xml = $"<character><gameedition>SR6</gameedition><qualities>{quality}</qualities></character>";
            var codec = SkillQualityCodec();
            var envelope = SkillQualityEnvelope(xml);
            var actual = ((CharacterQualitiesSection)codec.ParseSection("qualities", envelope)).Qualities.Single();
            Assert.AreEqual("Named quality", actual.Name);
            Assert.AreEqual("quality-id", actual.Guid);
            Assert.AreEqual(7, actual.BP);
            Assert.IsNull(actual.LevelSemantics);
            Assert.AreEqual(field == "sr6id" ? null : "quality", actual.Sr6!.Id);
            Assert.AreEqual(field == "sr6family" ? null : "family", actual.Sr6.FamilyId);
            Assert.AreEqual(field == "sr6karmacost" ? null : (int?)-8, actual.Sr6.KarmaCost);
            Assert.AreEqual(new CharacterSr6QualityRating(2, 0, 2), actual.Sr6.Rating);
            Assert.AreEqual(JsonSerializer.Serialize(actual), JsonSerializer.Serialize(codec.BuildExportBundle(envelope).Qualities!.Qualities.Single()));
            XElement row = SkillQualitySheetRow(SkillQualitySheet(codec, envelope), "Qualities", actual.Name);
            AssertSkillQualitySheetField(row, label, field == "sr6karmacost" ? SkillQualityUnavailable : "Not recorded");
            AssertSkillQualitySheetField(row, "Rating", "2");
            Assert.AreEqual(xml, envelope.Payload);
        }
    }

    [TestMethod]
    [DataRow("total", "Rating")]
    [DataRow("innate", "Innate rating")]
    [DataRow("purchased", "Purchased rating")]
    public void Empty_quality_rating_component_is_unknown_and_is_not_reconstructed(string component, string label)
    {
        foreach (string empty in new[] { "", " \t\r\n " })
        {
            XElement rating = XElement.Parse("<sr6rating total='3' innate='1' purchased='2'/>");
            rating.SetAttributeValue(component, empty);
            string xml = $"<character><gameedition>SR6</gameedition><qualities><quality><name>Rated quality</name>{rating}</quality></qualities></character>";
            var codec = SkillQualityCodec();
            var envelope = SkillQualityEnvelope(xml);
            var actual = ((CharacterQualitiesSection)codec.ParseSection("qualities", envelope)).Qualities.Single();
            Assert.AreEqual(new CharacterSr6QualityRating(component == "total" ? null : 3,
                component == "innate" ? null : 1, component == "purchased" ? null : 2), actual.Sr6!.Rating);
            Assert.AreEqual(JsonSerializer.Serialize(actual), JsonSerializer.Serialize(codec.BuildExportBundle(envelope).Qualities!.Qualities.Single()));
            AssertSkillQualitySheetField(SkillQualitySheetRow(SkillQualitySheet(codec, envelope), "Qualities", actual.Name), label, SkillQualityUnavailable);
            Assert.AreEqual(xml, envelope.Payload);
        }
    }

    [TestMethod]
    [DataRow("sr5", 1, "sr6/chum6-xml")]
    [DataRow("sr6", 2, "sr6/chum6-xml")]
    [DataRow("sr6", 1, "sr5/chum5-xml")]
    public void Empty_display_scalars_do_not_bypass_projection_envelope_checks(string ruleset, int schema, string kind)
    {
        const string xml = """
            <character><gameedition>SR6</gameedition><newskills><skills><skill><name>Language</name><sr6level/></skill></skills></newskills>
            <qualities><quality><name>Quality</name><sr6karmacost/></quality></qualities></character>
            """;
        var envelope = new WorkspacePayloadEnvelope(ruleset, schema, kind, xml);
        var codec = SkillQualityCodec();
        Assert.ThrowsExactly<XmlException>(() => codec.ParseSection("skills", envelope));
        Assert.ThrowsExactly<XmlException>(() => codec.ParseSection("qualities", envelope));
        var bundle = codec.BuildExportBundle(envelope);
        Assert.IsNull(bundle.Skills);
        Assert.IsNull(bundle.Qualities);
        Assert.ThrowsExactly<XmlException>(() => codec.BuildDownload(new CharacterWorkspaceId("invalid-envelope"), envelope, WorkspaceDocumentFormat.NativeXml));
        Assert.AreEqual(xml, envelope.Payload);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("<gameedition>SR5</gameedition>")]
    [DataRow("<edition>SR4</edition>")]
    [DataRow("<gameedition/>")]
    [DataRow("<notes>SR6</notes><custom><gameedition>SR6</gameedition></custom>")]
    [DataRow("<other:gameedition xmlns:other='urn:other'>SR6</other:gameedition>")]
    public void Skill_quality_readers_require_structural_sr6_edition_and_preserve_legacy_fields(string edition)
    {
        string xml = $"""
            <character>{edition}<newskills><skills><skill><name>sr6.skill.Athletics</name>
            <skillcategory>SR6 Active</skillcategory><base>2</base><karma>1</karma><sr6level>expert</sr6level>
            <specs><spec><name>Climbing</name><sr6dicebonus>2</sr6dicebonus></spec></specs>
            </skill></skills></newskills><qualities><quality><name>Quality</name><bp>-3</bp>
            <sr6karmacost>8</sr6karmacost><sr6rating total="2" innate="0" purchased="2"/>
            </quality></qualities></character>
            """;
        var service = new CharacterSectionService();
        var skill = service.ParseSkills(xml).Skills.Single();
        var quality = service.ParseQualities(xml).Qualities.Single();
        Assert.IsNull(skill.Sr6);
        Assert.IsNull(quality.Sr6);
        Assert.AreEqual(2, skill.BaseValue);
        Assert.AreEqual(1, skill.KarmaValue);
        Assert.AreEqual(-3, quality.BP);
        if (edition.Length == 0)
        {
            // Routing through an SR6 envelope alone cannot authorize native field interpretation.
            var codec = SkillQualityCodec(rejectSr5Sources: false);
            var envelope = SkillQualityEnvelope(xml);
            Assert.IsNull(((CharacterSkillsSection)codec.ParseSection("skills", envelope)).Skills.Single().Sr6);
            Assert.IsNull(((CharacterQualitiesSection)codec.ParseSection("qualities", envelope)).Qualities.Single().Sr6);
            Assert.AreEqual(xml, envelope.Payload);
        }
    }

    [TestMethod]
    [DataRow("<edition>SR6</edition>")]
    [DataRow("<gameedition>SHADOWRUN 6TH EDITION</gameedition>")]
    [DataRow("<edition>SR6</edition><gameedition>SR6</gameedition>")]
    public void Native_skill_quality_readers_accept_consistent_structural_edition_aliases(string edition)
    {
        var envelope = SkillQualityEnvelope($"<character>{edition}<newskills><skills><skill><base>2</base><karma>1</karma></skill></skills></newskills><qualities><quality><sr6karmacost>-8</sr6karmacost></quality></qualities></character>");
        var codec = SkillQualityCodec();
        Assert.AreEqual(3, ((CharacterSkillsSection)codec.ParseSection("skills", envelope)).Skills.Single().Sr6!.Rating);
        Assert.AreEqual(-8, ((CharacterQualitiesSection)codec.ParseSection("qualities", envelope)).Qualities.Single().Sr6!.KarmaCost);
    }

    [TestMethod]
    [DataRow("<gameedition>SR6</gameedition><edition>SR5</edition>")]
    [DataRow("<gameedition>SR6</gameedition><gameedition>SR6</gameedition>")]
    [DataRow("<gameedition><value>SR6</value></gameedition>")]
    [DataRow("<gameedition>SR7</gameedition>")]
    public void Native_skill_quality_readers_reject_ambiguous_or_invalid_structural_editions(string edition)
    {
        var codec = SkillQualityCodec();
        var envelope = SkillQualityEnvelope($"<character>{edition}<newskills><skills><skill><name>Language</name><sr6level/></skill></skills></newskills><qualities><quality><name>Quality</name><sr6karmacost/></quality></qualities></character>");
        Assert.ThrowsExactly<XmlException>(() => codec.ParseSection("skills", envelope));
        Assert.ThrowsExactly<XmlException>(() => codec.ParseSection("qualities", envelope));
        var document = SkillQualityOutputDocument(edition, RulesetDefaults.Sr6);
        var service = new CharacterSectionService();
        Assert.ThrowsExactly<XmlException>(() => new XmlCharacterOverviewQueries(service).ParseSkills(document));
        Assert.ThrowsExactly<XmlException>(() => new XmlCharacterOverviewQueries(service).ParseOverview(document));
        Assert.ThrowsExactly<XmlException>(() => new XmlCharacterSocialNarrativeQueries(service).ParseQualities(document));
    }

    [TestMethod]
    public void Native_skill_quality_readers_reject_malformed_xml_and_wrong_root()
    {
        var codec = SkillQualityCodec();
        foreach (string section in new[] { "skills", "qualities" })
        {
            Assert.ThrowsExactly<XmlException>(() => codec.ParseSection(section,
                SkillQualityEnvelope("<character><gameedition>SR6</gameedition>")));
            Assert.ThrowsExactly<XmlException>(() => codec.ParseSection(section,
                SkillQualityEnvelope("<characters><gameedition>SR6</gameedition></characters>")));
            Assert.ThrowsExactly<XmlException>(() => codec.ParseSection(section,
                SkillQualityEnvelope("<character><gameedition>SR6</gameedition><qualities><quality><sr6rating total='' total=''/></quality></qualities></character>")));
        }
    }

    [TestMethod]
    [DataRow("skills", "<sr6comprehensionbonus>no</sr6comprehensionbonus>")]
    [DataRow("skills", "<sr6unrated>maybe</sr6unrated>")]
    [DataRow("skills", "<sr6level><value>expert</value></sr6level>")]
    [DataRow("skills", "<sr6level>basic</sr6level><sr6level>expert</sr6level>")]
    [DataRow("skills", "<sr6level/><sr6level/>")]
    [DataRow("skills", "<sr6level><value/></sr6level>")]
    [DataRow("skills", "<sr6unrated/><sr6unrated>false</sr6unrated>")]
    [DataRow("skills", "<sr6unrated><value/></sr6unrated>")]
    [DataRow("skills", "<sr6comprehensionbonus/><sr6comprehensionbonus>2</sr6comprehensionbonus>")]
    [DataRow("skills", "<sr6comprehensionbonus><value/></sr6comprehensionbonus>")]
    [DataRow("skills", "<sr6level/><base>invalid</base><karma>1</karma>")]
    [DataRow("skills", "<sr6unrated/><base>2147483647</base><karma>1</karma>")]
    [DataRow("skills", "<base>2147483647</base><karma>1</karma>")]
    [DataRow("skills", "<base>-1</base><karma>0</karma>")]
    [DataRow("skills", "<base/><karma>-1</karma>")]
    [DataRow("skills", "<base>1.5</base><karma/>")]
    [DataRow("skills", "<base/><base/>")]
    [DataRow("skills", "<karma><value/></karma>")]
    [DataRow("skills", "<specs><spec><name>Subject</name><sr6dicebonus>NaN</sr6dicebonus></spec></specs>")]
    [DataRow("skills", "<specs><spec><name>Subject</name><sr6dicebonus/><sr6dicebonus/></spec></specs>")]
    [DataRow("skills", "<specs><spec><name>Subject</name><sr6dicebonus><value/></sr6dicebonus></spec></specs>")]
    [DataRow("qualities", "<sr6id/><sr6id/>")]
    [DataRow("qualities", "<sr6family><value/></sr6family>")]
    [DataRow("qualities", "<sr6karmacost/><sr6karmacost/>")]
    [DataRow("qualities", "<sr6karmacost><value/></sr6karmacost>")]
    [DataRow("qualities", "<sr6karmacost>unknown</sr6karmacost>")]
    [DataRow("qualities", "<sr6karmacost>1.5</sr6karmacost>")]
    [DataRow("qualities", "<sr6karmacost>2147483648</sr6karmacost>")]
    [DataRow("qualities", "<sr6karmacost>1</sr6karmacost><sr6karmacost>-1</sr6karmacost>")]
    [DataRow("qualities", "<sr6rating total='3' innate='2' purchased='2'/>")]
    [DataRow("qualities", "<sr6rating total='-1'/>")]
    [DataRow("qualities", "<sr6rating innate='unknown'/>")]
    [DataRow("qualities", "<sr6karmacost/><sr6rating total='3' innate='2' purchased='2'/>")]
    [DataRow("qualities", "<sr6rating total='' innate='unknown'/>")]
    [DataRow("qualities", "<sr6rating total='' purchased='-1'/>")]
    [DataRow("qualities", "<sr6rating total='2147483648' innate=''/>")]
    [DataRow("qualities", "<sr6rating><value/></sr6rating>")]
    [DataRow("qualities", "<sr6rating>3</sr6rating>")]
    [DataRow("qualities", "<sr6rating/><sr6rating/>")]
    public void Invalid_native_values_are_rejected_and_export_omits_the_failed_section(string section, string fields)
    {
        string rows = section == "skills"
            ? $"<newskills><skills><skill><name>Invalid skill</name>{fields}</skill><skill><name>Athletics</name><base>3</base><karma>1</karma></skill></skills></newskills>"
            : $"<qualities><quality><name>Invalid quality</name>{fields}</quality><quality><name>Dependents</name><sr6karmacost>-8</sr6karmacost></quality></qualities>";
        string xml = $"<character><gameedition>SR6</gameedition><name>Invalid values</name>{rows}</character>";
        var envelope = SkillQualityEnvelope(xml);
        var codec = SkillQualityCodec();
        Assert.ThrowsExactly<XmlException>(() => codec.ParseSection(section, envelope));
        var bundle = codec.BuildExportBundle(envelope);
        if (section == "skills") Assert.IsNull(bundle.Skills);
        else Assert.IsNull(bundle.Qualities);
        Assert.AreEqual(xml, envelope.Payload);
    }

    [TestMethod]
    public void Legacy_skill_quality_constructors_and_json_remain_unchanged()
    {
        const string xml = """
            <character><newskills><knoskills><skill><guid>g</guid><suid>s</suid><skillcategory>Academic</skillcategory>
            <isknowledge>true</isknowledge><base>3</base><karma>2</karma><specs><spec><name>History</name></spec></specs>
            <name>Knowledge</name><notes>Note</notes><extra>Custom</extra></skill></knoskills></newskills>
            <qualities><quality><name>Quality</name><source>SR5</source><bp>-4</bp><guid>q</guid><notes>Note</notes><extra>Custom</extra></quality></qualities></character>
            """;
        var service = new CharacterSectionService();
        var skill = service.ParseSkills(xml).Skills.Single();
        var quality = service.ParseQualities(xml).Qualities.Single();
        Assert.AreEqual(JsonSerializer.Serialize(new CharacterSkillSummary("g", "s", "Academic", true, 3, 2, ["History"], "Knowledge", "Note", "Custom")), JsonSerializer.Serialize(skill));
        Assert.AreEqual("{\"Guid\":\"g\",\"Suid\":\"s\",\"Category\":\"Academic\",\"IsKnowledge\":true,\"BaseValue\":3,\"KarmaValue\":2,\"Specializations\":[\"History\"],\"Name\":\"Knowledge\",\"Notes\":\"Note\",\"CustomName\":\"Custom\"}", JsonSerializer.Serialize(skill));
        Assert.AreEqual(JsonSerializer.Serialize(new CharacterQualitySummary("Quality", "SR5", -4, "q", "Note", "Custom")), JsonSerializer.Serialize(quality));
        Assert.AreEqual("{\"Name\":\"Quality\",\"Source\":\"SR5\",\"BP\":-4,\"Guid\":\"q\",\"Notes\":\"Note\",\"CustomName\":\"Custom\",\"LevelSemantics\":null}", JsonSerializer.Serialize(quality));
    }

    [TestMethod]
    [DataRow("<gameedition>SR5</gameedition>", "sr6")]
    [DataRow("<edition>SR4</edition>", "sr6")]
    [DataRow("<gameedition>SR6</gameedition>", "sr5")]
    [DataRow("<edition>SR6</edition>", "sr4")]
    [DataRow("<edition>SR6</edition>", "sr7")]
    [DataRow("", "sr7")]
    public void Skill_quality_adapters_reject_projection_conflicts_before_reading_sections(string edition, string authority)
    {
        var document = SkillQualityOutputDocument(edition, authority);
        var service = new CharacterSectionService(new RejectSr5SourceResolver());
        var overview = new XmlCharacterOverviewQueries(service);
        var social = new XmlCharacterSocialNarrativeQueries(service);
        var sections = new XmlCharacterSectionQueries(service);

        Assert.ThrowsExactly<XmlException>(() => service.ParseSkills(document));
        Assert.ThrowsExactly<XmlException>(() => service.ParseQualities(document));
        Assert.ThrowsExactly<XmlException>(() => service.ParseOverview(document));
        Assert.ThrowsExactly<XmlException>(() => overview.ParseSkills(document));
        Assert.ThrowsExactly<XmlException>(() => overview.ParseOverview(document));
        Assert.ThrowsExactly<XmlException>(() => social.ParseQualities(document));
        Assert.ThrowsExactly<XmlException>(() => sections.ParseSection("skills", document));
        Assert.ThrowsExactly<XmlException>(() => sections.ParseSection("qualities", document));
        Assert.ThrowsExactly<XmlException>(() => sections.ParseOverview(document));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("<gameedition />")]
    [DataRow("<notes><gameedition>SR6</gameedition></notes>")]
    [DataRow("<other:gameedition xmlns:other='urn:other'>SR6</other:gameedition>")]
    public void Bound_skill_quality_adapters_require_structural_native_edition(string edition)
    {
        var document = SkillQualityOutputDocument(edition, RulesetDefaults.Sr6);
        var service = new CharacterSectionService();
        var overview = new XmlCharacterOverviewQueries(service);
        var social = new XmlCharacterSocialNarrativeQueries(service);

        Assert.IsNull(overview.ParseSkills(document).Skills.Single().Sr6);
        Assert.IsNull(overview.ParseOverview(document).Skills.Skills.Single().Sr6);
        Assert.IsNull(social.ParseQualities(document).Qualities.Single().Sr6);
    }

    [TestMethod]
    [DataRow("<edition>SR6</edition>", "sr6")]
    [DataRow("<gameedition>SHADOWRUN 6TH EDITION</gameedition>", " SR6 ")]
    [DataRow("<edition>SR6</edition><gameedition>SR6</gameedition>", null)]
    public void Skill_quality_adapters_accept_consistent_editions_and_preserve_unbound_reads(string edition, string? authority)
    {
        var document = SkillQualityOutputDocument(edition, authority);
        var service = new CharacterSectionService(new RejectSr5SourceResolver());
        var overview = new XmlCharacterOverviewQueries(service);
        var social = new XmlCharacterSocialNarrativeQueries(service);

        Assert.AreEqual(3, overview.ParseSkills(document).Skills.Single().Sr6!.Rating);
        Assert.AreEqual(3, overview.ParseOverview(document).Skills.Skills.Single().Sr6!.Rating);
        Assert.AreEqual(-8, social.ParseQualities(document).Qualities.Single().Sr6!.KarmaCost);
    }

    [TestMethod]
    public void Explicit_attribute_projection_stays_available_without_authorizing_native_skill_quality_fields()
    {
        var document = SkillQualityOutputDocument("", RulesetDefaults.Sr6);
        var root = XElement.Parse(document.Content);
        root.Add(XElement.Parse("""
            <attributes><attribute><name>BOD</name><base>2</base><karma>0</karma>
            <totalvalue>6</totalvalue><metatypemin>1</metatypemin><metatypemax>6</metatypemax>
            <metatypeaugmax>10</metatypeaugmax></attribute></attributes>
            """));
        document = document with { Content = root.ToString() };
        var service = new CharacterSectionService();
        var stats = new XmlCharacterStatsQueries(service);

        Assert.AreEqual(0, stats.ParseAttributes(document).Attributes.Single().KarmaValue);
        Assert.AreEqual(-1, stats.ParseAttributeDetails(document).Attributes.Single().UpgradeKarmaCost);
        Assert.AreEqual(4, service.ParseAttributes(document.Content).Attributes.Single().KarmaValue);
        Assert.IsNull(new XmlCharacterOverviewQueries(service).ParseSkills(document).Skills.Single().Sr6);
        Assert.IsNull(new XmlCharacterSocialNarrativeQueries(service).ParseQualities(document).Qualities.Single().Sr6);
    }

    [TestMethod]
    public void Skill_quality_adapters_fail_closed_when_bound_read_authority_is_unavailable()
    {
        var stringOnly = DispatchProxy.Create<ICharacterSectionService, Sr6OutputStringOnlySectionServiceProxy>();
        var document = SkillQualityOutputDocument("<gameedition>SR6</gameedition>", RulesetDefaults.Sr6);
        var overview = new XmlCharacterOverviewQueries(stringOnly);
        var social = new XmlCharacterSocialNarrativeQueries(stringOnly);
        var sections = new XmlCharacterSectionQueries(stringOnly);

        Assert.ThrowsExactly<InvalidOperationException>(() => overview.ParseSkills(document));
        Assert.ThrowsExactly<InvalidOperationException>(() => overview.ParseOverview(document));
        Assert.ThrowsExactly<InvalidOperationException>(() => social.ParseQualities(document));
        Assert.ThrowsExactly<InvalidOperationException>(() => sections.ParseSection("skills", document));
        Assert.ThrowsExactly<InvalidOperationException>(() => sections.ParseSection("qualities", document));
        Assert.AreEqual(0, ((Sr6OutputStringOnlySectionServiceProxy)(object)stringOnly).ReadCount);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("<gameedition>SR6</gameedition>")]
    public void Skill_quality_adapters_keep_unbound_string_service_behavior(string edition)
    {
        var stringOnly = DispatchProxy.Create<ICharacterSectionService, Sr6OutputStringOnlySectionServiceProxy>();
        var document = SkillQualityOutputDocument(edition, null);
        var expected = new CharacterSectionService();
        var overview = new XmlCharacterOverviewQueries(stringOnly);
        var social = new XmlCharacterSocialNarrativeQueries(stringOnly);

        Assert.AreEqual(JsonSerializer.Serialize(expected.ParseSkills(document.Content)), JsonSerializer.Serialize(overview.ParseSkills(document)));
        Assert.AreEqual(JsonSerializer.Serialize(expected.ParseOverview(document.Content)), JsonSerializer.Serialize(overview.ParseOverview(document)));
        Assert.AreEqual(JsonSerializer.Serialize(expected.ParseQualities(document.Content)), JsonSerializer.Serialize(social.ParseQualities(document)));
        Assert.AreEqual(3, ((Sr6OutputStringOnlySectionServiceProxy)(object)stringOnly).ReadCount);
    }

    // Exposes only the historical string interface, even though its delegate supports bound reads.
    public class Sr6OutputStringOnlySectionServiceProxy : DispatchProxy
    {
        private readonly CharacterSectionService _service = new();
        public int ReadCount { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ReadCount++;
            return targetMethod!.Invoke(_service, args);
        }
    }

    private static CharacterDocument SkillQualityOutputDocument(string edition, string? authority)
        => new($"""
            <character>{edition}<newskills><skills><skill><name>Athletics</name><base>2</base><karma>1</karma>
            </skill></skills></newskills><qualities><quality><name>Dependents</name><bp>-3</bp>
            <sr6karmacost>-8</sr6karmacost></quality></qualities></character>
            """) { ProjectionRulesetId = authority };

    private const string SkillQualityUnavailable = "Unavailable in this character's current projection.";

    private static XDocument SkillQualitySheet(Sr6WorkspaceCodec codec, WorkspacePayloadEnvelope envelope)
        => XDocument.Parse(CharacterSheetHtmlFormatter.Format(codec, envelope, codec.BuildExportBundle(envelope), "Saved runner"));

    private static XElement SkillQualitySheetRow(XDocument sheet, string section, string name)
        => sheet.Descendants("section").Single(item => item.Element("h2")?.Value == section)
            .Descendants("tr").Single(row => row.Element("th")?.Value == name);

    private static void AssertSkillQualitySheetField(XElement row, string label, string expected)
    {
        XElement term = row.Descendants("dt").Single(item => item.Value == label);
        Assert.AreEqual(expected, (term.NextNode as XElement)?.Value, $"{row.Element("th")?.Value}: {label}");
    }

    private static Sr6WorkspaceCodec SkillQualityCodec(bool rejectSr5Sources = true)
        => new(new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService(rejectSr5Sources ? new RejectSr5SourceResolver() : null)),
            new XmlCharacterMetadataCommands(new CharacterFileService()));

    private static WorkspacePayloadEnvelope SkillQualityEnvelope(string xml)
        => new(RulesetDefaults.Sr6, Sr6WorkspaceCodec.SchemaVersion, Sr6WorkspaceCodec.Sr6PayloadKind, xml);
}
