using System.Xml.Linq;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class Sr6CreationFoundationTests
{
    private static Sr6CreationFoundationSelection SpellRuntimeSelection(string method, string talent = "mystic-adept")
        => SpellSeed(method, talent) with
        {
            MetatypeId = "dwarf", Skills = new([]), Karma = new([], [], 0),
            Knowledge = new("German", [], []), Contacts = new([]), Gear = new([]), Lifestyle = new("street", 1),
            Spells = new(["spell-decrease-attribute"]), Tradition = new("shinto"),
            TalentAllocation = new(talent == "mystic-adept" ? 1 : 0),
            AdeptPowers = talent == "mystic-adept" ? new([new("adrenaline-boost", 2)]) : null
        };

    [TestMethod]
    [DataRow("Priority", "mystic-adept", false)]
    [DataRow("SumtoTen", "mystic-adept", false)]
    [DataRow("PointBuy", "mystic-adept", false)]
    [DataRow("Priority", "magician", false)]
    [DataRow("SumtoTen", "magician", false)]
    [DataRow("PointBuy", "magician", false)]
    [DataRow("Priority", "mystic-adept", true)]
    [DataRow("SumtoTen", "mystic-adept", true)]
    [DataRow("PointBuy", "mystic-adept", true)]
    [DataRow("Priority", "magician", true)]
    [DataRow("SumtoTen", "magician", true)]
    [DataRow("PointBuy", "magician", true)]
    public void Spell_runtime_finalization_preserves_draft_tradition_power_reserve_and_cold_reopen(string method, string talent, bool withSorcery)
    {
        using var fixture = new Fixture(method);
        var selection = SpellRuntimeSelection(method, talent);
        if (withSorcery)
            selection = selection with { Skills = new([new("Sorcery", 3, ["Spells"])]), Karma = new([], [new("Sorcery", 1)], 0) };
        var preview = fixture.Preview(selection);
        if (withSorcery) AssertSorceryCosts(preview);
        var request = new Sr6CreationFoundationConfirmRequest(preview.Binding, preview.Selection, preview.PreviewDigest, Guid.NewGuid(), true);
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, request).Value);
        var before = fixture.Store.Get(fixture.Id).Value!;
        var reopenedStore = new FileWorkspaceStore(fixture.Directory);
        var reopened = new Sr6CreationFoundationService(reopenedStore, fixture.Owner);
        var draft = reopened.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.AreEqual(request.PreviewDigest, draft.Selection!.PreviewDigest);
        if (withSorcery) AssertSorceryCosts(draft.Selection);
        var review = reopened.ReviewFinalization(fixture.Stamp, fixture.Binding).Value!;
        Assert.IsTrue(review.CanFinalize, string.Join(",", review.Blockers));
        var spellBefore = new CharacterSectionService().ParseSpells(review.Document.Content).Spells.Single();
        Assert.AreEqual("P", spellBefore.Type);
        Assert.AreEqual("T", spellBefore.Range);
        Assert.AreEqual("S", spellBefore.Duration);
        Assert.AreEqual("3", spellBefore.DrainValue);
        var finish = new Sr6CreationFinalizationRequest(review.Binding, review.ReviewDigest, Guid.NewGuid(), true, true);
        Assert.IsNull(reopened.ConfirmFinalization(fixture.Stamp, finish with { AcceptUnspentLoss = false }).Value);
        var result = reopened.ConfirmFinalization(fixture.Stamp, finish);
        Assert.IsNotNull(result.Value, string.Join(",", result.Blockers));
        var coldStore = new FileWorkspaceStore(fixture.Directory);
        var cold = new Sr6CreationFoundationService(coldStore, fixture.Owner);
        var saved = coldStore.Get(fixture.Id).Value!;
        Assert.AreEqual(before.ContentRevision + 1, saved.ContentRevision);
        Assert.AreEqual(saved.ContentRevision, saved.SavedRevision);
        Assert.AreEqual("sr6", saved.Document.RulesetId);
        Assert.AreEqual(review.Document.Content, saved.Document.Content);
        Assert.AreEqual(spellBefore, new CharacterSectionService().ParseSpells(saved.Document.Content).Spells.Single());
        var root = XDocument.Parse(saved.Document.Content).Root!;
        Assert.AreEqual("true", root.Element("created")!.Value);
        Assert.AreEqual("Dwarf", root.Element("metatype")!.Value);
        Assert.AreEqual("spell-decrease-attribute", root.Element("spells")!.Element("spell")!.Element("sr6id")!.Value);
        Assert.AreEqual("shinto", root.Element("traditions")!.Element("tradition")!.Element("sourceid")!.Value);
        Assert.AreEqual("Shinto", root.Element("traditions")!.Element("tradition")!.Element("name")!.Value);
        Assert.AreEqual("MAG", root.Element("traditions")!.Element("tradition")!.Element("traditiontype")!.Value);
        var archive = saved.Document.AuxiliaryState.Sr6CreationFinalizationArchive!;
        Assert.AreEqual(before.Document.Content, archive.OriginalDocument.Content);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, WorkspaceDocumentAuxiliaryStateDigest.Compute(archive.OriginalState));
        Assert.AreEqual(request.PreviewDigest, archive.OriginalState.Sr6CreationFoundationDecisions!.Last().Preview.PreviewDigest);
        Assert.AreEqual(result.Value.Receipt, archive.Receipt);
        if (withSorcery)
        {
            AssertSorceryCosts(archive.OriginalState.Sr6CreationFoundationDecisions!.Last().Preview);
            var sorcery = root.Element("newskills")!.Element("skills")!.Elements("skill")
                .Single(row => row.Element("suid")?.Value == "sr6.skill.Sorcery");
            Assert.AreNotEqual(Guid.Empty, Guid.Parse(sorcery.Element("guid")!.Value));
            Assert.AreEqual("Sorcery", sorcery.Element("name")!.Value);
            Assert.AreEqual("3", sorcery.Element("base")!.Value);
            Assert.AreEqual("1", sorcery.Element("karma")!.Value);
            var specialty = sorcery.Element("specs")!.Elements("spec").Single();
            Assert.AreEqual("Spells", specialty.Element("name")!.Value);
            Assert.AreEqual("2", specialty.Element("sr6dicebonus")!.Value);
        }
        if (talent == "mystic-adept")
        {
            var power = root.Element("powers")!.Element("power")!;
            Assert.AreEqual("adrenaline-boost", power.Element("sr6id")!.Value);
            Assert.AreEqual("2", power.Element("rating")!.Value);
            Assert.AreEqual("0.5", power.Element("sr6totalpoints")!.Value);
            Assert.AreEqual(1, archive.OriginalState.Sr6CreationFoundationDecisions!.Last().Command.Selection.TalentAllocation!.SelectedPowerPoints);
        }
        Assert.AreEqual(result.Value.Receipt, cold.LoadFinalization(fixture.Stamp, fixture.Id).Value);
        Assert.IsTrue(cold.ConfirmFinalization(fixture.Stamp, finish).Value!.Replayed);
        Assert.AreEqual(saved.ContentRevision, coldStore.Get(fixture.Id).Value!.ContentRevision);

        static void AssertSorceryCosts(Sr6CreationFoundationPreview quote)
        {
            var skill = quote.Skills!.Values.Single();
            Assert.AreEqual("Sorcery", skill.SkillId);
            Assert.AreEqual(3, skill.Rating);
            CollectionAssert.AreEqual(new[] { "Spells" }, skill.Specializations.ToArray());
            Assert.AreEqual(1, skill.SpecializationCost);
            Assert.AreEqual(4, skill.TotalCost);
            Assert.AreEqual(4, quote.Skills.PointsSpent);
            Assert.IsTrue(quote.Skills.SpecializationsNeedGmReview);
            var increase = quote.Karma!.Skills.Single();
            Assert.AreEqual("Sorcery", increase.Id);
            Assert.AreEqual(3, increase.BaseRating);
            Assert.AreEqual(4, increase.Rating);
            Assert.AreEqual(20, increase.KarmaCost);
            Assert.AreEqual(20, quote.Karma.KarmaSpent);
            Assert.AreEqual(30, quote.Karma.KarmaRemaining);
        }
    }

    [TestMethod]
    [DataRow("ritual-ward", "ritual-runtime-profile")]
    [DataRow("spell-focus-boost", "maximum-duration-rule")]
    public void Spell_runtime_finalization_refuses_incomplete_profiles_without_committing(string id, string requirement)
    {
        using var fixture = new Fixture();
        var selection = SpellRuntimeSelection("Priority") with { Spells = new(["spell-decrease-attribute", id]) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
        var before = fixture.Store.Get(fixture.Id).Value!;
        var review = fixture.Service.ReviewFinalization(fixture.Stamp, fixture.Binding).Value!;
        Assert.IsFalse(review.CanFinalize);
        CollectionAssert.Contains(review.Blockers.ToArray(), "spell-runtime-stats");
        var spell = XDocument.Parse(review.Document.Content).Root!.Element("spells")!.Elements("spell")
            .Single(row => row.Element("sr6id")!.Value == id);
        Assert.AreEqual(requirement, spell.Element("sr6spellprofile")!.Element("missing")!.Value);
        var request = new Sr6CreationFinalizationRequest(review.Binding, review.ReviewDigest, Guid.NewGuid(), true, true);
        Assert.IsNull(fixture.Service.ConfirmFinalization(fixture.Stamp, request).Value);
        Assert.AreEqual(Sr6CreationFoundationIntegrity.Digest(before),
            Sr6CreationFoundationIntegrity.Digest(fixture.Store.Get(fixture.Id).Value!));
    }

    [TestMethod]
    public void Spell_runtime_finalization_still_requires_a_reviewed_spell_selection()
    {
        using var fixture = new Fixture();
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp,
            fixture.Request(SpellRuntimeSelection("Priority") with { Spells = null })).Value);
        var review = fixture.Service.ReviewFinalization(fixture.Stamp, fixture.Binding).Value!;
        CollectionAssert.Contains(review.Blockers.ToArray(), "spells");
        Assert.IsFalse(review.CanFinalize);
        Assert.IsNull(fixture.Service.ConfirmFinalization(fixture.Stamp,
            new(review.Binding, review.ReviewDigest, Guid.NewGuid(), true, true)).Value);
    }

    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Auxiliary_deferred_sr6_json_preserves_pending_and_finalized_wire_bytes(string method)
    {
        using var fixture = new Fixture(method);
        var request = FinalizationRequest(fixture, method);
        var pending = fixture.Store.Get(fixture.Id).Value!.Document.AuxiliaryState;
        Assert.IsNotNull(pending.Sr6CreationFoundationDecisions);
        Check(pending);
        Assert.IsNotNull(fixture.Service.ConfirmFinalization(fixture.Stamp, request).Value);
        var finalized = fixture.Store.Get(fixture.Id).Value!.Document.AuxiliaryState;
        Assert.IsNotNull(finalized.Sr6CreationFinalizationArchive);
        Check(finalized);

        static void Check(WorkspaceDocumentAuxiliaryState state)
        {
            var options = new JsonSerializerOptions();
            options.Converters.Add(new WorkspaceDocumentAuxiliaryStateJsonConverter());
            string expected = JsonSerializer.Serialize(state);
            Assert.AreEqual(expected, JsonSerializer.Serialize(state, options));
            Parallel.For(0, 4, _ =>
            {
                var first = JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>(expected, options)!;
                var second = JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>(expected, options)!;
                Assert.AreNotSame(first, second);
                Assert.AreEqual(expected, JsonSerializer.Serialize(first));
                Assert.AreEqual(expected, JsonSerializer.Serialize(second, options));
                Assert.AreEqual(WorkspaceDocumentAuxiliaryStateDigest.Compute(state),
                    WorkspaceDocumentAuxiliaryStateDigest.Compute(first));
                var firstHistory = first.Sr6CreationFoundationDecisions
                    ?? first.Sr6CreationFinalizationArchive!.OriginalState.Sr6CreationFoundationDecisions!;
                var secondHistory = second.Sr6CreationFoundationDecisions
                    ?? second.Sr6CreationFinalizationArchive!.OriginalState.Sr6CreationFoundationDecisions!;
                Assert.AreNotSame(firstHistory, secondHistory);
                Assert.AreNotSame(firstHistory[0], secondHistory[0]);
            });
            Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>(
                """{"Sr6CreationFoundationDecisions":[42]}""", options));
            Assert.AreEqual(expected, JsonSerializer.Serialize(state, options));
        }
    }

    private static Sr6CreationFinalizationRequest FinalizationRequest(Fixture fixture, string method = "Priority")
    {
        var choice = KarmaSeed(method) with { Karma = new([], [], 0),
            Knowledge = new("German", [new(Guid.NewGuid(), "Seattle")], []), Contacts = new([]),
            Gear = new([]), Lifestyle = new("street", 1) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(choice)).Value);
        var review = fixture.Service.ReviewFinalization(fixture.Stamp, fixture.Binding);
        Assert.IsNotNull(review.Value, string.Join(",", review.Blockers));
        Assert.IsTrue(review.Value.CanFinalize, string.Join(",", review.Value.Blockers));
        return new(review.Value.Binding, review.Value.ReviewDigest, Guid.NewGuid(), true, true);
    }

    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Sr6_finalization_reviews_exact_loss_commits_once_and_reopens_as_created(string method)
    {
        using var fixture = new Fixture(method);
        var request = FinalizationRequest(fixture, method);
        var before = fixture.Store.Get(fixture.Id).Value!;
        int attributeBudget = Sr6CreationFoundationRules.Load(before).Value!.Selection!.Budget.AttributePoints;
        Assert.IsGreaterThan(0, attributeBudget);
        var review = fixture.Service.ReviewFinalization(fixture.Stamp, request.Binding).Value!;
        Assert.IsTrue(review.Losses.Any(row => row.DomainId == "karma" && row.Amount == 45));
        Assert.IsTrue(review.Losses.Any(row => row.DomainId == "attributes"));
        Assert.AreEqual(Sr6CreationFoundationIntegrity.Digest(before), Sr6CreationFoundationIntegrity.Digest(fixture.Store.Get(fixture.Id).Value!));
        Assert.IsNull(fixture.Service.ConfirmFinalization(fixture.Stamp, request with { AcceptUnspentLoss = false }).Value);
        Assert.IsNull(fixture.Service.ConfirmFinalization(fixture.Stamp, request with { ExplicitlyConfirmed = false }).Value);
        Assert.IsNull(fixture.Service.ConfirmFinalization(fixture.Stamp, request with { ReviewDigest = "sha256:" + new string('a', 64) }).Value);
        Assert.AreEqual(before.ContentRevision, fixture.Store.Get(fixture.Id).Value!.ContentRevision);
        var result = fixture.Service.ConfirmFinalization(fixture.Stamp, request);
        Assert.IsNotNull(result.Value, string.Join(",", result.Blockers));
        Assert.IsFalse(result.Value.Replayed);
        Assert.AreEqual(before.ContentRevision + 1, result.Value.Receipt.ContentRevision);
        Assert.AreEqual(result.Value.Receipt.ContentRevision, result.Value.Receipt.SavedRevision);
        var coldStore = new FileWorkspaceStore(fixture.Directory);
        var cold = new Sr6CreationFoundationService(coldStore, fixture.Owner);
        var after = coldStore.Get(fixture.Id).Value!;
        Assert.AreEqual(review.Document.Content, after.Document.Content);
        Assert.AreEqual(result.Value.Receipt, cold.LoadFinalization(fixture.Stamp, fixture.Id).Value);
        Assert.IsNull(cold.Load(fixture.Stamp, fixture.Id).Value);
        Assert.IsNull(after.Document.AuxiliaryState.Sr6CreationFoundationDecisions);
        Assert.IsNull(after.Document.AuxiliaryState.CharacterCreationBootstrapBinding);
        var archive = after.Document.AuxiliaryState.Sr6CreationFinalizationArchive!;
        Assert.AreEqual(before.Document.Content, archive.OriginalDocument.Content);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, WorkspaceDocumentAuxiliaryStateDigest.Compute(archive.OriginalState));
        var sections = new CharacterSectionService();
        Assert.IsTrue(sections.ParseProfile(after.Document.Content).Created);
        var root = XDocument.Parse(after.Document.Content).Root!;
        Assert.AreEqual("5", root.Element("karma")!.Value);
        Assert.AreEqual(review.Balances.ProjectedStartingNuyen, (decimal)root.Element("nuyen")!);
        Assert.AreEqual("6", root.Element("totaless")!.Value);
        Assert.AreEqual("finalized", root.Element("sr6creation")!.Attribute("stage")!.Value);
        Assert.IsNull(root.Element("sr6creationprojection"));
        Assert.IsNull(root.Element("totalattributes"));
        Assert.AreEqual(attributeBudget, sections.ParseBuild(after.Document.Content).TotalAttributes);
        Assert.AreEqual(attributeBudget, sections.ParseProgress(after.Document.Content).TotalAttributes);
        Assert.AreEqual("0", root.Element("physicalcmfilled")!.Value);
        Assert.IsTrue(cold.ConfirmFinalization(fixture.Stamp, request).Value!.Replayed);
        Assert.IsNull(cold.ConfirmFinalization(fixture.Stamp, request with { OperationId = Guid.NewGuid() }).Value);
        Assert.IsNull(cold.ConfirmFinalization(fixture.Stamp, request with { AcceptUnspentLoss = false }).Value);
        Assert.AreEqual(Sr6CreationFoundationIntegrity.Digest(after), Sr6CreationFoundationIntegrity.Digest(coldStore.Get(fixture.Id).Value!));
        var imported = after with { LocalHistory = new WorkspaceLocalHistory(Guid.NewGuid().ToString("N"), after.ContentRevision, new string('1', 64)) };
        Assert.IsNull(Sr6CreationFinalizationRules.Lookup(imported, request)!.Value);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Sr6_finalization_recovers_ambiguous_replace_without_replaying_a_write(bool afterReplace)
    {
        using var fixture = new Fixture();
        var request = FinalizationRequest(fixture);
        var before = fixture.Store.Get(fixture.Id).Value!;
        fixture.Fault.Stage = afterReplace ? FileWorkspaceStoreFaultStage.AfterTargetReplaced : FileWorkspaceStoreFaultStage.AfterTempFileFlushed;
        var result = fixture.Service.ConfirmFinalization(fixture.Stamp, request);
        Assert.AreEqual(afterReplace, result.Value is not null);
        Assert.AreEqual(1, fixture.Fault.Calls);
        fixture.Fault.Stage = null;
        var cold = new Sr6CreationFoundationService(new FileWorkspaceStore(fixture.Directory), fixture.Owner);
        Assert.AreEqual(afterReplace, cold.LoadFinalization(fixture.Stamp, fixture.Id).Value is not null);
        Assert.AreEqual(before.ContentRevision + (afterReplace ? 1 : 0), fixture.Store.Get(fixture.Id).Value!.ContentRevision);
        if (afterReplace) Assert.IsTrue(cold.ConfirmFinalization(fixture.Stamp, request).Value!.Replayed);
        else Assert.AreEqual(Sr6CreationFoundationIntegrity.Digest(before), Sr6CreationFoundationIntegrity.Digest(fixture.Store.Get(fixture.Id).Value!));
    }

    [TestMethod]
    public void Sr6_finalization_rejects_changed_draft_missing_domains_and_missing_atomic_store()
    {
        using var fixture = new Fixture();
        var request = FinalizationRequest(fixture);
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request()).Value);
        Assert.IsNull(fixture.Service.ConfirmFinalization(fixture.Stamp, request).Value);
        var review = fixture.Service.ReviewFinalization(fixture.Stamp, fixture.Binding).Value!;
        Assert.IsFalse(review.CanFinalize);
        CollectionAssert.Contains(review.Blockers.ToArray(), "attributes");
        Assert.AreEqual("false", XDocument.Parse(review.Document.Content).Root!.Element("created")!.Value);
        Assert.IsNull(fixture.Service.ConfirmFinalization(fixture.Stamp,
            new(review.Binding, review.ReviewDigest, Guid.NewGuid(), true, true)).Value);
        var unsupportedStore = new Sr6CreationFoundationService(new InMemoryWorkspaceStore(), fixture.Owner);
        CollectionAssert.Contains(unsupportedStore.ConfirmFinalization(fixture.Stamp, request).Blockers.ToArray(),
            Sr6CreationFoundationBlockers.PersistenceUnavailable);
    }

    [TestMethod]
    public void Sr6_finalization_preserves_archive_and_rejects_generic_injection_or_creation_reset()
    {
        using var fixture = new Fixture();
        var request = FinalizationRequest(fixture);
        var before = fixture.Store.Get(fixture.Id).Value!;
        var prepared = Sr6CreationFinalizationRules.Prepare(before, request, out var replacement);
        Assert.IsNotNull(prepared.Value);
        Assert.IsFalse(fixture.Store.ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(fixture.Id, before.ContentRevision,
            before.Document.AuxiliaryStateDigest, replacement!).Success);
        Assert.IsNotNull(fixture.Service.ConfirmFinalization(fixture.Stamp, request).Value);
        var saved = fixture.Store.Get(fixture.Id).Value!;
        var cleared = saved.Document with { State = saved.Document.State with { AuxiliaryState = WorkspaceDocumentAuxiliaryState.Empty } };
        Assert.IsFalse(fixture.Store.ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(fixture.Id, saved.ContentRevision,
            saved.Document.AuxiliaryStateDigest, cleared).Success);
        var root = XDocument.Parse(saved.Document.Content).Root!;
        root.Element("created")!.Value = "false";
        var reset = saved.Document with { State = saved.Document.State with { Payload = root.ToString(SaveOptions.DisableFormatting) } };
        Assert.IsFalse(fixture.Store.ReplaceWorkspaceDocumentAndCheckpoint(fixture.Id, saved.ContentRevision, reset).Success);
        root.Element("created")!.Value = "true";
        root.Element("name")!.Value = "Renamed after creation";
        var renamed = saved.Document with { State = saved.Document.State with { Payload = root.ToString(SaveOptions.DisableFormatting) } };
        Assert.IsTrue(fixture.Store.ReplaceWorkspaceDocumentAndCheckpoint(fixture.Id, saved.ContentRevision, renamed).Success);
        Assert.AreEqual(saved.Document.AuxiliaryStateDigest, fixture.Store.Get(fixture.Id).Value!.Document.AuxiliaryStateDigest);
        Assert.IsNotNull(fixture.Service.LoadFinalization(fixture.Stamp, fixture.Id).Value);
        Assert.IsTrue(fixture.Service.ConfirmFinalization(fixture.Stamp, request).Value!.Replayed);
    }

    [TestMethod]
    public async Task Sr6_finalization_concurrent_operations_commit_exactly_one_revision()
    {
        using var fixture = new Fixture();
        var first = FinalizationRequest(fixture);
        var second = first with { OperationId = Guid.NewGuid() };
        var results = await Task.WhenAll(Task.Run(() => fixture.Service.ConfirmFinalization(fixture.Stamp, first)),
            Task.Run(() => fixture.Service.ConfirmFinalization(fixture.Stamp, second)));
        Assert.AreEqual(1, results.Count(result => result.Value is not null));
        var saved = fixture.Store.Get(fixture.Id).Value!;
        Assert.AreEqual(first.Binding.ContentRevision + 1, saved.ContentRevision);
        Assert.IsNotNull(saved.Document.AuxiliaryState.Sr6CreationFinalizationArchive);
    }

    [TestMethod]
    public void Sr6_finalization_does_not_promote_unresolved_equipment_or_magical_tradition()
    {
        using var fixture = new Fixture();
        var seed = SpellSeed("Priority") with { Skills = new([]), Karma = new([], [], 0),
            Knowledge = new("German", [], []), Contacts = new([]), Gear = new([new(Guid.NewGuid(), "first-aid-kit", 1)]),
            Lifestyle = new("street", 1), Spells = new(["spell-heal"]) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(seed)).Value);
        var review = fixture.Service.ReviewFinalization(fixture.Stamp, fixture.Binding).Value!;
        CollectionAssert.Contains(review.Blockers.ToArray(), "magical-tradition");
        CollectionAssert.Contains(review.Blockers.ToArray(), "equipment-runtime-stats");
        CollectionAssert.DoesNotContain(review.Blockers.ToArray(), "spell-runtime-stats");
        var request = new Sr6CreationFinalizationRequest(review.Binding, review.ReviewDigest, Guid.NewGuid(), true, true);
        Assert.IsNull(fixture.Service.ConfirmFinalization(fixture.Stamp, request).Value);
        Assert.AreEqual(review.Binding.ContentRevision, fixture.Store.Get(fixture.Id).Value!.ContentRevision);
    }

    [TestMethod]
    public void Sr6_finalization_rejects_foreign_expired_owner_and_malformed_archives()
    {
        using var owner = new RequestOwnerContextAccessor(new OwnerScope("sr6-final-a"));
        using var foreign = new RequestOwnerContextAccessor(new OwnerScope("sr6-final-b"));
        using var fixture = new Fixture(owner: owner);
        var request = FinalizationRequest(fixture);
        var stamp = fixture.Stamp;
        var other = new Sr6CreationFoundationService(fixture.Store, foreign);
        Assert.IsNull(other.ReviewFinalization(foreign.Capture(), request.Binding).Value);
        Assert.IsNull(other.ConfirmFinalization(foreign.Capture(), request).Value);
        Assert.IsNull(other.LoadFinalization(foreign.Capture(), fixture.Id).Value);
        Assert.IsNotNull(fixture.Service.ConfirmFinalization(stamp, request).Value);
        var saved = fixture.Store.Get(stamp.Owner, fixture.Id).Value!;
        var state = saved.Document.AuxiliaryState;
        var archive = state.Sr6CreationFinalizationArchive!;
        Assert.IsFalse(WorkspaceAuxiliaryStateIntegrity.IsValidShape(fixture.Id, saved.ContentRevision,
            state with { Sr6CreationFinalizationArchive = archive with { OriginalState = state } }));
        Assert.IsFalse(WorkspaceAuxiliaryStateIntegrity.IsValidShape(fixture.Id, saved.ContentRevision,
            state with { Sr6CreationFinalizationArchive = archive with { OriginalDocument = new("<character/>") } }));
        Assert.IsFalse(WorkspaceAuxiliaryStateIntegrity.IsValidShape(fixture.Id, saved.ContentRevision,
            state with { Sr6CreationFinalizationArchive = archive with { Receipt = archive.Receipt with { ContentRevision = 99 } } }));
        owner.Dispose();
        Assert.IsNull(fixture.Service.LoadFinalization(stamp, fixture.Id).Value);
        Assert.IsNull(fixture.Service.ConfirmFinalization(stamp, request).Value);
    }
}
