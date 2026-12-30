using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Workspaces;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class Sr6CreationFoundationTests
{
    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Spell_completion_loads_canonical_readiness_and_matches_materialized_profiles(string method)
    {
        using var fixture = new Fixture(method);
        var selection = SpellSeed(method) with
            { Spells = new(["spell-heal", "spell-lightning-bolt", "spell-focus-boost", "ritual-ward"]) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
        var before = fixture.Store.Get(fixture.Id).Value!;
        var coldStore = new FileWorkspaceStore(fixture.Directory);
        var cold = new Sr6CreationFoundationService(coldStore, fixture.Owner);
        var loaded = cold.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.AreEqual(method == "PointBuy" ? 6 : 8, loaded.SpellEntitlement);
        CollectionAssert.AreEqual(Sr6CreationSpellRules.Catalog().ToArray(), loaded.SpellOptions!.ToArray());
        var options = loaded.SpellCompletionOptions!;
        CollectionAssert.AreEqual(loaded.SpellOptions!.ToArray(), options.Select(row => row.Option).ToArray());
        Assert.AreEqual(66, options.Count(row => row.RuntimeStatsAvailable));
        Assert.AreEqual(15, options.Count(row => !row.RuntimeStatsAvailable));
        foreach (string id in new[] { "spell-decrease-attribute", "spell-heal", "spell-invisibility",
                     "spell-stunbolt", "spell-lightning-bolt", "spell-vehicle-armor", "spell-detect-magic" })
        {
            var ready = options.Single(row => row.Option.Id == id);
            Assert.IsTrue(ready.RuntimeStatsAvailable, id);
            Assert.IsNull(ready.CompletionBlocker, id);
        }
        Assert.AreEqual("maximum-duration-rule", options.Single(row => row.Option.Id == "spell-focus-boost").CompletionBlocker);
        Assert.AreEqual("ritual-runtime-profile", options.Single(row => row.Option.Id == "ritual-ward").CompletionBlocker);
        var projected = cold.ProjectCharacter(fixture.Stamp, loaded.Binding).Value!;
        foreach (var spell in XDocument.Parse(projected.Document.Content).Root!.Element("spells")!.Elements("spell"))
        {
            var option = options.Single(row => row.Option.Id == spell.Element("sr6id")!.Value);
            Assert.AreEqual(option.RuntimeStatsAvailable, (bool)spell.Element("sr6runtimestatsavailable")!);
            Assert.AreEqual(option.CompletionBlocker, spell.Element("sr6spellprofile")!.Element("missing")?.Value);
        }
        Assert.AreEqual(Sr6CreationFoundationIntegrity.Digest(before),
            Sr6CreationFoundationIntegrity.Digest(coldStore.Get(fixture.Id).Value!));
    }

    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Spell_completion_metadata_is_excluded_from_loaded_state_wire_and_saved_drafts(string method)
    {
        using var fixture = new Fixture(method);
        var request = fixture.Request(SpellSeed(method) with { Spells = new(["spell-heal"]) });
        string previewWire = JsonSerializer.Serialize(fixture.Preview(request.Selection));
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, request).Value);
        var loaded = fixture.Service.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.IsNotNull(loaded.SpellCompletionOptions);
        Assert.IsNotNull(loaded.SpellEntitlement);
        string wire = JsonSerializer.Serialize(loaded);
        Assert.AreEqual(wire, JsonSerializer.Serialize(loaded with { SpellCompletionOptions = null, SpellEntitlement = null }));
        using var json = JsonDocument.Parse(wire);
        Assert.IsFalse(json.RootElement.TryGetProperty("SpellCompletionOptions", out _));
        Assert.IsFalse(json.RootElement.TryGetProperty("SpellEntitlement", out _));
        var restored = JsonSerializer.Deserialize<Sr6CreationFoundationState>(wire)!;
        Assert.IsNull(restored.SpellCompletionOptions);
        Assert.IsNull(restored.SpellEntitlement);
        CollectionAssert.AreEqual(loaded.SpellOptions!.ToArray(), restored.SpellOptions!.ToArray());
        Assert.AreEqual(previewWire, JsonSerializer.Serialize(restored.Selection));
        Assert.AreEqual(request.PreviewDigest, restored.Selection!.PreviewDigest);
        Assert.AreEqual("{\"CatalogIds\":[\"spell-heal\"]}", JsonSerializer.Serialize(restored.Selection.Selection.Spells));
        Assert.AreEqual("{\"Id\":\"spell-heal\",\"SourceName\":\"Heilen\",\"Kind\":\"spell\",\"CategoryId\":\"health\",\"SourceAnchorId\":\"sr6_core_de_2024:p135\"}",
            JsonSerializer.Serialize(restored.Selection.Spells!.Spells.Single()));
        using var spells = JsonDocument.Parse(JsonSerializer.Serialize(restored.Selection.Spells));
        CollectionAssert.AreEqual(new[] { "Spells", "Limit", "SlotsRemaining", "FreeSlotsUsed", "CharacterPointCost", "UseId",
            "AuthorityDigest", "SourceAnchorIds" }, spells.RootElement.EnumerateObject().Select(row => row.Name).ToArray());
    }

    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Spell_entitlement_waits_for_saved_prerequisites_and_includes_paid_picks(string method)
    {
        using var fixture = new Fixture(method);
        var seed = SpellSeed(method);
        var loaded = fixture.Service.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.IsNull(loaded.SpellEntitlement);
        Assert.IsNull(loaded.SpellCompletionOptions);
        foreach (var selection in new[] { seed with { Attributes = null, TalentAllocation = null },
                     seed with { TalentAllocation = null } })
        {
            Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
            loaded = fixture.Service.Load(fixture.Stamp, fixture.Id).Value!;
            Assert.IsNull(loaded.SpellEntitlement);
            Assert.IsNull(loaded.SpellCompletionOptions);
        }
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(seed)).Value);
        loaded = fixture.Service.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.AreEqual(method == "PointBuy" ? 6 : 8, loaded.SpellEntitlement);
        Assert.IsNotNull(loaded.SpellCompletionOptions);
        Assert.IsNull(loaded.Selection!.Spells);
        Assert.AreEqual(method == "PointBuy" ? 0 : 8, loaded.Selection.TalentAllocation!.FreeSpellOrRitualSlots);
        var purchase = fixture.Preview(seed with { Spells = new(["spell-heal"]) }).Spells!;
        Assert.AreEqual(method == "PointBuy" ? 2 : 0, purchase.CharacterPointCost);
        Assert.AreEqual(method == "PointBuy" ? 0 : 1, purchase.FreeSlotsUsed);
    }

    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Saved_conjuring_aspect_has_explicit_zero_spell_entitlement(string method)
    {
        using var fixture = new Fixture(method);
        var selection = SpellSeed(method, "aspected-magician") with
            { Attributes = Spend(EmptyAttributes(), "Magic", 0, 1), Skills = new([], "Conjuring") };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
        var loaded = fixture.Service.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.IsNotNull(loaded.Selection!.TalentAllocation);
        Assert.AreEqual(0, loaded.SpellEntitlement);
        Assert.IsNull(loaded.SpellOptions);
        Assert.IsNull(loaded.SpellCompletionOptions);
    }

    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Mystic_adept_with_no_spell_basis_has_zero_entitlement_without_losing_runtime_readiness(string method)
    {
        using var fixture = new Fixture(method);
        var selection = SpellSeed(method, "mystic-adept") with
            { TalentAllocation = new(method == "PointBuy" ? 3 : 4) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
        var loaded = fixture.Service.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.IsGreaterThan(0, loaded.Selection!.TalentAllocation!.Magic);
        Assert.AreEqual(0, loaded.SpellEntitlement);
        Assert.AreEqual(0, loaded.Selection.TalentAllocation.FreeSpellOrRitualSlots);
        Assert.IsNotNull(loaded.SpellOptions);
        Assert.IsTrue(loaded.SpellCompletionOptions!.Single(row => row.Option.Id == "spell-heal").RuntimeStatsAvailable);
        Assert.HasCount(0, fixture.Preview(selection with { Spells = new([]) }).Spells!.Spells);
        CollectionAssert.Contains(fixture.Service.Preview(fixture.Stamp, loaded.Binding,
            selection with { Spells = new(["spell-heal"]) }).Blockers.ToArray(), Sr6CreationSpellBlockers.LimitExceeded);
    }

    [TestMethod]
    [DataRow("Priority", "mundane")]
    [DataRow("Priority", "adept")]
    [DataRow("Priority", "technomancer")]
    [DataRow("SumtoTen", "mundane")]
    [DataRow("SumtoTen", "adept")]
    [DataRow("SumtoTen", "technomancer")]
    [DataRow("PointBuy", "mundane")]
    [DataRow("PointBuy", "adept")]
    [DataRow("PointBuy", "technomancer")]
    public void Spell_entitlement_is_irrelevant_for_saved_non_spell_talents(string method, string talent)
    {
        using var fixture = new Fixture(method);
        var selection = (method == "PointBuy" ? PointBuy(talent: talent)
            : talent == "mundane" ? Selection(method) : Ranked("talent", "A") with { TalentId = talent }) with
            { Attributes = EmptyAttributes(), TalentAllocation = new(0) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
        var loaded = fixture.Service.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.IsNotNull(loaded.Selection!.TalentAllocation);
        Assert.IsNull(loaded.SpellEntitlement);
        Assert.IsNull(loaded.SpellOptions);
        Assert.IsNull(loaded.SpellCompletionOptions);
    }

    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Spells_and_rituals_share_one_creation_pool_save_and_cold_reopen(string method)
    {
        using var fixture = new Fixture(method);
        var selection = SpellSeed(method) with { Spells = new(["spell-heal", "ritual-ward", "spell-increase-attribute"]) };
        var original = fixture.Store.Get(fixture.Id).Value!;
        var preview = fixture.Preview(selection);
        Assert.AreEqual(3, preview.Spells!.Spells.Count);
        Assert.AreEqual(method == "PointBuy" ? 6 : 8, preview.Spells.Limit);
        Assert.AreEqual(method == "PointBuy" ? 0 : 3, preview.Spells.FreeSlotsUsed);
        Assert.AreEqual(method == "PointBuy" ? 6 : 0, preview.Spells.CharacterPointCost);
        Assert.AreEqual("sorcery-and-enchanting", preview.Spells.UseId);
        if (method == "PointBuy")
        {
            Assert.AreEqual(24, preview.PointBuy!.PointsSpent);
            Assert.AreEqual(6, preview.PointBuy.SpellCost);
        }
        var request = fixture.Request(selection);
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, request).Value);
        var store = new FileWorkspaceStore(fixture.Directory);
        var cold = new Sr6CreationFoundationService(store, fixture.Owner);
        var state = cold.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.AreEqual(preview.PreviewDigest, state.Selection!.PreviewDigest);
        Assert.AreEqual(original.Document.Content, store.Get(fixture.Id).Value!.Document.Content);
        Assert.HasCount(81, state.SpellOptions!);
        Assert.IsTrue(cold.Confirm(fixture.Stamp, request).Value!.Replayed);
        Assert.AreEqual(2L, store.Get(fixture.Id).Value!.ContentRevision);
        Assert.IsNull(cold.Preview(fixture.Stamp, state.Binding, selection with { TalentAllocation = null }).Value);
    }

    [TestMethod]
    public void Every_core_spell_and_ritual_has_a_distinct_source_identity_without_synthetic_cast_variants()
    {
        using var fixture = new Fixture();
        var catalog = Sr6CreationSpellRules.Catalog();
        Assert.HasCount(81, catalog);
        Assert.AreEqual(73, catalog.Count(row => row.Kind == "spell"));
        Assert.AreEqual(8, catalog.Count(row => row.Kind == "ritual"));
        Assert.AreEqual(catalog.Count, catalog.Select(row => row.Id).Distinct().Count());
        foreach (var option in catalog)
        {
            var preview = fixture.Preview(SpellSeed("Priority") with { Spells = new([option.Id]) });
            Assert.AreEqual(option, preview.Spells!.Spells.Single());
            Assert.IsTrue(option.SourceAnchorId.StartsWith("sr6_core_de_2024:p", StringComparison.Ordinal));
        }
        // Attribute/element/trigger are casting choices, not separate purchases.
        Assert.IsFalse(catalog.Any(row => row.Id == "spell-increase-body" || row.Id.StartsWith("alchemy-", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Spell_aspects_have_distinct_access_without_duplicate_alchemy_costs(string method)
    {
        using var fixture = new Fixture(method);
        var seed = SpellSeed(method, "aspected-magician") with
        { Attributes = Spend(EmptyAttributes(), "Magic", 0, 1), Skills = new([], "Enchanting"), Spells = new(["spell-heal"]) };
        var quote = fixture.Preview(seed);
        Assert.AreEqual("enchanting", quote.Spells!.UseId);
        Assert.AreEqual(method == "PointBuy" ? 6 : 10, quote.Spells.Limit);
        Assert.AreEqual(method == "PointBuy" ? 2 : 0, quote.Spells.CharacterPointCost);
        Assert.AreEqual(73, Sr6CreationSpellRules.Options(quote)!.Count);
        Assert.IsNull(fixture.Service.Preview(fixture.Stamp, fixture.Binding, seed with { Spells = new(["ritual-ward"]) }).Value);
        var sorcerer = fixture.Preview(seed with { Skills = new([], "Sorcery"), Spells = new(["ritual-ward", "spell-heal"]) });
        Assert.AreEqual("sorcery", sorcerer.Spells!.UseId);
        Assert.AreEqual(81, Sr6CreationSpellRules.Options(sorcerer)!.Count);
        CollectionAssert.Contains(fixture.Service.Preview(fixture.Stamp, fixture.Binding, seed with
            { Skills = new([], "Conjuring") }).Blockers.ToArray(), Sr6CreationSpellBlockers.TalentRequired);
        Assert.IsNull(Sr6CreationSpellRules.Options(fixture.Preview(seed with { Skills = new([], "Conjuring"), Spells = null })));
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(seed)).Value);
        var loaded = fixture.Service.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.AreEqual(method == "PointBuy" ? 6 : 10, loaded.SpellEntitlement);
        Assert.HasCount(73, loaded.SpellCompletionOptions!);
        Assert.IsTrue(loaded.SpellCompletionOptions!.All(row => row.Option.Kind == "spell"));
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(sorcerer.Selection)).Value);
        loaded = fixture.Service.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.AreEqual(method == "PointBuy" ? 6 : 10, loaded.SpellEntitlement);
        Assert.HasCount(81, loaded.SpellCompletionOptions!);
    }

    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Spell_purchases_respect_mystic_split_and_reject_reduced_limits_without_dropping_choices(string method)
    {
        using var fixture = new Fixture(method);
        var seed = SpellSeed(method, "mystic-adept") with { TalentAllocation = new(method == "PointBuy" ? 2 : 3),
            Spells = new(["spell-heal", "ritual-ward"]) };
        var quote = fixture.Preview(seed);
        Assert.AreEqual(2, quote.Spells!.Limit);
        if (method == "PointBuy")
        {
            Assert.AreEqual(16, quote.PointBuy!.PowerPointCost);
            Assert.AreEqual(4, quote.PointBuy.SpellCost);
            Assert.AreEqual(38, quote.PointBuy.PointsSpent);
        }
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(seed)).Value);
        var state = fixture.Service.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.AreEqual(2, state.SpellEntitlement);
        Assert.IsTrue(state.SpellCompletionOptions!.Single(row => row.Option.Id == "spell-heal").RuntimeStatsAvailable);
        Assert.IsNull(fixture.Service.Preview(fixture.Stamp, state.Binding,
            seed with { TalentAllocation = new(method == "PointBuy" ? 3 : 4) }).Value);
        Assert.AreEqual(2, fixture.Service.Load(fixture.Stamp, fixture.Id).Value!.Selection!.Spells!.Spells.Count);
    }

    [TestMethod]
    public void Spell_cp_exhaustion_and_invalid_inputs_are_rejected_before_mutation()
    {
        using var fixture = new Fixture("PointBuy");
        var seed = SpellSeed("PointBuy") with { PointBuy = new(20, 20, 2, 0), Spells = new(["spell-heal"]) };
        Assert.AreEqual(100, fixture.Preview(seed).PointBuy!.PointsSpent);
        CollectionAssert.Contains(fixture.Service.Preview(fixture.Stamp, fixture.Binding,
            seed with { Spells = new(["spell-heal", "ritual-ward"]) }).Blockers.ToArray(), Sr6CreationPointBuyBlockers.BudgetExceeded);
        seed = SpellSeed("PointBuy");
        foreach (var ids in new string[][] { ["spell-heal", "spell-heal"], ["Spell-Heal"], ["spell-heal\n"],
                     [""], [null!], ["sr5-spell"], ["alchemy-heal"], Enumerable.Repeat("spell-heal", 13).ToArray() })
            Assert.IsNull(fixture.Service.Preview(fixture.Stamp, fixture.Binding, seed with { Spells = new(ids) }).Value);
        Assert.IsNull(fixture.Service.Preview(fixture.Stamp, fixture.Binding, seed with { Spells = new(null!) }).Value);
        CollectionAssert.Contains(fixture.Service.Preview(fixture.Stamp, fixture.Binding, seed with
            { Spells = new(Sr6CreationSpellRules.Catalog().Take(7).Select(row => row.Id).ToArray()) }).Blockers.ToArray(), Sr6CreationSpellBlockers.LimitExceeded);
        foreach (string talent in new[] { "mundane", "adept", "technomancer" })
            Assert.IsNull(fixture.Service.Preview(fixture.Stamp, fixture.Binding, PointBuy(talent: talent) with
                { Attributes = EmptyAttributes(), TalentAllocation = new(0), Spells = new([]) }).Value);
        Assert.AreEqual(1L, fixture.Store.Get(fixture.Id).Value!.ContentRevision);
    }

    [TestMethod]
    public void Spell_freeze_is_detached_canonical_and_redigested_forgery_is_not_authority()
    {
        using var fixture = new Fixture("PointBuy");
        var ids = new List<string> { "spell-heal", "ritual-ward" };
        var seed = SpellSeed("PointBuy") with { Spells = new(ids) };
        var quote = fixture.Preview(seed);
        ids.Add("spell-increase-attribute");
        Assert.HasCount(2, quote.Selection.Spells!.CatalogIds);
        Assert.AreEqual(quote.PreviewDigest, fixture.Preview(seed with { Spells = new(["ritual-ward", "spell-heal"]) }).PreviewDigest);
        var saved = fixture.Store.Get(fixture.Id).Value!;
        var request = fixture.Request(quote.Selection);
        Assert.IsTrue(Sr6CreationFoundationRules.TryBuild(saved, request, out var candidate, out var decision));
        var forgedQuote = decision.Preview with { Spells = decision.Preview.Spells! with { CharacterPointCost = 0 } };
        forgedQuote = forgedQuote with { PreviewDigest = Sr6CreationFoundationIntegrity.PreviewDigest(forgedQuote) };
        var forged = decision with { Preview = forgedQuote, Command = request with { PreviewDigest = forgedQuote.PreviewDigest } };
        forged = forged with { DecisionDigest = Sr6CreationFoundationIntegrity.DecisionDigest(forged) };
        var state = candidate.AuxiliaryState with { Sr6CreationFoundationDecisions = [forged] };
        Assert.IsTrue(Sr6CreationFoundationIntegrity.IsValidLedger(fixture.Id, 2, state));
        Assert.IsNull(Sr6CreationFoundationRules.Load(saved with { ContentRevision = 2, SavedRevision = 2,
            Document = candidate with { State = candidate.State with { AuxiliaryState = state } } }).Value);
    }

    [TestMethod]
    [DataRow("spell-unknown")]
    [DataRow("sr5-spell")]
    [DataRow("Spell-Decrease-Attribute")]
    [DataRow("spell-decrease-attribute ")]
    [DataRow("")]
    public void Spell_runtime_rejects_unknown_or_invalid_identity_without_saving(string id)
    {
        using var fixture = new Fixture();
        var saved = fixture.Store.Get(fixture.Id).Value!;
        var result = fixture.Service.Preview(fixture.Stamp, fixture.Binding,
            SpellRuntimeSelection("Priority") with { Spells = new([id]) });
        Assert.IsNull(result.Value);
        Assert.IsGreaterThan(0, result.Blockers.Count);
        Assert.AreEqual(Sr6CreationFoundationIntegrity.Digest(saved),
            Sr6CreationFoundationIntegrity.Digest(fixture.Store.Get(fixture.Id).Value!));
    }

    [TestMethod]
    [DataRow("source")]
    [DataRow("category")]
    [DataRow("kind")]
    [DataRow("name")]
    public void Spell_runtime_projection_and_finalization_refuse_redigested_noncanonical_catalog_data(string field)
    {
        using var fixture = new Fixture();
        var saved = fixture.Store.Get(fixture.Id).Value!;
        var request = fixture.Request(SpellRuntimeSelection("Priority"));
        Assert.IsTrue(Sr6CreationFoundationRules.TryBuild(saved, request, out var candidate, out var decision));
        var option = decision.Preview.Spells!.Spells.Single();
        var forgedOption = field switch
        {
            "source" => option with { SourceAnchorId = "sr5_core:p288" },
            "category" => option with { CategoryId = "combat" },
            "kind" => option with { Kind = "ritual" },
            _ => option with { SourceName = "Untrusted formula" }
        };
        var preview = decision.Preview with { Spells = decision.Preview.Spells with { Spells = [forgedOption] } };
        preview = preview with { PreviewDigest = Sr6CreationFoundationIntegrity.PreviewDigest(preview) };
        var forged = decision with { Preview = preview, Command = request with { PreviewDigest = preview.PreviewDigest } };
        forged = forged with { DecisionDigest = Sr6CreationFoundationIntegrity.DecisionDigest(forged) };
        var auxiliary = candidate.AuxiliaryState with { Sr6CreationFoundationDecisions = [forged] };
        Assert.IsTrue(Sr6CreationFoundationIntegrity.IsValidLedger(fixture.Id, 2, auxiliary));
        var invalid = saved with { ContentRevision = 2, SavedRevision = 2,
            Document = candidate with { State = candidate.State with { AuxiliaryState = auxiliary } } };
        Assert.IsNull(Sr6CreationFoundationRules.Load(invalid).Value);
        Assert.IsNull(Sr6CreationCharacterProjector.Project(invalid).Value);
        Assert.IsNull(Sr6CreationFinalizationRules.Review(invalid).Value);
        Assert.AreEqual(Sr6CreationFoundationIntegrity.Digest(saved),
            Sr6CreationFoundationIntegrity.Digest(fixture.Store.Get(fixture.Id).Value!));
    }

    private static Sr6CreationFoundationSelection SpellSeed(string method, string talent = "magician")
        => (method == "PointBuy" ? PointBuy(talent: talent) with { PointBuy = new(0, 0, 2, 0) }
            : Ranked("talent", "A") with { TalentId = talent }) with
        { Attributes = Spend(EmptyAttributes(), "Magic", 0, 2), TalentAllocation = new(0) };
}
