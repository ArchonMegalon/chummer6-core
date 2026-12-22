using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Ready695 = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;
using Owners695 = Chummer.Tests.CharacterCreationAttributesServiceTests.AllocationOwners;
using C695 = Chummer.Contracts.Characters.CharacterCreationCompleteCoverage;
using K695 = Chummer.Contracts.Characters.CharacterCreationCompleteObligationKind;
using O695 = Chummer.Contracts.Characters.CharacterCreationConsumerPolicyOperation;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    // Authored, UNEXECUTED. This tests the mechanics slice. PrivateWire674 remains
    // the unchanged strict Complete acceptance gate; this is not a Career proof.
    [TestMethod]
    public void Mechanics695_Strict674_ordinary_character_executes_mechanics_and_retained_sources()
    {
        using var context = Ready695.Create(includeGearReview: true, includeNonEmptyPurchases: true,
            qualityName: "Ambidextrous", prepareSource: _ => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var owners = new Owners695();
        var original = store.Get(context.WorkspaceId).Value!;
        string before = CharacterCreationFinalizationDigest.Compute(original);
        var prepared = Prepare695(context, store, owners);
        var request = Request695(prepared.Inputs);
        Assert.IsTrue(request.Selections.SkillAllocations.Count > 0);
        Assert.IsTrue(request.Selections.QualityOptionIds.Count > 0);
        Assert.IsTrue(request.Selections.Gear.Count > 0);
        Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(prepared.Inputs.Skills.Authority.AuthorityDigest));
        Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(prepared.Inputs.RuleSourceCaptureDigest));
        var full = Review695(prepared, request);
        AssertMechanics695(full.CompleteAssessment!);

        // Exercise the actual source-compiled presence effect. Ambidextrous is a
        // zero-valued improvement whose mechanical output is a changed modifier.
        Assert.IsTrue(CharacterCreationLegacySourceProjector.TryProjectCompletionQualityEffects(
            full.UpstreamBudget!.Qualities.Qualities.Selections, out var effects));
        var hands = effects.Where(row => row.ImprovementType == "Ambidextrous").ToArray();
        Assert.AreEqual(1, hands.Length);
        Assert.AreEqual(0m, hands[0].Value);
        Assert.IsTrue(CharacterCreationActionPoolRules695.TryEvaluateHandedness("Right",
            hands.Select(_ => true).ToArray(), out var ambidextrous));
        Assert.IsTrue(CharacterCreationActionPoolRules695.TryEvaluateHandedness("Right", [], out var ordinary));
        Assert.AreEqual(-2, ordinary!.LeftHandModifier);
        Assert.AreEqual(0, ambidextrous!.LeftHandModifier);
        Assert.IsTrue(ambidextrous.Ambidextrous);
        Assert.IsTrue(full.Skills!.Skills.Any(row => row.IsNativeLanguage));

        byte[] privateInputs = prepared.Execution.ExportPrivateInputs();
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
            privateInputs, prepared.Inputs.RuleSourceCaptureDigest!, out var restored));
        System.IO.Directory.Delete(Path.Combine(context.Directory, "source"), recursive: true);
        Assert.IsNull(context.Resolver.TryCreateContext(original.Document.Content));
        var cold = Review695(new(prepared.Inputs, new(restored!, context.Queries)), request);
        AssertMechanics695(cold.CompleteAssessment!);
        CollectionAssert.AreEqual(MechanicsRows695(full.CompleteAssessment!).Select(row => row.EvaluationDigest).ToArray(),
            MechanicsRows695(cold.CompleteAssessment!).Select(row => row.EvaluationDigest).ToArray());
        Assert.AreEqual(JsonSerializer.Serialize(full.Skills), JsonSerializer.Serialize(cold.Skills));
        Assert.AreEqual(JsonSerializer.Serialize(full.Balances), JsonSerializer.Serialize(cold.Balances));
        Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(
            FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries).Get(context.WorkspaceId).Value!));
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    [TestMethod]
    public void Mechanics695_Legal_candidate_edit_reexecutes_real_attributes_and_skill_ratings()
    {
        using var context = Ready695.Create(includeGearReview: true, includeNonEmptyPurchases: true,
            qualityName: "Ambidextrous", prepareSource: _ => { });
        var prepared = Prepare695(context, context.Store, new Owners695());
        var original = context.Store.Get(context.WorkspaceId).Value!;
        string before = CharacterCreationFinalizationDigest.Compute(original);
        var request = Request695(prepared.Inputs);
        var baseline = Review695(prepared, request);
        AssertMechanics695(baseline.CompleteAssessment!);
        var pistols = prepared.Inputs.Skills.Authority.ActiveSkills.Single(row => row.Name == "Pistols");
        var changed = request with
        {
            Selections = request.Selections with
            {
                ChangeableAttributeIds = ["AGI"],
                AttributeAllocations = request.Selections.AttributeAllocations.Where(row => row.AttributeId != "AGI")
                    .Append(new CharacterCreationAttributeAllocation("AGI", 1, 0)).ToArray(),
                SkillAllocations = request.Selections.SkillAllocations.Append(
                    new CharacterCreationSkillAllocation(pistols.SourceSkillId, CharacterCreationSkillKinds.Active, 2, null, false)).ToArray()
            }
        };
        var locked = CharacterCreationCompletionReviewService.Review(prepared.Inputs,
            changed with { Selections = changed.Selections with { ChangeableAttributeIds = [] } },
            ruleSources: prepared.Execution);
        Assert.IsNotNull(locked.Value);
        CollectionAssert.Contains(locked.Blockers.ToArray(), CharacterCreationCompletionReviewSchemas.SelectionPreservationConflict);
        AssertNoMechanics695(locked.Value!.CompleteAssessment);
        var evaluated = Review695(prepared, changed);
        AssertMechanics695(evaluated.CompleteAssessment!);
        Assert.AreEqual(2, evaluated.Skills!.Skills.Single(row => row.SourceSkillId == pistols.SourceSkillId).EffectiveRating);
        Assert.AreEqual(2, evaluated.Skills.Attributes.Attributes.Single(row => row.AttributeId == "AGI").Current);
        Assert.AreEqual(baseline.Skills!.ActiveSkillPointBudget.Used + 2, evaluated.Skills.ActiveSkillPointBudget.Used);
        CollectionAssert.AreEqual(request.Selections.SkillAllocations.ToArray(),
            evaluated.Request.Selections.SkillAllocations.Where(row => row.SourceSkillId != pistols.SourceSkillId).ToArray());
        CollectionAssert.AreEqual(request.Selections.QualityOptionIds.ToArray(), evaluated.Request.Selections.QualityOptionIds.ToArray());
        CollectionAssert.AreEqual(request.Selections.Gear.ToArray(), evaluated.Request.Selections.Gear.ToArray());
        Assert.AreNotEqual(MechanicsRows695(baseline.CompleteAssessment!).First().EvaluationDigest,
            MechanicsRows695(evaluated.CompleteAssessment!).First().EvaluationDigest);
        Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(context.Store.Get(context.WorkspaceId).Value!));
    }

    [TestMethod]
    public void Mechanics695_Missing_execution_wrong_source_owner_and_changed_candidate_cannot_borrow_coverage()
    {
        using var context = Ready695.Create(includeGearReview: true, includeNonEmptyPurchases: true,
            qualityName: "Ambidextrous", prepareSource: _ => { });
        var owners = new Owners695();
        var prepared = Prepare695(context, context.Store, owners);
        var request = Request695(prepared.Inputs);
        AssertMechanics695(Review695(prepared, request).CompleteAssessment!);
        Assert.IsNull(CharacterCreationCompletionReviewService.Review(prepared.Inputs, request).Value);
        var reader = new OwnerBoundCharacterCreationCompletionReader(context.Store, owners, context.Resolver, context.Queries);
        var stamp = owners.Capture();
        owners.Set(stamp.Owner);
        Assert.IsNull(reader.LoadCompletionInputsWithPurchaseSourceExecution(stamp, new(context.WorkspaceId),
            includeLoadout: true).Value);
        Assert.AreEqual(0, owners.ActiveLeases);

        var altered = request with { Selections = request.Selections with
            { AttributeAllocations = [new("BOD", int.MaxValue, 0)] } };
        AssertNoMechanics695(CharacterCreationCompletionReviewService.Review(prepared.Inputs, altered,
            ruleSources: prepared.Execution).Value?.CompleteAssessment);
        var mismatchedCapture = request with { RuleSourceCaptureDigest = CharacterCreationFinalizationDigest.ComputeUtf8("wrong-695") };
        AssertNoMechanics695(CharacterCreationCompletionReviewService.Review(prepared.Inputs, mismatchedCapture,
            ruleSources: prepared.Execution).Value?.CompleteAssessment);
        byte[] bytes = prepared.Execution.ExportPrivateInputs();
        bytes[^1] ^= 1;
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
            bytes, prepared.Inputs.RuleSourceCaptureDigest!, out _));

        var original = context.Store.Get(context.WorkspaceId).Value!;
        string path = Path.Combine(context.Directory, "source", "data", "qualities.xml");
        var source = XDocument.Load(path);
        source.Root!.Element("qualities")!.Elements("quality")
            .Single(row => row.Element("name")?.Value == "Ambidextrous").SetElementValue("karma", "5");
        source.Save(path);
        string root = Path.Combine(context.Directory, "source");
        var changedResolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
        Assert.IsTrue(changedResolver.TryCaptureRuleSources(original.Document.Content, out var changedCapture));
        Assert.AreNotEqual(prepared.Inputs.RuleSourceCaptureDigest, changedCapture!.IntegrityDigest);
        AssertNoMechanics695(CharacterCreationCompletionReviewService.Review(prepared.Inputs, request,
            ruleSources: new(changedCapture, context.Queries)).Value?.CompleteAssessment);
    }

    [TestMethod]
    public void Mechanics695_Unexecuted_active_original_effect_stays_unresolved()
    {
        // Existing improvements correctly prevent ordinary draft creation. Start
        // with admitted choices, then exercise the mechanics graph evaluator's
        // original-effect boundary directly, without inventing draft authority.
        using var context = Ready695.Create(includeGearReview: true, includeNonEmptyPurchases: true,
            qualityName: "Ambidextrous", prepareSource: _ => { });
        var prepared = Prepare695(context, context.Store, new Owners695());
        var request = Request695(prepared.Inputs);
        var evaluated = Review695(prepared, request);
        AssertMechanics695(evaluated.CompleteAssessment!);
        var original = context.Store.Get(context.WorkspaceId).Value!;
        string before = CharacterCreationFinalizationDigest.Compute(original);
        var graph = XDocument.Parse(original.Document.Content).Root!;
        var deltas = new List<CharacterCreationFinalizationDelta>();
        int order = 0;
        string seed = evaluated.ReviewDigest;
        graph.Add(CharacterCreationFinalizationProjector.BuildAttributes(
            evaluated.Skills!.Attributes.Attributes, deltas, ref order));
        graph.Add(CharacterCreationFinalizationProjector.BuildSkills(
            evaluated.Skills.Skills, evaluated.Skills.SkillGroups, prepared.Inputs.Skills.SelectedActiveSkillPoints,
            prepared.Inputs.Skills.SelectedSkillGroupPoints, seed, deltas, ref order));
        var qualities = evaluated.UpstreamBudget!.Qualities.Qualities;
        graph.Add(new XElement("qualities"));
        foreach (var quality in qualities.Selections)
        {
            Assert.IsTrue(CharacterCreationLegacySourceProjector.TryBuildQualityGraph(quality, seed,
                out var nodes, out var improvements));
            graph.Element("qualities")!.Add(nodes);
            graph.Element("improvements")!.Add(improvements);
        }
        var source = context.Resolver.TryCreateContext(original.Document.Content)!;
        Assert.IsTrue(source.TryResolveCareerReputationSettings(out var settings, out _));
        Assert.IsTrue(CharacterCareerReputationProjector.TryEvaluateGraph(graph, settings!,
            CharacterCareerReputationProjector.CharacterReputationPhase.Creation, out var reputation, out _));
        // This pure graph fixture has no priced effects. Domain receipt strings
        // cannot authorize an unknown original or an unowned Ambidextrous row.
        var consumers = new Mechanics695Execution.DomainExecutions(null, "", "", "", "", "", reputation!,
            evaluated.UpstreamBudget.Magic, [], prepared.Inputs.Skills.MovementCapability,
            evaluated.Lifestyles, evaluated.Contacts);
        Assert.IsTrue(Mechanics695Execution.TryEvaluateGraph(graph, evaluated.Skills, prepared.Inputs.Skills.Authority,
            qualities, consumers, seed, out var baseline));
        Assert.IsTrue(baseline!.Hands.Ambidextrous);
        string baselineGraph = graph.ToString(SaveOptions.DisableFormatting);
        foreach (string type in new[] { "UnexecutedMechanic695", "Ambidextrous" })
        {
            var changed = new XElement(graph);
            var effect = CharacterCreationAwakenedLegacyProjector.Improvement(type, "", "", "Custom",
                type == "Ambidextrous" ? 0 : 7);
            Assert.AreEqual("1", effect.Element("enabled")!.Value);
            changed.Element("improvements")!.Add(effect);
            Assert.IsFalse(Mechanics695Execution.TryEvaluateGraph(changed, evaluated.Skills, prepared.Inputs.Skills.Authority,
                qualities, consumers, seed, out var unresolved), type);
            Assert.IsNull(unresolved, type);
        }
        Assert.AreEqual(baselineGraph, graph.ToString(SaveOptions.DisableFormatting));
        Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(context.Store.Get(context.WorkspaceId).Value!));
    }

    [TestMethod]
    public void Mechanics695_Action_rule_executes_rated_default_native_and_overflow_branches()
    {
        Assert.IsTrue(CharacterCreationActionPoolRules695.TryEvaluate(new(3, 2, true, false, true, true, 1), out var rated));
        Assert.AreEqual(6, rated!.DicePool);
        Assert.AreEqual(8, rated.SpecializedDicePool);
        Assert.IsTrue(CharacterCreationActionPoolRules695.TryEvaluate(new(3, 0, true, false, true, false, 0), out var defaults));
        Assert.AreEqual(2, defaults!.DicePool);
        Assert.AreEqual(-1, defaults.DefaultPenalty);
        Assert.IsTrue(CharacterCreationActionPoolRules695.TryEvaluate(new(3, 0, true, false, false, false, 0), out var unavailable));
        Assert.IsFalse(unavailable!.Available);
        Assert.AreEqual(0, unavailable.DicePool);
        Assert.IsTrue(CharacterCreationActionPoolRules695.TryEvaluate(new(3, 0, true, true, false, false, 0), out var native));
        Assert.IsTrue(native!.NativeLanguage);
        Assert.IsNull(native.DicePool);
        Assert.IsFalse(CharacterCreationActionPoolRules695.TryEvaluate(new(3, 2, true, false, true, false, int.MaxValue), out _));
        Assert.IsTrue(CharacterCreationActionPoolRules695.TryEvaluateResistance(3, 4, [2, 1], out var resistance));
        Assert.AreEqual(10, resistance!.DicePool);
    }

    [TestMethod]
    public void TrollMechanics3627_standard_priority_consumes_racial_armor_reach_and_actual_lifestyle_price()
    {
        TrollMechanics3627_WithVerifiedGraph(fixture =>
        {
            var heritage = fixture.Inputs.Skills.PrerequisiteDraft!.HeritageSelection!;
            Assert.AreEqual("Troll", heritage.MetatypeName);
            Assert.IsNull(heritage.MetavariantSourceId);
            Assert.AreEqual(1, heritage.BaseBonuses!.Armor);
            Assert.AreEqual(1, heritage.BaseBonuses.Reach);
            Assert.AreEqual(100, heritage.BaseBonuses.LifestyleCostPercent);
            AssertMechanics695(fixture.Review.CompleteAssessment!);

            var matched = CharacterCreationPhysicalInitiative886.MatchRacialEffects718(
                fixture.Graph, fixture.Inputs.Skills.PrerequisiteDraft);
            Assert.AreEqual(3, matched.Length);
            Assert.IsTrue(TrollMechanics3627_Evaluate(fixture, fixture.Graph, fixture.Consumers, out var calculation));
            Assert.AreEqual(3, calculation!.Effects.Count);
            foreach (var (type, value) in new[] { ("Armor", 1), ("Reach", 1), ("LifestyleCost", 100) })
            {
                var effect = matched.Single(row => row.Element("improvementttype")!.Value == type);
                Assert.AreEqual(value, (int)effect.Element("val")!, type);
                Assert.AreEqual("Metatype", effect.Element("improvementsource")!.Value, type);
                Assert.AreEqual(heritage.MetatypeSourceId, effect.Element("sourcename")!.Value, type);
                Assert.AreEqual("1", effect.Element("enabled")!.Value, type);
                Assert.AreEqual(type == "Armor" ? "group0" : "", effect.Element("unique")?.Value ?? "", type);
                var consumed = calculation.Effects.Single(row => row.Type == type);
                Assert.AreEqual(CharacterCreationFinalizationDigest.ComputeUtf8(effect.ToString(SaveOptions.DisableFormatting)),
                    consumed.NodeDigest, type);
                var output = JsonSerializer.SerializeToElement(consumed.Result);
                Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(
                    output.GetProperty("RacialDeclaration").GetString()), type);
                if (type == "LifestyleCost")
                {
                    Assert.AreEqual("creation-price", consumed.Consumer);
                    Assert.AreEqual(100, output.GetProperty("Percent").GetInt32());
                    Assert.AreEqual(2m, output.GetProperty("Multiplier").GetDecimal());
                    Assert.AreEqual(fixture.Consumers.Lifestyles, output.GetProperty("Consumer").GetString());
                    Assert.AreEqual(4000m, output.GetProperty("Result").GetProperty("Budget").GetProperty("Used").GetDecimal());
                }
                else
                {
                    Assert.AreEqual(type == "Armor" ? "racial-armor" : "racial-reach", consumed.Consumer);
                    Assert.AreEqual(1, output.GetProperty("InherentValue").GetInt32(), type);
                    Assert.AreEqual(consumed.Index, output.GetProperty("ImprovementIndex").GetInt32(), type);
                    Assert.AreEqual(type == "Armor" ? "group0" : "", output.GetProperty("UniqueGroup").GetString(), type);
                }
            }

            var price = fixture.Consumers.LifestyleResult!;
            Assert.AreEqual(100m, price.Authority.MetatypeCostPercent);
            var home = price.Lifestyles.Single();
            Assert.AreEqual("Low", home.BaseLifestyleName);
            Assert.AreEqual(2000m, price.Authority.LifestyleOptions.Single(row => row.Name == "Low").BaseCost);
            Assert.AreEqual(4000m, home.Economics.CostPerIncrement);
            Assert.AreEqual(4000m, home.Economics.TotalCost);
            Assert.AreEqual(4000m, price.Budget.Used);
            Assert.AreEqual(home.Configuration.LifestyleId, price.StartingLifestyleId);
            Assert.AreEqual(fixture.Review.Lifestyles!.ProposalDigest, price.ProposalDigest);
        });
    }

    [TestMethod]
    public void TrollMechanics3627_rejects_forged_values_owners_sources_and_inactive_effects()
    {
        TrollMechanics3627_WithVerifiedGraph(fixture =>
        {
            Assert.IsFalse(Mechanics695Execution.TryEvaluateGraph(fixture.Graph, fixture.Review.Skills!,
                fixture.Inputs.Skills.Authority, fixture.Review.UpstreamBudget!.Qualities.Qualities,
                fixture.Consumers, fixture.Seed, out var unbound));
            Assert.IsNull(unbound, "Correct-looking rows and a real price still require the retained racial source.");
            foreach (string type in new[] { "Armor", "Reach", "LifestyleCost" })
            foreach (var (field, value) in new[]
            {
                ("val", type == "LifestyleCost" ? "200" : "2"),
                ("sourcename", "00000000-0000-0000-0000-000000003627"),
                ("improvementsource", "Quality"),
                ("improvementsource", "Custom"),
                ("enabled", "0"),
                ("unique", "group1"),
                ("improvedname", "forged-target")
            })
            {
                var changed = new XElement(fixture.Graph);
                changed.Element("improvements")!.Elements("improvement")
                    .Single(row => row.Element("improvementttype")!.Value == type).SetElementValue(field, value);
                Assert.IsFalse(TrollMechanics3627_Evaluate(fixture, changed, fixture.Consumers, out var rejected),
                    $"{type}: {field}={value}");
                Assert.IsNull(rejected, $"{type}: {field}={value}");
            }
            foreach (var (field, value) in new[] { ("metatype", "Human"), ("metavariant", "Cyclops"),
                ("metatypeguid", "00000000-0000-0000-0000-000000003627") })
            {
                var changed = new XElement(fixture.Graph);
                changed.SetElementValue(field, value);
                Assert.IsFalse(TrollMechanics3627_Evaluate(fixture, changed, fixture.Consumers, out var rejected), field);
                Assert.IsNull(rejected, field);
            }
        });
    }

    [TestMethod]
    public void TrollMechanics3627_rejects_duplicate_and_missing_racial_effects()
    {
        TrollMechanics3627_WithVerifiedGraph(fixture =>
        {
            foreach (string type in new[] { "Armor", "Reach", "LifestyleCost" })
            foreach (bool duplicate in new[] { false, true })
            {
                var changed = new XElement(fixture.Graph);
                var effect = changed.Element("improvements")!.Elements("improvement")
                    .Single(row => row.Element("improvementttype")!.Value == type);
                if (duplicate) effect.AddAfterSelf(new XElement(effect));
                else effect.Remove();
                Assert.IsFalse(TrollMechanics3627_Evaluate(fixture, changed, fixture.Consumers, out var rejected),
                    $"{type}: duplicate={duplicate}");
                Assert.IsNull(rejected, $"{type}: duplicate={duplicate}");
            }
            var empty = new XElement(fixture.Graph);
            empty.Element("improvements")!.RemoveNodes();
            Assert.IsFalse(TrollMechanics3627_Evaluate(fixture, empty, fixture.Consumers, out var missing));
            Assert.IsNull(missing, "An empty improvement list must not hide all three required racial effects.");
        });
    }

    [TestMethod]
    public void TrollMechanics3627_lifestyle_effect_requires_the_real_matching_price()
    {
        TrollMechanics3627_WithVerifiedGraph(fixture =>
        {
            // Keep the genuine execution digest: it cannot replace the actual price.
            var price = fixture.Consumers.LifestyleResult!;
            var wrongAuthority = price.Authority with { MetatypeCostPercent = 0m };
            wrongAuthority = wrongAuthority with
                { AuthorityDigest = CharacterCreationLifestylesRules.ComputeAuthorityDigest(wrongAuthority) };
            var wrongPrice = price with { Authority = wrongAuthority };
            wrongPrice = wrongPrice with
                { ProposalDigest = CharacterCreationLifestylesCompletionRules.ComputeProjectionDigest(wrongPrice) };
            foreach (var changed in new[]
            {
                fixture.Consumers with { LifestyleResult = null },
                fixture.Consumers with { LifestyleResult = wrongPrice },
                fixture.Consumers with { LifestyleResult = price with { Budget = price.Budget with { Used = 2000m } } }
            })
            {
                Assert.IsFalse(TrollMechanics3627_Evaluate(fixture, fixture.Graph, changed, out var rejected));
                Assert.IsNull(rejected);
            }
        });
    }

    private static CharacterCreationCompletionReviewRequest TrollPriorityRequest3627(CharacterCreationCompletionReviewInputs inputs)
    {
        var native = inputs.Skills.Authority.KnowledgeSkills.First(row => row.CanBeNativeLanguage);
        var low = inputs.Lifestyles.Authority.LifestyleOptions.Single(row => row.Name == "Low");
        var home = new CharacterCreationLifestyleConfiguration(
            Guid.Parse("00000000-0000-0000-0000-000000003627"), low.OptionId, "Troll home",
            CharacterCreationLifestyleStyleIds.Standard, low.DefaultIncrementId, 1, 100m, 0, false, false,
            0, 0, 0, 0, "", "", "", []);
        var request = MetatypeCostRequest3595(inputs);
        return request with { Selections = request.Selections with
        {
            SkillAllocations = [new(native.SourceSkillId, CharacterCreationSkillKinds.Knowledge, null, null, true)],
            Lifestyles = [home], StartingLifestyleId = home.LifestyleId
        } };
    }

    // ReviewCore consumes the mechanical result before it appends the independent
    // policy verdict. This fixture has no campaign approval. Keep the real verdict
    // for the assertions and give the graph compiler only the mechanical inputs.
    private static CharacterCreationCompletionReview TrollMechanicalInputs3627(CharacterCreationCompletionReview review)
    {
        Assert.AreEqual(true, review.CompleteAssessment?.MechanicalSucceeded);
        CollectionAssert.AreEqual(new[] { CharacterCreationEffectivePolicyContext.CoverageUnavailable },
            review.Blockers.ToArray());
        return review with { Blockers = [], CompleteAssessment = null };
    }

    private static void TrollMechanics3627_WithVerifiedGraph(Action<TrollMechanics3627_Fixture> inspect)
        => WithStandardRacialCompletion3595(CharacterCreationBuildMethods.Priority, "Troll", (prepared, queries) =>
        {
            var inputs = prepared.Inputs;
            var request = TrollPriorityRequest3627(inputs);
            var review = Review695(prepared, request);
            AssertMechanics695(review.CompleteAssessment!);
            Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
                prepared.Execution.ExportPrivateInputs(), inputs.RuleSourceCaptureDigest!, out var capture));
            var resolution = capture!.CreateExecutionResolution(inputs.RuleSourceExecutionSchema);
            Assert.IsNotNull(resolution);
            Assert.IsTrue(CharacterCreationOriginalCharacterSource.TryFromFull(inputs, out var original));
            var sourceExecution = new CharacterCreationCompleteRuleSourceExecution(inputs, request, resolution,
                original!, capture.EffectivePolicyDigest);
            var authority = CharacterCreationCompleteAssessmentService.FromFullAuthority(inputs, request, sourceExecution);
            string seed = CharacterCreationSelectedEffectsConsumer.CompilationSeed(authority);
            // Exercise the same final graph used by complete assessment, including
            // the mundane flags and all compiler-owned racial and movement nodes.
            var effects = CharacterCreationSelectedEffectsConsumer.FromFull(inputs, TrollMechanicalInputs3627(review), authority,
                essence1222: sourceExecution);
            Assert.IsNotNull(effects, string.Join(",", review.Blockers));
            var graph = effects.CopyCompiledGraph();
            Assert.AreEqual(0, review.UpstreamBudget!.Qualities.Qualities.Selections.Count);
            var source = resolution.Resolver.TryCreateContext(inputs.OriginalCharacter!.RawCharacterXml);
            Assert.IsNotNull(source);
            Assert.IsTrue(source.TryResolveCareerReputationSettings(out var settings, out _));
            Assert.IsTrue(CharacterCareerReputationProjector.TryEvaluateGraph(graph, settings!,
                CharacterCareerReputationProjector.CharacterReputationPhase.Creation, out var reputation, out _));
            Assert.IsTrue(CharacterCreationSelectedPrerequisiteConsumer.TryCheckFinalGraph(graph,
                inputs.Skills.PrerequisiteDraft!, inputs.Magic.SelectedTalent.GrantedQualitySources ?? [],
                review.Skills!.Attributes.Attributes, out var prerequisites));
            CharacterCreationLifestylesService.CompleteGraphExecution? lifestyleExecution = null;
            var selections = request.Selections;
            var priced = CharacterCreationLifestylesService.PreviewCompletion(inputs.Lifestyles, inputs.Magic,
                selections.AttributeAllocations, selections.MagicSelections, selections.QualityOptionIds,
                selections.TotalKarmaInvestment, selections.Gear, selections.Lifestyles, selections.StartingLifestyleId,
                review.Loadout, observeCompleteGraph: observed => lifestyleExecution = observed, completeAuthority: authority);
            Assert.IsNotNull(priced.Value, string.Join(",", priced.Blockers));
            Assert.AreEqual(0, priced.Blockers.Count);
            Assert.IsNotNull(lifestyleExecution);
            Assert.AreEqual(review.Lifestyles!.ProposalDigest, priced.Value.ProposalDigest);
            Assert.AreEqual(priced.Value.Authority.AuthorityDigest, lifestyleExecution.CopySourceAuthority718().AuthorityDigest);
            Assert.IsTrue(CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(
                priced.Value.Lifestyles, lifestyleExecution.CopySourceProjections718()));
            // Only the lifestyle domain is priced here; no fabricated execution
            // strings stand in for the source-bound price or racial compiler.
            var consumers = new Mechanics695Execution.DomainExecutions(null, lifestyleExecution.EvaluationDigest,
                "", "", "", "", reputation!, review.UpstreamBudget!.Magic, prerequisites,
                inputs.Skills.MovementCapability, priced.Value, review.Contacts);
            var fixture = new TrollMechanics3627_Fixture(inputs, review, graph, consumers, seed, sourceExecution);
            string before = graph.ToString(SaveOptions.DisableFormatting);
            Assert.IsTrue(TrollMechanics3627_Evaluate(fixture, graph, consumers, out var baseline),
                "The real evaluator must accept the unmodified Troll before testing rejection cases.");
            Assert.IsNotNull(baseline);
            inspect(fixture);
            Assert.AreEqual(before, graph.ToString(SaveOptions.DisableFormatting));
            Assert.IsTrue(TrollMechanics3627_Evaluate(fixture, graph, consumers, out _));
        }, includeLoadout: true);

    private static bool TrollMechanics3627_Evaluate(TrollMechanics3627_Fixture fixture, XElement graph,
        Mechanics695Execution.DomainExecutions consumers, out Mechanics695Execution.Calculation? result)
        => Mechanics695Execution.TryEvaluateGraph(graph, fixture.Review.Skills!, fixture.Inputs.Skills.Authority,
            fixture.Review.UpstreamBudget!.Qualities.Qualities, consumers, fixture.Seed, out result, fixture.SourceExecution);

    private sealed record TrollMechanics3627_Fixture(CharacterCreationCompletionReviewInputs Inputs,
        CharacterCreationCompletionReview Review, XElement Graph, Mechanics695Execution.DomainExecutions Consumers,
        string Seed, CharacterCreationCompleteRuleSourceExecution SourceExecution);

    private static CharacterCreationRuleSourcePreparation Prepare695(Ready695 context,
        Chummer.Application.Workspaces.IWorkspaceStore store, Owners695 owners)
    {
        var reader = new OwnerBoundCharacterCreationCompletionReader(store, owners, context.Resolver, context.Queries);
        var loaded = reader.LoadCompletionInputsWithPurchaseSourceExecution(owners.Capture(), new(context.WorkspaceId), includeLoadout: true);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, loaded.Outcome, string.Join(",", loaded.Blockers));
        Assert.IsNotNull(loaded.Value);
        return loaded.Value!;
    }
    private static CharacterCreationCompletionReviewRequest Request695(CharacterCreationCompletionReviewInputs inputs)
        => Request(inputs, CharacterCreationPolicyRequirement.Complete) with
        {
            CompleteAssessmentSchema = CharacterCreationCompleteAssessment.SchemaV4,
            OriginalCharacterExecutionSchema = CharacterCreationCompletionReviewSchemas.OriginalCharacterExecutionV1,
            RuleSourceExecutionSchema = CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV2,
            RuleSourceCaptureDigest = inputs.RuleSourceCaptureDigest,
            AdditionalConsumerExecutionSchema = CharacterCreationCompletionReviewSchemas.AdditionalConsumerExecutionV1,
            MaximumAttributesDefaultExecutionSchema = CharacterCreationCompletionReviewSchemas.MaximumAttributesDefaultExecutionV1
        };
    private static CharacterCreationCompletionReview Review695(CharacterCreationRuleSourcePreparation prepared,
        CharacterCreationCompletionReviewRequest request)
    {
        var result = CharacterCreationCompletionReviewService.Review(prepared.Inputs, request, ruleSources: prepared.Execution);
        Assert.IsNotNull(result.Value, string.Join(",", result.Blockers));
        Assert.AreEqual(CharacterCreationPolicyRequirement.Complete, result.Value!.Request.PolicyRequirement);
        Assert.AreEqual(true, result.Value.CompleteAssessment!.MechanicalSucceeded, string.Join(",", result.Blockers));
        return result.Value;
    }
    private static CharacterCreationCompleteObligation[] MechanicsRows695(CharacterCreationCompleteAssessment assessment)
        => assessment.Obligations.Where(row => row.Domain == CharacterCreationPolicyDomain.CharacterMechanics
            || row.Operation == O695.CharacterMechanics).ToArray();
    private static void AssertMechanics695(CharacterCreationCompleteAssessment assessment)
    {
        var rows = MechanicsRows695(assessment);
        Assert.IsTrue(rows.Any(row => row.Kind == K695.PolicyDomain));
        Assert.IsTrue(rows.Any(row => row.Kind == K695.ActiveGraph));
        Assert.IsTrue(rows.All(row => row.Coverage == C695.Evaluated
            && CharacterCreationFinalizationDigest.IsCanonical(row.EvaluationDigest)));
    }
    private static void AssertNoMechanics695(CharacterCreationCompleteAssessment? assessment)
        => Assert.IsFalse(assessment is not null && MechanicsRows695(assessment).Any(row => row.Coverage == C695.Evaluated));
}
