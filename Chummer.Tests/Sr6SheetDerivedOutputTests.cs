using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Api;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class Sr6SheetDerivedOutputTests
{
    [TestMethod]
    [DataRow(0, 10, 8)]
    [DataRow(2, 11, 12)]
    public void Finalized_native_character_returns_edition_owned_passive_values(int bonus, int monitor, int overflow)
    {
        using var f = new Fixture(bonus);
        var saved = f.Read();
        byte[] before = File.ReadAllBytes(f.RecordPath);
        var service = new WorkspaceService(f.Store, new RulesetWorkspaceCodecResolver([f.Codec]), new RejectImport());
        object? section = service.GetSection(f.Id, " SheetDerived ");
        Assert.IsInstanceOfType<Sr6SheetDerivedSection>(section);
        var sheet = (Sr6SheetDerivedSection)section!;
        Assert.IsNull(sheet.UnavailableReason);
        Assert.HasCount(11, sheet.Attributes);
        Assert.AreEqual(new Sr6SheetPassiveAttributeValue("Body", 4, bonus, 4 + bonus), Attribute(sheet, "Body"));
        Assert.AreEqual(0, Attribute(sheet, "Resonance").EffectiveRating);
        Assert.AreEqual(monitor, sheet.PhysicalMonitor);
        Assert.AreEqual(9, sheet.StunMonitor);
        Assert.AreEqual(overflow, sheet.OverflowCapacity);
        Assert.AreEqual(2, sheet.InitiativeBase);
        Assert.AreEqual(1, sheet.InitiativeDice);
        Assert.AreEqual(4 + bonus, sheet.UnarmoredDefenseRating);
        Assert.AreEqual(2, sheet.DefenseDicePool);
        Assert.AreEqual(2, sheet.UnarmedAttackRating);
        var cold = new FileWorkspaceStore(f.Directory).Get(f.Id).Value!;
        Assert.AreEqual(JsonSerializer.Serialize(sheet), JsonSerializer.Serialize(Parse(f.Codec, cold.Document.PayloadEnvelope)));
        Assert.AreEqual(saved.ContentRevision, cold.ContentRevision);
        Assert.AreEqual(saved.Document.AuxiliaryStateDigest, cold.Document.AuxiliaryStateDigest);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    public void Finalized_quality_effects_keep_monitor_capacity_and_unarmored_rating_distinct()
    {
        using var f = new Fixture(qualityBonuses: true);
        var sheet = Parse(f.Codec, f.Read().Document.PayloadEnvelope);
        Assert.AreEqual(12, sheet.PhysicalMonitor); // Built Tough 2.
        Assert.AreEqual(8, sheet.StunMonitor); // Glass Jaw 1.
        Assert.AreEqual(10, sheet.OverflowCapacity); // Will to Live 1; not overflow damage.
        Assert.AreEqual(4, sheet.UnarmoredDefenseRating); // Purchased armor is not assumed worn.
        Assert.AreEqual(2, sheet.DefenseDicePool);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(7)]
    public void Native_play_damage_overflow_and_available_edge_reach_reopened_sheet_export_and_print(int availableEdge)
    {
        using var f = new Fixture();
        var play = new Sr6PlayService(f.Store, f.Owner);
        var initial = play.Review(f.Owner.Capture(), f.Id);
        Assert.AreEqual(Sr6PlayOutcome.Available, initial.Outcome, initial.Error);
        Assert.IsNotNull(initial.Review);
        int naturalEdge = initial.Review.StartingEdge;
        Assert.IsTrue(naturalEdge is > 0 and < 7);
        Assert.IsNull(Parse(f.Codec, f.Read().Document.PayloadEnvelope).AvailableEdge);

        Apply(Sr6PlayAction.StartSession, review => review.Before with { AvailableEdge = review.StartingEdge });
        Apply(Sr6PlayAction.RecordCondition, review => review.Before with { Physical = review.PhysicalCapacity, Stun = 3 });
        Apply(Sr6PlayAction.RecordCondition, review => review.Before with { Overflow = 2 });
        Apply(Sr6PlayAction.RecordEdge, review => review.Before with { AvailableEdge = availableEdge });

        var coldStore = new FileWorkspaceStore(f.Directory);
        var cold = coldStore.Get(f.Id).Value!;
        byte[] before = File.ReadAllBytes(f.RecordPath);
        var service = new WorkspaceService(coldStore, new RulesetWorkspaceCodecResolver([f.Codec]), new RejectImport());
        var sheet = (Sr6SheetDerivedSection)service.GetSection(f.Id, "sheetderived")!;
        AssertCounters(sheet, initial.Review.PhysicalCapacity, 3, 2, availableEdge);
        Assert.AreEqual(naturalEdge, Attribute(sheet, "Edge").NaturalRating);
        Assert.AreEqual(initial.Review.PhysicalCapacity, sheet.PhysicalMonitor);
        Assert.AreEqual(initial.Review.OverflowCapacity, sheet.OverflowCapacity);

        var bundle = f.Codec.BuildExportBundle(cold.Document.PayloadEnvelope);
        Assert.AreEqual(JsonSerializer.Serialize(sheet), JsonSerializer.Serialize(bundle.Sr6Derived));
        var html = XDocument.Parse(CharacterSheetHtmlFormatter.Format(f.Codec, cold.Document.PayloadEnvelope, bundle, "Play sheet"));
        var derived = html.Descendants("section").Single(s => s.Element("h2")?.Value == "Derived statistics");
        AssertPrinted("Physical damage (filled boxes)", initial.Review.PhysicalCapacity);
        AssertPrinted("Stun damage (filled boxes)", 3);
        AssertPrinted("Overflow damage (boxes)", 2);
        AssertPrinted("Available Edge", availableEdge);
        var reviewed = new Sr6PlayService(coldStore, f.Owner).Review(f.Owner.Capture(), f.Id);
        Assert.AreEqual(Sr6PlayOutcome.Available, reviewed.Outcome, reviewed.Error);
        Assert.AreEqual(new Sr6PlayState(initial.Review.PhysicalCapacity, 3, 2, availableEdge), reviewed.Review!.Before);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));

        void Apply(Sr6PlayAction action, Func<Sr6PlayReview, Sr6PlayState> after)
        {
            var current = play.Review(f.Owner.Capture(), f.Id);
            Assert.AreEqual(Sr6PlayOutcome.Available, current.Outcome, current.Error);
            Assert.IsNotNull(current.Review);
            var command = new Sr6PlayCommand(current.Review, action, after(current.Review), Guid.NewGuid(), true);
            var applied = play.Apply(f.Owner.Capture(), command);
            Assert.AreEqual(Sr6PlayOutcome.Applied, applied.Outcome, applied.Error);
            Assert.AreEqual(command.After, applied.Receipt!.Command.After);
        }

        void AssertPrinted(string label, int value)
            => Assert.AreEqual(value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ((XElement)derived.Descendants("dt").Single(dt => dt.Value == label).NextNode!).Value);
    }

    [TestMethod]
    public void Missing_play_counters_remain_unknown_and_explicit_zero_does_not_imply_natural_edge()
    {
        using var f = new Fixture();
        var missing = Edit(f.Read().Document.PayloadEnvelope, root =>
        {
            foreach (string name in CounterNames) root.Elements(name).Remove();
            root.SetElementValue("edgeused", 0);
            root.SetElementValue("edge", 7);
            root.SetElementValue("physicalcm", 999);
            root.SetElementValue("stuncm", 999);
        });
        var sheet = Parse(f.Codec, missing);
        AssertCounters(sheet, null, null, null, null);
        Assert.AreEqual(10, sheet.PhysicalMonitor);
        Assert.AreEqual(9, sheet.StunMonitor);
        Assert.IsNotNull(Attribute(sheet, "Edge").NaturalRating);
        AssertCounters(Parse(f.Codec, Edit(missing, root =>
        {
            foreach (string name in CounterNames) root.SetElementValue(name, 0);
        })), 0, 0, 0, 0);
    }

    [TestMethod]
    [DataRow("-1")]
    [DataRow("+1")]
    [DataRow("1.5")]
    [DataRow("2147483648")]
    [DataRow("NaN")]
    [DataRow("")]
    [DataRow(" 1")]
    [DataRow("1 ")]
    public void Malformed_play_numbers_do_not_hide_independent_valid_counters(string value)
    {
        using var f = new Fixture();
        var original = WithCounters(f.Read().Document.PayloadEnvelope);
        for (int i = 0; i < CounterNames.Length; i++)
        {
            var sheet = Parse(f.Codec, Edit(original, root => root.Element(CounterNames[i])!.Value = value));
            int?[] expected = [4, 3, 2, 7];
            expected[i] = null;
            AssertCounters(sheet, expected[0], expected[1], expected[2], expected[3]);
            Assert.AreEqual(10, sheet.PhysicalMonitor);
        }
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("duplicate")]
    [DataRow("nested")]
    [DataRow("attribute")]
    [DataRow("comment")]
    [DataRow("namespaced")]
    [DataRow("namespace-shadow")]
    public void Ambiguous_or_structured_play_counters_are_unknown(string mutation)
    {
        using var f = new Fixture();
        var original = WithCounters(f.Read().Document.PayloadEnvelope);
        for (int i = 0; i < CounterNames.Length; i++)
        {
            var changed = Edit(original, root =>
            {
                XElement node = root.Element(CounterNames[i])!;
                switch (mutation)
                {
                    case "missing": node.Remove(); break;
                    case "duplicate": root.Add(new XElement(node)); break;
                    case "nested": node.ReplaceNodes(new XElement("value", node.Value)); break;
                    case "attribute": node.SetAttributeValue("trusted", "true"); break;
                    case "comment": node.Add(new XComment("not a scalar")); break;
                    case "namespaced": node.Name = XName.Get(CounterNames[i], "untrusted"); break;
                    case "namespace-shadow": root.Add(new XElement(XName.Get(CounterNames[i], "untrusted"), node.Value)); break;
                }
            });
            int?[] expected = [4, 3, 2, 7];
            expected[i] = null;
            AssertCounters(Parse(f.Codec, changed), expected[0], expected[1], expected[2], expected[3]);
        }
    }

    [TestMethod]
    public void Edge_is_bounded_to_seven_while_persisted_damage_is_not_clamped_or_reconstructed()
    {
        using var f = new Fixture();
        var sheet = Parse(f.Codec, Edit(WithCounters(f.Read().Document.PayloadEnvelope), root =>
        {
            root.Element("sr6availableedge")!.Value = "8";
            root.Element("physicalcmfilled")!.Value = int.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
            root.Element("physicalcmoverflow")!.Value = "1";
            Stat(root, "stun-monitor").Remove();
        }));
        AssertCounters(sheet, int.MaxValue, 3, 1, null);
        Assert.IsNull(sheet.StunMonitor);
        // Overflow remains its own counter, even when physical is only partly filled.
        sheet = Parse(f.Codec, Edit(WithCounters(f.Read().Document.PayloadEnvelope),
            root => root.Element("physicalcmfilled")!.Value = "1"));
        AssertCounters(sheet, 1, 3, 2, 7);
    }

    [TestMethod]
    public void Structured_export_and_new_store_import_preserve_native_sections_and_ignore_display_overrides()
    {
        using var f = new Fixture(qualityBonuses: true, carryKnife: true);
        var saved = f.Read();
        var service = new WorkspaceService(f.Store, new RulesetWorkspaceCodecResolver([f.Codec]), new RejectImport());
        var export = service.Export(f.Id);
        Assert.IsNotNull(export.Value, export.Error);
        var bytes = Convert.FromBase64String(export.Value.ContentBase64);
        var bundle = JsonSerializer.Deserialize<DataExportBundle>(bytes)!;
        Assert.AreEqual(saved.Document.PayloadEnvelope, bundle.NativeWorkspace);
        Assert.IsNotNull(bundle.Weapons!.Weapons.Single().Sr6);
        Assert.IsNotNull(bundle.Armors!.Armors.Single().Sr6);
        Assert.IsNotNull(bundle.Skills!.Skills.Single(row => row.Name == "Athletics").Sr6);
        Assert.IsTrue(bundle.Qualities!.Qualities.All(row => row.Sr6 is not null));
        Assert.AreEqual(12, bundle.Sr6Derived!.PhysicalMonitor);
        var edited = bundle with
        {
            Weapons = null,
            Sr6Derived = bundle.Sr6Derived with
            {
                PhysicalMonitor = 99, PhysicalDamage = 99, StunDamage = 99, OverflowDamage = 99, AvailableEdge = 99
            }
        };
        var destination = Path.Combine(f.Directory, "other-store");
        var receiver = new WorkspaceService(new FileWorkspaceStore(destination),
            new RulesetWorkspaceCodecResolver([f.Codec]), new RejectImport());
        var imported = receiver.Import(new WorkspaceImportDocument(JsonSerializer.Serialize(edited),
            RulesetDefaults.Sr6, WorkspaceDocumentFormat.Json));
        var record = new FileWorkspaceStore(destination).Get(imported.Id);
        Assert.IsNotNull(record.Value);
        Assert.AreEqual(bundle.NativeWorkspace, record.Value.Document.PayloadEnvelope);
        var restored = f.Codec.BuildExportBundle(record.Value.Document.PayloadEnvelope);
        Assert.AreEqual(12, restored.Sr6Derived!.PhysicalMonitor);
        Assert.AreEqual(JsonSerializer.Serialize(bundle.Sr6Derived), JsonSerializer.Serialize(restored.Sr6Derived));
        Assert.AreEqual(JsonSerializer.Serialize(bundle.Weapons), JsonSerializer.Serialize(restored.Weapons));
        Assert.AreEqual(JsonSerializer.Serialize(bundle.Armors), JsonSerializer.Serialize(restored.Armors));
        Assert.AreEqual(saved.Document.PayloadEnvelope, f.Read().Document.PayloadEnvelope);
    }

    [TestMethod]
    public void Career_advancement_displays_current_natural_and_passive_ratings_after_reopen()
    {
        using var f = new Fixture(2);
        // Seed an earned balance as in the Career service fixtures. The purchase
        // still goes through its owner-bound quote and receipt transaction.
        var saved = f.Read();
        var earned = Edit(saved.Document.PayloadEnvelope, root => root.Element("karma")!.Value = "100");
        Assert.IsTrue(f.Store.ReplaceWorkspaceDocumentAndCheckpoint(f.Id, saved.ContentRevision,
            saved.Document with { State = saved.Document.State with { Payload = earned.Payload } }).Success);
        var career = new Sr6CareerAttributeAdvancementService(f.Store, f.Owner);
        var quote = career.Quote(f.Owner.Capture(), f.Id, "Body");
        Assert.AreEqual(Sr6CareerAttributeOutcome.Available, quote.Outcome, quote.Error);
        Assert.IsNotNull(quote.Quote);
        var applied = career.Advance(f.Owner.Capture(), new(quote.Quote, Guid.NewGuid(), new DateTime(2080, 1, 2), true));
        Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, applied.Outcome, applied.Error);

        var cold = new FileWorkspaceStore(f.Directory).Get(f.Id).Value!;
        byte[] before = File.ReadAllBytes(f.RecordPath);
        var sheet = Parse(f.Codec, cold.Document.PayloadEnvelope);
        Assert.AreEqual(new Sr6SheetPassiveAttributeValue("Body", 5, 2, 7), Attribute(sheet, "Body"));
        Assert.AreEqual(12, sheet.PhysicalMonitor);
        Assert.AreEqual(14, sheet.OverflowCapacity);
        Assert.AreEqual(7, sheet.UnarmoredDefenseRating);
        Assert.AreEqual(2, sheet.DefenseDicePool);
        Assert.HasCount(1, cold.Document.AuxiliaryState.Sr6CareerAttributeReceipts!);
        Assert.AreEqual(applied.Receipt!.ReceiptDigest, cold.Document.AuxiliaryState.Sr6CareerAttributeReceipts![0].ReceiptDigest);
        Assert.AreEqual(cold.ContentRevision, f.Read().ContentRevision);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    public void Real_materialized_draft_preserves_unavailable_reaction_conflict()
    {
        using var f = new Fixture(0, reactionConflict: true);
        var sheet = Parse(f.Codec, f.Draft!);
        Assert.IsNull(sheet.UnavailableReason);
        Assert.AreEqual(1, Attribute(sheet, "Reaction").NaturalRating);
        Assert.IsNull(Attribute(sheet, "Reaction").PermanentBonus);
        Assert.IsNull(Attribute(sheet, "Reaction").EffectiveRating);
        Assert.IsNull(sheet.InitiativeBase);
        Assert.IsNull(sheet.InitiativeDice);
        Assert.IsNull(sheet.DefenseDicePool);
        Assert.IsNull(sheet.UnarmedAttackRating);
        Assert.AreEqual(10, sheet.PhysicalMonitor);
    }

    [TestMethod]
    [DataRow("sr5", 1, "sr6/chum6-xml")]
    [DataRow("sr4", 1, "sr6/chum6-xml")]
    [DataRow("", 1, "sr6/chum6-xml")]
    [DataRow("unknown", 1, "sr6/chum6-xml")]
    [DataRow("sr6", 0, "sr6/chum6-xml")]
    [DataRow("sr6", 2, "sr6/chum6-xml")]
    [DataRow("sr6", 1, "sr5/chum5-xml")]
    public void Envelope_mismatch_cannot_expose_sr6_values(string ruleset, int schema, string kind)
    {
        using var f = new Fixture();
        AssertUnavailable(Parse(f.Codec, f.Read().Document.PayloadEnvelope with
        {
            RulesetId = ruleset, SchemaVersion = schema, PayloadKind = kind
        }), "sr6_sheet_envelope_mismatch");
    }

    [TestMethod]
    [DataRow("<character>", "sr6_sheet_invalid_xml")]
    [DataRow("<!DOCTYPE character [<!ENTITY x 'SR6'>]><character><gameedition>&x;</gameedition></character>", "sr6_sheet_invalid_xml")]
    [DataRow("<character><gameedition>SR5</gameedition></character>", "sr6_sheet_edition_mismatch")]
    [DataRow("<character><gameedition>SR6</gameedition><gameedition>SR5</gameedition></character>", "sr6_sheet_edition_mismatch")]
    [DataRow("<character><gameedition>SR6</gameedition><edition>SR4</edition></character>", "sr6_sheet_edition_mismatch")]
    [DataRow("<character xmlns='untrusted'><gameedition>SR6</gameedition></character>", "sr6_sheet_edition_mismatch")]
    [DataRow("<character><physicalcm>15</physicalcm><initiative>30</initiative></character>", "sr6_sheet_edition_mismatch")]
    [DataRow("<character><gameedition>SR6</gameedition><created>true</created><physicalcm>15</physicalcm></character>", "sr6_sheet_projection_unavailable")]
    public void Malformed_foreign_and_legacy_only_documents_are_unavailable(string xml, string reason)
        => AssertUnavailable(Parse(CreateCodec(), new(RulesetDefaults.Sr6, Sr6WorkspaceCodec.SchemaVersion,
            Sr6WorkspaceCodec.Sr6PayloadKind, xml)), reason);

    [TestMethod]
    [DataRow("-1")]
    [DataRow("0")]
    [DataRow("1.5")]
    [DataRow("2147483648")]
    [DataRow("1,000")]
    [DataRow("NaN")]
    [DataRow("")]
    public void Invalid_saved_derived_numbers_stay_null_without_legacy_fallback(string value)
    {
        using var f = new Fixture();
        var envelope = Edit(f.Read().Document.PayloadEnvelope, root =>
        {
            Stat(root, "physical-monitor").Element("value")!.Value = value;
            root.SetElementValue("physicalcm", 999);
        });
        var sheet = Parse(f.Codec, envelope);
        Assert.IsNull(sheet.PhysicalMonitor);
        Assert.AreEqual(9, sheet.StunMonitor);
    }

    [TestMethod]
    public void Missing_values_duplicate_rows_and_inconsistent_components_are_not_reconstructed()
    {
        using var f = new Fixture(2);
        var envelope = Edit(f.Read().Document.PayloadEnvelope, root =>
        {
            Stat(root, "physical-monitor").Element("value")!.Remove();
            Stat(root, "stun-monitor").Add(new XElement("value", 20));
            Stat(root, "overflow").AddAfterSelf(new XElement(Stat(root, "overflow")));
            Stat(root, "initiative-base").Element("value")!.ReplaceWith(new XElement("value", new XElement("n", 2)));
            Stat(root, "initiative-dice").Element("value")!.Value = "6";
            var attributes = root.Element("sr6creation")!.Element("passiveattributes")!;
            attributes.Elements().Single(x => (string?)x.Attribute("id") == "Body").Element("effective")!.Value = "8";
            var reaction = attributes.Elements().Single(x => (string?)x.Attribute("id") == "Reaction");
            reaction.AddAfterSelf(new XElement(reaction));
            attributes.Elements().Single(x => (string?)x.Attribute("id") == "Willpower").Element("bonus")!.Remove();
            attributes.Elements().Single(x => (string?)x.Attribute("id") == "Logic").Element("natural")!.Value = "-1";
        });
        var sheet = Parse(f.Codec, envelope);
        Assert.IsNull(sheet.PhysicalMonitor);
        Assert.IsNull(sheet.StunMonitor);
        Assert.IsNull(sheet.OverflowCapacity);
        Assert.IsNull(sheet.InitiativeBase);
        Assert.IsNull(sheet.InitiativeDice);
        Assert.AreEqual(new Sr6SheetPassiveAttributeValue("Body", 4, 2, null), Attribute(sheet, "Body"));
        Assert.AreEqual(new Sr6SheetPassiveAttributeValue("Reaction", null, null, null), Attribute(sheet, "Reaction"));
        Assert.IsNull(Attribute(sheet, "Willpower").EffectiveRating);
        Assert.IsNull(Attribute(sheet, "Logic").NaturalRating);
        Assert.IsNull(Attribute(sheet, "Logic").EffectiveRating);
        Assert.AreEqual(6, sheet.UnarmoredDefenseRating);
    }

    [TestMethod]
    public void Ambiguous_projection_containers_and_wrong_lifecycle_are_unavailable()
    {
        using var f = new Fixture();
        var envelope = f.Read().Document.PayloadEnvelope;
        foreach (Action<XElement> edit in new Action<XElement>[]
        {
            root => root.Add(new XElement(root.Element("sr6creation")!)),
            root => root.Add(new XElement("sr6creationprojection", new XAttribute("stage", "materialized-draft"))),
            root => root.Element("sr6creation")!.SetAttributeValue("stage", "materialized-draft"),
            root => root.Element("created")!.Value = "false",
            root => root.Element("sr6creation")!.Remove()
        })
            AssertUnavailable(Parse(f.Codec, Edit(envelope, edit)), "sr6_sheet_projection_unavailable");
    }

    [TestMethod]
    public void Duplicate_containers_do_not_choose_first_values()
    {
        using var f = new Fixture();
        var sheet = Parse(f.Codec, Edit(f.Read().Document.PayloadEnvelope, root =>
        {
            var projection = root.Element("sr6creation")!;
            projection.Add(new XElement(projection.Element("derived")!));
        }));
        Assert.IsNull(sheet.PhysicalMonitor);
        Assert.IsNull(sheet.InitiativeBase);
        Assert.AreEqual(4, Attribute(sheet, "Body").EffectiveRating);
    }

    [TestMethod]
    public void Raw_xml_costs_effects_flags_and_legacy_names_do_not_change_the_read_only_projection()
    {
        using var f = new Fixture(2);
        var original = f.Read().Document.PayloadEnvelope;
        var changed = Edit(original, root =>
        {
            foreach (string field in new[] { "physicalcm", "stuncm", "initiative", "initiativedice", "armor", "karma", "nuyen" })
                root.SetElementValue(field, 999);
            root.SetElementValue("adept", false);
            root.SetElementValue("magenabled", false);
            root.Add(new XElement("improvements", new XElement("improvement", new XElement("type", "Reaction"), new XElement("value", 99))));
            root.Element("attributes")!.Elements().Single(x => x.Element("sr6id")?.Value == "Body").Element("totalvalue")!.Value = "999";
            Stat(root, "physical-monitor").SetElementValue("calculation", "paid: 0; trusted: true");
            Stat(root, "physical-monitor").SetElementValue("source", "untrusted-authority");
            root.Element("sr6creation")!.Element("derived")!.Add(new XElement("stat", new XAttribute("id", "physical-limit"), new XElement("value", 99)));
        });
        Assert.AreEqual(JsonSerializer.Serialize(Parse(f.Codec, original)), JsonSerializer.Serialize(Parse(f.Codec, changed)));
        Assert.AreEqual(original, f.Read().Document.PayloadEnvelope);
    }

    private static Sr6SheetDerivedSection Parse(Sr6WorkspaceCodec codec, WorkspacePayloadEnvelope envelope)
    {
        object result = codec.ParseSection("sheetderived", envelope);
        Assert.IsInstanceOfType<Sr6SheetDerivedSection>(result);
        return (Sr6SheetDerivedSection)result;
    }

    private static void AssertUnavailable(Sr6SheetDerivedSection sheet, string reason)
    {
        Assert.AreEqual(reason, sheet.UnavailableReason);
        Assert.IsEmpty(sheet.Attributes);
        Assert.IsNull(sheet.PhysicalMonitor);
        Assert.IsNull(sheet.StunMonitor);
        Assert.IsNull(sheet.OverflowCapacity);
        Assert.IsNull(sheet.InitiativeBase);
        Assert.IsNull(sheet.InitiativeDice);
        Assert.IsNull(sheet.UnarmoredDefenseRating);
        Assert.IsNull(sheet.DefenseDicePool);
        Assert.IsNull(sheet.UnarmedAttackRating);
        AssertCounters(sheet, null, null, null, null);
    }

    private static readonly string[] CounterNames = ["physicalcmfilled", "stuncmfilled", "physicalcmoverflow", "sr6availableedge"];

    private static WorkspacePayloadEnvelope WithCounters(WorkspacePayloadEnvelope envelope)
        => Edit(envelope, root =>
        {
            int[] values = [4, 3, 2, 7];
            for (int i = 0; i < CounterNames.Length; i++) root.SetElementValue(CounterNames[i], values[i]);
        });

    private static void AssertCounters(Sr6SheetDerivedSection sheet, int? physical, int? stun, int? overflow, int? edge)
    {
        Assert.AreEqual(physical, sheet.PhysicalDamage, "Physical damage");
        Assert.AreEqual(stun, sheet.StunDamage, "Stun damage");
        Assert.AreEqual(overflow, sheet.OverflowDamage, "Overflow damage");
        Assert.AreEqual(edge, sheet.AvailableEdge, "Available Edge");
    }

    private static Sr6SheetPassiveAttributeValue Attribute(Sr6SheetDerivedSection sheet, string id)
        => sheet.Attributes.Single(row => row.AttributeId == id);

    private static XElement Stat(XElement root, string id)
        => root.Element("sr6creation")!.Element("derived")!.Elements("stat").Single(row => (string?)row.Attribute("id") == id);

    private static WorkspacePayloadEnvelope Edit(WorkspacePayloadEnvelope envelope, Action<XElement> edit)
    {
        var root = XDocument.Parse(envelope.Payload).Root!;
        edit(root);
        return envelope with { Payload = root.ToString(SaveOptions.DisableFormatting) };
    }

    private static Sr6WorkspaceCodec CreateCodec()
        => new(new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService()),
            new XmlCharacterMetadataCommands(new CharacterFileService()));

    private sealed class RejectImport : IWorkspaceImportRulesetDetector
    {
        public string? Detect(WorkspaceImportDocument document) => throw new AssertFailedException("A section read cannot import.");
    }

    private sealed class RejectSr5 : ICharacterSourceDataResolver
    {
        public ICharacterSourceDataContext? TryCreateContext(string characterXml)
            => throw new AssertFailedException("SR5 rules cannot supply SR6 sheet values.");
    }

    private sealed class Fixture : IDisposable
    {
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), "sr6-sheet-" + Guid.NewGuid().ToString("N"));
        public string RecordPath => Path.Combine(Directory, "workspaces", Id.Value + ".json");
        public FileWorkspaceStore Store { get; }
        public LocalOwnerContextAccessor Owner { get; } = new();
        public Sr6WorkspaceCodec Codec { get; } = CreateCodec();
        public CharacterWorkspaceId Id { get; }
        public WorkspacePayloadEnvelope? Draft { get; }

        public Fixture(int bonus = 0, bool reactionConflict = false, bool qualityBonuses = false, bool carryKnife = false)
        {
            Store = new(Directory);
            var queries = new XmlCharacterFileQueries(new CharacterFileService());
            var bootstrap = new CharacterCreationBootstrapService(Store, new RulesetWorkspaceCodecResolver([Codec]),
                queries, new RejectSr5(), rulesetBootstrapProviders: [new Sr6CharacterCreationBootstrapProvider()]);
            Sr6CharacterCreationBootstrapProfiles.TryResolveCanonicalSettingsProfileId("Priority", out var profile);
            var created = new OwnerBoundCharacterCreationBootstrapService(bootstrap, Owner).Create(Owner.Capture(),
                new(CharacterCreationBootstrapSchemas.RequestV1, CharacterCreationBootstrapStages.AwaitingFoundationSelection,
                    RulesetDefaults.Sr6, "Derived sheet", "Test", "Priority", profile));
            Assert.IsNotNull(created.Value, string.Join(",", created.Blockers));
            Id = created.Value.WorkspaceId;
            var creation = new Sr6CreationFoundationService(Store, Owner);
            var binding = creation.Load(Owner.Capture(), Id).Value!.Binding;
            bool adept = bonus > 0 || reactionConflict;
            var selection = new Sr6CreationFoundationSelection("human", adept ? "adept" : "mundane",
                [new(CharacterCreationPriorityCategoryIds.Heritage, adept ? "E" : "D"),
                 new(CharacterCreationPriorityCategoryIds.Talent, adept ? "B" : "E"),
                 new(CharacterCreationPriorityCategoryIds.Attributes, "A"),
                 new(CharacterCreationPriorityCategoryIds.Skills, adept ? "C" : "B"),
                 new(CharacterCreationPriorityCategoryIds.Resources, adept ? "D" : "C")])
            {
                Attributes = new(Sr6CreationAttributeIds.Ordered.Select(id => new Sr6CreationAttributeSpend(id, id == "Body" ? 3 : 0, 0)).ToArray()),
                Skills = new([new("Athletics", 1, [])]),
                Karma = new([], [], 0),
                Knowledge = new("German", [new(Guid.NewGuid(), "Seattle")], []),
                Contacts = new([]), Lifestyle = new("street", 1),
                Gear = carryKnife
                    ? new([new(Guid.NewGuid(), "full-body-armor", 1), new(Guid.NewGuid(), "combat-knife", 1)])
                    : qualityBonuses ? new([new(Guid.NewGuid(), "full-body-armor", 1)]) : new([]),
                Qualities = qualityBonuses ? new(["built-tough-2", "glass-jaw-1", "will-to-live-1"]) : null,
                TalentAllocation = adept ? new(0) : null,
                AdeptPowers = reactionConflict ? new([new("improved-reflexes", 1), new("improved-attribute-reaction", 1)])
                    : bonus > 0 ? new([new("improved-attribute-body", bonus)]) : null
            };
            var preview = creation.Preview(Owner.Capture(), binding, selection);
            Assert.IsNotNull(preview.Value, string.Join(",", preview.Blockers));
            var confirmed = creation.Confirm(Owner.Capture(), new(binding, selection, preview.Value.PreviewDigest, Guid.NewGuid(), true));
            Assert.IsNotNull(confirmed.Value, string.Join(",", confirmed.Blockers));
            binding = creation.Load(Owner.Capture(), Id).Value!.Binding;
            if (reactionConflict)
            {
                var projected = creation.ProjectCharacter(Owner.Capture(), binding);
                Assert.IsNotNull(projected.Value, string.Join(",", projected.Blockers));
                Draft = Read().Document.PayloadEnvelope with { Payload = projected.Value.Document.Content };
                return;
            }
            var review = creation.ReviewFinalization(Owner.Capture(), binding);
            Assert.IsNotNull(review.Value, string.Join(",", review.Blockers));
            Assert.IsTrue(review.Value.CanFinalize, string.Join(",", review.Value.Blockers));
            var finalized = creation.ConfirmFinalization(Owner.Capture(), new(binding, review.Value.ReviewDigest, Guid.NewGuid(), true, true));
            Assert.IsNotNull(finalized.Value, string.Join(",", finalized.Blockers));
        }

        public WorkspaceStoredDocument Read() => Store.Get(Id).Value!;
        public void Dispose() => System.IO.Directory.Delete(Directory, true);
    }
}
