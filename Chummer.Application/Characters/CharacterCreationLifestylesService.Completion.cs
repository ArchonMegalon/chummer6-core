using System.Text.Json;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public sealed partial class CharacterCreationLifestylesService
{
    /// <summary>
    /// Read the actual source and saved history before or after ordinary purchase
    /// drafts exist. The ordinary Lifestyle editor retains its saved-graph gate.
    /// </summary>
    public CharacterCreationLifestyleResult<CharacterCreationLifestylesCompletionInputs> LoadCompletionInputs(
        CharacterCreationLifestylesLoadRequest request) => LoadCompletionInputs(request, false);

    internal CharacterCreationLifestyleResult<CharacterCreationLifestylesCompletionInputs> LoadCompletionInputs(
        CharacterCreationLifestylesLoadRequest request, bool knowledgeModifiers,
        CharacterCreationContactsService.CompletionPreviewReuse? contactsPreviewReuse = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_completionQueries is null)
            return Blocked<CharacterCreationLifestylesCompletionInputs>(CharacterCreationLifestyleOutcomes.Blocked,
                CharacterCreationLifestylesBlockers.AuthorityUnavailable);
        var read = _workspaceStore.Get(request.WorkspaceId);
        if (!read.Success || read.Value is not WorkspaceStoredDocument workspace)
            return ReadFailure<CharacterCreationLifestylesCompletionInputs>(read);
        using ICharacterSourceDataResolverOperationScope? scope =
            (_sourceData as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
        var resolver = scope ?? _sourceData;
        var source = resolver.TryCreateContext(workspace.Document.Content);
        if (source is null || !source.TryResolveCreationLifestylesAuthority(out var authority)
            || !CharacterCreationLifestylesRules.IsValidAuthority(authority)
            || !CharacterCreationLifestyleImprovementRules.IsValidPurchasedQualityCosts(authority.PurchasedQualityCosts))
            return Blocked<CharacterCreationLifestylesCompletionInputs>(CharacterCreationLifestyleOutcomes.Blocked,
                CharacterCreationLifestylesBlockers.AuthorityUnavailable);

        var gearResult = new CharacterCreationGearService(_workspaceStore, resolver)
            .LoadCompletionInputsFromObservation(workspace);
        if (gearResult.Value is not { } gear)
            return new(CharacterCreationLifestyleOutcomes.Blocked, null,
                Normalize(gearResult.Blockers.Append(CharacterCreationLifestylesCompletionSchemas.UpstreamBudgetUnavailable)));
        var qualitiesResult = new CharacterCreationQualitiesService(_workspaceStore, resolver,
            new CharacterCreationPrerequisiteService(_workspaceStore, _completionQueries, resolver),
            new CharacterCreationAttributesService(_workspaceStore, resolver), _completionQueries).LoadCompletionInputs(new(workspace.Id), knowledgeModifiers);
        if (qualitiesResult.Value is not { } qualities)
            return new(CharacterCreationLifestyleOutcomes.Blocked, null,
                Normalize(qualitiesResult.Blockers.Append(CharacterCreationLifestylesCompletionSchemas.UpstreamBudgetUnavailable)));

        IReadOnlyList<CharacterCreationTalentQualitySource> talentSources = [];
        if (qualities.PrerequisiteDraft.TalentSelection is not { GrantedQualities: not null } selectedTalent
            || selectedTalent.GrantedQualities.Count != 0
                && (!CharacterCreationTalentQualityGrants.TryResolveTalent(qualities.PrerequisiteDraft, source,
                        out _, out var talent)
                    || (talentSources = talent.GrantedQualitySources!) is null)
            || !AreCompletionGrantEffectsSupported(qualities.PrerequisiteDraft, talentSources))
            return Blocked<CharacterCreationLifestylesCompletionInputs>(CharacterCreationLifestyleOutcomes.Blocked,
                CharacterCreationLifestylesBlockers.UnsupportedSemantics);

        var binding = new CharacterCreationLifestyleBinding(workspace.Id, workspace.ContentRevision,
            workspace.ContentRevision, workspace.SavedRevision,
            CharacterCreationLifestyleReceiptLedgerIntegrity.ComputeContentDigest(workspace.Document.Content),
            workspace.Document.AuxiliaryStateDigest, authority.SourceDigest, CompletionRulesDigest(authority),
            authority.RuntimeDigest);
        var inputs = new CharacterCreationLifestylesCompletionInputs(CharacterCreationLifestylesCompletionSchemas.InputsV1,
            binding, authority, gear, qualities, gear.Resources.LifestylesDraft?.Lifestyles ?? [], string.Empty);
        inputs = inputs with { SnapshotDigest = CharacterCreationLifestylesCompletionRules.ComputeInputsDigest(inputs) };
        if (!IsValidCompletionInputs(inputs))
            return Blocked<CharacterCreationLifestylesCompletionInputs>(CharacterCreationLifestyleOutcomes.Conflict,
                CharacterCreationLifestylesCompletionSchemas.SnapshotConflict);
        // Source admission is repeated after the dependent readers. This remains
        // a single synchronous observation, never an enduring source capability.
        if (!source.TryResolveCreationLifestylesAuthority(out var after)
            || !SameCompletionDigest(authority.AuthorityDigest, after.AuthorityDigest))
            return Blocked<CharacterCreationLifestylesCompletionInputs>(CharacterCreationLifestyleOutcomes.Conflict,
                CharacterCreationLifestylesBlockers.StaleSourceDigest);
        if (!CharacterCreationCompositeBaselineReader.TryRead(workspace, out var composite))
            return Blocked<CharacterCreationLifestylesCompletionInputs>(CharacterCreationLifestyleOutcomes.Blocked,
                CharacterCreationCompositeBaselineReader.Invalid);
        if (composite is not null)
        {
            var magic = new CharacterCreationMagicResonanceService(_workspaceStore, resolver)
                .LoadCompletionInputs(new(workspace.Id));
            if (magic.Value is null)
                return new(CharacterCreationLifestyleOutcomes.Blocked, null, magic.Blockers);
            var selected = composite.Selections;
            var current = PreviewCompletion(inputs, magic.Value, selected.AttributeAllocations,
                selected.MagicSelections, selected.QualityOptionIds, selected.TotalKarmaInvestment,
                selected.Gear, selected.Lifestyles, selected.StartingLifestyleId, loadout: null,
                previewReuse: contactsPreviewReuse);
            if (current.Blockers.Count != 0)
                return new(CharacterCreationLifestyleOutcomes.Blocked, null, current.Blockers);
            if (current.Value?.Gear.Resources.UpstreamBudget.Qualities is { } upstream)
                contactsPreviewReuse?.RememberUpstream(inputs.Qualities, selected.AttributeAllocations,
                    selected.QualityOptionIds, upstream);
        }
        return new(CharacterCreationLifestyleOutcomes.Available, DetachCompletion(inputs), []);
    }

    /// <summary>
    /// Recompute every upstream purchase and the complete Lifestyle list. Costs
    /// are paid from creation funding, never from the later starting-cash roll.
    /// </summary>
    public static CharacterCreationLifestyleResult<CharacterCreationLifestylesCompletionProjection> PreviewCompletion(
        CharacterCreationLifestylesCompletionInputs inputs,
        CharacterCreationMagicResonanceCompletionInputs magicInputs,
        IReadOnlyList<CharacterCreationAttributeAllocation> attributeAllocations,
        CharacterCreationMagicResonanceSelections magicSelections,
        IReadOnlyList<string> qualityOptionIds,
        int totalKarmaInvestment,
        IReadOnlyList<CharacterCreationGearSelection> basket,
        IReadOnlyList<CharacterCreationLifestyleConfiguration> lifestyles,
        Guid? startingLifestyleId,
        CancellationToken cancellationToken = default)
        => PreviewCompletion(inputs, magicInputs, attributeAllocations, magicSelections, qualityOptionIds,
            totalKarmaInvestment, basket, lifestyles, startingLifestyleId, null, cancellationToken);

    internal static CharacterCreationLifestyleResult<CharacterCreationLifestylesCompletionProjection> PreviewCompletion(
        CharacterCreationLifestylesCompletionInputs inputs,
        CharacterCreationMagicResonanceCompletionInputs magicInputs,
        IReadOnlyList<CharacterCreationAttributeAllocation> attributeAllocations,
        CharacterCreationMagicResonanceSelections magicSelections,
        IReadOnlyList<string> qualityOptionIds,
        int totalKarmaInvestment,
        IReadOnlyList<CharacterCreationGearSelection> basket,
        IReadOnlyList<CharacterCreationLifestyleConfiguration> lifestyles,
        Guid? startingLifestyleId,
        CharacterCreationLoadoutCompletionProjection? loadout,
        CancellationToken cancellationToken = default,
        Action<CompleteGraphExecution>? observeCompleteGraph = null,
        CharacterCreationCompleteAssessment? completeAuthority = null,
        CharacterCreationContactsService.CompletionPreviewReuse? previewReuse = null)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(magicInputs);
        ArgumentNullException.ThrowIfNull(attributeAllocations);
        ArgumentNullException.ThrowIfNull(magicSelections);
        ArgumentNullException.ThrowIfNull(qualityOptionIds);
        ArgumentNullException.ThrowIfNull(basket);
        ArgumentNullException.ThrowIfNull(lifestyles);
        cancellationToken.ThrowIfCancellationRequested();
        if (!CharacterCreationKarmaLifestylesRules.TryFreeze(lifestyles, out var frozen))
            return Blocked<CharacterCreationLifestylesCompletionProjection>(CharacterCreationLifestyleOutcomes.Invalid,
                CharacterCreationLifestylesBlockers.InvalidMutation);
        inputs = DetachCompletion(inputs);
        magicInputs = DetachCompletion(magicInputs);
        attributeAllocations = attributeAllocations.ToArray();
        magicSelections = DetachCompletion(magicSelections);
        qualityOptionIds = qualityOptionIds.ToArray();
        basket = basket.ToArray();
        string? preparationKey = previewReuse?.CreateLifestyleKey(inputs, magicInputs,
            attributeAllocations, magicSelections, qualityOptionIds, totalKarmaInvestment);
        if (previewReuse?.TryTakeLifestyle(preparationKey!, cancellationToken) is { } reused)
            return reused.Preview(basket, frozen, startingLifestyleId, loadout, cancellationToken,
                observeCompleteGraph, completeAuthority);
        var prepared = PrepareDetachedCompletionPreview(inputs, magicInputs, attributeAllocations,
            magicSelections, qualityOptionIds, totalKarmaInvestment, cancellationToken);
        if (prepared.Value is not { } session)
            return new(prepared.Outcome, null, prepared.Blockers);
        var result = session.Preview(basket, frozen, startingLifestyleId, loadout, cancellationToken,
            observeCompleteGraph, completeAuthority);
        if (result is { Outcome: CharacterCreationLifestyleOutcomes.Available, Value: not null, Blockers.Count: 0 })
            previewReuse?.RememberLifestyle(preparationKey!, session);
        return result;
    }

    // Only private copies admitted for this call enter this preparation boundary.
    // Attribute/magic/quality choices and investment are invariant here. Gear,
    // Lifestyle effects/costs and loadout costs remain independently priced for
    // every cumulative basket; this session grants no save/finalization authority.
    internal static CharacterCreationLifestyleResult<CompletionPreviewSession> PrepareDetachedCompletionPreview(
        CharacterCreationLifestylesCompletionInputs inputs,
        CharacterCreationMagicResonanceCompletionInputs magicInputs,
        IReadOnlyList<CharacterCreationAttributeAllocation> attributeAllocations,
        CharacterCreationMagicResonanceSelections magicSelections,
        IReadOnlyList<string> qualityOptionIds,
        int totalKarmaInvestment,
        CancellationToken cancellationToken,
        Action? upstreamBudgetEvaluated = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidCompletionInputs(inputs))
            return Blocked<CompletionPreviewSession>(CharacterCreationLifestyleOutcomes.Blocked,
                CharacterCreationLifestylesBlockers.AuthorityUnavailable);

        var gearResult = CharacterCreationGearService.PrepareDetachedCompletionPreview(inputs.Gear, magicInputs, inputs.Qualities,
            attributeAllocations, magicSelections, qualityOptionIds, totalKarmaInvestment, cancellationToken,
            upstreamBudgetEvaluated);
        if (gearResult.Value is not { } gear)
            return new(gearResult.Outcome == CharacterCreationGearOutcomes.Conflict
                    ? CharacterCreationLifestyleOutcomes.Conflict : CharacterCreationLifestyleOutcomes.Blocked,
                null, Normalize(gearResult.Blockers.Append(CharacterCreationLifestylesCompletionSchemas.UpstreamBudgetUnavailable)));
        return new(CharacterCreationLifestyleOutcomes.Available, new CompletionPreviewSession(inputs, magicInputs, gear), []);
    }

    internal sealed class CompletionPreviewSession(
        CharacterCreationLifestylesCompletionInputs inputs,
        CharacterCreationMagicResonanceCompletionInputs magicInputs,
        CharacterCreationGearService.CompletionPreviewSession gearSession)
    {
        internal CharacterCreationLifestyleResult<CharacterCreationLifestylesCompletionProjection> Preview(
            IReadOnlyList<CharacterCreationGearSelection> basket,
            IReadOnlyList<CharacterCreationLifestyleConfiguration> lifestyles,
            Guid? startingLifestyleId,
            CharacterCreationLoadoutCompletionProjection? loadout,
            CancellationToken cancellationToken,
            Action<CompleteGraphExecution>? observeCompleteGraph = null,
            CharacterCreationCompleteAssessment? completeAuthority = null)
        {
            ArgumentNullException.ThrowIfNull(basket);
            ArgumentNullException.ThrowIfNull(lifestyles);
            cancellationToken.ThrowIfCancellationRequested();
            if (!CharacterCreationKarmaLifestylesRules.TryFreeze(lifestyles, out var frozen))
                return Blocked<CharacterCreationLifestylesCompletionProjection>(CharacterCreationLifestyleOutcomes.Invalid,
                    CharacterCreationLifestylesBlockers.InvalidMutation);
            var gearResult = gearSession.Preview(basket, cancellationToken);
            if (gearResult.Value is not { } gear)
                return new(gearResult.Outcome == CharacterCreationGearOutcomes.Conflict
                        ? CharacterCreationLifestyleOutcomes.Conflict : CharacterCreationLifestyleOutcomes.Blocked,
                    null, Normalize(gearResult.Blockers.Append(CharacterCreationLifestylesCompletionSchemas.UpstreamBudgetUnavailable)));
            // Insufficient funds is still an exactly source-priced full basket.
            // Any other basket failure must not be repriced as a valid partial list.
            if (gear.Budget.Blockers.Any(blocker => blocker != CharacterCreationGearBlockers.InsufficientFunds))
                return new(CharacterCreationLifestyleOutcomes.Blocked, null, gear.Blockers);
            if (loadout is not null && (loadout.Blockers.Count != 0 || loadout.PurchaseCost < 0m
                    || loadout.ProjectionDigest != CharacterCreationLoadoutCompletionRules.ComputeProjectionDigest(loadout)))
                return Blocked<CharacterCreationLifestylesCompletionProjection>(CharacterCreationLifestyleOutcomes.Blocked,
                    CharacterCreationLoadoutCompletionSchemas.AuthorityUnavailable);
            decimal loadoutCost = loadout?.PurchaseCost ?? inputs.Gear.Resources.LoadoutDraft?.PurchaseCost ?? 0m;
            // Gear's basket budget excludes the separately retained augmentation reservation.
            decimal augmentationCost = inputs.Gear.Resources.AugmentationDraft?.PurchaseCost ?? 0m;
            decimal lifestyleFunds = gear.Budget.RemainingNuyen - loadoutCost - augmentationCost;
            if (lifestyleFunds < 0m)
                return Blocked<CharacterCreationLifestylesCompletionProjection>(CharacterCreationLifestyleOutcomes.Blocked,
                    CharacterCreationResourcesBlockers.InsufficientNuyen);
            IReadOnlyList<string> purchaseAnchors = loadout is null ? gear.SourceAnchorIds : gear.SourceAnchorIds
                .Concat(loadout.Lines.SelectMany(row => row.SourceAnchorIds))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            // Gear evaluated these same detached inputs through Resources and the
            // completion budget. Its admitted graph already owns the quality preview.
            cancellationToken.ThrowIfCancellationRequested();
            var qualities = gear.Resources.UpstreamBudget.Qualities;
            var pricing = CompleteGraphExecution.Price(new(inputs.Authority, inputs.Qualities.PrerequisiteDraft,
                magicInputs.SelectedTalent.GrantedQualitySources ?? [], qualities.Qualities.Selections,
                qualities.ProposalDigest, frozen, startingLifestyleId, lifestyleFunds,
                purchaseAnchors, gear.Blockers), cancellationToken, observeCompleteGraph, completeAuthority);
            if (pricing.Value is not { } priced)
                return new(pricing.Outcome, null, pricing.Blockers);

            CharacterCreationResourcesCompletionProjection funding;
            try
            {
                funding = CharacterCreationResourcesService.RepriceCompletionPurchases(inputs.Gear.Resources,
                    gear.Resources, gear.Budget.BasketCost, priced.FullLifestyleCost, loadoutCost);
            }
            catch (OverflowException)
            {
                return Blocked<CharacterCreationLifestylesCompletionProjection>(CharacterCreationLifestyleOutcomes.Blocked,
                    CharacterCreationLifestylesBlockers.AuthorityUnavailable);
            }
            // Rebuild rather than keep the superseded old-Lifestyle funding shortage.
            // All upstream rules and exact Gear basket failures are retained.
            string[] gearBlockers = Normalize(funding.Blockers.Concat(gear.Budget.Blockers));
            gear = gear with { Resources = funding, Blockers = gearBlockers, ProposalDigest = string.Empty };
            gear = gear with { ProposalDigest = CharacterCreationGearCompletionRules.ComputeProjectionDigest(gear) };
            string[] normalized = Normalize(priced.Blockers.Concat(gearBlockers));
            var projection = new CharacterCreationLifestylesCompletionProjection(
                CharacterCreationLifestylesCompletionSchemas.ProjectionV1, inputs.Binding, inputs.SnapshotDigest,
                gear, qualities, priced.Authority, priced.Lifestyles, startingLifestyleId, priced.Budget,
                priced.SourceAnchorIds, normalized, string.Empty);
            projection = projection with
            {
                ProposalDigest = CharacterCreationLifestylesCompletionRules.ComputeProjectionDigest(projection)
            };
            cancellationToken.ThrowIfCancellationRequested();
            return new(normalized.Length == 0 ? CharacterCreationLifestyleOutcomes.Available : CharacterCreationLifestyleOutcomes.Blocked,
                DetachCompletion(projection), normalized);
        }
    }

    /// <summary>
    /// Shared source/effect pricing without a fabricated saved graph. The seed
    /// names the admitted quality evaluation for deterministic derived authority;
    /// it is not asserted to be a digest of these selected rows.
    /// </summary>
    internal static CharacterCreationLifestyleResult<SelectedCompletionLifestylesPrice> PriceSelectedCompletion(
        SelectedCompletionLifestylesPricingInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        input = DetachCompletion(input);
        if (input.Authority is null || input.Prerequisite is null
            || input.TalentQualitySources is null || input.QualitySelections is null
            || input.GearSourceAnchorIds is null || input.GearBlockersBeforeReplacement is null
            || input.RemainingNuyenAfterGear < 0m
            || !CharacterCreationLifestylesRules.IsCanonicalDigest(input.QualityProjectionProvenanceSeed)
            || !CharacterCreationLifestylesRules.IsValidAuthority(input.Authority)
            || !CharacterCreationKarmaLifestylesRules.TryFreeze(input.Lifestyles, out var frozen))
            return Blocked<SelectedCompletionLifestylesPrice>(CharacterCreationLifestyleOutcomes.Blocked,
                CharacterCreationLifestylesBlockers.AuthorityUnavailable);
        if (!AreCompletionGrantEffectsSupported(input.Prerequisite, input.TalentQualitySources)
            || !TryCompletionAuthority(input.Authority, input.Prerequisite, input.QualitySelections,
                input.QualityProjectionProvenanceSeed, out var authority))
            return Blocked<SelectedCompletionLifestylesPrice>(CharacterCreationLifestyleOutcomes.Blocked,
                CharacterCreationLifestylesBlockers.UnsupportedSemantics);
        var rows = new List<CharacterCreationLifestyleProjection>(frozen.Length);
        var findings = new List<string>();
        decimal lifestyleCost = 0m;
        foreach (var configuration in frozen)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!CharacterCreationLifestylesRules.TryProject(configuration, authority, out var row, out var blockers))
                return new(CharacterCreationLifestyleOutcomes.Blocked, null,
                    Normalize(input.GearBlockersBeforeReplacement.Concat(blockers)));
            try { lifestyleCost = checked(lifestyleCost + row.Economics.TotalCost); }
            catch (OverflowException)
            {
                return Blocked<SelectedCompletionLifestylesPrice>(CharacterCreationLifestyleOutcomes.Blocked,
                    CharacterCreationLifestylesBlockers.AuthorityUnavailable);
            }
            rows.Add(row);
        }
        if (frozen.Length == 0 ? input.StartingLifestyleId is not null
            : input.StartingLifestyleId is null || frozen.All(row => row.LifestyleId != input.StartingLifestyleId))
            findings.Add(CharacterCreationLifestylesCompletionSchemas.StartingLifestyleRequired);
        decimal total = input.RemainingNuyenAfterGear;
        decimal overspend = lifestyleCost > total ? lifestyleCost - total : 0m;
        if (overspend > 0m) findings.Add(CharacterCreationLifestylesBlockers.InsufficientFunds);
        string[] anchors = authority.SourceAnchorIds.Concat(rows.SelectMany(row => row.SourceAnchorIds))
            .Concat(input.GearSourceAnchorIds).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var budget = new CharacterCreationLifestyleBudget(total, lifestyleCost,
            Math.Max(0m, total - lifestyleCost), overspend, true,
            overspend > 0m ? [CharacterCreationLifestylesBlockers.InsufficientFunds] : [], anchors);
        string[] normalized = Normalize(findings);
        cancellationToken.ThrowIfCancellationRequested();
        return new(normalized.Length == 0 ? CharacterCreationLifestyleOutcomes.Available : CharacterCreationLifestyleOutcomes.Blocked,
            new(authority, rows.ToArray(), input.StartingLifestyleId, lifestyleCost, budget, anchors, normalized), normalized);
    }

    private static bool IsValidCompletionInputs(CharacterCreationLifestylesCompletionInputs inputs)
    {
        if (inputs.Schema != CharacterCreationLifestylesCompletionSchemas.InputsV1
            || inputs.Binding is not { } binding || inputs.Authority is not { } authority
            || inputs.Gear is not { State.Binding: { } gear,
                Resources: { Authority: not null, PrerequisiteDraft: not null } resources }
            || inputs.Qualities is not { Binding: { } qualities, PrerequisiteDraft: { } prerequisite }
            || authority.Blockers is null || authority.SourceAnchorIds is null
            || authority.LifestyleOptions is null || authority.QualityOptions is null
            || authority.LifestyleOptions.Any(option => option is null || option.Blockers is null
                || option.SourceAnchorIds is null || option.BuiltInQualities is null)
            || authority.QualityOptions.Any(option => option is null || option.Blockers is null
                || option.SourceAnchorIds is null || option.AllowedFreeLifestyleNames is null)
            || !CharacterCreationLifestylesRules.IsValidAuthority(authority)
            || binding.WorkspaceRevision != binding.ContentRevision || binding.ContentRevision <= 0
            || binding.ContentRevision != binding.SavedRevision
            || !CharacterCreationLifestylesRules.IsCanonicalDigest(binding.ContentDigest)
            || binding.AuxiliaryStateDigest is not { Length: 64 }
            || binding.AuxiliaryStateDigest.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
            || !SameCompletionDigest(binding.SourceDigest, authority.SourceDigest)
            || !SameCompletionDigest(binding.RulesDigest, CompletionRulesDigest(authority))
            || !SameCompletionDigest(binding.RuntimeDigest, authority.RuntimeDigest)
            || !SameCompletionDigest(inputs.SnapshotDigest, CharacterCreationLifestylesCompletionRules.ComputeInputsDigest(inputs))
            || binding.WorkspaceId != gear.WorkspaceId || binding.WorkspaceId != qualities.WorkspaceId
            || binding.ContentRevision != gear.ContentRevision || binding.ContentRevision != qualities.ContentRevision
            || binding.SavedRevision != gear.SavedRevision || binding.SavedRevision != qualities.SavedRevision
            || !SameCompletionDigest(binding.ContentDigest, gear.RawCharacterXmlDigest)
            || !SameCompletionDigest(binding.ContentDigest, qualities.RawCharacterXmlDigest)
            || !SameCompletionDigest(binding.AuxiliaryStateDigest, gear.AuxiliaryStateDigest)
            || !SameCompletionDigest(binding.AuxiliaryStateDigest, qualities.AuxiliaryStateDigest)
            || authority.SettingsProfileId != prerequisite.SettingsProfileId
            || authority.SettingsProfileId != resources.Authority.SettingsProfileId
            || !SameCompletionDigest(authority.ProfileDigest, resources.Authority.ProfileDigest)
            || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(prerequisite, resources.PrerequisiteDraft)
            || !CharacterCreationKarmaLifestylesRules.TryFreeze(inputs.Lifestyles, out _)
            || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(inputs.Lifestyles,
                resources.LifestylesDraft?.Lifestyles ?? [])
            || !CharacterCreationResourcesService.TryGetRetainedCompletionLifestyleCost(resources, out _))
            return false;
        return true;
    }

    private static bool TryCompletionAuthority(CharacterCreationLifestylesAuthority original,
        CharacterCreationPrerequisiteDraft prerequisite, IReadOnlyList<CharacterCreationQualitySelection> qualitySelections,
        string qualityProjectionProvenanceSeed, out CharacterCreationLifestylesAuthority effective)
    {
        effective = CharacterCreationLifestylesAuthority.Unavailable;
        if (!CharacterCreationLifestyleImprovementRules.IsValidPurchasedQualityCosts(original.PurchasedQualityCosts)
            || !CharacterCreationLifestyleImprovementRules.TryProjectPurchasedQualityCosts(qualitySelections, out var costs)
            || !CharacterCreationLegacySourceProjector.TryProjectCompletionQualityEffects(qualitySelections,
                out var effects)) return false;
        int level = original.TrustFundLevel;
        foreach (var effect in effects)
        {
            // The shared consumer above admits both bounded lifestyle cost types.
            if (effect.ImprovementType != "TrustFund") continue;
            if (effect.ImprovedName.Length != 0 || effect.Value is < 1m or > 4m
                || effect.Value != decimal.Truncate(effect.Value) || level != 0) return false;
            level = (int)effect.Value;
        }
        // C2 gen3: bind the admitted source-backed pending heritage lifestyle
        // surcharge into the effective MetatypeCostPercent exactly once, before
        // materialization (Standard Low Lifestyle quotes 2400, not 2000).
        // Provenance/digest strings mirror the resolver's racial fold exactly
        // (resolver lines 6114-6125); the Karma path adds the same way.
        // Refuse a nonzero incoming percent so historical replay cannot
        // double-bind the same source-backed bonus.
        decimal heritagePercent = 0m;
        var heritage = prerequisite?.HeritageSelection;
        if (heritage?.BaseBonuses is { } baseBonuses && baseBonuses.LifestyleCostPercent != 0)
        {
            if (original.MetatypeCostPercent != 0m
                || baseBonuses.LifestyleCostPercent is < 0 or > 100)
            {
                effective = CharacterCreationLifestylesAuthority.Unavailable;
                return false;
            }
            heritagePercent = baseBonuses.LifestyleCostPercent;
        }
        var candidate = original with
        {
            TrustFundLevel = level,
            // Replace the purchased-quality layer; retained authority already
            // contains it. Removal also reprices the entire lifestyle basket.
            PurchasedQualityCosts = costs,
            GmPolicyDigest = CharacterCreationFinalizationDigest.Compute(new
            {
                original.GmPolicyDigest, OriginalAuthority = original.AuthorityDigest,
                Qualities = qualityProjectionProvenanceSeed, TrustFundLevel = level
            }),
            AuthorityDigest = string.Empty
        };
        if (costs is not null || original.PurchasedQualityCosts is not null)
            candidate = candidate with { GmPolicyDigest = CharacterCreationFinalizationDigest.Compute(new
            {
                PreviousPolicyDigest = candidate.GmPolicyDigest, PurchasedQualityCosts = costs
            }) };
        // Pending Basic effects and discounts must identify their semantics.
        // Leave both historical no-Basic runtime paths byte-for-byte unchanged.
        bool hasBasicCosts = costs?.Occurrences.Any(effect =>
            effect.EffectType == CharacterCreationLifestyleCostEffectType.BasicLifestyleCost) == true;
        if (hasBasicCosts || costs?.Occurrences.Any(effect => effect.Percentage < 0m) == true)
            candidate = candidate with { RuntimeDigest = CharacterCreationSkillsDigest.Compute(new
            {
                PreviousRuntimeDigest = original.RuntimeDigest,
                PurchasedQualityCostLayer = hasBasicCosts
                    ? "unconditional-source-occurrences-min-minus100-standard-only-basic-after-racial-before-outings-v3"
                    : "unconditional-source-occurrences-min-minus100-after-racial-before-outings-v2"
            }) };
        if (heritagePercent != 0m)
        {
            candidate = candidate with
            {
                MetatypeCostPercent = checked(original.MetatypeCostPercent + heritagePercent),
                GmPolicyDigest = CharacterCreationSkillsDigest.Compute(new
                {
                    PreviousPolicyDigest = candidate.GmPolicyDigest,
                    MetatypeCostPercent = heritagePercent
                }),
                RuntimeDigest = CharacterCreationSkillsDigest.Compute(new
                {
                    PreviousRuntimeDigest = original.RuntimeDigest,
                    MetatypeCostLayer = "unconditional-global-racial-after-split-before-outings-v1"
                })
            };
        }
        effective = candidate with { AuthorityDigest = CharacterCreationLifestylesRules.ComputeAuthorityDigest(candidate) };
        return CharacterCreationLifestylesRules.IsValidAuthority(effective);
    }

    private static bool AreCompletionGrantEffectsSupported(CharacterCreationPrerequisiteDraft prerequisite,
        IReadOnlyList<CharacterCreationTalentQualitySource> talentSources)
        // Grant effects are not purchased selections. Admit only the exact
        // shared supported source grammar, never silently ignore a future
        // Lifestyle-changing (or unknown) racial/talent grant.
        => CharacterCreationLegacySourceProjector.AreCompletionGrantEffectsIndependent(prerequisite, talentSources);

    private static string CompletionRulesDigest(CharacterCreationLifestylesAuthority authority)
        => CharacterCreationLifestylesDigestForApplication(new
        {
            CharacterCreationLifestylesSchemas.RulesV1, authority.ProfileDigest, authority.GmPolicyDigest,
            CharacterCreationLifestyleSourceAnchors.All
        });

    private static bool SameCompletionDigest(string? left, string? right)
        => CharacterCreationGearRules.DigestsEqual(left, right);

    private static T DetachCompletion<T>(T value)
        => Chummer.Contracts.Workspaces.WorkspaceDocumentAuxiliaryStateJsonConverter.DetachCreationCompletion(value);
}
