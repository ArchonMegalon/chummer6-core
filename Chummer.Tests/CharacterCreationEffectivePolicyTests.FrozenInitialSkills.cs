using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Owners = Chummer.Tests.CharacterCreationAttributesServiceTests.AllocationOwners;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void Compatible_completion_source_selection_respects_operation_scope_lifetime()
    {
        using var context = ReadyContext.CreateUnprepared(CharacterCreationBuildMethods.Priority);
        var source = context.Resolver.ForCreationSourceExecution(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4)!;
        using var scope = ((ICharacterSourceDataResolverOperationScopeFactory)source).CreateOperationScope();
        var exporter = scope as ICharacterRetainedSettingsExportSource;
        Assert.IsNotNull(exporter);
        Assert.IsTrue(exporter.IsLiveSource);
        string xml = context.Store.Get(context.WorkspaceId).Value!.Document.Content;
        var scoped = (ICharacterCreationRuleSourceCapture)exporter.ForCompleteSourceExport();
        var direct = (ICharacterCreationRuleSourceCapture)((ICharacterRetainedSettingsExportSource)source).ForCompleteSourceExport();
        Assert.IsTrue(scoped.TryCaptureChummer5aRuleSources(xml, Chummer5aLegacyImportCompatibility.ProfileV2,
            out var left, out _));
        Assert.IsTrue(direct.TryCaptureChummer5aRuleSources(xml, Chummer5aLegacyImportCompatibility.ProfileV2,
            out var right, out _));
        CollectionAssert.AreEqual(left!.ExportPrivateInputs(), right!.ExportPrivateInputs());
        scope.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => exporter.ForCompleteSourceExport());
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = exporter.IsLiveSource);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Frozen_priority_mage_preserves_initial_grants_and_complete_inputs_before_and_after_first_skills_save(bool saveSkills)
    {
        using var context = ReadyContext.CreateUnprepared(CharacterCreationBuildMethods.Priority);
        var prerequisites = new CharacterCreationPrerequisiteService(context.Store, context.Queries, context.Resolver);
        var loaded = prerequisites.Load(new(context.WorkspaceId)).Value!;
        var ranks = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [CharacterCreationPriorityCategoryIds.Heritage] = "E",
            [CharacterCreationPriorityCategoryIds.Talent] = "B",
            [CharacterCreationPriorityCategoryIds.Attributes] = "A",
            [CharacterCreationPriorityCategoryIds.Skills] = "C",
            [CharacterCreationPriorityCategoryIds.Resources] = "D"
        };
        var heritage = loaded.Authority.Options.Single(row => row.CategoryId == CharacterCreationPriorityCategoryIds.Heritage
            && row.Rank == "E").HeritageOptions.First(row => row.IsEnabled && row.MetatypeName == "Human" && row.MetavariantSourceId is null);
        var talent = loaded.Authority.Options.Single(row => row.CategoryId == CharacterCreationPriorityCategoryIds.Talent
            && row.Rank == "B").TalentOptions.Single(row => row.IsEnabled && row.Value == "Magician");
        var chosen = talent.ActiveSkillGrant!.Options.Where(row => row.IsEnabled).Take(2).Select(row => row.SelectionId).ToArray();
        var preview = prerequisites.Preview(new(loaded.Binding, ranks)
        {
            HeritageSelectionId = heritage.SelectionId, TalentSelectionId = talent.SelectionId,
            TalentActiveSkillSelectionIds = chosen, TalentSkillGroupSelectionIds = []
        });
        Assert.IsNotNull(preview.Value, string.Join(",", preview.Blockers));
        var confirmed = prerequisites.Confirm(new(preview.Value.Binding, ranks, preview.Value.PreviewDigest, true)
        {
            HeritageSelectionId = heritage.SelectionId, TalentSelectionId = talent.SelectionId,
            TalentActiveSkillSelectionIds = chosen, TalentSkillGroupSelectionIds = []
        });
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, confirmed.Outcome, string.Join(",", confirmed.Blockers));
        var attributes = new CharacterCreationAttributesService(context.Store, context.Resolver);
        var attributeState = attributes.Load(new(context.WorkspaceId)).Value!;
        var attributePreview = attributes.Preview(new(attributeState.Binding, [])).Value!;
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success,
            attributes.Confirm(new(attributePreview.Binding, [], attributePreview.PreviewDigest, true)).Outcome);

        Assert.IsNull(context.Store.Get(context.WorkspaceId).Value!.Document.AuxiliaryState.CharacterCreationSkillsDraft);
        if (saveSkills)
        {
            var skills = new CharacterCreationSkillsService(context.Store, context.Resolver);
            var state = skills.Load(new(context.WorkspaceId)).Value!;
            CharacterCreationSkillAllocation[] native = [new(state.Authority.KnowledgeSkills.First(row => row.CanBeNativeLanguage).SourceSkillId,
                CharacterCreationSkillKinds.Knowledge, null, null, true)];
            var skillPreview = skills.Preview(new(state.Binding, native, [])).Value!;
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success,
                skills.Confirm(new(state.Binding, native, [], skillPreview.PreviewDigest, "frozen-initial-native-once", true)).Outcome);
        }

        var owners = new Owners();
        var stamp = owners.Capture();
        var reader = new OwnerBoundCharacterCreationCompletionReader(context.Store, owners, context.Resolver, context.Queries);
        var ordinary = reader.LoadCompletionInputsWithInitiativeSourceExecution(stamp,
            new(context.WorkspaceId) { IncludeKarmaPurchasePolicy = true, IncludeVehicleCompletion = true }, true, true);
        Assert.IsNotNull(ordinary.Value, string.Join(",", ordinary.Blockers));
        var inputs = ordinary.Value.Inputs;
        Assert.AreEqual(2, inputs.Skills.AdmittedChoiceOrigins!.Count(row => row.Origin == CharacterCreationSkillChoiceOriginKinds.AutomaticGrant));
        using var exported = new WorkspaceRoamingRuleEnvironmentBridge(
            FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries),
            owners, context.Resolver, context.Queries).Export(stamp, context.WorkspaceId);
        var before = JsonSerializer.Serialize(context.Store.Get(context.WorkspaceId).Value);
        bool reached = false;
        byte[]? frozenCapture = null;
        var frozen = WorkspacePrivateRuleSourceClosure.EvaluateFrozenCompletionInputs(exported.Bytes,
            exported.Snapshot.RuleEnvironment.Binding,
            owners, stamp, context.Queries, LifeModules654(), CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4,
            (fresh, execution, _) => { reached = true; frozenCapture = execution?.ExportPrivateInputs(); return fresh; }, sourcebookSelection: true);
        Assert.IsTrue(reached, "The public codec and current-environment admission must both succeed.");
        Assert.IsTrue(frozen.Success, string.Join(",", frozen.AuthorityBlockers));
        Assert.AreEqual(inputs.SnapshotDigest, frozen.Inputs!.SnapshotDigest);
        Assert.AreEqual(JsonSerializer.Serialize(inputs), JsonSerializer.Serialize(frozen.Inputs));
        Assert.AreEqual(CharacterCreationCompletionReviewRules.ComputeInputsDigest(inputs), inputs.SnapshotDigest);
        CollectionAssert.AreEqual(ordinary.Value.Execution.ExportPrivateInputs(), frozenCapture!);

        // Historical proposals still select the old exact recipe. A mismatching
        // expected capture cannot silently upgrade to the new compatible inputs.
        var source = (ICharacterCreationRuleSourceCapture)context.Resolver
            .ForCreationSourceExecution(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4)!;
        var stored = context.Store.Get(context.WorkspaceId).Value!;
        Assert.IsTrue(source.TryCaptureVehicleCompletionRuleSources(stored.Document.Content, out var historical));
        var old = ReadExpected(historical!.IntegrityDigest);
        Assert.IsNotNull(old.Value, string.Join(",", old.Blockers));
        Assert.AreEqual(historical.IntegrityDigest, old.Value.RuleSourceCaptureDigest);
        Assert.AreNotEqual(inputs.RuleSourceCaptureDigest, old.Value.RuleSourceCaptureDigest);
        var historicalResolver = historical.CreateReplayResolver();
        Assert.IsFalse(((ICharacterRetainedSettingsExportSource)historicalResolver).IsLiveSource);
        var replay = ReadExpected(null, historicalResolver);
        Assert.AreEqual(JsonSerializer.Serialize(old.Value), JsonSerializer.Serialize(replay.Value));
        Assert.IsNull(ReadExpected("sha256:" + new string('0', 64)).Value);
        Assert.AreEqual(before, JsonSerializer.Serialize(context.Store.Get(context.WorkspaceId).Value));

        CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> ReadExpected(string? digest,
            ICharacterSourceDataResolver? sources = null)
            => OwnerBoundCharacterCreationCompletionReader.LoadFromObservation(
                new WorkspaceContinuationReadView(stored), sources ?? context.Resolver, context.Queries,
                new(context.WorkspaceId) { IncludeKarmaPurchasePolicy = true, IncludeVehicleCompletion = true }, default,
                includeLoadout: true, includeEffectivePolicy: true, includeConsumerPolicy: true,
                knowledgeModifiers: true, policyConsumption: true, includeOriginalCharacter: true,
                includeRuleSourceExecution: true, expectedCaptureDigest: digest,
                ruleSourceExecutionSchema: CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4,
                includeSourcebooks: true);
    }
}
