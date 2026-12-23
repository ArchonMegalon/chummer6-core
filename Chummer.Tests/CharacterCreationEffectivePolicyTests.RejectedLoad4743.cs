using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void RejectedLoad4743_Final_graph_and_deltas_reject_changed_load_or_ambiguous_proof_without_assignments()
    {
        using var context = ReviewedApplyContext4637();
        string saved = JsonSerializer.Serialize(context.Store.Get(context.WorkspaceId).Value);
        // Keep the expensive genuine setup local to this test and share only its untouched proof.
        var fixture = PrepareRejectedLoad4743(context);
        AssertRejectedLoadGraphs4743(fixture, context, saved);
        AssertRejectedLoadDeltas4743(fixture, context, saved);
        AssertSame396(saved, JsonSerializer.Serialize(context.Store.Get(context.WorkspaceId).Value));
    }

    private static void AssertRejectedLoadGraphs4743(RejectedLoadCase4743 fixture, ReadyContext context, string saved)
    {
        foreach (string change in new[]
            { "weapon-owner", "clip-owner", "clip-count", "gear-quantity", "duplicate-weapons", "duplicate-gears" })
        {
            string label = "graph/" + change;
            var graph = XElement.Parse(fixture.Projection.CharacterXml, LoadOptions.PreserveWhitespace);
            var deltas = fixture.Projection.OrderedDeltas
                .Select(row => row with { SourceAnchorIds = row.SourceAnchorIds.ToArray() }).ToArray();
            var load = fixture.Request.Selections.InitialAmmunitionLoads3847!.Single();
            var weapon = graph.Element("weapons")!.Elements("weapon")
                .Single(row => row.Element("sourceid")!.Value == load.WeaponSourceId.ToString("D"));
            var gear = graph.Element("gears")!.Elements("gear")
                .Single(row => row.Element("sourceid")!.Value == load.AmmunitionSourceId.ToString("D"));
            var clip = weapon.Element("clips")!.Elements("clip").Single();
            Assert.AreEqual(gear.Element("guid")!.Value, clip.Element("id")!.Value, label);
            Assert.AreEqual("2", clip.Element("count")!.Value, label);

            switch (change)
            {
                case "weapon-owner": weapon.SetElementValue("guid", gear.Element("guid")!.Value); break;
                case "clip-owner": clip.SetElementValue("id", weapon.Element("guid")!.Value); break;
                case "clip-count": clip.SetElementValue("count", "3"); break;
                case "gear-quantity": gear.SetElementValue("qty", "11"); break;
                // Leave the original first container intact: checking only Element()
                // would miss these empty, ambiguous sibling containers.
                case "duplicate-weapons": graph.Add(new XElement("weapons")); break;
                case "duplicate-gears": graph.Add(new XElement("gears")); break;
                default: Assert.Fail("Unknown graph mutation: " + change); break;
            }

            AssertRejectedLoad4743(fixture, graph, deltas, label);
            Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(saved),
                CharacterCreationFinalizationDigest.Compute(JsonSerializer.Serialize(context.Store.Get(context.WorkspaceId).Value)), label);
        }
    }

    private static void AssertRejectedLoadDeltas4743(RejectedLoadCase4743 fixture, ReadyContext context, string saved)
    {
        foreach (string change in new[] { "target", "round-count", "anchors", "missing", "extra" })
        {
            string label = "delta/" + change;
            var graph = XElement.Parse(fixture.Projection.CharacterXml, LoadOptions.PreserveWhitespace);
            var deltas = fixture.Projection.OrderedDeltas
                .Select(row => row with { SourceAnchorIds = row.SourceAnchorIds.ToArray() }).ToArray();
            int index = Array.FindIndex(deltas, row => row.Kind == "ammunition-load");
            Assert.IsTrue(index >= 0, label);
            var load = deltas[index];
            Assert.AreEqual("2", load.AfterValue, label);
            Assert.IsTrue(load.SourceAnchorIds.Count > 0, label);

            switch (change)
            {
                case "target": deltas[index] = load with { TargetId = "wrong-load-owner4743" }; break;
                case "round-count": deltas[index] = load with { AfterValue = "3" }; break;
                case "anchors": deltas[index] = load with { SourceAnchorIds = [] }; break;
                case "missing": deltas = deltas.Where((_, position) => position != index).ToArray(); break;
                case "extra": deltas = [.. deltas, load with { Order = deltas[^1].Order + 1 }]; break;
                default: Assert.Fail("Unknown delta mutation: " + change); break;
            }

            AssertRejectedLoad4743(fixture, graph, deltas, label);
            Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(saved),
                CharacterCreationFinalizationDigest.Compute(JsonSerializer.Serialize(context.Store.Get(context.WorkspaceId).Value)), label);
        }
    }

    private static RejectedLoadCase4743 PrepareRejectedLoad4743(ReadyContext context)
    {
        // Reuse the genuine Complete/campaign fixture. Do not clear blockers,
        // synthesize assessment coverage, or replace its source execution.
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = PrepareReviewedApply4637(context, store, writes);
        var reader = new OwnerBoundCharacterCreationCompletionReader(store, prepared.Owners, context.Resolver, context.Queries);
        var loaded = Success425(reader.LoadCompletionInputsWithInitiativeSourceExecution(prepared.Owners.Capture(),
            new(context.WorkspaceId), includeLoadout: true, includeSourcebooks: true));
        var inputs = loaded.Inputs;
        var original = prepared.Original;
        var bootstrap = inputs.OriginalCharacter!.BootstrapSourceSnapshot
            .Deserialize<CharacterCreationCompletionBootstrapSnapshot>()!;
        var source = context.Resolver.TryCreateContext(original.Document.Content);
        Assert.IsNotNull(source);
        var sources = source as ICharacterSheetOwnerSourceContext;
        Assert.IsNotNull(sources);
        Assert.IsTrue(sources.TryResolveSheetNamedSource("Weapon", "Colt America L36", out var weaponSource));
        Assert.IsTrue(sources.TryResolveSheetNamedSource("Gear", "Ammo: Regular Ammo", out var ammoSource));
        Assert.IsNotNull(weaponSource);
        Assert.IsNotNull(ammoSource);
        var weapon = inputs.Loadout!.Authority.Options.Single(row => row.SourceId == weaponSource.SourceId);
        var ammo = inputs.Lifestyles.Gear.State.Authority.Options.Single(row => row.SourceId == ammoSource.SourceId);
        var request = prepared.Review.Proposal with
        {
            Selections = prepared.Review.Proposal.Selections with
            {
                Loadout = new([new(weapon.OptionId)], []),
                // Retain the saved quality basket. The separate Apply fixture adds Ambidextrous.
                QualityOptionIds = inputs.Lifestyles.Qualities.SelectedOptionIds.ToArray(),
                Gear = [new(ammo.OptionId, 10)],
                AmmunitionAssignments = null,
                InitialAmmunitionLoads3847 = [new(weapon.SourceId,
                    CharacterCreationFinalizationDigest.ComputeUtf8(weaponSource.SourceXml), ammo.SourceId,
                    CharacterCreationFinalizationDigest.ComputeUtf8(ammoSource.SourceXml)) { Rounds = 2 }]
            }
        };
        var campaign = CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Review);
        var review = Success425(CharacterCreationCompletionReviewService.Review(inputs, request,
            ruleSources: loaded.Execution, campaign: campaign));
        Assert.IsTrue(review.CompleteAssessment!.SatisfiesComplete);
        Assert.AreEqual(0, review.Blockers.Count);
        var essence = loaded.Execution.Resolve(inputs, request, CancellationToken.None);
        Assert.IsNotNull(essence);
        var authority = CharacterCreationCompleteAssessmentService.FromFullAuthority(inputs, request, essence);
        var effects = CharacterCreationSelectedEffectsConsumer.FromFull(inputs, review, authority, essence1222: essence);
        Assert.IsNotNull(effects);
        Assert.IsTrue(CharacterCreationOriginalCharacterSource.TryFromFull(inputs, out var originalSource));
        Assert.IsTrue(loaded.Execution.TryEvaluateReputation(original, bootstrap, request, originalSource!, authority,
            effects, out var execution, out string error, CancellationToken.None, campaign), error);
        Assert.IsTrue(source.TryResolveCreationDefaultStartingNuyen(out var cash));
        Assert.IsNotNull(cash);
        var projection = Success425(CharacterCreationCompletionFinalizationProjector.Project(original, bootstrap, inputs,
            review, cash, new(cash.AuthorityDigest, cash.Dice * 3), ruleSources: loaded.Execution, campaign: campaign));
        Assert.IsNull(request.Selections.AmmunitionAssignments);
        Assert.AreEqual(0, projection.OrderedDeltas.Count(row => row.Kind == "ammunition-assignment"));
        Assert.AreEqual(1, projection.OrderedDeltas.Count(row => row.Kind == "ammunition-load"));
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        var fixture = new RejectedLoadCase4743(original, bootstrap, request, execution!, projection);
        AssertAcceptedLoad4743(fixture);
        return fixture;
    }

    private static void AssertRejectedLoad4743(RejectedLoadCase4743 fixture, XElement graph,
        IReadOnlyList<CharacterCreationFinalizationDelta> deltas, string label)
    {
        Assert.IsFalse(fixture.Execution.TryEvaluateFinalGraph(fixture.Original, fixture.Bootstrap, fixture.Request,
            graph, deltas, out var finish, out string error), label);
        Assert.IsNull(finish, label);
        Assert.AreEqual("creation_reputation_final_graph_mismatch", error, label);
        // Failed handoffs must leave the privately compiled proof usable.
        AssertAcceptedLoad4743(fixture, label);
    }

    private static void AssertAcceptedLoad4743(RejectedLoadCase4743 fixture, string label = "fixture")
        => Assert.IsTrue(fixture.Execution.TryEvaluateFinalGraph(fixture.Original, fixture.Bootstrap, fixture.Request,
            XElement.Parse(fixture.Projection.CharacterXml, LoadOptions.PreserveWhitespace),
            fixture.Projection.OrderedDeltas, out _, out string error), label + ": " + error);

    private sealed record RejectedLoadCase4743(WorkspaceStoredDocument Original,
        CharacterCreationCompletionBootstrapSnapshot Bootstrap, CharacterCreationCompletionReviewRequest Request,
        CharacterCreationReputationEffectsExecution Execution, CharacterCreationCompletionFinalizationProjection Projection);
}
