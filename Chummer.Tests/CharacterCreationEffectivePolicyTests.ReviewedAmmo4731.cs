using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void ReviewedAmmo4731_initial_round_survives_review_completion_and_Career_apply()
    {
        using var context = ReviewedApplyContext4637();
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = PrepareReviewedApply4637(context, store, writes);
        var stamp = prepared.Owners.Capture();
        var before = PersistedBytes925(context);
        using var validation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        var reader = new OwnerBoundCharacterCreationCompletionReader(store, prepared.Owners, context.Resolver, context.Queries);
        var loaded = Success425(reader.LoadCompletionInputsWithInitiativeSourceExecution(stamp,
            new(context.WorkspaceId), includeLoadout: true, includeSourcebooks: true));
        var inputs = loaded.Inputs;
        Assert.AreEqual(prepared.Review.Proposal.InputsSnapshotDigest, inputs.SnapshotDigest);
        Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4, inputs.RuleSourceExecutionSchema);
        Assert.AreEqual(CharacterCreationCompletionConsumerPolicy.SchemaV5, inputs.EffectivePolicy!.Consumers!.Schema);
        Assert.AreEqual(0, prepared.Review.Proposal.Selections.Gear.Count);
        Assert.AreEqual(0, inputs.Loadout!.OriginalSelections.Weapons.Count);

        // Canonical, unmodified SR5 sources: an ordinary single-shot firearm and
        // seven purchased cartridges. The assignment alone must leave it empty.
        var weapon = inputs.Loadout.Authority.Options.Single(row => row.IsSelectable
            && row.Kind == CharacterCreationLoadoutKinds.Weapon
            && row.SourceId == Guid.Parse("61c59a89-3c51-46b7-880a-933b29394315"));
        var ammo = inputs.Lifestyles.Gear.State.Authority.Options.Single(row => row.IsSelectable
            && row.SourceId == Guid.Parse("b2a0b340-c793-4322-8422-8b03d18a6fae"));
        var weaponSource = XElement.Parse(weapon.SourceNodeXml);
        string category = weaponSource.Element("ammocategory")?.Value ?? weaponSource.Element("category")!.Value;
        var proposal = prepared.Review.Proposal with
        {
            Selections = prepared.Review.Proposal.Selections with
            {
                // Retain the saved quality basket. The separate Apply fixture adds Ambidextrous.
                QualityOptionIds = inputs.Lifestyles.Qualities.SelectedOptionIds.ToArray(),
                Gear = [new(ammo.OptionId, 7)],
                Loadout = new([new(weapon.OptionId)], []),
                AmmunitionAssignments = [new(ammo.OptionId, ammo.SourceNodeDigest,
                    new(weapon.OptionId, weapon.SourceNodeDigest, 0, category))],
                InitialAmmunitionLoads3847 = null
            }
        };
        Assert.AreEqual(CharacterCreationPolicyRequirement.Complete, proposal.PolicyRequirement);
        Assert.AreEqual(CharacterCreationCompleteAssessment.SchemaV4, proposal.CompleteAssessmentSchema);
        Assert.AreEqual(CharacterCreationAmmunitionEvaluation.ChoicesV1, proposal.EquipmentReviewSchema);
        CharacterCreationCampaignExecutionContext ReviewCampaign() => CharacterCreationCampaignExecutionContext.Capture(
            prepared.Authority, CharacterCreationCampaignPhase.Review);

        var unloaded = CharacterCreationCompletionReviewService.Review(inputs, proposal,
            ruleSources: loaded.Execution, campaign: ReviewCampaign());
        Assert.IsNotNull(unloaded.Value?.Ammunition,
            "Real purchased-stock ammunition choices required: " + string.Join(",", unloaded.Blockers));
        var choices = unloaded.Value!.Ammunition!;
        Assert.IsFalse(choices.IsReady);
        CollectionAssert.AreEqual(new[] { CharacterCreationAmmunitionEvaluation.NotReady }, choices.Blockers.ToArray());
        Assert.AreEqual(0, choices.Weapons.Single().LoadedRounds);
        Assert.AreEqual(7, choices.Ammunition.Single().TotalRounds);
        Assert.AreEqual(7, choices.Ammunition.Single().AvailableRounds);
        Assert.IsNotNull(choices.LoadOptions);
        var option = choices.LoadOptions!.Single(row => row.Selection.WeaponSourceId == weapon.SourceId
            && row.Selection.AmmunitionSourceId == ammo.SourceId && row.Selection.Rounds == 1);
        Assert.AreEqual(6, option.Capacity);
        Assert.AreEqual(7, option.AvailableRounds);
        var load = option.Selection;
        // New owner IDs depend on the complete request. Preserve the compiler's
        // source-only choice, never transplant an observed preview instance ID.
        Assert.IsNull(load.WeaponId);
        Assert.IsNull(load.AmmunitionId);
        proposal = proposal with { Selections = proposal.Selections with { InitialAmmunitionLoads3847 = [load] } };
        var evaluated = CharacterCreationCompletionReviewService.Review(inputs, proposal,
            ruleSources: loaded.Execution, campaign: ReviewCampaign());
        Assert.IsNotNull(evaluated.Value?.CompleteAssessment, string.Join(",", evaluated.Blockers));
        string diagnostic = "Genuine loaded Complete fixture required: " + string.Join(",", evaluated.Blockers)
            + "; " + CompleteDiagnostic788(inputs, evaluated.Value!.CompleteAssessment!);
        Assert.IsTrue(evaluated.Value.CompleteAssessment!.SatisfiesComplete, diagnostic);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, evaluated.Outcome, diagnostic);
        Assert.AreEqual(0, evaluated.Blockers.Count);
        var ready = evaluated.Value.Ammunition;
        Assert.IsNotNull(ready, diagnostic);
        Assert.AreEqual(CharacterCreationAmmunitionEvaluation.SchemaV1, ready!.Schema);
        Assert.IsTrue(ready.IsReady, string.Join(",", ready.Blockers));
        Assert.AreEqual(0, ready.Blockers.Count);
        Assert.AreEqual(inputs.SnapshotDigest, ready.InputsSnapshotDigest);
        Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(proposal), ready.RequestDigest);
        var loadedWeapon = ready.Weapons.Single();
        var effects = ready.Ammunition.Single();
        Assert.AreEqual(weapon.SourceId, loadedWeapon.WeaponSourceId);
        Assert.AreEqual(1, loadedWeapon.LoadedRounds);
        Assert.AreEqual(effects.GearId, loadedWeapon.AmmunitionId);
        Assert.AreEqual(ammo.SourceId, effects.SourceId);
        Assert.AreEqual(load.AmmunitionSourceDigest, effects.SourceDigest);
        Assert.AreEqual(7, effects.TotalRounds);
        Assert.AreEqual(6, effects.AvailableRounds);
        Assert.AreEqual(effects.TotalRounds, effects.AvailableRounds + loadedWeapon.LoadedRounds);
        Assert.AreEqual(0, effects.DamageModifier);
        Assert.AreEqual(0, effects.ArmorPenetrationModifier);
        Assert.AreEqual(load, ready.LoadOptions!.Single().Selection);
        var weaponLine = evaluated.Value.Loadout!.Lines.Single();
        Assert.AreEqual(weapon.SourceId, weaponLine.SourceId);
        Assert.AreEqual(1, weaponLine.Quantity);
        Assert.AreEqual(400m, weaponLine.TotalCost);
        var ammoLine = evaluated.Value.Lifestyles!.Gear.Lines.Single();
        Assert.AreEqual(ammo.SourceId, ammoLine.SourceId);
        Assert.AreEqual(7, ammoLine.Quantity);
        Assert.AreEqual(14m, ammoLine.TotalCost);

        var cash = prepared.Review.Projection.StartingCash.Choice;
        var calculation = Success425(prepared.Service.PrepareCompletionReviewWithCampaign(stamp,
            context.WorkspaceId, proposal, cash, ReviewCampaign()));
        AssertReviewedApplyUnchanged4637(context, store, prepared, writes, before);
        var mismatch = proposal with { Selections = proposal.Selections with
            { InitialAmmunitionLoads3847 = [load with { Rounds = 2 }] } };
        var rejected = prepared.Service.CompleteCompletionReviewWithCampaign(stamp, context.WorkspaceId,
            mismatch, cash, calculation, ReviewCampaign());
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, rejected.Outcome);
        Assert.IsNull(rejected.Value);
        CollectionAssert.Contains(rejected.Blockers.ToArray(), CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        // A failed publication consumes its calculation; the unchanged request
        // must be prepared again before it can publish a review.
        var replay = prepared.Service.CompleteCompletionReviewWithCampaign(stamp, context.WorkspaceId,
            proposal, cash, calculation, ReviewCampaign());
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Conflict, replay.Outcome);
        Assert.IsNull(replay.Value);
        CollectionAssert.Contains(replay.Blockers.ToArray(), CharacterCreationCompletionReviewSchemas.SnapshotConflict);
        AssertReviewedApplyUnchanged4637(context, store, prepared, writes, before);

        var fresh = Success425(prepared.Service.PrepareCompletionReviewWithCampaign(stamp,
            context.WorkspaceId, proposal, cash, ReviewCampaign()));
        var review = Success425(prepared.Service.CompleteCompletionReviewWithCampaign(stamp,
            context.WorkspaceId, proposal, cash, fresh, ReviewCampaign()));
        Assert.AreNotSame(proposal, review.Proposal);
        Assert.AreEqual(JsonSerializer.Serialize(proposal), JsonSerializer.Serialize(review.Proposal));
        Assert.AreEqual(load, review.Proposal.Selections.InitialAmmunitionLoads3847!.Single());
        Assert.AreEqual(cash, review.Projection.StartingCash.Choice);
        AssertReviewedAmmoClip4731(review.Projection.CharacterXml, load);
        var root = XDocument.Parse(review.Projection.CharacterXml).Root!;
        var delta = review.Projection.OrderedDeltas.Single(row => row.Kind == "ammunition-load");
        Assert.AreEqual($"weapon:{root.Element("weapons")!.Element("weapon")!.Element("guid")!.Value}"
            + $":ammunition:{root.Element("gears")!.Element("gear")!.Element("guid")!.Value}", delta.TargetId);
        Assert.AreEqual("0", delta.BeforeValue);
        Assert.AreEqual("1", delta.AfterValue);
        Assert.AreEqual(0m, delta.KarmaCost);
        Assert.AreEqual(0m, delta.NuyenCost);
        AssertReviewedApplyUnchanged4637(context, store, prepared, writes, before);

        var command = Command(review) with { IdempotencyKey = "reviewed-ammo4731-initial-round" };
        Assert.IsTrue(CharacterCreationCompletionTransaction.IsConfirmed(command));
        // Save and readback must independently revalidate the candidate.
        validation.Dispose();
        using var trace = new ReviewedLatencyTrace4719();
        CharacterCreationFinalizationReceipt receipt;
        using (trace.Measure(2))
        {
            receipt = Success425(prepared.Service.ApplyReviewedWithCampaign(stamp, review, command,
                CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        }
        Assert.AreEqual(prepared.Original.ContentRevision, receipt.PreviousContentRevision);
        Assert.AreEqual(prepared.Original.ContentRevision + 1, receipt.ContentRevision);
        Assert.IsTrue(writes.Flushed > 0);
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        using (trace.Measure(3))
        {
            var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
            foreach (var read in new[] { store.Get(context.WorkspaceId), cold.Get(context.WorkspaceId) })
            {
                Assert.IsTrue(read.Success, read.Error);
                var saved = read.Value!;
                Assert.AreEqual(receipt.ContentRevision, saved.ContentRevision);
                Assert.AreEqual(receipt.ContentRevision, saved.SavedRevision);
                Assert.AreEqual(review.Projection.CharacterXml, saved.Document.Content);
                AssertReviewedAmmoClip4731(saved.Document.Content, load);
                Assert.AreEqual(JsonSerializer.Serialize(receipt), JsonSerializer.Serialize(saved.Document.AuxiliaryState
                    .CharacterCreationFinalizationReceipts!.Single().Receipt));
                var authority = saved.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.CompletionAuthority!;
                Assert.AreEqual(prepared.Original.Document.Content, authority.RawCharacterXml);
                Assert.AreEqual(JsonSerializer.Serialize(proposal), JsonSerializer.Serialize(authority.Proposal));
                Assert.AreEqual(load, authority.Proposal.Selections.InitialAmmunitionLoads3847!.Single());
            }
        }
        var committed = PersistedBytes925(context);
        int flushed = writes.Flushed;
        AssertReviewedApplyRejected4613(prepared.Service.ApplyReviewedWithCampaign(stamp, review, command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        Assert.AreEqual(flushed, writes.Flushed);
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    public void ReviewedAmmo4731_native_Troll_mixed_Knife_and_ready_sidearm_confirm_and_apply_with_both_weapons()
    {
        WithMixedAmmo4731(fixture =>
        {
            // This vehicle-first opening has no composite or saved Skills history.
            // Mundane grants are known empty, rather than an unknown/null witness.
            var originalState = fixture.Original.Document.AuxiliaryState;
            var skills = fixture.Inputs.Skills;
            Assert.IsNull(originalState.CharacterCreationCompletionDrafts);
            Assert.IsNull(originalState.CharacterCreationSkillsDraft);
            Assert.IsNull(originalState.CharacterCreationSkillsReceipts);
            Assert.IsNull(skills.CompositeBaseline);
            Assert.IsNull(skills.SavedSkillsState);
            Assert.IsNotNull(skills.AdmittedChoiceOrigins);
            Assert.AreEqual(0, skills.AdmittedChoiceOrigins!.Count);
            var unknownOrigins = skills with { AdmittedChoiceOrigins = null, SnapshotDigest = string.Empty };
            Assert.AreNotEqual(skills.SnapshotDigest, CharacterCreationSkillsDigest.Compute(unknownOrigins),
                "Dropping the known-empty historical witness changes the original Skills snapshot.");

            // Keep the enriched capture and sourcebook identity independently of
            // the ammunition checks below; no vehicle purchase is being proposed.
            Assert.IsNull(fixture.Request.Selections.Vehicles);
            Assert.AreEqual(fixture.Inputs.SnapshotDigest, fixture.Request.InputsSnapshotDigest);
            Assert.AreEqual(fixture.Inputs.RuleSourceCaptureDigest, fixture.Request.RuleSourceCaptureDigest);
            Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
                fixture.Execution.ExportPrivateInputs(), fixture.Inputs.RuleSourceCaptureDigest!, out var capture));
            Assert.IsNotNull(capture);
            Assert.AreEqual(fixture.Inputs.RuleSourceCaptureDigest, capture.IntegrityDigest);
            // The capture binds raw inventory; completion adds settings observations
            // and consumer projections. Resolve each identity against its own evidence.
            var replaySource = capture.CreateReplayResolver().TryCreateContext(fixture.Original.Document.Content);
            Assert.IsNotNull(replaySource);
            Assert.IsTrue(replaySource.TryResolveCreationEffectivePolicy(out var inventory));
            Assert.IsNotNull(inventory);
            Assert.AreEqual(CharacterCreationEffectivePolicyContext.SchemaV1, inventory.Schema);
            Assert.AreEqual(inventory.PolicyDigest, capture.EffectivePolicyDigest);
            var policy = fixture.Inputs.EffectivePolicy!;
            Assert.AreEqual(CharacterCreationEffectivePolicyContext.SchemaV2, policy.Schema);
            Assert.AreEqual(policy.PolicyDigest, fixture.Request.EffectivePolicyDigest);
            Assert.IsTrue(capture.MatchesOriginalCharacter(fixture.Original.Document.Content));
            Assert.IsNotNull(fixture.Inputs.SourcebookSelection);
            Assert.IsTrue(fixture.Inputs.SourcebookSelection!.IsValid());
            Assert.AreEqual(fixture.Inputs.SourcebookSelection, capture!.SourcebookSelection);
            Assert.AreEqual(fixture.Inputs.SourcebookSelection, fixture.Request.SourcebookSelection);

            // The restored native capture keeps its compatibility warnings. Its
            // schema-less refusal must not hide the independently proven V4 path.
            Assert.IsTrue(capture.CompatibilityDiagnostics.Count > 0);
            Assert.IsTrue(capture.CompatibilityDiagnostics.All(row => row.Severity == RulePackResolutionSeverityLevels.Warning
                && row.MessageKey is ("chummer5a-import.selected-effects-unverified"
                    or "chummer5a-import.amend-semantics-unverified")));
            Assert.IsNull(capture.CreateExecutionResolution(),
                "This warning-bearing capture must retain its schema-less execution refusal.");
            Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4,
                fixture.Request.RuleSourceExecutionSchema);
            var nativeResolution = capture.CreateExecutionResolution(fixture.Request.RuleSourceExecutionSchema);
            Assert.IsNotNull(nativeResolution,
                "The same restored export must independently issue native V4 execution.");
            Assert.IsTrue(nativeResolution.EnablePurchaseSourceExecution(),
                "A sourcebooks-only adapter cannot stand in for native purchase execution.");
            Assert.IsTrue(nativeResolution.EnableCompleteSkillCapSourceExecution(),
                "The restored V4 resolution must support Complete source execution.");
            nativeResolution.EnableNativeLifestyleComplete4018(fixture.Request);
            Assert.IsTrue(nativeResolution.EnableCandidateSourcebookSelection());
            var sourcebookProjection = nativeResolution.ConsumeSourcebookSelection(fixture.Inputs, fixture.Request);
            Assert.IsNotNull(sourcebookProjection,
                "Native V4 must execute the sourcebook projection for the exact mixed-weapon request.");
            Assert.AreEqual(CharacterCreationSourcebookSelectionProjection.Schema, sourcebookProjection.Schema);
            Assert.AreEqual(new CharacterCreationSourcebookSelectionProjection.Binding(
                fixture.Inputs.SnapshotDigest, fixture.Inputs.EffectivePolicy.ProfileInputsDigest,
                fixture.Inputs.EffectivePolicy.BooksInputsDigest!, capture.IntegrityDigest,
                CharacterCreationFinalizationDigest.Compute(fixture.Request.Selections)), sourcebookProjection.Binding);
            Assert.AreEqual(fixture.Inputs.SourcebookSelection.CatalogueInputsDigest, sourcebookProjection.CatalogueInputsDigest);
            Assert.AreEqual(fixture.Inputs.SourcebookSelection.CatalogueXmlDigest, sourcebookProjection.CatalogueXmlDigest);

            // The public Skills validator must accept the real witness, but a
            // proposed Blades allocation cannot become a historical explicit choice.
            var selections = fixture.Request.Selections;
            var skillPreview = CharacterCreationSkillsService.PreviewWithProposedAttributes(skills,
                selections.AttributeAllocations, selections.SkillAllocations, selections.GroupAllocations);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, skillPreview.Outcome,
                string.Join(",", skillPreview.Blockers));
            Assert.IsNotNull(skillPreview.Value);
            var blades = skills.Authority.ActiveSkills.Single(row => row.Name == "Blades");
            var tamperedSkills = skills with
            {
                AdmittedChoiceOrigins = [new(CharacterCreationSkillKinds.Active, blades.SourceSkillId,
                    CharacterCreationSkillChoiceOriginKinds.Explicit, null, null, null)],
                SnapshotDigest = string.Empty
            };
            tamperedSkills = tamperedSkills with { SnapshotDigest = CharacterCreationSkillsDigest.Compute(tamperedSkills) };
            var deniedOrigins = CharacterCreationSkillsService.PreviewWithProposedAttributes(tamperedSkills,
                selections.AttributeAllocations, selections.SkillAllocations, selections.GroupAllocations);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, deniedOrigins.Outcome);
            Assert.IsNull(deniedOrigins.Value);
            CollectionAssert.AreEqual(new[] { CharacterCreationSkillsBlockers.AuthorityUnavailable },
                deniedOrigins.Blockers.ToArray());
            AssertMixedAmmoUnchanged4731(fixture);

            // Establish that the same real sidearm, cartridges and instruction
            // satisfy Complete before adding the stock blade to the proposal.
            var gunOnly = fixture.Request with { Selections = fixture.Request.Selections with
                { Loadout = new([new(fixture.Gun.OptionId)], []) } };
            AssertMixedAmmoReady4731(fixture, gunOnly);
            var evaluated = AssertMixedAmmoReady4731(fixture, fixture.Request);
            Assert.AreEqual(policy.PolicyDigest, evaluated.CompleteAssessment!.PolicyDigest);
            CollectionAssert.AreEquivalent(new[] { fixture.Knife.SourceId, fixture.Gun.SourceId },
                evaluated.Loadout!.Lines.Select(row => row.SourceId).ToArray());
            Assert.AreEqual(410m, evaluated.Loadout.PurchaseCost);

            var owner = fixture.Owners.Capture();
            // Share the native setup and exact proposal, cash, owner and source resolver.
            // The delegating parser gives the same answers without stateless attestation.
            var files = new MutableCharacterFileService4846 { ReportCreated = false };
            var queries = new XmlCharacterFileQueries(files);
            AssertArchiveQueryGate4846(fixture.Queries, expectedStateless: true);
            AssertArchiveQueryGate4846(queries, expectedStateless: false);
            var delegatingStore = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, queries);
            var delegatingRead = delegatingStore.Get(fixture.Original.Id);
            Assert.IsTrue(delegatingRead.Success, delegatingRead.Error);
            Assert.AreEqual(JsonSerializer.Serialize(fixture.Original), JsonSerializer.Serialize(delegatingRead.Value));
            var delegatingService = new OwnerBoundCharacterCreationCompletionService(
                delegatingStore, fixture.Owners, fixture.Resolver, queries);
            var statelessCampaign = MixedAmmoCampaign4731(fixture);
            var delegatingCampaign = MixedAmmoCampaign4731(fixture);

            var stateless = ObserveMixedAmmoAdmission4731(() => fixture.Service.PrepareCompletionReviewWithCampaign(owner,
                fixture.Original.Id, fixture.Request, fixture.Cash, statelessCampaign));
            var prepared = stateless.Result;
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, prepared.Outcome,
                "Ready ammunition and the vehicle-first source capture are already validated; independent finalization "
                + "archive replay must preserve the pre-composite known-empty Skills origins: "
                + string.Join(",", prepared.Blockers));
            var calculation = Success425(prepared);
            Assert.AreEqual(0, prepared.Blockers.Count);
            var delegating = ObserveMixedAmmoAdmission4731(() => delegatingService.PrepareCompletionReviewWithCampaign(owner,
                fixture.Original.Id, fixture.Request, fixture.Cash, delegatingCampaign));
            var delegatingCalculation = Success425(delegating.Result);
            Assert.AreEqual(0, delegating.Result.Blockers.Count);
            Assert.AreEqual(stateless.SelectedReplays + 1, delegating.SelectedReplays,
                "Each successful stateless admission must consume exactly one captured selected evaluation.");
            Assert.IsTrue(stateless.ArchiveEncodings > 0, "Admission must still encode the selected archive.");
            Assert.AreEqual(stateless.ArchiveEncodings, delegating.ArchiveEncodings);
            Assert.IsTrue(stateless.SelectedReplaysAfterArchive > 0,
                "Independent historical proof must still replay after the single-use admission handoff ends.");
            Assert.AreEqual(stateless.SelectedReplaysAfterArchive, delegating.SelectedReplaysAfterArchive,
                "The handoff must not remove independent archive replay.");

            var review = Success425(fixture.Service.CompleteCompletionReviewWithCampaign(owner,
                fixture.Original.Id, fixture.Request, fixture.Cash, calculation, MixedAmmoCampaign4731(fixture)));
            var delegatingReview = Success425(delegatingService.CompleteCompletionReviewWithCampaign(owner,
                fixture.Original.Id, fixture.Request, fixture.Cash, delegatingCalculation, MixedAmmoCampaign4731(fixture)));
            Assert.AreEqual(JsonSerializer.Serialize(review.Proposal), JsonSerializer.Serialize(delegatingReview.Proposal));
            Assert.AreEqual(JsonSerializer.Serialize(review.Projection), JsonSerializer.Serialize(delegatingReview.Projection),
                "Stateless handoff and a fresh delegated replay must publish identical projection semantics.");
            Assert.IsFalse(files.ReportCreated);
            Assert.AreEqual(0, files.ChangedSummaryReads);
            AssertMixedAmmoUnchanged4731(fixture);
            CollectionAssert.AreEquivalent(new[] { fixture.Knife.OptionId, fixture.Gun.OptionId },
                review.Proposal.Selections.Loadout!.Weapons.Select(row => row.OptionId).ToArray());
            Assert.AreEqual(fixture.Load, review.Proposal.Selections.InitialAmmunitionLoads3847!.Single());
            Assert.AreEqual(JsonSerializer.Serialize(fixture.Request), JsonSerializer.Serialize(review.Proposal));
            Assert.AreEqual(fixture.Cash, review.Projection.StartingCash.Choice);
            Assert.AreEqual(evaluated.ReviewDigest, review.Projection.ReviewDigest);

            // Complete assessment uses temporary compiler IDs to avoid a circular
            // ReviewDigest. Final gear/loadout IDs use the completed review digest,
            // including campaign coverage; starting cash is bound separately.
            string compilationSeed = CharacterCreationSelectedEffectsConsumer.CompilationSeed(evaluated.CompleteAssessment!);
            Assert.AreNotEqual(compilationSeed, review.Projection.ReviewDigest);
            var previewIds = MixedAmmoIds4731(fixture, evaluated, compilationSeed);
            var readyGun = evaluated.Ammunition!.Weapons.Single();
            Assert.AreEqual(previewIds.WeaponId, readyGun.WeaponId);
            Assert.AreEqual(previewIds.AmmunitionId, readyGun.AmmunitionId);
            Assert.AreEqual(previewIds.AmmunitionId, evaluated.Ammunition.Ammunition.Single().GearId);
            var finalIds = MixedAmmoIds4731(fixture, evaluated, review.Projection.ReviewDigest);
            Assert.AreNotEqual(previewIds.WeaponId, finalIds.WeaponId);
            Assert.AreNotEqual(previewIds.AmmunitionId, finalIds.AmmunitionId);
            AssertMixedAmmoGraph4731(review.Projection.CharacterXml, fixture, review.Projection, finalIds);
            AssertMixedAmmoUnchanged4731(fixture);

            var command = Command(review) with { IdempotencyKey = "reviewed-ammo4731-native-troll-mixed" };
            Assert.IsTrue(CharacterCreationCompletionTransaction.IsConfirmed(command));
            var receipt = Success425(fixture.Service.ApplyReviewedWithCampaign(owner, review, command,
                CharacterCreationCampaignExecutionContext.Capture(fixture.Authority, CharacterCreationCampaignPhase.Apply)));
            Assert.AreEqual(fixture.Original.ContentRevision + 1, receipt.ContentRevision);
            var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
            var read = cold.Get(fixture.Original.Id);
            Assert.IsTrue(read.Success, read.Error);
            var saved = read.Value!;
            Assert.AreEqual(receipt.ContentRevision, saved.ContentRevision);
            Assert.AreEqual(saved.ContentRevision, saved.SavedRevision);
            Assert.AreEqual(review.Projection.CharacterXml, saved.Document.Content);
            AssertMixedAmmoGraph4731(saved.Document.Content, fixture, review.Projection, finalIds);
            Assert.AreEqual(JsonSerializer.Serialize(receipt), JsonSerializer.Serialize(saved.Document.AuxiliaryState
                .CharacterCreationFinalizationReceipts!.Single().Receipt),
                "Cold read must retain the exact receipt returned by the original reviewed Apply.");
            var archive = saved.Document.AuxiliaryState.CharacterCreationFinalizationArchive!;
            Assert.AreEqual(JsonSerializer.Serialize(originalState), JsonSerializer.Serialize(archive.State));
            Assert.IsTrue(CharacterCreationCompletionReplayCodec.TryDecode(archive.CompletionAuthority!.SelectedReplay,
                out var bootstrap, out var witness));
            Assert.IsNull(witness.Skills.CompositeBaseline);
            Assert.IsNull(witness.Skills.SavedSkillsState);
            Assert.IsNotNull(witness.Skills.AdmittedChoiceOrigins,
                "Finalization replay must retain pre-composite known-empty origins instead of substituting null.");
            CollectionAssert.AreEqual(skills.AdmittedChoiceOrigins!.ToArray(), witness.Skills.AdmittedChoiceOrigins!.ToArray());
            Assert.AreEqual(skills.SnapshotDigest, witness.Skills.SnapshotDigest);
            Assert.IsNotNull(witness.EffectivePolicy);
            Assert.AreEqual(policy.PolicyDigest, witness.EffectivePolicy.PolicyDigest);
            Assert.AreEqual(fixture.Inputs.RuleSourceCaptureDigest, witness.RuleSourceCaptureDigest);
            Assert.AreEqual(fixture.Inputs.SourcebookSelection, witness.SourcebookSelection);
            Assert.AreEqual(JsonSerializer.Serialize(review.Proposal), JsonSerializer.Serialize(
                saved.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.CompletionAuthority!.Proposal));

            // Exercise restoration from the successful archive with its real retained
            // sources, not just public preview of the live Skills inputs above.
            var persisted = IdentityFiles809(fixture.Directory);
            using var record = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(
                fixture.Directory, "workspaces", saved.Id.Value + ".json")));
            var manifest = record.RootElement.GetProperty("RetainedRuleSources");
            var references = manifest.GetProperty("References")
                .Deserialize<CharacterCreationRetainedRuleSourceReference[]>()!;
            var committedCampaign = manifest.GetProperty("CommittedCampaign")
                .Deserialize<CharacterCreationCommittedCampaign>()!;
            cold.WithRetainedRuleSources(owner.Owner, saved.Id, fixture.Queries, references, recovery =>
            {
                recovery.RetainCommittedCampaign(committedCampaign);
                Assert.IsTrue(CharacterCreationCompletionTransaction.IsValidArchive(
                    saved.Id, archive, receipt, recovery));
                Assert.IsTrue(recovery.TryRecoverCampaignAuthority(archive.CompletionAuthority!.Proposal.CampaignAuthority!,
                    receipt.ReceiptDigest, out var historicalCampaign));
                Assert.IsNotNull(historicalCampaign);
                Assert.IsTrue(historicalCampaign.IsCommittedReplay);

                var archivedDocument = new WorkspaceDocument(archive.CompletionAuthority.RawCharacterXml, "sr5");
                archivedDocument = archivedDocument with { State = archivedDocument.State with { AuxiliaryState = archive.State } };
                var archivedOriginal = new WorkspaceStoredDocument(saved.Id, archivedDocument,
                    receipt.PreviousContentRevision, receipt.PreviousSavedRevision, DateTimeOffset.UnixEpoch);
                Assert.IsTrue(CharacterCreationSelectedCompletionEvaluator.TryReadOriginal(
                    archivedOriginal, bootstrap, witness, out var baseline, out var effects));
                Assert.IsNotNull(baseline);
                Assert.IsNotNull(effects);

                var historicalBlades = witness.Skills.Authority.ActiveSkills.Single(row => row.Name == "Blades");
                var forgedSkills = witness.Skills with
                {
                    AdmittedChoiceOrigins = [new(CharacterCreationSkillKinds.Active, historicalBlades.SourceSkillId,
                        CharacterCreationSkillChoiceOriginKinds.Explicit, null, null, null)],
                    SnapshotDigest = string.Empty
                };
                forgedSkills = forgedSkills with { SnapshotDigest = CharacterCreationSkillsDigest.Compute(forgedSkills) };
                var forgedWitness = witness with { Skills = forgedSkills };
                forgedWitness = forgedWitness with
                {
                    SelectedPolicyInputs = CharacterCreationSelectedPolicyProjection.FromSelected(
                        forgedWitness, baseline, effects)
                };
                forgedWitness = forgedWitness with
                    { WitnessDigest = CharacterCreationSelectedCompletionEvaluator.ComputeWitnessDigest(forgedWitness) };
                Assert.IsTrue(CharacterCreationSelectedCompletionEvaluator.IsValidEnvelope(
                    forgedWitness, archive.CompletionAuthority.Proposal));
                Assert.IsTrue(CharacterCreationEffectivePolicyValidation.IsValidSelected(forgedWitness, baseline, effects),
                    "The forged Skills observation must have a consistent selected-policy projection.");

                Assert.IsTrue(recovery.TryRecoverRuleSources(witness.RuleSourceCaptureDigest!, out var historicalExecution));
                Assert.IsNotNull(historicalExecution);
                Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
                    historicalExecution.ExportPrivateInputs(), witness.RuleSourceCaptureDigest!, out var historicalCapture));
                Assert.IsNotNull(historicalCapture);
                Assert.AreEqual(capture.EffectivePolicyDigest, historicalCapture.EffectivePolicyDigest);

                // Isolate historical Skills admission from the full proposal input digest.
                // Both detached loads use the same archive and retained source closure.
                var validHistoricalSkills = LoadHistoricalSkills(witness.Skills.AdmittedChoiceOrigins!);
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, validHistoricalSkills.Outcome,
                    string.Join(",", validHistoricalSkills.Blockers));
                Assert.IsNotNull(validHistoricalSkills.Value);
                Assert.AreEqual(0, validHistoricalSkills.Blockers.Count);
                Assert.IsNotNull(validHistoricalSkills.Value.AdmittedChoiceOrigins);
                CollectionAssert.AreEqual(witness.Skills.AdmittedChoiceOrigins!.ToArray(),
                    validHistoricalSkills.Value.AdmittedChoiceOrigins.ToArray());
                var deniedHistoricalSkills = LoadHistoricalSkills(forgedWitness.Skills.AdmittedChoiceOrigins!);
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, deniedHistoricalSkills.Outcome);
                Assert.IsNull(deniedHistoricalSkills.Value);
                CollectionAssert.AreEqual(new[] { CharacterCreationSkillsBlockers.DraftInvalid },
                    deniedHistoricalSkills.Blockers.ToArray());

                CharacterCreationFoundationResult<CharacterCreationSkillsCompletionInputs> LoadHistoricalSkills(
                    IReadOnlyList<CharacterCreationSkillChoiceOrigin> origins)
                    => new CharacterCreationSkillsService(new WorkspaceContinuationReadView(
                        archivedOriginal with { CompletionReplaySkillOrigins = origins.ToArray() }),
                        historicalCapture.CreateReplayResolver()).LoadCompletionInputs(new(saved.Id)
                        { IncludeKarmaPurchasePolicy = witness.Skills.KarmaPurchasePolicy is not null });

                Assert.IsTrue(CharacterCreationCompletionReplayCodec.TryEncode(bootstrap, forgedWitness, out var forgedPayload));
                var forgedAuthority = archive.CompletionAuthority with { SelectedReplay = forgedPayload };
                forgedAuthority = forgedAuthority with
                    { AuthorityDigest = CharacterCreationCompletionTransaction.AuthorityDigest(forgedAuthority) };
                var forgedReceipt = receipt with { CompletionAuthorityDigest = forgedAuthority.AuthorityDigest };
                forgedReceipt = forgedReceipt with
                    { ReceiptDigest = CharacterCreationFinalizationDigest.ComputeReceiptDigest(forgedReceipt) };
                Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidLedger(saved.Id,
                    saved.ContentRevision, [saved.Document.AuxiliaryState.CharacterCreationFinalizationReceipts!.Single()
                        with { Receipt = forgedReceipt }]));

                // Supply the genuine campaign without attributing this aggregate result
                // to one gate: the full proposal input digest also rejects the forgery.
                Assert.IsFalse(CharacterCreationCompletionTransaction.IsValidArchive(saved.Id,
                    archive with { CompletionAuthority = forgedAuthority }, forgedReceipt, recovery, historicalCampaign),
                    "A resealed archive with forged historical origins must remain invalid.");
                Assert.IsTrue(CharacterCreationCompletionTransaction.IsValidArchive(
                    saved.Id, archive, receipt, recovery, historicalCampaign),
                    "Rejecting forged origins must preserve the original successful archive.");
                return true;
            });
            AssertIdentityFiles809(fixture.Directory, persisted);
            Assert.AreEqual(0, fixture.Owners.ActiveLeases);
        });
    }

    [TestMethod]
    public void ReviewedAmmo4731_mixed_weapons_do_not_waive_melee_witnesses_or_unsupported_ranged_readiness()
    {
        WithMixedAmmo4731(fixture =>
        {
            AssertMixedAmmoReady4731(fixture, fixture.Request);
            var selections = fixture.Request.Selections;
            AssertMixedAmmoRejected4731(fixture, fixture.Request with { Selections = selections with
            {
                Loadout = new([new(fixture.Gun.OptionId),
                    new("weapon:00000000-0000-0000-0000-000000004731")], [])
            } }, "unknown-melee-source");

            var survivalKnife = fixture.Inputs.Loadout!.Authority.Options.Single(row => row.Name == "Survival Knife");
            Assert.AreEqual("Melee", XElement.Parse(survivalKnife.SourceNodeXml).Element("type")!.Value);
            Assert.IsFalse(survivalKnife.IsSelectable, "The intrinsic bonuses require more than plain Blade authority.");
            AssertMixedAmmoRejected4731(fixture, fixture.Request with { Selections = selections with
            {
                Loadout = new([new(fixture.Gun.OptionId), new(survivalKnife.OptionId)], [])
            } }, "unsupported-melee-effects");

            // This is a source-projectable stock firearm, rather than an invalid
            // purchase option. Its FA-only mode is outside the ready single-shot subset.
            var automatic = fixture.Inputs.Loadout.Authority.Options.Single(row => row.Name == "Stoner-Ares M202");
            Assert.IsTrue(automatic.IsSelectable, string.Join(",", automatic.Blockers));
            Assert.AreEqual("Ranged", XElement.Parse(automatic.SourceNodeXml).Element("type")!.Value);
            Assert.AreEqual("FA", XElement.Parse(automatic.SourceNodeXml).Element("mode")!.Value);
            var heavyWeapons = fixture.Inputs.Skills.Authority.ActiveSkills.Single(row => row.Name == "Heavy Weapons");
            var unsupportedRanged = fixture.Request with { Selections = selections with
            {
                Loadout = new([new(fixture.Knife.OptionId), new(fixture.Gun.OptionId), new(automatic.OptionId)], []),
                SkillAllocations = [.. selections.SkillAllocations,
                    new(heavyWeapons.SourceSkillId, CharacterCreationSkillKinds.Active, 1, null, false)]
            } };
            AssertMixedAmmoRejected4731(fixture, unsupportedRanged, "unsupported-ranged-owner");

            // Owning an FA-only firearm does not request a supported initial load.
            // Attempting that load must also refuse Complete, not merely readiness.
            var automaticLoad = fixture.Load with
            {
                WeaponSourceId = automatic.SourceId,
                WeaponSourceDigest = CharacterCreationFinalizationDigest.ComputeUtf8(automatic.SourceNodeXml)
            };
            AssertMixedAmmoRejected4731(fixture, unsupportedRanged with
            {
                Selections = unsupportedRanged.Selections with
                    { InitialAmmunitionLoads3847 = [fixture.Load, automaticLoad] }
            }, "unsupported-ranged-load");

            // A well-formed public catalogue with every digest recomputed still
            // cannot witness changed blade mechanics against the real retained sources.
            var changedSource = XElement.Parse(fixture.Knife.SourceNodeXml);
            changedSource.SetElementValue("damage", "({STR}+2)P");
            string xml = changedSource.ToString(SaveOptions.DisableFormatting);
            var unverified = fixture.Knife with
            {
                SourceNodeXml = xml,
                SourceNodeDigest = CharacterCreationLoadoutRules.ComputeSourceNodeDigest(xml)
            };
            unverified = unverified with { OptionDigest = CharacterCreationLoadoutRules.ComputeOptionDigest(unverified) };
            Assert.IsTrue(CharacterCreationLoadoutRules.IsValidOption(unverified));
            var authority = fixture.Inputs.Loadout.Authority with
            {
                Options = fixture.Inputs.Loadout.Authority.Options.Select(row =>
                    row.OptionId == unverified.OptionId ? unverified : row).ToArray()
            };
            authority = authority with { AuthorityDigest = CharacterCreationLoadoutRules.ComputeAuthorityDigest(authority) };
            Assert.IsTrue(CharacterCreationLoadoutRules.IsValidAuthority(authority));
            var loadout = fixture.Inputs.Loadout with { Authority = authority };
            loadout = loadout with { SnapshotDigest = CharacterCreationLoadoutCompletionRules.ComputeInputsDigest(loadout) };
            var inputs = fixture.Inputs with { Loadout = loadout };
            inputs = inputs with { SnapshotDigest = CharacterCreationCompletionReviewRules.ComputeInputsDigest(inputs) };
            var campaignAuthority = MixedAmmoAuthority4731(inputs, fixture.Original, fixture.Owners);
            var forged = fixture.Request with
            {
                InputsSnapshotDigest = inputs.SnapshotDigest,
                CampaignAuthority = campaignAuthority.Binding
            };
            var denied = CharacterCreationCompletionReviewService.Review(inputs, forged,
                ruleSources: fixture.Execution, campaign: CharacterCreationCampaignExecutionContext.Capture(
                    campaignAuthority, CharacterCreationCampaignPhase.Review));
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, denied.Outcome, string.Join(",", denied.Blockers));
            Assert.IsFalse(denied.Value?.CompleteAssessment?.SatisfiesComplete ?? false);
            AssertMixedAmmoUnchanged4731(fixture);
        });
    }

    [TestMethod]
    public void ReviewedAmmo4731_mixed_weapons_reject_invalid_stock_and_misassigned_initial_loads()
    {
        WithMixedAmmo4731(fixture =>
        {
            AssertMixedAmmoReady4731(fixture, fixture.Request);
            var selections = fixture.Request.Selections;
            var load = fixture.Load;
            var knifeLoad = load with
            {
                WeaponSourceId = fixture.Knife.SourceId,
                WeaponSourceDigest = fixture.KnifeSourceDigest
            };
            var invalid = new (string Name, CharacterCreationCompletionReviewRequest Request)[]
            {
                ("unloaded-gun", fixture.Request with { Selections = selections with { InitialAmmunitionLoads3847 = null } }),
                ("insufficient-stock", fixture.Request with { Selections = selections with
                {
                    Gear = [new(selections.Gear.Single().OptionId, 1)],
                    InitialAmmunitionLoads3847 = [load with { Rounds = 2 }]
                } }),
                ("capacity-exceeded", fixture.Request with { Selections = selections with
                    { InitialAmmunitionLoads3847 = [load with { Rounds = 7 }] } }),
                ("load-assigned-to-knife", fixture.Request with { Selections = selections with
                    { InitialAmmunitionLoads3847 = [knifeLoad] } }),
                ("extra-knife-load", fixture.Request with { Selections = selections with
                    { InitialAmmunitionLoads3847 = [load, knifeLoad] } }),
                ("wrong-gun-owner", fixture.Request with { Selections = selections with
                    { InitialAmmunitionLoads3847 = [load with { WeaponId = Guid.Parse("00000000-0000-0000-0000-000000004731") }] } }),
                ("wrong-ammunition-owner", fixture.Request with { Selections = selections with
                    { InitialAmmunitionLoads3847 = [load with { AmmunitionId = Guid.Parse("00000000-0000-0000-0000-000000004731") }] } }),
                ("unverified-ammunition-source", fixture.Request with { Selections = selections with
                {
                    InitialAmmunitionLoads3847 = [load with
                        { AmmunitionSourceDigest = CharacterCreationFinalizationDigest.ComputeUtf8("unverified-ammo4731") }]
                } })
            };
            foreach (var scenario in invalid)
                AssertMixedAmmoRejected4731(fixture, scenario.Request, scenario.Name);
        });
    }

    private static (T Result, int SelectedReplays, int ArchiveEncodings, int SelectedReplaysAfterArchive)
        ObserveMixedAmmoAdmission4731<T>(Func<T> prepare)
    {
        int thread = Environment.CurrentManagedThreadId;
        int selectedReplays = 0, archiveEncodings = 0, selectedReplaysAfterArchive = 0;
        // Register only around Prepare: setup, publication and Apply are outside
        // this listener, and activities on other test threads are never counted.
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name
                == CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => Environment.CurrentManagedThreadId == thread
                ? ActivitySamplingResult.AllData : ActivitySamplingResult.None,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => Environment.CurrentManagedThreadId == thread
                ? ActivitySamplingResult.AllData : ActivitySamplingResult.None,
            ActivityStarted = activity =>
            {
                if (Environment.CurrentManagedThreadId != thread) return;
                if (activity.OperationName == "ReplayArchive") archiveEncodings++;
                if (activity.OperationName != "SelectedReplay") return;
                selectedReplays++;
                if (archiveEncodings > 0) selectedReplaysAfterArchive++;
            }
        };
        ActivitySource.AddActivityListener(listener);
        var result = prepare();
        return (result, selectedReplays, archiveEncodings, selectedReplaysAfterArchive);
    }

    private static void WithMixedAmmo4731(Action<MixedAmmoCase4731> inspect)
        => WithNativePriorityTroll4039((_, resolver, queries, id, sourceRoot) =>
        {
            string directory = Path.Combine(Path.GetDirectoryName(sourceRoot)!, "workspaces");
            var store = FileWorkspaceStore.CreateWithRetainedRuleSources(directory, queries);
            var original = store.Get(id).Value!;
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var reader = new OwnerBoundCharacterCreationCompletionReader(store, owners, resolver, queries);
            var loaded = Success425(reader.LoadCompletionInputsWithInitiativeSourceExecution(owners.Capture(),
                new(id) { IncludeKarmaPurchasePolicy = true, IncludeVehicleCompletion = true },
                includeLoadout: true, includeSourcebooks: true));
            var inputs = loaded.Inputs;
            Assert.AreEqual(NativeSr5CreationProfiles.Priority, inputs.EffectivePolicy!.SettingsProfileId);
            Assert.AreEqual("Troll", inputs.Skills.PrerequisiteDraft.HeritageSelection!.MetatypeName);
            Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4, inputs.RuleSourceExecutionSchema);
            var knife = inputs.Loadout!.Authority.Options.Single(row => row.SourceId
                == Guid.Parse("eb16de72-e646-4880-aa5b-21a5a0a2b342"));
            var gun = inputs.Loadout.Authority.Options.Single(row => row.SourceId
                == Guid.Parse("61c59a89-3c51-46b7-880a-933b29394315"));
            var ammo = inputs.Lifestyles.Gear.State.Authority.Options.Single(row => row.SourceId
                == Guid.Parse("b2a0b340-c793-4322-8422-8b03d18a6fae"));
            Assert.IsTrue(knife.IsSelectable, string.Join(",", knife.Blockers));
            Assert.IsTrue(gun.IsSelectable, string.Join(",", gun.Blockers));
            Assert.IsTrue(ammo.IsSelectable, string.Join(",", ammo.Blockers));
            Assert.AreEqual("Knife", knife.Name);
            Assert.AreEqual("Blades", knife.Category);
            Assert.AreEqual("SR5", knife.SourceBook);
            Assert.AreEqual("Melee", XElement.Parse(knife.SourceNodeXml).Element("type")!.Value);
            Assert.AreEqual("0", XElement.Parse(knife.SourceNodeXml).Element("ammo")!.Value);
            var source = resolver.TryCreateContext(original.Document.Content);
            Assert.IsNotNull(source);
            var witnesses = source as ICharacterSheetOwnerSourceContext;
            Assert.IsNotNull(witnesses);
            Assert.IsTrue(witnesses.TryResolveSheetOwnerSource("Weapon", gun.SourceId, out var gunSource));
            Assert.IsTrue(witnesses.TryResolveSheetOwnerSource("Weapon", knife.SourceId, out var knifeSource));
            Assert.IsTrue(witnesses.TryResolveSheetOwnerSource("Gear", ammo.SourceId, out var ammoSource));
            Assert.IsNotNull(gunSource);
            Assert.IsNotNull(knifeSource);
            Assert.IsNotNull(ammoSource);
            Assert.IsTrue(XNode.DeepEquals(XElement.Parse(knife.SourceNodeXml), XElement.Parse(knifeSource.SourceXml)));
            var load = new CharacterCreationInitialAmmunitionLoad3847(gun.SourceId,
                CharacterCreationFinalizationDigest.ComputeUtf8(gunSource.SourceXml), ammo.SourceId,
                CharacterCreationFinalizationDigest.ComputeUtf8(ammoSource.SourceXml)) { Rounds = 1 };
            var authority = MixedAmmoAuthority4731(inputs, original, owners);
            var native = inputs.Skills.Authority.KnowledgeSkills.First(row => row.CanBeNativeLanguage);
            var blades = inputs.Skills.Authority.ActiveSkills.Single(row => row.Name == "Blades");
            var pistols = inputs.Skills.Authority.ActiveSkills.Single(row => row.Name == "Pistols");
            var request = MetatypeCostRequest3595(inputs) with
            {
                SourcebookSelection = inputs.SourcebookSelection,
                CampaignAuthority = authority.Binding,
                EssenceResultSchema = CharacterCreationCompletionReviewSchemas.EssenceResultV1,
                AugmentationEvaluationSchema = CharacterCreationAugmentationEvaluation.SchemaV1,
                EquipmentReviewSchema = CharacterCreationAmmunitionEvaluation.ChoicesV1
            };
            request = request with { Selections = request.Selections with
            {
                SkillAllocations = [new(native.SourceSkillId, CharacterCreationSkillKinds.Knowledge, null, null, true),
                    new(blades.SourceSkillId, CharacterCreationSkillKinds.Active, 1, null, false),
                    new(pistols.SourceSkillId, CharacterCreationSkillKinds.Active, 1, null, false)],
                Gear = [new(ammo.OptionId, 7)],
                Loadout = new([new(knife.OptionId), new(gun.OptionId)], []),
                AmmunitionAssignments = null,
                InitialAmmunitionLoads3847 = [load]
            } };
            Assert.IsTrue(source.TryResolveCreationDefaultStartingNuyen(out var cash));
            Assert.IsNotNull(cash);
            var service = new OwnerBoundCharacterCreationCompletionService(store, owners, resolver, queries);
            inspect(new(directory, store, queries, original, owners, inputs, loaded.Execution, authority, service,
                request, new(cash.AuthorityDigest, cash.Dice * 3), knife, gun, load,
                CharacterCreationFinalizationDigest.ComputeUtf8(knifeSource.SourceXml), resolver));
            Assert.AreEqual(0, owners.ActiveLeases);
        }, copySources: true);

    private static CampaignAuthority518 MixedAmmoAuthority4731(CharacterCreationCompletionReviewInputs inputs,
        WorkspaceStoredDocument original, CharacterCreationAttributesServiceTests.AllocationOwners owners)
    {
        var binding = new CharacterCreationCampaignBinding(CharacterCreationCampaignBinding.SchemaV1,
            new(owners.Capture().Owner.Value, original.Id, original.ContentRevision, original.SavedRevision,
                Hash518("mixed-ammo4731-continuation")[7..], inputs.RuleSourceCaptureDigest!,
                inputs.Skills.Binding.RawCharacterXmlDigest, original.Document.AuxiliaryStateDigest,
                inputs.SnapshotDigest, inputs.EffectivePolicy!.PolicyDigest, Hash518("mixed-ammo4731-observation")),
            Hash518("mixed-ammo4731-transition"));
        return new(binding, CharacterCreationCampaignState.AdmittedUnchangedPolicy);
    }

    private static CharacterCreationCampaignExecutionContext MixedAmmoCampaign4731(MixedAmmoCase4731 fixture)
        => CharacterCreationCampaignExecutionContext.Capture(fixture.Authority, CharacterCreationCampaignPhase.Review);

    private static CharacterCreationCompletionReview AssertMixedAmmoReady4731(MixedAmmoCase4731 fixture,
        CharacterCreationCompletionReviewRequest request)
    {
        var evaluated = CharacterCreationCompletionReviewService.Review(fixture.Inputs, request,
            ruleSources: fixture.Execution, campaign: MixedAmmoCampaign4731(fixture));
        Assert.IsNotNull(evaluated.Value?.CompleteAssessment, string.Join(",", evaluated.Blockers));
        string diagnostic = CompleteDiagnostic788(fixture.Inputs, evaluated.Value!.CompleteAssessment!);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, evaluated.Outcome, diagnostic);
        Assert.AreEqual(0, evaluated.Blockers.Count, diagnostic);
        Assert.IsTrue(evaluated.Value.CompleteAssessment!.SatisfiesComplete, diagnostic);
        var ammunition = evaluated.Value.Ammunition;
        Assert.IsNotNull(ammunition, diagnostic);
        Assert.IsTrue(ammunition.IsReady, string.Join(",", ammunition.Blockers));
        Assert.AreEqual(0, ammunition.Blockers.Count);
        Assert.AreEqual(fixture.Gun.SourceId, ammunition.Weapons.Single().WeaponSourceId);
        Assert.AreEqual(1, ammunition.Weapons.Single().LoadedRounds);
        var stock = ammunition.Ammunition.Single();
        Assert.AreEqual(fixture.Load.AmmunitionSourceId, stock.SourceId);
        Assert.AreEqual(fixture.Load.AmmunitionSourceDigest, stock.SourceDigest);
        Assert.AreEqual(stock.GearId, ammunition.Weapons.Single().AmmunitionId);
        Assert.AreEqual(7, stock.TotalRounds);
        Assert.AreEqual(6, stock.AvailableRounds);
        Assert.AreEqual(stock.TotalRounds, stock.AvailableRounds + ammunition.Weapons.Single().LoadedRounds);
        Assert.AreEqual(0, stock.DamageModifier);
        Assert.AreEqual(0, stock.ArmorPenetrationModifier);
        Assert.IsNotNull(ammunition.LoadOptions);
        Assert.AreEqual(fixture.Load, ammunition.LoadOptions!.Single().Selection);
        AssertMixedAmmoUnchanged4731(fixture);
        return evaluated.Value;
    }

    private static void AssertMixedAmmoRejected4731(MixedAmmoCase4731 fixture,
        CharacterCreationCompletionReviewRequest request, string scenario)
    {
        var denied = CharacterCreationCompletionReviewService.Review(fixture.Inputs, request,
            ruleSources: fixture.Execution, campaign: MixedAmmoCampaign4731(fixture));
        // Policy coverage and ammunition readiness are separate results. Buying
        // an unsupported firearm or leaving a gun unloaded is a valid proposal;
        // neither may report that the whole ammunition category is ready.
        if (scenario is "unsupported-ranged-owner" or "unloaded-gun")
        {
            string diagnostic = scenario + ": " + string.Join(",", denied.Blockers);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, denied.Outcome, diagnostic);
            Assert.AreEqual(0, denied.Blockers.Count, diagnostic);
            Assert.IsNotNull(denied.Value?.CompleteAssessment, diagnostic);
            Assert.IsTrue(denied.Value!.CompleteAssessment!.SatisfiesComplete, diagnostic);
            var ammunition = denied.Value.Ammunition;
            Assert.IsNotNull(ammunition, diagnostic);
            Assert.IsFalse(ammunition.IsReady, diagnostic);
            Assert.IsFalse(ammunition.IsReviewed, diagnostic);
            CollectionAssert.AreEqual(new[] { CharacterCreationAmmunitionEvaluation.NotReady },
                ammunition.Blockers.ToArray(), diagnostic);
            if (scenario == "unloaded-gun")
            {
                var weapon = ammunition.Weapons.Single();
                var stock = ammunition.Ammunition.Single();
                Assert.AreEqual(fixture.Gun.SourceId, weapon.WeaponSourceId, diagnostic);
                Assert.AreEqual(fixture.Load.AmmunitionSourceId, stock.SourceId, diagnostic);
                Assert.AreEqual(fixture.Load.AmmunitionSourceDigest, stock.SourceDigest, diagnostic);
                Assert.AreEqual(stock.GearId, weapon.AmmunitionId, diagnostic);
                Assert.AreEqual(0, weapon.LoadedRounds, diagnostic);
                Assert.AreEqual(7, stock.TotalRounds, diagnostic);
                Assert.AreEqual(7, stock.AvailableRounds, diagnostic);
                Assert.AreEqual(stock.TotalRounds, stock.AvailableRounds + weapon.LoadedRounds, diagnostic);
            }
            else
            {
                Assert.AreEqual(0, ammunition.Weapons.Count, diagnostic);
                Assert.AreEqual(0, ammunition.Ammunition.Count, diagnostic);
            }
            AssertMixedAmmoUnchanged4731(fixture);
            return;
        }
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, denied.Outcome,
            scenario + ": " + string.Join(",", denied.Blockers));
        Assert.IsFalse(denied.Value?.CompleteAssessment?.SatisfiesComplete ?? false, scenario);
        Assert.IsFalse(denied.Value?.Ammunition?.IsReady ?? false, scenario);
        var calculation = fixture.Service.PrepareCompletionReviewWithCampaign(fixture.Owners.Capture(),
            fixture.Original.Id, request, fixture.Cash, MixedAmmoCampaign4731(fixture));
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, calculation.Outcome,
            scenario + ": " + string.Join(",", calculation.Blockers));
        Assert.IsNull(calculation.Value, scenario);
        AssertMixedAmmoUnchanged4731(fixture);
    }

    private static void AssertMixedAmmoUnchanged4731(MixedAmmoCase4731 fixture)
    {
        Assert.AreEqual(0, fixture.Owners.ActiveLeases);
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
        foreach (var read in new[] { fixture.Store.Get(fixture.Original.Id), cold.Get(fixture.Original.Id) })
        {
            Assert.IsTrue(read.Success, read.Error);
            Assert.AreEqual(JsonSerializer.Serialize(fixture.Original), JsonSerializer.Serialize(read.Value));
            Assert.IsFalse(bool.Parse(XElement.Parse(read.Value!.Document.Content).Element("created")!.Value));
            Assert.IsNull(read.Value.Document.AuxiliaryState.CharacterCreationFinalizationArchive);
            Assert.IsNull(read.Value.Document.AuxiliaryState.CharacterCreationFinalizationReceipts);
        }
    }

    private static (Guid WeaponId, Guid AmmunitionId) MixedAmmoIds4731(MixedAmmoCase4731 fixture,
        CharacterCreationCompletionReview evaluation, string seed)
    {
        var loadout = evaluation.Loadout!;
        Assert.AreEqual(fixture.Gun.SourceNodeDigest,
            loadout.Lines.Single(row => row.SourceId == fixture.Gun.SourceId).SourceNodeDigest);
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryBuildGraph(loadout.Lines, seed,
            out var weapons, out _, loadout.RetainedInstances));
        var gun = weapons.Single(row => Guid.Parse(row.Element("sourceid")!.Value) == fixture.Gun.SourceId);
        var stock = evaluation.Lifestyles!.Gear.Lines.Single();
        Assert.AreEqual(fixture.Load.AmmunitionSourceId, stock.SourceId);
        Assert.AreEqual(fixture.Inputs.Lifestyles.Gear.State.Authority.Options.Single(row => row.OptionId == stock.OptionId)
            .SourceNodeDigest, stock.SourceNodeDigest);
        Assert.IsTrue(CharacterCreationLegacySourceProjector.TryBuildGear(stock, seed, out var ammunition));
        return (Guid.Parse(gun.Element("guid")!.Value), Guid.Parse(ammunition.Element("guid")!.Value));
    }

    private static void AssertMixedAmmoGraph4731(string xml, MixedAmmoCase4731 fixture,
        CharacterCreationCompletionFinalizationProjection projection, (Guid WeaponId, Guid AmmunitionId) expected)
    {
        var root = XElement.Parse(xml);
        Assert.IsTrue(bool.Parse(root.Element("created")!.Value));
        var weapons = root.Element("weapons")!.Elements("weapon").ToArray();
        CollectionAssert.AreEquivalent(new[] { fixture.Knife.SourceId, fixture.Gun.SourceId },
            weapons.Select(row => Guid.Parse(row.Element("sourceid")!.Value)).ToArray());
        Assert.AreEqual(2, weapons.Select(row => Guid.Parse(row.Element("guid")!.Value)).Distinct().Count());
        var knife = weapons.Single(row => Guid.Parse(row.Element("sourceid")!.Value) == fixture.Knife.SourceId);
        var gun = weapons.Single(row => Guid.Parse(row.Element("sourceid")!.Value) == fixture.Gun.SourceId);
        Assert.IsFalse(knife.Descendants("clip").Any());
        var ammunition = root.Element("gears")!.Elements("gear").Single();
        Assert.AreEqual(fixture.Load.AmmunitionSourceId, Guid.Parse(ammunition.Element("sourceid")!.Value));
        Assert.AreEqual("7", ammunition.Element("qty")!.Value);
        var clip = gun.Element("clips")!.Elements("clip").Single();
        Assert.AreEqual(ammunition.Element("guid")!.Value, clip.Element("id")!.Value);
        Assert.AreEqual("1", clip.Element("count")!.Value);
        Assert.AreEqual(expected.WeaponId, Guid.Parse(gun.Element("guid")!.Value));
        Assert.AreEqual(expected.AmmunitionId, Guid.Parse(ammunition.Element("guid")!.Value));
        var loadDelta = projection.OrderedDeltas.Single(row => row.Kind == "ammunition-load");
        Assert.AreEqual($"weapon:{expected.WeaponId}:ammunition:{expected.AmmunitionId}", loadDelta.TargetId);
        Assert.AreEqual("0", loadDelta.BeforeValue);
        Assert.AreEqual("1", loadDelta.AfterValue);
    }

    private sealed record MixedAmmoCase4731(string Directory, FileWorkspaceStore Store, ICharacterFileQueries Queries,
        WorkspaceStoredDocument Original, CharacterCreationAttributesServiceTests.AllocationOwners Owners,
        CharacterCreationCompletionReviewInputs Inputs, CharacterCreationRuleSourceExecutionContext Execution,
        CampaignAuthority518 Authority, OwnerBoundCharacterCreationCompletionService Service,
        CharacterCreationCompletionReviewRequest Request, CharacterCreationStartingCashChoice Cash,
        CharacterCreationLoadoutCatalogOption Knife, CharacterCreationLoadoutCatalogOption Gun,
        CharacterCreationInitialAmmunitionLoad3847 Load, string KnifeSourceDigest, ICharacterSourceDataResolver Resolver);

    private static void AssertReviewedAmmoClip4731(string xml, CharacterCreationInitialAmmunitionLoad3847 load)
    {
        var root = XDocument.Parse(xml).Root!;
        Assert.IsTrue(bool.Parse(root.Element("created")!.Value));
        var weapon = root.Element("weapons")!.Elements("weapon").Single();
        var ammo = root.Element("gears")!.Elements("gear").Single();
        Assert.AreEqual(load.WeaponSourceId, Guid.Parse(weapon.Element("sourceid")!.Value));
        Assert.AreEqual(load.AmmunitionSourceId, Guid.Parse(ammo.Element("sourceid")!.Value));
        Assert.AreNotEqual(Guid.Empty, Guid.Parse(weapon.Element("guid")!.Value));
        Assert.AreNotEqual(Guid.Empty, Guid.Parse(ammo.Element("guid")!.Value));
        var clip = weapon.Elements("clips").Single().Elements("clip").Single();
        Assert.AreEqual(ammo.Element("guid")!.Value, clip.Element("id")!.Value);
        Assert.AreEqual("1", clip.Element("count")!.Value);
        Assert.AreEqual("7", ammo.Element("qty")!.Value, "Loading allocates a cartridge; it does not consume one.");
    }
}
