using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void GearUpgrade185_original_catalog_matches_without_upgrading_choices_or_history()
    {
        using var run = Import1025();
        ReviewLifestylesForGearUpgrade185(run);
        var workspace = run.Read();
        string before = JsonSerializer.Serialize(workspace);
        var draft = workspace.Document.AuxiliaryState.CharacterCreationGearDraft!;
        var context = run.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(context.TryResolveCreationGearAuthority(out var current));
        string modern = JsonSerializer.Serialize(current);
        Assert.AreNotEqual(draft.AuthorityDigest, current.AuthorityDigest);
        Assert.IsTrue(current.Options.Any(option => option.FocusSource is not null));
        Assert.IsTrue(current.Options.Any(option => option.IncludedSources is not null));
        Assert.IsTrue(CharacterCreationGearRules.MatchesRetainedCatalog(draft, current));
        var completion = new CharacterCreationGearService(run.Store, run.Resolver).LoadCompletionInputs(new(run.Id));
        Assert.IsNotNull(completion.Value, string.Join(",", completion.Blockers));
        Assert.IsTrue(context.TryResolveCreationGearAuthority(out var after));
        Assert.AreEqual(modern, JsonSerializer.Serialize(after), "Compatibility must not alter the current catalog cache.");
        Assert.AreEqual(before, JsonSerializer.Serialize(run.Read()));
    }

    [TestMethod]
    public void GearUpgrade185_changed_authority_is_not_historical_compatibility()
    {
        using var run = Import1025();
        var workspace = run.Read();
        var draft = workspace.Document.AuxiliaryState.CharacterCreationGearDraft!;
        var context = run.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(context.TryResolveCreationGearAuthority(out var current));
        string changed = CharacterCreationFinalizationDigest.ComputeUtf8("changed gear authority");
        var variants = new[]
        {
            current with { SourceDigest = changed },
            current with { RuntimeDigest = changed },
            current with { RulesDigest = changed },
            current with { ProfileDigest = changed },
            current with { SettingsProfileId = "different-profile" },
            current with { MaximumAvailability = current.MaximumAvailability + 1 },
            current with { IsAuthoritative = false }
        };
        foreach (var variant in variants)
        {
            var resealed = variant with { AuthorityDigest = CharacterCreationGearRules.ComputeAuthorityDigest(variant) };
            Assert.IsFalse(CharacterCreationGearRules.MatchesRetainedCatalog(draft, resealed));
        }
        var tampered = draft with { AuthorityDigest = changed };
        tampered = tampered with { DraftDigest = CharacterCreationGearRules.ComputeDraftDigest(tampered) };
        Assert.IsFalse(CharacterCreationGearRules.MatchesRetainedCatalog(tampered, current));
    }

    [TestMethod]
    public void GearUpgrade185_same_context_and_fresh_reader_reject_changed_source_bytes()
    {
        using var run = Import1025();
        ReviewLifestylesForGearUpgrade185(run);
        var workspace = run.Read();
        string before = JsonSerializer.Serialize(workspace);
        var draft = workspace.Document.AuxiliaryState.CharacterCreationGearDraft!;
        var context = run.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(context.TryResolveCreationGearAuthority(out var current));
        Assert.IsTrue(CharacterCreationGearRules.MatchesRetainedCatalog(draft, current));
        File.AppendAllText(Path.Combine(run.Directory, "source", "data", "gear.xml"), "\n<!-- changed gear source -->\n");
        Assert.IsFalse(context.TryResolveCreationGearAuthority(out var drifted)
            && CharacterCreationGearRules.MatchesRetainedCatalog(draft, drifted));
        var resolver = Resolver1025(run.Directory);
        var fresh = resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(fresh.TryResolveCreationGearAuthority(out var changed));
        Assert.IsFalse(CharacterCreationGearRules.MatchesRetainedCatalog(draft, changed));
        var completion = new CharacterCreationGearService(run.Store, resolver).LoadCompletionInputs(new(run.Id));
        Assert.IsNull(completion.Value);
        CollectionAssert.Contains(completion.Blockers.ToArray(), CharacterCreationGearBlockers.StaleResourcesDraft);
        Assert.AreEqual(before, JsonSerializer.Serialize(run.Read()));
    }

    [TestMethod]
    public void GearUpgrade185_changed_funding_remains_blocked_without_rebinding_history()
    {
        using var run = Import1025();
        ReviewLifestylesForGearUpgrade185(run);
        var resources = new CharacterCreationResourcesService(run.Store, run.Resolver, run.Queries);
        var state = resources.Load(new(run.Id)).Value!;
        var preview = resources.Preview(new(state.Binding, "karma:1")).Value!;
        Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));
        Assert.AreEqual(CharacterCreationResourcesOutcomes.Applied,
            resources.Confirm(new(state.Binding, "karma:1", preview.PreviewDigest, "gear-upgrade-funding", true)).Outcome);
        string before = JsonSerializer.Serialize(run.Read());
        var gear = new CharacterCreationGearService(run.Store, run.Resolver);
        // The changed funding also leaves the retained lifestyle budget stale.
        // A gear read must not silently refresh either saved choice.
        var completion = gear.LoadCompletionInputs(new(run.Id));
        Assert.IsNull(completion.Value);
        var retained = gear.Load(new(run.Id)).Value!;
        Assert.IsNotNull(retained.PendingDraft);
        Assert.AreNotEqual(retained.PendingDraft.ResourcesDraftDigest, retained.Binding.ResourcesDraftDigest);
        Assert.AreNotEqual(retained.PendingDraft.Budget.TotalStartingNuyen, retained.Budget.TotalStartingNuyen);
        var basket = retained.PendingDraft.Lines.Select(line => new CharacterCreationGearSelection(line.OptionId, line.Quantity)).ToArray();
        var review = gear.Preview(new(retained.Binding, basket)).Value!;
        Assert.IsFalse(review.CanConfirm);
        CollectionAssert.Contains(review.Blockers.ToArray(), "creation-resources-purchase-cost-authority-required");
        var request = new CharacterCreationGearConfirmRequest(retained.Binding, basket, review.PreviewDigest,
            "gear-upgrade-unreviewed-funding", false);
        Assert.AreEqual(CharacterCreationGearOutcomes.Blocked, gear.Confirm(request).Outcome);
        Assert.AreEqual(CharacterCreationGearOutcomes.Blocked, gear.Confirm(request with { ExplicitlyConfirmed = true }).Outcome,
            "Explicit confirmation cannot waive the stale upstream lifestyle budget.");
        Assert.AreEqual(before, JsonSerializer.Serialize(run.Read()));
    }

    [TestMethod]
    public void GearUpgrade185_newly_supported_choices_cannot_claim_pre_focus_authority()
    {
        using var run = Import1025();
        var workspace = run.Read();
        var draft = workspace.Document.AuxiliaryState.CharacterCreationGearDraft!;
        var context = run.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(context.TryResolveCreationGearAuthority(out var current));
        var focus = current.Options.First(option => option.IsSelectable
            && option.FocusSource is { SelectTradition: false, RequiredQuality1253: null });
        var stock = current.Options.First(option => option.IsSelectable && option.IncludedSources is { Count: > 0 });
        Guid selection = Guid.NewGuid();
        var focusSelection = new CharacterCreationFocusSelection(
            CharacterCreationFocusSelectionRules.InstanceIdFor(run.Id, selection, focus.SourceId), null,
            focus.SourceNodeDigest, focus.FocusSource!.MinimumRating, string.Empty, null, string.Empty, false, run.Id, selection);
        foreach (var choice in new[]
        {
            new CharacterCreationGearSelection(focus.OptionId, 1) { Focus = focusSelection },
            new CharacterCreationGearSelection(stock.OptionId, 1)
        })
        {
            Assert.IsTrue(CharacterCreationGearRules.TryProjectBasket([choice], current, 1_000_000m,
                out var lines, out var budget, out var blockers), string.Join(",", blockers));
            var resealed = draft with { Lines = lines, Budget = budget };
            resealed = resealed with { DraftDigest = CharacterCreationGearRules.ComputeDraftDigest(resealed) };
            Assert.IsFalse(CharacterCreationGearRules.MatchesRetainedCatalog(resealed, current), choice.OptionId);
        }
        Assert.AreEqual(JsonSerializer.Serialize(workspace), JsonSerializer.Serialize(run.Read()));
    }

    private static void ReviewLifestylesForGearUpgrade185(UpgradeRun1025 run)
    {
        var state = run.Service.Load(new(run.Id)).Value!;
        var mutation = ReviewMutation1025(state, state.AuthorityReview!.HistoricalDraft.Lifestyles);
        var preview = run.Service.Preview(new(state.Binding, mutation)).Value!;
        Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));
        var confirmed = run.Service.Confirm(new(state.Binding, mutation, preview.PreviewDigest,
            "gear-upgrade-lifestyle-review", true));
        Assert.AreEqual(CharacterCreationLifestyleOutcomes.Applied, confirmed.Outcome, string.Join(",", confirmed.Blockers));
    }
}
