using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void NativeEssence4113_priority_troll_vehicle_opening_executes_and_verifies_essence_and_empty_focus()
    {
        WithNativePriorityTroll4039((store, resolver, queries, id, _) =>
        {
            var saved = store.Get(id).Value!;
            string before = CharacterCreationFinalizationDigest.Compute(saved);
            var character = XDocument.Parse(saved.Document.Content).Root!;
            Assert.IsFalse(character.Descendants("gear").Any());
            Assert.IsFalse(character.Descendants("cyberware").Any());
            Assert.IsFalse(character.Descendants("bioware").Any());

            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var owner = owners.Capture();
            IOwnerBoundCharacterCreationCompletionReader reader = new OwnerBoundCharacterCreationCompletionReader(
                store, owners, resolver, queries);
            var prepared = Success425(reader.LoadCompletionInputsWithInitiativeSourceExecution(owner,
                new(id) { IncludeKarmaPurchasePolicy = true, IncludeVehicleCompletion = true },
                includeLoadout: true, includeSourcebooks: true));
            var inputs = prepared.Inputs;
            Assert.AreEqual(0, owners.ActiveLeases);
            Assert.AreEqual(NativeSr5CreationProfiles.Priority, inputs.EffectivePolicy!.SettingsProfileId);
            Assert.AreEqual("Troll", inputs.Skills.PrerequisiteDraft.HeritageSelection!.MetatypeName);
            Assert.IsTrue(string.Equals(CharacterCreationMagicResonanceKinds.Mundane,
                inputs.Skills.PrerequisiteDraft.TalentSelection!.Value, StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4,
                inputs.RuleSourceExecutionSchema);
            Assert.IsNotNull(inputs.SourcebookSelection);
            Assert.IsTrue(inputs.SourcebookSelection!.IsValid());

            // 3595 opts into lifecycle only. Match the current native result request,
            // including the independent Essence version, without changing old helpers.
            Assert.IsNull(MetatypeCostRequest3595(inputs).EssenceResultSchema);
            var planRequest = SourcebookPlan1039(inputs, CharacterCreationPolicyRequirement.Complete) with
            {
                ProfileSettingsExecutionSchema = CharacterCreationCompletionReviewSchemas.ProfileSettingsExecutionV1,
                LifecycleResultSchema = CharacterCreationCompletionReviewSchemas.LifecycleResultV1,
                EssenceResultSchema = CharacterCreationCompletionReviewSchemas.EssenceResultV1,
                AugmentationEvaluationSchema = CharacterCreationAugmentationEvaluation.SchemaV1,
                EquipmentReviewSchema = CharacterCreationAmmunitionEvaluation.ChoicesV1
            };
            // This trusted fixture selects an actual native language and the real
            // Low lifestyle catalogue option; it neither saves gear nor grants policy authority.
            var request = TrollPriorityRequest3627(inputs) with
            {
                SourcebookSelection = planRequest.SourcebookSelection,
                ProfileSettingsExecutionSchema = planRequest.ProfileSettingsExecutionSchema,
                LifecycleResultSchema = planRequest.LifecycleResultSchema,
                EssenceResultSchema = planRequest.EssenceResultSchema,
                AugmentationEvaluationSchema = planRequest.AugmentationEvaluationSchema,
                EquipmentReviewSchema = planRequest.EquipmentReviewSchema
            };
            Assert.AreEqual(CharacterCreationPolicyRequirement.Complete, request.PolicyRequirement);
            Assert.AreEqual(CharacterCreationCompleteAssessment.SchemaV4, request.CompleteAssessmentSchema);
            Assert.IsTrue(CharacterCreationCompletionReviewRules.HasValidRuleSourceExecution(request));
            Assert.AreEqual(0, request.Selections.Gear.Count);
            Assert.AreEqual(1, request.Selections.Lifestyles.Count);
            Assert.AreEqual(request.Selections.Lifestyles.Single().LifestyleId, request.Selections.StartingLifestyleId);
            string requestBefore = CharacterCreationFinalizationDigest.Compute(request);
            string planBefore = CharacterCreationFinalizationDigest.Compute(planRequest);

            Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
                prepared.Execution.ExportPrivateInputs(), inputs.RuleSourceCaptureDigest!, out var retained));
            Assert.IsTrue(retained!.MatchesOriginalCharacter(saved.Document.Content));
            Assert.IsTrue(retained.CreateReplayResolver().UsesNativeFocusCapture1339,
                "The vehicle-inclusive native capture must carry the real focus recipe.");
            var observed = new NativeExecutionCapture4113(retained);
            var execution = new CharacterCreationRuleSourceExecutionContext(observed, queries, owner.Owner.Value, saved);
            var reviewed = CharacterCreationCompletionReviewService.Review(inputs, request, ruleSources: execution);
            Assert.IsNotNull(reviewed.Value?.CompleteAssessment, string.Join(",", reviewed.Blockers));
            var review = reviewed.Value!;
            var assessment = review.CompleteAssessment!;
            Assert.AreEqual(true, assessment.MechanicalSucceeded, string.Join(",", reviewed.Blockers));
            CollectionAssert.DoesNotContain(review.Blockers.ToArray(), "creation-essence-source-validation1222");
            CollectionAssert.DoesNotContain(review.Blockers.ToArray(), "creation-focus-karma-source-or-owned-graph-unavailable");
            Assert.AreEqual(inputs.SnapshotDigest, assessment.InputsSnapshotDigest);
            Assert.AreEqual(inputs.Skills.Binding.RawCharacterXmlDigest, assessment.RawCharacterXmlDigest);
            Assert.AreEqual(inputs.EffectivePolicy.PolicyDigest, assessment.PolicyDigest);
            Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(review.Request), assessment.RequestDigest);
            AssertBooks800(inputs, assessment);
            Assert.IsTrue(observed.LifestyleReports.Any(row => row.IsComplete),
                "Native lifestyle reports " + observed.LifestyleReports.Count + ", unconsumed paths " +
                string.Join(",", observed.LifestyleReports.SelectMany(row => row.Operations)
                    .Where(op => op.Disposition == CharacterCreationSourceOperationDisposition.Unconsumed)
                    .Select(op => op.Path).Distinct().Take(8)) + ", unresolved settings " +
                string.Join(",", assessment.Obligations.Where(row => row.Setting is not null
                    && row.Coverage == CharacterCreationCompleteCoverage.Unresolved)
                    .Select(row => row.Setting!.SettingId).Take(4)));
            AssertSource696(inputs, assessment, "lifestyles", CharacterCreationCompleteCoverage.Evaluated);

            // Observe successful calls to the retained engine and its independent
            // verification methods. A plausible arithmetic result alone cannot pass.
            Assert.IsTrue(observed.EssenceExecutions.Count > 0, "Essence must execute on the real candidate graph.");
            Assert.IsTrue(observed.VerifiedEssence.Count > 0, "The retained executor must verify Essence custody.");
            foreach (var essence in observed.VerifiedEssence)
            {
                Assert.IsTrue(observed.EssenceExecutions.Any(row => ReferenceEquals(row, essence)));
                Assert.IsTrue(essence.Result.Valid);
                Assert.AreEqual(6m, essence.Result.Essence);
                Assert.AreEqual(assessment.PolicyDigest, essence.PolicyDigest);
                Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(essence.GraphXml), essence.GraphDigest);
                Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(essence.SourceDigest));
                Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(essence.ExecutionDigest));
            }
            Assert.IsTrue(observed.FocusExecutions.Count > 0, "An empty focus inventory must still execute native pricing.");
            Assert.IsTrue(observed.VerifiedFocus.Count > 0, "Focus operations must pass the retained profile verifier.");
            foreach (var operation in observed.VerifiedFocus)
            {
                Assert.IsTrue(observed.FocusExecutions.Any(row => ReferenceEquals(row, operation)));
                Assert.AreEqual(CharacterCreationSourceOperationDisposition.Compiled, operation.Disposition);
                Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(operation.ExecutionDigest));
            }
            using (var operation = JsonDocument.Parse(observed.VerifiedFocus[0].OperationResult718!))
            using (var output = JsonDocument.Parse(operation.RootElement.GetProperty("Result").GetString()!))
            {
                Assert.AreEqual("compiled-focus-binding-and-shared-karma", output.RootElement.GetProperty("Operation").GetString());
                var calculation = output.RootElement.GetProperty("Calculation");
                Assert.AreEqual(0, calculation.GetProperty("Charges").GetArrayLength());
                Assert.AreEqual(0, calculation.GetProperty("TotalKarma").GetInt32());
            }

            var profile = XElement.Parse(inputs.Magic.Authority.MysticAdeptPowerPointPolicy!.CanonicalSourceXml,
                LoadOptions.PreserveWhitespace);
            const string gameplayOptionDigest = "sha256:69f8a0de7cf1f0d144eebd5eaa99c8a77b0a29e4e812966a23ff77f87c125edc";
            var gameplayOption = profile.Elements("gameplayoptionname").Single();
            Assert.AreEqual("Standard", gameplayOption.Value);
            Assert.AreEqual(gameplayOptionDigest,
                CharacterCreationFinalizationDigest.Compute(gameplayOption.ToString(SaveOptions.DisableFormatting)));
            AssertVerifiedNativeSetting4113(assessment, gameplayOptionDigest);
            Assert.IsTrue(CharacterCreationEssenceSettingDefinitions.TryRead(profile, out var essenceSettings));
            Assert.IsTrue(essenceSettings!.Settings.Count > 0);
            foreach (var setting in essenceSettings.Settings)
                AssertVerifiedNativeSetting4113(assessment, setting.SourceValueDigest);
            Assert.IsTrue(CharacterCreationFocusKarma1220.TryReadPrices(profile, out var focusPrices));
            Assert.IsTrue(focusPrices.Count > 0);
            foreach (var price in focusPrices)
                AssertVerifiedNativeSetting4113(assessment, price.LeafDigest);

            // Both resolutions come from this same real capture and accept their
            // own Complete request. The second must reject the first invocation.
            var actualLifestyle = observed.LifestyleExecutions.Last();
            Assert.AreEqual(requestBefore, actualLifestyle.Invocation.RequestDigest);
            Assert.IsTrue(actualLifestyle.Resolution.TryGetExecutedProfileMetadata1209(actualLifestyle.Invocation,
                "gameplayoptionname", out var gameplayExecution));
            Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(gameplayExecution));
            var otherRequest = request with
            {
                Selections = request.Selections with
                {
                    Lifestyles = [request.Selections.Lifestyles.Single() with { Name = "Other troll home" }]
                }
            };
            string otherRequestDigest = CharacterCreationFinalizationDigest.Compute(otherRequest);
            Assert.AreNotEqual(requestBefore, otherRequestDigest);
            Assert.AreEqual(CharacterCreationPolicyRequirement.Complete, otherRequest.PolicyRequirement);
            Assert.AreEqual(request.RuleSourceCaptureDigest, otherRequest.RuleSourceCaptureDigest);
            var otherReviewed = CharacterCreationCompletionReviewService.Review(inputs, otherRequest, ruleSources: execution);
            Assert.IsNotNull(otherReviewed.Value?.CompleteAssessment, string.Join(",", otherReviewed.Blockers));
            var otherAssessment = otherReviewed.Value!.CompleteAssessment!;
            Assert.AreEqual(true, otherAssessment.MechanicalSucceeded, string.Join(",", otherReviewed.Blockers));
            Assert.AreEqual(otherRequestDigest, otherAssessment.RequestDigest);
            AssertSource696(inputs, otherAssessment, "lifestyles", CharacterCreationCompleteCoverage.Evaluated);
            AssertVerifiedNativeSetting4113(otherAssessment, gameplayOptionDigest);
            Assert.IsFalse(otherAssessment.SatisfiesComplete);
            var otherLifestyle = observed.LifestyleExecutions.Last();
            Assert.AreEqual(otherRequestDigest, otherLifestyle.Invocation.RequestDigest);
            Assert.AreNotSame(actualLifestyle.Resolution, otherLifestyle.Resolution);
            Assert.AreEqual(actualLifestyle.Invocation.CaptureDigest, otherLifestyle.Invocation.CaptureDigest);
            Assert.IsTrue(otherLifestyle.Resolution.TryGetExecutedProfileMetadata1209(otherLifestyle.Invocation,
                "gameplayoptionname", out var otherGameplayExecution));
            Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(otherGameplayExecution));
            Assert.AreNotEqual(gameplayExecution, otherGameplayExecution);
            Assert.IsFalse(otherLifestyle.Resolution.TryGetExecutedProfileMetadata1209(actualLifestyle.Invocation,
                "gameplayoptionname", out var mismatchedGameplayExecution),
                "Gameplay metadata execution must belong to this exact retained invocation.");
            Assert.IsNull(mismatchedGameplayExecution);
            var mismatched = otherLifestyle.Resolution.ExecuteRemainingSourceScopes(actualLifestyle.Invocation);
            Assert.IsFalse(mismatched.Any(row => row.Scope == "lifestyles" && row.IsComplete),
                "A Complete opt-in for another request must not execute this invocation's native lifestyle scope.");
            Assert.AreEqual(otherRequestDigest, CharacterCreationFinalizationDigest.Compute(otherRequest));

            // This fixture supplies no campaign approval. Preserve the Complete
            // verdict and hide partial plans rather than weakening that independent gate.
            var authority = CharacterCreationCompleteAssessmentService.AssessAuthority(inputs, request,
                ruleSources: prepared.Execution);
            Assert.IsNotNull(authority.Value);
            Assert.IsFalse(authority.Value!.MayRequestCompleteCandidate);
            var planned = CharacterCreationCompletionPlanner.PlanWithExecution(inputs, planRequest, prepared.Execution);
            Assert.IsNull(planned.Value);
            CollectionAssert.AreEqual(authority.Blockers.ToArray(), planned.Blockers.ToArray());
            Assert.IsFalse(assessment.SatisfiesComplete);
            CollectionAssert.Contains(review.Blockers.ToArray(), CharacterCreationEffectivePolicyContext.CoverageUnavailable);

            var withoutExecution = CharacterCreationCompletionReviewService.Review(inputs, request);
            Assert.IsNull(withoutExecution.Value, "Public pins must not replace the retained source execution.");
            CollectionAssert.Contains(withoutExecution.Blockers.ToArray(), CharacterCreationCompletionReviewSchemas.RequestInvalid);
            Assert.AreEqual(requestBefore, CharacterCreationFinalizationDigest.Compute(request));
            Assert.AreEqual(planBefore, CharacterCreationFinalizationDigest.Compute(planRequest));
            Assert.AreEqual(inputs.SnapshotDigest, CharacterCreationCompletionReviewRules.ComputeInputsDigest(inputs));
            Assert.AreEqual(0, owners.ActiveLeases);
            Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(store.Get(id).Value!));
        });
    }

    [TestMethod]
    public void NativeEssence4113_changed_native_amendment_refuses_gameplay_metadata_opening()
    {
        WithNativePriorityTroll4039((store, resolver, queries, id, sourceRoot) =>
        {
            var saved = store.Get(id).Value!;
            string before = CharacterCreationFinalizationDigest.Compute(saved);
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var owner = owners.Capture();
            var request = new CharacterCreationSkillsLoadRequest(id)
                { IncludeKarmaPurchasePolicy = true, IncludeVehicleCompletion = true };
            IOwnerBoundCharacterCreationCompletionReader reader = new OwnerBoundCharacterCreationCompletionReader(
                store, owners, resolver, queries);
            var admitted = Success425(reader.LoadCompletionInputsWithInitiativeSourceExecution(owner,
                request, includeLoadout: true, includeSourcebooks: true));
            Assert.AreEqual(NativeSr5CreationProfiles.Priority, admitted.Inputs.EffectivePolicy!.SettingsProfileId);
            Assert.IsNotNull(admitted.Inputs.SourcebookSelection);
            Assert.IsTrue(admitted.Inputs.SourcebookSelection!.IsValid());

            string amendmentPath = Path.Combine(sourceRoot, "customdata", NativeSr5CreationProfiles.PackageDirectory,
                "amend_lifestyles.xml");
            var amendment = XDocument.Load(amendmentPath);
            var comforts = amendment.Root!.Element("qualities")!.Elements("quality").Single()
                .Element("comfortsmaximum")!;
            Assert.AreEqual("1", comforts.Value);
            comforts.Value = "2";
            amendment.Save(amendmentPath);

            // A fresh read must reject changed selected bytes rather than reuse
            // the earlier capture to supply canonical gameplay metadata or a plan.
            var fresh = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(sourceRoot, sourceRoot, null));
            IOwnerBoundCharacterCreationCompletionReader freshReader = new OwnerBoundCharacterCreationCompletionReader(
                store, owners, fresh, queries);
            var rejected = freshReader.LoadCompletionInputsWithInitiativeSourceExecution(owner,
                request, includeLoadout: true, includeSourcebooks: true);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, rejected.Outcome);
            Assert.IsNull(rejected.Value);
            CollectionAssert.AreEqual(new[] { CharacterCreationSourcebookSelectionAuthority.Unavailable },
                rejected.Blockers.ToArray());
            Assert.AreEqual(0, owners.ActiveLeases);
            Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(store.Get(id).Value!));
        }, copySources: true);
    }

    private static void AssertVerifiedNativeSetting4113(CharacterCreationCompleteAssessment assessment, string sourceDigest)
    {
        var row = assessment.Obligations.Single(item => item.Kind == CharacterCreationCompleteObligationKind.Setting
            && item.Consumer == CharacterCreationSettingConsumer.None && item.Setting?.SourceValueDigest == sourceDigest);
        Assert.AreEqual(CharacterCreationCompleteCoverage.Evaluated, row.Coverage, row.Id + ": " + row.Reason);
        Assert.AreEqual(CharacterCreationCompleteReason.CanonicalEvaluation, row.Reason);
        Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(row.EvaluationDigest), row.Id);
    }

    // Same forwarding observation pattern as 718/839. Every source, capability,
    // result and verification verdict comes unchanged from the real private capture.
    private sealed class NativeExecutionCapture4113(CharacterCreationRuleSourceCapture inner) : CharacterCreationRuleSourceCapture
    {
        internal List<CharacterCreationRuleSourceScopeResult> LifestyleReports { get; } = [];
        internal List<CharacterCreationEssenceExecution1222> EssenceExecutions { get; } = [];
        internal List<CharacterCreationEssenceExecution1222> VerifiedEssence { get; } = [];
        internal List<CharacterCreationSourceOperation> FocusExecutions { get; } = [];
        internal List<CharacterCreationSourceOperation> VerifiedFocus { get; } = [];
        internal List<(CharacterCreationRuleSourceResolution Resolution, CharacterCreationRuleSourceScopeInvocation Invocation)>
            LifestyleExecutions { get; } = [];
        public override string IntegrityDigest => inner.IntegrityDigest;
        public override string EffectivePolicyDigest => inner.EffectivePolicyDigest;
        public override CharacterCreationSourcebookSelectionAuthority? SourcebookSelection => inner.SourcebookSelection;
        public override byte[] ExportPrivateInputs() => inner.ExportPrivateInputs();
        public override ICharacterSourceDataResolver CreateReplayResolver() => inner.CreateReplayResolver();
        public override bool MatchesOriginalCharacter(string xml) => inner.MatchesOriginalCharacter(xml);
        public override CharacterCreationRuleSourceResolution? CreateExecutionResolution()
            => inner.CreateExecutionResolution() is { } resolution ? new NativeExecutionResolution4113(resolution, this) : null;
        public override CharacterCreationRuleSourceResolution? CreateExecutionResolution(string? schema)
            => inner.CreateExecutionResolution(schema) is { } resolution ? new NativeExecutionResolution4113(resolution, this) : null;
    }

    private sealed class NativeExecutionResolution4113(CharacterCreationRuleSourceResolution inner, NativeExecutionCapture4113 observer)
        : CharacterCreationRuleSourceResolution
    {
        public override ICharacterSourceDataResolver Resolver => inner.Resolver;
        public override bool BindRetainedPrerequisite(CharacterCreationPrerequisiteDraft prerequisite)
            => inner.BindRetainedPrerequisite(prerequisite);
        public override bool EnablePrePurchaseInputReconstruction() => inner.EnablePrePurchaseInputReconstruction();
        public override ICharacterSourceDataResolver? CreateCompiledGraphRead(CharacterCreationCompiledGraphRead invocation)
            => inner.CreateCompiledGraphRead(invocation);
        public override bool EnablePurchaseSourceExecution() => inner.EnablePurchaseSourceExecution();
        public override bool EnableCompleteSkillCapSourceExecution() => inner.EnableCompleteSkillCapSourceExecution();
        public override void EnableNativeLifestyleComplete4018(CharacterCreationCompletionReviewRequest request)
            => inner.EnableNativeLifestyleComplete4018(request);
        public override bool EnableCandidateSourcebookSelection() => inner.EnableCandidateSourcebookSelection();
        public override CharacterCreationSourcebookSelectionProjection.Result? ConsumeSourcebookSelection(
            CharacterCreationCompletionReviewInputs inputs, CharacterCreationCompletionReviewRequest request)
            => inner.ConsumeSourcebookSelection(inputs, request);
        public override string? ExecuteAmendmentAbsence954() => inner.ExecuteAmendmentAbsence954();
        public override string? ExecuteNativeLifestyleAmendment4016(CharacterCreationRuleSourceScopeInvocation invocation,
            CharacterCreationRuleSourceScopeResult report, CharacterCreationPolicySource source)
            => inner.ExecuteNativeLifestyleAmendment4016(invocation, report, source);
        public override bool HasExecutedSourceScope955(CharacterCreationRuleSourceScopeInvocation invocation,
            CharacterCreationRuleSourceScopeResult report) => inner.HasExecutedSourceScope955(invocation, report);
        public override bool TryGetExecutedProfileMetadata1209(CharacterCreationRuleSourceScopeInvocation invocation,
            string field, out string? digest) => inner.TryGetExecutedProfileMetadata1209(invocation, field, out digest);
        public override bool HasExecutedProfileSetting1203(CharacterCreationRuleSourceScopeInvocation invocation,
            CharacterCreationRuleSourceScopeResult report, int operationOrder)
        {
            bool verified = inner.HasExecutedProfileSetting1203(invocation, report, operationOrder);
            if (verified)
            {
                var operation = report.Operations.Single(row => row.Order == operationOrder);
                if (IsFocusOperation4113(operation)) observer.VerifiedFocus.Add(operation);
            }
            return verified;
        }
        public override CharacterCreationEssenceExecution1222? ExecuteEssence1222(CharacterCreationEssenceInvocation1222 invocation)
        {
            var result = inner.ExecuteEssence1222(invocation);
            if (result is not null) observer.EssenceExecutions.Add(result);
            return result;
        }
        public override bool HasExecutedEssence1222(CharacterCreationEssenceInvocation1222 invocation,
            CharacterCreationEssenceExecution1222 execution)
        {
            bool verified = inner.HasExecutedEssence1222(invocation, execution);
            if (verified) observer.VerifiedEssence.Add(execution);
            return verified;
        }
        public override IReadOnlyDictionary<string, string> ConsumeGrantedQualitySources8906(
            CharacterCreationQualitiesAuthority authority, CharacterCreationQualitiesCompletionEvaluation evaluated,
            IReadOnlyList<CharacterCreationTalentQualitySource> racial,
            IReadOnlyList<CharacterCreationTalentQualitySource> talent, string execution)
            => inner.ConsumeGrantedQualitySources8906(authority, evaluated, racial, talent, execution);
        public override IReadOnlyDictionary<string, string> ConsumeSkillLimits(IReadOnlyDictionary<string, int> consumed)
            => inner.ConsumeSkillLimits(consumed);
        public override IReadOnlyDictionary<string, string> ConsumeGearAndQualitySources(
            CharacterCreationGearAuthority gear, CharacterCreationQualitiesAuthority qualities,
            IReadOnlyList<CharacterCreationGearLine> lines, CharacterCreationGearBudget budget,
            CharacterCreationQualitiesCompletionEvaluation evaluatedQualities, IReadOnlyList<CharacterCreationTalentGearSource> grantedGear)
            => inner.ConsumeGearAndQualitySources(gear, qualities, lines, budget, evaluatedQualities, grantedGear);
        public override IReadOnlyDictionary<string, string> ConsumeSkillsSource(CharacterCreationSkillsAuthority skills,
            CharacterCreationCompletionSelections selections, CharacterCreationAttributeSkillsPreview result)
            => inner.ConsumeSkillsSource(skills, selections, result);
        public override IReadOnlyList<CharacterCreationRuleSourceScopeResult> ExecuteRemainingSourceScopes(
            CharacterCreationRuleSourceScopeInvocation invocation)
        {
            var result = inner.ExecuteRemainingSourceScopes(invocation);
            observer.LifestyleReports.AddRange(result.Where(row => row.Scope == "lifestyles"));
            if (result.Any(row => row.Scope == "lifestyles" && row.IsComplete))
                observer.LifestyleExecutions.Add((inner, invocation));
            observer.FocusExecutions.AddRange(result.Where(row => row.Scope == "profile")
                .SelectMany(row => row.Operations).Where(IsFocusOperation4113));
            return result;
        }
    }

    private static bool IsFocusOperation4113(CharacterCreationSourceOperation operation)
        => operation.OperationResult718?.Contains("\"selected-profile-focus-binding-karma\"", StringComparison.Ordinal) == true;
}
