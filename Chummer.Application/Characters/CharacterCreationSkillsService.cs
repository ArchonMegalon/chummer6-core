using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public sealed partial class CharacterCreationSkillsService : ICharacterCreationSkillsService, ICharacterCreationSkillsReReviewService
{
    private readonly IWorkspaceStore _store;
    private readonly ICharacterSourceDataResolver _resolver;

    public CharacterCreationSkillsService(IWorkspaceStore store, ICharacterSourceDataResolver resolver)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
    }

    public CharacterCreationFoundationResult<CharacterCreationSkillsState> Load(
        CharacterCreationSkillsLoadRequest request)
    {
        using var history = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        ArgumentNullException.ThrowIfNull(request);
        WorkspaceStoreReadResult read = _store.Get(request.WorkspaceId);
        return read.Success && read.Value is { } workspace
            ? BuildState(workspace)
            : Blocked<CharacterCreationSkillsState>(
                read.Outcome == WorkspaceOperationOutcome.Missing
                    ? CharacterCreationFoundationOutcomes.Missing
                    : CharacterCreationFoundationOutcomes.Invalid,
                CharacterCreationSkillsBlockers.WorkspaceUnavailable);
    }

    internal CharacterCreationFoundationResult<CharacterCreationSkillsState> LoadForContinuation(
        CharacterCreationSkillsLoadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        WorkspaceStoreReadResult read = _store.Get(request.WorkspaceId);
        return read.Success && read.Value is { } workspace
            ? BuildState(workspace, out _, forContinuation: true)
            : Blocked<CharacterCreationSkillsState>(
                read.Outcome == WorkspaceOperationOutcome.Missing
                    ? CharacterCreationFoundationOutcomes.Missing
                    : CharacterCreationFoundationOutcomes.Invalid,
                CharacterCreationSkillsBlockers.WorkspaceUnavailable);
    }

    public CharacterCreationFoundationResult<CharacterCreationSkillsPreview> Preview(
        CharacterCreationSkillsPreviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Evaluate(request).Result;
    }

    public CharacterCreationFoundationResult<CharacterCreationSkillsReceipt> Confirm(
        CharacterCreationSkillsConfirmRequest request)
        => ConfirmCore(request, null);

    private CharacterCreationFoundationResult<CharacterCreationSkillsReceipt> ConfirmCore(
        CharacterCreationSkillsConfirmRequest request,
        CharacterCreationSkillsReReviewBinding? reReview)
    {
        using var historyValidation = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        ArgumentNullException.ThrowIfNull(request);
        if (!request.ExplicitlyConfirmed)
            return Blocked<CharacterCreationSkillsReceipt>(CharacterCreationFoundationOutcomes.Invalid,
                CharacterCreationSkillsBlockers.ExplicitConfirmationRequired);
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey)
            || request.IdempotencyKey.Length > 200
            || !string.Equals(request.IdempotencyKey, request.IdempotencyKey.Trim(), StringComparison.Ordinal))
            return Blocked<CharacterCreationSkillsReceipt>(CharacterCreationFoundationOutcomes.Invalid,
                CharacterCreationSkillsBlockers.IdempotencyKeyInvalid);

        // Freeze the actual submitted choices before any grant normalization or
        // command hashing. No normalized projection or caller origin flag is used.
        request = request with
        {
            Allocations = (request.Allocations ?? []).ToArray(),
            GroupAllocations = (request.GroupAllocations ?? []).ToArray()
        };
        WorkspaceStoreReadResult initial = _store.Get(request.Binding.WorkspaceId);
        if (!initial.Success || initial.Value is not { } currentWorkspace)
            return Blocked<CharacterCreationSkillsReceipt>(CharacterCreationFoundationOutcomes.Missing,
                CharacterCreationSkillsBlockers.WorkspaceUnavailable);

        string keyDigest = CharacterCreationSkillsDigest.ComputeUtf8(request.IdempotencyKey);
        string commandDigest = reReview is null ? ComputeCommandDigest(request)
            : CharacterCreationSkillsDigest.Compute(new
            {
                Schema = CharacterCreationSkillsReReviewSchemas.CommandV1,
                ReReview = reReview,
                CommandDigest = ComputeCommandDigest(request),
                ExplicitlyReviewedChanges = true
            });
        bool historyValid = CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(
            currentWorkspace, out var history, out long historyRevision);
        if (!historyValid)
            return Blocked<CharacterCreationSkillsReceipt>(CharacterCreationFoundationOutcomes.Invalid,
                CharacterCreationSkillsBlockers.ReceiptLedgerInvalid);
        IReadOnlyList<CharacterCreationSkillsReceipt>? ledger = history.CharacterCreationSkillsReceipts;
        if (!CharacterCreationSkillsDraftIntegrity.IsValidReceiptLedger(
                ledger,
                currentWorkspace.Id,
                historyRevision))
            return Blocked<CharacterCreationSkillsReceipt>(CharacterCreationFoundationOutcomes.Invalid,
                CharacterCreationSkillsBlockers.ReceiptLedgerInvalid);
        CharacterCreationSkillsReceipt? replay = ledger?.SingleOrDefault(receipt =>
            CharacterCreationSkillsDigest.EqualsFixedTime(receipt.IdempotencyKeyDigest, keyDigest));
        if (replay is not null)
        {
            if (!IsValidChoiceReplayHistory(currentWorkspace, history, historyRevision))
                return Blocked<CharacterCreationSkillsReceipt>(CharacterCreationFoundationOutcomes.Invalid,
                    CharacterCreationSkillsBlockers.ReceiptLedgerInvalid);
            return currentWorkspace.CanReplayReceipt(replay.ContentRevision)
                && CharacterCreationSkillsDigest.EqualsFixedTime(replay.CommandDigest, commandDigest)
                ? new(CharacterCreationFoundationOutcomes.Success, replay, [])
                : Blocked<CharacterCreationSkillsReceipt>(CharacterCreationFoundationOutcomes.Conflict,
                    CharacterCreationSkillsBlockers.IdempotencyConflict);
        }

        PreviewEvaluation evaluation = Evaluate(new CharacterCreationSkillsPreviewRequest(
            request.Binding,
            request.Allocations,
            request.GroupAllocations), reReview);
        if (evaluation.Result.Value is not { } preview
            || evaluation.Workspace is not { } workspace
            || evaluation.Draft is not { } draft)
            return new(evaluation.Result.Outcome, null, evaluation.Result.Blockers);
        string expectedPreviewDigest = reReview is null ? preview.PreviewDigest
            : BuildReReviewPreview(reReview, workspace.Document.AuxiliaryState.CharacterCreationSkillsDraft!, preview).PreviewDigest;
        if (!CharacterCreationSkillsDigest.EqualsFixedTime(expectedPreviewDigest, request.PreviewDigest))
            return Blocked<CharacterCreationSkillsReceipt>(CharacterCreationFoundationOutcomes.Conflict,
                CharacterCreationSkillsBlockers.PreviewDigestMismatch);
        if (!preview.CanConfirm || preview.Blockers.Count != 0)
            return new(CharacterCreationFoundationOutcomes.Blocked, null, preview.Blockers);
        if (_store is not IWorkspaceAuxiliaryStateAtomicCommitCapability
            { SupportsWorkspaceAuxiliaryStateAtomicCommit: true } atomic)
            return Blocked<CharacterCreationSkillsReceipt>(CharacterCreationFoundationOutcomes.Blocked,
                CharacterCreationSkillsBlockers.PersistenceAuthorityRequired);

        draft = draft with
        {
            ChoiceOrigins = reReview is null ? evaluation.Draft.ChoiceOrigins : null,
            LastIdempotencyKeyDigest = keyDigest,
            LastPreviewDigest = expectedPreviewDigest,
            LastCommandDigest = commandDigest,
            DraftDigest = string.Empty
        };
        draft = draft with { DraftDigest = CharacterCreationSkillsDraftIntegrity.ComputeDigest(draft) };
        long nextContent;
        try { nextContent = checked(workspace.ContentRevision + 1); }
        catch (OverflowException)
        {
            return Blocked<CharacterCreationSkillsReceipt>(CharacterCreationFoundationOutcomes.Conflict,
                CharacterCreationSkillsBlockers.DraftConflict);
        }
        var receipt = new CharacterCreationSkillsReceipt(
            CharacterCreationSkillsSchemas.ReceiptV1,
            workspace.Id,
            workspace.ContentRevision,
            nextContent,
            nextContent,
            draft.DraftRevision,
            draft.DraftDigest,
            expectedPreviewDigest,
            keyDigest,
            commandDigest,
            ledger is { Count: > 0 }
                ? ledger[^1].ReceiptDigest
                : CharacterCreationSkillsDigest.ReceiptLedgerRootDigest,
            draft.SkillsAuthorityDigest,
            draft.RuntimeDigest,
            (int)preview.ActiveSkillPointBudget.Remaining,
            (int)preview.SkillGroupPointBudget.Remaining,
            (int)preview.KnowledgeSkillPointBudget.Remaining,
            preview.KnowledgePointOverflowToActive,
            CharacterDocumentChanged: false,
            ReceiptDigest: string.Empty)
        {
            AttributesSnapshot = evaluation.AttributesSnapshot,
            ChoiceCommand = reReview is null && draft.ChoiceOrigins is { } origins
                ? new(request.Binding,
                    (request.Allocations ?? []).OrderBy(row => row.Kind, StringComparer.Ordinal)
                        .ThenBy(row => row.SourceSkillId, StringComparer.Ordinal).ToArray(),
                    (request.GroupAllocations ?? []).OrderBy(row => row.GroupId, StringComparer.Ordinal).ToArray(),
                    origins, CurrentCompositeDigest(workspace, request.Binding.ContentRevision)) : null
        };
        receipt = receipt with { ReceiptDigest = CharacterCreationSkillsDigest.ComputeReceipt(receipt) };
        CharacterCreationSkillsReceipt[] replacementLedger = [.. ledger ?? [], receipt];
        WorkspaceDocument replacement = workspace.Document with
        {
            State = workspace.Document.State with
            {
                AuxiliaryState = workspace.Document.AuxiliaryState with
                {
                    CharacterCreationSkillsDraft = draft,
                    CharacterCreationSkillsReceipts = replacementLedger
                }
            }
        };
        WorkspaceStoreMutationResult mutation = atomic.ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(
            workspace.Id,
            workspace.ContentRevision,
            workspace.Document.AuxiliaryStateDigest,
            replacement);
        if (!mutation.Success || mutation.Entry is not { } entry)
        {
            if (mutation.Outcome == WorkspaceOperationOutcome.Conflict)
            {
                WorkspaceStoreReadResult racedRead = _store.Get(workspace.Id);
                IReadOnlyList<CharacterCreationSkillsReceipt>? racedLedger = racedRead.Value?.Document
                    .AuxiliaryState.CharacterCreationSkillsReceipts;
                if (racedRead.Success
                    && racedRead.Value is { } racedWorkspace
                    && CharacterCreationSkillsDraftIntegrity.IsValidReceiptLedger(
                        racedLedger,
                        racedWorkspace.Id,
                        racedWorkspace.ContentRevision))
                {
                    CharacterCreationSkillsReceipt? racedReplay = racedLedger?.SingleOrDefault(candidate =>
                        CharacterCreationSkillsDigest.EqualsFixedTime(candidate.IdempotencyKeyDigest, keyDigest));
                    if (racedReplay is not null)
                    {
                        if (!IsValidChoiceReplayHistory(racedWorkspace,
                                racedWorkspace.Document.AuxiliaryState, racedWorkspace.ContentRevision))
                            return Blocked<CharacterCreationSkillsReceipt>(CharacterCreationFoundationOutcomes.Invalid,
                                CharacterCreationSkillsBlockers.ReceiptLedgerInvalid);
                        return racedWorkspace.CanReplayReceipt(racedReplay.ContentRevision)
                            && CharacterCreationSkillsDigest.EqualsFixedTime(
                                racedReplay.CommandDigest,
                                commandDigest)
                            ? new(CharacterCreationFoundationOutcomes.Success, racedReplay, [])
                            : Blocked<CharacterCreationSkillsReceipt>(
                                CharacterCreationFoundationOutcomes.Conflict,
                                CharacterCreationSkillsBlockers.IdempotencyConflict);
                    }
                }
            }
            return Blocked<CharacterCreationSkillsReceipt>(
                mutation.Outcome == WorkspaceOperationOutcome.Conflict
                    ? CharacterCreationFoundationOutcomes.Conflict
                    : CharacterCreationFoundationOutcomes.Invalid,
                mutation.Outcome == WorkspaceOperationOutcome.Conflict
                    ? CharacterCreationSkillsBlockers.DraftConflict
                    : CharacterCreationSkillsBlockers.PersistenceAuthorityRequired);
        }
        if (entry.ContentRevision != receipt.ContentRevision || entry.SavedRevision != receipt.SavedRevision)
            return Blocked<CharacterCreationSkillsReceipt>(CharacterCreationFoundationOutcomes.Invalid,
                CharacterCreationSkillsBlockers.PersistenceAuthorityRequired);
        return new(CharacterCreationFoundationOutcomes.Success, receipt, []);
    }

    private PreviewEvaluation Evaluate(CharacterCreationSkillsPreviewRequest request,
        CharacterCreationSkillsReReviewBinding? reReview = null)
    {
        using var history = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        WorkspaceStoreReadResult read = _store.Get(request.Binding.WorkspaceId);
        if (!read.Success || read.Value is not { } workspace)
            return new(Blocked<CharacterCreationSkillsPreview>(CharacterCreationFoundationOutcomes.Missing,
                CharacterCreationSkillsBlockers.WorkspaceUnavailable), null, null);
        if (workspace.ContentRevision != request.Binding.ContentRevision
            || workspace.SavedRevision != request.Binding.SavedRevision)
            return new(Blocked<CharacterCreationSkillsPreview>(CharacterCreationFoundationOutcomes.Conflict,
                CharacterCreationSkillsBlockers.StaleWorkspaceRevision), null, null);
        CharacterCreationFoundationResult<CharacterCreationSkillsState> stateResult = BuildState(workspace, out var catalogAuthority);
        if (stateResult.Value is not { } state
            || state.PrerequisiteDraft is not { } prerequisite
            || state.AttributesDraft is not { } attributes)
            return new(new(
                stateResult.Outcome == CharacterCreationFoundationOutcomes.Success
                    ? CharacterCreationFoundationOutcomes.Blocked
                    : stateResult.Outcome,
                null,
                stateResult.Blockers), null, null);
        string? mismatch = CompareBinding(state.Binding, request.Binding);
        if (mismatch is not null)
            return new(Blocked<CharacterCreationSkillsPreview>(CharacterCreationFoundationOutcomes.Conflict, mismatch), null, null);

        var blockers = new List<string>(state.Blockers);
        if (reReview is not null)
        {
            if (!TryPrepareReReview(workspace, state, catalogAuthority, out var currentReview)
                || !CharacterCreationSkillsDigest.EqualsFixedTime(
                    CharacterCreationSkillsDigest.Compute(reReview), CharacterCreationSkillsDigest.Compute(currentReview)))
                return new(Blocked<CharacterCreationSkillsPreview>(CharacterCreationFoundationOutcomes.Conflict,
                    CharacterCreationSkillsReReviewSchemas.Stale), null, null);
            blockers.RemoveAll(item => item is CharacterCreationSkillsBlockers.DraftInvalid
                or CharacterCreationSkillsBlockers.TalentAccessRequired);
        }
        var prepared = EvaluatePreparedState(state, request, blockers,
            workspace.Document.AuxiliaryState.CharacterCreationSkillsDraft);
        return new(prepared.Result, workspace, prepared.Draft)
        {
            // Composite history already retains/replays its actual baseline. The
            // ordinary default-expression legacy recognizer needs no new evidence.
            AttributesSnapshot = state.CompositeInputs is null
                && state.Authority.KnowledgePointsExpression != CharacterCreationStandardPrioritySkillsRules.KnowledgePointsExpression
                ? attributes : null
        };
    }

    private static (CharacterCreationFoundationResult<CharacterCreationSkillsPreview> Result,
        CharacterCreationSkillsDraft? Draft) EvaluatePreparedState(CharacterCreationSkillsState state,
        CharacterCreationSkillsPreviewRequest request, List<string> blockers,
        CharacterCreationSkillsDraft? persistedDraft = null)
    {
        if (state.IsAugmentationContextLocked)
            return (Blocked<CharacterCreationSkillsPreview>(CharacterCreationFoundationOutcomes.Blocked,
                CharacterCreationDraftEditBlockers.AugmentationContextLocked), null);
        // Keep the pre-normalization command separate from the evaluated display
        // rows throughout preview, draft construction and confirmation.
        request = request with
        {
            Allocations = (request.Allocations ?? []).ToArray(),
            GroupAllocations = (request.GroupAllocations ?? []).ToArray()
        };
        if (state.CompositeInputs is not null)
            return EvaluateCompositeSkills(state, request, blockers, persistedDraft);
        SkillEvaluation projected = EvaluateAllocations(
            state.Authority,
            state.PrerequisiteDraft,
            state.SelectedActiveSkillPoints,
            state.SelectedSkillGroupPoints,
            state.AttributesDraft?.Attributes ?? [],
            state.MovementCapability,
            request.Allocations,
            request.GroupAllocations,
            blockers);
        CharacterCreationSkillsDraft? draft = blockers.Count == 0
            ? BuildDraft(state, projected, persistedDraft, request)
            : null;
        if (draft is not null && state.PendingDraft is { } current)
        {
            if (current.DraftRevision == long.MaxValue)
                blockers.Add(CharacterCreationSkillsBlockers.DraftConflict);
            else if (CharacterCreationSkillsDraftIntegrity.HasSameLogicalPayload(current, draft))
                blockers.Add(CharacterCreationSkillsBlockers.DraftDuplicate);
        }
        string[] normalized = Normalize(blockers);
        var preview = new CharacterCreationSkillsPreview(
            CharacterCreationSkillsSchemas.PreviewV1,
            state.Binding,
            projected.Skills,
            projected.Groups,
            state.KnowledgePointContributions,
            projected.ActiveBudget,
            projected.GroupBudget,
            projected.KnowledgeBudget,
            projected.KnowledgeOverflow,
            normalized,
            RequiresExplicitConfirmation: true,
            CanConfirm: normalized.Length == 0 && draft is not null,
            PreviewDigest: string.Empty)
        {
            ChoiceOriginsDigest = draft?.ChoiceOrigins is { } origins
                ? CharacterCreationSkillsDigest.Compute(origins) : null
        };
        preview = preview with
        {
            PreviewDigest = CharacterCreationSkillsDigest.Compute(preview with { PreviewDigest = string.Empty })
        };
        return (new(
                normalized.Length == 0
                    ? CharacterCreationFoundationOutcomes.Success
                    : CharacterCreationFoundationOutcomes.Blocked,
                preview,
                normalized), draft);
    }

    private CharacterCreationFoundationResult<CharacterCreationSkillsState> BuildState(
        WorkspaceStoredDocument workspace)
        => BuildState(workspace, out _);

    private CharacterCreationFoundationResult<CharacterCreationSkillsState> BuildState(
        WorkspaceStoredDocument workspace, out CharacterCreationSkillsAuthority catalogAuthority,
        bool forContinuation = false)
    {
        var blockers = new List<string>();
        if (_store is not IWorkspaceAuxiliaryStateAtomicCommitCapability
            { SupportsWorkspaceAuxiliaryStateAtomicCommit: true })
            blockers.Add(CharacterCreationSkillsBlockers.PersistenceAuthorityRequired);
        var source = ReadSourceInputs(workspace);
        AddAll(blockers, source.Blockers);
        string rawDigest = source.RawDigest;
        CharacterCreationSkillsAuthority authority = source.Authority;
        CharacterCreationPrerequisiteDraft? prerequisite = source.Prerequisite;
        catalogAuthority = source.CatalogAuthority;
        if (workspace.Document.AuxiliaryState.CharacterCreationCompletionDrafts is not null)
            return LoadCompositeSkills(workspace);
        CharacterCreationAttributesState? attributeState =
            new CharacterCreationAttributesService(_store, _resolver)
                .Load(new CharacterCreationAttributesLoadRequest(workspace.Id)).Value;
        CharacterCreationAttributesDraft? attributes = attributeState?.PendingDraft;
        // Attributes.Load already recomputed the pending draft. A read-only
        // continuation view cannot write, but that alone does not invalidate it.
        if (attributes is null || (forContinuation
                ? attributeState!.Blockers.Any(blocker =>
                    blocker != CharacterCreationAttributesBlockers.PersistenceAuthorityRequired)
                : !attributeState!.CanEdit || attributeState.Blockers.Count != 0))
        {
            blockers.Add(attributes is null
                ? CharacterCreationSkillsBlockers.AttributesDraftRequired
                : CharacterCreationSkillsBlockers.AttributesDraftInvalid);
            attributes = null;
        }
        int intuition = attributes?.Attributes.SingleOrDefault(item => item.AttributeId == "INT")?.UnaugmentedCurrent ?? 0;
        int logic = attributes?.Attributes.SingleOrDefault(item => item.AttributeId == "LOG")?.UnaugmentedCurrent ?? 0;
        CharacterCreationMovementCapability movementCapability = source.Movement;
        IReadOnlyList<CharacterCreationKnowledgePointContribution> contributions = source.Contributions;
        string contributionDigest = source.ContributionDigest;
        int activeTotal = source.ActiveTotal;
        int groupTotal = source.GroupTotal;

        CharacterCreationSkillsDraft? pending =
            workspace.Document.AuxiliaryState.CharacterCreationSkillsDraft;
        IReadOnlyList<CharacterCreationSkillsReceipt>? receipts =
            workspace.Document.AuxiliaryState.CharacterCreationSkillsReceipts;
        if (!CharacterCreationSkillsDraftIntegrity.IsValidReceiptLedger(
                receipts,
                workspace.Id,
                workspace.ContentRevision))
            blockers.Add(CharacterCreationSkillsBlockers.ReceiptLedgerInvalid);
        if (pending is not null
            && (prerequisite is null
                || attributes is null
                || !CharacterCreationSkillsDraftIntegrity.IsStructurallyValidPending(
                    pending,
                    workspace.Id,
                    workspace.ContentRevision,
                    rawDigest,
                    prerequisite,
                    attributes,
                    authority,
                    contributionDigest)))
            blockers.Add(CharacterCreationSkillsBlockers.DraftInvalid);
        var pendingBlockers = new List<string>();
        SkillEvaluation projected = EvaluateAllocations(
            authority,
            prerequisite,
            activeTotal,
            groupTotal,
            attributes?.Attributes ?? [],
            movementCapability,
            pending?.Allocations ?? [],
            pending?.GroupAllocations ?? [],
            pendingBlockers);
        if (pendingBlockers.Contains(CharacterCreationSkillsBlockers.AuthorityUnavailable))
            blockers.Add(CharacterCreationSkillsBlockers.AuthorityUnavailable);
        if (pending is null && pendingBlockers.Contains(CharacterCreationSkillsBlockers.AllocationInvalid))
            blockers.Add(CharacterCreationSkillsBlockers.AllocationInvalid);
        if (pendingBlockers.Contains(CharacterCreationSkillsBlockers.TalentAccessRequired))
            blockers.Add(CharacterCreationSkillsBlockers.TalentAccessRequired);
        if (pending is not null
            && (pendingBlockers.Count != 0
                || !CharacterCreationSkillsDigest.EqualsFixedTime(
                    pending.SkillsAuthorityDigest,
                    authority.AuthorityDigest)
                || !CharacterCreationSkillsDigest.EqualsFixedTime(
                    CharacterCreationSkillsDigest.Compute(pending.Skills),
                    CharacterCreationSkillsDigest.Compute(projected.Skills))
                || !CharacterCreationSkillsDigest.EqualsFixedTime(
                    CharacterCreationSkillsDigest.Compute(pending.SkillGroups),
                    CharacterCreationSkillsDigest.Compute(projected.Groups))
                || pending.ActivePointTotal != (int)projected.ActiveBudget.Total
                || pending.ActivePointUsed != (int)projected.ActiveBudget.Used
                || pending.SkillGroupPointTotal != (int)projected.GroupBudget.Total
                || pending.SkillGroupPointUsed != (int)projected.GroupBudget.Used
                || pending.KnowledgePointTotal != (int)projected.KnowledgeBudget.Total
                || pending.KnowledgePointUsed != (int)projected.KnowledgeBudget.Used
                || pending.KnowledgePointOverflowToActive != projected.KnowledgeOverflow
                || !CharacterCreationSkillsDigest.EqualsFixedTime(
                    CharacterCreationSkillsDigest.Compute(pending.KnowledgePointContributions),
                    CharacterCreationSkillsDigest.Compute(contributions))
                || !CharacterCreationSkillsDigest.EqualsFixedTime(
                    CharacterCreationSkillsDigest.Compute(pending.Allocations),
                    CharacterCreationSkillsDigest.Compute(projected.Skills.Select(item =>
                        new CharacterCreationSkillAllocation(
                            item.SourceSkillId,
                            item.Kind,
                            item.Rating,
                            item.SpecializationOptionId,
                            item.IsNativeLanguage)).ToArray()))
                || !CharacterCreationSkillsDigest.EqualsFixedTime(
                    CharacterCreationSkillsDigest.Compute(pending.GroupAllocations),
                    CharacterCreationSkillsDigest.Compute(projected.Groups.Select(item =>
                        new CharacterCreationSkillGroupAllocation(item.GroupId, item.Rating)).ToArray()))))
            blockers.Add(CharacterCreationSkillsBlockers.DraftInvalid);

        var binding = new CharacterCreationSkillsBinding(
            workspace.Id,
            workspace.ContentRevision,
            workspace.SavedRevision,
            rawDigest,
            workspace.Document.AuxiliaryStateDigest,
            prerequisite?.DraftRevision ?? 0,
            prerequisite?.DraftDigest ?? string.Empty,
            prerequisite?.AuthorityDigest ?? string.Empty,
            attributes?.DraftRevision ?? 0,
            attributes?.DraftDigest ?? string.Empty,
            authority.AuthorityDigest,
            authority.RuntimeDigest,
            contributionDigest);
        if (!TryReadChoiceOrigins(workspace, prerequisite, authority, out var admittedOrigins))
            blockers.Add(CharacterCreationSkillsBlockers.DraftInvalid);
        string[] normalized = Normalize(blockers.Concat(authority.Blockers));
        var state = new CharacterCreationSkillsState(
            CharacterCreationSkillsSchemas.SnapshotV1,
            binding,
            authority,
            prerequisite,
            attributes,
            pending,
            projected.Skills,
            projected.Groups,
            contributions,
            projected.ActiveBudget,
            projected.GroupBudget,
            projected.KnowledgeBudget,
            intuition,
            logic,
            normalized,
            CanEdit: prerequisite is not null && attributes is not null && normalized.Length == 0,
            SnapshotDigest: string.Empty)
        {
            IsAugmentationContextLocked = CharacterCreationAugmentationContextLock.IsLocked(workspace),
            AdmittedChoiceOrigins = admittedOrigins,
            SelectedActiveSkillPoints = activeTotal,
            SelectedSkillGroupPoints = groupTotal,
            MovementCapability = movementCapability
        };
        state = state with
        {
            SnapshotDigest = CharacterCreationSkillsDigest.Compute(state with { SnapshotDigest = string.Empty })
        };
        return new(CharacterCreationFoundationOutcomes.Success, state, normalized);
    }

    // A sparse funded group needs catalog data to reproduce its member rows.
    // Use the source-aware transaction for both preparation and the final storage check.
    internal static bool NeedsGroupProjection(CharacterCreationSkillsDraft? draft)
        => draft?.SkillGroups is { Count: > 0 } groups
            && groups.Any(group => group.Rating > group.GrantedRating
                && group.MemberSkillSourceIds.Any(id => !draft.Skills.Any(skill =>
                    skill.Kind == CharacterCreationSkillKinds.Active && skill.SourceSkillId == id)));

    // Finalization expands purchased groups from a validated native draft. Keep saved
    // choices and grant-only projection semantics; imported omissions need their own proof.
    internal static bool TryProjectFinalizationSkills(WorkspaceStoredDocument workspace,
        CharacterCreationSkillsState? state, out IReadOnlyList<CharacterCreationSkillProjection> skills)
    {
        CharacterCreationSkillsDraft? draft = workspace.Document.AuxiliaryState.CharacterCreationSkillsDraft;
        skills = draft?.Skills ?? [];
        if (draft is null) return false;
        var savedKeys = draft.Skills.Select(skill => (skill.Kind, skill.SourceSkillId)).ToHashSet();
        var fundedMembers = draft.SkillGroups.Where(group => group.Rating > group.GrantedRating)
            .SelectMany(group => group.MemberSkillSourceIds).ToHashSet(StringComparer.Ordinal);
        if (fundedMembers.All(id => savedKeys.Contains((CharacterCreationSkillKinds.Active, id))))
            return true;
        if (state is null || state.Blockers.Count != 0
            || !CharacterCreationSkillsDraftIntegrity.IsValidStateProjection(state)
            || state.Binding.WorkspaceId != workspace.Id
            || state.Binding.ContentRevision != workspace.ContentRevision
            || state.Binding.SavedRevision != workspace.SavedRevision
            || state.Binding.AuxiliaryStateDigest != workspace.Document.AuxiliaryStateDigest
            || state.Binding.RawCharacterXmlDigest != CharacterCreationFinalizationProjector.ComputeRawCharacterXmlDigest(workspace.Document.Content)
            || state.PendingDraft?.DraftDigest != draft.DraftDigest)
            return false;

        var blockers = new List<string>();
        var projected = EvaluateAllocations(state.Authority, state.PrerequisiteDraft,
            state.SelectedActiveSkillPoints, state.SelectedSkillGroupPoints,
            state.AttributesDraft!.Attributes, state.MovementCapability,
            draft.Allocations, draft.GroupAllocations, blockers, projectGroupMembers: true);
        if (blockers.Count != 0
            || projected.ActiveBudget.Total != draft.ActivePointTotal
            || projected.ActiveBudget.Used != draft.ActivePointUsed
            || projected.GroupBudget.Total != draft.SkillGroupPointTotal
            || projected.GroupBudget.Used != draft.SkillGroupPointUsed
            || projected.KnowledgeBudget.Total != draft.KnowledgePointTotal
            || projected.KnowledgeBudget.Used != draft.KnowledgePointUsed
            || projected.KnowledgeOverflow != draft.KnowledgePointOverflowToActive
            || CharacterCreationSkillsDigest.Compute(projected.Groups) != CharacterCreationSkillsDigest.Compute(draft.SkillGroups)
            || CharacterCreationSkillsDigest.Compute(projected.Skills.Where(skill => savedKeys.Contains((skill.Kind, skill.SourceSkillId))).ToArray())
                != CharacterCreationSkillsDigest.Compute(draft.Skills))
            return false;
        skills = projected.Skills.Where(skill => savedKeys.Contains((skill.Kind, skill.SourceSkillId))
            || skill.Kind == CharacterCreationSkillKinds.Active && fundedMembers.Contains(skill.SourceSkillId)).ToArray();
        return true;
    }

    // Pure current-environment bridge. Inputs are actual persisted choices and current
    // source authority; this path creates no completion request, draft, or receipt.
    internal static (IReadOnlyList<CharacterCreationSkillProjection> Skills,
        IReadOnlyList<CharacterCreationSkillGroupProjection> Groups,
        CharacterCreationBudgetState ActiveBudget, CharacterCreationBudgetState GroupBudget,
        CharacterCreationBudgetState KnowledgeBudget, int KnowledgeOverflow,
        IReadOnlyList<string> Blockers) EvaluateCurrentAllocations1949(
        CharacterCreationSkillsAuthority authority, CharacterCreationPrerequisiteDraft prerequisite,
        CharacterCreationAttributesDraft attributes, int activePoints, int groupPoints,
        IReadOnlyList<CharacterCreationSkillAllocation> allocations,
        IReadOnlyList<CharacterCreationSkillGroupAllocation> groups,
        IReadOnlyList<CharacterCreationKnowledgeCategoryEffect>? knowledgeEffects = null)
    {
        var blockers = new List<string>();
        if (!CharacterCreationSkillsDraftIntegrity.IsValidAuthority(authority)
            || prerequisite.DraftDigest != CharacterCreationPrerequisiteDraftIntegrity.ComputeDigest(prerequisite)
            || attributes.DraftDigest != CharacterCreationAttributesDraftIntegrity.ComputeDigest(attributes)
            || attributes.PrerequisiteDraftDigest != prerequisite.DraftDigest
            || prerequisite.BuildMethod is not (CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen)
            || prerequisite.PriorityTable != "Standard")
            blockers.Add(CharacterCreationSkillsBlockers.AuthorityUnavailable);
        var evaluated = EvaluateAllocations(authority, prerequisite, activePoints, groupPoints,
            attributes.Attributes, ResolveMovementCapability(prerequisite.HeritageSelection?.Movement),
            allocations, groups, blockers, knowledgeEffects: knowledgeEffects);
        return (evaluated.Skills, evaluated.Groups, evaluated.ActiveBudget, evaluated.GroupBudget,
            evaluated.KnowledgeBudget, evaluated.KnowledgeOverflow, Normalize(blockers));
    }

    private static SkillEvaluation EvaluateAllocations(
        CharacterCreationSkillsAuthority authority,
        CharacterCreationPrerequisiteDraft? prerequisite,
        int activeTotal,
        int groupTotal,
        IReadOnlyList<CharacterCreationAttributeProjection> attributes,
        CharacterCreationMovementCapability movementCapability,
        IReadOnlyList<CharacterCreationSkillAllocation>? requested,
        IReadOnlyList<CharacterCreationSkillGroupAllocation>? requestedGroups,
        ICollection<string> blockers,
        SkillsEvaluationSemantics semantics = SkillsEvaluationSemantics.CurrentSourceBound,
        int? recordedKnowledgePointTotal = null,
        bool projectGroupMembers = false,
        IReadOnlyDictionary<(string Kind, string Id), int>? personalKarmaLevels = null,
        IReadOnlySet<(string Kind, string Id)>? karmaSpecializations = null,
        bool allowPointBuySpecializationsOnKarmaSkills = false,
        IReadOnlyList<CharacterCreationKnowledgeCategoryEffect>? knowledgeEffects = null,
        CompleteSkillTrace? completeTrace = null)
    {
        completeTrace?.Begin();
        requested ??= [];
        requestedGroups ??= [];
        if (!CharacterCreationTalentSkillGrants.TryResolve(prerequisite, authority, out var grants))
            blockers.Add(CharacterCreationSkillsBlockers.PrerequisiteSourceDrift);
        var allocationMap = new Dictionary<(string Kind, string SourceId), CharacterCreationSkillAllocation>();
        foreach (CharacterCreationSkillAllocation? allocation in requested)
        {
            if (allocation is null
                || string.IsNullOrWhiteSpace(allocation.SourceSkillId)
                || allocation.Kind is not (CharacterCreationSkillKinds.Active or CharacterCreationSkillKinds.Knowledge))
            {
                blockers.Add(CharacterCreationSkillsBlockers.AllocationInvalid);
                continue;
            }
            if (!allocationMap.TryAdd((allocation.Kind, allocation.SourceSkillId), allocation))
                blockers.Add(CharacterCreationSkillsBlockers.AllocationDuplicate);
        }

        var groupMap = new Dictionary<string, CharacterCreationSkillGroupAllocation>(StringComparer.Ordinal);
        foreach (CharacterCreationSkillGroupAllocation? allocation in requestedGroups)
        {
            if (allocation is null || string.IsNullOrWhiteSpace(allocation.GroupId))
            {
                blockers.Add(CharacterCreationSkillsBlockers.GroupInvalid);
                continue;
            }
            if (!groupMap.TryAdd(allocation.GroupId, allocation))
                blockers.Add(CharacterCreationSkillsBlockers.GroupAllocationDuplicate);
        }

        var groups = new List<CharacterCreationSkillGroupProjection>();
        // Omitting a talent-granted row never deletes the free rating. Requests
        // describe the desired total rating; only increases consume points.
        foreach (var grant in grants.Groups)
            groupMap.TryAdd(grant.Key, new(grant.Key, grant.Value.BaseRating));
        foreach (var grant in grants.Skills)
        {
            int groupRating = authority.SkillGroups.Where(group => group.MemberSkillSourceIds.Contains(grant.Key, StringComparer.Ordinal))
                .Select(group => groupMap.GetValueOrDefault(group.GroupId)?.Rating ?? 0).SingleOrDefault();
            allocationMap.TryAdd((CharacterCreationSkillKinds.Active, grant.Key),
                new(grant.Key, CharacterCreationSkillKinds.Active, SafeAdd(grant.Value.BaseRating, groupRating, blockers), null, false));
        }
        int groupUsed = 0;
        foreach (CharacterCreationSkillGroupAllocation allocation in groupMap.Values
                     .OrderBy(item => item.GroupId, StringComparer.Ordinal))
        {
            CharacterCreationSkillGroupCatalogEntry? source = authority.SkillGroups.SingleOrDefault(item =>
                item.GroupId == allocation.GroupId);
            string[] availableMemberIds = source?.MemberSkillSourceIds
                .Where(id => authority.ActiveSkills.SingleOrDefault(skill =>
                    string.Equals(skill.SourceSkillId, id, StringComparison.Ordinal)) is { } skill
                    && IsMovementAvailable(skill, movementCapability)
                    && (semantics == SkillsEvaluationSemantics.PreTalentAccessHistory
                        || CharacterCreationSkillsAccessRules.IsSkillAvailable(authority, id)))
                .ToArray() ?? [];
            var local = new List<string>();
            grants.Groups.TryGetValue(allocation.GroupId, out var grant);
            int grantedRating = grant?.BaseRating ?? 0;
            if (source is null
                || allocation.Rating < 1
                || allocation.Rating < grantedRating
                || allocation.Rating > authority.MaxSkillGroupRatingCreate)
                local.Add(CharacterCreationSkillsBlockers.GroupInvalid);
            else completeTrace?.Checked(CharacterCreationEffectivePolicyContext.GroupLimit,
                allocation.GroupId, allocation.Rating, authority.MaxSkillGroupRatingCreate);
            if (source is not null && semantics == SkillsEvaluationSemantics.CurrentSourceBound
                && !CharacterCreationSkillsAccessRules.IsGroupAvailable(authority, source.GroupId))
                local.Add(CharacterCreationSkillsBlockers.TalentAccessRequired);
            AddAll(blockers, local);
            if (source is not null)
                groupUsed = SafeAdd(groupUsed, Math.Max(0, allocation.Rating - grantedRating), blockers);
            groups.Add(new(
                allocation.GroupId,
                source?.Name ?? string.Empty,
                allocation.Rating,
                Math.Max(0, allocation.Rating - grantedRating),
                source?.MemberSkillSourceIds ?? [],
                local.Count == 0,
                Normalize(local),
                CharacterCreationTalentSkillGrants.Anchors(source?.SourceAnchorIds ?? [], grant?.SourceAnchorIds))
                { GrantedRating = grantedRating });
            foreach (string id in availableMemberIds)
            {
                if (projectGroupMembers)
                    allocationMap.TryAdd((CharacterCreationSkillKinds.Active, id),
                        new(id, CharacterCreationSkillKinds.Active, allocation.Rating, null, false));
                else if (completeTrace is not null
                    && !allocationMap.ContainsKey((CharacterCreationSkillKinds.Active, id)))
                    // An implicit member has only the validated group rating, with
                    // no personal points or specialization to break the group.
                    // Retain its skill identity even when the projection is sparse;
                    // explicit members are checked in the allocation loop below.
                    completeTrace.CheckedGroupPolicy(id, allocation.Rating, false);
            }
        }

        var skills = new List<CharacterCreationSkillProjection>();
        int activeUsed = 0;
        int knowledgeCost = 0;
        int nativeCount = 0;
        foreach (CharacterCreationSkillAllocation allocation in allocationMap.Values
                     .OrderBy(item => item.Kind, StringComparer.Ordinal)
                     .ThenBy(item => item.SourceSkillId, StringComparer.Ordinal))
        {
            CharacterCreationSkillCatalogEntry? source =
                (allocation.Kind == CharacterCreationSkillKinds.Active
                    ? authority.ActiveSkills
                    : authority.KnowledgeSkills).SingleOrDefault(item =>
                        item.SourceSkillId == allocation.SourceSkillId);
            var local = new List<string>();
            var grant = allocation.Kind == CharacterCreationSkillKinds.Active
                ? grants.Skills.GetValueOrDefault(allocation.SourceSkillId) : null;
            int grantedRating = grant?.BaseRating ?? 0;
            var fundedGroup = allocation.Kind == CharacterCreationSkillKinds.Active
                ? groups.SingleOrDefault(group => group.MemberSkillSourceIds.Contains(allocation.SourceSkillId, StringComparer.Ordinal))
                : null;
            int groupRating = fundedGroup?.Rating ?? 0;
            var key = (allocation.Kind, allocation.SourceSkillId);
            int karmaLevels = personalKarmaLevels?.GetValueOrDefault(key) ?? 0;
            long personalBase = (long)allocation.Rating.GetValueOrDefault() - grantedRating - groupRating - karmaLevels;
            int max = allocation.Kind == CharacterCreationSkillKinds.Active
                ? authority.MaxActiveSkillRatingCreate
                : authority.MaxKnowledgeSkillRatingCreate;
            if (source is null)
                local.Add(CharacterCreationSkillsBlockers.AllocationInvalid);
            if (source?.IsExotic == true)
                local.Add(CharacterCreationSkillsBlockers.ExoticSkillUnsupported);
            if (source is not null && !IsMovementAvailable(source, movementCapability))
                local.Add(CharacterCreationSkillsBlockers.MovementRequirementUnmet);
            if (source is not null && semantics == SkillsEvaluationSemantics.CurrentSourceBound
                && allocation.Kind == CharacterCreationSkillKinds.Active
                && !CharacterCreationSkillsAccessRules.IsSkillAvailable(authority, source.SourceSkillId))
                local.Add(CharacterCreationSkillsBlockers.TalentAccessRequired);
            if (allocation.IsNativeLanguage)
            {
                nativeCount++;
                if (source?.CanBeNativeLanguage != true
                    || allocation.Rating is not null
                    || allocation.SpecializationOptionId is not null)
                    local.Add(CharacterCreationSkillsBlockers.NativeLanguageInvalid);
            }
            // A submitted zero is an explicit untrained choice. It cannot erase
            // a grant/group/Karma floor or carry a specialization.
            else if (allocation.Rating is not int rating || rating < 0 || personalBase < 0 || rating > max
                || rating == 0 && allocation.SpecializationOptionId is not null)
                local.Add(CharacterCreationSkillsBlockers.RatingInvalid);
            else completeTrace?.Checked(allocation.Kind == CharacterCreationSkillKinds.Active
                    ? CharacterCreationEffectivePolicyContext.ActiveLimit : CharacterCreationEffectivePolicyContext.KnowledgeLimit,
                allocation.SourceSkillId, rating, max);

            CharacterCreationSkillSpecializationOption? specialization =
                allocation.SpecializationOptionId is null
                    ? null
                    : source?.Specializations.SingleOrDefault(item =>
                        item.OptionId == allocation.SpecializationOptionId);
            if (allocation.SpecializationOptionId is not null && specialization is null)
                local.Add(CharacterCreationSkillsBlockers.SpecializationInvalid);
            completeTrace?.CheckedGroupPolicy(allocation.SourceSkillId, groupRating,
                specialization is not null && karmaSpecializations?.Contains(key) != true);
            // BaseUnlocked and KarmaUnlocked are different legacy rules. Free
            // personal base remains a grant; group base is never refunded/split.
            if (groupRating > 0 && (personalBase < 0 || authority.StrictSkillGroupsInCreateMode
                    && (personalBase > 0 || grantedRating > 0 || karmaLevels > 0 || specialization is not null)
                || !authority.UsePointsOnBrokenGroups && personalBase > 0))
                local.Add(CharacterCreationSkillsBlockers.GroupBroken);
            if (karmaSpecializations?.Contains(key) != true
                && CharacterCreationNativeContactSpecialtyRules.ForcedBuyWithKarma(false,
                    specialization is not null, true, karmaLevels, personalBase, grantedRating,
                    groupRating, allowPointBuySpecializationsOnKarmaSkills, authority.SpecializationsBreakSkillGroups))
                local.Add(CharacterCreationSkillsBlockers.SpecializationInvalid);

            int cost = allocation.IsNativeLanguage
                ? 0
                : SafeAdd((int)Math.Clamp(personalBase, 0L, int.MaxValue),
                    specialization is null || karmaSpecializations?.Contains(key) == true ? 0 : 1, blockers);
            CharacterCreationKnowledgeCategoryPrice? knowledgePrice = null;
            if (allocation.Kind == CharacterCreationSkillKinds.Knowledge && !allocation.IsNativeLanguage
                && source is not null && knowledgeEffects is { Count: > 0 })
            {
                int lower = allocation.Rating.GetValueOrDefault() - karmaLevels;
                if (!CharacterCreationKnowledgeCategoryRules.TryPrice(source.Category, lower, lower,
                        (int)Math.Clamp(personalBase, 0L, int.MaxValue),
                        specialization is null || karmaSpecializations?.Contains(key) == true ? 0 : 1,
                        0, 0, 0, 0, knowledgeEffects, out knowledgePrice))
                    local.Add(CharacterCreationSkillKarmaPurchaseBlockers.ModifiersUnsupported);
                else cost = knowledgePrice!.PointCost;
            }
            if (allocation.Kind == CharacterCreationSkillKinds.Active)
                activeUsed = SafeAdd(activeUsed, cost, blockers);
            else
                knowledgeCost = SafeAdd(knowledgeCost, cost, blockers);
            AddAll(blockers, local);
            skills.Add(new(
                allocation.SourceSkillId,
                allocation.Kind,
                source?.Name ?? string.Empty,
                source?.Category ?? string.Empty,
                source?.DefaultAttribute ?? string.Empty,
                source?.SkillGroup,
                allocation.Rating,
                // Native is a distinct, non-rated language state. Core must not
                // invent a numeric rating that no source authority supplied.
                allocation.IsNativeLanguage ? null : allocation.Rating,
                cost,
                allocation.SpecializationOptionId,
                specialization?.Name,
                allocation.IsNativeLanguage,
                local.Count == 0,
                Normalize(local),
                CharacterCreationTalentSkillGrants.Anchors(source?.SourceAnchorIds ?? [],
                    (grant?.SourceAnchorIds ?? []).Concat(fundedGroup?.SourceAnchorIds ?? [])
                        .Concat(knowledgePrice?.Effects.SelectMany(effect => effect.SourceAnchorIds) ?? []).ToArray()))
                {
                    GrantedRating = grantedRating, GroupRating = groupRating,
                    // Even a zero-width Karma interval can carry a bounded additive charge.
                    // A purchase replaces this with its full aggregate quote in PreviewPurchases.
                    KarmaCost = knowledgePrice?.KarmaCost ?? 0, KnowledgeCategoryPrice = knowledgePrice
                });
        }
        if (nativeCount > authority.BaseNativeLanguageLimit)
            blockers.Add(CharacterCreationSkillsBlockers.NativeLanguageLimitExceeded);
        else if (nativeCount < authority.BaseNativeLanguageLimit)
            blockers.Add(CharacterCreationSkillsBlockers.NativeLanguageRequired);

        int contributionPoints = 0;
        foreach (CharacterCreationKnowledgePointContribution contribution in authority.KnowledgePointContributions)
        {
            if (contribution.Points < 0
                || string.IsNullOrWhiteSpace(contribution.ContributionId)
                || !CharacterCreationSkillsDigest.IsCanonical(contribution.SourceDigest))
                blockers.Add(CharacterCreationSkillsBlockers.AuthorityUnavailable);
            contributionPoints = SafeAdd(contributionPoints, contribution.Points, blockers);
        }
        // Legacy history without retained rows has only a recorded budget; its
        // INT/LOG recognizer is valid only for the default expression. Retained
        // rows and current proposals both use the canonical knowledge math.
        int knowledgeTotal;
        if (recordedKnowledgePointTotal is { } recorded)
        {
            if (authority.KnowledgePointsExpression != CharacterCreationStandardPrioritySkillsRules.KnowledgePointsExpression)
                blockers.Add(CharacterCreationSkillsBlockers.AuthorityUnavailable);
            knowledgeTotal = recorded;
        }
        else
        {
            if (!CharacterCreationKarmaSkillsRules.TryKnowledgePoints(authority.KnowledgePointsExpression,
                    attributes, out int attributePoints))
                blockers.Add(CharacterCreationSkillsBlockers.AuthorityUnavailable);
            knowledgeTotal = Math.Max(0, SafeAdd(attributePoints, contributionPoints, blockers));
        }
        int knowledgeUsed = Math.Min(knowledgeCost, knowledgeTotal);
        int overflow = Math.Max(0, knowledgeCost - knowledgeTotal);
        activeUsed = SafeAdd(activeUsed, overflow, blockers);
        if (activeUsed > activeTotal)
            blockers.Add(CharacterCreationSkillsBlockers.ActiveBudgetExceeded);
        if (groupUsed > groupTotal)
            blockers.Add(CharacterCreationSkillsBlockers.GroupBudgetExceeded);

        if (blockers.Count == 0 && semantics == SkillsEvaluationSemantics.CurrentSourceBound)
            completeTrace?.Finish(authority, skills, groups);
        return new(
            skills,
            groups,
            Budget("active-skills", "Active Skill Points", activeTotal, activeUsed,
                CharacterCreationSkillsBlockers.ActiveBudgetExceeded),
            Budget("skill-groups", "Skill Group Points", groupTotal, groupUsed,
                CharacterCreationSkillsBlockers.GroupBudgetExceeded),
            Budget("knowledge-skills", "Knowledge Skill Points", knowledgeTotal, knowledgeUsed,
                CharacterCreationSkillsBlockers.KnowledgeBudgetExceeded),
            overflow);
    }

    private static CharacterCreationMovementCapability ResolveMovementCapability(
        CharacterCreationMetatypeMovementProjection? movement)
    {
        if (movement is null || movement.IsSpecial)
            return new CharacterCreationMovementCapability(false, false, false);
        return new CharacterCreationMovementCapability(
            movement.Walk.Ground > 0m || movement.Run.Ground > 0m || movement.Sprint.Ground > 0m,
            movement.Walk.Swim > 0m || movement.Run.Swim > 0m || movement.Sprint.Swim > 0m,
            movement.Walk.Fly > 0m || movement.Run.Fly > 0m || movement.Sprint.Fly > 0m);
    }

    private static bool IsMovementAvailable(
        CharacterCreationSkillCatalogEntry skill,
        CharacterCreationMovementCapability capability)
        => (!skill.RequiresGroundMovement || capability.Ground)
           && (!skill.RequiresSwimMovement || capability.Swim)
           && (!skill.RequiresFlyMovement || capability.Fly);

    private static CharacterCreationSkillsDraft BuildDraft(
        CharacterCreationSkillsState state,
        SkillEvaluation evaluation, CharacterCreationSkillsDraft? persistedDraft = null,
        CharacterCreationSkillsPreviewRequest? submitted = null)
    {
        CharacterCreationSkillsDraft? current = persistedDraft ?? state.PendingDraft;
        CharacterCreationPrerequisiteDraft prerequisite = state.PrerequisiteDraft!;
        CharacterCreationAttributesDraft attributes = state.AttributesDraft!;
        CharacterCreationSkillsAuthority authority = state.Authority;
        long next = current is null || current.DraftRevision == long.MaxValue
            ? current is null ? 1 : long.MaxValue
            : current.DraftRevision + 1;
        var draft = new CharacterCreationSkillsDraft(
            CharacterCreationSkillsSchemas.DraftV1,
            state.Binding.WorkspaceId,
            next,
            state.Binding.ContentRevision,
            state.Binding.RawCharacterXmlDigest,
            prerequisite.DraftRevision,
            prerequisite.DraftDigest,
            prerequisite.AuthorityDigest,
            attributes.DraftRevision,
            attributes.DraftDigest,
            authority.AuthorityDigest,
            authority.RuntimeDigest,
            state.Binding.ContributionInputsDigest,
            (int)evaluation.ActiveBudget.Total,
            (int)evaluation.ActiveBudget.Used,
            (int)evaluation.GroupBudget.Total,
            (int)evaluation.GroupBudget.Used,
            (int)evaluation.KnowledgeBudget.Total,
            (int)evaluation.KnowledgeBudget.Used,
            evaluation.KnowledgeOverflow,
            evaluation.Skills.Select(item => new CharacterCreationSkillAllocation(
                item.SourceSkillId,
                item.Kind,
                item.Rating,
                item.SpecializationOptionId,
                item.IsNativeLanguage)).ToArray(),
            evaluation.Groups.Select(item => new CharacterCreationSkillGroupAllocation(
                item.GroupId,
                item.Rating)).ToArray(),
            evaluation.Skills,
            evaluation.Groups,
            authority.KnowledgePointContributions.OrderBy(item => item.ContributionId, StringComparer.Ordinal).ToArray(),
            prerequisite.SourceAnchorIds.Concat(authority.SourceAnchorIds)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray(),
            CharacterEffectsApplied: false,
            LastIdempotencyKeyDigest: CharacterCreationSkillsDigest.ComputeUtf8("pending"),
            LastPreviewDigest: CharacterCreationSkillsDigest.ComputeUtf8("pending"),
            LastCommandDigest: CharacterCreationSkillsDigest.ComputeUtf8("pending"),
            DraftDigest: string.Empty)
        {
            ChoiceOrigins = submitted is null ? current?.ChoiceOrigins
                : AdvanceChoiceOrigins(state.AdmittedChoiceOrigins, submitted.Allocations, submitted.GroupAllocations)
        };
        return draft with { DraftDigest = CharacterCreationSkillsDraftIntegrity.ComputeDigest(draft) };
    }

    internal static string ComputeCommandDigest(CharacterCreationSkillsConfirmRequest request) =>
        CharacterCreationSkillsDigest.Compute(new
        {
            Schema = "chummer.character_creation_skills_command.v1",
            request.Binding,
            Allocations = (request.Allocations ?? []).OrderBy(item => item.Kind, StringComparer.Ordinal)
                .ThenBy(item => item.SourceSkillId, StringComparer.Ordinal).ToArray(),
            GroupAllocations = (request.GroupAllocations ?? []).OrderBy(item => item.GroupId, StringComparer.Ordinal).ToArray(),
            request.PreviewDigest,
            ExplicitlyConfirmed = true
        });

    private static string? CompareBinding(
        CharacterCreationSkillsBinding current,
        CharacterCreationSkillsBinding requested)
    {
        if (current.WorkspaceId != requested.WorkspaceId
            || current.ContentRevision != requested.ContentRevision
            || current.SavedRevision != requested.SavedRevision)
            return CharacterCreationSkillsBlockers.StaleWorkspaceRevision;
        if (!CharacterCreationSkillsDigest.EqualsFixedTime(current.RawCharacterXmlDigest, requested.RawCharacterXmlDigest))
            return CharacterCreationSkillsBlockers.StaleRawCharacterXmlDigest;
        if (!CharacterCreationSkillsDigest.EqualsFixedTime(current.AuxiliaryStateDigest, requested.AuxiliaryStateDigest))
            return CharacterCreationSkillsBlockers.DraftConflict;
        if (current.PrerequisiteDraftRevision != requested.PrerequisiteDraftRevision
            || !CharacterCreationSkillsDigest.EqualsFixedTime(current.PrerequisiteDraftDigest, requested.PrerequisiteDraftDigest)
            || !CharacterCreationSkillsDigest.EqualsFixedTime(current.PrerequisiteAuthorityDigest, requested.PrerequisiteAuthorityDigest))
            return CharacterCreationSkillsBlockers.PrerequisiteSourceDrift;
        if (current.AttributesDraftRevision != requested.AttributesDraftRevision
            || !CharacterCreationSkillsDigest.EqualsFixedTime(current.AttributesDraftDigest, requested.AttributesDraftDigest))
            return CharacterCreationSkillsBlockers.AttributesDraftInvalid;
        if (!CharacterCreationSkillsDigest.EqualsFixedTime(current.SkillsAuthorityDigest, requested.SkillsAuthorityDigest))
            return CharacterCreationSkillsBlockers.SkillsSourceDrift;
        if (!CharacterCreationSkillsDigest.EqualsFixedTime(current.RuntimeDigest, requested.RuntimeDigest))
            return CharacterCreationSkillsBlockers.RuntimeDrift;
        if (!CharacterCreationSkillsDigest.EqualsFixedTime(current.ContributionInputsDigest, requested.ContributionInputsDigest))
            return CharacterCreationSkillsBlockers.SkillsSourceDrift;
        return null;
    }

    private static CharacterCreationBudgetState Budget(
        string id,
        string label,
        int total,
        int used,
        string blocker)
    {
        bool valid = total >= 0 && used >= 0 && used <= total;
        return new(
            id,
            label,
            Math.Max(0, total),
            Math.Max(0, used),
            valid ? total - used : 0,
            valid,
            valid ? [] : [blocker],
            "points");
    }

    private static int SafeAdd(int left, int right, ICollection<string> blockers)
    {
        try { return checked(left + right); }
        catch (OverflowException)
        {
            blockers.Add(CharacterCreationSkillsBlockers.AllocationInvalid);
            return int.MaxValue;
        }
    }

    private static int SafeMultiply(int left, int right, ICollection<string> blockers)
    {
        try { return checked(left * right); }
        catch (OverflowException)
        {
            blockers.Add(CharacterCreationSkillsBlockers.AllocationInvalid);
            return int.MaxValue;
        }
    }

    private static string[] Normalize(IEnumerable<string> blockers) => blockers
        .Distinct(StringComparer.Ordinal)
        .OrderBy(item => item, StringComparer.Ordinal)
        .ToArray();

    private static void AddAll(ICollection<string> target, IEnumerable<string> values)
    {
        foreach (string value in values)
            target.Add(value);
    }

    private static CharacterCreationFoundationResult<T> Blocked<T>(
        string outcome,
        params string[] blockers)
        where T : class => new(outcome, null, blockers);

    private sealed record PreviewEvaluation(
        CharacterCreationFoundationResult<CharacterCreationSkillsPreview> Result,
        WorkspaceStoredDocument? Workspace,
        CharacterCreationSkillsDraft? Draft)
    {
        public CharacterCreationAttributesDraft? AttributesSnapshot { get; init; }
    }

    private sealed record SkillEvaluation(
        IReadOnlyList<CharacterCreationSkillProjection> Skills,
        IReadOnlyList<CharacterCreationSkillGroupProjection> Groups,
        CharacterCreationBudgetState ActiveBudget,
        CharacterCreationBudgetState GroupBudget,
        CharacterCreationBudgetState KnowledgeBudget,
        int KnowledgeOverflow);
}
