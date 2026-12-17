using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void SourceHistory540_selected_effects_preserves_historical_proof_and_current_priority_graph()
    {
        using var fixture = OpenCompletionHistory("history540", "CHUMMER_V1_HISTORY540_REPLAY");
        var baseline = Read540(fixture, BaselineDigest540);
        var inputs = JsonSerializer.Deserialize<CharacterCreationCompletionReviewInputs>(baseline["inputs.json"])!;
        var review = JsonSerializer.Deserialize<CharacterCreationFoundationResult<CharacterCreationCompletionReview>>(
            baseline["full-review.json"])!.Value!;
        Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV1, review.Request.RuleSourceExecutionSchema);
        Assert.AreEqual(CharacterCreationCompleteAssessment.SchemaV4, review.Request.CompleteAssessmentSchema);
        var authority = JsonSerializer.Deserialize<CharacterCreationCompleteAssessment>(baseline["full-authority.json"])!;
        var proof = CharacterCreationSelectedEffectsConsumer.FromFull(inputs, review, authority);
        Assert.IsNotNull(proof);
        var obligations = review.CompleteAssessment!.Obligations.Where(row =>
            row.Id is "consumer:SelectedEffects" or "graph:SelectedEffects").ToArray();
        Assert.AreEqual(2, obligations.Length);
        foreach (var obligation in obligations)
            Assert.AreEqual(obligation.EvaluationDigest, proof.DigestFor(authority));

        // The ordinary compiler must still write the entire confirmed Priority
        // selection. V1's temporary proof is not the final persisted graph.
        var original = Original540(baseline["original.json"]);
        var current = XDocument.Parse(original.Document.Content).Root!;
        var historicalFull = new XElement(current);
        CharacterCreationCompletionFinalizationProjector.CompilePrerequisiteSelection(current, inputs.Skills.PrerequisiteDraft);
        CharacterCreationCompletionFinalizationProjector.CompilePrerequisiteSelection(historicalFull, inputs.Skills.PrerequisiteDraft,
            ruleSourceExecutionSchema: review.Request.RuleSourceExecutionSchema);
        var expected = XDocument.Parse(System.Text.Encoding.UTF8.GetString(baseline["output.xml"])).Root!;
        foreach (string field in new[] { "metatype", "metavariant", "metatypebp", "buildmethod", "prioritymetatype",
            "priorityspecial", "priorityattributes", "priorityskills", "priorityresources", "prioritytalent", "sumtoten" })
        {
            Assert.IsTrue(XNode.DeepEquals(expected.Element(field), current.Element(field)), field);
            Assert.IsTrue(XNode.DeepEquals(expected.Element(field), historicalFull.Element(field)), "historical full " + field);
        }
        var proofGraph = proof.CopyCompiledGraph();
        var heritage = inputs.Skills.PrerequisiteDraft.HeritageSelection!;
        foreach (string suffix in new[] { "guid", "id" })
        {
            Assert.AreEqual(heritage.MetatypeSourceId, current.Element("metatype" + suffix)!.Value);
            Assert.AreEqual(heritage.MetavariantSourceId ?? Guid.Empty.ToString("D"), current.Element("metavariant" + suffix)!.Value);
            foreach (string prefix in new[] { "metatype", "metavariant" })
            {
                Assert.IsNull(expected.Element(prefix + suffix), "frozen " + prefix + suffix);
                Assert.IsNull(proofGraph.Element(prefix + suffix), "historical proof " + prefix + suffix);
                Assert.IsNull(historicalFull.Element(prefix + suffix), "historical full " + prefix + suffix);
            }
        }
        Assert.IsNull(proof.CopyCompiledGraph().Element("prioritymetatype"));
        foreach (bool historical in new[] { false, true })
        {
            var duplicate = new XElement("character", new XElement("metatype", "Human"), new XElement("metatype", "Elf"));
            Assert.ThrowsExactly<InvalidDataException>(() => CharacterCreationCompletionFinalizationProjector
                .CompilePrerequisiteSelection(duplicate, inputs.Skills.PrerequisiteDraft, selectedEffectsV1: historical));
        }
        Equal540(baseline["original.json"], JsonSerializer.SerializeToUtf8Bytes(original), "original unchanged");
    }

    [TestMethod]
    [DataRow(false, null, true)]
    [DataRow(false, CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV2, true)]
    [DataRow(false, CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV3, true)]
    [DataRow(false, CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4, true)]
    [DataRow(false, CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV1, false)]
    [DataRow(true, CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV1, false)]
    public void SourceHistory540_heritage_aliases_reconcile_and_clear_with_schema_specific_shape(
        bool selectedEffectsV1, string? sourceSchema, bool addsMissingAliases)
    {
        using var fixture = OpenCompletionHistory("history540", "CHUMMER_V1_HISTORY540_REPLAY");
        var baseline = Read540(fixture, BaselineDigest540);
        var draft = JsonSerializer.Deserialize<CharacterCreationCompletionReviewInputs>(baseline["inputs.json"])!.Skills.PrerequisiteDraft;
        var heritage = draft.HeritageSelection!;
        Assert.AreEqual(CharacterCreationPriorityChildKinds.Metatype, heritage.Kind);
        var variant = heritage with
        {
            Kind = CharacterCreationPriorityChildKinds.Metavariant,
            MetatypeSourceId = "11111111-1111-1111-1111-111111111111", MetatypeName = "Selected parent",
            MetavariantSourceId = "22222222-2222-2222-2222-222222222222", MetavariantName = "Selected variant"
        };
        foreach (string presentSuffix in new[] { "guid", "id" })
        {
            var root = new XElement("character", new XElement("metatype", heritage.MetatypeName),
                new XElement("metavariant", string.Empty), new XElement("metatype" + presentSuffix, heritage.MetatypeSourceId),
                new XElement("metavariant" + presentSuffix, Guid.Empty));
            foreach (var selection in new[] { variant, heritage })
            {
                CharacterCreationCompletionFinalizationProjector.CompilePrerequisiteSelection(root,
                    draft with { HeritageSelection = selection }, selectedEffectsV1, sourceSchema);
                Assert.AreEqual(selection.MetatypeName, root.Element("metatype")!.Value);
                Assert.AreEqual(selection.MetavariantName ?? string.Empty, root.Element("metavariant")!.Value);
                foreach (string suffix in new[] { "guid", "id" })
                {
                    if (suffix == presentSuffix || addsMissingAliases)
                    {
                        Assert.AreEqual(selection.MetatypeSourceId, root.Element("metatype" + suffix)!.Value);
                        Assert.AreEqual(selection.MetavariantSourceId ?? Guid.Empty.ToString("D"), root.Element("metavariant" + suffix)!.Value);
                    }
                    else
                    {
                        Assert.IsNull(root.Element("metatype" + suffix));
                        Assert.IsNull(root.Element("metavariant" + suffix));
                    }
                }
            }
        }
    }

    [TestMethod]
    [DataRow(false, null)]
    [DataRow(false, CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV1)]
    [DataRow(true, CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV1)]
    public void SourceHistory540_heritage_alias_compatibility_rejects_invalid_saved_identity(
        bool selectedEffectsV1, string? sourceSchema)
    {
        using var fixture = OpenCompletionHistory("history540", "CHUMMER_V1_HISTORY540_REPLAY");
        var baseline = Read540(fixture, BaselineDigest540);
        var draft = JsonSerializer.Deserialize<CharacterCreationCompletionReviewInputs>(baseline["inputs.json"])!.Skills.PrerequisiteDraft;
        foreach (string prefix in new[] { "metatype", "metavariant" })
        foreach (string suffix in new[] { "guid", "id" })
        {
            string field = prefix + suffix;
            foreach (var invalid in new[]
            {
                new XElement("character", new XElement(field, "not-a-guid")),
                new XElement("character", new XElement(field, Guid.Empty), new XElement(field, Guid.Empty)),
                new XElement("character", new XElement(field, new XAttribute("unexpected", "true"), Guid.Empty)),
                new XElement("character", new XElement(field, new XElement("nested", Guid.Empty))),
                new XElement("character", new XElement(field, " " + Guid.Empty.ToString("D"))),
                new XElement("character", new XElement(XName.Get(field, "urn:lookalike"), Guid.Empty)),
                new XElement("character", new XElement(prefix + "guid", Guid.Empty),
                    new XElement(prefix + "id", "11111111-1111-1111-1111-111111111111"))
            })
            {
                var before = new XElement(invalid);
                Assert.ThrowsExactly<InvalidDataException>(() => CharacterCreationCompletionFinalizationProjector
                    .CompilePrerequisiteSelection(invalid, draft, selectedEffectsV1, sourceSchema));
                Assert.IsTrue(XNode.DeepEquals(before, invalid), "Rejected identity must remain unchanged.");
            }
        }
    }

    [TestMethod]
    public void SourceHistory540_rejects_resealed_selected_effects_assessment()
    {
        using var fixture = OpenCompletionHistory("history540", "CHUMMER_V1_HISTORY540_REPLAY");
        var baseline = Read540(fixture, BaselineDigest540);
        var original = Original540(baseline["original.json"]);
        var request = JsonSerializer.Deserialize<CharacterCreationCompletionReviewRequest>(baseline["request.json"])!;
        var archive = JsonSerializer.Deserialize<CharacterCreationCompletionReplayArchive>(baseline["archive.json"])!;
        Assert.IsTrue(CharacterCreationCompletionReplayCodec.TryDecode(archive, out var bootstrap, out var witness));
        var assessment = witness!.CompleteAssessment!;
        Assert.AreEqual(2, assessment.Obligations.Count(row => row.Id is "consumer:SelectedEffects" or "graph:SelectedEffects"));
        var forged = witness with { CompleteAssessment = assessment with
        {
            Obligations = assessment.Obligations.Select(row => row.Id is "consumer:SelectedEffects" or "graph:SelectedEffects"
                ? row with { EvaluationDigest = CharacterCreationFinalizationDigest.ComputeUtf8("unexecuted selected effects") }
                : row).ToArray()
        } };
        forged = forged with { WitnessDigest = CharacterCreationSelectedCompletionEvaluator.ComputeWitnessDigest(forged) };
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
            baseline["sources.bin"], request.RuleSourceCaptureDigest!, out var capture));
        var execution = new CharacterCreationRuleSourceExecutionContext(capture!, new XmlCharacterFileQueries(new CharacterFileService()));
        var rejected = CharacterCreationSelectedCompletionEvaluator.Replay(original, bootstrap!, forged, request, ruleSources: execution);
        Assert.IsNull(rejected.Value);
        CollectionAssert.Contains(rejected.Blockers.ToArray(), CharacterCreationCompleteAssessment.Invalid);
        Equal540(baseline["original.json"], JsonSerializer.SerializeToUtf8Bytes(original), "original unchanged");
        foreach (var row in baseline) Equal540(row.Value, fixture.Read(row.Key), row.Key + " unchanged");
    }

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
