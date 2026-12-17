using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public sealed partial class CharacterCreationAttributesService : ICharacterCreationAttributesService
{
    private static readonly string[] s_NormalAttributeIds =
        ["BOD", "AGI", "REA", "STR", "CHA", "INT", "LOG", "WIL"];

    private static readonly string[] s_SpecialAttributeIds =
        ["EDG", "MAG", "RES", "ESS", "DEP"];

    private readonly IWorkspaceStore _workspaceStore;
    private readonly ICharacterSourceDataResolver _sourceDataResolver;

    public CharacterCreationAttributesService(
        IWorkspaceStore workspaceStore,
        ICharacterSourceDataResolver sourceDataResolver)
    {
        _workspaceStore = workspaceStore ?? throw new ArgumentNullException(nameof(workspaceStore));
        _sourceDataResolver = sourceDataResolver ?? throw new ArgumentNullException(nameof(sourceDataResolver));
    }

    public CharacterCreationFoundationResult<CharacterCreationAttributesState> Load(
        CharacterCreationAttributesLoadRequest request) => Load(request, false);

    internal CharacterCreationFoundationResult<CharacterCreationAttributesState> LoadCurrentObservation3053(
        CharacterCreationAttributesLoadRequest request)
    {
        if (_workspaceStore is not WorkspaceContinuationReadView)
            return Blocked<CharacterCreationAttributesState>(CharacterCreationFoundationOutcomes.Blocked,
                CharacterCreationAttributesBlockers.PersistenceAuthorityRequired);
        return Load(request, true);
    }

    private CharacterCreationFoundationResult<CharacterCreationAttributesState> Load(
        CharacterCreationAttributesLoadRequest request, bool currentObservation)
    {
        using var history = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        ArgumentNullException.ThrowIfNull(request);
        WorkspaceStoreReadResult read = _workspaceStore.Get(request.WorkspaceId);
        return read.Success && read.Value is WorkspaceStoredDocument workspace
            ? BuildState(workspace, currentObservation)
            : Blocked<CharacterCreationAttributesState>(
                read.Outcome == WorkspaceOperationOutcome.Missing
                    ? CharacterCreationFoundationOutcomes.Missing
                    : CharacterCreationFoundationOutcomes.Invalid,
                CharacterCreationAttributesBlockers.WorkspaceUnavailable);
    }

    public CharacterCreationFoundationResult<CharacterCreationAttributesPreview> Preview(
        CharacterCreationAttributesPreviewRequest request)
    {
        using var history = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        ArgumentNullException.ThrowIfNull(request);
        return EvaluatePreview(request).Result;
    }

    public CharacterCreationFoundationResult<CharacterCreationAttributesReceipt> Confirm(
        CharacterCreationAttributesConfirmRequest request)
    {
        using var history = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        ArgumentNullException.ThrowIfNull(request);
        if (!request.ExplicitlyConfirmed)
        {
            return Blocked<CharacterCreationAttributesReceipt>(
                CharacterCreationFoundationOutcomes.Invalid,
                CharacterCreationAttributesBlockers.ExplicitConfirmationRequired);
        }

        PreviewEvaluation evaluation = EvaluatePreview(
            new CharacterCreationAttributesPreviewRequest(request.Binding, request.Allocations)
            {
                PlayerChosenAttributeIds = request.PlayerChosenAttributeIds
            });
        if (evaluation.Result.Value is not CharacterCreationAttributesPreview preview
            || evaluation.Workspace is not WorkspaceStoredDocument workspace
            || evaluation.Draft is not CharacterCreationAttributesDraft draft)
        {
            return new CharacterCreationFoundationResult<CharacterCreationAttributesReceipt>(
                evaluation.Result.Outcome,
                null,
                evaluation.Result.Blockers);
        }
        if (!CharacterCreationPrerequisiteAuthorityDigest.EqualsFixedTime(
                preview.PreviewDigest,
                request.PreviewDigest))
        {
            return Blocked<CharacterCreationAttributesReceipt>(
                CharacterCreationFoundationOutcomes.Conflict,
                CharacterCreationAttributesBlockers.PreviewDigestMismatch);
        }
        if (!preview.CanConfirm || preview.Blockers.Count != 0)
        {
            return new CharacterCreationFoundationResult<CharacterCreationAttributesReceipt>(
                CharacterCreationFoundationOutcomes.Blocked,
                null,
                preview.Blockers);
        }
        if (_workspaceStore is not IWorkspaceAuxiliaryStateAtomicCommitCapability
            {
                SupportsWorkspaceAuxiliaryStateAtomicCommit: true
            } atomicStore)
        {
            return Blocked<CharacterCreationAttributesReceipt>(
                CharacterCreationFoundationOutcomes.Blocked,
                CharacterCreationAttributesBlockers.PersistenceAuthorityRequired);
        }

        if (workspace.Document.AuxiliaryState.CharacterCreationCompletionDrafts is not null)
        {
            // A read projection has no ordinary page history. The real edit
            // advances the actual persisted Attributes draft exactly once.
            long previous = workspace.Document.AuxiliaryState.CharacterCreationAttributesDraft?.DraftRevision ?? 0;
            if (previous == long.MaxValue)
                return Blocked<CharacterCreationAttributesReceipt>(CharacterCreationFoundationOutcomes.Conflict,
                    CharacterCreationAttributesBlockers.DraftConflict);
            draft = draft with { DraftRevision = previous + 1, DraftDigest = string.Empty };
            draft = draft with { DraftDigest = CharacterCreationAttributesDraftIntegrity.ComputeDigest(draft) };
        }
        WorkspaceDocument replacement = workspace.Document with
        {
            State = workspace.Document.State with
            {
                AuxiliaryState = workspace.Document.AuxiliaryState with
                {
                    CharacterCreationAttributesDraft = draft
                }
            }
        };
        WorkspaceStoreMutationResult mutation =
            atomicStore.ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(
                workspace.Id,
                workspace.ContentRevision,
                workspace.Document.AuxiliaryStateDigest,
                replacement);
        if (!mutation.Success || mutation.Entry is not WorkspaceStoreEntry entry)
        {
            return Blocked<CharacterCreationAttributesReceipt>(
                mutation.Outcome == WorkspaceOperationOutcome.Conflict
                    ? CharacterCreationFoundationOutcomes.Conflict
                    : CharacterCreationFoundationOutcomes.Invalid,
                mutation.Outcome == WorkspaceOperationOutcome.Conflict
                    ? CharacterCreationAttributesBlockers.DraftConflict
                    : CharacterCreationAttributesBlockers.PersistenceAuthorityRequired);
        }

        return new CharacterCreationFoundationResult<CharacterCreationAttributesReceipt>(
            CharacterCreationFoundationOutcomes.Success,
            new CharacterCreationAttributesReceipt(
                workspace.Id,
                workspace.ContentRevision,
                entry.ContentRevision,
                entry.SavedRevision,
                draft.DraftRevision,
                draft.DraftDigest,
                draft.NormalPointTotal - draft.NormalPointUsed,
                draft.SpecialPointTotal - draft.SpecialPointUsed,
                draft.CreationKarmaTotal - draft.CreationKarmaUsed,
                CharacterDocumentChanged: false),
            []);
    }

    private PreviewEvaluation EvaluatePreview(CharacterCreationAttributesPreviewRequest request)
    {
        WorkspaceStoreReadResult read = _workspaceStore.Get(request.Binding.WorkspaceId);
        if (!read.Success || read.Value is not WorkspaceStoredDocument workspace)
        {
            return new PreviewEvaluation(
                Blocked<CharacterCreationAttributesPreview>(
                    read.Outcome == WorkspaceOperationOutcome.Missing
                        ? CharacterCreationFoundationOutcomes.Missing
                        : CharacterCreationFoundationOutcomes.Invalid,
                    CharacterCreationAttributesBlockers.WorkspaceUnavailable),
                null,
                null);
        }
        if (workspace.ContentRevision != request.Binding.ContentRevision
            || workspace.SavedRevision != request.Binding.SavedRevision)
        {
            return new PreviewEvaluation(
                Blocked<CharacterCreationAttributesPreview>(
                    CharacterCreationFoundationOutcomes.Conflict,
                    CharacterCreationAttributesBlockers.StaleWorkspaceRevision),
                null,
                null);
        }

        CharacterCreationFoundationResult<CharacterCreationAttributesState> stateResult =
            BuildState(workspace);
        if (stateResult.Value is not CharacterCreationAttributesState state
            || state.PrerequisiteDraft is not CharacterCreationPrerequisiteDraft prerequisite)
        {
            return new PreviewEvaluation(
                new CharacterCreationFoundationResult<CharacterCreationAttributesPreview>(
                    stateResult.Outcome,
                    null,
                    stateResult.Blockers),
                null,
                null);
        }
        string? bindingBlocker = CompareBinding(state.Binding, request.Binding);
        if (bindingBlocker is not null)
        {
            return new PreviewEvaluation(
                Blocked<CharacterCreationAttributesPreview>(
                    CharacterCreationFoundationOutcomes.Conflict,
                    bindingBlocker),
                null,
                null);
        }

        // A later real Skills receipt is bound to this exact Attributes draft.
        // Do not accept an edit that would strand that receipt before full
        // dependent-stage re-admission is implemented.
        if (state.CompositeBaseline is { } composite
            && workspace.Document.AuxiliaryState.CharacterCreationSkillsDraft is { } skills
            && skills.BaseContentRevision >= composite.ContentRevision)
            return new(Blocked<CharacterCreationAttributesPreview>(CharacterCreationFoundationOutcomes.Blocked,
                CharacterCreationCompositeBaselineReader.RebaseRequired), null, null);
        var prepared = EvaluatePreparedState(state, request.Allocations, request.PlayerChosenAttributeIds);
        return new(prepared.Result, workspace, prepared.Draft);
    }

    // Historical rows must still be the result of their recorded allocations.
    // This only recognizes history under the same source-bound prerequisite;
    // it does not replace the current Attributes draft or authorize a write.
    internal bool IsValidHistoricalSnapshot(WorkspaceStoredDocument workspace,
        CharacterCreationAttributesDraft snapshot, long originalContentRevision)
    {
        var loaded = BuildState(workspace);
        if (loaded.Value is not { CanEdit: true, CompositeBaseline: null } state
            || state.Blockers.Count != 0 || state.PrerequisiteDraft is not { } prerequisite
            || snapshot.Allocations is null || snapshot.Allocations.Any(row => row is null)
            || snapshot.Attributes is null || snapshot.Attributes.Any(row => row is null)
            || !CharacterCreationAttributesDraftIntegrity.IsStructurallyValidPending(snapshot,
                workspace.Id, originalContentRevision, state.Binding.RawCharacterXmlDigest, prerequisite))
            return false;
        var evaluated = EvaluatePreparedState(state with { PendingDraft = null },
            snapshot.Allocations, snapshot.PlayerChosenAttributeIds, validatePlayerChoiceChanges: false, validateEditAdmission: false);
        return evaluated.Result.Blockers.Count == 0 && evaluated.Draft is { } expected
            && CharacterCreationAttributesDraftIntegrity.HasSameLogicalPayload(snapshot, expected);
    }

    private static (CharacterCreationFoundationResult<CharacterCreationAttributesPreview> Result,
        CharacterCreationAttributesDraft? Draft) EvaluatePreparedState(
        CharacterCreationAttributesState state,
        IReadOnlyList<CharacterCreationAttributeAllocation> allocations,
        IReadOnlyList<string>? playerChosenAttributeIds,
        bool validatePlayerChoiceChanges = true,
        bool validateEditAdmission = true)
    {
        // Only internal historical validation and exact retained completion skip
        // edit admission. Public numeric probes retain the same lock as live edits.
        if (validateEditAdmission && state.IsAugmentationContextLocked)
            return (Blocked<CharacterCreationAttributesPreview>(CharacterCreationFoundationOutcomes.Blocked,
                CharacterCreationDraftEditBlockers.AugmentationContextLocked), null);
        var blockers = new List<string>(state.Blockers);
        AttributeEvaluation projected = EvaluateAllocations(
            state.PrerequisiteDraft!,
            state.MaxNumberMaxAttributesCreate,
            state.KarmaAttribute,
            allocations,
            blockers,
            state.HouseRules,
            state.SeparateMagicPolicy);
        if (validatePlayerChoiceChanges && state.CompositeBaseline is not null
            && (projected.KarmaBudget.Used != state.CreationKarmaBudget.Used
                || projected.Attributes.Any(row => (row.AttributeId is "CHA" or "INT" or "LOG" or "MAG" or "MAGAdept" or "RES")
                    && row.UnaugmentedCurrent != state.Attributes.Single(old => old.AttributeId == row.AttributeId).UnaugmentedCurrent)))
            blockers.Add(CharacterCreationCompositeBaselineReader.RebaseRequired);
        string[]? chosenIds = NormalizePlayerChoiceIntent(
            state, projected.Attributes, playerChosenAttributeIds, validatePlayerChoiceChanges, blockers);
        CharacterCreationAttributesDraft? draft = null;
        if (blockers.Count == 0)
        {
            draft = BuildDraft(state, projected, chosenIds);
            if (state.PendingDraft is CharacterCreationAttributesDraft current)
            {
                if (current.DraftRevision == long.MaxValue)
                    blockers.Add(CharacterCreationAttributesBlockers.DraftConflict);
                else if (CharacterCreationAttributesDraftIntegrity.HasSameLogicalPayload(current, draft))
                    blockers.Add(CharacterCreationAttributesBlockers.DraftDuplicate);
            }
        }

        string[] normalized = blockers.Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
        var preview = new CharacterCreationAttributesPreview(
            CharacterCreationAttributesSchemas.PreviewV1,
            state.Binding,
            projected.Attributes,
            projected.NormalBudget,
            projected.SpecialBudget,
            projected.KarmaBudget,
            normalized,
            RequiresExplicitConfirmation: true,
            CanConfirm: normalized.Length == 0 && draft is not null,
            PreviewDigest: string.Empty)
        {
            PlayerChosenAttributeIds = chosenIds
        };
        preview = preview with
        {
            PreviewDigest = CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(
                preview with { PreviewDigest = string.Empty })
        };
        return (
            new CharacterCreationFoundationResult<CharacterCreationAttributesPreview>(
                normalized.Length == 0
                    ? CharacterCreationFoundationOutcomes.Success
                    : CharacterCreationFoundationOutcomes.Blocked,
                preview,
                normalized),
            draft);
    }

    private static string[]? NormalizePlayerChoiceIntent(
        CharacterCreationAttributesState state,
        IReadOnlyList<CharacterCreationAttributeProjection> projected,
        IReadOnlyList<string>? requested,
        bool validateChanges,
        List<string> blockers)
    {
        // Missing metadata from an older caller is unknown, not permission to
        // infer untouched defaults. This can only make automatic completion more
        // conservative; it cannot release a previously chosen attribute.
        if (requested is null)
            return null;

        var known = state.Attributes.Select(item => item.AttributeId).ToHashSet(StringComparer.Ordinal);
        var chosen = new HashSet<string>(StringComparer.Ordinal);
        if (requested.Count > known.Count
            || requested.Any(id => string.IsNullOrWhiteSpace(id) || !known.Contains(id) || !chosen.Add(id)))
        {
            blockers.Add(CharacterCreationAttributesBlockers.PlayerChoiceIntentInvalid);
            return null;
        }

        // Dense legacy allocations cannot distinguish omitted and deliberately
        // retained zeros. Do not turn that uncertainty into fresh permission.
        if (state.PendingDraft is { PlayerChosenAttributeIds: null }
            || state.PendingDraft?.PlayerChosenAttributeIds?.Any(id => !chosen.Contains(id)) == true)
            blockers.Add(CharacterCreationAttributesBlockers.PlayerChoiceIntentInvalid);

        if (validateChanges)
        {
            foreach (CharacterCreationAttributeProjection attribute in projected)
            {
                CharacterCreationAttributeProjection? original = state.Attributes
                    .FirstOrDefault(item => item.AttributeId == attribute.AttributeId);
                if (original is not null
                    && (attribute.PriorityPointsSpent != original.PriorityPointsSpent
                        || attribute.KarmaLevels != original.KarmaLevels)
                    && !chosen.Contains(attribute.AttributeId))
                    blockers.Add(CharacterCreationAttributesBlockers.PlayerChoiceIntentInvalid);
            }
        }

        return chosen.OrderBy(id => id, StringComparer.Ordinal).ToArray();
    }

    private CharacterCreationFoundationResult<CharacterCreationAttributesState> BuildState(
        WorkspaceStoredDocument workspace, bool currentObservation = false)
    {
        var blockers = new List<string>();
        if (_workspaceStore is not IWorkspaceAuxiliaryStateAtomicCommitCapability
            {
                SupportsWorkspaceAuxiliaryStateAtomicCommit: true
            })
        {
            blockers.Add(CharacterCreationAttributesBlockers.PersistenceAuthorityRequired);
        }

        string rawDigest = CharacterCreationFoundationDraftLedgerIntegrity
            .ComputeRawCharacterXmlDigest(workspace.Document.Content);
        CharacterCreationPrerequisiteAuthority authority = CharacterCreationPrerequisiteAuthority.Unavailable;
        ICharacterSourceDataContext? sourceContext = _sourceDataResolver.TryCreateContext(workspace.Document.Content);
        bool hasAuthority = sourceContext is not null
                            && sourceContext.TryResolveCreationPrerequisiteAuthority(out authority);
        CharacterCreationPrerequisiteDraft? prerequisite = workspace.Document.AuxiliaryState
            .CharacterCreationPrerequisiteDraft;
        if (!hasAuthority || prerequisite is null)
        {
            blockers.Add(prerequisite is null
                ? CharacterCreationAttributesBlockers.PrerequisiteDraftRequired
                : CharacterCreationAttributesBlockers.AuthorityUnavailable);
        }
        else if (currentObservation
            ? !CharacterCreationPrerequisiteDraftIntegrity.TryEvaluateCurrentPending3053(
                prerequisite, workspace.Id, workspace.ContentRevision, rawDigest, authority, sourceContext!, out _)
            : !CharacterCreationPrerequisiteDraftIntegrity.IsValidPending(
                prerequisite, workspace.Id, workspace.ContentRevision, rawDigest, authority))
        {
            blockers.Add(CharacterCreationAttributesBlockers.PrerequisiteSourceDrift);
            prerequisite = null;
        }

        CharacterCreationAttributeHouseRules? houseRules =
            authority.AlternateMetatypeAttributeKarma == true || authority.ReverseAttributePriorityOrder == true
                ? new(CharacterCreationAttributeHouseRules.SchemaV1,
                    authority.AlternateMetatypeAttributeKarma == true, authority.ReverseAttributePriorityOrder == true)
                : null;
        int maxAtMaximum = authority.MaxNumberMaxAttributesCreate.GetValueOrDefault();
        CharacterCreationMysticAdeptPowerPointPolicy? separateMagicPolicy = null;
        if (prerequisite?.TalentSelection?.Value == "Mystic Adept"
            && sourceContext is not null
            && sourceContext.TryResolveCreationMagicResonanceAuthority(out var magicAuthority)
            && magicAuthority.MysticAdeptPowerPointPolicy?.UsesSeparateMagicAttribute == true)
        {
            if (!CharacterCreationMagicResonanceDraftIntegrity.IsValidAuthority(magicAuthority)
                || magicAuthority.PrerequisiteAuthorityDigest != authority.AuthorityDigest
                || magicAuthority.SettingsProfileId != authority.SettingsProfileId
                || magicAuthority.MysticAdeptPowerPointPolicy is { } policy
                    && (!CharacterCreationMysticAdeptPowerPointRules.IsValidPolicy(policy)
                        || policy.SettingsProfileId != authority.SettingsProfileId))
                blockers.Add(CharacterCreationAttributesBlockers.AuthorityUnavailable);
            else
                separateMagicPolicy = magicAuthority.MysticAdeptPowerPointPolicy;
        }
        if (prerequisite is not null)
        {
            ValidatePrerequisiteAttributeAuthority(prerequisite, authority, blockers);
            if (HasLegacyAttributeState(workspace.Document.Content))
            {
                blockers.Add(CharacterCreationAttributesBlockers.LegacyAttributeStateRequiresImport);
                blockers.Add(CharacterCreationAttributesBlockers.ExceptionalAttributeAuthorityRequired);
            }
        }

        CharacterCreationAttributesDraft? pending = null;
        CharacterCreationAttributesDraft? persisted = workspace.Document.AuxiliaryState
            .CharacterCreationAttributesDraft;
        if (persisted is not null)
        {
            if (prerequisite is null
                || !CharacterCreationAttributesDraftIntegrity.IsStructurallyValidPending(
                    persisted,
                    workspace.Id,
                    workspace.ContentRevision,
                    rawDigest,
                    prerequisite))
            {
                blockers.Add(CharacterCreationAttributesBlockers.DraftInvalid);
            }
            else
            {
                var persistedBlockers = new List<string>();
                AttributeEvaluation reevaluated = EvaluateAllocations(
                    prerequisite,
                    maxAtMaximum,
                    authority.KarmaAttribute.GetValueOrDefault(),
                    persisted.Allocations,
                    persistedBlockers,
                    houseRules,
                    separateMagicPolicy);
                if (persistedBlockers.Count != 0
                    || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(
                        persisted.Attributes,
                        reevaluated.Attributes)
                    || persisted.NormalPointUsed != (int)reevaluated.NormalBudget.Used
                    || persisted.SpecialPointUsed != (int)reevaluated.SpecialBudget.Used
                    || persisted.CreationKarmaUsed != (int)reevaluated.KarmaBudget.Used)
                {
                    blockers.Add(CharacterCreationAttributesBlockers.DraftInvalid);
                }
                else
                {
                    pending = persisted;
                }
            }
        }

        var binding = new CharacterCreationAttributesBinding(
            workspace.Id,
            workspace.ContentRevision,
            workspace.SavedRevision,
            rawDigest,
            workspace.Document.AuxiliaryStateDigest,
            prerequisite?.DraftRevision ?? 0,
            prerequisite?.DraftDigest ?? string.Empty,
            prerequisite?.AuthorityDigest ?? string.Empty);
        AttributeEvaluation currentProjection = prerequisite is null
            ? AttributeEvaluation.Empty
            : EvaluateAllocations(
                prerequisite,
                maxAtMaximum,
                authority.KarmaAttribute.GetValueOrDefault(),
                pending?.Allocations ?? [],
                new List<string>(),
                houseRules,
                separateMagicPolicy);
        string[] normalized = blockers.Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
        var state = new CharacterCreationAttributesState(
            CharacterCreationAttributesSchemas.SnapshotV1,
            binding,
            prerequisite,
            pending,
            currentProjection.Attributes,
            currentProjection.NormalBudget,
            currentProjection.SpecialBudget,
            currentProjection.KarmaBudget,
            maxAtMaximum,
            normalized,
            CanEdit: prerequisite is not null && normalized.Length == 0,
            SnapshotDigest: string.Empty)
        {
            KarmaAttribute = authority.KarmaAttribute.GetValueOrDefault(),
            HouseRules = houseRules,
            SeparateMagicPolicy = separateMagicPolicy
        };
        if (!CharacterCreationCompositeBaselineReader.TryRead(workspace, out var composite))
            return Blocked<CharacterCreationAttributesState>(CharacterCreationFoundationOutcomes.Blocked,
                CharacterCreationCompositeBaselineReader.Invalid);
        if (composite is not null)
        {
            var projected = ProjectCompositeAttributes(state, composite, workspace.Document.AuxiliaryState.CharacterCreationAttributesDraft);
            if (projected is null)
                return Blocked<CharacterCreationAttributesState>(CharacterCreationFoundationOutcomes.Blocked,
                    CharacterCreationCompositeBaselineReader.Invalid);
            state = projected;
        }
        state = state with
        {
            IsAugmentationContextLocked = CharacterCreationAugmentationContextLock.IsLocked(workspace)
        };
        state = state with
        {
            SnapshotDigest = CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(
                state with { SnapshotDigest = string.Empty })
        };
        return new CharacterCreationFoundationResult<CharacterCreationAttributesState>(
            CharacterCreationFoundationOutcomes.Success,
            state,
            normalized);
    }

    private static void ValidatePrerequisiteAttributeAuthority(
        CharacterCreationPrerequisiteDraft prerequisite,
        CharacterCreationPrerequisiteAuthority authority,
        ICollection<string> blockers)
    {
        CharacterCreationPriorityHeritageSelection? heritage = prerequisite.HeritageSelection;
        CharacterCreationPriorityTalentSelection? talent = prerequisite.TalentSelection;
        if (heritage is null
            || !CharacterCreationHeritageGraph832.HasValidIdentity(heritage.Kind, heritage.MetatypeSourceId,
                heritage.MetavariantSourceId, heritage.MetatypeName, heritage.MetavariantName)
            || !CharacterCreationPriorityRacialQualities.MatchesVariantGrantContext(heritage.RacialGrantMetatype,
                heritage.MetatypeSourceId, heritage.MetavariantSourceId, heritage.MetatypeName, heritage.MetavariantName)
            || (heritage.RacialQualitySources is null
                ? heritage.MetatypeName != "Human" || heritage.MetavariantSourceId is not null
                : !CharacterCreationPriorityRacialQualities.TryProject(heritage.RacialQualitySources,
                    prerequisite.DraftDigest, out _, heritage.RacialGrantMetatype))
            || heritage.Attributes.Count != 13
            || !heritage.Attributes.Select(item => item.AttributeId)
                .SequenceEqual(s_NormalAttributeIds.Concat(s_SpecialAttributeIds), StringComparer.Ordinal)
            || heritage.Attributes.Any(item => item.Minimum < 0
                                                || item.Minimum > item.Maximum
                                                || item.Maximum > item.AugmentedMaximum)
            || !Guid.TryParseExact(heritage.MetatypeSourceId, "D", out Guid sourceId)
            || sourceId == Guid.Empty
            || !CharacterCreationPrerequisiteAuthorityDigest.IsCanonical(heritage.MetatypeSourceNodeDigest))
        {
            blockers.Add(CharacterCreationAttributesBlockers.MetatypeAuthorityIncomplete);
        }
        if (!HasSupportedSpecialAttributeAuthority(talent))
        {
            blockers.Add(CharacterCreationAttributesBlockers.SpecialAttributeAuthorityIncomplete);
        }
        if (authority.MaxNumberMaxAttributesCreate is null
            || authority.KarmaAttribute is null)
        {
            blockers.Add(CharacterCreationAttributesBlockers.AuthorityUnavailable);
        }
        if (authority.AlternateMetatypeAttributeKarma is null
            || authority.ReverseAttributePriorityOrder is null)
        {
            blockers.Add(CharacterCreationAttributesBlockers.AuthorityUnavailable);
        }
    }

    private static bool HasSupportedSpecialAttributeAuthority(CharacterCreationPriorityTalentSelection? talent)
    {
        if (talent is null || talent.Depth is not null || talent.GrantedQualities is null)
            return false;
        if (talent.Value == "Mundane")
            return talent.Magic is null && talent.Resonance is null && talent.GrantedQualities.Count == 0;

        // The prerequisite is independently revalidated against the active source
        // authority before this check. Extra quality effects need their own attribute
        // authority; a familiar talent label must not silently enable unknown effects.
        if (talent.GrantedQualities.Count != 1 || talent.GrantedQualities[0] != talent.Value)
            return false;
        return talent.Value switch
        {
            "Adept" or "Magician" or "Mystic Adept" or "Aspected Magician" =>
                talent.Magic > 0 && talent.Resonance is null,
            "Technomancer" => talent.Resonance > 0 && talent.Magic is null,
            _ => false
        };
    }

    private static AttributeEvaluation EvaluateAllocations(
        CharacterCreationPrerequisiteDraft prerequisite,
        int maxAtMaximum,
        int karmaAttribute,
        IReadOnlyList<CharacterCreationAttributeAllocation>? requested,
        ICollection<string> blockers,
        CharacterCreationAttributeHouseRules? houseRules,
        CharacterCreationMysticAdeptPowerPointPolicy? separateMagicPolicy = null)
    {
        if (houseRules is { IsValid: false })
            blockers.Add(CharacterCreationAttributesBlockers.AuthorityUnavailable);
        bool separateMagic = separateMagicPolicy is not null;
        if (separateMagic && (!CharacterCreationMysticAdeptPowerPointRules.IsValidPolicy(separateMagicPolicy)
            || !separateMagicPolicy!.UsesSeparateMagicAttribute
            || prerequisite.TalentSelection?.Value != "Mystic Adept"))
            blockers.Add(CharacterCreationAttributesBlockers.AuthorityUnavailable);
        requested ??= [];
        var allocationMap = new Dictionary<string, CharacterCreationAttributeAllocation>(StringComparer.Ordinal);
        foreach (CharacterCreationAttributeAllocation? allocation in requested)
        {
            if (allocation is null
                || !s_NormalAttributeIds.Concat(s_SpecialAttributeIds).Contains(
                    allocation.AttributeId,
                    StringComparer.Ordinal) && !(separateMagic && allocation.AttributeId == "MAGAdept")
                || allocation.PriorityPoints < 0
                || allocation.KarmaLevels < 0)
            {
                blockers.Add(CharacterCreationAttributesBlockers.AllocationInvalid);
                continue;
            }
            if (!allocationMap.TryAdd(allocation.AttributeId, allocation))
                blockers.Add(CharacterCreationAttributesBlockers.AllocationDuplicate);
        }

        CharacterCreationPriorityHeritageSelection heritage = prerequisite.HeritageSelection!;
        CharacterCreationPriorityTalentSelection? talent = prerequisite.TalentSelection;
        bool supportedTalent = HasSupportedSpecialAttributeAuthority(talent);
        var projections = new List<CharacterCreationAttributeProjection>();
        int normalUsed = 0;
        int specialUsed = 0;
        int karmaUsed = prerequisite.CreationKarmaUsed;
        // AttributeSection.Create assigns MAGAdept the metatype's magmin/max/aug.
        // SelectMetatypePriority replaces only MAG with the talent grant.
        var ranges = heritage.Attributes.AsEnumerable();
        if (separateMagic)
        {
            var magicRanges = heritage.Attributes.Where(row => row.AttributeId == "MAG").Take(2).ToArray();
            if (magicRanges.Length != 1)
                blockers.Add(CharacterCreationAttributesBlockers.MetatypeAuthorityIncomplete);
            else
                ranges = ranges.Append(magicRanges[0] with { AttributeId = "MAGAdept" });
        }
        foreach (CharacterCreationMetatypeAttributeProjection range in ranges)
        {
            bool normal = s_NormalAttributeIds.Contains(range.AttributeId, StringComparer.Ordinal);
            bool edge = string.Equals(range.AttributeId, "EDG", StringComparison.Ordinal);
            bool essence = string.Equals(range.AttributeId, "ESS", StringComparison.Ordinal);
            bool magic = range.AttributeId == "MAG" && supportedTalent && talent!.Magic > 0;
            bool magicAdept = range.AttributeId == "MAGAdept" && separateMagic && supportedTalent;
            bool resonance = range.AttributeId == "RES" && supportedTalent && talent!.Resonance > 0;
            bool awakened = magic || resonance;
            bool enabled = normal || edge || awakened || magicAdept;
            string category = normal
                ? CharacterCreationAttributeCategories.Normal
                : CharacterCreationAttributeCategories.Special;
            CharacterCreationAttributeAllocation allocation = allocationMap.TryGetValue(
                range.AttributeId,
                out CharacterCreationAttributeAllocation? selected)
                ? selected
                : new CharacterCreationAttributeAllocation(range.AttributeId, 0, 0);
            if (!enabled && (allocation.PriorityPoints != 0 || allocation.KarmaLevels != 0))
                blockers.Add(CharacterCreationAttributesBlockers.AttributeDisabled);

            // Chummer5a SelectMetatypePriority assigns the source talent rating as
            // the starting minimum, not a paid allocation or an addition to magmin.
            // Supported priority rows have no maxmagic/maxresonance override (the
            // source projector rejects those). Their special cap is max(racial cap,
            // grant), with that same cap used for the augmented special attribute.
            int minimum = magic ? talent!.Magic!.Value
                : resonance ? talent!.Resonance!.Value
                : enabled || essence ? range.Minimum : 0;
            int maximum = awakened ? Math.Max(range.Maximum, minimum)
                : enabled || essence ? range.Maximum : 0;
            int augmentedMaximum = awakened ? maximum
                : enabled || essence ? range.AugmentedMaximum : 0;
            int current = essence ? maximum : minimum;
            int karmaCost = 0;
            if (enabled)
            {
                if (!CharacterCreationAttributeCostRules.TryCalculateAllocation(
                        minimum, allocation.PriorityPoints, allocation.KarmaLevels, karmaAttribute,
                        houseRules?.AlternateMetatypeAttributeKarma == true,
                        houseRules?.ReverseAttributePriorityOrder == true, out current, out karmaCost))
                    blockers.Add(CharacterCreationAttributesBlockers.AllocationInvalid);
            }
            if (current > maximum)
                blockers.Add(CharacterCreationAttributesBlockers.AllocationInvalid);
            try
            {
                if (normal)
                    normalUsed = checked(normalUsed + allocation.PriorityPoints);
                else if (enabled)
                    specialUsed = checked(specialUsed + allocation.PriorityPoints);
                karmaUsed = checked(karmaUsed + karmaCost);
            }
            catch (OverflowException)
            {
                blockers.Add(CharacterCreationAttributesBlockers.AllocationInvalid);
            }

            string[] disableReasons = enabled
                ? []
                : string.Equals(range.AttributeId, "ESS", StringComparison.Ordinal)
                    ? [CharacterCreationAttributesBlockers.EssenceNotSpendable]
                    : [CharacterCreationAttributesBlockers.SpecialAttributeNotEnabled];
            projections.Add(new CharacterCreationAttributeProjection(
                range.AttributeId,
                category,
                minimum,
                maximum,
                augmentedMaximum,
                Math.Max(0, current),
                allocation.PriorityPoints,
                allocation.KarmaLevels,
                allocation.PriorityPoints,
                Math.Max(0, karmaCost),
                enabled,
                disableReasons,
                heritage.SourceAnchorIds
                    .Concat([$"metatypes.xml#metatype:{heritage.MetatypeSourceId}:attribute:{(magicAdept ? "MAG" : range.AttributeId)}"])
                    .Concat(awakened ? talent!.SourceAnchorIds : [])
                    .Concat(magicAdept ? separateMagicPolicy!.SourceAnchorIds : [])
                    .Concat(houseRules is null ? [] : prerequisite.SourceAnchorIds)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray()));
        }

        if (normalUsed > prerequisite.EffectiveNormalAttributePoints)
            blockers.Add(CharacterCreationAttributesBlockers.NormalPointsExceeded);
        if (specialUsed > prerequisite.TotalSpecialAttributePoints)
            blockers.Add(CharacterCreationAttributesBlockers.SpecialPointsExceeded);
        if (karmaUsed > prerequisite.CreationKarmaTotal)
            blockers.Add(CharacterCreationAttributesBlockers.GlobalKarmaExceeded);
        int atMaximum = projections.Count(item =>
            item.Category == CharacterCreationAttributeCategories.Normal
            && item.Maximum > 0
            && item.Current == item.Maximum);
        if (atMaximum > maxAtMaximum)
            blockers.Add(CharacterCreationAttributesBlockers.MaximumAttributeCountExceeded);

        return new AttributeEvaluation(
            projections.ToArray(),
            Budget("normal-attribute-points", "Normal Attribute Points", prerequisite.EffectiveNormalAttributePoints, normalUsed, "points", CharacterCreationAttributesBlockers.NormalPointsExceeded),
            Budget("special-attribute-points", "Special Attribute Points", prerequisite.TotalSpecialAttributePoints, specialUsed, "points", CharacterCreationAttributesBlockers.SpecialPointsExceeded),
            Budget(CharacterCreationBudgetIds.Karma, "Creation Karma", prerequisite.CreationKarmaTotal, karmaUsed, "karma", CharacterCreationAttributesBlockers.GlobalKarmaExceeded));
    }

    private static CharacterCreationBudgetState Budget(
        string id,
        string label,
        int total,
        int used,
        string unit,
        string overageBlocker)
    {
        bool valid = total >= 0 && used >= 0 && used <= total;
        return new CharacterCreationBudgetState(
            id,
            label,
            Math.Max(0, total),
            Math.Max(0, used),
            valid ? total - used : 0,
            valid,
            valid ? [] : [overageBlocker],
            unit);
    }

    private static CharacterCreationAttributesDraft BuildDraft(
        CharacterCreationAttributesState state,
        AttributeEvaluation evaluation,
        string[]? playerChosenAttributeIds)
    {
        CharacterCreationPrerequisiteDraft prerequisite = state.PrerequisiteDraft!;
        CharacterCreationAttributesDraft? current = state.PendingDraft;
        long nextRevision = current is null
            ? 1
            : current.DraftRevision == long.MaxValue
                ? long.MaxValue
                : current.DraftRevision + 1;
        CharacterCreationPriorityHeritageSelection heritage = prerequisite.HeritageSelection!;
        var draft = new CharacterCreationAttributesDraft(
            CharacterCreationAttributesSchemas.DraftV1,
            state.Binding.WorkspaceId,
            nextRevision,
            state.Binding.ContentRevision,
            state.Binding.RawCharacterXmlDigest,
            prerequisite.DraftRevision,
            prerequisite.DraftDigest,
            prerequisite.AuthorityDigest,
            heritage.MetatypeSourceId,
            heritage.MetatypeSourceNodeDigest,
            heritage.HalvesNormalAttributePoints,
            (int)evaluation.NormalBudget.Total,
            (int)evaluation.NormalBudget.Used,
            (int)evaluation.SpecialBudget.Total,
            (int)evaluation.SpecialBudget.Used,
            (int)evaluation.KarmaBudget.Total,
            (int)evaluation.KarmaBudget.Used,
            evaluation.Attributes.Select(item => new CharacterCreationAttributeAllocation(
                item.AttributeId,
                item.PriorityPointsSpent,
                item.KarmaLevels)).ToArray(),
            evaluation.Attributes,
            prerequisite.SourceAnchorIds
                .Concat(heritage.SourceAnchorIds)
                .Concat(state.SeparateMagicPolicy?.SourceAnchorIds ?? [])
                .Concat(prerequisite.TalentSelection?.Magic > 0 || prerequisite.TalentSelection?.Resonance > 0
                    ? prerequisite.TalentSelection.SourceAnchorIds : [])
                .Distinct(StringComparer.Ordinal)
                .ToArray(),
            CharacterEffectsApplied: false,
            DraftDigest: string.Empty)
        {
            PlayerChosenAttributeIds = playerChosenAttributeIds
        };
        return draft with { DraftDigest = CharacterCreationAttributesDraftIntegrity.ComputeDigest(draft) };
    }

    private static string? CompareBinding(
        CharacterCreationAttributesBinding current,
        CharacterCreationAttributesBinding requested)
    {
        if (current.WorkspaceId != requested.WorkspaceId
            || current.ContentRevision != requested.ContentRevision
            || current.SavedRevision != requested.SavedRevision)
            return CharacterCreationAttributesBlockers.StaleWorkspaceRevision;
        if (!CharacterCreationPrerequisiteAuthorityDigest.EqualsFixedTime(
                current.RawCharacterXmlDigest,
                requested.RawCharacterXmlDigest))
            return CharacterCreationAttributesBlockers.StaleRawCharacterXmlDigest;
        if (!CharacterCreationPrerequisiteAuthorityDigest.EqualsFixedTime(
                current.AuxiliaryStateDigest,
                requested.AuxiliaryStateDigest))
            return CharacterCreationAttributesBlockers.DraftConflict;
        if (current.PrerequisiteDraftRevision != requested.PrerequisiteDraftRevision
            || !CharacterCreationPrerequisiteAuthorityDigest.EqualsFixedTime(
                current.PrerequisiteDraftDigest,
                requested.PrerequisiteDraftDigest)
            || !CharacterCreationPrerequisiteAuthorityDigest.EqualsFixedTime(
                current.PrerequisiteAuthorityDigest,
                requested.PrerequisiteAuthorityDigest))
            return CharacterCreationAttributesBlockers.PrerequisiteSourceDrift;
        return null;
    }

    private static bool HasLegacyAttributeState(string xml)
    {
        try
        {
            XElement? root = XDocument.Parse(xml, LoadOptions.None).Root;
            if (root is null || !string.Equals(root.Name.LocalName, "character", StringComparison.Ordinal))
                return true;
            return root.Elements("attributes").Any(element => element.HasElements)
                   || root.Elements("qualities").Any(element => element.HasElements)
                   || root.Elements("improvements").Any(element => element.HasElements);
        }
        catch (XmlException)
        {
            return true;
        }
    }

    private static CharacterCreationFoundationResult<T> Blocked<T>(
        string outcome,
        params string[] blockers)
        where T : class => new(outcome, null, blockers);

    private sealed record PreviewEvaluation(
        CharacterCreationFoundationResult<CharacterCreationAttributesPreview> Result,
        WorkspaceStoredDocument? Workspace,
        CharacterCreationAttributesDraft? Draft);

    private sealed record AttributeEvaluation(
        IReadOnlyList<CharacterCreationAttributeProjection> Attributes,
        CharacterCreationBudgetState NormalBudget,
        CharacterCreationBudgetState SpecialBudget,
        CharacterCreationBudgetState KarmaBudget)
    {
        public static AttributeEvaluation Empty { get; } = new(
            [],
            Budget("normal-attribute-points", "Normal Attribute Points", 0, 0, "points", CharacterCreationAttributesBlockers.NormalPointsExceeded),
            Budget("special-attribute-points", "Special Attribute Points", 0, 0, "points", CharacterCreationAttributesBlockers.SpecialPointsExceeded),
            Budget(CharacterCreationBudgetIds.Karma, "Creation Karma", 0, 0, "karma", CharacterCreationAttributesBlockers.GlobalKarmaExceeded));
    }
}
