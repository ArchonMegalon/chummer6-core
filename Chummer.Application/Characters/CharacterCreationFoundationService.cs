using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.LifeModules;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.LifeModules;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public sealed partial class CharacterCreationFoundationService : ICharacterCreationFoundationService,
    ICharacterCreationLifeModuleJourneyService
{
    private readonly IWorkspaceStore _workspaceStore;
    private readonly ICharacterFileQueries _characterFileQueries;
    private readonly ICharacterSourceDataResolver _sourceDataResolver;
    private readonly ILifeModulesCatalogService _lifeModulesCatalog;
    private readonly ICharacterCreationFoundationApplyAuthority _applyAuthority;

    public CharacterCreationFoundationService(
        IWorkspaceStore workspaceStore,
        ICharacterFileQueries characterFileQueries,
        ICharacterSourceDataResolver sourceDataResolver,
        ILifeModulesCatalogService lifeModulesCatalog,
        ICharacterCreationFoundationApplyAuthority applyAuthority)
    {
        _workspaceStore = workspaceStore;
        _characterFileQueries = characterFileQueries;
        _sourceDataResolver = sourceDataResolver;
        _lifeModulesCatalog = lifeModulesCatalog;
        _applyAuthority = applyAuthority;
    }

    public CharacterCreationFoundationResult<CharacterCreationFoundationState> Load(
        CharacterCreationFoundationLoadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        WorkspaceStoreReadResult read = _workspaceStore.Get(request.WorkspaceId);
        if (!read.Success || read.Value is not WorkspaceStoredDocument workspace)
            return ReadFailure<CharacterCreationFoundationState>(read);

        return BuildState(
            workspace,
            request.EnabledSources,
            sourceFilterApplied: request.EnabledSources is not null,
            out _, out _, out _, foundationDisplayOnly: true);
    }

    public CharacterCreationFoundationResult<CharacterCreationFoundationPreview> Preview(
        CharacterCreationFoundationPreviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        PreviewEvaluation evaluation = EvaluatePreview(request);
        return evaluation.Result;
    }

    // The evaluator supplies its isolated workspace and frozen source services.
    // This proves an existing draft's source semantics, never permission to write.
    internal IReadOnlyList<string> ValidateContinuationDraft(WorkspaceStoredDocument workspace)
        => ValidateContinuationDraft(workspace, null, false);

    private IReadOnlyList<string> ValidateContinuationDraft(WorkspaceStoredDocument workspace,
        IReadOnlyCollection<string>? sources, bool sourceFilterApplied)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        CharacterCreationFoundationDraftLedger? draft = workspace.Document.AuxiliaryState
            .CharacterCreationFoundationDraft;
        if (draft is null)
            return [CharacterCreationFoundationBlockers.PendingDraftInvalid];

        CharacterCreationFoundationResult<CharacterCreationFoundationState> stateResult =
            BuildState(workspace, sources, sourceFilterApplied);
        List<string> blockers = stateResult.Blockers
            .Where(IsContinuationSemanticBlocker)
            .ToList();
        if (stateResult.Value is not CharacterCreationFoundationState state
            || state.PendingDraft is null)
        {
            blockers.Add(CharacterCreationFoundationBlockers.PendingDraftInvalid);
        }
        else
        {
            PreviewEvaluation evaluation = EvaluatePreview(
                new CharacterCreationFoundationPreviewRequest(
                    state.Binding, draft.RequestedMetatype, draft.Selection, draft.FollowUpValues)
                { MetatypeIdentity = draft.MetatypeIdentity },
                workspace);
            blockers.AddRange(evaluation.Result.Blockers.Where(IsContinuationSemanticBlocker));
            if (evaluation.Context is not CharacterCreationFoundationAuthorityContext context
                || !CharacterCreationFoundationDraftLedgerIntegrity.HasSameLogicalPayload(
                    draft, CharacterCreationFoundationDraftApplyAuthority.BuildProposedLedger(context)))
            {
                blockers.Add(CharacterCreationFoundationBlockers.PendingDraftInvalid);
            }
        }

        return blockers.Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal).ToArray();
    }

    private static bool IsContinuationSemanticBlocker(string blocker) => blocker is not
        (CharacterCreationFoundationBlockers.WizardStatePersistenceAuthorityRequired
        or CharacterCreationFoundationBlockers.CharacterAlreadyCreated
        or CharacterCreationFoundationBlockers.PendingDraftDuplicate
        or CharacterCreationFoundationBlockers.FoundationLockedByJourney
        // Preview emits this when another draft revision cannot be allocated.
        or CharacterCreationFoundationBlockers.PendingDraftConflict);

    public CharacterCreationFoundationResult<CharacterCreationFoundationApplyReceipt> Confirm(
        CharacterCreationFoundationConfirmRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.ExplicitlyConfirmed)
        {
            return Blocked<CharacterCreationFoundationApplyReceipt>(
                CharacterCreationFoundationOutcomes.Invalid,
                CharacterCreationFoundationBlockers.ExplicitConfirmationRequired);
        }

        if (_workspaceStore.Get(request.Binding.WorkspaceId).Value?.Document.AuxiliaryState
            .CharacterCreationFoundationDraft?.AdditionalModules is { Count: > 0 })
            return Blocked<CharacterCreationFoundationApplyReceipt>(
                CharacterCreationFoundationOutcomes.Conflict,
                CharacterCreationFoundationBlockers.FoundationLockedByJourney);

        PreviewEvaluation evaluation = EvaluatePreview(new CharacterCreationFoundationPreviewRequest(
            Binding: request.Binding,
            RequestedMetatype: request.RequestedMetatype,
            Selection: request.Selection,
            FollowUpValues: request.FollowUpValues) { MetatypeIdentity = request.MetatypeIdentity });
        if (evaluation.Result.Value is not CharacterCreationFoundationPreview preview
            || evaluation.Context is not CharacterCreationFoundationAuthorityContext context)
        {
            return new CharacterCreationFoundationResult<CharacterCreationFoundationApplyReceipt>(
                Outcome: evaluation.Result.Outcome,
                Value: null,
                Blockers: evaluation.Result.Blockers);
        }

        if (!DigestEquals(preview.PreviewDigest, request.PreviewDigest))
        {
            return Blocked<CharacterCreationFoundationApplyReceipt>(
                CharacterCreationFoundationOutcomes.Conflict,
                CharacterCreationFoundationBlockers.PreviewDigestMismatch);
        }

        if (!preview.CanConfirm || !preview.CanApply || preview.AuthorityBlockers.Count > 0)
        {
            return new CharacterCreationFoundationResult<CharacterCreationFoundationApplyReceipt>(
                Outcome: CharacterCreationFoundationOutcomes.Blocked,
                Value: null,
                Blockers: preview.AuthorityBlockers);
        }

        context = context with
        {
            OriginDecisionCommand = request.OriginDecisionCommand,
            OriginDecisionStep = request.OriginDecisionStep,
            OriginEffectContributions = request.OriginDecisionCommand is not null
                && CompileEffectReview(context.Workspace,
                    CharacterCreationFoundationDraftApplyAuthority.BuildProposedLedger(context),
                    context.Nationality, context.NationalityVersion).Value is { } compilation
                ? CharacterCreationFoundationEffectCompiler.ReviewContributions(compilation) : null,
            OriginContinuation = (workspace, seed) =>
                CharacterCreationFoundationLifeModuleDecisionAuthority.BuildContinuationStep(this, workspace, seed)
        };
        return _applyAuthority.ApplyAndCheckpoint(context, preview.PreviewDigest);
    }

    public CharacterCreationFoundationResult<CharacterCreationFoundationFinalizationPreview>
        PreviewFinalization(CharacterCreationFoundationFinalizationPreviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return EvaluateFinalization(request);
    }

    public CharacterCreationFoundationResult<CharacterCreationFoundationFinalizationReceipt>
        ConfirmFinalization(CharacterCreationFoundationFinalizationConfirmRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.ExplicitlyConfirmed)
        {
            return Blocked<CharacterCreationFoundationFinalizationReceipt>(
                CharacterCreationFoundationOutcomes.Invalid,
                CharacterCreationFoundationBlockers.ExplicitConfirmationRequired);
        }

        // Recovery is checked under the same owner/path lease before reading
        // current sources: a committed command must never be applied twice.
        return _workspaceStore is ICharacterCreationLifeModuleFinalizationAtomicCommitCapability capability
            ? capability.CommitLifeModuleFinalization(request, _sourceDataResolver, _lifeModulesCatalog, _characterFileQueries)
            : Blocked<CharacterCreationFoundationFinalizationReceipt>(CharacterCreationFoundationOutcomes.Blocked,
                CharacterCreationFinalizationBlockers.AtomicPersistenceRequired);
    }

    private CharacterCreationFoundationResult<CharacterCreationFoundationFinalizationPreview>
        EvaluateFinalization(CharacterCreationFoundationFinalizationPreviewRequest request)
        => PrepareFinalization(request, out _);

    internal CharacterCreationFoundationResult<CharacterCreationFoundationFinalizationPreview>
        PrepareFinalization(CharacterCreationFoundationFinalizationPreviewRequest request,
            out CharacterCreationLifeModuleFinalizationAuthority? prepared)
    {
        prepared = null;
        WorkspaceStoreReadResult read = _workspaceStore.Get(request.Binding.WorkspaceId);
        if (!read.Success || read.Value is not WorkspaceStoredDocument workspace)
            return ReadFailure<CharacterCreationFoundationFinalizationPreview>(read);
        if (workspace.ContentRevision != request.Binding.ContentRevision
            || workspace.SavedRevision != request.Binding.SavedRevision)
        {
            return Blocked<CharacterCreationFoundationFinalizationPreview>(
                CharacterCreationFoundationOutcomes.Conflict,
                CharacterCreationFoundationBlockers.StaleWorkspaceRevision);
        }

        CharacterCreationFoundationResult<CharacterCreationFoundationState> stateResult =
            BuildState(
                workspace,
                request.Binding.SourceFilterApplied
                    ? request.Binding.EnabledSources
                    : null,
                request.Binding.SourceFilterApplied,
                out IReadOnlyList<LifeModuleLegalOptionDto> capturedModules,
                out string capturedCatalogDigest, out _, requireDraftPersistence: false);
        if (stateResult.Value is not CharacterCreationFoundationState state)
        {
            return new CharacterCreationFoundationResult<CharacterCreationFoundationFinalizationPreview>(
                stateResult.Outcome,
                null,
                stateResult.Blockers);
        }
        if (!DigestEquals(
                state.Binding.RawCharacterXmlDigest,
                request.Binding.RawCharacterXmlDigest)
            || !string.Equals(
                request.Binding.CharacterDigestSemantics,
                CharacterCreationFoundationDigestSemantics.RawCharacterXmlSha256,
                StringComparison.Ordinal))
        {
            return Blocked<CharacterCreationFoundationFinalizationPreview>(
                CharacterCreationFoundationOutcomes.Conflict,
                CharacterCreationFoundationBlockers.StaleRawCharacterXmlDigest);
        }
        if (!DigestEquals(state.Binding.SourceDigest, request.Binding.SourceDigest)
            || !string.Equals(
                request.Binding.SourceDigestSemantics,
                CharacterCreationFoundationDigestSemantics.RawSourceInputsSha256,
                StringComparison.Ordinal)
            || !state.Binding.EnabledSources.SequenceEqual(
                request.Binding.EnabledSources,
                StringComparer.Ordinal))
        {
            return Blocked<CharacterCreationFoundationFinalizationPreview>(
                CharacterCreationFoundationOutcomes.Conflict,
                CharacterCreationFoundationBlockers.SourceDigestConflict);
        }

        CharacterCreationFoundationDraftLedger? draft = state.PendingDraft;
        if (draft is null)
        {
            return Blocked<CharacterCreationFoundationFinalizationPreview>(
                CharacterCreationFoundationOutcomes.Blocked,
                CharacterCreationFoundationBlockers.PendingDraftInvalid);
        }
        if (draft.DraftRevision != request.DraftRevision)
        {
            return Blocked<CharacterCreationFoundationFinalizationPreview>(
                CharacterCreationFoundationOutcomes.Conflict,
                CharacterCreationFoundationBlockers.FinalizationDraftRevisionConflict);
        }
        if (!DigestEquals(draft.DraftDigest, request.DraftDigest))
        {
            return Blocked<CharacterCreationFoundationFinalizationPreview>(
                CharacterCreationFoundationOutcomes.Conflict,
                CharacterCreationFoundationBlockers.FinalizationDraftDigestConflict);
        }

        LifeModuleLegalOptionDto? module = state.NationalityOptions.FirstOrDefault(option =>
            string.Equals(option.ModuleId, draft.Selection.ModuleId, StringComparison.Ordinal));
        LifeModuleVersionProjectionDto? version = module?.Versions.FirstOrDefault(item =>
            string.Equals(item.VersionId, draft.Selection.VersionId, StringComparison.Ordinal));
        bool versionMatches = module is not null
                              && (module.Versions.Count == 0
                                  ? string.IsNullOrWhiteSpace(draft.Selection.VersionId)
                                  : version is not null);
        if (module is null || !versionMatches)
        {
            return Blocked<CharacterCreationFoundationFinalizationPreview>(
                CharacterCreationFoundationOutcomes.Conflict,
                CharacterCreationFoundationBlockers.FinalizationEffectLedgerConflict);
        }

        CharacterCreationFoundationSkillSourceAuthority? skills = null;
        CharacterCreationFoundationQualitySourceAuthority? qualities = null;
        CharacterCreationFoundationQualityLevelSourceAuthority? qualityLevels = null;
        string sourceContextDigest = string.Empty;
        ICharacterSourceDataContext? sourceContext = _sourceDataResolver.TryCreateContext(workspace.Document.Content);
        bool hasEffectSources = sourceContext is not null
            && sourceContext.TryResolveCreationFoundationEffectSources(out CharacterCreationFoundationEffectSources? sources)
            && sources is not null
            && sources.TryCreateAuthorities(out skills, out qualities, out qualityLevels, out sourceContextDigest);
        CharacterCreationFoundationEffectCompilation compilation =
            CharacterCreationFoundationEffectCompiler.Compile(
                workspace.Document.RulesetId,
                draft,
                module,
                version,
                skills,
                qualities,
                sourceContextDigest,
                qualityLevels);
        CharacterCreationLifeModuleSequenceCompilation sequence = CompileModuleSequence(
            workspace.Document.RulesetId, capturedModules, draft, compilation, skills, qualities,
            qualityLevels, sourceContextDigest, request.QualityInstanceValues);
        var writePlan = CharacterCreationFoundationLifeModuleQualityWritePlanner.BuildSequence(
            workspace.Document.RulesetId, workspace.Document.Content, draft, sequence, capturedModules,
            _lifeModulesCatalog.ReadSourceBytes(capturedCatalogDigest), capturedCatalogDigest, skills, qualities, qualityLevels);
        CharacterCreationLifeModuleMetatypeWritePlanResult? metatypePlan = null;
        if (writePlan.Plan is { } effects && sourceContext is not null
            && ResolveMetatypeOption(state.MetatypeOptions, draft.RequestedMetatype, new List<string>(), draft.MetatypeIdentity) is { } selectedMetatype)
            metatypePlan = CharacterCreationLifeModuleMetatypeWritePlanner.Build(workspace, draft, effects, selectedMetatype, sourceContext);
        CharacterCreationLifeModuleTalentWritePlanResult? talentPlan = null;
        if (writePlan.Plan is { } talentEffects && metatypePlan?.Plan is { } talentRacial && sourceContext is not null)
            talentPlan = CharacterCreationLifeModuleTalentWritePlanner.Build(workspace.Document.Content,
                talentEffects, talentRacial, request.TalentSelection, sourceContext);
        CharacterCreationLifeModuleAttributeQuoteResult? attributes = null;
        if (writePlan.Plan is { } attributeEffects && metatypePlan?.Plan is { } racial && sourceContext is not null)
            attributes = sourceContext.TryResolveCreationAttributePolicy(out var attributePolicy) && attributePolicy is not null
                ? CharacterCreationLifeModulePixieAttributes10679.Evaluate(workspace.Document.Content, attributeEffects, racial,
                    attributePolicy, request.AttributePurchases, talentPlan?.Plan)
                : new(null, [CharacterCreationAttributesBlockers.AuthorityUnavailable]);
        CharacterCreationLifeModuleSkillsQuoteResult? skillQuote = null;
        if (writePlan.Plan is { } skillEffects && metatypePlan?.Plan is { } skillRacial
            && talentPlan?.Plan is { } skillTalent && attributes?.Quote is { } skillAttributes && sourceContext is not null)
            skillQuote = CharacterCreationLifeModuleSkillsRules.Evaluate(workspace.Document.Content, skillEffects,
                skillRacial, skillTalent, skillAttributes, request.SkillSelection, sourceContext);
        CharacterCreationLifeModuleResourcesQuoteResult? resourceQuote = null;
        if (writePlan.Plan is { } resourceEffects && metatypePlan?.Plan is { } resourceRacial
            && talentPlan?.Plan is { } resourceTalent && attributes?.Quote is { } resourceAttributes
            && skillQuote?.Quote is { } resourceSkills && sourceContext is not null && state.LifeModuleBudget.IsExact)
            resourceQuote = CharacterCreationLifeModuleResourcesRules.Evaluate(workspace.Document.Content, resourceEffects,
                resourceRacial, resourceTalent, resourceAttributes, resourceSkills, state.LifeModuleBudget.Total,
                request.KarmaResourceInvestment, sourceContext);
        CharacterCreationLifeModuleGearQuoteResult? gearQuote = null;
        if (writePlan.Plan is { } gearEffects && metatypePlan?.Plan is { } gearRacial
            && talentPlan?.Plan is { } gearTalent && attributes?.Quote is { } gearAttributes
            && skillQuote?.Quote is { } gearSkills && resourceQuote?.Quote is { } gearResources
            && sourceContext is not null && state.LifeModuleBudget.IsExact)
            gearQuote = CharacterCreationLifeModuleGearRules.Evaluate(workspace.Document.Content, gearEffects, gearRacial,
                gearTalent, gearAttributes, gearSkills, gearResources, state.LifeModuleBudget.Total, request.GearSelection, sourceContext);
        CharacterCreationLifeModuleLifestylesQuoteResult? lifestyles = null;
        if (writePlan.Plan is { } lifestyleEffects && metatypePlan?.Plan is { } lifestyleRacial
            && talentPlan?.Plan is { } lifestyleTalent && attributes?.Quote is { } lifestyleAttributes
            && skillQuote?.Quote is { } lifestyleSkills && resourceQuote?.Quote is { } lifestyleResources
            && gearQuote?.Quote is { } lifestyleGear && sourceContext is not null && state.LifeModuleBudget.IsExact)
            lifestyles = CharacterCreationLifeModuleLifestylesRules.Evaluate(workspace.Document.Content, lifestyleEffects,
                lifestyleRacial, lifestyleTalent, lifestyleAttributes, lifestyleSkills, lifestyleResources, lifestyleGear,
                state.LifeModuleBudget.Total, request.LifestyleSelection, request.StartingLifestyleId, sourceContext);
        CharacterCreationLifeModuleContactsQuoteResult? contacts = null;
        if (writePlan.Plan is { } contactEffects && metatypePlan?.Plan is { } contactRacial
            && talentPlan?.Plan is { } contactTalent && attributes?.Quote is { } contactAttributes
            && skillQuote?.Quote is { } contactSkills && resourceQuote?.Quote is { } contactResources
            && sourceContext is not null && state.LifeModuleBudget.IsExact)
            contacts = CharacterCreationLifeModuleContactsRules.Evaluate(workspace.Document.Content, contactEffects,
                contactRacial, contactTalent, contactAttributes, contactSkills, contactResources,
                state.LifeModuleBudget.Total, request.ContactSelection, sourceContext);
        CharacterCreationLifeModuleMagicResult? magic = null;
        if (writePlan.Plan is { } magicEffects && metatypePlan?.Plan is { } magicRacial
            && talentPlan?.Plan is { } magicTalent && attributes?.Quote is { } magicAttributes
            && skillQuote?.Quote is { } magicSkills && resourceQuote?.Quote is { } magicResources
            && contacts?.Quote is { } magicContacts && sourceContext is not null && state.LifeModuleBudget.IsExact)
            magic = CharacterCreationLifeModuleMagicRules.Evaluate(workspace.Document.Content, magicEffects, magicRacial,
                magicTalent, magicAttributes, magicSkills, magicResources, magicContacts, state.LifeModuleBudget.Total,
                request.MagicSelection, sourceContext);
        CharacterCreationLifeModuleFinalizationBudgetResult? finalBudget = null;
        if (writePlan.Plan is { } finalEffects && metatypePlan?.Plan is { } finalRacial
            && talentPlan?.Plan is { } finalTalent && attributes?.Quote is { } finalAttributes
            && skillQuote?.Quote is { } finalSkills && resourceQuote?.Quote is { } finalResources
            && gearQuote?.Quote is { } finalGear && lifestyles?.Quote is { } finalLifestyles
            && contacts?.Quote is { } finalContacts && magic?.Quote is { } finalMagic
            && sourceContext is not null && state.LifeModuleBudget.IsExact)
            finalBudget = CharacterCreationLifeModuleFinalizationBudgetRules.Evaluate(workspace.Document.Content,
                finalEffects, finalRacial, finalTalent, finalAttributes, finalSkills, finalResources, finalGear,
                finalLifestyles, finalContacts, finalMagic, state.LifeModuleBudget.Total, request.StartingNuyenDiceTotal, sourceContext);
        CharacterCreationFinalizationPlan? characterPlan = null;
        CharacterCreationLifeModuleCharacterParts? preparedParts = null;
        bool characterProjectionFailed = false;
        if (finalBudget?.Quote is { } finances && writePlan.Plan is { } appliedEffects && metatypePlan?.Plan is { } appliedRacial
            && talentPlan?.Plan is { } appliedTalent && attributes?.Quote is { } appliedAttributes
            && skillQuote is { Catalog: { } appliedCatalog, Quote: { } appliedSkills }
            && resourceQuote?.Quote is { } appliedResources && gearQuote is { Authority: { } appliedGearAuthority, Quote: { } appliedGear }
            && lifestyles is { Authority: { } appliedLifestyleAuthority, Quote: { } appliedLifestyles }
            && contacts?.Quote is { } appliedContacts && magic is { Catalog: { } appliedMagicCatalog, Quote: { } appliedMagic })
        {
            var parts = new CharacterCreationLifeModuleCharacterParts(appliedEffects, appliedRacial, appliedTalent,
                appliedAttributes, appliedCatalog, appliedSkills, appliedResources, appliedGearAuthority, appliedGear,
                appliedLifestyleAuthority, appliedLifestyles, appliedContacts, appliedMagicCatalog, appliedMagic, finances);
            if (CharacterCreationLifeModuleCharacterProjector.TryProject(workspace.Document.Content, parts, out var projected))
            {
                var binding = new CharacterCreationFinalizationBinding(workspace.Id, workspace.ContentRevision, workspace.SavedRevision,
                    state.Binding.RawCharacterXmlDigest, workspace.Document.AuxiliaryStateDigest, CharacterCreationBuildMethods.LifeModules,
                    projected!.ComponentsDigest);
                var anchors = projected.Deltas.SelectMany(row => row.SourceAnchorIds).Concat(finances.SourceAnchorIds)
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                characterPlan = new(CharacterCreationFinalizationSchemas.PlanV1, binding, projected.Deltas,
                    finances.KarmaCarried, appliedResources.NuyenFromKarma, finances.CareerNuyen, anchors,
                    projected.RawCharacterXmlDigest, string.Empty);
                characterPlan = characterPlan with { PlanDigest = CharacterCreationFinalizationDigest.Compute(characterPlan) };
                preparedParts = parts;
            }
            else characterProjectionFailed = true;
        }
        bool attributeBudgetExceeded = attributes?.Quote is { } attributeQuote && writePlan.Plan is { } budgetEffects
            && metatypePlan?.Plan is { } budgetRacial && state.LifeModuleBudget.IsExact
            && attributeQuote.KarmaUsed + budgetEffects.ModuleKarmaCost + budgetRacial.Metatype.KarmaCost
                + (talentPlan?.Plan?.Talent.KarmaCost ?? 0) + (skillQuote?.Quote?.KarmaUsed ?? 0)
                + (resourceQuote?.QualityCosts?.KarmaAdjustmentAfterTalent ?? 0) > state.LifeModuleBudget.Total;
        string[] blockers = state.AuthorityBlockers
            .Concat(hasEffectSources ? [] : new[] { CharacterCreationFoundationBlockers.FinalizationRuntimeAuthorityRequired })
            // The whole-sequence planner independently replays every occurrence,
            // accounts for superseded pushtext/quality tiers and rejects all
            // unresolved effects. An isolated compiler cannot grant that authority.
            .Concat(writePlan.IsReady ? [] : compilation.Blockers)
            .Concat(writePlan.IsReady ? [] : sequence.Blockers)
            .Concat(writePlan.Blockers)
            .Concat(metatypePlan?.Blockers ?? [])
            .Concat(talentPlan?.Blockers ?? [])
            .Concat(attributes?.Blockers ?? [])
            .Concat(skillQuote?.Blockers ?? [])
            .Concat(resourceQuote?.Blockers ?? [])
            .Concat(gearQuote?.Blockers ?? [])
            .Concat(lifestyles?.Blockers ?? [])
            .Concat(contacts?.Blockers ?? [])
            .Concat(magic?.Blockers ?? [])
            .Concat(finalBudget?.Blockers ?? [])
            .Concat(characterProjectionFailed ? [CharacterCreationFoundationBlockers.FinalizationEffectUnsupported] : Array.Empty<string>())
            .Concat(attributeBudgetExceeded ? [CharacterCreationAttributesBlockers.GlobalKarmaExceeded] : Array.Empty<string>())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
        bool canApply = !state.CharacterCreated
                        && characterPlan is not null
                        && preparedParts is not null
                        && blockers.Length == 0;
        var preview = new CharacterCreationFoundationFinalizationPreview(
            Schema: CharacterCreationFoundationSchemas.FinalizationPreviewV1,
            Binding: state.Binding,
            Compilation: compilation,
            FinalizationBlocked: blockers,
            RequiresExplicitConfirmation: true,
            CanConfirm: canApply,
            CanApply: canApply,
            CharacterEffectsApplied: false,
            CharacterCreated: false,
            PreviewDigest: string.Empty)
        {
            ModuleSequence = sequence,
            EffectWriteSummary = writePlan.Plan?.Summary,
            MetatypeWriteSummary = metatypePlan?.Plan?.Summary,
            AttributeQuote = attributes?.Quote,
            TalentCatalog = talentPlan?.Catalog,
            TalentWriteSummary = talentPlan?.Plan?.Summary,
            SkillsCatalog = skillQuote?.Catalog,
            SkillsQuote = skillQuote?.Quote,
            ResourcesPolicy = resourceQuote?.Policy,
            ResourcesQuote = resourceQuote?.Quote,
            QualityCosts = resourceQuote?.QualityCosts,
            GearAuthority = gearQuote?.Authority,
            GearQuote = gearQuote?.Quote,
            LifestylesAuthority = lifestyles?.Authority,
            LifestylesQuote = lifestyles?.Quote,
            ContactsPolicy = contacts?.Policy,
            ContactsQuote = contacts?.Quote,
            MagicCatalog = magic?.Catalog,
            MagicQuote = magic?.Quote,
            CarryoverPolicy = finalBudget?.Policy,
            StartingCashSource = finalBudget?.StartingCashSource,
            FinalizationBudget = finalBudget?.Quote,
            FinalizationPlan = characterPlan
        };
        preview = preview with
        {
            PreviewDigest = CharacterCreationFoundationDraftLedgerIntegrity
                .ComputeCanonicalDigest(preview with { PreviewDigest = string.Empty })
        };
        if (canApply) prepared = new(workspace.Document.Content, request, preview, preparedParts!);
        return new CharacterCreationFoundationResult<CharacterCreationFoundationFinalizationPreview>(
            blockers.Length == 0
                ? CharacterCreationFoundationOutcomes.Success
                : CharacterCreationFoundationOutcomes.Blocked,
            preview,
            blockers);
    }

    private PreviewEvaluation EvaluatePreview(CharacterCreationFoundationPreviewRequest request)
    {
        WorkspaceStoreReadResult read = _workspaceStore.Get(request.Binding.WorkspaceId);
        if (!read.Success || read.Value is not WorkspaceStoredDocument workspace)
        {
            CharacterCreationFoundationResult<CharacterCreationFoundationPreview> failure =
                ReadFailure<CharacterCreationFoundationPreview>(read);
            return new PreviewEvaluation(failure, null);
        }

        return EvaluatePreview(request, workspace);
    }

    private PreviewEvaluation EvaluatePreview(
        CharacterCreationFoundationPreviewRequest request,
        WorkspaceStoredDocument workspace)
    {
        if (workspace.ContentRevision != request.Binding.ContentRevision
            || workspace.SavedRevision != request.Binding.SavedRevision)
        {
            return new PreviewEvaluation(
                Blocked<CharacterCreationFoundationPreview>(
                    CharacterCreationFoundationOutcomes.Conflict,
                    CharacterCreationFoundationBlockers.StaleWorkspaceRevision),
                null);
        }

        CharacterCreationFoundationResult<CharacterCreationFoundationState> stateResult =
            BuildState(
                workspace,
                request.Binding.EnabledSources,
                request.Binding.SourceFilterApplied,
                out _, out _, out ICharacterSourceDataContext? sourceContext);
        if (stateResult.Value is not CharacterCreationFoundationState state)
        {
            return new PreviewEvaluation(
                new CharacterCreationFoundationResult<CharacterCreationFoundationPreview>(
                    Outcome: stateResult.Outcome,
                    Value: null,
                    Blockers: stateResult.Blockers),
                null);
        }

        if (!DigestEquals(
                state.Binding.RawCharacterXmlDigest,
                request.Binding.RawCharacterXmlDigest)
            || !string.Equals(
                request.Binding.CharacterDigestSemantics,
                CharacterCreationFoundationDigestSemantics.RawCharacterXmlSha256,
                StringComparison.Ordinal))
        {
            return new PreviewEvaluation(
                Blocked<CharacterCreationFoundationPreview>(
                    CharacterCreationFoundationOutcomes.Conflict,
                    CharacterCreationFoundationBlockers.StaleRawCharacterXmlDigest),
                null);
        }

        if (!DigestEquals(state.Binding.SourceDigest, request.Binding.SourceDigest)
            || !string.Equals(
                request.Binding.SourceDigestSemantics,
                CharacterCreationFoundationDigestSemantics.RawSourceInputsSha256,
                StringComparison.Ordinal))
        {
            return new PreviewEvaluation(
                Blocked<CharacterCreationFoundationPreview>(
                    CharacterCreationFoundationOutcomes.Conflict,
                    CharacterCreationFoundationBlockers.SourceDigestConflict),
                null);
        }

        var selectionBlockers = new List<string>();
        CharacterCreationLegalOption? selectedMetatype = ResolveMetatypeOption(
            state.MetatypeOptions,
            request.RequestedMetatype,
            selectionBlockers, request.MetatypeIdentity);
        if (selectedMetatype is null)
        {
            string[] unresolvedMetatypeBlockers = state.AuthorityBlockers
                .Concat(selectionBlockers)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
            return new PreviewEvaluation(
                new CharacterCreationFoundationResult<CharacterCreationFoundationPreview>(
                    Outcome: CharacterCreationFoundationOutcomes.Blocked,
                    Value: null,
                    Blockers: unresolvedMetatypeBlockers),
                null);
        }

        CharacterFileSummary summary = _characterFileQueries.ParseSummary(
            new CharacterDocument(workspace.Document.Content));
        LifeModuleLegalOptionDto? nationality = state.NationalityOptions.FirstOrDefault(option =>
            string.Equals(option.ModuleId, request.Selection.ModuleId, StringComparison.Ordinal));
        if (nationality is null)
        {
            return new PreviewEvaluation(
                Blocked<CharacterCreationFoundationPreview>(
                    CharacterCreationFoundationOutcomes.Invalid,
                    CharacterCreationFoundationBlockers.NationalityModuleNotFound),
                null);
        }

        string requestedMetatype = selectedMetatype.Label;
        LifeModuleVersionProjectionDto? version = ResolveVersion(
            nationality,
            request.Selection.VersionId,
            selectionBlockers);
        LifeModuleRequirementProjectionDto[] requirementEvaluations = nationality.Requirements
            .Concat(version?.Requirements ?? [])
            .Select(requirement => EvaluateRequirement(requirement, requestedMetatype, selectedMetatype.ParentMetatypeLabel))
            .ToArray();
        selectionBlockers.AddRange(requirementEvaluations
            .Where(requirement => !requirement.IsMet)
            .Select(requirement => requirement.DisableReasonKey
                                   ?? CharacterCreationFoundationBlockers.CharacterEligibilityAuthorityRequired));
        selectionBlockers.AddRange(nationality.AuthorityBlockers.Where(blocker =>
            !string.Equals(
                blocker,
                XmlCatalogCharacterAuthorityBlocker(),
                StringComparison.Ordinal)));
        if (version is not null)
        {
            selectionBlockers.AddRange(version.AuthorityBlockers.Where(blocker =>
                !string.Equals(
                    blocker,
                    XmlCatalogCharacterAuthorityBlocker(),
                    StringComparison.Ordinal)));
        }

        IReadOnlyDictionary<string, string> followUpValues = NormalizeFollowUpValues(
            request.FollowUpValues);
        ValidateFollowUps(
            nationality.FollowUps.Concat(version?.FollowUps ?? []).ToArray(),
            followUpValues,
            selectionBlockers);

        bool selectionKarmaIsExact = version?.KarmaIsExact ?? nationality.KarmaIsExact;
        decimal selectionKarma = version?.KarmaCost ?? nationality.KarmaCost;
        var selectionCost = new CharacterCreationChoiceCost(
            BudgetId: CharacterCreationBudgetIds.LifeModules,
            Delta: selectionKarma,
            Unit: "karma");
        CharacterCreationBudgetState budgetAfter = ProjectBudgetAfterSelection(
            state.LifeModuleBudget,
            selectedMetatype,
            selectionCost,
            selectionKarmaIsExact);
        selectionBlockers.AddRange(budgetAfter.Blockers);

        LifeModuleRequirementProjectionDto[] evaluatedModuleRequirements =
            requirementEvaluations.Take(nationality.Requirements.Count).ToArray();
        LifeModuleRequirementProjectionDto[] evaluatedVersionRequirements =
            requirementEvaluations.Skip(nationality.Requirements.Count).ToArray();
        LifeModuleVersionProjectionDto? evaluatedVersion = version is null
            ? null
            : version with
            {
                IsEnabled = evaluatedVersionRequirements.All(requirement => requirement.IsMet),
                Requirements = evaluatedVersionRequirements,
                AuthorityBlockers = version.AuthorityBlockers
                    .Where(blocker => !string.Equals(
                        blocker,
                        XmlCatalogCharacterAuthorityBlocker(),
                        StringComparison.Ordinal))
                    .ToArray()
            };
        LifeModuleLegalOptionDto evaluatedNationality = nationality with
        {
            IsEnabled = evaluatedModuleRequirements.All(requirement => requirement.IsMet)
                        && (nationality.Versions.Count == 0 || evaluatedVersion?.IsEnabled == true),
            Requirements = evaluatedModuleRequirements,
            AuthorityBlockers = nationality.AuthorityBlockers
                .Where(blocker => !string.Equals(
                    blocker,
                    XmlCatalogCharacterAuthorityBlocker(),
                    StringComparison.Ordinal))
                .ToArray()
        };

        var context = new CharacterCreationFoundationAuthorityContext(
            Workspace: workspace,
            Summary: summary,
            RequestedMetatype: requestedMetatype,
            SelectedMetatype: selectedMetatype,
            Selection: request.Selection,
            Nationality: evaluatedNationality,
            NationalityVersion: evaluatedVersion,
            RequirementEvaluations: requirementEvaluations,
            FollowUpValues: followUpValues,
            LifeModuleBudgetBefore: state.LifeModuleBudget,
            SelectionCost: selectionCost,
            LifeModuleBudgetAfter: budgetAfter,
            SourceDigest: state.Binding.SourceDigest);
        CharacterCreationFoundationAuthorityPreview authorityPreview = _applyAuthority.Preview(context);

        string[] blockers = state.AuthorityBlockers
            .Where(blocker => blocker is not CharacterCreationFoundationBlockers.WizardStatePersistenceAuthorityRequired)
            .Concat(selectionBlockers)
            .Concat(authorityPreview.Blockers)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
        bool canApply = blockers.Length == 0 && authorityPreview.CanApply;
        string previewDigest = Digest(new
        {
            Schema = CharacterCreationFoundationSchemas.PreviewV1,
            Binding = state.Binding,
            RequestedMetatype = context.RequestedMetatype,
            SelectedMetatype = context.SelectedMetatype,
            request.Selection,
            NationalityId = evaluatedNationality.ModuleId,
            VersionId = evaluatedVersion?.VersionId,
            Requirements = requirementEvaluations,
            FollowUpValues = followUpValues,
            BudgetBefore = state.LifeModuleBudget,
            SelectionCost = selectionCost,
            BudgetAfter = budgetAfter,
            authorityPreview.Diff,
            Blockers = blockers,
            authorityPreview.AuthorityPlanDigest
        });
        if (selectedMetatype.MetatypeIdentity is { MetavariantOptionId: not null } identity)
        {
            // A supported quality edit can leave the metatype projection and
            // draft plan unchanged. Bind this child quote to its complete racial
            // sources from the same context that projected its metatype catalog.
            // Confirm recomputes this digest before the atomic draft checkpoint.
            if (sourceContext is null
                || !sourceContext.TryResolveCreationLifeModuleMetatypeSources(identity, out var racialSources))
            {
                return new PreviewEvaluation(
                    Blocked<CharacterCreationFoundationPreview>(
                        CharacterCreationFoundationOutcomes.Blocked,
                        CharacterCreationFoundationBlockers.MetatypeLegalityAuthorityRequired),
                    null);
            }
            previewDigest = Digest(new { PreviewDigest = previewDigest, RacialQualitySources = racialSources });
        }
        var preview = new CharacterCreationFoundationPreview(
            Schema: CharacterCreationFoundationSchemas.PreviewV1,
            Binding: state.Binding,
            RequestedMetatype: context.RequestedMetatype,
            Selection: request.Selection,
            Nationality: evaluatedNationality,
            NationalityVersion: evaluatedVersion,
            RequirementEvaluations: requirementEvaluations,
            FollowUpValues: followUpValues,
            LifeModuleBudgetBefore: state.LifeModuleBudget,
            SelectionCost: selectionCost,
            LifeModuleBudgetAfter: budgetAfter,
            Diff: authorityPreview.Diff,
            AuthorityBlockers: blockers,
            RequiresExplicitConfirmation: true,
            CanConfirm: canApply,
            CanApply: canApply,
            CharacterEffectsApplied: false,
            PreviewDigest: previewDigest) { MetatypeIdentity = selectedMetatype.MetatypeIdentity };
        return new PreviewEvaluation(
            new CharacterCreationFoundationResult<CharacterCreationFoundationPreview>(
                Outcome: blockers.Length == 0
                    ? CharacterCreationFoundationOutcomes.Success
                    : CharacterCreationFoundationOutcomes.Blocked,
                Value: preview,
                Blockers: blockers),
            context);
    }

    private CharacterCreationFoundationResult<CharacterCreationFoundationState> BuildState(
        WorkspaceStoredDocument workspace,
        IReadOnlyCollection<string>? requestedSources,
        bool sourceFilterApplied)
        => BuildState(workspace, requestedSources, sourceFilterApplied, out _, out _, out _);

    private CharacterCreationFoundationResult<CharacterCreationFoundationState> BuildState(
        WorkspaceStoredDocument workspace,
        IReadOnlyCollection<string>? requestedSources,
        bool sourceFilterApplied,
        out IReadOnlyList<LifeModuleLegalOptionDto> capturedModules,
        out string capturedCatalogDigest,
        out ICharacterSourceDataContext? sourceContext,
        bool requireDraftPersistence = true,
        bool foundationDisplayOnly = false)
    {
        capturedModules = [];
        capturedCatalogDigest = string.Empty;
        sourceContext = null;
        CharacterDocument characterDocument = new(workspace.Document.Content);
        CharacterValidationResult validation;
        CharacterFileSummary summary;
        try
        {
            validation = _characterFileQueries.Validate(characterDocument);
            summary = _characterFileQueries.ParseSummary(characterDocument);
        }
        catch (Exception ex) when (ex is ArgumentException
            or FormatException
            or InvalidDataException
            or InvalidOperationException)
        {
            return Blocked<CharacterCreationFoundationState>(
                CharacterCreationFoundationOutcomes.Invalid,
                CharacterCreationFoundationBlockers.CharacterDocumentInvalid);
        }

        bool hasBootstrapState = CharacterCreationBootstrapAuthority.HasBootstrapState(
            workspace.Document);
        bool bootstrapValid = hasBootstrapState
                              && CharacterCreationBootstrapAuthority.TryValidatePending(
                                  workspace,
                                  _sourceDataResolver,
                                  out _);
        if (hasBootstrapState ? !bootstrapValid : !validation.IsValid)
        {
            return Blocked<CharacterCreationFoundationState>(
                CharacterCreationFoundationOutcomes.Invalid,
                CharacterCreationFoundationBlockers.CharacterDocumentInvalid);
        }

        var blockers = new List<string>();
        if (requireDraftPersistence && _applyAuthority is not ICharacterCreationFoundationDraftPersistenceCapability
            {
                CanPersistFoundationDrafts: true
            })
        {
            blockers.Add(
                CharacterCreationFoundationBlockers.WizardStatePersistenceAuthorityRequired);
        }
        CharacterCreationSourceProfileAuthority sourceProfile =
            CharacterCreationSourceProfileAuthority.Unavailable;
        sourceContext = _sourceDataResolver.TryCreateContext(workspace.Document.Content);
        bool hasSourceProfileAuthority = sourceContext is not null
            && sourceContext.TryResolveCreationSourceProfile(out sourceProfile)
            && !string.IsNullOrWhiteSpace(sourceProfile.RawProfileInputsDigest);
        if (!hasSourceProfileAuthority)
            blockers.Add(CharacterCreationFoundationBlockers.EnabledSourceAuthorityRequired);

        string[] authoritativeSources = hasSourceProfileAuthority
            ? NormalizeSources(sourceProfile.EnabledSourcebooks)
            : [];
        CharacterCreationMetatypeCatalogAuthority metatypeAuthority =
            CharacterCreationMetatypeCatalogAuthority.Unavailable;
        bool metatypeAuthorityResolved = sourceContext is not null
            && sourceContext.TryResolveCreationMetatypeCatalog(out metatypeAuthority);
        CharacterCreationLegalOption[] metatypeOptions = [];
        bool hasMetatypeAuthority = metatypeAuthorityResolved
            && TryMapMetatypeOptions(
                metatypeAuthority,
                sourceProfile,
                hasSourceProfileAuthority,
                authoritativeSources,
                out metatypeOptions);
        if (!hasMetatypeAuthority)
        {
            blockers.Add(CharacterCreationFoundationBlockers.MetatypeCatalogAuthorityRequired);
            blockers.AddRange(metatypeAuthority.Blockers);
            blockers.AddRange(metatypeAuthority.SourceContext.Blockers);
            metatypeOptions = [];
        }
        string[] normalizedRequestSources = NormalizeSources(requestedSources);
        string[] effectiveSources = sourceFilterApplied
            ? authoritativeSources
                .Intersect(normalizedRequestSources, StringComparer.OrdinalIgnoreCase)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray()
            : authoritativeSources;
        if (hasMetatypeAuthority && sourceFilterApplied)
        {
            metatypeOptions = metatypeOptions
                .Where(option => effectiveSources.Contains(
                    option.SourceId,
                    StringComparer.OrdinalIgnoreCase))
                .ToArray();
        }

        LifeModuleCatalogAuthorityDto? catalogAuthority = null;
        IReadOnlyList<LifeModuleLegalOptionDto> modules = [];
        try
        {
            catalogAuthority = _lifeModulesCatalog.GetAuthority();
            if (hasSourceProfileAuthority
                && !string.IsNullOrWhiteSpace(catalogAuthority.RawXmlDigest))
            {
                // An empty list is an authoritative "no books" filter. Null is
                // never passed here because it would expose every source.
                var storedDraft = workspace.Document.AuxiliaryState.CharacterCreationFoundationDraft;
                modules = foundationDisplayOnly && storedDraft?.AdditionalModules is not null
                    ? _lifeModulesCatalog.GetFoundationOptionProjections(
                        new[] { storedDraft.Selection?.ModuleId }
                            .Concat(storedDraft.AdditionalModules.Select(entry => entry?.Selection?.ModuleId))
                            .OfType<string>().ToArray(),
                        effectiveSources)
                    : _lifeModulesCatalog.GetOptionProjections(
                        // Initial nationality previews need no later modules.
                        stage: storedDraft?.AdditionalModules is null ? "Nationality" : null,
                        effectiveSources);
            }
            else if (string.IsNullOrWhiteSpace(catalogAuthority.RawXmlDigest))
            {
                blockers.Add(CharacterCreationFoundationBlockers.LifeModuleCatalogAuthorityRequired);
            }
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or InvalidOperationException)
        {
            blockers.Add(CharacterCreationFoundationBlockers.LifeModuleCatalogAuthorityRequired);
        }

        // Retain the same catalog projection used by the binding and budget.
        // The public foundation state deliberately exposes nationalities only.
        capturedModules = modules;
        capturedCatalogDigest = catalogAuthority?.RawXmlDigest ?? string.Empty;

        string sourceDigest = Digest(new
        {
            Semantics = CharacterCreationFoundationDigestSemantics.RawSourceInputsSha256,
            LifeModulesRawXmlDigest = catalogAuthority?.RawXmlDigest ?? string.Empty,
            SettingsProfileRawInputsDigest = hasSourceProfileAuthority
                ? sourceProfile.RawProfileInputsDigest
                : string.Empty,
            SettingsProfileId = hasSourceProfileAuthority
                ? sourceProfile.SettingsProfileId
                : string.Empty,
            EnabledSources = effectiveSources,
            MetatypeAuthority = new
            {
                metatypeAuthority.Schema,
                metatypeAuthority.IsAuthoritative,
                metatypeAuthority.SourceContext.AuthorityDigest,
                metatypeAuthority.SourceContext.RawMetatypesXmlDigest,
                metatypeAuthority.SourceContext.EffectiveMetatypesInputsDigest,
                metatypeAuthority.SourceContext.RawProfileInputsDigest,
                metatypeAuthority.SourceContext.SelectedCustomDataInputsDigest,
                metatypeAuthority.SourceContext.SettingsProfileId,
                metatypeAuthority.SourceContext.EnabledSourcebooks,
                SourceContextBlockers = metatypeAuthority.SourceContext.Blockers,
                CatalogBlockers = metatypeAuthority.Blockers
            }
        });
        string rawCharacterXmlDigest = DigestRawXml(workspace.Document.Content);
        var binding = new CharacterCreationFoundationBinding(
            WorkspaceId: workspace.Id,
            ContentRevision: workspace.ContentRevision,
            SavedRevision: workspace.SavedRevision,
            RawCharacterXmlDigest: rawCharacterXmlDigest,
            CharacterDigestSemantics: CharacterCreationFoundationDigestSemantics.RawCharacterXmlSha256,
            SourceDigest: sourceDigest,
            SourceDigestSemantics: CharacterCreationFoundationDigestSemantics.RawSourceInputsSha256,
            SourceFilterApplied: sourceFilterApplied,
            EnabledSources: effectiveSources);

        CharacterCreationFoundationDraftLedger? pendingDraft = null;
        CharacterCreationFoundationDraftLedger? persistedDraft = workspace.Document
            .AuxiliaryState.CharacterCreationFoundationDraft;
        if (persistedDraft is not null)
        {
            if (CharacterCreationFoundationDraftLedgerIntegrity.IsValidPending(
                    persistedDraft,
                    workspace.Id,
                    workspace.ContentRevision,
                    rawCharacterXmlDigest,
                    sourceDigest))
            {
                pendingDraft = persistedDraft;
            }
            else
            {
                blockers.Add(CharacterCreationFoundationBlockers.PendingDraftInvalid);
            }
        }
        bool hasExistingLifeModuleQuality = HasExistingLifeModuleQuality(
            workspace.Document.Content);
        CharacterCreationBudgetState lifeModuleBudget = BuildCurrentLifeModuleBudget(
            sourceProfile,
            hasSourceProfileAuthority,
            hasExistingLifeModuleQuality,
            pendingDraft,
            modules,
            metatypeOptions);
        blockers.AddRange(lifeModuleBudget.Blockers);
        if (!string.Equals(
                RulesetDefaults.NormalizeOptional(workspace.Document.RulesetId),
                RulesetDefaults.Sr5,
                StringComparison.Ordinal))
        {
            blockers.Add(CharacterCreationFoundationBlockers.RulesetSr5Required);
        }
        if (!string.Equals(
                summary.BuildMethod,
                CharacterCreationBuildMethods.LifeModules,
                StringComparison.Ordinal))
        {
            blockers.Add(CharacterCreationFoundationBlockers.LifeModuleBuildMethodRequired);
        }
        if (summary.Created)
            blockers.Add(CharacterCreationFoundationBlockers.CharacterAlreadyCreated);

        LifeModuleLegalOptionDto[] nationalities = modules
            .Where(module => module.StageOrder == LifeModuleJourneyStageOrders.Nationality).ToArray();
        string[] normalizedBlockers = blockers
            .Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
        string snapshotDigest = Digest(new
        {
            Schema = CharacterCreationFoundationSchemas.SnapshotV1,
            Binding = binding,
            RulesetId = workspace.Document.RulesetId,
            summary.Metatype,
            summary.BuildMethod,
            summary.Created,
            Metatypes = metatypeOptions,
            Nationalities = nationalities,
            LifeModuleBudget = lifeModuleBudget,
            PendingDraft = pendingDraft,
            Blockers = normalizedBlockers
        });
        var state = new CharacterCreationFoundationState(
            Schema: CharacterCreationFoundationSchemas.SnapshotV1,
            Binding: binding,
            RulesetId: workspace.Document.RulesetId,
            CurrentMetatype: summary.Metatype,
            BuildMethod: summary.BuildMethod,
            CharacterCreated: summary.Created,
            MetatypeOptions: metatypeOptions,
            NationalityOptions: nationalities,
            LifeModuleBudget: lifeModuleBudget,
            PendingDraft: pendingDraft,
            ResumeStatus: pendingDraft is null
                ? CharacterCreationFoundationResumeStatuses.AuthorityRequired
                : CharacterCreationFoundationResumeStatuses.PendingDraft,
            AuthorityBlockers: normalizedBlockers,
            SnapshotDigest: snapshotDigest);
        return new CharacterCreationFoundationResult<CharacterCreationFoundationState>(
            Outcome: CharacterCreationFoundationOutcomes.Success,
            Value: state,
            Blockers: normalizedBlockers);
    }

    private static LifeModuleVersionProjectionDto? ResolveVersion(
        LifeModuleLegalOptionDto nationality,
        string? versionId,
        ICollection<string> blockers)
    {
        if (nationality.Versions.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(versionId))
                blockers.Add(CharacterCreationFoundationBlockers.NationalityVersionNotApplicable);
            return null;
        }

        if (string.IsNullOrWhiteSpace(versionId))
        {
            blockers.Add(CharacterCreationFoundationBlockers.NationalityVersionRequired);
            return null;
        }

        LifeModuleVersionProjectionDto? version = nationality.Versions.FirstOrDefault(item =>
            string.Equals(item.VersionId, versionId.Trim(), StringComparison.Ordinal));
        if (version is null)
            blockers.Add(CharacterCreationFoundationBlockers.NationalityVersionNotFound);
        return version;
    }

    private static CharacterCreationLegalOption? ResolveMetatypeOption(
        IReadOnlyList<CharacterCreationLegalOption> options,
        string? requestedMetatype,
        ICollection<string> blockers, CharacterCreationMetatypeSelectionIdentity? identity = null)
    {
        string requested = (requestedMetatype ?? string.Empty).Trim();
        CharacterCreationLegalOption[] matches = options
            .Where(option => string.Equals(option.Label, requested, StringComparison.Ordinal)
                && CharacterCreationMetatypeSelectionRules.Matches(identity, option.MetatypeIdentity, option.OptionId))
            .Take(2)
            .ToArray();
        if (matches.Length == 0
            && Guid.TryParseExact(requested, "D", out Guid requestedId)
            && requestedId != Guid.Empty)
        {
            string canonicalId = requestedId.ToString("D");
            matches = options
                .Where(option => string.Equals(
                    option.OptionId,
                    canonicalId,
                    StringComparison.Ordinal)
                    && CharacterCreationMetatypeSelectionRules.Matches(identity, option.MetatypeIdentity, option.OptionId))
                .Take(2)
                .ToArray();
        }

        if (matches.Length != 1 || !matches[0].IsEnabled)
        {
            blockers.Add(CharacterCreationFoundationBlockers.MetatypeOptionNotFound);
            return null;
        }

        return matches[0];
    }

    private static bool TryMapMetatypeOptions(
        CharacterCreationMetatypeCatalogAuthority authority,
        CharacterCreationSourceProfileAuthority sourceProfile,
        bool hasSourceProfileAuthority,
        IReadOnlyList<string> authoritativeSources,
        out CharacterCreationLegalOption[] options)
    {
        options = [];
        CharacterCreationMetatypeSourceContextAuthority? sourceContext = authority.SourceContext;
        if (!hasSourceProfileAuthority
            || !string.Equals(
                authority.Schema,
                CharacterCreationMetatypeCatalogSchemas.CatalogV1,
                StringComparison.Ordinal)
            || !authority.IsAuthoritative
            || authority.Blockers is null
            || authority.Blockers.Count != 0
            || sourceContext is null
            || !sourceContext.IsAuthoritative
            || sourceContext.Blockers is null
            || sourceContext.Blockers.Count != 0
            || !CharacterCreationFoundationDraftLedgerIntegrity.IsCanonicalDigest(
                sourceContext.AuthorityDigest)
            || !CharacterCreationFoundationDraftLedgerIntegrity.IsCanonicalDigest(
                sourceContext.RawMetatypesXmlDigest)
            || !CharacterCreationFoundationDraftLedgerIntegrity.IsCanonicalDigest(
                sourceContext.EffectiveMetatypesInputsDigest)
            || !CharacterCreationFoundationDraftLedgerIntegrity.IsCanonicalDigest(
                sourceContext.RawProfileInputsDigest)
            || !CharacterCreationFoundationDraftLedgerIntegrity.IsCanonicalDigest(
                sourceContext.SelectedCustomDataInputsDigest)
            || !string.Equals(
                sourceContext.SettingsProfileId,
                sourceProfile.SettingsProfileId,
                StringComparison.OrdinalIgnoreCase)
            || !string.Equals(
                sourceContext.RawProfileInputsDigest,
                sourceProfile.RawProfileInputsDigest,
                StringComparison.Ordinal)
            || !NormalizeSources(sourceContext.EnabledSourcebooks)
                .SequenceEqual(authoritativeSources, StringComparer.OrdinalIgnoreCase)
            || authority.Options is null
            || authority.Options.Count == 0
            || authority.Options.Any(option => option?.MetatypeIdentity is not null)
            || authority.MetavariantOptions?.Any(option => option?.MetatypeIdentity?.MetavariantOptionId is null) == true)
        {
            return false;
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var labels = new HashSet<string>(StringComparer.Ordinal);
        var mapped = new List<CharacterCreationLegalOption>(authority.Options.Count);
        foreach (CharacterCreationMetatypeOptionProjection? option in authority.Options.Concat(authority.MetavariantOptions ?? []))
        {
            if (option is null
                || !Guid.TryParseExact(option.OptionId, "D", out Guid optionId)
                || optionId == Guid.Empty
                || !string.Equals(option.OptionId, optionId.ToString("D"), StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(option.Label)
                || !string.Equals(option.Label, option.Label.Trim(), StringComparison.Ordinal)
                || option.Blockers is null
                || option.SourceAnchorIds is null
                || option.SourceAnchorIds.Count == 0
                || option.SourceAnchorIds.Any(string.IsNullOrWhiteSpace)
                || !ids.Add(option.OptionId)
                || !labels.Add(option.Label))
            {
                return false;
            }

            // Current catalogs retain explicitly unavailable source rows. Validate
            // every locator above, but expose only admitted choices to Foundation.
            if (!option.IsEnabled)
            {
                if (option.Blockers.Count == 0 || option.Blockers.Any(string.IsNullOrWhiteSpace))
                    return false;
                continue;
            }

            if (option.MetatypeIdentity is not null
                && CharacterCreationMetatypeSelectionRules.Resolve(authority, option.OptionId, option.MetatypeIdentity) is null)
                return false;
            if (option.Blockers.Count != 0
                || option.KarmaCost < 0
                || string.IsNullOrWhiteSpace(option.SourceBook)
                || !string.Equals(option.SourceBook, option.SourceBook.Trim(), StringComparison.Ordinal)
                || !authoritativeSources.Contains(
                    option.SourceBook,
                    StringComparer.OrdinalIgnoreCase)
                || option.SourcePage <= 0
                || option.Attributes is null
                || option.Attributes.Count == 0
                || option.Attributes.Any(attribute =>
                    attribute is null
                    || string.IsNullOrWhiteSpace(attribute.AttributeId)
                    || attribute.Minimum < 0
                    || attribute.Maximum < attribute.Minimum
                    || attribute.AugmentedMaximum < attribute.Maximum
                        && !IsDormantCentaurRange10691(option, attribute))
                || option.Initiative is null
                || option.Initiative.Minimum < 0
                || option.Initiative.Maximum < option.Initiative.Minimum
                || option.Initiative.AugmentedMaximum < option.Initiative.Maximum
                || option.Initiative.MinimumDiceFallback < 0
                || option.Movement is null
                || option.GrantedQualities is null
                || option.GrantedQualities.Any(quality =>
                    quality is null
                    || string.IsNullOrWhiteSpace(quality.Name)
                    || quality.SourceAnchorIds is null
                    || quality.SourceAnchorIds.Count == 0
                    || quality.SourceAnchorIds.Any(string.IsNullOrWhiteSpace))
                || option.ExcludedMetavariants is null
                || option.ExcludedMetavariants.Any(excluded =>
                    excluded is null
                    || string.IsNullOrWhiteSpace(excluded.OptionId)
                    || string.IsNullOrWhiteSpace(excluded.Label)
                    || excluded.SourceAnchorIds is null
                    || excluded.SourceAnchorIds.Count == 0
                    || excluded.SourceAnchorIds.Any(string.IsNullOrWhiteSpace)))
            {
                return false;
            }

            mapped.Add(MapMetatypeOption(option));
        }

        options = mapped.ToArray();
        return options.Length != 0;
    }

    internal static CharacterCreationLegalOption MapMetatypeOption(
        CharacterCreationMetatypeOptionProjection option)
    {
        var consequences = new List<CharacterCreationChoiceConsequence>();
        consequences.AddRange(option.Attributes.Select(attribute =>
            new CharacterCreationChoiceConsequence(
                ConsequenceId: $"metatype:{option.OptionId}:attribute:{attribute.AttributeId}",
                Domain: "attribute-range",
                TargetId: attribute.AttributeId,
                BeforeValue: null,
                AfterValue: string.Create(
                    CultureInfo.InvariantCulture,
                    $"{attribute.Minimum}/{attribute.Maximum}/{attribute.AugmentedMaximum}"),
                SourceAnchorIds: option.SourceAnchorIds)));
        consequences.Add(new CharacterCreationChoiceConsequence(
            ConsequenceId: $"metatype:{option.OptionId}:initiative",
            Domain: "initiative-range",
            TargetId: "initiative",
            BeforeValue: null,
            AfterValue: string.Create(
                CultureInfo.InvariantCulture,
                $"{option.Initiative.Minimum}/{option.Initiative.Maximum}/{option.Initiative.AugmentedMaximum};dice-fallback={option.Initiative.MinimumDiceFallback}"),
            SourceAnchorIds: option.SourceAnchorIds));
        consequences.AddRange(new[]
        {
            (Id: "walk", Rate: option.Movement.Walk),
            (Id: "run", Rate: option.Movement.Run),
            (Id: "sprint", Rate: option.Movement.Sprint)
        }.Select(movement => new CharacterCreationChoiceConsequence(
            ConsequenceId: $"metatype:{option.OptionId}:movement:{movement.Id}",
            Domain: "movement-rate",
            TargetId: movement.Id,
            BeforeValue: null,
            AfterValue: string.Create(
                CultureInfo.InvariantCulture,
                $"{movement.Rate.Ground}/{movement.Rate.Swim}/{movement.Rate.Fly}"),
            SourceAnchorIds: option.SourceAnchorIds)));
        consequences.AddRange(option.GrantedQualities.Select(quality =>
            new CharacterCreationChoiceConsequence(
                ConsequenceId: $"metatype:{option.OptionId}:quality:{quality.Polarity}:{quality.Name}",
                Domain: "quality",
                TargetId: quality.Name,
                BeforeValue: null,
                AfterValue: quality.Polarity,
                SourceAnchorIds: quality.SourceAnchorIds)));
        consequences.AddRange(option.ExcludedMetavariants.Select(excluded =>
            new CharacterCreationChoiceConsequence(
                ConsequenceId: $"metatype:{option.OptionId}:excluded:{excluded.OptionId}",
                Domain: "excluded-metavariant",
                TargetId: excluded.OptionId,
                BeforeValue: null,
                AfterValue: excluded.Label,
                SourceAnchorIds: excluded.SourceAnchorIds)));

        return new CharacterCreationLegalOption(
            OptionId: option.OptionId,
            Label: option.Label,
            IsEnabled: true,
            DisableReasonKey: null,
            DisableReasonArguments: new Dictionary<string, string>(),
            Costs:
            [
                new CharacterCreationChoiceCost(
                    CharacterCreationBudgetIds.LifeModules,
                    option.KarmaCost,
                    "karma")
            ],
            Consequences: consequences,
            SourceAnchorIds: option.SourceAnchorIds,
            SourceId: option.SourceBook,
            SourcePage: option.SourcePage)
        { MetatypeIdentity = option.MetatypeIdentity, ParentMetatypeLabel = option.ParentMetatypeLabel };
    }

    private static LifeModuleRequirementProjectionDto EvaluateRequirement(
        LifeModuleRequirementProjectionDto requirement,
        string requestedMetatype, string? parentMetatype = null)
    {
        bool canEvaluate = requirement.Operator.Equals("oneof", StringComparison.OrdinalIgnoreCase)
                           && (requirement.SubjectKind.Equals("metatype", StringComparison.OrdinalIgnoreCase)
                               || requirement.SubjectKind.Equals("metavariant", StringComparison.OrdinalIgnoreCase))
                           && !string.IsNullOrWhiteSpace(requestedMetatype);
        if (!canEvaluate)
        {
            return requirement with
            {
                IsMet = false,
                DisableReasonKey = CharacterCreationFoundationBlockers.CharacterEligibilityAuthorityRequired,
                RequiresCharacterAuthority = true
            };
        }

        bool isMet = requirement.AcceptedValues.Contains(
            requirement.SubjectKind.Equals("metavariant", StringComparison.OrdinalIgnoreCase)
                ? parentMetatype is null ? string.Empty : requestedMetatype.Trim()
                : (parentMetatype ?? requestedMetatype).Trim(),
            StringComparer.OrdinalIgnoreCase);
        return requirement with
        {
            IsMet = isMet,
            DisableReasonKey = isMet
                ? null
                : CharacterCreationFoundationBlockers.LifeModuleRequirementNotMet,
            DisableReasonArguments = isMet
                ? new Dictionary<string, string>()
                : requirement.DisableReasonArguments,
            RequiresCharacterAuthority = false
        };
    }

    private static CharacterCreationFoundationResult<T> ReadFailure<T>(
        WorkspaceStoreReadResult read)
        where T : class
    {
        string outcome = read.Outcome == WorkspaceOperationOutcome.Missing
            ? CharacterCreationFoundationOutcomes.Missing
            : CharacterCreationFoundationOutcomes.Invalid;
        return Blocked<T>(outcome, CharacterCreationFoundationBlockers.WorkspaceUnavailable);
    }

    private static CharacterCreationFoundationResult<T> Blocked<T>(
        string outcome,
        params string[] blockers)
        where T : class
    {
        return new CharacterCreationFoundationResult<T>(
            Outcome: outcome,
            Value: null,
            Blockers: blockers);
    }

    private static string[] NormalizeSources(IReadOnlyCollection<string>? enabledSources)
    {
        return enabledSources?
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim().ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
            .ToArray()
            ?? [];
    }

    private static CharacterCreationBudgetState BuildCurrentLifeModuleBudget(
        CharacterCreationSourceProfileAuthority sourceProfile,
        bool hasSourceProfileAuthority,
        bool hasExistingLifeModuleQuality,
        CharacterCreationFoundationDraftLedger? pendingDraft,
        IReadOnlyList<LifeModuleLegalOptionDto> nationalities,
        IReadOnlyList<CharacterCreationLegalOption> metatypes)
    {
        var blockers = new List<string>();
        if (!hasSourceProfileAuthority)
            blockers.Add(CharacterCreationFoundationBlockers.LifeModuleBudgetAuthorityRequired);
        blockers.AddRange(sourceProfile.BudgetBlockers);
        if (hasExistingLifeModuleQuality)
        {
            blockers.Add(
                CharacterCreationFoundationBlockers.LifeModuleBudgetExistingSelectionAuthorityRequired);
        }
        decimal used = 0;
        bool pendingCostIsExact = true;
        if (pendingDraft is not null
            && !TryResolvePendingDraftCost(
                pendingDraft,
                nationalities,
                metatypes,
                out used,
                out pendingCostIsExact))
        {
            blockers.Add(
                CharacterCreationFoundationBlockers.LifeModuleBudgetPendingDraftAuthorityRequired);
        }

        if (pendingCostIsExact && used > sourceProfile.BuildPoints.GetValueOrDefault())
            blockers.Add(CharacterCreationFoundationBlockers.LifeModuleBudgetExceeded);

        string[] normalizedBlockers = blockers
            .Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
        decimal total = sourceProfile.BuildPoints.GetValueOrDefault();
        bool isExact = hasSourceProfileAuthority
                       && sourceProfile.LifeModuleBudgetIsExact
                       && pendingCostIsExact
                       && normalizedBlockers.Length == 0;
        return new CharacterCreationBudgetState(
            BudgetId: CharacterCreationBudgetIds.LifeModules,
            Label: "Life Modules Karma",
            Total: total,
            Used: isExact ? used : 0,
            Remaining: isExact ? total - used : total,
            IsExact: isExact,
            Blockers: normalizedBlockers,
            Unit: "karma");
    }

    private static CharacterCreationBudgetState ProjectBudgetAfterSelection(
        CharacterCreationBudgetState before,
        CharacterCreationLegalOption selectedMetatype,
        CharacterCreationChoiceCost selectionCost,
        bool selectionCostIsExact)
    {
        var blockers = new List<string>(before.Blockers);
        bool metatypeCostIsExact = TryResolveMetatypeCost(
            selectedMetatype,
            out decimal metatypeCost);
        bool isExact = before.IsExact && selectionCostIsExact && metatypeCostIsExact;
        if (!selectionCostIsExact)
            blockers.Add(CharacterCreationFoundationBlockers.LifeModuleBudgetAuthorityRequired);
        if (!metatypeCostIsExact)
            blockers.Add(CharacterCreationFoundationBlockers.MetatypeLegalityAuthorityRequired);

        decimal used = isExact
            ? metatypeCost + selectionCost.Delta
            : before.Used;
        decimal remaining = isExact ? before.Total - used : before.Remaining;
        if (isExact && remaining < 0)
            blockers.Add(CharacterCreationFoundationBlockers.LifeModuleBudgetExceeded);

        string[] normalizedBlockers = blockers
            .Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
        return before with
        {
            Used = used,
            Remaining = remaining,
            IsExact = isExact,
            Blockers = normalizedBlockers
        };
    }

    private static bool TryResolvePendingDraftCost(
        CharacterCreationFoundationDraftLedger draft,
        IReadOnlyList<LifeModuleLegalOptionDto> nationalities,
        IReadOnlyList<CharacterCreationLegalOption> metatypes,
        out decimal cost,
        out bool costIsExact)
    {
        cost = 0;
        costIsExact = false;
        CharacterCreationLegalOption? metatype = ResolveMetatypeOption(metatypes, draft.RequestedMetatype,
            new List<string>(), draft.MetatypeIdentity);
        if (metatype?.ParentMetatypeLabel != draft.ParentMetatypeLabel) return false;
        if (metatype is null || !TryResolveMetatypeCost(metatype, out decimal metatypeCost))
            return false;

        LifeModuleLegalOptionDto? module = nationalities.FirstOrDefault(option =>
            string.Equals(option.ModuleId, draft.Selection.ModuleId, StringComparison.Ordinal));
        if (module is null)
            return false;

        if (module.Versions.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(draft.Selection.VersionId))
                return false;
            cost = metatypeCost + module.KarmaCost;
            costIsExact = module.KarmaIsExact;
            return TryAddContinuationCost(draft, nationalities, ref cost, ref costIsExact);
        }

        LifeModuleVersionProjectionDto? version = module.Versions.FirstOrDefault(item =>
            string.Equals(item.VersionId, draft.Selection.VersionId, StringComparison.Ordinal));
        if (version is null)
            return false;
        cost = metatypeCost + version.KarmaCost;
        costIsExact = version.KarmaIsExact;
        return TryAddContinuationCost(draft, nationalities, ref cost, ref costIsExact);
    }

    private static bool TryResolveMetatypeCost(
        CharacterCreationLegalOption option,
        out decimal cost)
    {
        cost = 0;
        CharacterCreationChoiceCost[] costs = option.Costs
            .Where(item => string.Equals(
                item.BudgetId,
                CharacterCreationBudgetIds.LifeModules,
                StringComparison.Ordinal)
                && string.Equals(item.Unit, "karma", StringComparison.Ordinal))
            .Take(2)
            .ToArray();
        if (costs.Length != 1 || costs[0].Delta < 0)
            return false;
        cost = costs[0].Delta;
        return true;
    }

    private static bool HasExistingLifeModuleQuality(string characterXml)
    {
        XDocument document = XDocument.Parse(characterXml, LoadOptions.None);
        return document
            .Descendants("quality")
            .Any(quality =>
                string.Equals(
                    quality.Element("qualitytype")?.Value.Trim(),
                    CharacterCreationBuildMethods.LifeModules,
                    StringComparison.OrdinalIgnoreCase)
                || string.Equals(
                    quality.Element("qualitysource")?.Value.Trim(),
                    CharacterCreationBuildMethods.LifeModules,
                    StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrWhiteSpace(quality.Element("stage")?.Value));
    }

    private static IReadOnlyDictionary<string, string> NormalizeFollowUpValues(
        IReadOnlyDictionary<string, string>? values)
    {
        if (values is null || values.Count == 0)
            return new Dictionary<string, string>(StringComparer.Ordinal);

        var normalized = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> item in values)
        {
            if (string.IsNullOrWhiteSpace(item.Key))
                continue;
            normalized.TryAdd(item.Key.Trim(), item.Value?.Trim() ?? string.Empty);
        }
        return normalized;
    }

    private static void ValidateFollowUps(
        IReadOnlyList<LifeModuleFollowUpPromptDto> prompts,
        IReadOnlyDictionary<string, string> values,
        ICollection<string> blockers)
    {
        HashSet<string> promptIds = prompts
            .Select(prompt => prompt.PromptId)
            .ToHashSet(StringComparer.Ordinal);
        if (values.Keys.Any(key => !promptIds.Contains(key)))
            blockers.Add(CharacterCreationFoundationBlockers.LifeModuleFollowUpUnknown);

        foreach (LifeModuleFollowUpPromptDto prompt in prompts)
        {
            bool hasValue = values.TryGetValue(prompt.PromptId, out string? value)
                            && !string.IsNullOrWhiteSpace(value);
            if (prompt.IsRequired && !hasValue)
            {
                blockers.Add(CharacterCreationFoundationBlockers.LifeModuleFollowUpRequired);
                continue;
            }
            if (!hasValue || prompt.Options.Count == 0)
                continue;

            bool hasEnabledOption = prompt.Options.Any(option =>
                option.IsEnabled
                && string.Equals(option.SourceValue, value, StringComparison.Ordinal));
            if (!hasEnabledOption)
                blockers.Add(CharacterCreationFoundationBlockers.LifeModuleFollowUpOptionInvalid);
        }
    }

    private static string XmlCatalogCharacterAuthorityBlocker() =>
        CharacterCreationFoundationBlockers.CharacterEligibilityAuthorityRequired;

    private static string Digest<T>(T value)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        return "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static string DigestRawXml(string xml)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml ?? string.Empty);
        return "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static bool DigestEquals(string left, string right)
    {
        byte[] leftBytes = Encoding.UTF8.GetBytes(left ?? string.Empty);
        byte[] rightBytes = Encoding.UTF8.GetBytes(right ?? string.Empty);
        return leftBytes.Length == rightBytes.Length
               && CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private sealed record PreviewEvaluation(
        CharacterCreationFoundationResult<CharacterCreationFoundationPreview> Result,
        CharacterCreationFoundationAuthorityContext? Context);
}
