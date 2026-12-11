using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public static partial class CharacterCurrentRuleEnvironmentConsumers
{
    // This is the ordinary source-backed completion read over an immutable view.
    // It neither fabricates a Skills draft nor grants persistence authority.
    private static CharacterCreationSkillsCompletionInputs? ReadInitialPrioritySkillInputs(
        CharacterCurrentRuleEnvironmentContext current, ICharacterSourceDataContext source)
    {
        var saved = current.Current.Document.AuxiliaryState;
        if (!current.IsUnchanged || current.Stage != CharacterCurrentRuleStage.Creation
            || !UsesPriorityCurrent3027(current)
            || saved.CharacterCreationSkillsDraft is not null
            || saved.CharacterCreationSkillsReceipts is not null
            || saved.CharacterCreationCompletionDrafts is not null
            || saved.CharacterCreationAttributesDraft is null
            || saved.CharacterCreationPrerequisiteDraft?.TalentSelection?.GrantPlan is null)
            return null;

        // Match the existing saved-Skills consumer's current prerequisite check,
        // including the source-backed grant plan, before opening catalog access.
        if (!source.TryResolveCreationPrerequisiteAuthority(out var priority)
            || !CharacterCreationPrerequisiteDraftIntegrity.TryEvaluateCurrentPending3053(
                saved.CharacterCreationPrerequisiteDraft, current.Current.Id,
                current.Current.ContentRevision, CharacterCreationSkillsDigest.ComputeUtf8(current.CharacterXml),
                priority, source, out _))
            return null;

        // Reuse the separate initial-origin fix's complete revision coverage and
        // current bootstrap/source validation. Never infer untouched grants from
        // a missing ledger or trust wire-provided origin flags.
        var observed = CharacterCreationSkillsService.WithRetainedCompletionChoiceObservation(current.Current);
        if (!observed.ObserveInitialCompletionSkillGrants) return null;
        // The current interpreter can project a different whole prerequisite
        // catalog digest while validating the same saved selection above. The
        // ordinary reader must keep the original draft's historical binding;
        // read it from this capture's replay resolver, never the current-source
        // context or installation files. Do not rehash or rewrite the draft.
        var replay = current.Capture.CreateReplayResolver();
        using var replayScope = (replay as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
        var reader = new CharacterCreationSkillsService(new WorkspaceContinuationReadView(observed),
            replayScope ?? replay);
        var loaded = reader.LoadCompletionInputs(new(current.Current.Id));
        if (loaded.Value is not { Attributes.PendingDraft: not null } inputs
            || loaded.Blockers.Count != 0 || inputs.SavedSkillsState is not null
            || inputs.AdmittedChoiceOrigins is not { Count: > 0 } origins
            || origins.Any(origin => origin.Origin != CharacterCreationSkillChoiceOriginKinds.AutomaticGrant)
            || !current.IsUnchanged)
            return null;
        return inputs;
    }

    private static CreationSkills1949? EvaluateInitialPrioritySkills(
        CharacterCurrentRuleEnvironmentContext current, SkillsCatalog1949 catalog,
        ICharacterSourceDataContext source, HashSet<string> selected, List<string> blockers)
    {
        var inputs = ReadInitialPrioritySkillInputs(current, source);
        if (inputs is null || catalog.PendingTalentSkills is null
            || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(
                inputs.Authority, catalog.PendingTalentSkills))
        {
            blockers.Add("current-skills-creation-talent-authority");
            return null;
        }

        // Preserve the actual Core grant rows, source-bound attributes, budgets
        // and quality contributions. They are pending Creation inputs; native
        // language remains an unchosen user input, just as after a Skills save.
        var attributes = inputs.Attributes.PendingDraft!;
        var result = CharacterCreationSkillsService.EvaluateCurrentAllocations1949(
            inputs.Authority, inputs.PrerequisiteDraft, attributes,
            inputs.SelectedActiveSkillPoints, inputs.SelectedSkillGroupPoints,
            inputs.Allocations, inputs.GroupAllocations, catalog.SelectedEffects.Knowledge);
        foreach (var blocker in result.Blockers)
            if (blocker != CharacterCreationSkillsBlockers.NativeLanguageRequired
                || inputs.Allocations.Any(allocation => allocation.IsNativeLanguage))
                blockers.Add(blocker);
        return BindSelectedSkillRows(catalog, selected, blockers, new(null,
            result.Skills, result.Groups, result.ActiveBudget, result.GroupBudget,
            result.KnowledgeBudget, result.KnowledgeOverflow, result.Blockers,
            inputs.Allocations, inputs.GroupAllocations, attributes.Allocations));
    }
}
