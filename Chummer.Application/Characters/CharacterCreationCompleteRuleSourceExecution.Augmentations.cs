using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterCreationCompleteRuleSourceExecution
{
    private CharacterCreationAugmentationEvaluation? augmentationEvaluation;

    // Only the privately admitted compiler and retained source executor can issue
    // this observation. Empty inventory is inspected, not inferred from a role or
    // a missing purchase list. The caller still decides whether nonselection meets
    // the player's intent; permission to seek implants requires a separate planner.
    private CharacterCreationAugmentationEvaluation? EvaluateAugmentations(
        CharacterCreationCompleteAssessment authority, CharacterCreationSelectedEffectsConsumer effects)
    {
        if (request.AugmentationEvaluationSchema != CharacterCreationAugmentationEvaluation.SchemaV1
            || request.LifecycleResultSchema != CharacterCreationCompletionReviewSchemas.LifecycleResultV1
            || original.CreationLifecycleDigestFor(authority) is null
            || effects.DigestFor(authority) is not { } compilation
            || EssenceValidationFailed1222 || essenceInvocation1222 is not { } invocation
            || essenceExecution1222 is not { Result.Valid: true } execution
            || !resolution.HasExecutedEssence1222(invocation, execution)
            || invocation.RequestDigest != authority.RequestDigest
            || Inputs.RuleSourceCaptureDigest is not { } capture) return null;
        var before = original.CopyDocument().Root!;
        var after = effects.CopyCompiledGraph();
        var essence = XElement.Parse(execution.GraphXml);
        bool ValidInventory(XElement graph) => graph.Name == "character"
            && graph.Elements("cyberwares").Count() <= 1
            && graph.Elements("cyberwares").All(c => !c.HasAttributes
                && c.Elements().All(w => w.Name == "cyberware"))
            && !graph.Descendants().Any(e => e.Name.LocalName.Equals("cyberwares", StringComparison.OrdinalIgnoreCase)
                && (e.Name != "cyberwares" || e.Parent != graph));
        string Inventory(XElement graph) => CharacterCreationFinalizationDigest.Compute(
            graph.Elements("cyberwares").Select(e => e.ToString(SaveOptions.DisableFormatting)).ToArray());
        if (!ValidInventory(before) || !ValidInventory(after) || !ValidInventory(essence)
            || Inventory(essence) != Inventory(after)) return null;
        string prior = Inventory(before), evaluated = Inventory(after);
        return new(CharacterCreationAugmentationEvaluation.SchemaV1, authority.InputsSnapshotDigest,
            authority.RequestDigest, authority.RawCharacterXmlDigest, capture, compilation,
            prior, evaluated, execution.SourceDigest, execution.ExecutionDigest,
            after.Elements("cyberwares").Elements("cyberware").Count(), execution.Result.Essence, 0m,
            prior == evaluated ? [] : [CharacterCreationAugmentationEvaluation.Unavailable]);
    }

    internal CharacterCreationAugmentationEvaluation? AugmentationsFor(CharacterCreationCompletionReview review)
        => augmentationEvaluation is { } evidence && review.Blockers.Count == 0
            && review.Balances is { RemainingNuyen: decimal cash, NuyenOverspend: 0 }
            && review.InputsSnapshotDigest == evidence.InputsSnapshotDigest
            && CharacterCreationFinalizationDigest.Compute(review.Request) == evidence.RequestDigest
            ? evidence with { RemainingNuyen = cash } : null;
}
