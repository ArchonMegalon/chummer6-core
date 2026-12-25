using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Ready4039 = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void NativeVehicle4039_cold_vehicle_first_unfinished_troll_reaches_sourcebook_authority_and_v4_replay()
    {
        WithNativePriorityTroll4039((store, _, queries, id, sourceRoot) =>
        {
            var saved = store.Get(id).Value!;
            string before = CharacterCreationFinalizationDigest.Compute(saved);
            var auxiliary = saved.Document.AuxiliaryState;
            Assert.IsNull(auxiliary.CharacterCreationSkillsDraft);
            Assert.IsNull(auxiliary.CharacterCreationSkillsReceipts);
            Assert.IsNull(auxiliary.CharacterCreationQualitiesDraft);
            Assert.IsNull(auxiliary.CharacterCreationMagicResonanceDraft);
            Assert.IsNull(auxiliary.CharacterCreationCompletionDrafts);

            // The first completion opening uses Android's flags on a fresh
            // resolver. No minimal opening may warm its retained-source path.
            var cold = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(sourceRoot, sourceRoot, null));
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            IOwnerBoundCharacterCreationCompletionReader reader = new OwnerBoundCharacterCreationCompletionReader(
                store, owners, cold, queries);
            var opening = reader.LoadCompletionInputsWithInitiativeSourceExecution(owners.Capture(),
                new(id) { IncludeKarmaPurchasePolicy = true, IncludeVehicleCompletion = true },
                includeLoadout: true, includeSourcebooks: true);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, opening.Outcome,
                "Cold Android opening: " + string.Join(",", opening.Blockers));
            Assert.IsNotNull(opening.Value);
            var prepared = opening.Value!;
            var inputs = prepared.Inputs;
            Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4, inputs.RuleSourceExecutionSchema);
            Assert.AreEqual(NativeSr5CreationProfiles.Priority, inputs.EffectivePolicy!.SettingsProfileId);
            Assert.AreEqual(CharacterCreationFinalizationDigest.ComputeUtf8(saved.Document.Content),
                inputs.Skills.Binding.RawCharacterXmlDigest);
            Assert.IsNotNull(inputs.Skills.KarmaPurchasePolicy);
            Assert.IsNotNull(inputs.SourcebookSelection);
            Assert.IsTrue(inputs.SourcebookSelection!.IsValid());
            Assert.IsNull(inputs.Skills.SavedSkillsState);

            // Blades is only a preference. Preserve the actual unfinished
            // selections, including the absence of a native-language choice.
            var blades = inputs.Skills.Authority.ActiveSkills.Single(row => row.Name == "Blades");
            var request = MetatypeCostRequest3595(inputs) with { SourcebookSelection = inputs.SourcebookSelection };
            Assert.AreEqual(CharacterCreationPolicyRequirement.Complete, request.PolicyRequirement);
            Assert.AreEqual(CharacterCreationCompleteAssessment.SchemaV4, request.CompleteAssessmentSchema);
            Assert.AreEqual(0, inputs.Skills.Allocations.Count);
            Assert.AreEqual(0, request.Selections.SkillAllocations.Count);
            Assert.AreEqual(0, request.Selections.GroupAllocations.Count);
            Assert.IsFalse(request.Selections.SkillAllocations.Any(row => row.SourceSkillId == blades.SourceSkillId));

            // Reconstruct from the private V4 bytes, without a successful
            // candidate, review, fabricated lifecycle result or saved witness.
            Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
                prepared.Execution.ExportPrivateInputs(), inputs.RuleSourceCaptureDigest!, out var capture));
            Assert.AreEqual(inputs.SourcebookSelection, capture!.SourcebookSelection);
            var replay = new CharacterCreationRuleSourceExecutionContext(capture, queries);
            Assert.IsNotNull(replay.Resolve(saved, request, default), "Original unfinished selections must replay under V4.");

            string? authorityDigest = null;
            var changedSelection = inputs.SourcebookSelection! with
            {
                FilterInputsDigest = CharacterCreationFinalizationDigest.ComputeUtf8("native-vehicle4039-changed-selection")
            };
            foreach (var execution in new[] { prepared.Execution, replay })
            {
                // This is the public Prepare gate that Android previously
                // stopped at with creation-sourcebooks-authority-unavailable.
                var authority = CharacterCreationCompleteAssessmentService.AssessAuthority(inputs, request,
                    ruleSources: execution);
                Assert.IsFalse(authority.Blockers.Contains(CharacterCreationSourcebookSelectionAuthority.Unavailable),
                    string.Join(",", authority.Blockers));
                Assert.IsNotNull(authority.Value, string.Join(",", authority.Blockers));
                var assessment = authority.Value!;
                Assert.AreEqual(CharacterCreationCompletePhase.Authority, assessment.Phase);
                Assert.AreEqual(inputs.SnapshotDigest, assessment.InputsSnapshotDigest);
                Assert.AreEqual(inputs.Skills.Binding.RawCharacterXmlDigest, assessment.RawCharacterXmlDigest);
                Assert.AreEqual(inputs.EffectivePolicy.PolicyDigest, assessment.PolicyDigest);
                Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(request), assessment.RequestDigest);
                Assert.IsNull(assessment.MechanicalSucceeded);
                Assert.IsFalse(assessment.SatisfiesComplete);
                var books = assessment.Obligations.Where(row =>
                    row.Kind == CharacterCreationCompleteObligationKind.Sourcebook).ToArray();
                Assert.IsTrue(books.Length > 0);
                foreach (var book in books)
                {
                    Assert.AreEqual(CharacterCreationCompleteEvaluability.CandidateDependent, book.Evaluability);
                    Assert.AreEqual(CharacterCreationCompleteCoverage.Pending, book.Coverage);
                    Assert.IsNull(book.EvaluationDigest);
                }
                authorityDigest ??= CharacterCreationFinalizationDigest.Compute(assessment);
                Assert.AreEqual(authorityDigest, CharacterCreationFinalizationDigest.Compute(assessment));

                foreach (var invalid in new[] { request with { SourcebookSelection = null },
                    request with { SourcebookSelection = changedSelection } })
                {
                    var rejected = CharacterCreationCompleteAssessmentService.AssessAuthority(inputs, invalid,
                        ruleSources: execution);
                    Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, rejected.Outcome);
                    Assert.IsNull(rejected.Value);
                    Assert.IsNull(execution.Resolve(saved, invalid, default));
                }

                // Matching public hashes cannot replace the captured selection.
                var changedInputs = inputs with { SourcebookSelection = changedSelection };
                changedInputs = changedInputs with
                {
                    SnapshotDigest = CharacterCreationCompletionReviewRules.ComputeInputsDigest(changedInputs)
                };
                var changedRequest = request with
                {
                    InputsSnapshotDigest = changedInputs.SnapshotDigest, SourcebookSelection = changedSelection
                };
                var rebound = CharacterCreationCompleteAssessmentService.AssessAuthority(changedInputs, changedRequest,
                    ruleSources: execution);
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, rebound.Outcome);
                Assert.IsNull(rebound.Value);
            }

            var missingExecution = CharacterCreationCompleteAssessmentService.AssessAuthority(inputs, request);
            Assert.IsNull(missingExecution.Value);
            CollectionAssert.Contains(missingExecution.Blockers.ToArray(), CharacterCreationSourcebookSelectionAuthority.Unavailable);
            Assert.AreEqual(0, owners.ActiveLeases);
            Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(store.Get(id).Value!));
            // Candidate planning/search, proposal review, Apply, and Android
            // presentation remain outside this authority-only regression.
        });
    }

    [TestMethod]
    public void NativeVehicle4039_priority_troll_vehicle_opening_preflights_with_bound_v4_sourcebooks()
    {
        WithNativePriorityTroll4039((store, resolver, queries, id, _) =>
        {
            var saved = store.Get(id).Value!;
            string before = CharacterCreationFinalizationDigest.Compute(saved);
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var owner = owners.Capture();
            IOwnerBoundCharacterCreationCompletionReader reader = new OwnerBoundCharacterCreationCompletionReader(
                store, owners, resolver, queries);

            // NativeProfile4013's minimal opening and the vehicle-aware opening
            // must both use this same real native runner and its saved drafts.
            var minimal = Success425(reader.LoadCompletionInputsWithInitiativeSourceExecution(
                owner, new(id), includeLoadout: true, includeSourcebooks: true));
            var vehicleOpening = reader.LoadCompletionInputsWithInitiativeSourceExecution(owner,
                new(id) { IncludeKarmaPurchasePolicy = true, IncludeVehicleCompletion = true },
                includeLoadout: true, includeSourcebooks: true);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, vehicleOpening.Outcome,
                "Vehicle-aware native opening must reach proposal inputs: " + string.Join(",", vehicleOpening.Blockers));
            Assert.IsNotNull(vehicleOpening.Value);
            var vehicles = vehicleOpening.Value!;
            Assert.AreEqual(0, owners.ActiveLeases);
            Assert.AreEqual(minimal.Inputs.Skills.Binding.RawCharacterXmlDigest,
                vehicles.Inputs.Skills.Binding.RawCharacterXmlDigest);
            Assert.AreEqual(minimal.Inputs.EffectivePolicy!.SettingsProfileId,
                vehicles.Inputs.EffectivePolicy!.SettingsProfileId);
            Assert.IsNotNull(minimal.Inputs.SourcebookSelection);
            Assert.IsNotNull(vehicles.Inputs.SourcebookSelection);
            Assert.AreEqual(minimal.Inputs.SourcebookSelection!.CatalogueXmlDigest,
                vehicles.Inputs.SourcebookSelection!.CatalogueXmlDigest);
            var minimalAmendment = minimal.Inputs.EffectivePolicy.Sources.Single(row =>
                row.Kind == CharacterCreationPolicySourceKind.SelectedAmend);
            var vehicleAmendment = vehicles.Inputs.EffectivePolicy.Sources.Single(row =>
                row.Kind == CharacterCreationPolicySourceKind.SelectedAmend);
            Assert.AreEqual(minimalAmendment.ContentDigest, vehicleAmendment.ContentDigest);

            foreach (var prepared in new[] { minimal, vehicles })
            {
                var inputs = prepared.Inputs;
                Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4,
                    inputs.RuleSourceExecutionSchema);
                Assert.AreEqual(NativeSr5CreationProfiles.Priority, inputs.EffectivePolicy!.SettingsProfileId);
                Assert.IsTrue(inputs.SourcebookSelection!.IsValid());
                Assert.AreEqual(CharacterCreationFinalizationDigest.ComputeUtf8(saved.Document.Content),
                    inputs.Skills.Binding.RawCharacterXmlDigest);

                // Reuse 4013's Complete request and actual native-language choice.
                // No source-execution or lifecycle result is manufactured here.
                var native = inputs.Skills.Authority.KnowledgeSkills.First(row => row.CanBeNativeLanguage);
                var request = MetatypeCostRequest3595(inputs) with { SourcebookSelection = inputs.SourcebookSelection };
                request = request with { Selections = request.Selections with
                {
                    SkillAllocations = [new(native.SourceSkillId, CharacterCreationSkillKinds.Knowledge, null, null, true)]
                } };
                Assert.AreEqual(CharacterCreationPolicyRequirement.Complete, request.PolicyRequirement);
                Assert.AreEqual(CharacterCreationCompleteAssessment.SchemaV4, request.CompleteAssessmentSchema);
                Assert.IsNotNull(prepared.Execution.Resolve(saved, request, default));
                var reviewed = CharacterCreationCompletionReviewService.Review(inputs, request,
                    ruleSources: prepared.Execution);
                Assert.IsNotNull(reviewed.Value?.CompleteAssessment, string.Join(",", reviewed.Blockers));
                var assessment = reviewed.Value!.CompleteAssessment!;
                Assert.AreEqual(true, assessment.MechanicalSucceeded,
                    "Real candidate preflight must reach source execution: " + string.Join(",", reviewed.Blockers));
                Assert.AreEqual(inputs.SourcebookSelection, reviewed.Value.Request.SourcebookSelection);
                Assert.AreEqual(inputs.SnapshotDigest, assessment.InputsSnapshotDigest);
                Assert.AreEqual(inputs.Skills.Binding.RawCharacterXmlDigest, assessment.RawCharacterXmlDigest);
                Assert.AreEqual(inputs.EffectivePolicy.PolicyDigest, assessment.PolicyDigest);
                Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(reviewed.Value.Request), assessment.RequestDigest);
                AssertBooks800(inputs, assessment);
                AssertSource696(inputs, assessment, "lifestyles", CharacterCreationCompleteCoverage.Evaluated);
                var amendments = AmendmentDomain954(assessment);
                Assert.AreEqual(CharacterCreationCompleteCoverage.Evaluated, amendments.Coverage, amendments.Reason.ToString());
                Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(amendments.EvaluationDigest));
                var amendment = inputs.EffectivePolicy.Sources.Single(row =>
                    row.Kind == CharacterCreationPolicySourceKind.SelectedAmend);
                var obligation = assessment.Obligations.Single(row => row.Kind == CharacterCreationCompleteObligationKind.Source
                    && row.SourceKind == amendment.Kind && row.SourceOrder == amendment.Order);
                Assert.AreEqual(CharacterCreationCompleteCoverage.Evaluated, obligation.Coverage, obligation.Reason.ToString());
                Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(obligation.EvaluationDigest));
            }

            Assert.AreEqual(0, owners.ActiveLeases);
            Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(store.Get(id).Value!));
        });
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void NativeVehicle4039_v4_review_without_vehicle_selection_reconstructs_exact_capture(bool includeVehicles)
    {
        WithNativePriorityTroll4039((store, resolver, queries, id, _) =>
        {
            var saved = store.Get(id).Value!;
            string before = CharacterCreationFinalizationDigest.Compute(saved);
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            IOwnerBoundCharacterCreationCompletionReader reader = new OwnerBoundCharacterCreationCompletionReader(
                store, owners, resolver, queries);
            var prepared = Success425(reader.LoadCompletionInputsWithInitiativeSourceExecution(owners.Capture(),
                new(id) { IncludeKarmaPurchasePolicy = true, IncludeVehicleCompletion = includeVehicles },
                includeLoadout: true, includeSourcebooks: true));
            var inputs = prepared.Inputs;
            var request = MetatypeCostRequest3595(inputs) with { SourcebookSelection = inputs.SourcebookSelection };
            Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4, request.RuleSourceExecutionSchema);
            Assert.IsNull(request.Selections.Vehicles);
            Assert.IsNotNull(request.SourcebookSelection);

            // These are the opening's exact private bytes and digest. The V4
            // continuation reader also requests vehicle capture unconditionally,
            // even when the resulting proposal has no vehicle selection.
            byte[] expected = prepared.Execution.ExportPrivateInputs();
            Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
                expected, inputs.RuleSourceCaptureDigest!, out var captured));
            Assert.AreEqual(request.RuleSourceCaptureDigest, captured!.IntegrityDigest);
            Assert.AreEqual(request.SourcebookSelection, captured.SourcebookSelection);
            Assert.IsTrue(captured.MatchesOriginalCharacter(saved.Document.Content));
            CollectionAssert.AreEqual(expected, captured.ExportPrivateInputs());

            var admitted = V4Sources905(resolver);
            Assert.IsTrue(((ICharacterCreationRuleSourceCapture)admitted).TryCaptureSourcebookRuleSources(
                saved.Document.Content, out var historical));
            Assert.IsNull(historical!.CompatibilityProfile);
            if (includeVehicles)
            {
                Assert.IsTrue(Chummer5aLegacyImportCompatibility.IsSupportedProfile(captured.CompatibilityProfile));
                Assert.AreNotEqual(historical.IntegrityDigest, captured.IntegrityDigest,
                    "Vehicle-compatible planning must exercise a different real capture recipe.");
            }
            else
            {
                Assert.IsNull(captured.CompatibilityProfile);
                Assert.AreEqual(historical.IntegrityDigest, captured.IntegrityDigest);
                CollectionAssert.AreEqual(historical.ExportPrivateInputs(), expected,
                    "Historical sourcebook requests must retain their original bytes and digest.");
            }

            using var scope = ((ICharacterSourceDataResolverOperationScopeFactory)admitted).CreateOperationScope();
            var current = CharacterCreationCompletionDraftReviewer.CaptureCurrentSources(
                scope, saved.Document.Content, request);
            Assert.IsNotNull(current);
            Assert.AreEqual(captured.IntegrityDigest, current.IntegrityDigest,
                "Live V4 review must select the expected recipe even without a vehicle selection.");
            CollectionAssert.AreEqual(expected, current.ExportPrivateInputs());

            // Exercise the same source/input admission used by Draft Prepare;
            // this unfinished Troll needs no fabricated successful review.
            var loaded = OwnerBoundCharacterCreationCompletionReader.LoadForProposal(store, scope, queries,
                new(id) { IncludeKarmaPurchasePolicy = true }, request, default);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, loaded.Outcome, string.Join(",", loaded.Blockers));
            Assert.IsNotNull(loaded.Value);
            Assert.AreEqual(inputs.SnapshotDigest, loaded.Value.SnapshotDigest);
            Assert.AreEqual(inputs.RuleSourceCaptureDigest, loaded.Value.RuleSourceCaptureDigest);
            Assert.AreEqual(0, owners.ActiveLeases);
            Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(store.Get(id).Value!));
        });
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void NativeVehicle4039_v4_review_recipe_does_not_admit_source_drift(bool includeVehicles)
    {
        WithNativePriorityTroll4039((store, resolver, queries, id, sourceRoot) =>
        {
            var saved = store.Get(id).Value!;
            string before = CharacterCreationFinalizationDigest.Compute(saved);
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            IOwnerBoundCharacterCreationCompletionReader reader = new OwnerBoundCharacterCreationCompletionReader(
                store, owners, resolver, queries);
            var prepared = Success425(reader.LoadCompletionInputsWithInitiativeSourceExecution(owners.Capture(),
                new(id) { IncludeKarmaPurchasePolicy = true, IncludeVehicleCompletion = includeVehicles },
                includeLoadout: true, includeSourcebooks: true));
            var request = MetatypeCostRequest3595(prepared.Inputs) with
                { SourcebookSelection = prepared.Inputs.SourcebookSelection };
            Assert.IsNull(request.Selections.Vehicles);
            Assert.IsNotNull(request.SourcebookSelection);

            // Change real source bytes only in the fixture's isolated copy.
            // Whitespace leaves rules intact but cannot retain capture authority.
            File.AppendAllText(Path.Combine(sourceRoot, "data", "books.xml"), Environment.NewLine);
            var fresh = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(sourceRoot, sourceRoot, null));
            var admitted = V4Sources905(fresh);
            using var scope = ((ICharacterSourceDataResolverOperationScopeFactory)admitted).CreateOperationScope();
            var current = CharacterCreationCompletionDraftReviewer.CaptureCurrentSources(
                scope, saved.Document.Content, request);
            Assert.IsTrue(current is null || current.IntegrityDigest != request.RuleSourceCaptureDigest,
                "Recipe reconstruction must observe current bytes rather than reuse the expected capture.");
            CharacterCreationRuleSourceCapture? accepted = null;
            var loaded = OwnerBoundCharacterCreationCompletionReader.LoadForProposal(store, scope, queries,
                new(id) { IncludeKarmaPurchasePolicy = true }, request, default, captured: value => accepted = value);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, loaded.Outcome);
            Assert.IsNull(loaded.Value);
            Assert.IsNull(accepted);
            CollectionAssert.AreEqual(new[] { CharacterCreationSourcebookSelectionAuthority.Unavailable }, loaded.Blockers.ToArray());
            Assert.AreEqual(0, owners.ActiveLeases);
            Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(store.Get(id).Value!));
        }, copySources: true);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void NativeVehicle4039_extra_package_amendment_refuses_completion_opening(bool includeVehicles)
    {
        WithNativePriorityTroll4039((store, resolver, queries, id, sourceRoot) =>
        {
            var saved = store.Get(id).Value!;
            string before = CharacterCreationFinalizationDigest.Compute(saved);
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var owner = owners.Capture();
            var request = new CharacterCreationSkillsLoadRequest(id)
                { IncludeKarmaPurchasePolicy = true, IncludeVehicleCompletion = includeVehicles };
            IOwnerBoundCharacterCreationCompletionReader reader = new OwnerBoundCharacterCreationCompletionReader(
                store, owners, resolver, queries);
            var admitted = reader.LoadCompletionInputsWithInitiativeSourceExecution(
                owner, request, includeLoadout: true, includeSourcebooks: true);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, admitted.Outcome, string.Join(",", admitted.Blockers));
            Assert.IsNotNull(admitted.Value?.Inputs.SourcebookSelection);

            // Keep the shipped manifest and both pinned assets unchanged. Add
            // another executable amendment to the recursive package inventory,
            // using shipped mechanics rather than an invented rule or flags.
            string package = Path.Combine(sourceRoot, "customdata", NativeSr5CreationProfiles.PackageDirectory);
            string extra = Path.Combine(package, "extra");
            Directory.CreateDirectory(extra);
            File.Copy(Path.Combine(package, "amend_lifestyles.xml"), Path.Combine(extra, "amend_lifestyles.xml"));

            // A fresh live read must not reuse the earlier capture to admit the
            // now unsupported package or silently open against stock sources.
            var fresh = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(sourceRoot, sourceRoot, null));
            IOwnerBoundCharacterCreationCompletionReader freshReader = new OwnerBoundCharacterCreationCompletionReader(
                store, owners, fresh, queries);
            var rejected = freshReader.LoadCompletionInputsWithInitiativeSourceExecution(
                owner, request, includeLoadout: true, includeSourcebooks: true);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, rejected.Outcome);
            Assert.IsNull(rejected.Value);
            CollectionAssert.AreEqual(new[] { CharacterCreationSourcebookSelectionAuthority.Unavailable }, rejected.Blockers.ToArray());
            Assert.AreEqual(0, owners.ActiveLeases);
            Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(store.Get(id).Value!));
        }, copySources: true);
    }

    private static void WithNativePriorityTroll4039(Action<FileWorkspaceStore, FileSystemCharacterSourceDataResolver,
        ICharacterFileQueries, CharacterWorkspaceId, string> inspect, bool copySources = false)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"chummer-native-vehicle4039-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            string coreRoot = Ready4039.FindCoreRoot();
            string sourceRoot = coreRoot;
            if (copySources)
            {
                // Same shipped-data isolation as NativeNegative4023; mutate only
                // the test's copy after the canonical Troll setup has succeeded.
                sourceRoot = Path.Combine(directory, "source");
                string data = Path.Combine(sourceRoot, "data");
                Directory.CreateDirectory(data);
                foreach (string file in Directory.EnumerateFiles(Path.Combine(coreRoot, "Chummer", "data"), "*.xml"))
                    File.Copy(file, Path.Combine(data, Path.GetFileName(file)));
                string shippedPackage = Path.Combine(coreRoot, "Chummer", "customdata", NativeSr5CreationProfiles.PackageDirectory);
                string package = Path.Combine(sourceRoot, "customdata", NativeSr5CreationProfiles.PackageDirectory);
                Directory.CreateDirectory(package);
                foreach (string file in Directory.EnumerateFiles(shippedPackage, "*", SearchOption.AllDirectories))
                {
                    string destination = Path.Combine(package, Path.GetRelativePath(shippedPackage, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Copy(file, destination);
                }
            }

            Assert.IsTrue(CharacterCreationBootstrapProfiles.TryResolveCanonicalSettingsProfileId(
                RulesetDefaults.Sr5, CharacterCreationBuildMethods.Priority, out string profileId));
            Assert.AreEqual(NativeSr5CreationProfiles.Priority, profileId);
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(sourceRoot, sourceRoot, null));
            var queries = new XmlCharacterFileQueries(new CharacterFileService());
            var store = new FileWorkspaceStore(Path.Combine(directory, "workspaces"));
            var codec = new Sr5WorkspaceCodec(queries,
                new XmlCharacterSectionQueries(new CharacterSectionService(resolver)),
                new XmlCharacterMetadataCommands(new CharacterFileService()));
            var created = new CharacterCreationBootstrapService(store,
                new RulesetWorkspaceCodecResolver([codec]), queries, resolver).Create(new(
                    CharacterCreationBootstrapSchemas.RequestV1,
                    CharacterCreationBootstrapStages.AwaitingFoundationSelection,
                    RulesetDefaults.Sr5, "Native Priority Troll", "Native4039",
                    CharacterCreationBuildMethods.Priority, profileId));
            Assert.AreEqual(CharacterCreationBootstrapOutcomes.Success, created.Outcome, string.Join(",", created.Blockers));
            var id = created.Value!.WorkspaceId;
            PrepareStandardRacialInitiative3595(store, resolver, queries, id, "Troll", albinism: false);
            var saved = store.Get(id).Value!;
            var character = XDocument.Parse(saved.Document.Content).Root!;
            Assert.AreEqual(profileId, character.Element("settings")!.Value);
            Assert.AreEqual(CharacterCreationBuildMethods.Priority, character.Element("buildmethod")!.Value);
            Assert.AreEqual(NativeSr5CreationProfiles.PackageDirectory,
                character.Element("customdatadirectorynames")!.Elements("directoryname").Single().Value);
            Assert.AreEqual("Troll", saved.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!.HeritageSelection!.MetatypeName);
            inspect(store, resolver, queries, id, sourceRoot);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
