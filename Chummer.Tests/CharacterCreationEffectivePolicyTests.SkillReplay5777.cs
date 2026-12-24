using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void SkillReplay5777_single_use_matches_canonical_points_knowledge_and_group_prices(bool knowledge, bool funded)
    {
        using var context = ReadyContext.Create(false, includeSkillPurchase: true, amendSettings: ConfigureSkillExecution);
        var inputs = LoadConsumption(context);
        var request = SkillExecutionRequest(inputs);
        var source = inputs.Skills.Authority.KnowledgeSkills.First(row => !row.CanBeNativeLanguage);
        request = request with { Selections = request.Selections with
        {
            SkillKarmaPurchases = [.. request.Selections.SkillKarmaPurchases!,
                new(source.SourceSkillId, source.Kind, source.SourceNodeDigest, 1)]
        } };
        var full = CharacterCreationCompletionReviewService.Review(inputs, request);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, full.Outcome, string.Join(",", full.Blockers));
        var qualities = knowledge ? full.Value!.UpstreamBudget!.Qualities.Qualities.Selections : null;
        var grants = SkillReplayGrants5777(inputs);
        string before = JsonSerializer.Serialize(new { inputs.Skills, request.Selections });
        var canonical = knowledge
            ? CharacterCreationSkillsService.PreviewCompletionKnowledgePurchases(inputs.Skills, request.Selections,
                qualities!, grants, default, captureExecution: true, projectFundedGroups: funded)
            : CharacterCreationSkillsService.PreviewCompletionPurchases(inputs.Skills, request.Selections.AttributeAllocations,
                request.Selections.SkillAllocations, request.Selections.GroupAllocations,
                request.Selections.SkillKarmaPurchases, default, captureExecution: true, projectFundedGroups: funded);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, canonical.Outcome, string.Join(",", canonical.Blockers));
        var evaluated = CharacterCreationSelectedSkillReplay5777.Evaluate(inputs.Skills, request.Selections,
            default, funded, qualities, grants, allowDiceOnlyGrants: knowledge);
        Assert.AreEqual(JsonSerializer.Serialize(canonical), JsonSerializer.Serialize(evaluated.Result));
        // Complete V4's permissive flag is compatible only after the strict grant gate succeeds.
        Assert.IsTrue(evaluated.TryReuse(inputs.Skills, request.Selections, out var reused, funded, qualities, grants));
        Assert.AreEqual(JsonSerializer.Serialize(canonical), JsonSerializer.Serialize(reused));
        Assert.IsFalse(evaluated.TryReuse(inputs.Skills, request.Selections, out _, funded, qualities, grants));
        Assert.AreEqual(before, JsonSerializer.Serialize(new { inputs.Skills, request.Selections }));
    }

    [TestMethod]
    public void SkillReplay5777_cold_archive_preserves_nonempty_modifiers_and_consumption()
    {
        using var context = Context342();
        string before = JsonSerializer.Serialize(context.Store.Get(context.WorkspaceId).Value);
        var inputs = LoadConsumption(context);
        var request = Request342(inputs);
        var full = CharacterCreationCompletionReviewService.Review(inputs, request);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, full.Outcome, string.Join(",", full.Blockers));
        var selected = Cold342(context, inputs, request, out var witness);
        Assert.IsTrue(CharacterCreationSelectedCompletionEvaluator.MatchesFullReview(selected, full.Value!));
        Assert.AreEqual(JsonSerializer.Serialize(full.Value!.Skills), JsonSerializer.Serialize(selected.Skills));
        Assert.AreEqual(JsonSerializer.Serialize(full.Value.PolicyConsumption),
            JsonSerializer.Serialize(witness.EffectivePolicy!.SelectedConsumption));
        Assert.IsTrue(selected.Skills.Skills.Any(row => row.SkillKarmaPrice?.Effects.Count > 0));
        Assert.IsTrue(selected.Skills.Skills.Any(row => row.Kind == CharacterCreationSkillKinds.Knowledge
            && !row.IsNativeLanguage && row.Rating > 0));
        Assert.IsTrue(selected.Skills.SkillGroups.Any(row => row.Rating > 0));
        var grants = SkillReplayGrants5777(inputs);
        var evaluated = CharacterCreationSelectedSkillReplay5777.Evaluate(witness.Skills, request.Selections,
            default, qualities: selected.Qualities.Selections, grantedQualityXml: grants);
        Assert.AreEqual(JsonSerializer.Serialize(selected.Skills), JsonSerializer.Serialize(evaluated.Result.Value));
        Assert.IsNull(CharacterCreationSelectedPolicyProjection.SkillGroupExecutions(witness.EffectivePolicy!, witness.Skills,
            request.Selections, selected.Skills, selected.Qualities with { Selections = [] }, grants, skillReplay: evaluated),
            "Removing compiled modifiers must trigger independent evaluation and cannot reuse the discounted result.");
        Assert.IsTrue(evaluated.TryReuse(witness.Skills, request.Selections, out _,
            qualities: selected.Qualities.Selections, grantedQualityXml: grants));
        Assert.AreEqual(before, JsonSerializer.Serialize(context.Store.Get(context.WorkspaceId).Value));
    }

    [TestMethod]
    [DataRow("authority")]
    [DataRow("policy")]
    [DataRow("binding")]
    [DataRow("order")]
    public void SkillReplay5777_changed_authority_is_revalidated_and_failures_are_not_reusable(string change)
    {
        using var context = ReadyContext.Create(false, includeSkillPurchase: true, amendSettings: ConfigureSkillExecution);
        var inputs = LoadConsumption(context);
        var choices = SkillExecutionRequest(inputs).Selections;
        var evaluated = CharacterCreationSelectedSkillReplay5777.Evaluate(inputs.Skills, choices, default);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, evaluated.Result.Outcome);
        var changed = change switch
        {
            "authority" => inputs.Skills with { Authority = inputs.Skills.Authority with
                { MaxActiveSkillRatingCreate = inputs.Skills.Authority.MaxActiveSkillRatingCreate + 1 } },
            "policy" => inputs.Skills with { KarmaPurchasePolicy = inputs.Skills.KarmaPurchasePolicy! with
                { KarmaNewSkillGroup = inputs.Skills.KarmaPurchasePolicy!.KarmaNewSkillGroup + 1 } },
            "binding" => inputs.Skills with { Binding = inputs.Skills.Binding with
                { RuntimeDigest = CharacterCreationSkillsDigest.Compute("changed-runtime-5777") } },
            _ => inputs.Skills with { KarmaCompensationSourceOrder = [] }
        };
        changed = changed with { SnapshotDigest = CharacterCreationSkillsDigest.Compute(changed with { SnapshotDigest = string.Empty }) };
        Assert.IsFalse(evaluated.TryReuse(changed, choices, out _));
        var refused = CharacterCreationSelectedSkillReplay5777.Evaluate(changed, choices, default);
        Assert.IsTrue(refused.Result.Blockers.Count > 0);
        Assert.IsFalse(refused.TryReuse(changed, choices, out _));
    }

    [TestMethod]
    public void SkillReplay5777_changed_mutable_choices_and_projection_mode_cannot_reuse_prior_validation()
    {
        using var context = ReadyContext.Create(false, includeSkillPurchase: true, amendSettings: ConfigureSkillExecution);
        var inputs = LoadConsumption(context);
        var request = SkillExecutionRequest(inputs);
        var purchases = request.Selections.SkillKarmaPurchases!.ToArray();
        var choices = request.Selections with { SkillKarmaPurchases = purchases };
        var evaluated = CharacterCreationSelectedSkillReplay5777.Evaluate(inputs.Skills, choices, default);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, evaluated.Result.Outcome);
        Assert.IsFalse(evaluated.TryReuse(inputs.Skills, choices, out _, projectFundedGroups: false));
        purchases[0] = purchases[0] with { SourceNodeDigest = CharacterCreationSkillsDigest.Compute("changed-source-5777") };
        Assert.IsFalse(evaluated.TryReuse(inputs.Skills, choices, out _));
        var refused = CharacterCreationSelectedSkillReplay5777.Evaluate(inputs.Skills, choices, default);
        CollectionAssert.Contains(refused.Result.Blockers.ToArray(), CharacterCreationSkillKarmaPurchaseBlockers.SourceConflict);
        Assert.IsFalse(refused.TryReuse(inputs.Skills, choices, out _));
    }

    [TestMethod]
    public void SkillReplay5777_valid_new_policy_reprices_instead_of_reusing_previous_charge()
    {
        using var context = ReadyContext.Create(false, includeSkillPurchase: true, amendSettings: ConfigureSkillExecution);
        var inputs = LoadConsumption(context);
        var choices = SkillExecutionRequest(inputs).Selections;
        var evaluated = CharacterCreationSelectedSkillReplay5777.Evaluate(inputs.Skills, choices, default);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, evaluated.Result.Outcome);
        var policy = inputs.Skills.KarmaPurchasePolicy! with { KarmaNewSkillGroup = inputs.Skills.KarmaPurchasePolicy!.KarmaNewSkillGroup + 1 };
        policy = policy with { AuthorityDigest = CharacterCreationKarmaSkillsPolicyAuthority.ComputeDigest(policy) };
        var changed = inputs.Skills with { KarmaPurchasePolicy = policy, SnapshotDigest = string.Empty };
        changed = changed with { SnapshotDigest = CharacterCreationSkillsDigest.Compute(changed) };
        Assert.IsFalse(evaluated.TryReuse(changed, choices, out _));
        var repriced = CharacterCreationSelectedSkillReplay5777.Evaluate(changed, choices, default);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, repriced.Result.Outcome, string.Join(",", repriced.Result.Blockers));
        Assert.AreNotEqual(evaluated.Result.Value!.Skills.Sum(row => row.KarmaCost),
            repriced.Result.Value!.Skills.Sum(row => row.KarmaCost));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SkillReplay5777_reused_execution_still_rejects_resealed_or_mutated_results(bool mutateReturnedArray)
    {
        using var context = ReadyContext.Create(false, includeSkillPurchase: true, amendSettings: ConfigureSkillExecution);
        var inputs = LoadConsumption(context);
        var choices = SkillExecutionRequest(inputs).Selections;
        var full = CharacterCreationCompletionReviewService.Review(inputs, SkillExecutionRequest(inputs));
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, full.Outcome, string.Join(",", full.Blockers));
        var qualities = full.Value!.UpstreamBudget!.Qualities.Qualities;
        var grants = SkillReplayGrants5777(inputs);
        var evaluated = CharacterCreationSelectedSkillReplay5777.Evaluate(inputs.Skills, choices,
            default, qualities: qualities.Selections, grantedQualityXml: grants);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, evaluated.Result.Outcome);
        var actual = evaluated.Result.Value!;
        var row = actual.Skills.Single(item => item.SkillKarmaPrice?.Execution?.GroupCompensation is not null);
        var price = row.SkillKarmaPrice!;
        var forged = row with { KarmaCost = row.KarmaCost + 1, SkillKarmaPrice = price with
        {
            KarmaCost = price.KarmaCost + 1,
            Execution = price.Execution! with { EvaluatedCharge = price.Execution!.EvaluatedCharge + 1 }
        } };
        if (mutateReturnedArray)
        {
            var exposed = (System.Collections.IList)actual.Skills;
            exposed[exposed.IndexOf(row)] = forged;
        }
        else
            actual = actual with { Skills = actual.Skills.Select(item => item == row ? forged : item).ToArray() };
        actual = actual with { ProposalDigest = CharacterCreationSkillsDigest.Compute(actual with { ProposalDigest = string.Empty }) };
        Assert.IsNull(CharacterCreationSelectedPolicyProjection.SkillGroupExecutions(inputs.EffectivePolicy!, inputs.Skills,
            choices, actual, qualities, grants, skillReplay: evaluated));
        Assert.IsFalse(evaluated.TryReuse(inputs.Skills, choices, out _, qualities: qualities.Selections, grantedQualityXml: grants),
            "The fresh snapshot was consumed, and the full result comparison still rejected the forged evidence.");
    }

    [TestMethod]
    public void SkillReplay5777_permissive_grant_result_does_not_bypass_strict_consumption_gate()
    {
        using var context = ReadyContext.Create(false, includeSkillPurchase: true, amendSettings: ConfigureSkillExecution);
        var inputs = LoadConsumption(context);
        var request = SkillExecutionRequest(inputs);
        var full = CharacterCreationCompletionReviewService.Review(inputs, request);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, full.Outcome, string.Join(",", full.Blockers));
        var qualities = full.Value!.UpstreamBudget!.Qualities.Qualities;
        string[] grants = ["<quality><bonus><specificskill><name>Computer</name><bonus>2</bonus><condition>Matrix Perception</condition></specificskill></bonus></quality>"];
        var evaluated = CharacterCreationSelectedSkillReplay5777.Evaluate(inputs.Skills, request.Selections,
            default, qualities: qualities.Selections, grantedQualityXml: grants, allowDiceOnlyGrants: true);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, evaluated.Result.Outcome, string.Join(",", evaluated.Result.Blockers));
        Assert.IsFalse(evaluated.TryReuse(inputs.Skills, request.Selections, out _, qualities: qualities.Selections, grantedQualityXml: grants));
        Assert.IsNull(CharacterCreationSelectedPolicyProjection.SkillGroupExecutions(inputs.EffectivePolicy!, inputs.Skills,
            request.Selections, evaluated.Result.Value, qualities, grants, skillReplay: evaluated));
        var strict = CharacterCreationSkillsService.PreviewCompletionKnowledgePurchases(inputs.Skills, request.Selections,
            qualities.Selections, grants, default, captureExecution: true);
        CollectionAssert.Contains(strict.Blockers.ToArray(), CharacterCreationSkillKarmaPurchaseBlockers.ModifiersUnsupported);
    }

    private static string[] SkillReplayGrants5777(CharacterCreationCompletionReviewInputs inputs)
        => (inputs.Magic.SelectedTalent.GrantedQualitySources ?? []).Select(row => row.CanonicalSourceXml).ToArray();
}
