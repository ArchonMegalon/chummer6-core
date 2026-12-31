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
    public void Complex_form_completion_guidance_preserves_historical_catalog_bytes_and_authority()
    {
        var catalog = Sr6CreationComplexFormRules.Catalog();
        Assert.HasCount(71, catalog);
        var historical = catalog.Select(HistoricalComplexFormOption).ToArray();
        CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(historical), JsonSerializer.SerializeToUtf8Bytes(catalog));
        Assert.AreEqual(Sr6CreationFoundationIntegrity.Digest(historical), Sr6CreationFoundationIntegrity.Digest(catalog));
        foreach (var option in catalog)
        {
            Assert.IsFalse(option.RuntimeStatsAvailable, option.Id);
            Assert.AreEqual("complex-form-runtime-stats", option.CompletionBlocker, option.Id);
            Assert.AreEqual(option.CompletionBlocker, Sr6CreationComplexFormRules.GetCompletionBlocker(option.Id));
            var restored = JsonSerializer.Deserialize<Sr6CreationComplexFormOption>(JsonSerializer.Serialize(option))!;
            Assert.AreEqual(option, restored);
            Assert.IsFalse(restored.RuntimeStatsAvailable, option.Id);
        }
        Assert.AreEqual("sr6_core_de_2024:p189", catalog.Single(row => row.Id == "editor").SourceAnchorId);
        Assert.AreEqual("sr6_core_de_2024:p189,201", catalog.Single(row => row.Id == "emulate-autosoft-targeting").SourceAnchorId);
    }

    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Complex_form_completion_guidance_preserves_historical_selection_and_preview_digests(string method)
    {
        using var fixture = new Fixture(method);
        var foundation = fixture.Preview(FormSeed(method));
        var selection = new Sr6CreationComplexFormSelection([new("emulate-autosoft-targeting", "Ares Alpha"), new("editor")]);
        Assert.IsTrue(Sr6CreationFoundationIntegrity.TryFreezeComplexForms(selection, out var frozen));
        var preview = Sr6CreationComplexFormRules.Evaluate(foundation, selection).Value!;
        Assert.IsNotNull(preview);
        string historicalAuthority = Sr6CreationFoundationIntegrity.Digest(new
        {
            Schema = "chummer.sr6.creation-complex-forms.v1", Sr6CreationComplexFormRules.SourceAnchor,
            Sr6CreationFoundationRules.CoreSourceSha256,
            Catalog = Sr6CreationComplexFormRules.Catalog().Select(HistoricalComplexFormOption).ToArray(),
            TalentAuthority = foundation.TalentAllocation!.AuthorityDigest, Selection = frozen,
            cost = preview.CharacterPointCost, free = preview.FreeSlotsUsed
        });
        Assert.AreEqual(historicalAuthority, preview.AuthorityDigest);
        var historical = new
        {
            Forms = preview.Forms.Select(row => new
            {
                Choice = new { row.Choice.CatalogId, row.Choice.Subject }, row.SourceName,
                row.SourceAnchorId, row.SubjectNeedsGmReview
            }).ToArray(),
            preview.Limit, preview.SlotsRemaining, preview.FreeSlotsUsed, preview.CharacterPointCost,
            preview.AuthorityDigest, preview.SourceAnchorIds
        };
        CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(historical), JsonSerializer.SerializeToUtf8Bytes(preview));
        Assert.AreEqual(Sr6CreationFoundationIntegrity.Digest(historical), Sr6CreationFoundationIntegrity.Digest(preview));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("Editor")]
    [DataRow("editor\n")]
    [DataRow("sr5-form")]
    [DataRow("unadmitted-future-form")]
    [DataRow("emulate-arbitrary-program")]
    public void Complex_form_completion_unknown_ids_and_injected_flags_fail_closed(string? id)
    {
        var option = new Sr6CreationComplexFormOption(id!, "Editor", "sr6_core_de_2024:p189");
        Assert.IsFalse(option.RuntimeStatsAvailable);
        Assert.AreEqual("complex-form-runtime-stats", Sr6CreationComplexFormRules.GetCompletionBlocker(id));
        var preview = ComplexFormCompletionPreview(new Sr6CreationComplexFormValue(new(id!), option.SourceName, option.SourceAnchorId, false));
        Assert.AreEqual(option.CompletionBlocker, Sr6CreationComplexFormProfiles.GetCompletionBlocker(preview));
        string injected = JsonSerializer.Serialize(option).TrimEnd('}') + ",\"RuntimeStatsAvailable\":true,\"CompletionBlocker\":null}";
        var restored = JsonSerializer.Deserialize<Sr6CreationComplexFormOption>(injected)!;
        Assert.IsFalse(restored.RuntimeStatsAvailable);
        Assert.AreEqual("complex-form-runtime-stats", restored.CompletionBlocker);
    }

    [TestMethod]
    public void Complex_form_completion_distinguishes_absent_empty_and_malformed_selections()
    {
        Assert.IsNull(Sr6CreationComplexFormProfiles.GetCompletionBlocker(null));
        Assert.IsNull(Sr6CreationComplexFormProfiles.GetCompletionBlocker(ComplexFormCompletionPreview()));
        foreach (var preview in new[]
        {
            ComplexFormCompletionPreview() with { Forms = null! },
            ComplexFormCompletionPreview((Sr6CreationComplexFormValue)null!),
            ComplexFormCompletionPreview(new Sr6CreationComplexFormValue(null!, "Editor", "sr6_core_de_2024:p189", false)),
            ComplexFormCompletionPreview(new Sr6CreationComplexFormValue(new("editor"), "Editor", "sr6_core_de_2024:p189", false))
        })
            Assert.AreEqual("complex-form-runtime-stats", Sr6CreationComplexFormProfiles.GetCompletionBlocker(preview));
    }

    [TestMethod]
    public void Complex_form_completion_absent_selection_still_requires_mandatory_review()
    {
        using var fixture = new Fixture();
        var selection = ComplexFormCompletionSelection("Priority") with { ComplexForms = null };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
        var review = fixture.Service.ReviewFinalization(fixture.Stamp, fixture.Binding).Value!;
        Assert.IsFalse(review.CanFinalize);
        CollectionAssert.AreEqual(new[] { "forms" }, review.Blockers.ToArray());
        selection = selection with { ComplexForms = new([]) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
        var ready = fixture.Service.ReviewFinalization(fixture.Stamp, fixture.Binding).Value!;
        Assert.IsTrue(ready.CanFinalize, string.Join(",", ready.Blockers));
    }

    [TestMethod]
    public void Complex_form_completion_matches_cold_projector_and_finalization_for_every_catalog_option()
    {
        using var fixture = new Fixture();
        foreach (var batch in Sr6CreationComplexFormRules.Catalog().Chunk(8))
        {
            var selection = ComplexFormCompletionSelection("Priority") with
            {
                ComplexForms = new(batch.Select(row => new Sr6CreationComplexFormChoice(row.Id,
                    row.SubjectKind is null ? null : "GM-reviewed model")).ToArray())
            };
            Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
            var cold = new Sr6CreationFoundationService(new FileWorkspaceStore(fixture.Directory), fixture.Owner);
            var state = cold.Load(fixture.Stamp, fixture.Id).Value!;
            var projection = cold.ProjectCharacter(fixture.Stamp, state.Binding).Value!;
            string? blocker = Sr6CreationComplexFormProfiles.GetCompletionBlocker(state.Selection!.ComplexForms);
            Assert.AreEqual("complex-form-runtime-stats", blocker);
            CollectionAssert.Contains(projection.IncompleteDomains.ToArray(), blocker);
            var review = cold.ReviewFinalization(fixture.Stamp, state.Binding).Value!;
            CollectionAssert.AreEqual(new[] { blocker }, review.Blockers.ToArray());
            Assert.IsFalse(review.CanFinalize);
            var forms = XDocument.Parse(projection.Document.Content).Root!.Element("complexforms")!.Elements().ToArray();
            Assert.AreEqual(batch.Length, forms.Length);
            foreach (var option in batch)
            {
                var form = forms.Single(row => row.Element("sr6id")!.Value == option.Id);
                Assert.AreEqual(option.SourceAnchorId, form.Element("source")!.Value);
                Assert.AreEqual(option.SourceName, form.Element("name")!.Value);
                Assert.AreEqual(option.SubjectKind is not null, (bool)form.Element("sr6gmreviewrequired")!);
                CollectionAssert.AreEqual(new[] { "guid", "sr6id", "name", "extra", "source", "sr6gmreviewrequired" },
                    form.Elements().Select(row => row.Name.LocalName).ToArray());
                Assert.AreEqual(option.CompletionBlocker, blocker);
            }
        }
    }

    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Complex_form_completion_keeps_editor_blocked_and_draft_save_edit_remove_and_receipts_intact(string method)
    {
        using var fixture = new Fixture(method);
        var selection = ComplexFormCompletionSelection(method) with { ComplexForms = new([new("editor")]) };
        var request = fixture.Request(selection);
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, request).Value);
        var saved = fixture.Store.Get(fixture.Id).Value!;
        byte[] savedBytes = JsonSerializer.SerializeToUtf8Bytes(saved);
        string savedDigest = Sr6CreationFoundationIntegrity.Digest(saved);
        var review = fixture.Service.ReviewFinalization(fixture.Stamp, fixture.Binding).Value!;
        CollectionAssert.AreEqual(new[] { "complex-form-runtime-stats" }, review.Blockers.ToArray());
        Assert.IsFalse(review.CanFinalize);
        byte[] reviewBytes = JsonSerializer.SerializeToUtf8Bytes(review);
        var blocked = fixture.Service.ConfirmFinalization(fixture.Stamp,
            new(review.Binding, review.ReviewDigest, Guid.NewGuid(), true, true));
        Assert.IsNull(blocked.Value);
        CollectionAssert.Contains(blocked.Blockers.ToArray(), "complex-form-runtime-stats");

        var cold = new Sr6CreationFoundationService(new FileWorkspaceStore(fixture.Directory), fixture.Owner);
        var state = cold.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.AreEqual(request.PreviewDigest, state.Selection!.PreviewDigest);
        Assert.IsTrue(cold.Confirm(fixture.Stamp, request).Value!.Replayed);
        Assert.IsFalse(state.ComplexFormOptions!.Single(row => row.Id == "editor").RuntimeStatsAvailable);
        CollectionAssert.AreEqual(savedBytes, JsonSerializer.SerializeToUtf8Bytes(fixture.Store.Get(fixture.Id).Value!));
        Assert.AreEqual(savedDigest, Sr6CreationFoundationIntegrity.Digest(fixture.Store.Get(fixture.Id).Value!));
        CollectionAssert.AreEqual(reviewBytes, JsonSerializer.SerializeToUtf8Bytes(cold.ReviewFinalization(fixture.Stamp, state.Binding).Value!));

        selection = selection with { ComplexForms = new([new("emulate-autosoft-targeting", "Ares Alpha")]) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
        selection = selection with { ComplexForms = new([new("emulate-autosoft-targeting", "HK-227")]) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
        state = cold.Load(fixture.Stamp, fixture.Id).Value!;
        var edited = state.Selection!.ComplexForms!.Forms.Single();
        Assert.AreEqual("HK-227", edited.Choice.Subject);
        Assert.IsTrue(edited.SubjectNeedsGmReview);
        CollectionAssert.AreEqual(new[] { "complex-form-runtime-stats" },
            cold.ReviewFinalization(fixture.Stamp, state.Binding).Value!.Blockers.ToArray());

        selection = selection with { ComplexForms = new([]) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(selection)).Value);
        state = cold.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.HasCount(0, state.Selection!.ComplexForms!.Forms);
        Assert.IsNull(Sr6CreationComplexFormProfiles.GetCompletionBlocker(state.Selection.ComplexForms));
        var ready = cold.ReviewFinalization(fixture.Stamp, state.Binding).Value!;
        Assert.IsTrue(ready.CanFinalize, string.Join(",", ready.Blockers));
        var finish = new Sr6CreationFinalizationRequest(ready.Binding, ready.ReviewDigest, Guid.NewGuid(), true, true);
        var result = cold.ConfirmFinalization(fixture.Stamp, finish);
        Assert.IsNotNull(result.Value, string.Join(",", result.Blockers));
        var receipt = result.Value.Receipt;
        byte[] receiptBytes = JsonSerializer.SerializeToUtf8Bytes(receipt);
        CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(new
        {
            receipt.Command, receipt.ContentRevision, receipt.SavedRevision, receipt.DocumentDigest, receipt.ReceiptDigest
        }), receiptBytes);
        _ = Sr6CreationComplexFormRules.Catalog();
        var reopened = new Sr6CreationFoundationService(new FileWorkspaceStore(fixture.Directory), fixture.Owner);
        CollectionAssert.AreEqual(receiptBytes, JsonSerializer.SerializeToUtf8Bytes(reopened.LoadFinalization(fixture.Stamp, fixture.Id).Value!));
        Assert.IsTrue(reopened.ConfirmFinalization(fixture.Stamp, finish).Value!.Replayed);
        Assert.AreEqual(ready.Document.Content, fixture.Store.Get(fixture.Id).Value!.Document.Content);
    }

    private static object HistoricalComplexFormOption(Sr6CreationComplexFormOption option)
        => new { option.Id, option.SourceName, option.SourceAnchorId, option.SubjectKind };

    private static Sr6CreationComplexFormPreview ComplexFormCompletionPreview(params Sr6CreationComplexFormValue[] forms)
        => new(forms, 0, 0, 0, 0, string.Empty, []);

    private static Sr6CreationFoundationSelection ComplexFormCompletionSelection(string method)
        => FormSeed(method) with
        {
            Skills = new([]), Karma = new([], [], 0), Knowledge = new("German", [], []),
            Contacts = new([]), Gear = new([]), Lifestyle = new("street", 1), ComplexForms = new([])
        };

    [TestMethod]
    [DataRow("Priority")]
    [DataRow("SumtoTen")]
    [DataRow("PointBuy")]
    public void Complex_forms_use_edition_catalog_and_correct_budget_then_cold_reopen(string method)
    {
        using var fixture = new Fixture(method);
        var selection = FormSeed(method) with { ComplexForms = new([
            new("editor"), new("diffusion-firewall"), new("emulate-toolbox")]) };
        var before = fixture.Store.Get(fixture.Id).Value!;
        var preview = fixture.Preview(selection);
        Assert.AreEqual(3, preview.ComplexForms!.Forms.Count);
        Assert.AreEqual(method == "PointBuy" ? 6 : 8, preview.ComplexForms.Limit);
        Assert.AreEqual(method == "PointBuy" ? 0 : 3, preview.ComplexForms.FreeSlotsUsed);
        Assert.AreEqual(method == "PointBuy" ? 6 : 0, preview.ComplexForms.CharacterPointCost);
        if (method == "PointBuy")
        {
            Assert.AreEqual(24, preview.PointBuy!.PointsSpent);
            Assert.AreEqual(76, preview.PointBuy.PointsRemaining);
            Assert.AreEqual(6, preview.PointBuy.ComplexFormCost);
        }
        var request = fixture.Request(selection);
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, request).Value);
        var coldStore = new FileWorkspaceStore(fixture.Directory);
        var cold = new Sr6CreationFoundationService(coldStore, fixture.Owner);
        var state = cold.Load(fixture.Stamp, fixture.Id).Value!;
        Assert.AreEqual(preview.PreviewDigest, state.Selection!.PreviewDigest);
        Assert.AreEqual(before.Document.Content, coldStore.Get(fixture.Id).Value!.Document.Content);
        Assert.IsTrue(cold.Confirm(fixture.Stamp, request).Value!.Replayed);
        Assert.AreEqual(2L, coldStore.Get(fixture.Id).Value!.ContentRevision);
        Assert.HasCount(71, state.ComplexFormOptions!);
        Assert.IsNull(cold.Preview(fixture.Stamp, state.Binding, selection with
            { TalentAllocation = null }).Value, "No free forms from an absent talent budget.");
    }

    [TestMethod]
    public void Complex_form_variants_have_distinct_source_identities_and_subject_validation()
    {
        using var fixture = new Fixture();
        var seed = FormSeed("Priority");
        var catalog = Sr6CreationComplexFormRules.Catalog();
        Assert.AreEqual(catalog.Count, catalog.Select(row => row.Id).Distinct().Count());
        // Every option goes through real foundation validation, including the
        // closed action/program variants and GM-reviewed weapon/drone subjects.
        foreach (var option in catalog)
        {
            var choice = new Sr6CreationComplexFormChoice(option.Id, option.SubjectKind is null ? null : "GM model");
            var preview = fixture.Preview(seed with { ComplexForms = new([choice]) });
            var value = preview.ComplexForms!.Forms.Single();
            Assert.AreEqual(option.SourceName, value.SourceName);
            Assert.AreEqual(option.SourceAnchorId, value.SourceAnchorId);
            Assert.AreEqual(option.SubjectKind is not null, value.SubjectNeedsGmReview);
        }
        var choices = new Sr6CreationComplexFormChoice[] { new("diffusion-firewall"), new("diffusion-attack"),
            new("emulate-overclock-matrix-search"), new("emulate-overclock-hide"),
            new("emulate-autosoft-targeting", "Ares Alpha"), new("emulate-autosoft-targeting", "HK-227") };
        Assert.AreEqual(6, fixture.Preview(seed with { ComplexForms = new(choices) }).ComplexForms!.Forms.Count);
        Assert.AreEqual(fixture.Preview(seed with { ComplexForms = new(choices) }).PreviewDigest,
            fixture.Preview(seed with { ComplexForms = new(choices.Reverse().ToArray()) }).PreviewDigest);
        foreach (var bad in new Sr6CreationComplexFormChoice[][] {
            [new("editor"), new("editor")], [new("editor", "fake variant")],
            [new("emulate-autosoft-targeting")], [new("emulate-autosoft-targeting", " ")],
            [new("emulate-autosoft-targeting", "Ares Alpha"), new("emulate-autosoft-targeting", "ares alpha")],
            [new("sr5-form")], [new("Editor")], [new("editor\n")],
            [new("emulate-autosoft-targeting", "e\u0301")], [null!] })
            Assert.IsNull(fixture.Service.Preview(fixture.Stamp, fixture.Binding, seed with { ComplexForms = new(bad) }).Value);
        Assert.IsNull(fixture.Service.Preview(fixture.Stamp, fixture.Binding, seed with { ComplexForms = new(null!) }).Value);
        Assert.AreEqual(1L, fixture.Store.Get(fixture.Id).Value!.ContentRevision);
    }

    [TestMethod]
    public void Complex_form_caps_cp_and_talent_are_checked_without_silent_loss()
    {
        using var fixture = new Fixture("PointBuy");
        var seed = FormSeed("PointBuy");
        var choices = Sr6CreationComplexFormRules.Catalog().Take(7)
            .Select(row => new Sr6CreationComplexFormChoice(row.Id)).ToArray();
        CollectionAssert.Contains(fixture.Service.Preview(fixture.Stamp, fixture.Binding,
            seed with { ComplexForms = new(choices) }).Blockers.ToArray(), Sr6CreationComplexFormBlockers.LimitExceeded);
        var full = seed with { PointBuy = new(20, 20, 2, 2), ComplexForms = new([new("editor")]) };
        CollectionAssert.Contains(fixture.Service.Preview(fixture.Stamp, fixture.Binding, full).Blockers.ToArray(),
            Sr6CreationPointBuyBlockers.BudgetExceeded);
        var exact = fixture.Preview(full with { PointBuy = new(20, 20, 2, 0) });
        Assert.AreEqual(100, exact.PointBuy!.PointsSpent);
        Assert.IsTrue(exact.PointBuy.AllCharacterPointsSpent);
        Assert.AreEqual(2, exact.PointBuy.ComplexFormCost);
        var savedChoice = seed with { ComplexForms = new(choices.Take(3).ToArray()) };
        Assert.IsNotNull(fixture.Service.Confirm(fixture.Stamp, fixture.Request(savedChoice)).Value);
        Assert.IsNull(fixture.Service.Preview(fixture.Stamp, fixture.Binding, savedChoice with { Attributes = EmptyAttributes() }).Value);
        Assert.AreEqual(3, fixture.Service.Load(fixture.Stamp, fixture.Id).Value!.Selection!.ComplexForms!.Forms.Count);
        var mundane = PointBuy() with { Attributes = EmptyAttributes(), TalentAllocation = new(0), ComplexForms = new([]) };
        CollectionAssert.Contains(fixture.Service.Preview(fixture.Stamp, fixture.Binding, mundane).Blockers.ToArray(),
            Sr6CreationComplexFormBlockers.TalentRequired);
    }

    [TestMethod]
    public void Complex_form_freeze_detaches_lists_and_load_rejects_redigested_cost_forgery()
    {
        using var fixture = new Fixture("PointBuy");
        var mutable = new List<Sr6CreationComplexFormChoice> { new("editor") };
        var seed = FormSeed("PointBuy") with { ComplexForms = new(mutable) };
        var quote = fixture.Preview(seed);
        mutable.Add(new("cleaner"));
        Assert.AreEqual(1, quote.Selection.ComplexForms!.Choices.Count);
        var request = fixture.Request(quote.Selection);
        var saved = fixture.Store.Get(fixture.Id).Value!;
        Assert.IsTrue(Sr6CreationFoundationRules.TryBuild(saved, request, out var candidate, out var decision));
        var forgedQuote = decision.Preview with { ComplexForms = decision.Preview.ComplexForms! with { CharacterPointCost = 0 } };
        forgedQuote = forgedQuote with { PreviewDigest = Sr6CreationFoundationIntegrity.PreviewDigest(forgedQuote) };
        var forged = decision with { Preview = forgedQuote, Command = request with { PreviewDigest = forgedQuote.PreviewDigest } };
        forged = forged with { DecisionDigest = Sr6CreationFoundationIntegrity.DecisionDigest(forged) };
        var state = candidate.AuxiliaryState with { Sr6CreationFoundationDecisions = [forged] };
        Assert.IsTrue(Sr6CreationFoundationIntegrity.IsValidLedger(fixture.Id, 2, state));
        Assert.IsNull(Sr6CreationFoundationRules.Load(saved with { ContentRevision = 2, SavedRevision = 2,
            Document = candidate with { State = candidate.State with { AuxiliaryState = state } } }).Value);
    }

    private static Sr6CreationFoundationSelection FormSeed(string method)
        => (method == "PointBuy" ? PointBuy(talent: "technomancer") with { PointBuy = new(0, 0, 2, 0) }
            : Ranked("talent", "A") with { TalentId = "technomancer" }) with
        { Attributes = Spend(EmptyAttributes(), "Resonance", 0, 2), TalentAllocation = new(0) };
}
