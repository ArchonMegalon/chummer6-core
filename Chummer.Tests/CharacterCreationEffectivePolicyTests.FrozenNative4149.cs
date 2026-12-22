using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void FrozenNative4149_priority_loaded_lifestyle_authority_matches_frozen_complete_and_refuses_after_disposal()
    {
        WithNativePriorityTroll4039((store, resolver, queries, id, sourceRoot) =>
        {
            var saved = store.Get(id).Value!;
            string before = CharacterCreationFinalizationDigest.Compute(saved);
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var owner = owners.Capture();
            IOwnerBoundCharacterCreationCompletionReader reader = new OwnerBoundCharacterCreationCompletionReader(
                store, owners, resolver, queries);
            var ordinary = Success425(reader.LoadCompletionInputsWithInitiativeSourceExecution(owner,
                new(id) { IncludeKarmaPurchasePolicy = true, IncludeVehicleCompletion = true },
                includeLoadout: true, includeSourcebooks: true));
            var loaded = ordinary.Inputs;
            Assert.AreEqual(NativeSr5CreationProfiles.Priority, loaded.EffectivePolicy!.SettingsProfileId);
            Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4, loaded.RuleSourceExecutionSchema);
            Assert.IsNotNull(loaded.SourcebookSelection);
            Assert.IsTrue(loaded.SourcebookSelection!.IsValid());

            var native = loaded.Skills.Authority.KnowledgeSkills.First(row => row.CanBeNativeLanguage);
            var request = MetatypeCostRequest3595(loaded) with
            {
                SourcebookSelection = loaded.SourcebookSelection
            };
            request = request with { Selections = request.Selections with
            {
                SkillAllocations = [new(native.SourceSkillId, CharacterCreationSkillKinds.Knowledge, null, null, true)]
            } };
            Assert.AreEqual(CharacterCreationPolicyRequirement.Complete, request.PolicyRequirement);
            Assert.AreEqual(CharacterCreationCompleteAssessment.SchemaV4, request.CompleteAssessmentSchema);
            var live = ordinary.Execution.Resolve(saved, request, default);
            Assert.IsNotNull(live, "The native loaded fixture must reconstruct a real Complete request.");
            AssertNativeLifestyle4149(loaded.Lifestyles.Authority, live!.Inputs.Lifestyles.Authority);
            Assert.AreEqual(loaded.SnapshotDigest, live.Inputs.SnapshotDigest);

            // The copied-source fixture exposes its own root, so reopen its actual
            // workspace directory with retained custody instead of inventing a capture.
            var retainedStore = FileWorkspaceStore.CreateWithRetainedRuleSources(
                Path.Combine(Path.GetDirectoryName(sourceRoot)!, "workspaces"), queries);
            using var exported = new WorkspaceRoamingRuleEnvironmentBridge(
                retainedStore, owners, resolver, queries).Export(owner, id);
            var binding = exported.Snapshot.RuleEnvironment.Binding;
            Assert.AreEqual(WorkspacePrivateRuleSourceClosureBinding.SchemaV2, binding.Schema);
            Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(binding.CurrentEnvironmentDigest));

            bool reached = false;
            CharacterCreationRuleSourceResolution? retainedResolution = null;
            try
            {
                var frozen = WorkspacePrivateRuleSourceClosure.EvaluateFrozenCompletionInputs(exported.Bytes, binding,
                    owners, owner, queries, LifeModules654(), CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4,
                    (fresh, execution, observedBinding) =>
                    {
                        reached = true;
                        Assert.AreEqual(binding, observedBinding);
                        Assert.IsTrue(fresh.Success, string.Join(",", fresh.AuthorityBlockers));
                        Assert.IsNotNull(execution);
                        Assert.AreEqual(loaded.SnapshotDigest, fresh.Inputs!.SnapshotDigest);
                        Assert.AreEqual(CharacterCreationCompletionReviewRules.ComputeInputsDigest(fresh.Inputs),
                            fresh.Inputs.SnapshotDigest);
                        Assert.AreEqual(loaded.EffectivePolicy.PolicyDigest, fresh.Inputs.EffectivePolicy!.PolicyDigest);
                        Assert.AreEqual(loaded.RuleSourceCaptureDigest, fresh.Inputs.RuleSourceCaptureDigest);
                        Assert.AreEqual(loaded.SourcebookSelection, fresh.Inputs.SourcebookSelection);
                        AssertNativeLifestyle4149(loaded.Lifestyles.Authority, fresh.Inputs.Lifestyles.Authority);
                        CollectionAssert.AreEqual(ordinary.Execution.ExportPrivateInputs(), execution!.ExportPrivateInputs());

                        // Resolve uses Application's purchase/Complete switches and
                        // witnessed native opt-in before freshly loading authorities.
                        // Reuse the live request so changed frozen digests cannot hide.
                        var resolved = execution.Resolve(saved, request, default);
                        Assert.IsNotNull(resolved, "Frozen admission must preserve the native Complete reconstruction.");
                        Assert.AreEqual(loaded.SnapshotDigest, resolved!.Inputs.SnapshotDigest);
                        AssertNativeLifestyle4149(loaded.Lifestyles.Authority, resolved.Inputs.Lifestyles.Authority);

                        // Restore the real callback envelope while its frozen evidence
                        // is active, retaining this resolution only to check retirement.
                        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
                            execution.ExportPrivateInputs(), fresh.Inputs.RuleSourceCaptureDigest!, out var capture));
                        Assert.IsNotNull(capture);
                        retainedResolution = capture!.CreateExecutionResolution(fresh.Inputs.RuleSourceExecutionSchema);
                        Assert.IsNotNull(retainedResolution);
                        Assert.IsNotNull(retainedResolution!.Resolver);
                        Assert.IsTrue(retainedResolution.EnableCandidateSourcebookSelection());
                        return fresh;
                    }, sourcebookSelection: true);

                Assert.IsTrue(reached, "The real frozen admission must reach its synchronous callback.");
                Assert.IsTrue(frozen.Success, string.Join(",", frozen.AuthorityBlockers));
                Assert.IsNotNull(retainedResolution);
                Assert.IsFalse(retainedResolution!.EnablePurchaseSourceExecution());
                Assert.IsFalse(retainedResolution.EnableCompleteSkillCapSourceExecution());
                Assert.IsFalse(retainedResolution.EnableCandidateSourcebookSelection(),
                    "A resolution cannot retain frozen sourcebook authority after disposal.");
                Assert.IsNull(retainedResolution.ConsumeSourcebookSelection(loaded, request));
                Assert.ThrowsExactly<InvalidOperationException>(() => { _ = retainedResolution.Resolver; });
            }
            finally
            {
                Assert.AreEqual(0, owners.ActiveLeases);
                Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(store.Get(id).Value!));
            }
        }, copySources: true);
    }

    private static void AssertNativeLifestyle4149(CharacterCreationLifestylesAuthority expected,
        CharacterCreationLifestylesAuthority actual)
    {
        Assert.IsTrue(expected.IsAuthoritative && CharacterCreationLifestylesRules.IsValidAuthority(expected));
        Assert.IsTrue(actual.IsAuthoritative && CharacterCreationLifestylesRules.IsValidAuthority(actual));
        Assert.IsNotNull(expected.LocationCatalog);
        Assert.IsNotNull(actual.LocationCatalog);
        Assert.IsNotNull(expected.Categories);
        Assert.IsNotNull(actual.Categories);
        Assert.IsTrue(expected.Categories!.Count > 0);
        Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(expected.LocationCatalog),
            CharacterCreationFinalizationDigest.Compute(actual.LocationCatalog));
        Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(expected.Categories),
            CharacterCreationFinalizationDigest.Compute(actual.Categories));
        Assert.AreEqual(expected.AuthorityDigest, actual.AuthorityDigest);
        Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(expected), CharacterCreationFinalizationDigest.Compute(actual));
    }
}
