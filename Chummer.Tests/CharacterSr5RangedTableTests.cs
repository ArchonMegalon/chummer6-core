using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterSr5RangedTableTests
{
    private static readonly Guid First = Guid.Parse("d5d3c7c8-65dc-4a19-8efb-e39f2d4eb633");
    private static readonly Guid Second = Guid.Parse("c5bf18e6-cf9d-4c79-8fb1-779ef46f152d");
    private static CharacterSr5RangedAttackChoice Ordinary => new("SA", "short", "", true, true, true);

    [TestMethod]
    public void Printed_runner_uses_remaining_Edge_without_changing_the_attribute_or_wire_projection()
    {
        using var fixture = new Fixture();
        var unspent = fixture.Read();
        Assert.IsNull(unspent.UnavailableReason);
        int total = unspent.Attributes.Single(a => a.Name == "EDG").Total;
        Assert.IsTrue(total > 1);
        Assert.AreEqual(total, unspent.AvailableEdge);
        fixture.Character.Add(new XElement("edgeused", 1));
        var sheet = fixture.Read();
        Assert.IsNull(sheet.UnavailableReason);
        Assert.AreEqual(total, sheet.Attributes.Single(a => a.Name == "EDG").Total);
        Assert.AreEqual(total - 1, sheet.AvailableEdge);
        Assert.AreEqual(JsonSerializer.Serialize(sheet with { AvailableEdge = null }), JsonSerializer.Serialize(sheet));

        string xml = fixture.Xml;
        var payload = new WorkspacePayloadEnvelope("sr5", Sr5WorkspaceCodec.SchemaVersion, Sr5WorkspaceCodec.Sr5PayloadKind, xml);
        var observation = new WorkspaceStoredDocument(new CharacterWorkspaceId("print-edge"), new WorkspaceDocument(payload),
            ContentRevision: 3, SavedRevision: 3, LastUpdatedUtc: DateTimeOffset.UnixEpoch);
        var queries = new XmlCharacterSectionQueries(new CharacterSectionService(fixture.Resolver));
        var summary = new CharacterFileSummary("Runner", "", "Human", "Karma", "", "", 0, 0, true);
        var receipt = WorkspaceService.BuildCurrentPrintReceipt(observation.Id, observation, summary, queries);
        string html = Encoding.UTF8.GetString(Convert.FromBase64String(receipt.ContentBase64));
        StringAssert.Contains(html, $"<dt>Edge available</dt><dd class=\"text\">{total - 1}</dd>");
        Assert.AreEqual(xml, observation.Document.Content);
    }

    [TestMethod]
    public void Sheet_distinguishes_empty_Edge_from_an_invalid_or_ambiguous_spend()
    {
        using var fixture = new Fixture();
        int total = fixture.Read().Attributes.Single(a => a.Name == "EDG").Total;
        fixture.Character.Add(new XElement("edgeused", total));
        Assert.AreEqual(0, fixture.Read().AvailableEdge);
        foreach (string used in new[] { "-1", "999", "unknown", "2147483648" })
        {
            fixture.Character.SetElementValue("edgeused", used);
            var sheet = fixture.Read();
            Assert.IsNull(sheet.UnavailableReason, used);
            Assert.IsNull(sheet.AvailableEdge, used);
        }
        fixture.Character.SetElementValue("edgeused", 0);
        fixture.Character.Add(new XElement("edgeused", 1));
        Assert.IsNull(fixture.Read().AvailableEdge);
    }

    [TestMethod]
    public void Ranged_skill_lookup_reads_materialized_rows_once_for_multiple_weapons()
    {
        using var fixture = new Fixture();
        fixture.UseCanonicalLoadout();
        fixture.Weapon(Second).SetElementValue("equipped", true);
        var (owners, sheet) = fixture.ReadRangedOwners();
        var skills = new CountedRangedSkills(sheet.Skills);

        var actual = owners.RangedWeaponTests(skills, 0);

        Assert.AreEqual(sheet.Skills.Count, skills.Reads,
            "Two weapons sharing a skill must not each traverse the materialized skill rows.");
        Assert.HasCount(2, actual!);
        Assert.IsTrue(actual!.All(weapon => weapon.UnavailableReason is null));
        Assert.AreEqual(JsonSerializer.Serialize(sheet.RangedWeaponTests), JsonSerializer.Serialize(actual));
    }

    [TestMethod]
    public void Ranged_skill_lookup_keeps_exact_unique_usable_rows_and_rebuilds_each_call()
    {
        using var fixture = new Fixture();
        fixture.UseCanonicalLoadout();
        fixture.Weapon(Second).SetElementValue("equipped", true);
        var (owners, sheet) = fixture.ReadRangedOwners();
        var pistol = sheet.Skills.Single(skill => skill.Name == "Pistols");
        var skills = sheet.Skills.ToList();
        string expected = JsonSerializer.Serialize(sheet.RangedWeaponTests);

        // Case variants and an unrelated unnamed row cannot shadow an exact match.
        skills.Add(pistol with { Name = "pistols" });
        skills.Add(pistol with { Name = null! });
        Assert.AreEqual(expected, JsonSerializer.Serialize(owners.RangedWeaponTests(skills, 0)));

        // Even an unusable second row makes the exact name ambiguous. The same
        // list and owner graph are reused so a previous call cannot hide changes.
        skills.Add(pistol with { Guid = Second.ToString("D"), EffectiveRating = 0 });
        Refuses(skills);
        skills.RemoveAt(skills.Count - 1);
        Assert.AreEqual(expected, JsonSerializer.Serialize(owners.RangedWeaponTests(skills, 0)));
        skills.Add(pistol);
        Refuses(skills);
        skills.RemoveAll(skill => skill.Name == "Pistols");
        Refuses(skills);

        foreach (var unusable in new[]
        {
            pistol with { EffectiveRating = 0 },
            pistol with { DicePool = null },
            pistol with { UnavailableReason = "unavailable source" },
            pistol with { Guid = Second.ToString("D") }
        })
        {
            skills.Add(unusable);
            Refuses(skills);
            skills.RemoveAt(skills.Count - 1);
        }
        skills.Add(pistol);
        Assert.AreEqual(expected, JsonSerializer.Serialize(owners.RangedWeaponTests(skills, 0)));

        void Refuses(IReadOnlyList<CharacterSheetSkillValue> rows)
        {
            var actual = owners.RangedWeaponTests(rows, 0);
            Assert.HasCount(2, actual!);
            foreach (var weapon in actual!)
            {
                Assert.AreEqual("A unique current trained source-governed skill is required; defaulting is unsupported.",
                    weapon.UnavailableReason);
                Assert.IsNull(weapon.UnpenalizedDicePool);
            }
        }
    }

    private sealed class CountedRangedSkills(IReadOnlyList<CharacterSheetSkillValue> rows)
        : IReadOnlyList<CharacterSheetSkillValue>
    {
        internal int Reads { get; private set; }
        public int Count => rows.Count;
        public CharacterSheetSkillValue this[int index]
        {
            get { Reads++; return rows[index]; }
        }
        public IEnumerator<CharacterSheetSkillValue> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [TestMethod]
    public void Real_colt_source_and_two_owned_instances_require_explicit_selection()
    {
        using var fixture = new Fixture();
        var sheet = fixture.Read();
        Assert.IsTrue(sheet.UnavailableReason is null, sheet.UnavailableReason);
        Assert.AreEqual(2, sheet.RangedWeaponTests!.Count);
        var attack = CharacterSr5TableDiceProjection.Project("sr5", sheet, First, Ordinary).WeaponAttack;
        Assert.IsTrue(attack.CanRoll, attack.UnavailableReason);
        Assert.AreEqual(8, attack.DicePool);
        Assert.AreEqual("Colt America L36", attack.Label);
        Assert.AreEqual("Pistols", attack.Skill!.Name);
        Assert.AreEqual("AGI", attack.Skill.Attribute);
        Assert.AreEqual(First, attack.RangedWeapon!.WeaponId);
        Assert.IsFalse(CharacterSr5TableDiceProjection.Project("sr5", sheet, Second, Ordinary).WeaponAttack.CanRoll);
        Assert.IsFalse(CharacterSr5TableDiceProjection.Project("sr5", sheet, null, Ordinary).WeaponAttack.CanRoll);
        Assert.IsFalse(CharacterSr5TableDiceProjection.Project("sr5", sheet, First).WeaponAttack.CanRoll);
        string before = fixture.Xml;
        var reopened = JsonSerializer.Deserialize<CharacterSheetDerivedSection>(JsonSerializer.Serialize(sheet))!;
        Assert.AreEqual(JsonSerializer.Serialize(attack), JsonSerializer.Serialize(
            CharacterSr5TableDiceProjection.Project("sr5", reopened, First, Ordinary).WeaponAttack));
        Assert.AreEqual(before, fixture.Xml);
        fixture.Weapon(First).SetElementValue("equipped", false);
        fixture.Weapon(Second).SetElementValue("equipped", true);
        var swapped = fixture.Read();
        Assert.AreEqual(8, CharacterSr5TableDiceProjection.Project("sr5", swapped, Second, Ordinary).WeaponAttack.DicePool);
        Assert.IsFalse(CharacterSr5TableDiceProjection.Project("sr5", swapped, First, Ordinary).WeaponAttack.CanRoll);
        string catalogDigest = fixture.UseCanonicalLoadout();
        var saved = fixture.Read();
        Assert.AreEqual(2, saved.RangedWeaponTests!.Count);
        foreach (var weapon in saved.RangedWeaponTests)
            Assert.AreEqual(catalogDigest, weapon.LoadoutAuthorityDigest);
        var savedAttack = CharacterSr5TableDiceProjection.Project("sr5", saved, First, Ordinary).WeaponAttack;
        Assert.AreEqual(8, savedAttack.DicePool, savedAttack.UnavailableReason);
    }

    [TestMethod]
    public void Real_wounds_specialization_and_source_range_modifiers_are_applied_once()
    {
        using var fixture = new Fixture();
        fixture.Character.SetElementValue("physicalcmfilled", 3);
        fixture.Character.SetElementValue("stuncmfilled", 3);
        fixture.Pistols.Add(new XElement("specs", new XElement("spec", new XElement("name", "Semi-Automatics"),
            new XElement("expertise", false))));
        var sheet = fixture.Read();
        Assert.IsTrue(sheet.UnavailableReason is null, sheet.UnavailableReason);
        var ordinary = CharacterSr5TableDiceProjection.Project("sr5", sheet, First, Ordinary).WeaponAttack;
        Assert.AreEqual(6, ordinary.DicePool, ordinary.UnavailableReason);
        Assert.AreEqual(-2, ordinary.RangedWeapon!.WoundModifier);
        foreach (var (band, expected) in new[] { ("short", 8), ("medium", 7), ("long", 5), ("extreme", 2) })
        {
            var attack = CharacterSr5TableDiceProjection.Project("sr5", sheet, First,
                Ordinary with { Specialization = "Semi-Automatics", RangeBand = band }).WeaponAttack;
            Assert.AreEqual(expected, attack.DicePool, attack.UnavailableReason);
            Assert.AreEqual(2, attack.Specialization!.Bonus);
            Assert.AreEqual(8, attack.RangedWeapon!.UnpenalizedDicePool);
        }
        Assert.IsFalse(CharacterSr5TableDiceProjection.Project("sr5", sheet, First,
            Ordinary with { Specialization = "Revolvers" }).WeaponAttack.CanRoll);
    }

    [TestMethod]
    public void Current_source_changes_rebind_skill_attribute_and_ranges_or_refuse_missing_sources()
    {
        using var fixture = new Fixture();
        var before = fixture.Read();
        fixture.Attribute("LOG").SetElementValue("base", 5);
        fixture.Edit("skills.xml", doc => doc.Descendants("skill").Single(s => s.Element("name")?.Value == "Pistols")
            .SetElementValue("attribute", "LOG"));
        fixture.Edit("ranges.xml", doc => doc.Root!.Element("modifiers")!.SetElementValue("medium", -2));
        var current = fixture.Read();
        var attack = CharacterSr5TableDiceProjection.Project("sr5", current, First, Ordinary with { RangeBand = "medium" }).WeaponAttack;
        Assert.IsTrue(attack.CanRoll, attack.UnavailableReason);
        Assert.AreEqual("LOG", attack.Skill!.Attribute);
        Assert.AreEqual(10, attack.RangedWeapon!.UnpenalizedDicePool);
        Assert.AreEqual(8, attack.DicePool);
        Assert.AreNotEqual(before.RangedWeaponTests![0].Range!.SourceDigest, attack.RangedWeapon.Range!.SourceDigest);
        fixture.Edit("weapons.xml", doc => doc.Descendants("weapon").Single(w => w.Element("id")?.Value ==
            "676660a2-3320-4b4a-acaf-f645f2ba6cd7").SetElementValue("mode", "BF"));
        Assert.IsFalse(CharacterSr5TableDiceProjection.Project("sr5", fixture.Read(), First, Ordinary).WeaponAttack.CanRoll,
            "A saved SA mode must not override an amended BF source.");
        File.Delete(Path.Combine(fixture.Root, "data", "weapons.xml"));
        var missing = CharacterSr5TableDiceProjection.Project("sr5", fixture.Read(), First, Ordinary).WeaponAttack;
        Assert.IsFalse(missing.CanRoll);
        Assert.IsTrue(missing.DicePool is null && missing.UnavailableReason is not null);
    }

    [TestMethod]
    public void Real_zero_pool_and_live_recovery_keep_signed_basis_and_sustaining_once()
    {
        using var fixture = new Fixture();
        fixture.Attribute("AGI").SetElementValue("base", 0);
        fixture.Pistols.SetElementValue("base", 1);
        fixture.Pistols.Add(new XElement("specs", new XElement("spec", new XElement("name", "Semi-Automatics"),
            new XElement("expertise", false))));
        fixture.Character.SetElementValue("physicalcmfilled", 9);
        fixture.Character.SetElementValue("stuncmfilled", 9);
        var sheet = fixture.Read();
        var choice = Ordinary with { Specialization = "Semi-Automatics" };
        var zero = CharacterSr5TableDiceProjection.Project("sr5", sheet, First, choice).WeaponAttack;
        Assert.AreEqual(0, zero.DicePool, zero.UnavailableReason);
        Assert.IsFalse(zero.CanRoll);
        // Exercise the same reducer helper with the production source-derived
        // signed basis. This is replay arithmetic, not a durable Play enrollment.
        var recovered = sheet with { RangedWeaponTests = SessionPlayRanged.Project(sheet.RangedWeaponTests, 0, -2),
            Skills = sheet.Skills.Select(s => s.Name == "Pistols" ? s with { DicePool = 0 } : s).ToArray() };
        var attack = CharacterSr5TableDiceProjection.Project("sr5", recovered, First, choice).WeaponAttack;
        Assert.AreEqual(2, attack.DicePool, attack.UnavailableReason);
        Assert.AreEqual(-2, attack.RangedWeapon!.SustainingModifier);
        Assert.AreEqual(2, attack.RangedWeapon.UnpenalizedDicePool);
        var replayed = recovered with { RangedWeaponTests = SessionPlayRanged.Project(recovered.RangedWeaponTests, 0, -2) };
        Assert.AreEqual(JsonSerializer.Serialize(attack), JsonSerializer.Serialize(
            CharacterSr5TableDiceProjection.Project("sr5", replayed, First, choice).WeaponAttack));
    }

    [TestMethod]
    public void Unsupported_choices_equipment_and_edition_fail_closed_without_losing_perception()
    {
        using var fixture = new Fixture();
        var sheet = fixture.Read();
        foreach (var choice in new[] { Ordinary with { FireMode = "BF" }, Ordinary with { RangeBand = "beyond" },
            Ordinary with { Specialization = null }, Ordinary with { NoPriorRecoil = false },
            Ordinary with { NoAmmunitionTestModifiers = false }, Ordinary with { NoOtherSituationalModifiers = false } })
        {
            var table = CharacterSr5TableDiceProjection.Project("sr5", sheet, First, choice);
            Assert.IsFalse(table.WeaponAttack.CanRoll);
            Assert.IsTrue(table.WeaponAttack.DicePool is null && table.Perception.CanRoll);
        }
        Assert.IsFalse(CharacterSr5TableDiceProjection.Project("sr6", sheet, First, Ordinary).WeaponAttack.CanRoll);
        Assert.IsFalse(CharacterSr5TableDiceProjection.Project("sr5", sheet with { RangedWeaponTests = null }, First, Ordinary).WeaponAttack.CanRoll);
        var inconsistent = sheet with { Skills = sheet.Skills.Select(s => s.Name == "Pistols" ? s with { DicePool = 99 } : s).ToArray() };
        Assert.IsFalse(CharacterSr5TableDiceProjection.Project("sr5", inconsistent, First, Ordinary).WeaponAttack.CanRoll);
        fixture.Weapon(First).SetElementValue("dicepool", 99);
        var unsupported = CharacterSr5TableDiceProjection.Project("sr5", fixture.Read(), First, Ordinary);
        Assert.IsFalse(unsupported.WeaponAttack.CanRoll);
        Assert.IsTrue(unsupported.Perception.CanRoll);
        fixture.Weapon(First).Element("dicepool")!.Remove();
        File.Delete(Path.Combine(fixture.Root, "data", "ranges.xml"));
        Assert.IsFalse(CharacterSr5TableDiceProjection.Project("sr5", fixture.Read(), First, Ordinary).WeaponAttack.CanRoll);
    }

    [TestMethod]
    public void Real_source_owned_sustained_spell_and_wounds_reduce_the_attack_once()
    {
        using var fixture = new Fixture();
        fixture.AddSustainingCaster();
        fixture.Character.SetElementValue("physicalcmfilled", 3);
        var sheet = fixture.Read();
        Assert.IsTrue(sheet.UnavailableReason is null, sheet.UnavailableReason);
        Assert.AreEqual(-2, sheet.SustainedSpellPreparation!.DicePoolPenalty);
        var attack = CharacterSr5TableDiceProjection.Project("sr5", sheet, First, Ordinary).WeaponAttack;
        Assert.AreEqual(5, attack.DicePool, attack.UnavailableReason);
        Assert.AreEqual(8, attack.RangedWeapon!.UnpenalizedDicePool);
        Assert.AreEqual(-1, attack.RangedWeapon.WoundModifier);
        Assert.AreEqual(-2, attack.RangedWeapon.SustainingModifier);
        fixture.Character.Element("sustainedobjects")!.Remove();
        Assert.AreEqual(7, CharacterSr5TableDiceProjection.Project("sr5", fixture.Read(), First, Ordinary).WeaponAttack.DicePool);
    }

    [TestMethod]
    public void Selected_range_and_modifier_amendments_are_consumed_and_unsupported_shapes_are_unavailable()
    {
        using var fixture = new Fixture();
        var before = fixture.Read().RangedWeaponTests![0].Range!;
        fixture.SelectRangeAmendment(new XElement("chummer", new XElement("ranges", new XElement("range",
            new XElement("name", "Light Pistols"), new XElement("medium", 17)))));
        var sheet = fixture.Read();
        var attack = CharacterSr5TableDiceProjection.Project("sr5", sheet, First, Ordinary with { RangeBand = "medium" }).WeaponAttack;
        Assert.IsTrue(attack.CanRoll, attack.UnavailableReason);
        Assert.AreEqual(17, attack.RangeBand!.MaximumMeters);
        Assert.AreEqual(7, attack.DicePool);
        Assert.AreNotEqual(before.CustomDataDigest, attack.RangedWeapon!.Range!.CustomDataDigest);
        fixture.SelectRangeAmendment(new XElement("chummer", new XElement("modifiers", new XElement("medium", -4))));
        var amended = CharacterSr5TableDiceProjection.Project("sr5", fixture.Read(), First, Ordinary with { RangeBand = "medium" });
        Assert.AreEqual(4, amended.WeaponAttack.DicePool, amended.WeaponAttack.UnavailableReason);
        Assert.AreEqual(-4, amended.WeaponAttack.RangeBand!.Modifier);
        fixture.SelectRangeAmendment(new XElement("chummer", new XElement("modifiers", new XElement("unknown", -4))));
        var unsupported = CharacterSr5TableDiceProjection.Project("sr5", fixture.Read(), First, Ordinary);
        Assert.IsFalse(unsupported.WeaponAttack.CanRoll);
        Assert.IsTrue(unsupported.Perception.CanRoll);
    }

    // Real checked-in catalogs and the production file resolver/owner graph. The
    // small saved Karma runner is a read fixture, not a creation-finalization receipt.
    private sealed class Fixture : IDisposable
    {
        internal string Root { get; }
        internal XElement Character { get; }
        internal ICharacterSourceDataResolver Resolver { get; }
        internal string Xml => Character.ToString(SaveOptions.DisableFormatting);
        internal XElement Pistols => Character.Descendants("skill").Single(s => s.Element("name")?.Value == "Pistols");
        internal XElement Attribute(string name) => Character.Element("attributes")!.Elements("attribute")
            .Single(a => a.Element("name")?.Value == name);
        internal XElement Weapon(Guid id) => Character.Element("weapons")!.Elements("weapon")
            .Single(w => w.Element("guid")?.Value == id.ToString());
        internal XElement Source(string file, string container, string kind, string name) => XDocument.Load(Path.Combine(Root, "data", file))
            .Root!.Element(container)!.Elements(kind).Single(e => e.Element("name")?.Value == name);
        internal void SelectRangeAmendment(XElement amendment)
        {
            const string directory = "Ranged table rules";
            string path = Path.Combine(Root, "customdata", directory);
            Directory.CreateDirectory(path);
            amendment.Save(Path.Combine(path, "amend_ranges.xml"));
            Edit(CharacterCreationBootstrapProfiles.SettingsSourceFile(CharacterCreationBootstrapProfiles.KarmaSettingsProfileId), doc =>
            {
                var profile = doc.Descendants("setting").Single(s => s.Element("id")?.Value == CharacterCreationBootstrapProfiles.KarmaSettingsProfileId);
                profile.Elements("customdatadirectorynames").Remove();
                profile.Add(new XElement("customdatadirectorynames", new XElement("customdatadirectoryname",
                    new XElement("directoryname", directory), new XElement("order", 0), new XElement("enabled", true))));
            });
            Character.Elements("customdatadirectorynames").Remove();
            Character.Add(new XElement("customdatadirectorynames", new XElement("directoryname", directory)));
        }
        internal void AddSustainingCaster()
        {
            var human = Source("metatypes.xml", "metatypes", "metatype", "Human");
            Character.SetElementValue("magenabled", true); Character.SetElementValue("magician", true);
            Character.Element("attributes")!.Add(new XElement("attribute", new XElement("name", "MAG"),
                new XElement("base", 3), new XElement("karma", 0), new XElement("metatypemin", human.Element("magmin")!.Value),
                new XElement("metatypemax", human.Element("magmax")!.Value), new XElement("metatypeaugmax", human.Element("magaug")!.Value)));
            var quality = new XElement(Source("qualities.xml", "qualities", "quality", "Magician"));
            Guid owner = Guid.Parse("cc0ed04b-95b6-44e1-a789-07f7f006b250");
            quality.Add(new XElement("guid", owner), new XElement("sourceid", quality.Element("id")!.Value));
            quality.Element("id")!.Remove();
            Character.Add(new XElement("qualities", quality));
            // Native saved improvement rows, authenticated by the production
            // owner compiler against the complete unmodified Magician source.
            XElement Effect(string type, string target, int rating, string unique) => new("improvement",
                new XElement("target", ""), new XElement("improvedname", target), new XElement("sourcename", owner),
                new XElement("min", 0), new XElement("max", 0), new XElement("aug", 0), new XElement("augmax", 0),
                new XElement("val", 0), new XElement("rating", rating), new XElement("exclude", ""), new XElement("condition", ""),
                new XElement("improvementttype", type), new XElement("improvementsource", "Quality"), new XElement("custom", false),
                new XElement("customname", ""), new XElement("customid", ""), new XElement("customgroup", ""),
                new XElement("addtorating", 0), new XElement("enabled", 1), new XElement("order", 0), new XElement("unique", unique));
            Character.Add(new XElement("improvements", Effect("Attribute", "MAG", 0, "enableattribute"),
                Effect("SpecialTab", "Magician", 0, "enabletab"), Effect("SpecialSkills", "Magician", 1, "")));
            var spell = new XElement(Source("spells.xml", "spells", "spell", "Armor"));
            Guid spellId = Guid.Parse("da6f7a94-ac76-4993-94fc-3c102d135af6");
            spell.Add(new XElement("guid", spellId), new XElement("sourceid", spell.Element("id")!.Value));
            spell.Element("id")!.Remove();
            Character.Add(new XElement("spells", spell), new XElement("sustainedobjects", new XElement("sustainedobject",
                new XElement("linkedobject", spellId), new XElement("linkedobjecttype", "Spell"), new XElement("force", 2),
                new XElement("nethits", 1), new XElement("self", true))));
        }
        internal string UseCanonicalLoadout()
        {
            var context = Resolver.TryCreateContext(Xml)!;
            Assert.IsTrue(context.TryResolveCreationLoadoutAuthority(out var authority));
            var option = authority.Options.Single(o => o.SourceId == Guid.Parse("676660a2-3320-4b4a-acaf-f645f2ba6cd7"));
            Assert.IsTrue(CharacterCreationLoadoutRules.TryProjectBasket(new([new(option.OptionId, 2)], []), authority,
                out var lines, out _, out _));
            Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryBuildGraph(lines,
                CharacterCreationFinalizationDigest.ComputeUtf8("ranged-test-source-loadout"), out var weapons, out _));
            weapons[0].SetElementValue("guid", First); weapons[1].SetElementValue("guid", Second);
            weapons[1].SetElementValue("equipped", false);
            Character.Element("weapons")!.ReplaceNodes(weapons);
            return authority.AuthorityDigest;
        }
        internal void Edit(string file, Action<XDocument> edit)
        {
            string path = Path.Combine(Root, "data", file);
            var doc = XDocument.Load(path); edit(doc); doc.Save(path);
        }
        internal Fixture()
        {
            string core = Directory.GetCurrentDirectory();
            while (!File.Exists(Path.Combine(core, "Chummer", "data", "weapons.xml")))
                core = Directory.GetParent(core)?.FullName ?? throw new InvalidOperationException("Core source root required.");
            Root = Directory.CreateTempSubdirectory("sr5-ranged-source-").FullName;
            Directory.CreateDirectory(Path.Combine(Root, "data"));
            foreach (string file in Directory.EnumerateFiles(Path.Combine(core, "Chummer", "data"), "*.xml"))
                File.Copy(file, Path.Combine(Root, "data", Path.GetFileName(file)));
            Resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(Root, Root, null));
            var human = Source("metatypes.xml", "metatypes", "metatype", "Human");
            Character = new XElement("character", new XElement("gameedition", "SR5"),
                new XElement("settings", CharacterCreationBootstrapProfiles.KarmaSettingsProfileId),
                new XElement("buildmethod", "Karma"), new XElement("created", true),
                new XElement("metatype", "Human"), new XElement("metatypeguid", human.Element("id")!.Value),
                new XElement("physicalcmfilled", 0), new XElement("stuncmfilled", 0),
                new XElement("attributes", new[] { "BOD", "AGI", "REA", "STR", "CHA", "INT", "LOG", "WIL", "EDG" }.Select(name =>
                    new XElement("attribute", new XElement("name", name), new XElement("base", 3), new XElement("karma", 0),
                        new XElement("metatypemin", human.Element(name.ToLowerInvariant() + "min")!.Value),
                        new XElement("metatypemax", human.Element(name.ToLowerInvariant() + "max")!.Value),
                        new XElement("metatypeaugmax", human.Element(name.ToLowerInvariant() + "aug")!.Value)))),
                new XElement("newskills", new XElement("skills", new[] { "Pistols", "Perception" }.Select(name =>
                {
                    var source = Source("skills.xml", "skills", "skill", name);
                    return new XElement("skill", new XElement("guid", Guid.NewGuid()), new XElement("suid", source.Element("id")!.Value),
                        new XElement("name", name), new XElement("isknowledge", false), new XElement("base", 4), new XElement("karma", 0));
                }))));
            var weapon = Source("weapons.xml", "weapons", "weapon", "Colt America L36");
            XElement Owned(Guid id, bool equipped)
            {
                var saved = new XElement(weapon);
                saved.Element("id")!.Remove();
                saved.Add(new XElement("guid", id), new XElement("sourceid", weapon.Element("id")!.Value), new XElement("equipped", equipped));
                return saved;
            }
            Character.Add(new XElement("weapons", Owned(First, true), Owned(Second, false)));
        }
        internal CharacterSheetDerivedSection Read() => CharacterSheetDerivedQuery.Parse(Xml, Resolver);
        internal (CharacterSheetOwnerGraph Owners, CharacterSheetDerivedSection Sheet) ReadRangedOwners()
        {
            var sheet = Read();
            Assert.IsNull(sheet.UnavailableReason, sheet.UnavailableReason);
            var context = Resolver.TryCreateContext(Xml);
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCareerSettingsProfile(out var settings, out _));
            Assert.IsTrue(CharacterSheetDerivedQuery.TryMetatype(Character, context, out var metatype, out _, out var metatypeId));
            var owners = CharacterSheetOwnerGraph.Resolve(Character, context, [], XElement.Parse(metatype),
                XElement.Parse(settings), metatypeId, out _);
            var pistol = sheet.Skills.Single(skill => skill.Name == "Pistols");
            var basis = sheet.RangedWeaponTests!.Single(weapon => weapon.WeaponId == First);
            Assert.IsNull(basis.UnavailableReason, basis.UnavailableReason);
            Assert.IsTrue(context.TryResolveActiveSkillSource(Pistols.Element("suid")!.Value, out var source));
            owners.RecordRangedSkill(pistol.Guid, basis.UnpenalizedDicePool!.Value, true,
                source.SourceSkillId, source.RawSourceXml);
            return (owners, sheet);
        }
        public void Dispose() => Directory.Delete(Root, true);
    }
}
