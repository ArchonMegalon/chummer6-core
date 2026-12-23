using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Ready5057 = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void KarmaPrecheck5057_authority_preserves_membership_and_refusal_after_order_and_observation_changes(
        bool reverseSource)
    {
        using var context = Ready5057.Create(includeGearReview: true, wrapResolver: V4Sources905, amendSettings: profile =>
        {
            if (!reverseSource) return;
            var costs = profile.Element("karmacost")!;
            costs.ReplaceNodes(costs.Nodes().Reverse().ToArray());
            profile.ReplaceNodes(profile.Nodes().Reverse().ToArray());
        });
        var prepared = PrepareProfileSourcebooks935(context, v4: true, books: false);
        var policy = prepared.Inputs.EffectivePolicy!;
        var observations = policy.SettingObservations!.Settings.ToArray();
        var inputs = WithPolicy(prepared.Inputs, policy with
        {
            SettingObservations = policy.SettingObservations with { Settings = observations }
        });
        var request = GroupRequest940(inputs);
        Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4, request.RuleSourceExecutionSchema);
        var source = XElement.Parse(inputs.Magic.Authority.MysticAdeptPowerPointPolicy!.CanonicalSourceXml,
            LoadOptions.PreserveWhitespace);
        string[] fields = ["karmaspell", "karmanewcomplexform", "karmaenhancement", "karmaleavegroup"];
        var karmaIds = fields.Select(field => CharacterCreationFinalizationDigest.Compute(
                source.Element("karmacost")!.Element(field)!.ToString(SaveOptions.DisableFormatting)))
            .Select(digest => observations.Single(row => row.SourceValueDigest == digest).SettingId).ToArray();
        int unrelatedIndex = Array.FindIndex(observations, row => row.Key == CharacterCreationObservedSetting.Opaque
            && row.State == CharacterCreationSettingObservationState.Opaque && !karmaIds.Contains(row.SettingId));
        Assert.IsTrue(unrelatedIndex >= 0, "Retain the real profile's unrelated opaque settings.");
        string before = CharacterCreationFinalizationDigest.Compute(context.Store.Get(context.WorkspaceId).Value!);

        // Use the existing authority-only route: no candidate mechanics, review or replay.
        var baseline = AssertKarmaAuthority5057(inputs, request, karmaIds, admitKarma: true);
        // Unlike a freshly captured reordered source, changing its frozen observation order is invalid.
        Array.Reverse(observations);
        AssertKarmaAuthority5057(inputs, request, karmaIds, admitKarma: false);
        Array.Reverse(observations);

        // A digest hit on a different occurrence cannot authorize a mutated observation list.
        var unrelated = observations[unrelatedIndex];
        observations[unrelatedIndex] = unrelated with
        {
            SourceValueDigest = observations.Single(row => row.SettingId == karmaIds[0]).SourceValueDigest
        };
        AssertKarmaAuthority5057(inputs, request, karmaIds, admitKarma: false);
        observations[unrelatedIndex] = unrelated;
        var restored = AssertKarmaAuthority5057(inputs, request, karmaIds, admitKarma: true);
        Assert.AreEqual(JsonSerializer.Serialize(baseline), JsonSerializer.Serialize(restored));
        Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(context.Store.Get(context.WorkspaceId).Value!));
    }

    private static CharacterCreationCompleteAssessment AssertKarmaAuthority5057(
        CharacterCreationCompletionReviewInputs inputs, CharacterCreationCompletionReviewRequest request,
        string[] karmaIds, bool admitKarma)
    {
        var assessment = CharacterCreationCompleteAssessmentService.FromFullAuthority(inputs, request);
        var opaque = inputs.EffectivePolicy!.SettingObservations!.Settings
            .Where(row => row.Key == CharacterCreationObservedSetting.Opaque).ToArray();
        var rows = assessment.Obligations.Where(row => row.Kind == CharacterCreationCompleteObligationKind.Setting
            && row.Setting?.Key == CharacterCreationObservedSetting.Opaque).ToArray();
        CollectionAssert.AreEquivalent(opaque, rows.Select(row => row.Setting!).ToArray());
        var source = inputs.Magic.Authority.MysticAdeptPowerPointPolicy!;
        var selected = CharacterCreationSelectedPolicyProjection.FromFull(inputs,
            CharacterCreationCompletionPreservationRules.SnapshotOriginal(inputs)).Policy;
        foreach (var row in rows)
        {
            var setting = row.Setting!;
            var consumer = CharacterCreationSettingConsumer.None;
            bool admitted = admitKarma && karmaIds.Contains(setting.SettingId);
            Assert.AreEqual(CharacterCreationSettingObservationState.Opaque, setting.State);
            Assert.AreEqual(consumer, row.Consumer);
            Assert.AreEqual("setting:" + setting.SettingId + ":" + consumer, row.Id);
            Assert.AreEqual(admitted ? CharacterCreationCompleteEvaluability.CandidateDependent
                : CharacterCreationCompleteEvaluability.Unsupported, row.Evaluability, setting.SettingId);
            Assert.AreEqual(admitted ? CharacterCreationCompleteReason.CandidateEvaluationRequired
                : CharacterCreationCompleteReason.OpaqueSource, row.Reason, setting.SettingId);
            object evidence = admitted
                ? new { setting, consumer, SettingsSource = source, Selected = selected }
                : new { setting, consumer };
            Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(evidence), row.AuthorityDigest, setting.SettingId);
            Assert.AreEqual(CharacterCreationCompleteCoverage.Pending, row.Coverage);
            Assert.IsNull(row.EvaluationDigest);
        }
        Assert.AreEqual(admitKarma ? karmaIds.Length : 0,
            rows.Count(row => row.Reason == CharacterCreationCompleteReason.CandidateEvaluationRequired));
        Assert.AreEqual(CharacterCreationCompletePhase.Authority, assessment.Phase);
        Assert.IsNull(assessment.MechanicalSucceeded);
        Assert.IsNull(assessment.ConsumptionDigest);
        Assert.IsFalse(assessment.MayRequestCompleteCandidate);
        Assert.IsFalse(assessment.SatisfiesComplete);
        return assessment;
    }
}
