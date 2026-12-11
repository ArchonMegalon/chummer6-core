using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Workspaces;

/// <summary>Source-backed recipe evidence; never a stock or active-effect mutation.</summary>
public static class WorkspaceDrugDoseReviewProjector
{
    public const string LifecycleCode = "drug-lifecycle-authority-unavailable";
    public const string LifecycleReason = "The retained profile supplies recipe effect deltas, but no complete dose onset, duration, stacking, crash/addiction and persisted active-state authority. Update Core to a profile supporting this recipe's dose lifecycle, then review again. No dose was consumed.";

    // Called only inside the existing workspace owner/write lease, with the
    // admitted retained resolver. Caller XML, effects and settings are not inputs.
    public static bool TryReview(OwnerScope owner, WorkspaceStoredDocument saved,
        WorkspaceWizardRequest request, ICharacterSourceDataResolver retainedSources,
        out WorkspaceDrugDoseReview? review, out string error)
    {
        review = null;
        error = "The exact saved SR5 dose target and revision are required.";
        if (request.Action is not WorkspaceDrugDoseInspect action || action.TargetDrugId == Guid.Empty
            || request.OperationId == Guid.Empty || request.WorkspaceId != saved.Id
            || request.ExpectedContentRevision != saved.ContentRevision || saved.ContentRevision <= 0
            || saved.SavedRevision != saved.ContentRevision || saved.Document.RulesetId != "sr5") return false;
        string runtime = CharacterCareerCustomDrugPurchaseTransaction.Hash(
            typeof(WorkspaceDrugDoseReviewProjector).Module.ModuleVersionId.ToString("D"));
        if (!CharacterCareerCustomDrugPurchaseTransaction.TryReadDoseRecipe(owner, saved, action.TargetDrugId,
            retainedSources, ComponentValidator.Instance, runtime, out var snapshot, out error) || snapshot is null)
        {
            error = $"The saved recipe or its retained sources cannot be resolved ({error}). Restore the exact supported recipe/components and retained rules, then review again. No dose was consumed.";
            return false;
        }
        error = "The selected stack has fewer than one dose. Obtain stock and review again.";
        if (snapshot.QuantityBefore < 1m) return false;

        var quote = CharacterCustomDrugRules.Quote(snapshot.Authority with
        { Purpose = CharacterCustomDrugQuotePurpose.RecipeDefinition }, snapshot.Recipe);
        if (!quote.Exact) { error = quote.BlockReason; return false; }
        // Even a fully understood numeric recipe needs lifecycle authority.
        // Never relabel recipe totals as a computed before/after character diff.
        var binding = snapshot.Binding;
        review = new(saved.Id, owner.NormalizedValue, saved.ContentRevision, request.OperationId,
            action.TargetDrugId, snapshot.QuantityBefore, binding.RecipeDigest, binding.CatalogDigest,
            binding.RulesDigest, binding.SettingsProfileId, binding.RuleStateDigest,
            quote.Components, quote.Effects, LifecycleCode, LifecycleReason);
        if (WorkspaceDrugDoseTableRules.TryPlan(review, quote, action.Time, action.TableRuling, out var plan, out var reason))
        {
            var old = WorkspaceDrugDoseLifecycle.Read(saved, owner);
            if (old is not null && (old.Time.ClockId != plan!.ConsumedAt.ClockId
                || old.Time.Seconds != plan.ConsumedAt.Seconds
                || old.Instances.Any(i => i.Plan.ExpiresAtSeconds > plan.ConsumedAt.Seconds
                    || i.Plan.Aftermath == WorkspaceDrugDoseAftermath.PendingTableResolution)))
            {
                reason = "Resolve outstanding aftermath and overlapping use before another dose; campaign time cannot move backwards or change clocks.";
            }
            else
            {
                var apply = new WorkspaceDrugDoseApply(action.TargetDrugId, WorkspaceDrugDoseLifecycle.PlanDigest(plan!), plan!.ConsumedAt)
                { TableRuling = action.TableRuling };
                var operation = WorkspaceDrugDoseTableRules.OperationIdentity(owner, saved.Id, saved.ContentRevision, apply);
                review = review with { BlockerCode = "", BlockerReason = "", Plan = plan,
                    ApplyRequest = new(saved.Id, saved.ContentRevision, operation, apply) };
                error = "";
                return true;
            }
        }
        review = review with { BlockerCode = WorkspaceDrugDoseTableRules.Supports(quote)
            ? WorkspaceDrugDoseTableRules.ChoiceCode : "drug-dose-recipe-unsupported", BlockerReason = reason };
        error = reason;
        return true;
    }

    private sealed class ComponentValidator : ICharacterCareerCustomDrugPurchaseComponentValidator
    {
        internal static readonly ComponentValidator Instance = new();
        public bool MatchesSavedComponent(string xml, CharacterCustomDrugComponentSource source, int level, Guid id)
            => CharacterCustomDrugSavedComponentRules.MatchesSavedComponent(xml, source, level, id);
    }
}
