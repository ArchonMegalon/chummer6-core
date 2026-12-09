using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void SourceHistory540_skill_projection_retains_V1_and_current_schema_behavior()
    {
        using var fixture = OpenCompletionHistory("history540", "CHUMMER_V1_HISTORY540_REPLAY");
        var baseline = Read540(fixture, BaselineDigest540);
        var inputs = JsonSerializer.Deserialize<CharacterCreationCompletionReviewInputs>(baseline["inputs.json"])!;
        var request = JsonSerializer.Deserialize<CharacterCreationCompletionReviewRequest>(baseline["request.json"])!;
        var expected = JsonSerializer.Deserialize<CharacterCreationFoundationResult<CharacterCreationCompletionReview>>(
            baseline["full-review.json"])!.Value!;
        byte[] before = JsonSerializer.SerializeToUtf8Bytes(inputs);
        foreach (string? sourceSchema in new[] { request.RuleSourceExecutionSchema,
            CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV2,
            CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV3,
            CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4, null })
        {
            var result = CharacterCreationSkillsService.PreviewCompletionKnowledgePurchases(inputs.Skills,
                request.Selections, expected.UpstreamBudget!.Qualities.Qualities.Selections,
                (inputs.Magic.SelectedTalent.GrantedQualitySources ?? []).Select(row => row.CanonicalSourceXml),
                default, captureExecution: true, allowDiceOnlyGrants: true,
                projectFundedGroups: CharacterCreationSkillsService.ProjectFundedSkillGroups(
                    request.CompleteAssessmentSchema, sourceSchema));
            Success540(result);
            if (sourceSchema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV1)
                Equal540(JsonSerializer.SerializeToUtf8Bytes(expected.Skills),
                    JsonSerializer.SerializeToUtf8Bytes(result.Value), "historical V1 skill projection");
            else
            {
                var group = inputs.Skills.Authority.SkillGroups.Single(row =>
                    row.GroupId == request.Selections.GroupAllocations.Single().GroupId);
                var members = result.Value!.Skills.Where(row => group.MemberSkillSourceIds.Contains(row.SourceSkillId)).ToArray();
                Assert.AreEqual(3, members.Length, sourceSchema ?? "current preview");
                foreach (var member in members)
                {
                    Assert.AreEqual(inputs.Skills.Authority.ActiveSkills.Single(row =>
                        row.SourceSkillId == member.SourceSkillId).Name, member.Name);
                    Assert.AreEqual(request.Selections.GroupAllocations.Single().Rating, member.GroupRating);
                }
            }
        }
        Equal540(before, JsonSerializer.SerializeToUtf8Bytes(inputs), "inputs unchanged");
    }

    [TestMethod]
    public void SourceHistory540_rejects_resealed_consumption_and_unsigned_selection_changes()
    {
        using var fixture = OpenCompletionHistory("history540", "CHUMMER_V1_HISTORY540_REPLAY");
        var baseline = Read540(fixture, BaselineDigest540);
        var original = Original540(baseline["original.json"]);
        var request = JsonSerializer.Deserialize<CharacterCreationCompletionReviewRequest>(baseline["request.json"])!;
        var archive = JsonSerializer.Deserialize<CharacterCreationCompletionReplayArchive>(baseline["archive.json"])!;
        Assert.IsTrue(CharacterCreationCompletionReplayCodec.TryDecode(archive, out var bootstrap, out var witness));
        var consumption = witness.EffectivePolicy!.SelectedConsumption!;
        Assert.IsTrue(consumption.Settings.Any(row => row.Consumer == CharacterCreationSettingConsumer.Skills
            && row.EvaluationDigest is not null));
        var forged = witness with { EffectivePolicy = witness.EffectivePolicy with
        {
            SelectedConsumption = consumption with { Settings = consumption.Settings.Select(row =>
                row.Consumer == CharacterCreationSettingConsumer.Skills && row.EvaluationDigest is not null
                    ? row with { EvaluationDigest = CharacterCreationFinalizationDigest.ComputeUtf8("unexecuted skills") }
                    : row).ToArray() }
        } };
        forged = forged with { WitnessDigest = CharacterCreationSelectedCompletionEvaluator.ComputeWitnessDigest(forged) };
        var changed = request with { Selections = request.Selections with { SkillAllocations = [] } };
        Assert.IsNotEmpty(request.Selections.SkillAllocations);
        var unsigned = witness with { ProposalDigest = CharacterCreationFinalizationDigest.Compute(changed) };
        unsigned = unsigned with { WitnessDigest = CharacterCreationSelectedCompletionEvaluator.ComputeWitnessDigest(unsigned) };
        foreach (var (candidate, proposal) in new[] { (forged, request), (unsigned, changed) })
        {
            Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
                baseline["sources.bin"], request.RuleSourceCaptureDigest!, out var capture));
            var execution = new CharacterCreationRuleSourceExecutionContext(capture!,
                new XmlCharacterFileQueries(new CharacterFileService()));
            var rejected = CharacterCreationSelectedCompletionEvaluator.Replay(original, bootstrap,
                candidate, proposal, ruleSources: execution);
            Assert.IsNull(rejected.Value);
            Assert.AreNotEqual(CharacterCreationFoundationOutcomes.Success, rejected.Outcome);
        }
        Equal540(baseline["original.json"], JsonSerializer.SerializeToUtf8Bytes(original), "original unchanged");
        foreach (var row in baseline) Equal540(row.Value, fixture.Read(row.Key), row.Key + " unchanged");
    }
}
