using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void NativeSurcharge4173_pending_troll_doubles_low_cost_and_rejects_resealed_price_or_authority_after_cold_reopen()
        => NativeSurcharge4173_Inspect("Low", 2000m, 4000m, CharacterCreationLifestyleIncrementIds.Month, 1);

    [TestMethod]
    public void NativeSurcharge4173_pending_troll_prices_daily_hospitalized_by_source_not_instance_after_cold_reopen()
        => NativeSurcharge4173_Inspect("Hospitalized, Basic", 500m, 1000m, CharacterCreationLifestyleIncrementIds.Day, 3);

    private static void NativeSurcharge4173_Inspect(string lifestyleName, decimal baseCost, decimal costPerIncrement,
        string incrementId, int increments)
    {
        // Reuse the native bootstrap and pending racial draft, rather than a
        // saved improvement or a second seed implementation.
        WithNativePriorityTroll4039((store, resolver, queries, id, sourceRoot) =>
        {
            var saved = store.Get(id).Value!;
            string before = CharacterCreationFinalizationDigest.Compute(saved);
            var heritage = saved.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!.HeritageSelection!;
            Assert.AreEqual("Troll", heritage.MetatypeName);
            Assert.AreEqual(100, heritage.BaseBonuses!.LifestyleCostPercent);
            var character = XDocument.Parse(saved.Document.Content).Root!;
            Assert.IsFalse(character.Descendants("improvement").Any(row =>
                row.Element("improvementttype")?.Value == "LifestyleCost"));
            var stock = XDocument.Load(Path.Combine(sourceRoot, "data", "lifestyles.xml"), LoadOptions.PreserveWhitespace);
            var stockLifestyle = stock.Root!.Element("lifestyles")!.Elements("lifestyle")
                .Single(row => row.Element("name")?.Value == lifestyleName);
            bool explicitIncrement = stockLifestyle.Element("increment") is not null;
            Assert.AreEqual(incrementId, stockLifestyle.Element("increment")?.Value ?? CharacterCreationLifestyleIncrementIds.Month);
            Assert.AreEqual(baseCost.ToString(System.Globalization.CultureInfo.InvariantCulture), stockLifestyle.Element("cost")!.Value);
            decimal totalCost = costPerIncrement * increments;
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var owner = owners.Capture();

            string[] live = Inspect(store, resolver, queries);
            var coldStore = new FileWorkspaceStore(Path.Combine(Path.GetDirectoryName(sourceRoot)!, "workspaces"));
            var coldResolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(sourceRoot, sourceRoot, null));
            var coldQueries = new XmlCharacterFileQueries(new CharacterFileService());
            CollectionAssert.AreEqual(live, Inspect(coldStore, coldResolver, coldQueries),
                "A cold reader must preserve the native price and its source/Essence evidence.");
            Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(coldStore.Get(id).Value!));
            Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(store.Get(id).Value!));
            Assert.AreEqual(0, owners.ActiveLeases);

            string[] Inspect(FileWorkspaceStore currentStore, FileSystemCharacterSourceDataResolver currentResolver,
                ICharacterFileQueries currentQueries)
            {
                IOwnerBoundCharacterCreationCompletionReader reader = new OwnerBoundCharacterCreationCompletionReader(
                    currentStore, owners, currentResolver, currentQueries);
                var prepared = Success425(reader.LoadCompletionInputsWithInitiativeSourceExecution(owner,
                    new(id) { IncludeKarmaPurchasePolicy = true, IncludeVehicleCompletion = true },
                    includeLoadout: true, includeSourcebooks: true));
                var inputs = prepared.Inputs;
                Assert.AreEqual(NativeSr5CreationProfiles.Priority, inputs.EffectivePolicy!.SettingsProfileId);
                Assert.IsTrue(inputs.SourcebookSelection!.IsValid());
                var selectedOption = inputs.Lifestyles.Authority.LifestyleOptions.Single(row => row.Name == lifestyleName);
                Assert.AreEqual(Guid.Parse(stockLifestyle.Element("id")!.Value), selectedOption.SourceId);
                Assert.AreEqual(baseCost, selectedOption.BaseCost);
                Assert.AreEqual(incrementId, selectedOption.DefaultIncrementId);
                Assert.IsTrue(selectedOption.IsSelectable);
                Assert.IsTrue(selectedOption.EligibilityIsExact);
                var planRequest = SourcebookPlan1039(inputs, CharacterCreationPolicyRequirement.Complete) with
                {
                    ProfileSettingsExecutionSchema = CharacterCreationCompletionReviewSchemas.ProfileSettingsExecutionV1,
                    LifecycleResultSchema = CharacterCreationCompletionReviewSchemas.LifecycleResultV1,
                    EssenceResultSchema = CharacterCreationCompletionReviewSchemas.EssenceResultV1,
                    AugmentationEvaluationSchema = CharacterCreationAugmentationEvaluation.SchemaV1,
                    EquipmentReviewSchema = CharacterCreationAmmunitionEvaluation.ChoicesV1
                };
                var request = TrollPriorityRequest3627(inputs) with
                {
                    SourcebookSelection = planRequest.SourcebookSelection,
                    ProfileSettingsExecutionSchema = planRequest.ProfileSettingsExecutionSchema,
                    LifecycleResultSchema = planRequest.LifecycleResultSchema,
                    EssenceResultSchema = planRequest.EssenceResultSchema,
                    AugmentationEvaluationSchema = planRequest.AugmentationEvaluationSchema,
                    EquipmentReviewSchema = planRequest.EquipmentReviewSchema
                };
                var selected = request.Selections.Lifestyles.Single() with
                {
                    BaseLifestyleOptionId = selectedOption.OptionId,
                    IncrementId = incrementId,
                    Increments = increments
                };
                if (explicitIncrement)
                {
                    // A real, different catalogue GUID is a valid instance identity.
                    // It must not redirect the selected source or its daily pricing.
                    var decoy = inputs.Lifestyles.Authority.LifestyleOptions.Single(row => row.Name == "Low");
                    Assert.AreNotEqual(selectedOption.SourceId, decoy.SourceId);
                    selected = selected with { LifestyleId = decoy.SourceId, Name = "Troll hospital stay" };
                    Assert.AreEqual(CharacterCreationLifestyleIncrementIds.Day, incrementId);
                }
                request = request with
                {
                    Selections = request.Selections with { Lifestyles = [selected], StartingLifestyleId = selected.LifestyleId }
                };
                Assert.AreEqual(CharacterCreationPolicyRequirement.Complete, request.PolicyRequirement);
                Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4, inputs.RuleSourceExecutionSchema);
                Assert.AreEqual(inputs.RuleSourceExecutionSchema, request.RuleSourceExecutionSchema);
                Assert.IsTrue(CharacterCreationCompletionReviewRules.HasValidRuleSourceExecution(request));
                string requestBefore = CharacterCreationFinalizationDigest.Compute(request);
                Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
                    prepared.Execution.ExportPrivateInputs(), inputs.RuleSourceCaptureDigest!, out var retained));
                Assert.IsTrue(retained!.MatchesOriginalCharacter(saved.Document.Content));
                var observed = new NativeExecutionCapture4113(retained);
                var execution = new CharacterCreationRuleSourceExecutionContext(observed, currentQueries, owner.Owner.Value, saved);
                var reviewed = CharacterCreationCompletionReviewService.Review(inputs, request, ruleSources: execution);
                Assert.IsNotNull(reviewed.Value?.CompleteAssessment, string.Join(",", reviewed.Blockers));
                var review = reviewed.Value!;
                var assessment = review.CompleteAssessment!;
                Assert.AreEqual(true, assessment.MechanicalSucceeded, string.Join(",", reviewed.Blockers));
                AssertSource696(inputs, assessment, "lifestyles", CharacterCreationCompleteCoverage.Evaluated);
                Assert.AreEqual(CharacterCreationCompleteCoverage.Evaluated, AmendmentDomain954(assessment).Coverage);
                var amendment = inputs.EffectivePolicy.Sources.Single(row => row.Kind == CharacterCreationPolicySourceKind.SelectedAmend);
                var amendmentEvidence = assessment.Obligations.Single(row => row.Kind == CharacterCreationCompleteObligationKind.Source
                    && row.SourceKind == amendment.Kind && row.SourceOrder == amendment.Order);
                Assert.AreEqual(CharacterCreationCompleteCoverage.Evaluated, amendmentEvidence.Coverage);
                Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(amendmentEvidence.EvaluationDigest));
                Assert.IsTrue(observed.VerifiedEssence.Count > 0);
                Assert.IsTrue(observed.VerifiedFocus.Count > 0);

                var price = review.Lifestyles!;
                var home = price.Lifestyles.Single();
                Assert.AreEqual(baseCost, price.Authority.LifestyleOptions.Single(row => row.Name == lifestyleName).BaseCost);
                Assert.AreEqual(100m, price.Authority.MetatypeCostPercent);
                Assert.AreEqual(lifestyleName, home.BaseLifestyleName);
                Assert.AreEqual(selectedOption.SourceId, home.SourceId);
                Assert.AreEqual(selected.LifestyleId, home.Configuration.LifestyleId);
                Assert.AreEqual(selectedOption.OptionId, home.Configuration.BaseLifestyleOptionId);
                Assert.AreEqual(100m, home.Configuration.Percentage);
                Assert.AreEqual(incrementId, home.Configuration.IncrementId);
                Assert.AreEqual(increments, home.Configuration.Increments);
                Assert.AreEqual(costPerIncrement, home.Economics.CostPerIncrement);
                Assert.AreEqual(totalCost, home.Economics.TotalCost);
                Assert.AreEqual(totalCost, price.Budget.Used);
                Assert.AreEqual(home.Configuration.LifestyleId, price.StartingLifestyleId);
                var lifestyleExecution = observed.LifestyleExecutions.Last();
                var invocation = lifestyleExecution.Invocation;
                Assert.AreEqual(requestBefore, invocation.RequestDigest);
                Assert.AreEqual(inputs.RuleSourceCaptureDigest, invocation.CaptureDigest);
                Assert.AreEqual(assessment.PolicyDigest, invocation.PolicyDigest);
                Assert.AreEqual(100m, invocation.LifestyleAuthority718!.MetatypeCostPercent);
                var executedHome = invocation.Lifestyles718!.Single();
                Assert.AreEqual(selectedOption.SourceId, executedHome.SourceId);
                Assert.AreEqual(selected.LifestyleId, executedHome.Configuration.LifestyleId);
                Assert.AreEqual(incrementId, executedHome.Configuration.IncrementId);
                Assert.AreEqual(totalCost, executedHome.Economics.TotalCost);
                var report = observed.LifestyleReports.Last(row => row.IsComplete);
                Assert.IsTrue(lifestyleExecution.Resolution.HasExecutedSourceScope955(invocation, report));
                string[] consumedFields = explicitIncrement ? ["id", "name", "cost", "increment"] : ["id", "name", "cost"];
                foreach (string field in consumedFields)
                {
                    var leaf = stockLifestyle.Element(field)!;
                    var operationId = IdentifyOperation839(report, SourcePath839(leaf),
                        CharacterCreationFinalizationDigest.Compute(leaf.ToString(SaveOptions.DisableFormatting)));
                    var operation = report.Operations.Single(row => row.Order == operationId.Order);
                    Assert.AreEqual(CharacterCreationSourceOperationDisposition.Compiled, operation.Disposition);
                    Assert.AreEqual(leaf.Value, operation.ConsumedValue718);
                    Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(operation.ExecutionDigest));
                }
                if (explicitIncrement)
                {
                    var decoyId = stock.Root!.Element("lifestyles")!.Elements("lifestyle")
                        .Single(row => row.Element("name")?.Value == "Low").Element("id")!;
                    var operationId = IdentifyOperation839(report, SourcePath839(decoyId),
                        CharacterCreationFinalizationDigest.Compute(decoyId.ToString(SaveOptions.DisableFormatting)));
                    Assert.AreEqual(CharacterCreationSourceOperationDisposition.NotSelected,
                        report.Operations.Single(row => row.Order == operationId.Order).Disposition);
                }

                var authority = CharacterCreationCompleteAssessmentService.AssessAuthority(inputs, request,
                    ruleSources: prepared.Execution);
                Assert.IsNotNull(authority.Value, string.Join(",", authority.Blockers));
                CharacterCreationLifestylesService.CompleteGraphExecution? receipt = null;
                var choices = request.Selections;
                var repriced = CharacterCreationLifestylesService.PreviewCompletion(inputs.Lifestyles, inputs.Magic,
                    choices.AttributeAllocations, choices.MagicSelections, choices.QualityOptionIds,
                    choices.TotalKarmaInvestment, choices.Gear, choices.Lifestyles, choices.StartingLifestyleId,
                    review.Loadout, observeCompleteGraph: value => receipt = value, completeAuthority: authority.Value);
                Assert.IsNotNull(repriced.Value, string.Join(",", repriced.Blockers));
                Assert.AreEqual(0, repriced.Blockers.Count);
                Assert.IsNotNull(receipt);
                Assert.AreEqual(price.ProposalDigest, repriced.Value.ProposalDigest);
                Assert.AreEqual(price.Authority.AuthorityDigest, receipt.CopySourceAuthority718().AuthorityDigest);
                Assert.IsTrue(CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(
                    price.Lifestyles, receipt.CopySourceProjections718()));
                // This helper checks the real campaign gate before clearing it
                // solely for the private receipt matcher. No candidate is exposed.
                var mechanical = TrollMechanicalInputs3627(review);
                Assert.IsTrue(receipt.MatchesFull(inputs, mechanical, authority.Value!));
                string priceBefore = JsonSerializer.Serialize(price);
                string receiptBefore = receipt.EvaluationDigest;

                decimal baseTotalCost = baseCost * increments;
                var cheapHome = home with
                {
                    Economics = home.Economics with { CostPerIncrement = baseCost, TotalCost = baseTotalCost }
                };
                cheapHome = cheapHome with
                {
                    LifestyleDigest = CharacterCreationLifestylesRules.ComputeProjectionDigest(cheapHome)
                };
                var wrongCost = price with
                {
                    Lifestyles = [cheapHome],
                    Budget = price.Budget with { Used = baseTotalCost, Remaining = price.Budget.Remaining + totalCost - baseTotalCost }
                };
                wrongCost = wrongCost with
                {
                    ProposalDigest = CharacterCreationLifestylesCompletionRules.ComputeProjectionDigest(wrongCost)
                };
                var wrongAuthority = price.Authority with { MetatypeCostPercent = 0m };
                wrongAuthority = wrongAuthority with
                {
                    AuthorityDigest = CharacterCreationLifestylesRules.ComputeAuthorityDigest(wrongAuthority)
                };
                var wrongSource = price with { Authority = wrongAuthority };
                wrongSource = wrongSource with
                {
                    ProposalDigest = CharacterCreationLifestylesCompletionRules.ComputeProjectionDigest(wrongSource)
                };
                foreach (var changed in new[] { wrongCost, wrongSource })
                {
                    Assert.IsTrue(CharacterCreationLifestylesRules.IsValidAuthority(changed.Authority));
                    Assert.AreEqual(CharacterCreationLifestylesCompletionRules.ComputeProjectionDigest(changed), changed.ProposalDigest);
                    Assert.AreEqual(CharacterCreationLifestylesRules.ComputeProjectionDigest(changed.Lifestyles.Single()),
                        changed.Lifestyles.Single().LifestyleDigest);
                    Assert.AreEqual(changed.Budget.Total, changed.Budget.Used + changed.Budget.Remaining);
                    Assert.IsFalse(receipt.MatchesFull(inputs, mechanical with { Lifestyles = changed }, authority.Value!));
                }
                Assert.IsTrue(receipt.MatchesFull(inputs, mechanical, authority.Value!));
                Assert.AreEqual(receiptBefore, receipt.EvaluationDigest);
                Assert.AreEqual(priceBefore, JsonSerializer.Serialize(price));

                var mismatched = selected with
                {
                    IncrementId = incrementId == CharacterCreationLifestyleIncrementIds.Day
                        ? CharacterCreationLifestyleIncrementIds.Month : CharacterCreationLifestyleIncrementIds.Day
                };
                CharacterCreationLifestylesService.CompleteGraphExecution? rejectedReceipt = null;
                var denied = CharacterCreationLifestylesService.PreviewCompletion(inputs.Lifestyles, inputs.Magic,
                    choices.AttributeAllocations, choices.MagicSelections, choices.QualityOptionIds,
                    choices.TotalKarmaInvestment, choices.Gear, [mismatched], choices.StartingLifestyleId,
                    review.Loadout, observeCompleteGraph: value => rejectedReceipt = value, completeAuthority: authority.Value);
                Assert.IsNull(denied.Value);
                CollectionAssert.Contains(denied.Blockers.ToArray(), CharacterCreationLifestylesBlockers.InvalidMutation);
                Assert.IsNull(rejectedReceipt);
                var mismatchedRequest = request with { Selections = choices with { Lifestyles = [mismatched] } };
                Assert.IsFalse(receipt.MatchesFull(inputs, mechanical with { Request = mismatchedRequest }, authority.Value!));
                Assert.IsTrue(receipt.MatchesFull(inputs, mechanical, authority.Value!));
                Assert.AreEqual(receiptBefore, receipt.EvaluationDigest);
                Assert.AreEqual(priceBefore, JsonSerializer.Serialize(price));

                Assert.IsFalse(assessment.SatisfiesComplete);
                Assert.IsFalse(authority.Value!.MayRequestCompleteCandidate);
                var planned = CharacterCreationCompletionPlanner.PlanWithExecution(inputs, planRequest, prepared.Execution);
                Assert.IsNull(planned.Value);
                CollectionAssert.AreEqual(authority.Blockers.ToArray(), planned.Blockers.ToArray());
                var withoutExecution = CharacterCreationCompletionReviewService.Review(inputs, request);
                Assert.IsNull(withoutExecution.Value);
                CollectionAssert.Contains(withoutExecution.Blockers.ToArray(), CharacterCreationCompletionReviewSchemas.RequestInvalid);
                Assert.AreEqual(requestBefore, CharacterCreationFinalizationDigest.Compute(request));
                Assert.AreEqual(inputs.SnapshotDigest, CharacterCreationCompletionReviewRules.ComputeInputsDigest(inputs));
                Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(currentStore.Get(id).Value!));
                Assert.AreEqual(0, owners.ActiveLeases);
                return [inputs.SnapshotDigest, inputs.RuleSourceCaptureDigest!, requestBefore, price.ProposalDigest,
                    receiptBefore, CharacterCreationFinalizationDigest.Compute(assessment),
                    CharacterCreationFinalizationDigest.Compute(report),
                    CharacterCreationFinalizationDigest.Compute(observed.VerifiedEssence),
                    CharacterCreationFinalizationDigest.Compute(observed.VerifiedFocus)];
            }
        }, copySources: true);
    }
}
