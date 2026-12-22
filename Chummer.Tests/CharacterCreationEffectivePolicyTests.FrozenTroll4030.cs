using System.Text.Json;
using Chummer.Application.Characters;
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
    public void FrozenTroll4030_priority_mundane_preserves_pending_attributes_before_first_skills_save()
    {
        // Synthetic Street Samurai: Blades is preferred, but no skills or qualities have been saved.
        using var context = ReadyContext.CreateUnprepared(CharacterCreationBuildMethods.Priority);
        var prerequisites = new CharacterCreationPrerequisiteService(context.Store, context.Queries, context.Resolver);
        var loaded = prerequisites.Load(new(context.WorkspaceId));
        Assert.IsNotNull(loaded.Value, "frozen-troll4030.prerequisites-load:" + string.Join(",", loaded.Blockers));
        var ranks = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [CharacterCreationPriorityCategoryIds.Resources] = "A",
            [CharacterCreationPriorityCategoryIds.Heritage] = "B",
            [CharacterCreationPriorityCategoryIds.Attributes] = "C",
            [CharacterCreationPriorityCategoryIds.Skills] = "D",
            [CharacterCreationPriorityCategoryIds.Talent] = "E"
        };
        var heritage = loaded.Value.Authority.Options.Single(row => row.CategoryId == CharacterCreationPriorityCategoryIds.Heritage
            && row.Rank == "B").HeritageOptions.Single(row => row.IsEnabled && row.MetatypeName == "Troll"
                && row.MetavariantSourceId is null);
        var talent = loaded.Value.Authority.Options.Single(row => row.CategoryId == CharacterCreationPriorityCategoryIds.Talent
            && row.Rank == "E").TalentOptions.Single(row => row.IsEnabled
                && string.Equals(row.Value, CharacterCreationMagicResonanceKinds.Mundane, StringComparison.OrdinalIgnoreCase));
        // Keep the real racial sources and bonuses; stripping them would conceal the pending-consumer regression.
        Assert.IsNotNull(heritage.BaseBonuses, "frozen-troll4030.racial-bonuses-missing");
        Assert.IsTrue(heritage.RacialQualitySources is { Count: > 0 }, "frozen-troll4030.racial-grants-missing");
        var preview = prerequisites.Preview(new(loaded.Value.Binding, ranks)
        {
            HeritageSelectionId = heritage.SelectionId, TalentSelectionId = talent.SelectionId,
            TalentActiveSkillSelectionIds = [], TalentSkillGroupSelectionIds = []
        });
        Assert.IsNotNull(preview.Value, "frozen-troll4030.prerequisites-preview:" + string.Join(",", preview.Blockers));
        var confirmed = prerequisites.Confirm(new(preview.Value.Binding, ranks, preview.Value.PreviewDigest, true)
        {
            HeritageSelectionId = heritage.SelectionId, TalentSelectionId = talent.SelectionId,
            TalentActiveSkillSelectionIds = [], TalentSkillGroupSelectionIds = []
        });
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, confirmed.Outcome,
            "frozen-troll4030.prerequisites-confirm:" + string.Join(",", confirmed.Blockers));

        var attributes = new CharacterCreationAttributesService(context.Store, context.Resolver);
        var attributeState = attributes.Load(new(context.WorkspaceId));
        Assert.IsNotNull(attributeState.Value, "frozen-troll4030.attributes-load:" + string.Join(",", attributeState.Blockers));
        CharacterCreationAttributeAllocation[] allocations = [new("STR", 5, 0), new("BOD", 4, 0)];
        var attributePreview = attributes.Preview(new(attributeState.Value.Binding, allocations)
        {
            PlayerChosenAttributeIds = ["STR", "BOD"]
        });
        Assert.IsNotNull(attributePreview.Value, "frozen-troll4030.attributes-preview:" + string.Join(",", attributePreview.Blockers));
        Assert.AreEqual(10, attributePreview.Value.Attributes.Single(row => row.AttributeId == "STR").Current);
        Assert.AreEqual(9, attributePreview.Value.Attributes.Single(row => row.AttributeId == "BOD").Current);
        var attributeConfirmed = attributes.Confirm(new(attributePreview.Value.Binding, allocations,
            attributePreview.Value.PreviewDigest, true) { PlayerChosenAttributeIds = ["STR", "BOD"] });
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, attributeConfirmed.Outcome,
            "frozen-troll4030.attributes-confirm:" + string.Join(",", attributeConfirmed.Blockers));

        var stored = context.Store.Get(context.WorkspaceId).Value!;
        var auxiliary = stored.Document.AuxiliaryState;
        Assert.IsNotNull(auxiliary.CharacterCreationAttributesDraft);
        Assert.IsFalse(auxiliary.CharacterCreationAttributesDraft.CharacterEffectsApplied);
        Assert.AreEqual(10, auxiliary.CharacterCreationAttributesDraft.Attributes.Single(row => row.AttributeId == "STR").Current);
        Assert.AreEqual(9, auxiliary.CharacterCreationAttributesDraft.Attributes.Single(row => row.AttributeId == "BOD").Current);
        Assert.IsNull(auxiliary.CharacterCreationSkillsDraft);
        Assert.IsNull(auxiliary.CharacterCreationSkillsReceipts);
        Assert.IsNull(auxiliary.CharacterCreationQualitiesDraft);
        Assert.IsNull(auxiliary.CharacterCreationQualitiesReceipts);
        Assert.IsNull(auxiliary.CharacterCreationMagicResonanceDraft);
        Assert.IsNull(auxiliary.CharacterCreationMagicResonanceReceipts);
        Assert.IsNull(auxiliary.CharacterCreationCompletionDrafts);
        var before = JsonSerializer.Serialize(stored);
        var owners = new Owners();
        var stamp = owners.Capture();
        try
        {
            var skills = new CharacterCreationSkillsService(context.Store, context.Resolver).Load(new(context.WorkspaceId));
            Assert.IsNotNull(skills.Value, "frozen-troll4030.skills-load:" + string.Join(",", skills.Blockers));
            var blades = skills.Value.Authority.ActiveSkills.Single(row => row.Name == "Blades");
            // A preference grants no rating. Check the same availability gates as
        // an untrained action before any player allocation has been persisted.
        Assert.IsTrue(skills.Value.CanEdit);
        Assert.AreEqual(0, skills.Value.Blockers.Count);
        Assert.AreEqual(0, skills.Value.Skills.Count);
        Assert.AreEqual(0, skills.Value.SkillGroups.Count);
        Assert.IsTrue(CharacterCreationSkillsService.IsActionSkillAvailable695(
            skills.Value.Authority, blades, skills.Value.MovementCapability),
            "frozen-troll4030.unsaved-blades-unavailable");
        Assert.IsNull(skills.Value.PendingDraft);

            var ordinary = new OwnerBoundCharacterCreationCompletionReader(context.Store, owners, context.Resolver, context.Queries)
                .LoadCompletionInputsWithInitiativeSourceExecution(stamp,
                    new(context.WorkspaceId) { IncludeKarmaPurchasePolicy = true, IncludeVehicleCompletion = true },
                    includeLoadout: true, includeSourcebooks: true);
            Assert.IsNotNull(ordinary.Value, "frozen-troll4030.v4-inputs:" + string.Join(",", ordinary.Blockers));
            var inputs = ordinary.Value.Inputs;
            Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4, inputs.RuleSourceExecutionSchema);

            using var exported = new WorkspaceRoamingRuleEnvironmentBridge(
                FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries),
                owners, context.Resolver, context.Queries).Export(stamp, context.WorkspaceId);
            var binding = exported.Snapshot.RuleEnvironment.Binding;
            Assert.AreEqual(WorkspacePrivateRuleSourceClosureBinding.SchemaV2, binding.Schema);
            Assert.IsFalse(string.IsNullOrWhiteSpace(binding.CurrentEnvironmentDigest), "frozen-troll4030.current-environment-missing");
            var decoded = WorkspacePrivateRuleSourceClosure.DecodeForRestore(exported.Bytes, binding, context.Queries, default);
            Assert.IsNotNull(decoded.CurrentEnvironment, "frozen-troll4030.current-environment-decode");
            Assert.AreEqual(context.WorkspaceId, decoded.CurrentEnvironment.WorkspaceId);
            Assert.AreEqual(stored.ContentRevision, decoded.CurrentEnvironment.ContentRevision);
            Assert.IsTrue(JsonSerializer.Serialize(stored.Document) == JsonSerializer.Serialize(decoded.Snapshot.Workspace.Document),
                "frozen-troll4030.export-changed-pending-data");
            var retainedCapture = decoded.Captures[decoded.CurrentEnvironment.CaptureDigest];
            Assert.IsFalse(((ICharacterRetainedSettingsExportSource)retainedCapture.CreateReplayResolver()).IsLiveSource);

            bool reached = false;
            byte[]? frozenCapture = null;
            WorkspaceContinuationCompletionResult frozen;
            try
            {
                frozen = WorkspacePrivateRuleSourceClosure.EvaluateFrozenCompletionInputs(exported.Bytes, binding,
                    owners, stamp, context.Queries, LifeModules654(), CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4,
                    (fresh, execution, _) => { reached = true; frozenCapture = execution?.ExportPrivateInputs(); return fresh; },
                    sourcebookSelection: true);
            }
            catch (WorkspaceCurrentRuleEnvironmentUnavailableException error)
            {
                Assert.Fail("frozen-troll4030.frozen-sourcebooks:" + string.Join(",", error.Blockers));
                throw;
            }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException)
            {
                // Diagnose the real CurrentPendingMagicAttributes10504 caller using only the exported sources.
                var current = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(stored, retainedCapture, context.Queries);
                Assert.IsNotNull(current, "frozen-troll4030.retained-current-context-unavailable");
                var resolution = retainedCapture.CreateCurrentEnvironmentResolution(current.SemanticsProfile, current.SemanticsFingerprint);
                Assert.IsNotNull(resolution, "frozen-troll4030.retained-current-resolution-unavailable");
                var catalog = resolution.ValidateCurrentRuleCatalog(current, CharacterCurrentRuleDomain.Traditions);
                Assert.IsNotNull(catalog, "frozen-troll4030.retained-traditions-catalog-unavailable");
                Assert.IsTrue(catalog.IsComplete && resolution.HasValidatedCurrentRuleCatalog(current, catalog),
                    "frozen-troll4030.retained-traditions-catalog-invalid:" + string.Join(",", catalog.Blockers));
                using var scope = ((ICharacterSourceDataResolverOperationScopeFactory)resolution.Resolver).CreateOperationScope();
                var source = scope.TryCreateContext(current.CharacterXml);
                Assert.IsNotNull(source, "frozen-troll4030.retained-traditions-source-unavailable");
                var consumed = CharacterCurrentRuleEnvironmentConsumers.ExecuteTalentsLoadout(current, catalog, source);
                Assert.IsNotNull(consumed, "frozen-troll4030.retained-traditions-consumer-unavailable");
                Assert.Fail("frozen-troll4030.frozen-admission:" + string.Join(",",
                    decoded.CurrentEnvironment.AdmissionDiagnostics.Concat(catalog.Blockers).Concat(consumed.Blockers)));
                throw;
            }
            Assert.IsTrue(reached, "frozen-troll4030.frozen-callback-not-reached");
            Assert.IsTrue(frozen.Success, "frozen-troll4030.frozen-inputs:" + string.Join(",", frozen.AuthorityBlockers));
            Assert.AreEqual(inputs.SnapshotDigest, frozen.Inputs!.SnapshotDigest);
            Assert.AreEqual(CharacterCreationCompletionReviewRules.ComputeInputsDigest(inputs), inputs.SnapshotDigest);
            Assert.IsTrue(JsonSerializer.Serialize(inputs) == JsonSerializer.Serialize(frozen.Inputs), "frozen-troll4030.v4-inputs-changed");
            Assert.IsNotNull(frozenCapture, "frozen-troll4030.frozen-execution-missing");
            Assert.IsTrue(ordinary.Value.Execution.ExportPrivateInputs().AsSpan().SequenceEqual(frozenCapture),
                "frozen-troll4030.frozen-capture-changed");
        }
        finally
        {
            Assert.AreEqual(0, owners.ActiveLeases, "frozen-troll4030.owner-lease-leaked");
            Assert.IsTrue(before == JsonSerializer.Serialize(context.Store.Get(context.WorkspaceId).Value),
                "frozen-troll4030.workspace-mutated");
        }
    }
}
