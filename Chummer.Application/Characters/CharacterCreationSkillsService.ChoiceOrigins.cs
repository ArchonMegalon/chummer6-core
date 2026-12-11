using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public sealed partial class CharacterCreationSkillsService
{
    // A retained completion observation must reproduce the recorded choice chain,
    // including untouched grants. This is a historical witness, not local-store
    // provenance: TryReadChoiceOrigins still reconstructs it from the source-bound
    // commands, checks every explicit choice/tombstone and admits no new grant.
    // Use only in a detached completion read view; imported/live workspaces keep
    // their ordinary LocalHistory admission and are never rewritten here.
    internal static WorkspaceStoredDocument WithRetainedCompletionChoiceObservation(
        WorkspaceStoredDocument workspace)
    {
        var state = workspace.Document.AuxiliaryState;
        if (state.CharacterCreationCompletionDrafts is not null) return workspace;
        if (state.CharacterCreationSkillsDraft?.ChoiceOrigins is { } origins)
            return workspace with { CompletionReplaySkillOrigins = origins.ToArray() };
        // Before the first Skills save, LoadCompletionInputs constructs the rows
        // from the source-validated Priority plan itself. Observe those same Core
        // insertions in a detached continuation, without inventing LocalHistory
        // or accepting portable/caller-declared origins. The reader below still
        // requires the bootstrap and its freshly validated prerequisite/authority.
        return state.CharacterCreationSkillsDraft is null && state.CharacterCreationSkillsReceipts is null
            && WorkspaceContinuationReceiptConsistency.HasCompleteInitialCreationRevisionCoverage(workspace)
            ? workspace with { ObserveInitialCompletionSkillGrants = true }
            : workspace;
    }

    // Only Core's resolved grant insertion supplies automatic candidates. A submitted
    // row is always explicit, including equal ratings, zero, native and specialization.
    // Explicit tombstones survive omission on later saves and cannot become grants.
    private static CharacterCreationSkillChoiceOrigin[] AdvanceChoiceOrigins(
        IReadOnlyList<CharacterCreationSkillChoiceOrigin>? previous,
        IReadOnlyList<CharacterCreationSkillAllocation>? skills,
        IReadOnlyList<CharacterCreationSkillGroupAllocation>? groups)
    {
        var origins = (previous ?? []).ToDictionary(row => (row.Kind, row.SourceId));
        foreach (var row in skills ?? [])
            origins[(row.Kind, row.SourceSkillId)] = new(row.Kind, row.SourceSkillId,
                CharacterCreationSkillChoiceOriginKinds.Explicit, null, null, null);
        foreach (var row in groups ?? [])
            origins[(CharacterCreationSkillChoiceOriginKinds.Group, row.GroupId)] = new(
                CharacterCreationSkillChoiceOriginKinds.Group, row.GroupId,
                CharacterCreationSkillChoiceOriginKinds.Explicit, null, null, null);
        return origins.Values.OrderBy(row => row.Kind, StringComparer.Ordinal)
            .ThenBy(row => row.SourceId, StringComparer.Ordinal).ToArray();
    }

    private static CharacterCreationSkillChoiceOrigin[] InitialChoiceOrigins(
        CharacterCreationPrerequisiteDraft? prerequisite, CharacterCreationSkillsAuthority authority)
    {
        if (!CharacterCreationTalentSkillGrants.TryResolve(prerequisite, authority, out var grants)
            || prerequisite?.TalentSelection?.GrantPlan is not { } plan) return [];
        return grants.Skills.Select(pair => new CharacterCreationSkillChoiceOrigin(
                CharacterCreationSkillKinds.Active, pair.Key, CharacterCreationSkillChoiceOriginKinds.AutomaticGrant,
                pair.Value.SourceId, plan.PlanDigest, CharacterCreationSkillsDigest.Compute(pair.Value)))
            .Concat(grants.Groups.Select(pair => new CharacterCreationSkillChoiceOrigin(
                CharacterCreationSkillChoiceOriginKinds.Group, pair.Key, CharacterCreationSkillChoiceOriginKinds.AutomaticGrant,
                pair.Value.SelectionId, plan.PlanDigest, CharacterCreationSkillsDigest.Compute(pair.Value))))
            .OrderBy(row => row.Kind, StringComparer.Ordinal).ThenBy(row => row.SourceId, StringComparer.Ordinal).ToArray();
    }

    internal static bool IsValidChoiceOrigins(IReadOnlyList<CharacterCreationSkillChoiceOrigin>? origins)
        => origins is null || origins.All(row => row is not null && !string.IsNullOrWhiteSpace(row.SourceId)
            && row.Kind is CharacterCreationSkillKinds.Active or CharacterCreationSkillKinds.Knowledge
                or CharacterCreationSkillChoiceOriginKinds.Group
            && (row.Origin == CharacterCreationSkillChoiceOriginKinds.Explicit
                ? row.GrantSourceId is null && row.GrantPlanDigest is null && row.GrantEntryDigest is null
                : row.Origin == CharacterCreationSkillChoiceOriginKinds.AutomaticGrant
                    && row.Kind != CharacterCreationSkillKinds.Knowledge
                    && !string.IsNullOrWhiteSpace(row.GrantSourceId)
                    && CharacterCreationSkillsDigest.IsCanonical(row.GrantPlanDigest)
                    && CharacterCreationSkillsDigest.IsCanonical(row.GrantEntryDigest)))
            && origins.Select(row => (row.Kind, row.SourceId)).Distinct().Count() == origins.Count
            && origins.SequenceEqual(origins.OrderBy(row => row.Kind, StringComparer.Ordinal)
                .ThenBy(row => row.SourceId, StringComparer.Ordinal));

    internal static bool IsValidAdmittedChoiceOrigins(CharacterCreationSkillsState state)
    {
        if (!IsValidChoiceOrigins(state.AdmittedChoiceOrigins)) return false;
        if (state.AdmittedChoiceOrigins is null) return true;
        var grants = InitialChoiceOrigins(state.PrerequisiteDraft, state.Authority);
        if (state.PendingDraft is null)
            return state.AdmittedChoiceOrigins.All(grants.Contains);
        return state.PendingDraft.ChoiceOrigins is { } captured
            && IsValidChoiceOrigins(captured)
            && state.AdmittedChoiceOrigins.All(row => captured.Contains(row)
                && (IsExplicitOrigin(row) || grants.Contains(row)));
    }

    private static bool IsInitialChoiceOriginSubset(IReadOnlyList<CharacterCreationSkillChoiceOrigin>? origins,
        CharacterCreationPrerequisiteDraft prerequisite, CharacterCreationSkillsAuthority authority)
        => IsValidChoiceOrigins(origins) && (origins is null
            || origins.All(InitialChoiceOrigins(prerequisite, authority).Contains));

    // Witness validation is additive. Null leaves the exact historical receipt,
    // command, draft and serialization rules alone; it supplies no new provenance.
    internal static bool IsValidChoiceCommand(CharacterCreationSkillsReceipt receipt)
    {
        if (receipt.ChoiceCommand is not { } command) return true;
        var binding = command.Binding;
        if (binding is null || command.Allocations is null || command.GroupAllocations is null
            || command.Origins is null || !IsValidChoiceOrigins(command.Origins)
            || command.Allocations.Any(row => row is null)
            || command.GroupAllocations.Any(row => row is null)
            || command.Allocations.Select(row => (row.Kind, row.SourceSkillId)).Distinct().Count() != command.Allocations.Count
            || command.GroupAllocations.Select(row => row.GroupId).Distinct(StringComparer.Ordinal).Count() != command.GroupAllocations.Count
            || binding.WorkspaceId != receipt.WorkspaceId
            || binding.ContentRevision != receipt.PreviousContentRevision
            || binding.SavedRevision != binding.ContentRevision
            || binding.SkillsAuthorityDigest != receipt.SkillsAuthorityDigest
            || binding.RuntimeDigest != receipt.RuntimeDigest
            || binding.AuxiliaryStateDigest is not { Length: 64 }
            || binding.AuxiliaryStateDigest.Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
            || command.CompositeBaselineDigest is not null && !CharacterCreationSkillsDigest.IsCanonical(command.CompositeBaselineDigest))
            return false;
        return command.Allocations.All(row => command.Origins.Contains(new(row.Kind, row.SourceSkillId,
                CharacterCreationSkillChoiceOriginKinds.Explicit, null, null, null)))
            && command.GroupAllocations.All(row => command.Origins.Contains(new(CharacterCreationSkillChoiceOriginKinds.Group,
                row.GroupId, CharacterCreationSkillChoiceOriginKinds.Explicit, null, null, null)))
            && CharacterCreationSkillsDigest.EqualsFixedTime(receipt.CommandDigest, ComputeCommandDigest(new(
                binding, command.Allocations, command.GroupAllocations, receipt.PreviewDigest, "history-only", true)));
    }

    private static string? CurrentCompositeDigest(WorkspaceStoredDocument workspace, long revision)
        => workspace.Document.AuxiliaryState.CharacterCreationCompletionDrafts?
            .LastOrDefault(entry => entry.Receipt.ContentRevision <= revision)?.Baseline.BaselineDigest;

    private static bool HasCoreBootstrap(WorkspaceStoredDocument workspace)
        => workspace.Document.AuxiliaryState.CharacterCreationBootstrapBinding is { } bootstrap
            && CharacterCreationBootstrapBindingDigest.IsValid(bootstrap)
            && bootstrap.WorkspaceId == workspace.Id
            && bootstrap.RawCharacterXmlDigest == CharacterCreationFoundationDraftLedgerIntegrity
                .ComputeRawCharacterXmlDigest(workspace.Document.Content);

    private static bool IsLocalChoiceHistory(WorkspaceStoredDocument workspace)
        => workspace.LocalHistory is { ImportedThroughRevision: 0 } local
            && local.IsValid(workspace.ContentRevision);

    private static bool MatchesChoiceSource(CharacterCreationSkillsChoiceCommand command,
        CharacterCreationPrerequisiteDraft? prerequisite, CharacterCreationSkillsAuthority authority)
        => prerequisite is not null
            && command.Binding.PrerequisiteDraftRevision == prerequisite.DraftRevision
            && command.Binding.PrerequisiteDraftDigest == prerequisite.DraftDigest
            && command.Binding.PrerequisiteAuthorityDigest == prerequisite.AuthorityDigest
            && command.Binding.SkillsAuthorityDigest == authority.AuthorityDigest
            && command.Binding.RuntimeDigest == authority.RuntimeDigest;

    private static bool TryReadChoiceOrigins(WorkspaceStoredDocument workspace,
        CharacterCreationPrerequisiteDraft? prerequisite, CharacterCreationSkillsAuthority authority,
        out IReadOnlyList<CharacterCreationSkillChoiceOrigin>? admitted)
    {
        admitted = null;
        var state = workspace.Document.AuxiliaryState;
        var draft = state.CharacterCreationSkillsDraft;
        var receipts = state.CharacterCreationSkillsReceipts;
        if (draft is null && receipts is null)
        {
            if (workspace.CompletionReplaySkillOrigins is { } historical)
            {
                if (state.CharacterCreationCompletionDrafts is not null || !HasCoreBootstrap(workspace)
                    || prerequisite is null || !IsInitialChoiceOriginSubset(historical, prerequisite, authority))
                    return false;
                admitted = historical;
                return true;
            }
            if (state.CharacterCreationCompletionDrafts is null && HasCoreBootstrap(workspace)
                && (IsLocalChoiceHistory(workspace) || workspace.ObserveInitialCompletionSkillGrants))
                admitted = InitialChoiceOrigins(prerequisite, authority);
            return true;
        }
        // New optional fields must not add admission gates to untouched history.
        if (draft?.ChoiceOrigins is null && (receipts is null || receipts.All(row => row is not null && row.ChoiceCommand is null)))
            return true;
        if (draft is null || receipts is not { Count: > 0 }
            || !CharacterCreationSkillsDraftIntegrity.IsValidReceiptLedger(receipts, workspace.Id, workspace.ContentRevision))
            return false;
        IReadOnlyList<CharacterCreationSkillChoiceOrigin>? previous = null;
        bool previousSource = false;
        string? previousComposite = null;
        for (int index = 0; index < receipts.Count; ++index)
        {
            var receipt = receipts[index];
            var command = receipt.ChoiceCommand;
            if (command is null) { previous = null; previousSource = false; continue; }
            if (command.CompositeBaselineDigest != CurrentCompositeDigest(workspace, receipt.PreviousContentRevision)) return false;
            bool source = MatchesChoiceSource(command, prerequisite, authority);
            if (source)
            {
                if (!previousSource) previous = index == 0 && command.CompositeBaselineDigest is null && HasCoreBootstrap(workspace)
                    ? InitialChoiceOrigins(prerequisite, authority) : null;
                if (command.CompositeBaselineDigest != previousComposite)
                    previous = previous?.Where(row => row.Origin == CharacterCreationSkillChoiceOriginKinds.Explicit).ToArray();
                var expected = AdvanceChoiceOrigins(previous, command.Allocations, command.GroupAllocations);
                // Conservative loss of automatic evidence is allowed (e.g. import).
                // Creating automatic evidence or dropping explicit history is not.
                if (!command.Origins.Where(IsExplicitOrigin).SequenceEqual(expected.Where(IsExplicitOrigin))
                    || command.Origins.Any(row => !expected.Contains(row))) return false;
            }
            previous = command.Origins;
            previousSource = source;
            previousComposite = command.CompositeBaselineDigest;
        }
        var last = receipts[^1];
        if (!CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(draft.ChoiceOrigins, last.ChoiceCommand?.Origins)
            || last.DraftDigest != draft.DraftDigest || last.CommandDigest != draft.LastCommandDigest
            || last.PreviewDigest != draft.LastPreviewDigest || last.DraftRevision != draft.DraftRevision
            || last.PreviousContentRevision != draft.BaseContentRevision)
            return false;
        if (previousSource && previous is not null)
        {
            // Replay restores the old observation only after the source-bound
            // commands above have independently reconstructed its origin chain.
            // Keep every explicit choice/tombstone and admit no automatic origin
            // absent from that chain. This supplies no live optimization grant.
            if (workspace.CompletionReplaySkillOrigins is { } historical)
            {
                if (state.CharacterCreationCompletionDrafts is not null || !IsValidChoiceOrigins(historical)
                    || !historical.Where(IsExplicitOrigin).SequenceEqual(previous.Where(IsExplicitOrigin))
                    || historical.Any(row => !previous.Contains(row))) return false;
                admitted = historical;
                return true;
            }
            // Accepted composite selections and imported history carry values, not
            // evidence of untouched player intent. Ordinary explicit choices remain
            // observable, but no automatic optimization authority crosses this seam.
            admitted = IsLocalChoiceHistory(workspace) && state.CharacterCreationCompletionDrafts is null
                ? previous : previous.Where(IsExplicitOrigin).ToArray();
        }
        return true;
    }

    private static bool IsExplicitOrigin(CharacterCreationSkillChoiceOrigin row)
        => row.Origin == CharacterCreationSkillChoiceOriginKinds.Explicit;

    // Receipt recognition is historical, not fresh edit/source admission. Use the
    // exact consumed history (including an archive's revision), never Load or a
    // rebase onto today's catalog. This returns no admitted origins and writes
    // nothing; CanReplayReceipt and the command/owner checks still govern replay.
    private static bool IsValidChoiceReplayHistory(WorkspaceStoredDocument workspace,
        WorkspaceDocumentAuxiliaryState history, long revision)
    {
        var draft = history.CharacterCreationSkillsDraft;
        var receipts = history.CharacterCreationSkillsReceipts;
        // Preserve the old read/replay path and bytes when metadata was absent.
        if (draft?.ChoiceOrigins is null
            && (receipts is null || receipts.All(row => row is not null && row.ChoiceCommand is null)))
            return true;
        if (draft is null || receipts is not { Count: > 0 }
            || !CharacterCreationSkillsDraftIntegrity.IsValidReceiptLedger(receipts, workspace.Id, revision)
            || draft.WorkspaceId != workspace.Id || draft.Schema != CharacterCreationSkillsSchemas.DraftV1
            || !IsValidChoiceOrigins(draft.ChoiceOrigins)
            || draft.DraftDigest != CharacterCreationSkillsDraftIntegrity.ComputeDigest(draft))
            return false;

        CharacterCreationSkillsChoiceCommand? previousCommand = null;
        IReadOnlyList<CharacterCreationSkillChoiceOrigin>? previous = null;
        for (int index = 0; index < receipts.Count; ++index)
        {
            var receipt = receipts[index];
            var command = receipt.ChoiceCommand;
            if (command is null) { previousCommand = null; previous = null; continue; }
            if (command.CompositeBaselineDigest != history.CharacterCreationCompletionDrafts?
                    .LastOrDefault(entry => entry.Receipt.ContentRevision <= receipt.PreviousContentRevision)?.Baseline.BaselineDigest)
                return false;
            if (previousCommand is null || !SameChoiceHistorySource(previousCommand.Binding, command.Binding))
                previous = null;
            if (index == 0 && command.CompositeBaselineDigest is null
                && command.Origins.Any(row => !IsExplicitOrigin(row)))
            {
                if (!TryReadInitialChoiceHistory(workspace.Id, history, command.Binding, out previous))
                    return false;
            }
            if (previousCommand?.CompositeBaselineDigest != command.CompositeBaselineDigest)
                previous = previous?.Where(IsExplicitOrigin).ToArray();
            var expected = AdvanceChoiceOrigins(previous, command.Allocations, command.GroupAllocations);
            // A later command may conservatively lose automatic evidence, but
            // cannot introduce it, change its identity or forget explicit choices.
            if (!command.Origins.Where(IsExplicitOrigin).SequenceEqual(expected.Where(IsExplicitOrigin))
                || command.Origins.Any(row => !expected.Contains(row)))
                return false;
            previous = command.Origins;
            previousCommand = command;
        }

        var last = receipts[^1];
        return CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(draft.ChoiceOrigins, last.ChoiceCommand?.Origins)
            && last.DraftDigest == draft.DraftDigest && last.DraftRevision == draft.DraftRevision
            && last.PreviousContentRevision == draft.BaseContentRevision
            && last.CommandDigest == draft.LastCommandDigest && last.PreviewDigest == draft.LastPreviewDigest
            && last.IdempotencyKeyDigest == draft.LastIdempotencyKeyDigest
            && last.SkillsAuthorityDigest == draft.SkillsAuthorityDigest && last.RuntimeDigest == draft.RuntimeDigest
            && (last.ChoiceCommand is not { } witness
                || witness.Binding.RawCharacterXmlDigest == draft.BaseRawCharacterXmlDigest
                    && witness.Binding.PrerequisiteDraftRevision == draft.PrerequisiteDraftRevision
                    && witness.Binding.PrerequisiteDraftDigest == draft.PrerequisiteDraftDigest
                    && witness.Binding.PrerequisiteAuthorityDigest == draft.PrerequisiteAuthorityDigest
                    && witness.Binding.AttributesDraftRevision == draft.AttributesDraftRevision
                    && witness.Binding.AttributesDraftDigest == draft.AttributesDraftDigest
                    && witness.Binding.ContributionInputsDigest == draft.ContributionInputsDigest);
    }

    private static bool SameChoiceHistorySource(CharacterCreationSkillsBinding left, CharacterCreationSkillsBinding right)
        => left.RawCharacterXmlDigest == right.RawCharacterXmlDigest
            && left.PrerequisiteDraftRevision == right.PrerequisiteDraftRevision
            && left.PrerequisiteDraftDigest == right.PrerequisiteDraftDigest
            && left.PrerequisiteAuthorityDigest == right.PrerequisiteAuthorityDigest
            && left.SkillsAuthorityDigest == right.SkillsAuthorityDigest && left.RuntimeDigest == right.RuntimeDigest;

    // The prerequisite plan is retained with the original Creation graph and is
    // bound by the captured command. Recognize its exact identities, not current
    // grant floors. These candidates are only compared with recorded witnesses;
    // they never become automatic-origin admission or replacement history.
    private static bool TryReadInitialChoiceHistory(CharacterWorkspaceId workspaceId,
        WorkspaceDocumentAuxiliaryState history, CharacterCreationSkillsBinding binding,
        out IReadOnlyList<CharacterCreationSkillChoiceOrigin>? origins)
    {
        origins = null;
        if (history.CharacterCreationBootstrapBinding is not { } bootstrap
            || !CharacterCreationBootstrapBindingDigest.IsValid(bootstrap) || bootstrap.WorkspaceId != workspaceId
            || bootstrap.RawCharacterXmlDigest != binding.RawCharacterXmlDigest
            || history.CharacterCreationPrerequisiteDraft is not { } prerequisite
            || prerequisite.WorkspaceId != workspaceId
            || prerequisite.BaseRawCharacterXmlDigest != binding.RawCharacterXmlDigest
            || prerequisite.DraftRevision != binding.PrerequisiteDraftRevision
            || prerequisite.DraftDigest != binding.PrerequisiteDraftDigest
            || prerequisite.AuthorityDigest != binding.PrerequisiteAuthorityDigest
            || prerequisite.DraftDigest != CharacterCreationPrerequisiteDraftIntegrity.ComputeDigest(prerequisite)
            || prerequisite.TalentSelection?.GrantPlan is not { } plan
            || plan.Schema != CharacterCreationPrerequisiteSchemas.TalentGrantPlanV1
            || plan.ActiveSkills is null || plan.SkillGroups is null
            || plan.ActiveSkills.Any(row => row is null) || plan.SkillGroups.Any(row => row is null || row.MemberSkillSourceIds is null)
            || plan.PlanDigest != CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(plan with { PlanDigest = string.Empty }))
            return false;
        origins = plan.ActiveSkills.Select(grant => new CharacterCreationSkillChoiceOrigin(
                CharacterCreationSkillKinds.Active, grant.SourceId, CharacterCreationSkillChoiceOriginKinds.AutomaticGrant,
                grant.SourceId, plan.PlanDigest, CharacterCreationSkillsDigest.Compute(grant)))
            .Concat(plan.SkillGroups.Where(grant => grant.BaseRating > 0).Select(grant => new CharacterCreationSkillChoiceOrigin(
                CharacterCreationSkillChoiceOriginKinds.Group,
                // Same source identity as IsValidGroup; SelectionId is the
                // Priority grant identity and is deliberately not the group ID.
                CharacterCreationSkillsDigest.Compute(new
                {
                    Schema = "chummer.sr5.creation-skill-group-source.v1",
                    Name = grant.CanonicalName,
                    MemberSkillSourceIds = grant.MemberSkillSourceIds.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
                    EffectiveSkillsInputsDigest = grant.SkillsSourceDigest
                }), CharacterCreationSkillChoiceOriginKinds.AutomaticGrant,
                grant.SelectionId, plan.PlanDigest, CharacterCreationSkillsDigest.Compute(grant))))
            .OrderBy(row => row.Kind, StringComparer.Ordinal).ThenBy(row => row.SourceId, StringComparer.Ordinal).ToArray();
        return IsValidChoiceOrigins(origins);
    }
}
