using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public sealed class CharacterCreationFinalizationService : ICharacterCreationFinalizationService
{
    private readonly IWorkspaceStore _store;
    private readonly ICharacterFileQueries _characterFileQueries;
    private readonly ICharacterCreationPrerequisiteService _prerequisites;
    private readonly ICharacterCreationAttributesService _attributes;
    private readonly ICharacterCreationSkillsService _skills;
    private readonly ICharacterCreationQualitiesService _qualities;
    private readonly ICharacterCreationMagicResonanceService _magicResonance;
    private readonly ICharacterCreationResourcesService _resources;
    private readonly ICharacterCreationGearService _gear;
    private readonly ICharacterSourceDataResolver _sourceData;

    public CharacterCreationFinalizationService(
        IWorkspaceStore store,
        ICharacterFileQueries characterFileQueries,
        ICharacterCreationPrerequisiteService prerequisites,
        ICharacterCreationAttributesService attributes,
        ICharacterCreationSkillsService skills,
        ICharacterCreationQualitiesService qualities,
        ICharacterCreationMagicResonanceService magicResonance,
        ICharacterCreationResourcesService resources,
        ICharacterCreationGearService gear,
        ICharacterSourceDataResolver sourceData)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _characterFileQueries = characterFileQueries ?? throw new ArgumentNullException(nameof(characterFileQueries));
        _prerequisites = prerequisites ?? throw new ArgumentNullException(nameof(prerequisites));
        _attributes = attributes ?? throw new ArgumentNullException(nameof(attributes));
        _skills = skills ?? throw new ArgumentNullException(nameof(skills));
        _qualities = qualities ?? throw new ArgumentNullException(nameof(qualities));
        _magicResonance = magicResonance ?? throw new ArgumentNullException(nameof(magicResonance));
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        _gear = gear ?? throw new ArgumentNullException(nameof(gear));
        _sourceData = sourceData ?? throw new ArgumentNullException(nameof(sourceData));
    }

    public CharacterCreationFinalizationResult<CharacterCreationFinalizationState> Load(
        CharacterCreationFinalizationLoadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Evaluation evaluation = Evaluate(request.WorkspaceId);
        return ToLoadResult(evaluation);
    }

    // Read-only composition: expose the results this evaluation actually loaded,
    // never accept caller-supplied/cached authority. Missing drafts and early exits
    // leave these null so the overview can still load its independent choices.
    // Review and Confirm always call Evaluate themselves with fresh authority.
    internal CharacterCreationFinalizationResult<CharacterCreationFinalizationState> LoadForOverview(
        CharacterCreationFinalizationLoadRequest request,
        out CharacterCreationFoundationResult<CharacterCreationQualitiesState>? qualities,
        out CharacterCreationFoundationResult<CharacterCreationMagicResonanceState>? magic)
    {
        ArgumentNullException.ThrowIfNull(request);
        Evaluation evaluation = Evaluate(request.WorkspaceId);
        qualities = evaluation.QualitiesRead;
        magic = evaluation.MagicRead;
        return ToLoadResult(evaluation);
    }

    private static CharacterCreationFinalizationResult<CharacterCreationFinalizationState> ToLoadResult(
        Evaluation evaluation)
        => evaluation.State is null
            ? Blocked<CharacterCreationFinalizationState>(evaluation.Outcome, evaluation.Blockers)
            : new CharacterCreationFinalizationResult<CharacterCreationFinalizationState>(
                evaluation.Outcome,
                evaluation.State,
                evaluation.Blockers);

    public CharacterCreationFinalizationResult<CharacterCreationFinalizationReview> Review(
        CharacterCreationFinalizationReviewRequest request)
        => Review(request, out _);

    private CharacterCreationFinalizationResult<CharacterCreationFinalizationReview> Review(
        CharacterCreationFinalizationReviewRequest request, out CharacterCreationSkillsState? skillsState)
    {
        ArgumentNullException.ThrowIfNull(request);
        Evaluation evaluation = Evaluate(request.Binding.WorkspaceId);
        skillsState = evaluation.SkillsState;
        if (evaluation.State is not { } state || evaluation.Workspace is not { } workspace)
            return Blocked<CharacterCreationFinalizationReview>(evaluation.Outcome, evaluation.Blockers);
        if (!BindingEquals(state.Binding, request.Binding))
            return Blocked<CharacterCreationFinalizationReview>(
                CharacterCreationFinalizationOutcomes.Conflict,
                BindingConflict(state.Binding, request.Binding));

        var chosenSource = evaluation.StartingCashSources.SingleOrDefault(source =>
            source.AuthorityDigest == request.StartingCash?.SourceAuthorityDigest);
        bool cashPrepared = CharacterCreationFinalizationStartingCashRules.TryPrepare(
            chosenSource, evaluation.Lifestyles, request.StartingCash, out var cashAuthority);
        bool projected = CharacterCreationFinalizationProjector.TryProject(
            workspace,
            out string resultXml,
            out CharacterCreationFinalizationDelta[] deltas,
            out string[] sourceAnchors,
            out decimal karmaRemaining,
            out decimal startingNuyen,
            out decimal nuyenRemaining,
            out string[] projectionBlockers,
            evaluation.CarryoverPolicy, cashAuthority, evaluation.SkillsState);
        string[] blockers = Normalize(evaluation.Blockers.Concat(projectionBlockers)
            .Concat(cashPrepared ? [] : new[] { request.StartingCash is null
                ? CharacterCreationFinalizationBlockers.StartingCashChoiceRequired
                : CharacterCreationFinalizationBlockers.StartingCashChoiceInvalid }));
        CharacterCreationFinalizationPlan? plan = null;
        if (projected && blockers.Length == 0)
        {
            var candidate = new CharacterCreationFinalizationPlan(
                CharacterCreationFinalizationSchemas.PlanV1,
                state.Binding,
                deltas,
                karmaRemaining,
                startingNuyen,
                nuyenRemaining,
                sourceAnchors,
                CharacterCreationFinalizationProjector.ComputeRawCharacterXmlDigest(resultXml),
                string.Empty)
            {
                CarryoverPolicy = evaluation.CarryoverPolicy,
                StartingCash = cashAuthority!.Choice,
                StartingCashAuthorityDigest = cashAuthority.AuthorityDigest
            };
            plan = candidate with
            {
                PlanDigest = CharacterCreationFinalizationDigest.Compute(
                    candidate with { PlanDigest = string.Empty })
            };
        }

        var review = new CharacterCreationFinalizationReview(
            CharacterCreationFinalizationSchemas.ReviewV1,
            state.Binding,
            plan,
            deltas,
            blockers,
            sourceAnchors,
            RequiresExplicitConfirmation: true,
            CanConfirm: plan is not null && blockers.Length == 0,
            PreviewDigest: string.Empty);
        review = review with
        {
            PreviewDigest = CharacterCreationFinalizationDigest.Compute(
                review with { PreviewDigest = string.Empty })
        };
        return new CharacterCreationFinalizationResult<CharacterCreationFinalizationReview>(
            review.CanConfirm
                ? CharacterCreationFinalizationOutcomes.Available
                : CharacterCreationFinalizationOutcomes.Blocked,
            review,
            blockers);
    }

    public CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt> Confirm(
        CharacterCreationFinalizationConfirmRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.ExplicitlyConfirmed)
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Invalid,
                CharacterCreationFinalizationBlockers.ExplicitConfirmationRequired);
        if (!IsValidIdempotencyKey(request.IdempotencyKey))
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Invalid,
                CharacterCreationFinalizationBlockers.IdempotencyKeyInvalid);

        string idempotencyDigest = CharacterCreationFinalizationDigest
            .ComputeIdempotencyKeyDigest(request.IdempotencyKey);
        string commandDigest = ComputeCommandDigest(request);
        WorkspaceStoreReadResult initialRead = _store.Get(request.Binding.WorkspaceId);
        CharacterCreationFinalizationReceiptLedgerEntry? existing = initialRead.Value is { } initial
            ? CharacterCreationFinalizationReceiptLedgerIntegrity.Find(
                initial.Document.AuxiliaryState.CharacterCreationFinalizationReceipts,
                idempotencyDigest)
            : null;
        if (existing is not null)
            return ReplayOrConflict(existing, commandDigest,
                initialRead.Success && initialRead.Value!.CanReplayReceipt(existing.Receipt.ContentRevision));

        if (initialRead.Value?.Document.AuxiliaryState.CharacterCreationLoadoutDraft is not null
            || initialRead.Value?.Document.AuxiliaryState.CharacterCreationAugmentationDraft is not null
            || CharacterCreationSkillsService.NeedsGroupProjection(
                initialRead.Value?.Document.AuxiliaryState.CharacterCreationSkillsDraft))
            return _store is ICharacterCreationFinalizationAtomicCommitCapability typed
                ? typed.CommitFinalization(Chummer.Contracts.Owners.OwnerScope.LocalSingleUser,
                    request, _sourceData, _characterFileQueries)
                : Blocked<CharacterCreationFinalizationReceipt>(
                    CharacterCreationFinalizationOutcomes.Unavailable,
                    CharacterCreationFinalizationBlockers.AtomicPersistenceRequired);

        var prepared = PrepareCommit(request, out var replacement);
        if (prepared.Value is not { } receipt || replacement is null)
            return prepared;
        if (_store is not IWorkspaceAuxiliaryStateAtomicCommitCapability
            { SupportsWorkspaceAuxiliaryStateAtomicCommit: true } atomic)
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Unavailable,
                CharacterCreationFinalizationBlockers.AtomicPersistenceRequired);

        WorkspaceStoreMutationResult committed = atomic
            .ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(
                request.Binding.WorkspaceId,
                request.Binding.ContentRevision,
                request.Binding.AuxiliaryStateDigest,
                replacement);
        if (!committed.Success)
        {
            ObservedReceipt? observed = FindPersisted(
                request.Binding.WorkspaceId,
                idempotencyDigest);
            if (observed is not null)
                return ReplayOrConflict(observed.Entry, commandDigest,
                    observed.Workspace.CanReplayReceipt(observed.Entry.Receipt.ContentRevision));
            return Blocked<CharacterCreationFinalizationReceipt>(
                committed.Outcome == WorkspaceOperationOutcome.Conflict
                    ? CharacterCreationFinalizationOutcomes.Conflict
                    : CharacterCreationFinalizationOutcomes.Unavailable,
                committed.Outcome == WorkspaceOperationOutcome.Conflict
                    ? CharacterCreationFinalizationBlockers.StaleWorkspaceRevision
                    : CharacterCreationFinalizationBlockers.AtomicPersistenceRejected);
        }

        WorkspaceStoreReadResult reopened = _store.Get(request.Binding.WorkspaceId);
        CharacterCreationFinalizationReceiptLedgerEntry? persisted = reopened.Value is { } reopenedWorkspace
            ? CharacterCreationFinalizationReceiptLedgerIntegrity.Find(
                reopenedWorkspace.Document.AuxiliaryState.CharacterCreationFinalizationReceipts,
                idempotencyDigest)
            : null;
        if (reopened.Value is not { } fresh
            || persisted is null
            || !fresh.CanReplayReceipt(persisted.Receipt.ContentRevision)
            || fresh.ContentRevision != receipt.ContentRevision
            || fresh.SavedRevision != receipt.SavedRevision
            || !CharacterCreationFinalizationDigest.EqualsFixedTime(
                CharacterCreationFinalizationProjector.ComputeRawCharacterXmlDigest(
                    fresh.Document.Content),
                receipt.RawCharacterXmlDigest)
            || !_characterFileQueries.ParseSummary(new CharacterDocument(fresh.Document.Content)).Created)
        {
            return new CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Applied,
                receipt,
                [CharacterCreationFinalizationBlockers.PostCommitReopenRequired]);
        }
        return new CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt>(
            CharacterCreationFinalizationOutcomes.Applied,
            persisted.Receipt,
            []);
    }

    // Build canonical ordinary finalization from a read-only store observation.
    // Only a storage-owned typed transaction may turn this preparation into a write.
    internal CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt> PrepareCommit(
        CharacterCreationFinalizationConfirmRequest request, out WorkspaceDocument? replacement)
        => PrepareCommit(request, out replacement, out _);

    internal CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt> PrepareCommit(
        CharacterCreationFinalizationConfirmRequest request, out WorkspaceDocument? replacement,
        out CharacterCreationSkillsState? reviewedSkills)
    {
        replacement = null;
        string idempotencyDigest = CharacterCreationFinalizationDigest.ComputeIdempotencyKeyDigest(request.IdempotencyKey);
        string commandDigest = ComputeCommandDigest(request);
        CharacterCreationFinalizationResult<CharacterCreationFinalizationReview> reviewed = Review(
            new CharacterCreationFinalizationReviewRequest(request.Binding) { StartingCash = request.StartingCash },
            out reviewedSkills);
        if (reviewed.Value is not { Plan: { } plan } review
            || !review.CanConfirm
            || review.Blockers.Count != 0)
            return new CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt>(
                reviewed.Outcome,
                null,
                reviewed.Blockers);
        if (!CharacterCreationFinalizationDigest.EqualsFixedTime(
                review.PreviewDigest, request.PreviewDigest))
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Conflict,
                CharacterCreationFinalizationBlockers.PreviewDigestMismatch);
        if (!CharacterCreationFinalizationDigest.EqualsFixedTime(plan.PlanDigest, request.PlanDigest))
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Conflict,
                CharacterCreationFinalizationBlockers.PlanDigestMismatch);

        WorkspaceStoreReadResult read = _store.Get(request.Binding.WorkspaceId);
        if (!read.Success || read.Value is not { } workspace)
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Unavailable,
                CharacterCreationFinalizationBlockers.WorkspaceUnavailable);
        if (workspace.ContentRevision != request.Binding.ContentRevision
            || workspace.SavedRevision != request.Binding.SavedRevision)
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Conflict,
                CharacterCreationFinalizationBlockers.StaleWorkspaceRevision);
        if (!string.Equals(
                workspace.Document.AuxiliaryStateDigest,
                request.Binding.AuxiliaryStateDigest,
                StringComparison.Ordinal))
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Conflict,
                CharacterCreationFinalizationBlockers.StaleAuxiliaryStateDigest);
        string currentRawDigest = CharacterCreationFinalizationProjector
            .ComputeRawCharacterXmlDigest(workspace.Document.Content);
        if (!CharacterCreationFinalizationDigest.EqualsFixedTime(
                currentRawDigest,
                request.Binding.RawCharacterXmlDigest))
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Conflict,
                CharacterCreationFinalizationBlockers.StaleRawCharacterXmlDigest);
        if (!TryLoadCarryoverPolicy(workspace, out var currentCarryover)
            || !SameCarryover(currentCarryover, plan.CarryoverPolicy))
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Conflict,
                CharacterCreationFinalizationBlockers.CarryoverPolicyUnavailable);
        if (!TryLoadStartingCash(workspace, out var cashSource, out var cashLifestyles, request.StartingCash?.SourceAuthorityDigest)
            || !CharacterCreationFinalizationStartingCashRules.TryPrepare(cashSource, cashLifestyles,
                request.StartingCash, out var currentCash)
            || currentCash!.AuthorityDigest != plan.StartingCashAuthorityDigest)
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Conflict, CharacterCreationFinalizationBlockers.StartingCashUnavailable);
        if (!TryValidateCurrentLoadout(workspace, out var loadoutBlockers))
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Conflict, loadoutBlockers);
        if (reviewedSkills is null && CharacterCreationSkillsService.NeedsGroupProjection(
                workspace.Document.AuxiliaryState.CharacterCreationSkillsDraft))
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Blocked,
                CharacterCreationFinalizationBlockers.DraftAuthorityInvalid);
        if (!CharacterCreationFinalizationProjector.TryProject(
                workspace,
                out string resultXml,
                out _, out _, out _, out _, out _, out string[] projectionBlockers,
                currentCarryover, currentCash, reviewedSkills))
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Blocked,
                projectionBlockers);
        string resultDigest = CharacterCreationFinalizationProjector
            .ComputeRawCharacterXmlDigest(resultXml);
        if (!CharacterCreationFinalizationDigest.EqualsFixedTime(
                resultDigest,
                plan.ExpectedResultRawCharacterXmlDigest))
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Conflict,
                CharacterCreationFinalizationBlockers.PlanDigestMismatch);
        long nextRevision = checked(workspace.ContentRevision + 1);
        var receipt = new CharacterCreationFinalizationReceipt(
            CharacterCreationFinalizationSchemas.ReceiptV1,
            CharacterCreationFinalizationDigest.Compute(new
            {
                Schema = CharacterCreationFinalizationSchemas.ReceiptV1,
                workspace.Id,
                idempotencyDigest,
                commandDigest
            }),
            workspace.Id,
            idempotencyDigest,
            commandDigest,
            workspace.ContentRevision,
            nextRevision,
            workspace.SavedRevision,
            nextRevision,
            currentRawDigest,
            resultDigest,
            workspace.Document.AuxiliaryStateDigest,
            request.Binding.AuthorityDigest,
            request.PreviewDigest,
            request.PlanDigest,
            request.Binding.BuildMethod,
            CharacterCreated: true,
            RequiresFreshCareerReopen: true,
            CharacterCreationFinalizationDigest.ReceiptLedgerRootDigest,
            ReceiptDigest: string.Empty)
        {
            CarryoverPolicy = currentCarryover,
            StartingCash = currentCash.Choice,
            StartingCashAuthorityDigest = currentCash.AuthorityDigest
        };
        receipt = receipt with
        {
            ReceiptDigest = CharacterCreationFinalizationDigest.ComputeReceiptDigest(receipt)
        };
        var entry = new CharacterCreationFinalizationReceiptLedgerEntry(
            idempotencyDigest,
            commandDigest,
            receipt);
        replacement = workspace.Document with
        {
            State = workspace.Document.State with
            {
                Payload = resultXml,
                AuxiliaryState = CharacterCreationFinalizationReceiptLedgerIntegrity.ConsumeDrafts(
                    workspace.Document.AuxiliaryState, [entry], currentCash)
            }
        };
        if (!TryLoadCarryoverPolicy(workspace, out var finalCarryover)
            || !SameCarryover(finalCarryover, plan.CarryoverPolicy))
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Conflict,
                CharacterCreationFinalizationBlockers.CarryoverPolicyUnavailable);
        if (!TryLoadStartingCash(workspace, out var finalCashSource, out var finalLifestyles, request.StartingCash?.SourceAuthorityDigest)
            || !CharacterCreationFinalizationStartingCashRules.TryPrepare(finalCashSource, finalLifestyles,
                request.StartingCash, out var finalCash) || finalCash!.AuthorityDigest != currentCash.AuthorityDigest)
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Conflict, CharacterCreationFinalizationBlockers.StartingCashUnavailable);
        if (!TryValidateCurrentLoadout(workspace, out loadoutBlockers))
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Conflict, loadoutBlockers);
        return new(CharacterCreationFinalizationOutcomes.Available, receipt, []);
    }

    public CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt> LookupReceipt(
        CharacterCreationFinalizationReceiptLookupRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsValidIdempotencyKey(request.IdempotencyKey))
            return Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Invalid,
                CharacterCreationFinalizationBlockers.IdempotencyKeyInvalid);
        ObservedReceipt? entry = FindPersisted(
            request.WorkspaceId,
            CharacterCreationFinalizationDigest.ComputeIdempotencyKeyDigest(request.IdempotencyKey));
        if (entry is not null && !entry.Workspace.CanReplayReceipt(entry.Entry.Receipt.ContentRevision))
            return Blocked<CharacterCreationFinalizationReceipt>(CharacterCreationFinalizationOutcomes.Conflict,
                CharacterCreationFinalizationBlockers.IdempotencyConflict);
        return entry is null
            ? Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.NotFound)
            : new CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Replayed,
                entry.Entry.Receipt,
                []);
    }

    private Evaluation Evaluate(CharacterWorkspaceId workspaceId)
    {
        WorkspaceStoreReadResult read = _store.Get(workspaceId);
        if (!read.Success || read.Value is not { } workspace)
            return new Evaluation(
                CharacterCreationFinalizationOutcomes.NotFound,
                null,
                null,
                [CharacterCreationFinalizationBlockers.WorkspaceUnavailable]);

        CharacterFileSummary summary;
        try
        {
            summary = _characterFileQueries.ParseSummary(new CharacterDocument(workspace.Document.Content));
        }
        catch
        {
            return new Evaluation(
                CharacterCreationFinalizationOutcomes.Corrupt,
                workspace,
                null,
                [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid]);
        }

        string rawDigest = CharacterCreationFinalizationProjector
            .ComputeRawCharacterXmlDigest(workspace.Document.Content);
        CharacterCreationFinalizationReceipt? lastReceipt = workspace.Document.AuxiliaryState
            .CharacterCreationFinalizationReceipts?.LastOrDefault()?.Receipt;
        if (summary.Created)
        {
            string createdAuthorityDigest = lastReceipt?.AuthorityDigest
                ?? CharacterCreationFinalizationDigest.Compute(new { workspace.Id, rawDigest });
            var createdBinding = new CharacterCreationFinalizationBinding(
                workspace.Id,
                workspace.ContentRevision,
                workspace.SavedRevision,
                rawDigest,
                workspace.Document.AuxiliaryStateDigest,
                summary.BuildMethod,
                createdAuthorityDigest);
            var createdState = new CharacterCreationFinalizationState(
                CharacterCreationFinalizationSchemas.StateV1,
                createdBinding,
                CharacterCreated: true,
                Steps: [],
                [CharacterCreationFinalizationBlockers.CharacterAlreadyCreated],
                CanReview: false,
                lastReceipt,
                SnapshotDigest: string.Empty);
            createdState = createdState with
            {
                SnapshotDigest = CharacterCreationFinalizationDigest.Compute(
                    createdState with { SnapshotDigest = string.Empty })
            };
            return new Evaluation(
                CharacterCreationFinalizationOutcomes.Blocked,
                workspace,
                createdState,
                createdState.Blockers.ToArray());
        }

        var blockers = new List<string>();
        if (!string.Equals(workspace.Document.RulesetId, RulesetDefaults.Sr5, StringComparison.Ordinal))
            blockers.Add(CharacterCreationFinalizationBlockers.RulesetSr5Required);
        if (summary.BuildMethod == CharacterCreationBuildMethods.LifeModules)
            blockers.Add(CharacterCreationFinalizationBlockers.BuildMethodNotReady);
        else if (summary.BuildMethod is not (CharacterCreationBuildMethods.Priority
                     or CharacterCreationBuildMethods.SumToTen))
            blockers.Add(CharacterCreationFinalizationBlockers.BuildMethodUnsupported);
        if (blockers.Count != 0)
        {
            // No whole-build transaction exists for this ruleset/method. Loading
            // Priority domains cannot make it available and needlessly holds the
            // phone's owner admission gate ahead of the actual method's wizard.
            // Return only the fresh, workspace-bound capability rejection: empty
            // steps mean not evaluated, never completed or source-validated.
            string[] unavailableBlockers = Normalize(blockers);
            string unavailableDigest = CharacterCreationFinalizationDigest.Compute(new
            {
                Schema = "chummer.sr5.creation-finalization.authority.v1",
                ScopeUnavailable = true,
                workspace.Id,
                workspace.ContentRevision,
                workspace.SavedRevision,
                workspace.Document.RulesetId,
                RawCharacterXmlDigest = rawDigest,
                AuxiliaryStateDigest = workspace.Document.AuxiliaryStateDigest,
                summary.BuildMethod,
                Blockers = unavailableBlockers
            });
            var unavailableState = new CharacterCreationFinalizationState(
                CharacterCreationFinalizationSchemas.StateV1,
                new CharacterCreationFinalizationBinding(workspace.Id, workspace.ContentRevision,
                    workspace.SavedRevision, rawDigest, workspace.Document.AuxiliaryStateDigest,
                    summary.BuildMethod, unavailableDigest),
                CharacterCreated: false,
                Steps: [],
                unavailableBlockers,
                CanReview: false,
                lastReceipt,
                SnapshotDigest: string.Empty);
            unavailableState = unavailableState with
            {
                SnapshotDigest = CharacterCreationFinalizationDigest.Compute(unavailableState)
            };
            return new Evaluation(CharacterCreationFinalizationOutcomes.Blocked,
                workspace, unavailableState, unavailableBlockers);
        }
        CharacterCreationBootstrapBinding? bootstrap = workspace.Document.AuxiliaryState
            .CharacterCreationBootstrapBinding;
        if (bootstrap is null
            || bootstrap.WorkspaceId != workspace.Id
            || !string.Equals(bootstrap.BuildMethod, summary.BuildMethod, StringComparison.Ordinal))
            blockers.Add(CharacterCreationFinalizationBlockers.BootstrapBindingRequired);

        CharacterCreationFoundationResult<CharacterCreationPrerequisiteState> prerequisites =
            _prerequisites.Load(new CharacterCreationPrerequisiteLoadRequest(workspace.Id));
        // Readiness does not need choice catalogs for drafts that do not exist.
        // Missing drafts still produce required, incomplete steps below; this
        // never supplies a snapshot, source anchors, or an actionable plan.
        // Existing drafts always take the full fresh authority path, including
        // magic drafts on Mundane characters (which must still be validated).
        WorkspaceDocumentAuxiliaryState auxiliary = workspace.Document.AuxiliaryState;
        CharacterCreationFoundationResult<CharacterCreationAttributesState> attributes =
            auxiliary.CharacterCreationAttributesDraft is null
                ? new(CharacterCreationFoundationOutcomes.Blocked, null,
                    [CharacterCreationFinalizationBlockers.AttributesDraftRequired])
                : _attributes.Load(new CharacterCreationAttributesLoadRequest(workspace.Id));
        CharacterCreationFoundationResult<CharacterCreationSkillsState> skills =
            auxiliary.CharacterCreationSkillsDraft is null
                ? new(CharacterCreationFoundationOutcomes.Blocked, null,
                    [CharacterCreationFinalizationBlockers.SkillsDraftRequired])
                : _skills.Load(new CharacterCreationSkillsLoadRequest(workspace.Id));
        CharacterCreationFoundationResult<CharacterCreationQualitiesState> qualities =
            auxiliary.CharacterCreationQualitiesDraft is null
                ? new(CharacterCreationFoundationOutcomes.Blocked, null,
                    [CharacterCreationFinalizationBlockers.QualitiesDraftRequired])
                : _qualities.Load(new CharacterCreationQualitiesLoadRequest(workspace.Id));
        CharacterCreationFoundationResult<CharacterCreationMagicResonanceState> magic =
            auxiliary.CharacterCreationMagicResonanceDraft is null
                ? new(CharacterCreationFoundationOutcomes.Blocked, null,
                    [CharacterCreationFinalizationBlockers.MagicResonanceDraftRequired])
                : _magicResonance.Load(new CharacterCreationMagicResonanceLoadRequest(workspace.Id));
        bool magicRequired = !CharacterCreationFinalizationProjector.IsMundaneTalent(
            prerequisites.Value?.PendingDraft);
        CharacterCreationResourcesResult<CharacterCreationResourcesState> resources =
            auxiliary.CharacterCreationResourcesDraft is null
                ? new(CharacterCreationResourcesOutcomes.Blocked, null,
                    [CharacterCreationFinalizationBlockers.ResourcesDraftRequired])
                : _resources.Load(new CharacterCreationResourcesLoadRequest(workspace.Id));
        CharacterCreationGearResult<CharacterCreationGearState> gear =
            auxiliary.CharacterCreationGearDraft is null
                ? new(CharacterCreationGearOutcomes.Blocked, null,
                    [CharacterCreationFinalizationBlockers.GearDraftRequired])
                : _gear.Load(new CharacterCreationGearLoadRequest(workspace.Id));

        string[] prerequisiteFinalizationBlockers = prerequisites.Blockers
            .Where(static blocker => !string.Equals(
                blocker,
                CharacterCreationPrerequisiteBlockers.DependentAttributesDraftExists,
                StringComparison.Ordinal))
            .ToArray();
        blockers.AddRange(prerequisiteFinalizationBlockers);
        blockers.AddRange(attributes.Blockers);
        blockers.AddRange(skills.Blockers);
        blockers.AddRange(qualities.Blockers);
        if (magicRequired || magic.Value?.PendingDraft is not null)
            blockers.AddRange(magic.Blockers);
        blockers.AddRange(resources.Blockers);
        blockers.AddRange(gear.Blockers);
        if (!TryValidateCurrentLoadout(workspace, out var loadoutBlockers))
            blockers.AddRange(loadoutBlockers);
        var steps = new[]
        {
            Step(CharacterCreationWizardStepIds.Method, prerequisites.Value?.PendingDraft,
                prerequisiteFinalizationBlockers, prerequisites.Value?.PendingDraft?.SourceAnchorIds,
                CharacterCreationFinalizationBlockers.PrerequisiteDraftRequired),
            Step(CharacterCreationWizardStepIds.Attributes, attributes.Value?.PendingDraft,
                attributes.Blockers, attributes.Value?.PendingDraft?.SourceAnchorIds,
                CharacterCreationFinalizationBlockers.AttributesDraftRequired),
            Step(CharacterCreationWizardStepIds.Skills, skills.Value?.PendingDraft,
                skills.Blockers, skills.Value?.PendingDraft?.SourceAnchorIds,
                CharacterCreationFinalizationBlockers.SkillsDraftRequired),
            Step(CharacterCreationWizardStepIds.Qualities, qualities.Value?.PendingDraft,
                qualities.Blockers, qualities.Value?.PendingDraft?.SourceAnchorIds,
                CharacterCreationFinalizationBlockers.QualitiesDraftRequired),
            magicRequired
                ? Step(CharacterCreationWizardStepIds.MagicResonance, magic.Value?.PendingDraft,
                    magic.Blockers, magic.Value?.PendingDraft?.SourceAnchorIds,
                    CharacterCreationFinalizationBlockers.MagicResonanceDraftRequired)
                : OptionalCompleteStep(
                    CharacterCreationWizardStepIds.MagicResonance,
                    prerequisites.Value?.PendingDraft?.TalentSelection?.SourceAnchorIds),
            Step(CharacterCreationWizardStepIds.Resources, resources.Value?.PendingDraft,
                resources.Blockers, resources.Value?.PendingDraft?.SourceAnchorIds,
                CharacterCreationFinalizationBlockers.ResourcesDraftRequired),
            Step("gear", gear.Value?.PendingDraft,
                gear.Blockers, gear.Value?.PendingDraft?.FinalizationContribution.SourceAnchorIds,
                CharacterCreationFinalizationBlockers.GearDraftRequired)
        };
        foreach (CharacterCreationFinalizationStep step in steps)
            blockers.AddRange(step.Blockers);

        if (!TryLoadCarryoverPolicy(workspace, out var carryoverPolicy))
            blockers.Add(CharacterCreationFinalizationBlockers.CarryoverPolicyUnavailable);
        if (!TryLoadStartingCashOptions(workspace, out var startingCashSources, out var lifestyles))
            blockers.Add(CharacterCreationFinalizationBlockers.StartingCashUnavailable);
        var startingCashSource = startingCashSources.FirstOrDefault();
        _ = CharacterCreationFinalizationProjector.TryProject(
            workspace,
            out _, out _, out _, out _, out _, out _, out string[] projectionBlockers,
            carryoverPolicy, startingCash: null, skillsState: skills.Value);
        if (!TryLoadCarryoverPolicy(workspace, out var observedCarryover)
            || !SameCarryover(carryoverPolicy, observedCarryover))
            blockers.Add(CharacterCreationFinalizationBlockers.CarryoverPolicyUnavailable);
        // Load checks readiness only; it must not choose a roll to fabricate an
        // actionable plan. Review below requires the user's source-bound choice.
        blockers.AddRange(projectionBlockers.Where(value => value != CharacterCreationFinalizationBlockers.StartingCashChoiceRequired));
        string[] normalizedBlockers = Normalize(blockers);
        string authorityDigest = CharacterCreationFinalizationDigest.Compute(new
        {
            Schema = "chummer.sr5.creation-finalization.authority.v1",
            workspace.Id,
            workspace.ContentRevision,
            workspace.SavedRevision,
            RawCharacterXmlDigest = rawDigest,
            AuxiliaryStateDigest = workspace.Document.AuxiliaryStateDigest,
            summary.BuildMethod,
            PrerequisiteSnapshotDigest = prerequisites.Value?.SnapshotDigest,
            AttributesSnapshotDigest = attributes.Value?.SnapshotDigest,
            SkillsSnapshotDigest = skills.Value?.SnapshotDigest,
            QualitiesSnapshotDigest = qualities.Value?.SnapshotDigest,
            MagicSnapshotDigest = magicRequired
                ? magic.Value?.SnapshotDigest
                : "not-applicable:mundane",
            ResourcesSnapshotDigest = resources.Value?.SnapshotDigest,
            GearSnapshotDigest = gear.Value?.SnapshotDigest,
            CarryoverPolicyDigest = carryoverPolicy?.AuthorityDigest,
            StartingCashSourceDigest = startingCashSource?.AuthorityDigest,
            LifestylesAuthorityDigest = lifestyles?.AuthorityDigest
        });
        var binding = new CharacterCreationFinalizationBinding(
            workspace.Id,
            workspace.ContentRevision,
            workspace.SavedRevision,
            rawDigest,
            workspace.Document.AuxiliaryStateDigest,
            summary.BuildMethod,
            authorityDigest);
        var state = new CharacterCreationFinalizationState(
            CharacterCreationFinalizationSchemas.StateV1,
            binding,
            CharacterCreated: false,
            steps,
            normalizedBlockers,
            CanReview: normalizedBlockers.Length == 0,
            lastReceipt,
            SnapshotDigest: string.Empty)
        {
            StartingCashSource = startingCashSource,
            StartingCashSources = workspace.Document.AuxiliaryState.CharacterCreationLifestylesDraft is null
                ? null : startingCashSources
        };
        state = state with
        {
            SnapshotDigest = CharacterCreationFinalizationDigest.Compute(
                state with { SnapshotDigest = string.Empty })
        };
        return new Evaluation(
            state.CanReview
                ? CharacterCreationFinalizationOutcomes.Available
                : CharacterCreationFinalizationOutcomes.Blocked,
            workspace,
            state,
            normalizedBlockers)
        {
            CarryoverPolicy = carryoverPolicy,
            StartingCashSource = startingCashSource,
            StartingCashSources = startingCashSources,
            Lifestyles = lifestyles,
            SkillsState = skills.Value,
            QualitiesRead = auxiliary.CharacterCreationQualitiesDraft is null ? null : qualities,
            MagicRead = auxiliary.CharacterCreationMagicResonanceDraft is null ? null : magic
        };
    }

    // Historical projection uses the receipted selected source closure. New
    // decisions additionally require the current catalogue and funding source,
    // including one last observation immediately before the atomic transition.
    private bool TryValidateCurrentLoadout(WorkspaceStoredDocument workspace, out string[] blockers)
    {
        var state = workspace.Document.AuxiliaryState;
        blockers = [];
        if (state.CharacterCreationLoadoutDraft is null && state.CharacterCreationLoadoutReceipts is null)
            return true;
        var loaded = CharacterCreationLoadoutCompletionService.LoadFromObservation(workspace, _sourceData, true);
        if (loaded.Value is not { } inputs)
        {
            blockers = loaded.Blockers.ToArray();
            return false;
        }
        var context = _sourceData.TryCreateContext(workspace.Document.Content);
        if (state.CharacterCreationBootstrapBinding is not { } bootstrap
            || state.CharacterCreationResourcesDraft is not { } funding
            || inputs.Authority.RulesetId != workspace.Document.RulesetId
            || inputs.Authority.SettingsProfileId != bootstrap.SettingsProfileId
            || inputs.Authority.ProfileDigest != bootstrap.RawProfileInputsDigest
            || context is null || !context.TryResolveCreationResourcesAuthority(out var resources)
            || !CharacterCreationResourcesRules.IsValidAuthority(resources)
            || resources.AuthorityDigest != funding.AuthorityDigest
            || resources.SettingsProfileId != inputs.Authority.SettingsProfileId
            || resources.ProfileDigest != inputs.Authority.ProfileDigest
            || !context.TryResolveCreationLoadoutAuthority(out var observed)
            || observed.AuthorityDigest != inputs.Authority.AuthorityDigest)
        {
            blockers = [CharacterCreationLoadoutCompletionSchemas.SnapshotConflict];
            return false;
        }
        return true;
    }

    private bool TryLoadStartingCash(WorkspaceStoredDocument workspace,
        out CharacterCreationStartingNuyenSource? source, out CharacterCreationLifestylesAuthority? lifestyles,
        string? requestedDigest = null)
    {
        source = null;
        if (!TryLoadStartingCashOptions(workspace, out var options, out lifestyles)) return false;
        source = requestedDigest is null ? options.FirstOrDefault()
            : options.SingleOrDefault(option => option.AuthorityDigest == requestedDigest);
        return source is not null;
    }

    private bool TryLoadStartingCashOptions(WorkspaceStoredDocument workspace,
        out CharacterCreationStartingNuyenSource[] sources, out CharacterCreationLifestylesAuthority? lifestyles)
    {
        sources = []; lifestyles = null;
        try
        {
            var bootstrap = workspace.Document.AuxiliaryState.CharacterCreationBootstrapBinding;
            if (bootstrap is null || bootstrap.BindingDigest != CharacterCreationBootstrapBindingDigest.Compute(bootstrap)) return false;
            var context = _sourceData.TryCreateContext(workspace.Document.Content);
            if (context is null) return false;
            var draft = workspace.Document.AuxiliaryState.CharacterCreationLifestylesDraft;
            CharacterCreationLifestylesAuthority authority;
            if (draft is not null)
            {
                if (!CharacterCreationLifestylesDraftRules.TryLoad(workspace, _sourceData, out _, out _, out authority)) return false;
            }
            else if (!context.TryResolveCreationLifestylesAuthority(out authority)) return false;
            var selectedIds = draft is { Lifestyles.Count: > 0 }
                ? draft.Lifestyles.Select(selection => (Guid?)authority.LifestyleOptions.Single(row =>
                    row.OptionId == selection.BaseLifestyleOptionId).SourceId).Distinct().ToArray()
                : new Guid?[] { null };
            var admitted = new List<CharacterCreationStartingNuyenSource>();
            foreach (Guid? id in selectedIds)
            {
                if (!Resolve(id, out var candidate) || candidate is null
                    || candidate.SettingsProfileId != bootstrap.SettingsProfileId
                    || candidate.RawProfileInputsDigest != bootstrap.RawProfileInputsDigest
                    || !CharacterCreationFinalizationStartingCashRules.SourcesMatch(candidate, authority)
                    || !Resolve(id, out var observed) || observed?.AuthorityDigest != candidate.AuthorityDigest) return false;
                admitted.Add(candidate);
            }
            CharacterCreationLifestylesAuthority finalAuthority;
            if (draft is not null)
            {
                if (!CharacterCreationLifestylesDraftRules.TryLoad(workspace, _sourceData, out _, out _, out finalAuthority)) return false;
            }
            else if (!context.TryResolveCreationLifestylesAuthority(out finalAuthority)) return false;
            if (finalAuthority.AuthorityDigest != authority.AuthorityDigest) return false;
            // Chummer5 defaults to the greatest expected cash, while allowing
            // another owned tier. Multiplication by the common 3.5 is unnecessary.
            sources = admitted.OrderByDescending(row => checked(row.Dice * row.Multiplier))
                .ThenBy(row => row.SourceId, StringComparer.Ordinal).ToArray();
            lifestyles = authority;
            return true;

            bool Resolve(Guid? id, out CharacterCreationStartingNuyenSource? value) => id is { } selected
                ? context.TryResolveCreationPriorityStartingNuyen(selected, out value)
                : context.TryResolveCreationDefaultStartingNuyen(out value);
        }
        catch (Exception error) when (error is ArgumentException or FormatException or IOException
            or InvalidOperationException or UnauthorizedAccessException or System.Xml.XmlException or OverflowException)
        { return false; }
    }

    private bool TryLoadCarryoverPolicy(WorkspaceStoredDocument workspace,
        out CharacterCreationKarmaCarryoverPolicy? policy)
    {
        policy = null;
        try
        {
            var bootstrap = workspace.Document.AuxiliaryState.CharacterCreationBootstrapBinding;
            if (bootstrap is null
                || bootstrap.BindingDigest != CharacterCreationBootstrapBindingDigest.Compute(bootstrap)) return false;
            var context = _sourceData.TryCreateContext(workspace.Document.Content);
            if (context is null || !context.TryResolveCreationCarryoverPolicy(out var current)
                || !CharacterCreationKarmaFinalizationBudgetRules.IsValidPolicy(current)
                || current!.SettingsProfileId != bootstrap.SettingsProfileId
                || current.RawProfileInputsDigest != bootstrap.RawProfileInputsDigest
                || !context.TryResolveCreationCarryoverPolicy(out var final)
                || !SameCarryover(current, final)) return false;
            if (workspace.Document.AuxiliaryState.CharacterCreationContactsDraft is { } contacts
                && (!CharacterCreationContactsDraftRules.TryLoad(workspace, _sourceData, out var checkedContacts, out _)
                    || checkedContacts is null || !CharacterCreationContactsDraftRules.InputsMatch(contacts, checkedContacts)))
                return false;
            policy = current;
            return true;
        }
        catch (Exception error) when (error is ArgumentException or FormatException or IOException
            or InvalidOperationException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return false;
        }
    }

    private static bool SameCarryover(CharacterCreationKarmaCarryoverPolicy? expected,
        CharacterCreationKarmaCarryoverPolicy? observed) =>
        CharacterCreationKarmaFinalizationBudgetRules.IsValidPolicy(expected)
        && CharacterCreationKarmaFinalizationBudgetRules.IsValidPolicy(observed)
        && CharacterCreationFinalizationDigest.EqualsFixedTime(expected!.AuthorityDigest, observed!.AuthorityDigest);

    private sealed record ObservedReceipt(WorkspaceStoredDocument Workspace,
        CharacterCreationFinalizationReceiptLedgerEntry Entry);

    private ObservedReceipt? FindPersisted(
        CharacterWorkspaceId workspaceId,
        string idempotencyDigest)
    {
        WorkspaceStoreReadResult read = _store.Get(workspaceId);
        if (!read.Success || read.Value is not { } workspace)
            return null;
        var entry = CharacterCreationFinalizationReceiptLedgerIntegrity.Find(
            workspace.Document.AuxiliaryState.CharacterCreationFinalizationReceipts, idempotencyDigest);
        return entry is null ? null : new(workspace, entry);
    }

    private static CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt>
        ReplayOrConflict(
            CharacterCreationFinalizationReceiptLedgerEntry existing,
            string commandDigest, bool locallyReplayable) => locallyReplayable
            && CharacterCreationFinalizationDigest.EqualsFixedTime(
                existing.CommandDigest,
                commandDigest)
            ? new CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Replayed,
                existing.Receipt,
                [])
            : Blocked<CharacterCreationFinalizationReceipt>(
                CharacterCreationFinalizationOutcomes.Conflict,
                CharacterCreationFinalizationBlockers.IdempotencyConflict);

    private static CharacterCreationFinalizationStep Step<T>(
        string stepId,
        T? draft,
        IReadOnlyList<string> authorityBlockers,
        IReadOnlyList<string>? anchors,
        string missingBlocker)
        where T : class
    {
        string? digest = draft switch
        {
            CharacterCreationPrerequisiteDraft value => value.DraftDigest,
            CharacterCreationAttributesDraft value => value.DraftDigest,
            CharacterCreationSkillsDraft value => value.DraftDigest,
            CharacterCreationQualitiesDraft value => value.DraftDigest,
            CharacterCreationMagicResonanceDraft value => value.DraftDigest,
            CharacterCreationResourcesDraft value => value.DraftDigest,
            CharacterCreationGearDraft value => value.DraftDigest,
            _ => null
        };
        string[] blockers = Normalize(authorityBlockers.Concat(
            draft is null ? [missingBlocker] : Array.Empty<string>()));
        return new CharacterCreationFinalizationStep(
            stepId,
            IsRequired: true,
            IsComplete: draft is not null && blockers.Length == 0,
            digest,
            blockers,
            anchors?.Distinct(StringComparer.Ordinal).OrderBy(static item => item, StringComparer.Ordinal).ToArray()
                ?? []);
    }

    private static CharacterCreationFinalizationStep OptionalCompleteStep(
        string stepId,
        IReadOnlyList<string>? anchors) => new(
        stepId,
        IsRequired: false,
        IsComplete: true,
        DraftDigest: null,
        Blockers: [],
        SourceAnchorIds: anchors?.Distinct(StringComparer.Ordinal)
            .OrderBy(static item => item, StringComparer.Ordinal).ToArray() ?? []);

    private static bool BindingEquals(
        CharacterCreationFinalizationBinding left,
        CharacterCreationFinalizationBinding right) =>
        left.WorkspaceId == right.WorkspaceId
        && left.ContentRevision == right.ContentRevision
        && left.SavedRevision == right.SavedRevision
        && CharacterCreationFinalizationDigest.EqualsFixedTime(
            left.RawCharacterXmlDigest, right.RawCharacterXmlDigest)
        && string.Equals(left.AuxiliaryStateDigest, right.AuxiliaryStateDigest, StringComparison.Ordinal)
        && string.Equals(left.BuildMethod, right.BuildMethod, StringComparison.Ordinal)
        && CharacterCreationFinalizationDigest.EqualsFixedTime(
            left.AuthorityDigest, right.AuthorityDigest);

    private static string BindingConflict(
        CharacterCreationFinalizationBinding current,
        CharacterCreationFinalizationBinding requested)
    {
        if (current.WorkspaceId != requested.WorkspaceId
            || current.ContentRevision != requested.ContentRevision
            || current.SavedRevision != requested.SavedRevision)
            return CharacterCreationFinalizationBlockers.StaleWorkspaceRevision;
        if (!CharacterCreationFinalizationDigest.EqualsFixedTime(
                current.RawCharacterXmlDigest,
                requested.RawCharacterXmlDigest))
            return CharacterCreationFinalizationBlockers.StaleRawCharacterXmlDigest;
        if (!string.Equals(
                current.AuxiliaryStateDigest,
                requested.AuxiliaryStateDigest,
                StringComparison.Ordinal))
            return CharacterCreationFinalizationBlockers.StaleAuxiliaryStateDigest;
        return CharacterCreationFinalizationBlockers.AuthorityDigestMismatch;
    }

    internal static string ComputeCommandDigest(CharacterCreationFinalizationConfirmRequest request) =>
        request.StartingCash is not null ? CharacterCreationFinalizationDigest.Compute(new
        {
            Schema = "chummer.sr5.creation-finalization.command.v1",
            request.Binding, request.PreviewDigest, request.PlanDigest, ExplicitlyConfirmed = true,
            request.StartingCash
        }) : CharacterCreationFinalizationDigest.Compute(new
        {
            Schema = "chummer.sr5.creation-finalization.command.v1",
            request.Binding,
            request.PreviewDigest,
            request.PlanDigest,
            ExplicitlyConfirmed = true
        });

    private static bool IsValidIdempotencyKey(string? value) => value is not null
        && value.Length is >= 8 and <= 200
        && string.Equals(value, value.Trim(), StringComparison.Ordinal)
        && value.All(static character => !char.IsControl(character));

    private static CharacterCreationFinalizationResult<T> Blocked<T>(
        string outcome,
        params string[] blockers)
        where T : class => new(outcome, null, Normalize(blockers));

    private static string[] Normalize(IEnumerable<string> blockers) => blockers
        .Where(static blocker => !string.IsNullOrWhiteSpace(blocker))
        .Distinct(StringComparer.Ordinal)
        .OrderBy(static blocker => blocker, StringComparer.Ordinal)
        .ToArray();

    private sealed record Evaluation(
        string Outcome,
        WorkspaceStoredDocument? Workspace,
        CharacterCreationFinalizationState? State,
        string[] Blockers)
    {
        public CharacterCreationKarmaCarryoverPolicy? CarryoverPolicy { get; init; }
        public CharacterCreationStartingNuyenSource? StartingCashSource { get; init; }
        public CharacterCreationStartingNuyenSource[] StartingCashSources { get; init; } = [];
        public CharacterCreationLifestylesAuthority? Lifestyles { get; init; }
        public CharacterCreationSkillsState? SkillsState { get; init; }
        public CharacterCreationFoundationResult<CharacterCreationQualitiesState>? QualitiesRead { get; init; }
        public CharacterCreationFoundationResult<CharacterCreationMagicResonanceState>? MagicRead { get; init; }
    }
}
