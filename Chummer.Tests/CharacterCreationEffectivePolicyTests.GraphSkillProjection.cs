using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void Graph352_skill_projection_preserves_source_ids_after_reordering_and_json_reopen()
    {
        using var fixture = OpenCompletionHistory("graph352", "CHUMMER_GRAPH352_REPLAY_PATH");
        var inputs = JsonSerializer.Deserialize<CharacterCreationCompletionReviewInputs>(fixture.Read("inputs.json"))!;
        var request = JsonSerializer.Deserialize<CharacterCreationCompletionReviewRequest>(fixture.Read("request.json"))!;
        using var expected = JsonDocument.Parse(fixture.Read("review.json"));
        string skills = expected.RootElement.GetProperty("Value").GetProperty("Skills").GetRawText();
        string originalInputs = JsonSerializer.Serialize(inputs);
        string originalRequest = JsonSerializer.Serialize(request);

        var reordered = request with { Selections = request.Selections with
        {
            SkillAllocations = request.Selections.SkillAllocations.Reverse().ToArray(),
            GroupAllocations = request.Selections.GroupAllocations.Reverse().ToArray(),
            SkillKarmaPurchases = request.Selections.SkillKarmaPurchases!.Reverse().ToArray()
        } };
        var review = CharacterCreationCompletionReviewService.Review(inputs, reordered);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, review.Outcome, string.Join(",", review.Blockers));
        Assert.AreEqual(skills, JsonSerializer.Serialize(review.Value!.Skills));

        // Reopen the real serialized inputs; do not reconstruct or replace source identities.
        inputs = JsonSerializer.Deserialize<CharacterCreationCompletionReviewInputs>(originalInputs)!;
        reordered = JsonSerializer.Deserialize<CharacterCreationCompletionReviewRequest>(JsonSerializer.Serialize(reordered))!;
        var reopened = CharacterCreationCompletionReviewService.Review(inputs, reordered);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, reopened.Outcome, string.Join(",", reopened.Blockers));
        Assert.AreEqual(JsonSerializer.Serialize(review), JsonSerializer.Serialize(reopened));
        Assert.AreEqual(originalInputs, JsonSerializer.Serialize(inputs));
        Assert.AreEqual(originalRequest, JsonSerializer.Serialize(request));
    }

    [TestMethod]
    public void Current_skill_projection_keeps_funded_members_and_source_priced_amendments()
    {
        using var fixture = OpenCompletionHistory("graph352", "CHUMMER_GRAPH352_REPLAY_PATH");
        var inputs = JsonSerializer.Deserialize<CharacterCreationCompletionReviewInputs>(fixture.Read("inputs.json"))!;
        var request = JsonSerializer.Deserialize<CharacterCreationCompletionReviewRequest>(fixture.Read("request.json"))!;
        var choices = request.Selections;
        string originalInputs = JsonSerializer.Serialize(inputs);
        var group = inputs.Skills.Authority.SkillGroups.Single(row => row.GroupId == choices.GroupAllocations.Single().GroupId);
        var purchase = choices.SkillKarmaPurchases!.Single(row => row.Kind == CharacterCreationSkillKinds.Active);
        var source = inputs.Skills.Authority.ActiveSkills.Single(row => row.SourceSkillId == purchase.SourceSkillId);
        var policy = inputs.Skills.KarmaPurchasePolicy!;
        // Model a source-admitted price amendment through the same policy digest checks.
        // Keep all source skill IDs and the rest of the admitted source context intact.
        var amendedPolicy = policy with { KarmaImproveActiveSkill = policy.KarmaImproveActiveSkill + 1 };
        amendedPolicy = amendedPolicy with { AuthorityDigest = CharacterCreationKarmaSkillsPolicyAuthority.ComputeDigest(amendedPolicy) };
        var amended = inputs.Skills with { KarmaPurchasePolicy = amendedPolicy, SnapshotDigest = string.Empty };
        amended = amended with { SnapshotDigest = CharacterCreationSkillsDigest.Compute(amended) };

        foreach (var skillsInputs in new[] { inputs.Skills, amended })
        {
            var result = CharacterCreationSkillsService.PreviewCompletionPurchases(skillsInputs, choices.AttributeAllocations,
                choices.SkillAllocations, choices.GroupAllocations, choices.SkillKarmaPurchases);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, result.Outcome, string.Join(",", result.Blockers));
            var projection = result.Value!;
            var members = projection.Skills.Where(row => group.MemberSkillSourceIds.Contains(row.SourceSkillId)).ToArray();
            Assert.AreEqual(3, members.Length); // The fourth catalogue member requires flight.
            Assert.IsFalse(projection.SkillGroups.Single().IsBroken);
            Assert.AreEqual(policy.AllowSkillRegrouping, projection.SkillGroups.Single().AllowSkillRegrouping);
            foreach (var member in members)
            {
                var definition = inputs.Skills.Authority.ActiveSkills.Single(row => row.SourceSkillId == member.SourceSkillId);
                Assert.AreEqual(definition.Name, member.Name);
                Assert.AreEqual(choices.GroupAllocations.Single().Rating, member.GroupRating);
            }
            var purchased = projection.Skills.Single(row => row.SourceSkillId == purchase.SourceSkillId);
            Assert.AreEqual(source.Name, purchased.Name);
            Assert.AreEqual(purchase.Rating, purchased.Rating);
            Assert.AreEqual(purchase.Rating * skillsInputs.KarmaPurchasePolicy!.KarmaImproveActiveSkill, purchased.KarmaCost);
            var reopened = JsonSerializer.Deserialize<CharacterCreationSkillsCompletionInputs>(JsonSerializer.Serialize(skillsInputs))!;
            var reordered = CharacterCreationSkillsService.PreviewCompletionPurchases(reopened, choices.AttributeAllocations,
                choices.SkillAllocations.Reverse().ToArray(), choices.GroupAllocations, choices.SkillKarmaPurchases!.Reverse().ToArray());
            Assert.AreEqual(JsonSerializer.Serialize(result), JsonSerializer.Serialize(reordered));
        }
        Assert.AreEqual(originalInputs, JsonSerializer.Serialize(inputs));
    }
}
