using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Ready4013 = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void NativeProfile4013_priority_troll_selected_amendment_requires_v4_complete_authority()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"chummer-native-profile4013-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            // Ready4013.Create deliberately retains the legacy all-sources profile.
            // Bootstrap the actual new-runner tuple, then reuse its racial draft setup.
            Assert.IsTrue(CharacterCreationBootstrapProfiles.TryResolveCanonicalSettingsProfileId(
                RulesetDefaults.Sr5, CharacterCreationBuildMethods.Priority, out string profileId));
            Assert.AreEqual(NativeSr5CreationProfiles.Priority, profileId);
            Assert.AreEqual(NativeSr5CreationProfiles.SettingsFile,
                CharacterCreationBootstrapProfiles.SettingsSourceFile(profileId));
            string coreRoot = Ready4013.FindCoreRoot();
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(coreRoot, coreRoot, null));
            var queries = new XmlCharacterFileQueries(new CharacterFileService());
            var store = new FileWorkspaceStore(directory);
            var codec = new Sr5WorkspaceCodec(queries,
                new XmlCharacterSectionQueries(new CharacterSectionService(resolver)),
                new XmlCharacterMetadataCommands(new CharacterFileService()));
            var created = new CharacterCreationBootstrapService(store,
                new RulesetWorkspaceCodecResolver([codec]), queries, resolver).Create(new(
                    CharacterCreationBootstrapSchemas.RequestV1,
                    CharacterCreationBootstrapStages.AwaitingFoundationSelection,
                    RulesetDefaults.Sr5, "Native Priority Troll", "Native4013",
                    CharacterCreationBuildMethods.Priority, profileId));
            Assert.AreEqual(CharacterCreationBootstrapOutcomes.Success, created.Outcome,
                string.Join(",", created.Blockers));
            var id = created.Value!.WorkspaceId;
            PrepareStandardRacialInitiative3595(store, resolver, queries, id, "Troll", albinism: false);

            var saved = store.Get(id).Value!;
            string before = CharacterCreationFinalizationDigest.Compute(saved);
            var character = XDocument.Parse(saved.Document.Content).Root!;
            Assert.AreEqual(profileId, character.Element("settings")!.Value);
            Assert.AreEqual(CharacterCreationBuildMethods.Priority, character.Element("buildmethod")!.Value);
            Assert.AreEqual(NativeSr5CreationProfiles.PackageDirectory,
                character.Element("customdatadirectorynames")!.Elements("directoryname").Single().Value);
            Assert.AreEqual("Troll", saved.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!
                .HeritageSelection!.MetatypeName);
            var prerequisites = saved.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!;
            CollectionAssert.AreEquivalent(new[] { "resources:A", "heritage:B", "attributes:C", "skills:D", "talent:E" },
                prerequisites.Assignments.Select(row => $"{row.CategoryId}:{row.Rank}").ToArray());
            Assert.IsTrue(string.Equals(CharacterCreationMagicResonanceKinds.Mundane,
                prerequisites.TalentSelection!.Value, StringComparison.OrdinalIgnoreCase));

            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            IOwnerBoundCharacterCreationCompletionReader reader = new OwnerBoundCharacterCreationCompletionReader(
                store, owners, resolver, queries);
            var prepared = Success425(reader.LoadCompletionInputsWithInitiativeSourceExecution(
                owners.Capture(), new(id), includeLoadout: true, includeSourcebooks: true));
            Assert.AreEqual(0, owners.ActiveLeases);
            var inputs = prepared.Inputs;
            var attributes = inputs.Skills.Attributes.PendingDraft;
            Assert.IsNotNull(attributes);
            Assert.AreEqual(10, attributes!.Attributes.Single(row => row.AttributeId == "STR").Current);
            Assert.AreEqual(9, attributes.Attributes.Single(row => row.AttributeId == "BOD").Current);
            Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4,
                inputs.RuleSourceExecutionSchema);
            Assert.AreEqual(profileId, inputs.EffectivePolicy!.SettingsProfileId);
            Assert.AreEqual(CharacterCreationFinalizationDigest.ComputeUtf8(saved.Document.Content),
                inputs.Skills.Binding.RawCharacterXmlDigest);
            Assert.IsTrue(RestoreAmendments954(prepared).MatchesOriginalCharacter(saved.Document.Content));

            var profile = XElement.Parse(inputs.Magic.Authority.MysticAdeptPowerPointPolicy!.CanonicalSourceXml);
            Assert.AreEqual(profileId, profile.Element("id")!.Value);
            var selection = profile.Element("customdatadirectorynames")!.Elements("customdatadirectoryname").Single();
            Assert.AreEqual(NativeSr5CreationProfiles.PackageSelectionKey, selection.Element("directoryname")!.Value);
            Assert.AreEqual("True", selection.Element("enabled")!.Value);
            Assert.AreEqual("0", selection.Element("order")!.Value);
            var amendment = inputs.EffectivePolicy.Sources.Single(row =>
                row.Kind == CharacterCreationPolicySourceKind.SelectedAmend);
            Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(amendment.ContentDigest));

            // Check the shipped amendment's compiled result, not just its name/inventory.
            var cramped = inputs.Lifestyles.Authority.QualityOptions.Single(row =>
                row.SourceId == Guid.Parse("6c47713d-46ba-495d-800c-f77c306cf9df"));
            Assert.AreEqual(1, cramped.ComfortsMaximumModifier);
            Assert.AreEqual(1, cramped.SecurityMaximumModifier);
            Assert.IsNotNull(cramped.Mechanics);
            Assert.IsTrue(cramped.Mechanics.Required.Any(row =>
                row.Kind == CharacterCreationLifestyleMechanicsRules.StartingBasePointsPredicate && row.Value == "3"));

            var request = MetatypeCostRequest3595(inputs) with { SourcebookSelection = inputs.SourcebookSelection };
            Assert.AreEqual(CharacterCreationPolicyRequirement.Complete, request.PolicyRequirement);
            Assert.AreEqual(CharacterCreationCompleteAssessment.SchemaV4, request.CompleteAssessmentSchema);
            Assert.IsNotNull(prepared.Execution.Resolve(inputs, request, default));
            Assert.IsNotNull(prepared.Execution.Resolve(saved, request, default));
            var unbound = request with
            {
                RuleSourceCaptureDigest = CharacterCreationFinalizationDigest.ComputeUtf8("native-profile4013-unbound"),
            };
            Assert.IsNull(prepared.Execution.Resolve(inputs, unbound, default));
            Assert.IsNull(prepared.Execution.Resolve(saved, unbound, default));

            var authority = CharacterCreationCompleteAssessmentService.AssessAuthority(inputs, request,
                ruleSources: prepared.Execution);
            Assert.IsNotNull(authority.Value, string.Join(",", authority.Blockers));
            Assert.AreEqual(CharacterCreationCompletePhase.Authority, authority.Value.Phase);
            var amendments = AmendmentDomain954(authority.Value);
            Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(store.Get(id).Value!));

            // Earliest Complete regression: absence-only admission cannot authorize
            // this nonempty selection. Unsupported must fail, never count as a pass.
            Assert.AreEqual(CharacterCreationCompleteEvaluability.CandidateDependent, amendments.Evaluability,
                $"Native Priority's bound lifestyle amendment needs real selected-source execution: {amendments.Reason}.");
            Assert.AreEqual(CharacterCreationCompleteCoverage.Pending, amendments.Coverage);
            Assert.IsNull(amendments.EvaluationDigest);

            // PrepareStandardRacialInitiative3595 stops at attributes. As in the
            // MetatypeCostRequest3595 review, supply a real native-language choice.
            var native = inputs.Skills.Authority.KnowledgeSkills.First(row => row.CanBeNativeLanguage);
            var candidateRequest = request with
            {
                Selections = request.Selections with
                {
                    SkillAllocations = [new(native.SourceSkillId, CharacterCreationSkillKinds.Knowledge, null, null, true)]
                }
            };
            Assert.AreEqual(0, candidateRequest.Selections.Lifestyles.Count);
            Assert.IsNull(candidateRequest.Selections.StartingLifestyleId);
            Assert.IsFalse(inputs.Lifestyles.Qualities.Authority.Options.Any(row =>
                candidateRequest.Selections.QualityOptionIds.Contains(row.OptionId)
                && row.Name.StartsWith("Albinism", StringComparison.Ordinal)));
            var observed = RestoreObserved839(prepared);
            var reviewed = CharacterCreationCompletionReviewService.Review(inputs, candidateRequest,
                ruleSources: new CharacterCreationRuleSourceExecutionContext(observed, queries));
            Assert.IsNotNull(reviewed.Value?.CompleteAssessment, string.Join(",", reviewed.Blockers));
            var assessment = reviewed.Value!.CompleteAssessment!;
            Assert.AreEqual(true, assessment.MechanicalSucceeded,
                "The candidate fixture must reach source execution: " + string.Join(",", reviewed.Blockers));
            Assert.AreEqual(inputs.SnapshotDigest, assessment.InputsSnapshotDigest);
            Assert.AreEqual(inputs.Skills.Binding.RawCharacterXmlDigest, assessment.RawCharacterXmlDigest);
            Assert.AreEqual(inputs.EffectivePolicy.PolicyDigest, assessment.PolicyDigest);
            Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(reviewed.Value.Request), assessment.RequestDigest);

            var invocation = observed.Invocations.Single();
            Assert.IsTrue(invocation.HasLifecycleResultV1);
            Assert.AreEqual(assessment.RequestDigest, invocation.RequestDigest);
            Assert.AreEqual(assessment.PolicyDigest, invocation.PolicyDigest);
            Assert.AreEqual(inputs.RuleSourceCaptureDigest, invocation.CaptureDigest);
            var lifestyleSource = inputs.EffectivePolicy.Sources.Single(row =>
                row.Kind == CharacterCreationPolicySourceKind.Rules && row.SourceId == "lifestyles");
            var lifestyles = observed.Reports.Single(row => row.Scope == "lifestyles");
            Assert.AreEqual($"source:{lifestyleSource.Kind}:{lifestyleSource.Order}", lifestyles.ObligationId);
            Assert.AreEqual(lifestyleSource.ContentDigest, lifestyles.SourceDigest);
            Assert.IsTrue(invocation.TryGetCompletedConsumer("lifestyles", out var lifestyleConsumer));
            Assert.AreEqual(lifestyleConsumer, lifestyles.ConsumerDigest);
            Assert.IsTrue(lifestyles.IsComplete, "Native Priority lifestyle source gaps: " + string.Join(",",
                lifestyles.Operations.Where(row => row.Disposition == CharacterCreationSourceOperationDisposition.Unconsumed)
                    .Select(row => row.Path)));
            AssertSource696(inputs, assessment, "lifestyles", CharacterCreationCompleteCoverage.Evaluated);

            // Empty lifestyle choices still execute the native Street terms. The
            // source report does not supply a roll; submit one to the Finish consumer.
            Assert.IsNotNull(invocation.Lifestyles718);
            Assert.AreEqual(0, invocation.Lifestyles718!.Count);
            Assert.IsNull(invocation.StartingLifestyleId718);
            Assert.IsTrue(lifestyles.Operations.Any(row => row.Path.Contains("/dice[", StringComparison.Ordinal)
                && row.Disposition == CharacterCreationSourceOperationDisposition.Compiled && row.ConsumedValue718 == "1"));
            Assert.IsTrue(lifestyles.Operations.Any(row => row.Path.Contains("/multiplier[", StringComparison.Ordinal)
                && row.Disposition == CharacterCreationSourceOperationDisposition.Compiled && row.ConsumedValue718 == "20"));
            Assert.IsTrue(lifestyles.Operations.Any(row => row.OperationResult718?.Contains(
                "\"CashChoiceExecuted\":false", StringComparison.Ordinal) == true));
            var current = resolver.TryCreateContext(saved.Document.Content);
            Assert.IsNotNull(current);
            Assert.IsTrue(current!.TryResolveCreationDefaultStartingNuyen(out var source));
            Assert.IsNotNull(source);
            Assert.AreEqual("Street", source!.Name);
            Assert.AreEqual(1, source.Dice);
            Assert.AreEqual(20m, source.Multiplier);
            var lifestyleAuthority = invocation.LifestyleAuthority718;
            Assert.IsNotNull(lifestyleAuthority);
            Assert.IsTrue(CharacterCreationFinalizationStartingCashRules.TryPrepare(source, lifestyleAuthority,
                new CharacterCreationStartingCashChoice(source.AuthorityDigest, 4), out var cash));
            Assert.IsTrue(CharacterCreationFinalizationStartingCashRules.TryProject(id, cash,
                out decimal amount, out var street));
            Assert.AreEqual(80m, amount);
            Assert.AreEqual("Street", street!.Element("baselifestyle")!.Value);
            Assert.AreEqual("0", street.Element("cost")!.Value);
            Assert.AreEqual("1", street.Element("dice")!.Value);
            Assert.AreEqual("20", street.Element("multiplier")!.Value);
            Assert.IsFalse(CharacterCreationFinalizationStartingCashRules.TryPrepare(source, lifestyleAuthority,
                new CharacterCreationStartingCashChoice(source.AuthorityDigest, source.Dice * 6 + 1), out _));

            // A compiled catalogue or admitted package is not selected-amendment
            // execution. Both obligations need evidence from this real candidate.
            var evaluatedAmendments = AmendmentDomain954(assessment);
            Assert.AreEqual(CharacterCreationCompleteCoverage.Evaluated, evaluatedAmendments.Coverage,
                $"Native Priority amendment execution is unresolved: {evaluatedAmendments.Reason}.");
            Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(evaluatedAmendments.EvaluationDigest));
            var selectedAmendment = assessment.Obligations.Single(row =>
                row.Kind == CharacterCreationCompleteObligationKind.Source
                && row.SourceKind == amendment.Kind && row.SourceOrder == amendment.Order);
            Assert.AreEqual(CharacterCreationCompleteEvaluability.CandidateDependent, selectedAmendment.Evaluability);
            Assert.AreEqual(CharacterCreationCompleteCoverage.Evaluated, selectedAmendment.Coverage,
                $"The selected lifestyle amendment needs its own execution: {selectedAmendment.Reason}.");
            Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(selectedAmendment.EvaluationDigest));

            // Neither the public inventory nor the successful source report may
            // authorize another binding or a review without private execution.
            var rejectedCapture = RestoreObserved839(prepared);
            var wrongRequest = candidateRequest with { RuleSourceCaptureDigest = unbound.RuleSourceCaptureDigest };
            var rejected = CharacterCreationCompletionReviewService.Review(inputs, wrongRequest,
                ruleSources: new CharacterCreationRuleSourceExecutionContext(rejectedCapture, queries));
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, rejected.Outcome);
            Assert.IsNull(rejected.Value);
            CollectionAssert.AreEqual(new[] { CharacterCreationCompletionReviewSchemas.RequestInvalid }, rejected.Blockers.ToArray());
            Assert.AreEqual(0, rejectedCapture.Invocations.Count);
            Assert.AreEqual(0, rejectedCapture.Reports.Count);
            var missingExecution = CharacterCreationCompletionReviewService.Review(inputs, candidateRequest);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, missingExecution.Outcome);
            Assert.IsNull(missingExecution.Value);
            CollectionAssert.AreEqual(new[] { CharacterCreationCompletionReviewSchemas.RequestInvalid }, missingExecution.Blockers.ToArray());
            Assert.AreEqual(0, owners.ActiveLeases);
            Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(store.Get(id).Value!));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
