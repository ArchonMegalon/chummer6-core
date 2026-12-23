using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Workspaces;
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
