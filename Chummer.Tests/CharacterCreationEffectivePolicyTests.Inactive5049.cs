using System.Collections;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Ready5049 = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;
using K5049 = Chummer.Contracts.Characters.CharacterCreationCompleteObligationKind;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void Inactive5049_profile_misses_skip_assessment_and_matches_revalidate_mutable_authority()
    {
        using var context = Ready5049.Create(includeGearReview: false);
        var inputs = LoadConsumption(context);
        var request = GrantRequest368(inputs) with
        {
            ProfileSettingsExecutionSchema = CharacterCreationCompletionReviewSchemas.ProfileSettingsExecutionV1
        };
        var reviewed = CharacterCreationCompletionReviewService.Review(inputs, request);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, reviewed.Outcome, string.Join(",", reviewed.Blockers));
        Assert.IsNotNull(reviewed.Value);
        var review = reviewed.Value!;
        var authority = CharacterCreationCompleteAssessmentService.FromFullAuthority(inputs, request);
        var consumers = CharacterCreationCompleteConsumerExecution.FromFull(inputs, review, authority);
        Assert.IsNotNull(consumers);

        // Use the same canonical execution and source admission as FromFull.
        var selected = CharacterCreationSelectedPolicyProjection.FromFull(inputs,
            CharacterCreationCompletionPreservationRules.SnapshotOriginal(inputs));
        var trace = CharacterCreationCompleteConsumerExecution.ExecuteSkills(inputs.Skills, request.Selections,
            inputs.EffectivePolicy!, review.Skills!, review.UpstreamBudget!.Qualities.Qualities,
            (inputs.Magic.SelectedTalent.GrantedQualitySources ?? []).Select(row => row.CanonicalSourceXml),
            default, allowDiceOnlyGrants: true,
            projectFundedGroups: CharacterCreationSkillsService.ProjectFundedSkillGroups(authority.Schema, request.RuleSourceExecutionSchema));
        Assert.IsNotNull(trace);
        Assert.IsNotNull(trace!.GroupPolicy);
        Assert.IsFalse(trace.GroupPolicy!.Checks.Any(check => check.GroupRating > 0));
        var profile = CharacterCreationCompleteProfileSettingsExecution.FromCanonical(inputs.EffectivePolicy!,
            inputs.Magic.Authority.MysticAdeptPowerPointPolicy, selected.Policy, inputs.Skills.Attributes,
            request, authority, trace, review.Skills!);
        Assert.IsNotNull(profile);
        string inactive = authority.Obligations.Single(row => row.Kind == K5049.Setting
            && row.Setting?.Key == CharacterCreationObservedSetting.SpecializationsBreakGroups
            && row.Consumer == CharacterCreationSettingConsumer.Skills).Id;
        string miss = ProfileDomain5049(authority);

        AssertInactiveBinding5049(profile!.IsInactiveFor, authority, inactive, miss);
        AssertInactiveBinding5049(consumers!.IsProfileSettingInactive, authority, inactive, miss);
    }

    [TestMethod]
    public void Inactive5049_retained_private_sets_skip_misses_and_reject_mutated_authority()
    {
        using var context = Ready5049.Create(includeGearReview: true, wrapResolver: V4Sources905,
            prepareSource: _ => { });
        var prepared = PrepareProfileSourcebooks935(context, v4: true, books: true);
        // The resolver executes allowskillregrouping only for lifecycle-aware reviews.
        // Capture the None witness and the Complete component with that same schema.
        var request = GroupRequest940(prepared.Inputs) with
        {
            LifecycleResultSchema = CharacterCreationCompletionReviewSchemas.LifecycleResultV1
        };
        var original = context.Store.Get(context.WorkspaceId).Value!;
        string before = CharacterCreationFinalizationDigest.Compute(original);
        var bootstrap = prepared.Inputs.OriginalCharacter!.BootstrapSourceSnapshot
            .Deserialize<CharacterCreationCompletionBootstrapSnapshot>()!;
        var scoped = request with { PolicyRequirement = CharacterCreationPolicyRequirement.None };
        var captured = CharacterCreationSelectedCompletionEvaluator.Capture(original, bootstrap, prepared.Inputs,
            scoped, ruleSources: prepared.Execution);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, captured.Outcome, string.Join(",", captured.Blockers));
        Assert.IsNotNull(captured.Value);
        var witness = captured.Value!;

        // Existing component admission owns a real None replay and separately
        // executes Complete components. No blocked review is edited or admitted.
        var component = CharacterCreationCompleteContactsExecution.SelectedComponentReplay.Create(original,
            bootstrap, witness, scoped, request, prepared.Execution, out var blocker);
        Assert.IsNotNull(component, blocker);
        var authority = component!.Authority;
        var result = component.Result;
        var lifestyles = ObserveSelectedLifestyle923(witness, request, result, authority);
        var consumers = CharacterCreationCompleteConsumerExecution.FromSelected(witness, request, result,
            component.Baseline, component.Effects, authority, lifestyles: lifestyles,
            originalLoadoutInstances: original.Document.AuxiliaryState.CharacterCreationLoadoutDraft?.Instances,
            originalCharacter: component.OriginalSource, ruleSourceExecution: component.SourceExecution,
            contactComponent: component);
        Assert.IsNotNull(consumers);
        var source = component.SourceExecution;
        string miss = ProfileDomain5049(authority);

        Assert.IsTrue(source.InactiveAmendments954.Count > 0, "The retained resolver must execute amendment absence.");
        string amendmentMiss = authority.Obligations.Single(row => row.Kind == K5049.PolicyDomain
            && row.Domain == CharacterCreationPolicyDomain.Amendments).Id;
        AssertInactiveBinding5049(consumers!.IsAmendmentInactive, authority,
            source.InactiveAmendments954.Order(StringComparer.Ordinal).First(), amendmentMiss);

        // Exercise each of the aggregate consumer's private setting sets using
        // actual resolver results; never seed private fields or infer inactivity.
        foreach (var inactive in new[]
        {
            source.InactiveResourceSettings3185,
            source.InactiveRegroupingSettings3207,
            source.InactiveEconomicSettings3211
        })
        {
            Assert.IsTrue(inactive.Count > 0,
                $"Expected genuine inactive settings in each scope. Resources {source.InactiveResourceSettings3185.Count}, " +
                $"regrouping {source.InactiveRegroupingSettings3207.Count}, economics {source.InactiveEconomicSettings3211.Count}.");
            AssertInactiveBinding5049(consumers.IsProfileSettingInactive, authority,
                inactive.Order(StringComparer.Ordinal).First(), miss);
        }

        Assert.AreEqual(CharacterCreationPolicyRequirement.None, witness.PolicyRequirement);
        Assert.IsFalse(result.CompleteAssessment?.SatisfiesComplete == true);
        Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(context.Store.Get(context.WorkspaceId).Value!));
    }

    private static string ProfileDomain5049(CharacterCreationCompleteAssessment authority)
        => authority.Obligations.Single(row => row.Kind == K5049.PolicyDomain
            && row.Domain == CharacterCreationPolicyDomain.Profile).Id;

    private static void AssertInactiveBinding5049(
        Func<CharacterCreationCompleteAssessment, string, bool> predicate,
        CharacterCreationCompleteAssessment authority, string inactive, string miss)
    {
        var mutable = authority.Obligations.ToList();
        var reads = new CountingObligations5049(mutable);
        var counted = authority with { Obligations = reads };
        // Attach the counter only after genuine execution. It preserves every
        // serialized byte of the admitted authority, including row order.
        Assert.IsTrue(string.Equals(JsonSerializer.Serialize(authority), JsonSerializer.Serialize(counted),
            StringComparison.Ordinal), "The counter must preserve the admitted authority's serialized content.");
        Assert.IsTrue(reads.ReadCount > 0, "The attached collection must observe actual serialization.");

        string caseMiss = inactive.ToUpperInvariant();
        Assert.AreNotEqual(inactive, caseMiss);
        foreach (string rejected in new[] { miss, caseMiss })
        {
            reads.Reset();
            Assert.IsFalse(predicate(counted, rejected));
            Assert.AreEqual(0, reads.ReadCount, "A private-set miss must not traverse assessment obligations.");
        }

        AssertMatch5049(expected: true);
        var changedHeader = counted with { RequestDigest = CharacterCreationFinalizationDigest.Compute("inactive5049-request-change") };
        reads.Reset();
        Assert.IsFalse(predicate(changedHeader, inactive));
        Assert.IsTrue(reads.ReadCount > 0, "A matched ID still requires a fresh authority digest.");

        int index = mutable.FindIndex(row => row.Id == miss);
        Assert.IsTrue(index >= 0);
        var unchanged = mutable[index];
        string changedDigest = CharacterCreationFinalizationDigest.Compute("inactive5049-unrelated-obligation-change");
        Assert.AreNotEqual(unchanged.AuthorityDigest, changedDigest);
        mutable[index] = unchanged with { AuthorityDigest = changedDigest };
        // The assessment object and the matching row stay identical. Only an
        // unrelated attached row changes, defeating reference-based digest reuse.
        AssertMatch5049(expected: false);
        mutable[index] = unchanged;
        AssertMatch5049(expected: true);

        void AssertMatch5049(bool expected)
        {
            reads.Reset();
            Assert.AreEqual(expected, predicate(counted, inactive));
            Assert.IsTrue(reads.ReadCount >= mutable.Count, "A matched ID must revalidate the whole current assessment.");
        }
    }

    private sealed class CountingObligations5049(IReadOnlyList<CharacterCreationCompleteObligation> items)
        : IReadOnlyList<CharacterCreationCompleteObligation>
    {
        internal int ReadCount { get; private set; }
        internal void Reset() => ReadCount = 0;
        public int Count { get { ReadCount++; return items.Count; } }
        public CharacterCreationCompleteObligation this[int index] { get { ReadCount++; return items[index]; } }
        public IEnumerator<CharacterCreationCompleteObligation> GetEnumerator()
        {
            ReadCount++;
            foreach (var item in items)
            {
                ReadCount++;
                yield return item;
            }
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
