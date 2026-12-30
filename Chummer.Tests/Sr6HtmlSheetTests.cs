using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Sr4;
using Chummer.Rulesets.Sr5;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class Sr6HtmlSheetTests
{
    private const string Unavailable = "Unavailable in this character's current projection.";

    [TestMethod]
    [DataRow("adept", true, false)]
    [DataRow("magician", false, true)]
    public void Finalized_native_awakening_prints_saved_flags_without_legacy_pools(string talent, bool adept, bool magician)
    {
        XElement character = FinalizedCharacter(talent);
        Assert.AreEqual("true", character.Element("created")!.Value);
        Assert.AreEqual("finalized", character.Element("sr6creation")!.Attribute("stage")!.Value);
        string before = character.ToString();
        XDocument sheet = Render(character);
        XElement magic = Section(sheet, "Magic and resonance");

        AssertField(magic, "Magic enabled", "Yes");
        AssertField(magic, "Resonance enabled", "No");
        AssertField(magic, "Adept", adept ? "Yes" : "No");
        AssertField(magic, "Magician", magician ? "Yes" : "No");
        AssertField(magic, "Technomancer", "No");
        Assert.AreEqual(5, magic.Descendants("dt").Count());
        StringAssert.Contains(magic.Value, "Saved SR6 awakening flags");
        AssertNoLegacyLabels(sheet);
        Assert.AreEqual(before, character.ToString());
    }

    [TestMethod]
    public void Absent_saved_awakening_flags_remain_unknown_instead_of_defaulting_to_no()
    {
        XElement magic = Section(Render(NativeCharacter()), "Magic and resonance");
        CollectionAssert.AreEqual(Enumerable.Repeat(Unavailable, 5).ToArray(),
            magic.Descendants("dd").Select(value => value.Value).ToArray());
    }

    [TestMethod]
    public void Partial_native_drafts_preserve_explicit_saved_false_flags_without_legacy_magical_values()
    {
        XElement character = NativeCharacter(finalized: false);
        character.Add(new XElement("magenabled", false), new XElement("resenabled", true),
            new XElement("technomancer", true), new XElement("spelllimit", 90),
            new XElement("currentcounterspellingdice", 90), new XElement("traditiondrain", "legacy-drain"));
        XDocument sheet = Render(character);
        XElement magic = Section(sheet, "Magic and resonance");
        AssertField(magic, "Magic enabled", "No");
        AssertField(magic, "Resonance enabled", "Yes");
        AssertField(magic, "Adept", Unavailable);
        AssertField(magic, "Magician", Unavailable);
        AssertField(magic, "Technomancer", "Yes");
        Assert.AreEqual(5, magic.Descendants("dt").Count());
        Assert.IsFalse(magic.Value.Contains("legacy-drain", StringComparison.Ordinal));
        AssertNoLegacyLabels(sheet);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("empty")]
    [DataRow("malformed")]
    [DataRow("numeric")]
    [DataRow("nested")]
    [DataRow("duplicate")]
    [DataRow("namespaced")]
    [DataRow("namespaced-duplicate")]
    [DataRow("attributed")]
    public void Malformed_saved_awakening_flags_do_not_become_false_or_hide_independent_facts(string mutation)
    {
        XElement character = NativeCharacter();
        var flag = new XElement("magenabled", true);
        character.Add(flag, new XElement("resenabled", false), new XElement("adept", true),
            new XElement("magician", false), new XElement("technomancer", false));
        switch (mutation)
        {
            case "missing": flag.Remove(); break;
            case "empty": flag.Value = ""; break;
            case "malformed": flag.Value = "unknown"; break;
            case "numeric": flag.Value = "1"; break;
            case "nested": flag.ReplaceNodes(new XElement("value", true)); break;
            case "duplicate": character.Add(new XElement("magenabled", false)); break;
            case "namespaced": flag.Name = XName.Get("magenabled", "urn:untrusted"); break;
            case "namespaced-duplicate": character.Add(new XElement(XName.Get("magenabled", "urn:untrusted"), false)); break;
            case "attributed": flag.SetAttributeValue("unknown", "true"); break;
            default: Assert.Fail("Unknown fixture fault."); break;
        }
        string before = character.ToString();
        XElement magic = Section(Render(character), "Magic and resonance");
        AssertField(magic, "Magic enabled", Unavailable);
        AssertField(magic, "Resonance enabled", "No");
        AssertField(magic, "Adept", "Yes");
        AssertField(magic, "Magician", "No");
        AssertField(magic, "Technomancer", "No");
        Assert.AreEqual(before, character.ToString());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Native_passive_values_reach_the_printable_sheet_without_legacy_totals(bool finalized)
    {
        XElement root = NativeCharacter(finalized);
        string before = root.ToString();
        XDocument sheet = Render(root);

        CollectionAssert.AreEqual(new[] { "Body", "4", "2", "6" }, AttributeCells(sheet, "Body"));
        CollectionAssert.AreEqual(new[] { "Magic", "0", "0", "0" }, AttributeCells(sheet, "Magic"));
        XElement derived = Section(sheet, "Derived statistics");
        AssertField(derived, "Physical track", "11");
        AssertField(derived, "Stun track", "9");
        AssertField(derived, "Overflow capacity (boxes)", "12");
        AssertField(derived, "Physical damage (filled boxes)", Unavailable);
        AssertField(derived, "Stun damage (filled boxes)", Unavailable);
        AssertField(derived, "Overflow damage (boxes)", Unavailable);
        AssertField(derived, "Available Edge", Unavailable);
        AssertField(derived, "Initiative base", "7");
        AssertField(derived, "Initiative dice (D6)", "1");
        AssertField(derived, "Unarmored Defense Rating", "6");
        AssertField(derived, "Defense dice pool", "8");
        AssertField(derived, "Unarmed Attack Rating", "9");
        AssertField(derived, "Essence", Unavailable);
        AssertNoLegacyLabels(sheet);
        Assert.AreEqual(before, root.ToString());
    }

    [TestMethod]
    [DataRow(true, 7)]
    [DataRow(false, 7)]
    [DataRow(true, 0)]
    [DataRow(false, 0)]
    public void Persisted_play_counters_print_damage_separately_from_capacity_and_available_edge_from_natural(bool finalized, int availableEdge)
    {
        XElement root = NativeCharacter(finalized);
        root.SetElementValue("physicalcmfilled", 11);
        root.SetElementValue("stuncmfilled", 3);
        root.SetElementValue("physicalcmoverflow", 2);
        root.SetElementValue("sr6availableedge", availableEdge);
        root.SetElementValue("edgeused", 99);
        string before = root.ToString();

        XDocument sheet = Render(root);
        XElement derived = Section(sheet, "Derived statistics");
        AssertField(derived, "Physical track", "11");
        AssertField(derived, "Physical damage (filled boxes)", "11");
        AssertField(derived, "Stun track", "9");
        AssertField(derived, "Stun damage (filled boxes)", "3");
        AssertField(derived, "Overflow capacity (boxes)", "12");
        AssertField(derived, "Overflow damage (boxes)", "2");
        AssertField(derived, "Available Edge", availableEdge.ToString(System.Globalization.CultureInfo.InvariantCulture));
        CollectionAssert.AreEqual(new[] { "Edge", "3", "0", "3" }, AttributeCells(sheet, "Edge"));
        Assert.AreEqual(before, root.ToString());
    }

    [TestMethod]
    public void Explicitly_zero_play_counters_print_zero_instead_of_unknown_or_natural_edge()
    {
        XElement root = NativeCharacter();
        foreach (string name in new[] { "physicalcmfilled", "stuncmfilled", "physicalcmoverflow", "sr6availableedge" })
            root.SetElementValue(name, 0);
        XElement derived = Section(Render(root), "Derived statistics");
        AssertField(derived, "Physical damage (filled boxes)", "0");
        AssertField(derived, "Stun damage (filled boxes)", "0");
        AssertField(derived, "Overflow damage (boxes)", "0");
        AssertField(derived, "Available Edge", "0");
    }

    [TestMethod]
    [DataRow("negative")]
    [DataRow("duplicate")]
    [DataRow("nested")]
    [DataRow("attribute")]
    [DataRow("namespaced")]
    [DataRow("too-large")]
    public void Malformed_play_counters_print_unknown_without_falling_back_to_capacity_or_natural_edge(string mutation)
    {
        XElement root = NativeCharacter();
        foreach (string name in new[] { "physicalcmfilled", "stuncmfilled", "physicalcmoverflow", "sr6availableedge" })
        {
            XElement counter = new(name, 1);
            root.Add(counter);
            switch (mutation)
            {
                case "negative": counter.Value = "-1"; break;
                case "duplicate": root.Add(new XElement(counter)); break;
                case "nested": counter.ReplaceNodes(new XElement("value", 1)); break;
                case "attribute": counter.SetAttributeValue("trusted", "true"); break;
                case "namespaced": counter.Name = XName.Get(name, "untrusted"); break;
                case "too-large": counter.Value = name == "sr6availableedge" ? "8" : "2147483648"; break;
            }
        }
        XDocument sheet = Render(root);
        XElement derived = Section(sheet, "Derived statistics");
        AssertField(derived, "Physical damage (filled boxes)", Unavailable);
        AssertField(derived, "Stun damage (filled boxes)", Unavailable);
        AssertField(derived, "Overflow damage (boxes)", Unavailable);
        AssertField(derived, "Available Edge", Unavailable);
        AssertField(derived, "Physical track", "11");
        AssertField(derived, "Overflow capacity (boxes)", "12");
        CollectionAssert.AreEqual(new[] { "Edge", "3", "0", "3" }, AttributeCells(sheet, "Edge"));
    }

    [TestMethod]
    public void Partial_native_values_are_independent_and_never_reconstructed_from_legacy_rows()
    {
        XElement root = NativeCharacter();
        XElement projection = root.Element("sr6creation")!;
        projection.Element("passiveattributes")!.Elements("attribute")
            .Single(a => (string?)a.Attribute("id") == "Body").Element("bonus")!.Value = "unknown";
        projection.Element("derived")!.Elements("stat")
            .Single(s => (string?)s.Attribute("id") == "initiative-dice").Remove();
        XElement defense = projection.Element("derived")!.Elements("stat")
            .Single(s => (string?)s.Attribute("id") == "defense-dice-pool");
        defense.AddAfterSelf(new XElement(defense));

        XDocument sheet = Render(root);
        CollectionAssert.AreEqual(new[] { "Body", "4", Unavailable, Unavailable }, AttributeCells(sheet, "Body"));
        XElement derived = Section(sheet, "Derived statistics");
        AssertField(derived, "Initiative base", "7");
        AssertField(derived, "Initiative dice (D6)", Unavailable);
        AssertField(derived, "Defense dice pool", Unavailable);
        AssertField(derived, "Physical track", "11");
        AssertField(derived, "Unarmored Defense Rating", "6");
        AssertNoLegacyLabels(sheet);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("duplicate")]
    [DataRow("wrong-stage")]
    public void Unavailable_native_projection_is_printed_as_unknown_even_with_legacy_values(string mutation)
    {
        XElement root = NativeCharacter();
        XElement projection = root.Element("sr6creation")!;
        if (mutation == "missing") projection.Remove();
        else if (mutation == "duplicate") root.Add(new XElement(projection));
        else projection.SetAttributeValue("stage", "materialized-draft");

        XDocument sheet = Render(root);
        Assert.IsTrue(Section(sheet, "Attributes").Value.Contains(Unavailable, StringComparison.Ordinal));
        XElement derived = Section(sheet, "Derived statistics");
        AssertField(derived, "Physical track", Unavailable);
        AssertField(derived, "Overflow capacity (boxes)", Unavailable);
        AssertField(derived, "Unarmored Defense Rating", Unavailable);
        AssertField(derived, "Initiative base", Unavailable);
        AssertField(derived, "Physical damage (filled boxes)", Unavailable);
        AssertField(derived, "Stun damage (filled boxes)", Unavailable);
        AssertField(derived, "Overflow damage (boxes)", Unavailable);
        AssertField(derived, "Available Edge", Unavailable);
        AssertNoLegacyLabels(sheet);
    }

    [TestMethod]
    public void Native_skills_languages_and_quality_costs_keep_zero_signed_and_partial_values()
    {
        XDocument sheet = Render(NativeCharacter());
        XElement active = Item(sheet, "Skills and ratings", "Athletics");
        AssertField(active, "Rating", "4");
        AssertField(active, "Dice pool", Unavailable);
        AssertField(active, "Specialization", "Climbing");
        AssertField(active, "Specialization dice bonus", "2");
        XElement exotic = Item(sheet, "Skills and ratings", "Exotic Weapons");
        AssertField(exotic, "Rating", "0");
        AssertField(exotic, "Specialization dice bonus", "0");
        AssertField(Item(sheet, "Skills and ratings", "German"), "Language level", "Native");
        XElement language = Item(sheet, "Skills and ratings", "English");
        AssertField(language, "Language level", "basic");
        AssertField(language, "Comprehension bonus", "0");
        AssertField(Item(sheet, "Skills and ratings", "History"), "Rating", "Unrated");
        XElement partial = Item(sheet, "Skills and ratings", "Partial skill");
        AssertField(partial, "Rating", Unavailable);
        AssertField(partial, "Specialization dice bonus", Unavailable);
        AssertField(Item(sheet, "Skills and ratings", "Unknown skill"), "Rating", Unavailable);

        XElement quality = Item(sheet, "Qualities", "Rated quality");
        AssertField(quality, "Karma cost (positive spends, negative grants)", "+6");
        AssertField(quality, "Rating", "3");
        AssertField(quality, "Innate rating", "1");
        AssertField(quality, "Purchased rating", "2");
        AssertField(quality, "Quality ID", "quality-rated");
        AssertField(quality, "Family ID", "family-rated");
        AssertField(Item(sheet, "Qualities", "Negative quality"), "Karma cost (positive spends, negative grants)", "-4");
        AssertField(Item(sheet, "Qualities", "Free quality"), "Karma cost (positive spends, negative grants)", "0");
        XElement unknown = Item(sheet, "Qualities", "Partial quality");
        AssertField(unknown, "Karma cost (positive spends, negative grants)", Unavailable);
        AssertField(unknown, "Rating", "2");
        AssertField(unknown, "Innate rating", Unavailable);
        AssertField(unknown, "Purchased rating", Unavailable);
        AssertField(Item(sheet, "Qualities", "Unknown quality"), "Rating", Unavailable);
        AssertNoLegacyLabels(sheet);
    }

    [TestMethod]
    public void Native_equipment_keeps_attack_profiles_ranges_payloads_and_armor_bonuses_distinct()
    {
        XDocument sheet = Render(NativeCharacter());
        XElement weapon = Item(sheet, "Weapons", "Saved weapon");
        AssertField(weapon, "Attack profile", "primary");
        AssertField(weapon, "Attack profile", "payload");
        AssertField(weapon, "Base damage", "4");
        AssertField(weapon, "Base damage", Unavailable);
        AssertField(weapon, "Damage kind", "payload");
        AssertField(weapon, "Payload kind", "toxin");
        AssertField(weapon, "Close Attack Rating (base)", "0");
        AssertField(weapon, "Near Attack Rating (base)", "11");
        AssertField(weapon, "Medium Attack Rating (base)", "7");
        AssertField(weapon, "Far Attack Rating (base)", "1");
        AssertField(weapon, "Extreme Attack Rating (base)", "Not available");
        AssertField(weapon, "Attribute added to Attack Rating", "Strength");
        AssertField(weapon, "Fire modes", "SA, BF");
        AssertField(weapon, "Magazine capacity", "10");
        AssertField(weapon, "Magazine feed", "clip");
        AssertField(weapon, "Ammunition included", "No");
        AssertField(weapon, "Included accessories", "smartgun");
        AssertField(weapon, "Minimum carry Strength", "5");
        AssertField(weapon, "Trait value", "-1");
        AssertField(weapon, "Maximum range (m)", "50");
        XElement armor = Item(sheet, "Armor", "Saved armor");
        AssertField(armor, "Defense Rating bonus", "3");
        AssertField(armor, "Modification capacity", "7");
        AssertField(armor, "Trait", "armor-does-not-stack");
        AssertField(armor, "Trait value", "Not specified");
        AssertField(Section(sheet, "Derived statistics"), "Unarmored Defense Rating", "6");
        Assert.IsFalse(weapon.Descendants("dt").Any(d => d.Value == "Equipped"));
        Assert.IsFalse(armor.Descendants("dt").Any(d => d.Value == "Equipped"));
        AssertNoLegacyLabels(sheet);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Missing_or_malformed_equipment_profiles_keep_names_and_notes_without_sr5_statistics(bool malformed)
    {
        XElement root = NativeCharacter();
        foreach (XElement profile in root.Descendants("sr6equipmentprofile").ToArray())
        {
            if (malformed) profile.SetAttributeValue("schema", "unknown");
            else profile.Remove();
        }
        XDocument sheet = Render(root);
        XElement weapon = Item(sheet, "Weapons", "Saved weapon");
        AssertField(weapon, "SR6 weapon statistics", Unavailable);
        Assert.IsTrue(weapon.Value.Contains("Weapon notes", StringComparison.Ordinal));
        AssertField(Item(sheet, "Armor", "Saved armor"), "SR6 armor statistics", Unavailable);
        AssertNoLegacyLabels(sheet);
    }

    [TestMethod]
    public void Native_text_is_escaped_in_titles_names_notes_and_typed_details()
    {
        const string text = "<img src=x onerror=alert('sheet')> & \"quoted\"";
        XElement root = NativeCharacter();
        root.Element("name")!.Value = text;
        XElement skill = root.Element("newskills")!.Element("skills")!.Elements("skill").First();
        skill.Element("name")!.Value = text;
        skill.Element("specs")!.Element("spec")!.Element("name")!.Value = text;
        XElement weapon = root.Element("weapons")!.Element("weapon")!;
        weapon.Element("notes")!.Value = text;
        weapon.Element("source")!.Value = text;
        root.Element("qualities")!.Elements("quality").First().Element("sr6family")!.Value = text;

        string html = RenderHtml(root, title: text);
        Assert.IsFalse(html.Contains("<img", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("<script", StringComparison.Ordinal));
        XDocument sheet = XDocument.Parse(html);
        Assert.AreEqual(text, sheet.Root!.Element("head")!.Element("title")!.Value);
        Assert.AreEqual(text, sheet.Root.Element("body")!.Element("h1")!.Value);
        AssertField(Item(sheet, "Skills and ratings", text), "Specialization", text);
        AssertField(Item(sheet, "Weapons", "Saved weapon"), "Source", text);
        Assert.AreEqual(text, Item(sheet, "Weapons", "Saved weapon").Elements("td").Last().Value);
        AssertField(Item(sheet, "Qualities", "Rated quality"), "Family ID", text);
    }

    [TestMethod]
    [DataRow("sr4")]
    [DataRow("sr5")]
    public void Legacy_editions_keep_their_existing_labels_and_ignore_native_sr6_fields(string edition)
    {
        XElement root = NativeCharacter();
        root.Element("gameedition")!.Value = edition.ToUpperInvariant();
        root.Add(new XElement("magenabled", true), new XElement("adept", true),
            new XElement("spelllimit", 6), new XElement("currentcounterspellingdice", 3),
            new XElement("indirectdefenseresist", 90));
        XDocument sheet = XDocument.Parse(RenderHtml(root, edition));
        XElement magic = Section(sheet, "Magic and resonance");
        AssertField(magic, "Magic enabled", "Yes");
        AssertField(magic, "Adept", "Yes");
        AssertField(magic, "Spell limit", "6");
        AssertField(magic, "Counterspelling dice", "3");
        XElement spellDefense = Item(sheet, "Spell defense", "Indirect Dodge");
        AssertField(spellDefense, "Base", "90");
        AssertField(spellDefense, "Counterspelling", "3");
        AssertField(spellDefense, "Total", "93");
        XElement weapon = Item(sheet, "Weapons", "Saved weapon");
        AssertField(weapon, "AP", "legacy-ap");
        AssertField(weapon, "Accuracy", "legacy-accuracy");
        AssertField(Item(sheet, "Armor", "Saved armor"), "Armor", "legacy-armor");
        AssertField(Item(sheet, "Qualities", "Rated quality"), "BP", "91");
        AssertField(Item(sheet, "Skills and ratings", "Athletics"), "Base rating", "3");
        AssertField(Item(sheet, "Skills and ratings", "Athletics"), "Karma rating", "1");
        string[] labels = sheet.Descendants("dt").Select(e => e.Value).ToArray();
        foreach (string label in new[] { "Defense Rating bonus", "Close Attack Rating (base)", "Language level",
                     "Karma cost (positive spends, negative grants)", "Unarmored Defense Rating", "Overflow capacity (boxes)" })
            CollectionAssert.DoesNotContain(labels, label);
    }

    private static XDocument Render(XElement root) => XDocument.Parse(RenderHtml(root));

    private static XElement FinalizedCharacter(string talent)
    {
        string directory = Path.Combine(Path.GetTempPath(), "chummer-sr6-sheet-" + Guid.NewGuid().ToString("N"));
        try
        {
            var owner = new LocalOwnerContextAccessor();
            var stamp = owner.Capture();
            var store = new FileWorkspaceStore(directory);
            var files = new XmlCharacterFileQueries(new CharacterFileService());
            var codec = new Sr6WorkspaceCodec(files, new XmlCharacterSectionQueries(new CharacterSectionService()),
                new XmlCharacterMetadataCommands(new CharacterFileService()));
            var bootstrap = new CharacterCreationBootstrapService(store, new RulesetWorkspaceCodecResolver([codec]),
                files, new RejectLegacySources(), rulesetBootstrapProviders: [new Sr6CharacterCreationBootstrapProvider()]);
            const string method = Sr6CharacterCreationBuildMethods.Priority;
            Assert.IsTrue(Sr6CharacterCreationBootstrapProfiles.TryResolveCanonicalSettingsProfileId(method, out var profile));
            var created = new OwnerBoundCharacterCreationBootstrapService(bootstrap, owner).Create(stamp,
                new(CharacterCreationBootstrapSchemas.RequestV1, CharacterCreationBootstrapStages.AwaitingFoundationSelection,
                    RulesetDefaults.Sr6, "SR6 sheet runner", "Sheet", method, profile));
            Assert.IsNotNull(created.Value, string.Join(",", created.Blockers));
            var id = created.Value.WorkspaceId;
            var service = new Sr6CreationFoundationService(store, owner);
            var selection = new Sr6CreationFoundationSelection("dwarf", talent,
            [
                new(CharacterCreationPriorityCategoryIds.Heritage, "B"), new(CharacterCreationPriorityCategoryIds.Talent, "A"),
                new(CharacterCreationPriorityCategoryIds.Attributes, "C"), new(CharacterCreationPriorityCategoryIds.Skills, "D"),
                new(CharacterCreationPriorityCategoryIds.Resources, "E")
            ])
            {
                Attributes = new(Sr6CreationAttributeIds.Ordered.Select(attribute =>
                    new Sr6CreationAttributeSpend(attribute, 0, attribute == "Magic" ? 2 : 0)).ToArray()),
                Skills = new([]), Karma = new([], [], 0), Knowledge = new("German", [], []),
                Contacts = new([]), Gear = new([]), Lifestyle = new("street", 1), TalentAllocation = new(0),
                Spells = talent == "magician" ? new(["spell-decrease-attribute"]) : null,
                Tradition = talent == "magician" ? new("shinto") : null,
                AdeptPowers = talent == "adept" ? new([new("adrenaline-boost", 2)]) : null
            };
            var preview = service.Preview(stamp, service.Load(stamp, id).Value!.Binding, selection);
            Assert.IsNotNull(preview.Value, string.Join(",", preview.Blockers));
            var confirmed = service.Confirm(stamp, new(preview.Value.Binding, preview.Value.Selection,
                preview.Value.PreviewDigest, Guid.NewGuid(), true));
            Assert.IsNotNull(confirmed.Value, string.Join(",", confirmed.Blockers));
            var review = service.ReviewFinalization(stamp, service.Load(stamp, id).Value!.Binding);
            Assert.IsNotNull(review.Value, string.Join(",", review.Blockers));
            Assert.IsTrue(review.Value.CanFinalize, string.Join(",", review.Value.Blockers));
            var finalized = service.ConfirmFinalization(stamp,
                new(review.Value.Binding, review.Value.ReviewDigest, Guid.NewGuid(), true, true));
            Assert.IsNotNull(finalized.Value, string.Join(",", finalized.Blockers));
            // Read the persisted finalized character through a cold store before formatting it.
            return XElement.Parse(new FileWorkspaceStore(directory).Get(id).Value!.Document.Content);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class RejectLegacySources : ICharacterSourceDataResolver
    {
        public ICharacterSourceDataContext? TryCreateContext(string characterXml)
            => throw new AssertFailedException("SR6 sheets must not consult SR5 sources.");
    }

    private static string RenderHtml(XElement root, string edition = "sr6", string title = "Native sheet")
    {
        var files = new XmlCharacterFileQueries(new CharacterFileService());
        var sections = new XmlCharacterSectionQueries(new CharacterSectionService());
        var metadata = new XmlCharacterMetadataCommands(new CharacterFileService());
        IRulesetWorkspaceCodec codec = edition switch
        {
            "sr4" => new Sr4WorkspaceCodec(files, sections, metadata),
            "sr5" => new Sr5WorkspaceCodec(files, sections, metadata),
            _ => new Sr6WorkspaceCodec(files, sections, metadata)
        };
        var envelope = new WorkspacePayloadEnvelope(edition, codec.SchemaVersion, codec.PayloadKind,
            root.ToString(SaveOptions.DisableFormatting));
        string before = envelope.Payload;
        var bundle = codec.BuildExportBundle(envelope);
        string html = CharacterSheetHtmlFormatter.Format(codec, envelope, bundle, title);
        Assert.AreEqual(before, envelope.Payload);
        return html;
    }

    private static XElement Section(XDocument sheet, string heading)
        => sheet.Descendants("section").Single(s => s.Element("h2")?.Value == heading);

    private static XElement Item(XDocument sheet, string heading, string name)
        => Section(sheet, heading).Descendants("tr").Single(r => r.Element("th")?.Value == name);

    private static string[] AttributeCells(XDocument sheet, string name)
        => Section(sheet, "Attributes").Descendants("tr").Single(r => r.Element("td")?.Value == name)
            .Elements("td").Select(c => c.Value).ToArray();

    private static void AssertField(XElement scope, string label, string value)
        => Assert.IsTrue(scope.Descendants("dt").Where(dt => dt.Value == label)
            .Any(dt => dt.NextNode is XElement dd && dd.Name == "dd" && dd.Value == value),
            $"Expected {label}: {value} in {scope}");

    private static void AssertNoLegacyLabels(XDocument sheet)
    {
        string[] labels = sheet.Descendants("dt").Select(e => e.Value).ToArray();
        foreach (string label in new[] { "AP", "Accuracy", "BP", "Base rating", "Karma rating", "Physical limit",
                     "Mental limit", "Social limit", "Street cred", "Notoriety", "Public awareness", "Spell limit", "Complex form limit" })
            CollectionAssert.DoesNotContain(labels, label);
        Assert.IsFalse(sheet.Descendants("h2").Any(h => h.Value == "Limit modifiers"));
    }

    private static XElement NativeCharacter(bool finalized = true)
    {
        XElement root = XElement.Parse("""
            <character><name>Native runner</name><gameedition>SR6</gameedition><created>true</created>
              <karma>8</karma><nuyen>1200</nuyen><totaless>99</totaless><physicalcm>99</physicalcm>
              <attributes><attribute><name>BOD</name><base>99</base><karma>99</karma><totalvalue>99</totalvalue></attribute></attributes>
              <sr6creation stage="finalized"><passiveattributes>
                <attribute id="Body"><natural>4</natural><bonus>2</bonus><effective>6</effective></attribute>
                <attribute id="Magic"><natural>0</natural><bonus>0</bonus><effective>0</effective></attribute>
                <attribute id="Edge"><natural>3</natural><bonus>0</bonus><effective>3</effective></attribute>
              </passiveattributes><derived>
                <stat id="physical-monitor"><value>11</value></stat><stat id="stun-monitor"><value>9</value></stat>
                <stat id="overflow"><value>12</value></stat><stat id="initiative-base"><value>7</value></stat>
                <stat id="initiative-dice"><value>1</value></stat><stat id="unarmored-defense-rating"><value>6</value></stat>
                <stat id="defense-dice-pool"><value>8</value></stat><stat id="unarmed-attack-rating"><value>9</value></stat>
              </derived></sr6creation>
              <newskills><skills>
                <skill><name>Athletics</name><base>3</base><karma>1</karma><specs><spec><name>Climbing</name><sr6dicebonus>2</sr6dicebonus></spec></specs></skill>
                <skill><name>Exotic Weapons</name><base>0</base><karma>0</karma><specs><spec><name>Whip</name><sr6dicebonus>0</sr6dicebonus></spec></specs></skill>
                <skill><name>Partial skill</name><base>8</base><specs><spec><name>Subject</name></spec></specs></skill>
                <skill><name>Unknown skill</name></skill>
              </skills><knoskills>
                <skill><name>German</name><isknowledge>true</isknowledge><base>9</base><karma>8</karma><sr6level>Native</sr6level></skill>
                <skill><name>English</name><isknowledge>true</isknowledge><sr6level>basic</sr6level><sr6comprehensionbonus>0</sr6comprehensionbonus></skill>
                <skill><name>History</name><isknowledge>true</isknowledge><sr6unrated>true</sr6unrated></skill>
              </knoskills></newskills>
              <qualities>
                <quality><name>Rated quality</name><bp>91</bp><sr6id>quality-rated</sr6id><sr6family>family-rated</sr6family><sr6karmacost>6</sr6karmacost><sr6rating total="3" innate="1" purchased="2"/></quality>
                <quality><name>Negative quality</name><bp>92</bp><sr6karmacost>-4</sr6karmacost></quality>
                <quality><name>Free quality</name><sr6karmacost>0</sr6karmacost></quality>
                <quality><name>Partial quality</name><bp>93</bp><sr6rating total="2"/></quality>
                <quality><name>Unknown quality</name><bp>94</bp></quality>
              </qualities>
              <weapons><weapon><name>Saved weapon</name><damage>legacy-damage</damage><ap>legacy-ap</ap>
                <accuracy>legacy-accuracy</accuracy><source>Saved source</source><notes>Weapon notes</notes></weapon></weapons>
              <armors><armor><name>Saved armor</name><armor>legacy-armor</armor></armor></armors>
            </character>
            """);
        XElement weaponProfile = XElement.Parse($"""
            <sr6equipmentprofile schema="chummer.sr6.equipment-profile.v1">
              <sourcesha256>{new string('a', 64)}</sourcesha256><sources><anchor>sr6_core_de_2024:p256</anchor></sources>
              <weapon scope="catalog-statistics"><ammunitionincluded>false</ammunitionincluded><minimumcarrystrength>5</minimumcarrystrength>
                <includedaccessories><accessory id="smartgun"/></includedaccessories>
                <attack id="primary" source="sr6_core_de_2024:p256"><skill>Firearms</skill>
                  <damage kind="physical" electrical="false" base="4"/>
                  <attackratings addattribute="Strength"><range id="close" available="true" base="0"/>
                    <range id="near" available="true" base="11"/><range id="medium" available="true" base="7"/>
                    <range id="far" available="true" base="1"/><range id="extreme" available="false"/></attackratings>
                  <firemodes><mode>SA</mode><mode>BF</mode></firemodes>
                  <magazineoptions><magazine capacity="10" feed="clip"/></magazineoptions><maximumrangemeters>50</maximumrangemeters>
                </attack>
              </weapon><traits><trait id="concealability" value="-1" source="sr6_core_de_2024:p256"/></traits>
            </sr6equipmentprofile>
            """);
        XElement payloadAttack = new(weaponProfile.Element("weapon")!.Element("attack")!);
        payloadAttack.SetAttributeValue("id", "payload");
        payloadAttack.Element("damage")!.ReplaceWith(new XElement("damage", new XAttribute("kind", "payload"),
            new XAttribute("electrical", "false"), new XAttribute("payload", "toxin")));
        weaponProfile.Element("weapon")!.Add(payloadAttack);
        root.Element("weapons")!.Element("weapon")!.Add(weaponProfile);
        root.Element("armors")!.Element("armor")!.Add(XElement.Parse($"""
            <sr6equipmentprofile schema="chummer.sr6.equipment-profile.v1">
              <sourcesha256>{new string('b', 64)}</sourcesha256><sources><anchor>sr6_core_de_2024:p266</anchor></sources>
              <armor><defenseratingbonus>3</defenseratingbonus><modificationcapacity>7</modificationcapacity></armor>
              <traits><trait id="armor-does-not-stack" source="sr6_core_de_2024:p266"/></traits>
            </sr6equipmentprofile>
            """));
        if (!finalized)
        {
            root.Element("created")!.Value = "false";
            XElement projection = root.Element("sr6creation")!;
            projection.Name = "sr6creationprojection";
            projection.SetAttributeValue("stage", "materialized-draft");
        }
        return root;
    }
}
