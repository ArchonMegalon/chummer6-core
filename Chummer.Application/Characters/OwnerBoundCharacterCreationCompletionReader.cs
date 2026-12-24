using System.Text.Json;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>
/// Reads the original completion inputs under one exact owner lease, one source
/// operation scope and one actual workspace observation. It never creates drafts
/// or writes a runner; the detached bundle must still pass the combined review.
/// </summary>
public sealed partial class OwnerBoundCharacterCreationCompletionReader(
    IWorkspaceStore store,
    IOwnerContextAccessor ownerContext,
    ICharacterSourceDataResolver sourceResolver,
    ICharacterFileQueries characterQueries) : IOwnerBoundCharacterCreationCompletionReader
{
    private static readonly System.Diagnostics.ActivitySource CompositeInputActivities =
        new(CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion.ActivitySourceName);

    public CharacterCreationFoundationResult<CharacterCreationRuleSourcePreparation> LoadCompletionInputsWithRuleSourceExecution(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request, bool includeLoadout = false,
        CancellationToken cancellationToken = default)
        => LoadRuleSourceExecution(expectedOwner, request, includeLoadout, cancellationToken,
            CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV1);

    public CharacterCreationFoundationResult<CharacterCreationRuleSourcePreparation> LoadCompletionInputsWithPurchaseSourceExecution(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request, bool includeLoadout = false,
        CancellationToken cancellationToken = default)
        => LoadRuleSourceExecution(expectedOwner, request, includeLoadout, cancellationToken,
            CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV2);

    public CharacterCreationFoundationResult<CharacterCreationRuleSourcePreparation> LoadCompletionInputsWithSourcebookSelectionExecution(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request,
        bool includeLoadout = false, CancellationToken cancellationToken = default)
        => LoadRuleSourceExecution(expectedOwner, request, includeLoadout, cancellationToken,
            CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV2, sourcebooks: true);

    // New requests explicitly opt in. Existing sourcebook and purchase readers
    // retain V2 so historical callers do not acquire different graph output.
    public CharacterCreationFoundationResult<CharacterCreationRuleSourcePreparation> LoadCompletionInputsWithMovementSourceExecution(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request,
        bool includeLoadout = false, bool includeSourcebooks = false, CancellationToken cancellationToken = default)
        => LoadRuleSourceExecution(expectedOwner, request, includeLoadout, cancellationToken,
            CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV3, sourcebooks: includeSourcebooks);

    public CharacterCreationFoundationResult<CharacterCreationRuleSourcePreparation> LoadCompletionInputsWithInitiativeSourceExecution(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request,
        bool includeLoadout = false, bool includeSourcebooks = false, CancellationToken cancellationToken = default)
        => LoadRuleSourceExecution(expectedOwner, request, includeLoadout, cancellationToken,
            CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4, sourcebooks: includeSourcebooks);

    private CharacterCreationFoundationResult<CharacterCreationRuleSourcePreparation> LoadRuleSourceExecution(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request, bool includeLoadout,
        CancellationToken cancellationToken, string ruleSourceExecutionSchema, bool sourcebooks = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if ((expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return new(CharacterCreationFoundationOutcomes.Conflict, null, [CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
        using (lease)
        {
            CharacterCreationRuleSourceCapture? capture = null;
            WorkspaceStoredDocument? original = null;
            CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> loaded;
            using (var scope = (sourceResolver as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope())
            {
                var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, request.WorkspaceId, reuseReadObservation: true);
                loaded = LoadFromObservation(view, scope ?? sourceResolver, characterQueries,
                    request with { IncludeKarmaPurchasePolicy = true }, cancellationToken, includeLoadout,
                    includeEffectivePolicy: true, includeConsumerPolicy: true, knowledgeModifiers: true,
                    policyConsumption: true, includeOriginalCharacter: true, includeRuleSourceExecution: true,
                    captured: value => capture = value, ruleSourceExecutionSchema: ruleSourceExecutionSchema, includeSourcebooks: sourcebooks);
                // This view reuses the complete observation from the same owner
                // lease and load. A portable snapshot omits its local provenance.
                if (loaded.Value is not null) original = view.Get(request.WorkspaceId).Value;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (lease.Stamp != expectedOwner || loaded.Value is null || capture is null || original is null)
                return new(CharacterCreationFoundationOutcomes.Blocked, null,
                    loaded.Blockers.Count > 0 ? loaded.Blockers : [CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
            loaded = loaded with { Value = loaded.Value with
            {
                Skills = new OwnerBoundCharacterCreationSkillsService(store, ownerContext, sourceResolver)
                    .AttachSavedChoiceAdmission(expectedOwner, loaded.Value.Skills, token =>
                    {
                        var fresh = LoadRuleSourceExecution(expectedOwner, request, includeLoadout,
                            token, ruleSourceExecutionSchema, sourcebooks);
                        return new(fresh.Outcome, fresh.Value?.Inputs.Skills, fresh.Blockers);
                    })
            } };
            return new(CharacterCreationFoundationOutcomes.Success,
                new(loaded.Value, new(capture, characterQueries, expectedOwner.Owner.Value, original)), []);
        }
    }

    public CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> LoadCompletionInputsWithOriginalCharacter(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request, bool includeLoadout = false,
        CancellationToken cancellationToken = default)
        => Load(expectedOwner, request with { IncludeKarmaPurchasePolicy = true }, includeLoadout,
            cancellationToken, includeEffectivePolicy: true, includeConsumerPolicy: true,
            knowledgeModifiers: true, policyConsumption: true, includeOriginalCharacter: true);

    /// <summary>Explicit current setting-accounting read. Historical entry points
    /// retain their exact schemas and omitted fields.</summary>
    public CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> LoadCompletionInputsWithPolicyConsumption(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request, bool includeLoadout = false,
        CancellationToken cancellationToken = default)
        => Load(expectedOwner, request with { IncludeKarmaPurchasePolicy = true }, includeLoadout, cancellationToken,
            includeEffectivePolicy: true, includeConsumerPolicy: true, knowledgeModifiers: true, policyConsumption: true);

    /// <summary>Opt-in source-backed category knowledge pricing. Ordinary readers
    /// and already recorded consumer versions keep their original catalogs/bytes.</summary>
    public CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> LoadCompletionInputsWithKnowledgeModifiers(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request, bool includeLoadout = false,
        CancellationToken cancellationToken = default)
        => Load(expectedOwner, request with { IncludeKarmaPurchasePolicy = true }, includeLoadout, cancellationToken,
            includeEffectivePolicy: true, includeConsumerPolicy: true, knowledgeModifiers: true);

    /// <summary>Explicit read/review opt-in for typed consumer policy evidence.
    /// V4 selected replay independently verifies its bounded original-input projection.</summary>
    public CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> LoadCompletionInputsWithConsumerPolicy(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request, bool includeLoadout = false,
        CancellationToken cancellationToken = default)
        => Load(expectedOwner, request, includeLoadout, cancellationToken,
            includeEffectivePolicy: true, includeConsumerPolicy: true);

    public CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> LoadCompletionInputsWithEffectivePolicy(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request, bool includeLoadout = false,
        CancellationToken cancellationToken = default)
        => Load(expectedOwner, request, includeLoadout, cancellationToken, includeEffectivePolicy: true);

    public CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> LoadCompletionInputs(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request,
        CancellationToken cancellationToken = default)
        => Load(expectedOwner, request, false, cancellationToken);

    public CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> LoadCompletionInputsWithLoadout(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = Load(expectedOwner, request, true, cancellationToken);
        if (result.Value is null && result.Blockers.Contains(CharacterCreationSkillsBlockers.WorkspaceUnavailable)
            && store is IRetainedCreationStarterStore retained)
            return retained.ReadStarterInputs(ownerContext, expectedOwner, request, cancellationToken) ?? result;
        return result;
    }

    public CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> LoadCompletionDisplayInputs(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = Load(expectedOwner, request, true, cancellationToken, selectDisplayInputs: true);
        if (result.Value is null && result.Blockers.Contains(CharacterCreationSkillsBlockers.WorkspaceUnavailable)
            && store is IRetainedCreationStarterStore retained)
            return retained.ReadStarterInputs(ownerContext, expectedOwner, request, cancellationToken) ?? result;
        return result;
    }

    private CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> Load(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request,
        bool includeLoadout, CancellationToken cancellationToken, bool includeEffectivePolicy = false,
        bool includeConsumerPolicy = false, bool knowledgeModifiers = false, bool policyConsumption = false,
        bool includeOriginalCharacter = false, bool selectDisplayInputs = false)
    {
        using var history = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if ((expectedOwner.Owner.UsesLocalSingleUserValue && !expectedOwner.Owner.IsLocalSingleUser)
            || !OwnerContextAdmission.TryAcquire(ownerContext, expectedOwner, out var lease))
            return Reject([CharacterCreationCompletionReviewSchemas.SnapshotConflict],
                CharacterCreationFoundationOutcomes.Conflict);
        using (lease)
        {
            using ICharacterSourceDataResolverOperationScope? scope =
                (sourceResolver as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
            ICharacterSourceDataResolver resolver = scope ?? sourceResolver;
            var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner,
                request.WorkspaceId, reuseReadObservation: true);
            bool savedComposite = false;
            if (selectDisplayInputs)
            {
                // The normal manual reader already needs this complete Get. Reuse
                // its validated, owner-confined observation within this load only.
                // Presence selects a reader; it never authorizes display by itself.
                var observed = view.Get(request.WorkspaceId);
                cancellationToken.ThrowIfCancellationRequested();
                if (lease.Stamp != expectedOwner)
                    return Reject([CharacterCreationCompletionReviewSchemas.SnapshotConflict],
                        CharacterCreationFoundationOutcomes.Conflict);
                if (!observed.Success || observed.Value is null)
                    return Reject([CharacterCreationSkillsBlockers.WorkspaceUnavailable]);
                savedComposite = observed.Value.Document.AuxiliaryState.CharacterCreationCompletionDrafts is { Count: > 0 };
            }
            var result = LoadFromObservation(view, resolver, characterQueries,
                savedComposite ? request with { IncludeKarmaPurchasePolicy = true } : request,
                cancellationToken, includeLoadout,
                includeEffectivePolicy: savedComposite || includeEffectivePolicy,
                includeConsumerPolicy: savedComposite || includeConsumerPolicy,
                knowledgeModifiers: savedComposite || knowledgeModifiers,
                policyConsumption: savedComposite || policyConsumption,
                includeOriginalCharacter: savedComposite || includeOriginalCharacter,
                includeRuleSourceExecution: savedComposite,
                ruleSourceExecutionSchema: CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4,
                includeSourcebooks: savedComposite);
            if (savedComposite && result.Value is { CompositeBaseline: null })
                result = Reject([CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
            cancellationToken.ThrowIfCancellationRequested();
            if (lease.Stamp == expectedOwner && result.Value is { } admitted)
                result = result with { Value = admitted with
                {
                    Skills = new OwnerBoundCharacterCreationSkillsService(store, ownerContext, sourceResolver)
                        .AttachSavedChoiceAdmission(expectedOwner, admitted.Skills, token =>
                        {
                            // Reacquire the owner and source scope using the same
                            // continuation/settings mode, never the disposed view.
                            var fresh = Load(expectedOwner, request, includeLoadout, token,
                                includeEffectivePolicy, includeConsumerPolicy, knowledgeModifiers,
                                policyConsumption, includeOriginalCharacter, selectDisplayInputs);
                            return new(fresh.Outcome, fresh.Value?.Skills, fresh.Blockers);
                        })
                } };
            return lease.Stamp == expectedOwner ? result
                : Reject([CharacterCreationCompletionReviewSchemas.SnapshotConflict],
                    CharacterCreationFoundationOutcomes.Conflict);
        }
    }

    // The proposal can only select an exactly matching server-derived variant. No
    // client version flag, copied digest or portable archive grants live authority.
    internal static CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> LoadForProposal(
        IWorkspaceStore view, ICharacterSourceDataResolver resolver, ICharacterFileQueries characterQueries,
        CharacterCreationSkillsLoadRequest request, CharacterCreationCompletionReviewRequest proposal,
        CancellationToken cancellationToken, CharacterCreationRuleSourceCapture? retainedCapture = null,
        Action<CharacterCreationRuleSourceCapture>? captured = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CharacterCreationCompletionReviewRules.HasValidAdditionalConsumerExecution(proposal)
            || !CharacterCreationCompletionReviewRules.HasValidRuleSourceExecution(proposal)
            || !CharacterCreationCompletionReviewRules.HasValidMaximumAttributesDefaultExecution(proposal)
            || !CharacterCreationCompletionReviewRules.HasValidOriginalCharacterExecution(proposal))
            return Reject([CharacterCreationCompleteAssessment.Invalid]);
        // A reviewed no-purchase vehicle decision still binds the vehicle source capture.
        // Cash, review and transaction reloads must reproduce that exact observation.
        request = request with { IncludeVehicleCompletion = proposal.Selections.Vehicles is not null };
        return LoadFromObservation(view, resolver, characterQueries, request, cancellationToken,
            includeLoadout: proposal.Selections.Loadout is not null,
            includeEffectivePolicy: proposal.EffectivePolicyDigest is not null || proposal.PolicyRequirement != CharacterCreationPolicyRequirement.None,
            includeConsumerPolicy: proposal.PolicyConsumptionSchema is not null,
            expectedPolicyDigest: proposal.EffectivePolicyDigest, expectedInputsDigest: proposal.InputsSnapshotDigest,
            knowledgeModifiers: proposal.PolicyConsumptionSchema is not null,
            policyConsumption: proposal.PolicyConsumptionSchema is not null,
            includeOriginalCharacter: proposal.OriginalCharacterExecutionSchema is not null,
            includeRuleSourceExecution: proposal.RuleSourceExecutionSchema is not null, retainedCapture: retainedCapture,
            expectedCaptureDigest: proposal.RuleSourceCaptureDigest, captured: captured,
            ruleSourceExecutionSchema: proposal.RuleSourceExecutionSchema ?? CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV1,
            includeSourcebooks: proposal.SourcebookSelection is not null,
            expectedSourcebooks: proposal.SourcebookSelection);
    }

    // The caller owns the exact owner lease, source operation scope and real
    // workspace observation. Reused by the read-only proposed-cash route; it
    // never accepts a constructed intermediate draft or portable save authority.
    internal static CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> LoadFromObservation(
        IWorkspaceStore view, ICharacterSourceDataResolver resolver, ICharacterFileQueries characterQueries,
        CharacterCreationSkillsLoadRequest request, CancellationToken cancellationToken, bool includeLoadout = false,
        bool includeEffectivePolicy = false, bool includeConsumerPolicy = false,
        string? expectedPolicyDigest = null, string? expectedInputsDigest = null, bool knowledgeModifiers = false, bool policyConsumption = false,
        bool includeOriginalCharacter = false, bool includeRuleSourceExecution = false,
        CharacterCreationRuleSourceCapture? retainedCapture = null, string? expectedCaptureDigest = null,
        Action<CharacterCreationRuleSourceCapture>? captured = null,
        string ruleSourceExecutionSchema = CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV1,
        bool includeSourcebooks = false, CharacterCreationSourcebookSelectionAuthority? expectedSourcebooks = null,
        CharacterCreationContactsService.CompletionPreviewReuse? contactsPreviewReuse = null)
    {
        if (includeRuleSourceExecution && ruleSourceExecutionSchema is not
            (CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV1 or CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV2 or CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV3 or CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4))
            return Reject([CharacterCreationCompleteAssessment.Invalid]);
        using var history = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        cancellationToken.ThrowIfCancellationRequested();
        if (includeEffectivePolicy && view is not WorkspaceContinuationReadView)
        {
            var observation = view.Get(request.WorkspaceId);
            if (!observation.Success || observation.Value is null)
                return Reject([CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
            // V3 capture and later V3 review reloads have the same pure input
            // identity regardless of the enclosing operation's write capability.
            view = new WorkspaceContinuationReadView(observation.Value);
        }
        // Admit before capture as well as catalogue/prerequisite/quality reads.
        // A new source capture replaces this with its accounting-enabled resolver.
        var versionedResolver = resolver.ForCreationSourceExecution(includeRuleSourceExecution ? ruleSourceExecutionSchema : null);
        if (versionedResolver is null) return Reject([CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
        resolver = versionedResolver;
        string? sourcebookCharacterXml = null;
        if (includeOriginalCharacter)
        {
            var observed = view.Get(request.WorkspaceId);
            if (!observed.Success || observed.Value is null
                || !CharacterCreationOriginalCharacterSource.TryParse(observed.Value.Document.Content, out _, cancellationToken))
                return Reject([CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
            sourcebookCharacterXml = observed.Value.Document.Content;
        }
        if (includeSourcebooks)
        {
            bool captureSupplied800 = retainedCapture is not null;
            if (!includeRuleSourceExecution || !includeOriginalCharacter || sourcebookCharacterXml is null
                || ruleSourceExecutionSchema is not (CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV2 or CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV3 or CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4)
                || retainedCapture is null && (resolver is not ICharacterCreationRuleSourceCapture producer
                    || !TryCaptureCompletionSourcebooks(producer, sourcebookCharacterXml,
                        ruleSourceExecutionSchema, request.IncludeVehicleCompletion, expectedCaptureDigest, out retainedCapture))
                || retainedCapture?.SourcebookSelection is not { } sourcebooks || !sourcebooks.IsValid()
                || !retainedCapture.MatchesOriginalCharacter(sourcebookCharacterXml)
                || expectedSourcebooks is not null && sourcebooks != expectedSourcebooks
                || expectedCaptureDigest is not null && retainedCapture.IntegrityDigest != expectedCaptureDigest)
                return Reject([CharacterCreationSourcebookSelectionAuthority.Unavailable]);
            // Resolve already supplied a fresh accounting-enabled resolution. Retain
            // that exact instance so its source/effect obligations still observe reads.
            if (!captureSupplied800)
            {
                var sourceResolution = retainedCapture.CreateExecutionResolution(ruleSourceExecutionSchema);
                if (sourceResolution is null) return Reject([CharacterCreationSourcebookSelectionAuthority.Invalid]);
                resolver = sourceResolution.Resolver;
            }
        }
        else if (retainedCapture?.SourcebookSelection is not null || expectedSourcebooks is not null)
            return Reject([CharacterCreationSourcebookSelectionAuthority.Invalid]);
        else if (includeRuleSourceExecution && retainedCapture is null)
        {
            // Build the original authority from the same retained interpretation that
            // Resolve will execute. Live manual lifestyle parsing can admit stock scalar
            // expressions that historical source execution intentionally does not admit.
            // Capturing only after the domain reads would bind those two interpretations
            // to one source digest while producing different quality/policy digests.
            if (!includeOriginalCharacter || sourcebookCharacterXml is null
                || resolver is not ICharacterCreationRuleSourceCapture producer
                || !producer.TryCaptureRuleSources(sourcebookCharacterXml, out retainedCapture)
                || retainedCapture is null || !retainedCapture.MatchesOriginalCharacter(sourcebookCharacterXml)
                || expectedCaptureDigest is not null && retainedCapture.IntegrityDigest != expectedCaptureDigest)
                return Reject([CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
            var sourceResolution = retainedCapture.CreateExecutionResolution(ruleSourceExecutionSchema);
            if (sourceResolution is null) return Reject([CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
            resolver = sourceResolution.Resolver;
        }

        using var versionedScope = (resolver as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
        resolver = versionedScope ?? resolver;
        // Fixed diagnostic boundaries for the Contacts composite continuation only.
        // Each loader still performs its own complete source/history admission.
        CharacterCreationFoundationResult<CharacterCreationSkillsCompletionInputs> skills;
        using (contactsPreviewReuse is null ? null : CompositeInputActivities.StartActivity("contacts-input-skills"))
            skills = new CharacterCreationSkillsService(view, resolver).LoadCompletionInputs(request);
        if (skills.Value is null) return Reject(skills.Blockers);
        cancellationToken.ThrowIfCancellationRequested();
        CharacterCreationFoundationResult<CharacterCreationMagicResonanceCompletionInputs> magic;
        using (contactsPreviewReuse is null ? null : CompositeInputActivities.StartActivity("contacts-input-magic"))
            magic = new CharacterCreationMagicResonanceService(view, resolver)
                .LoadCompletionInputs(new(request.WorkspaceId));
        if (magic.Value is null) return Reject(magic.Blockers);
        cancellationToken.ThrowIfCancellationRequested();
        CharacterCreationLifestyleResult<CharacterCreationLifestylesCompletionInputs> lifestyles;
        using (contactsPreviewReuse is null ? null : CompositeInputActivities.StartActivity("contacts-input-lifestyles"))
            lifestyles = new CharacterCreationLifestylesService(view, resolver, characterQueries)
                .LoadCompletionInputs(new(request.WorkspaceId), knowledgeModifiers, contactsPreviewReuse);
        if (lifestyles.Value is null) return Reject(lifestyles.Blockers);
        cancellationToken.ThrowIfCancellationRequested();
        CharacterCreationContactResult<CharacterCreationContactsCompletionInputs> contacts;
        using (contactsPreviewReuse is null ? null : CompositeInputActivities.StartActivity("contacts-input-contacts"))
            contacts = new CharacterCreationContactsService(view, resolver, characterQueries)
                .LoadCompletionInputs(new(request.WorkspaceId), knowledgeModifiers, contactsPreviewReuse);
        if (contacts.Value is null) return Reject(contacts.Blockers);
        cancellationToken.ThrowIfCancellationRequested();

        // Includes optional loadout/policy reads, final input digest and detachment.
        // Disposal of versionedScope follows this span and remains in the parent.
        using var composeTiming = contactsPreviewReuse is null ? null
            : CompositeInputActivities.StartActivity("contacts-input-compose");
        CharacterCreationLoadoutCompletionInputs? loadout = null;
        // A saved typed purchase cannot disappear through the older entry point.
        if (!includeLoadout)
            includeLoadout = lifestyles.Value.Gear.Resources.LoadoutDraft is not null
                || skills.Value.CompositeBaseline?.Selections.Loadout is not null;
        if (includeLoadout)
        {
            var original = view.Get(request.WorkspaceId);
            if (!original.Success || original.Value is null)
                return Reject([CharacterCreationLoadoutCompletionSchemas.SnapshotConflict]);
            var loaded = CharacterCreationLoadoutCompletionService.LoadFromObservation(original.Value, resolver,
                requireAuthority: true);
            if (loaded.Outcome != CharacterCreationFoundationOutcomes.Success) return Reject(loaded.Blockers);
            loadout = loaded.Value;
        }
        cancellationToken.ThrowIfCancellationRequested();

        CharacterCreationEffectivePolicyContext? policy = null;
        CharacterCreationAttributePolicy? attributePolicy = null;
        CharacterCreationLoadoutLegalityPolicy? loadoutLegalityPolicy = null;
        if (includeEffectivePolicy)
        {
            var original = view.Get(request.WorkspaceId);
            var context = original.Success && original.Value is not null
                ? resolver.TryCreateContext(original.Value.Document.Content) : null;
            if (context is null || !TryResolvePolicy(context, policyConsumption, out policy) || policy is null)
                return Reject([CharacterCreationEffectivePolicyContext.Unavailable]);
            if (!CharacterCreationEffectivePolicyValidation.IsValid(policy, skills.Value))
                return Reject([CharacterCreationEffectivePolicyContext.Invalid]);
            // Derive inventory and typed consumer variants from this one real readonly
            // observation. A nonmatching inventory digest only requests derivation;
            // exact policy AND original-input equality below is still mandatory.
            includeConsumerPolicy |= expectedPolicyDigest is not null && expectedPolicyDigest != policy.PolicyDigest;
            if (includeConsumerPolicy)
            {
                // Same admitted source scope and original observation as the domain reads.
                // An old resolver can omit this input; coverage then explicitly stays missing.
                if (!context.TryResolveCreationAttributePolicy(out attributePolicy))
                    attributePolicy = null;
                if (loadout is not null && !context.TryResolveCreationLoadoutLegalityPolicy(out loadoutLegalityPolicy))
                    loadoutLegalityPolicy = null;
                // False can also mean that a supplemental read poisoned the source
                // scope. Re-admit the original observation before treating absence as
                // missing coverage; never replace its inventory with a newer one.
                var recapturedContext = resolver.TryCreateContext(original.Value!.Document.Content);
                if (recapturedContext is null
                    || !TryResolvePolicy(recapturedContext, policyConsumption, out var recapturedPolicy)
                    || recapturedPolicy is null)
                    return Reject([CharacterCreationEffectivePolicyContext.Unavailable]);
                if (!CharacterCreationEffectivePolicyValidation.IsValid(recapturedPolicy, skills.Value)
                    || recapturedPolicy.PolicyDigest != policy.PolicyDigest)
                    return Reject([CharacterCreationEffectivePolicyContext.Invalid]);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        CharacterCreationCompletionOriginalCharacter? originalCharacter = null;
        if (includeOriginalCharacter)
        {
            var original = view.Get(request.WorkspaceId);
            var context = original.Value is null ? null : resolver.TryCreateContext(original.Value.Document.Content);
            if (!original.Success || original.Value is null || context is null
                || !CharacterCreationOriginalCharacterSource.TryCapture(original.Value, context, out originalCharacter, cancellationToken)
                || !TryResolvePolicy(context, policyConsumption, out var recapturedPolicy)
                || recapturedPolicy?.PolicyDigest != policy?.PolicyDigest)
                return Reject([CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
        }
        var inputs = new CharacterCreationCompletionReviewInputs(
            policy is not null ? CharacterCreationCompletionReviewSchemas.InputsV3
                : loadout is null ? CharacterCreationCompletionReviewSchemas.InputsV1 : CharacterCreationCompletionReviewSchemas.InputsV2,
            skills.Value, magic.Value, lifestyles.Value, contacts.Value, string.Empty)
            { Loadout = loadout, EffectivePolicy = policy, AttributePolicy = attributePolicy, LoadoutLegalityPolicy = loadoutLegalityPolicy,
                OriginalCharacter = originalCharacter };
        if (includeRuleSourceExecution)
        {
            var observed = view.Get(request.WorkspaceId);
            var capture = retainedCapture;
            if (!includeOriginalCharacter || observed.Value is null
                || capture is null && (resolver is not ICharacterCreationRuleSourceCapture sourceCapture
                    || !sourceCapture.TryCaptureRuleSources(observed.Value.Document.Content, out capture))
                || capture is null || !capture.MatchesOriginalCharacter(observed.Value.Document.Content)
                || expectedCaptureDigest is not null && capture.IntegrityDigest != expectedCaptureDigest)
                return Reject([CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
            // Inventory and consumer policy have distinct digests. Re-resolve the raw
            // inventory here; never compare it with the enriched consumer policy.
            var context = resolver.TryCreateContext(observed.Value.Document.Content);
            if (context is null || !context.TryResolveCreationEffectivePolicy(out var inventory)
                || inventory?.PolicyDigest != capture.EffectivePolicyDigest)
                return Reject([CharacterCreationEffectivePolicyContext.Invalid]);
            inputs = inputs with { RuleSourceExecutionSchema = ruleSourceExecutionSchema,
                RuleSourceCaptureDigest = capture.IntegrityDigest, SourcebookSelection = capture.SourcebookSelection };
            if (ruleSourceExecutionSchema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4)
            {
                if (observed.Value.Document.RulesetId != "sr5"
                    || !context.TryResolveCreationPhysicalInitiative886(inputs.Skills.PrerequisiteDraft, out var initiative)
                    || initiative is null) return Reject([CharacterCreationPhysicalInitiativeAuthority.Unavailable]);
                inputs = inputs with { PhysicalInitiative886 = initiative };
            }
            captured?.Invoke(capture);
        }
        if (includeConsumerPolicy)
        {
            if (policy is null) return Reject([CharacterCreationEffectivePolicyContext.Unavailable]);
            // The consumer input digest includes the rule-source identity. Attach
            // only after capture admission has populated every original input.
            policy = CharacterCreationCompletionConsumerPolicyProjection.Attach(policy, inputs, knowledgeModifiers);
            inputs = inputs with { EffectivePolicy = policy };
            if (!CharacterCreationEffectivePolicyValidation.IsValid(policy, inputs))
                return Reject([CharacterCreationEffectivePolicyContext.Invalid]);
        }
        inputs = inputs with { SnapshotDigest = CharacterCreationCompletionReviewRules.ComputeInputsDigest(inputs) };
        if (includeOriginalCharacter && !CharacterCreationOriginalCharacterSource.TryFromFull(inputs, out _, cancellationToken))
            return Reject([CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
        if (expectedInputsDigest is not null && includeEffectivePolicy
            && (inputs.EffectivePolicy?.PolicyDigest != expectedPolicyDigest || inputs.SnapshotDigest != expectedInputsDigest))
        {
            // Derive a second, explicitly versioned variant from the SAME lease and
            // source observation. It must match both expected digests; no fallback repricing.
            if (!knowledgeModifiers && includeConsumerPolicy && request.IncludeKarmaPurchasePolicy)
                return LoadFromObservation(view, resolver, characterQueries, request, cancellationToken,
                    includeLoadout, true, true, expectedPolicyDigest, expectedInputsDigest, knowledgeModifiers: true,
                    policyConsumption: policyConsumption, includeOriginalCharacter: includeOriginalCharacter,
                    includeRuleSourceExecution: includeRuleSourceExecution, retainedCapture: retainedCapture,
                    expectedCaptureDigest: expectedCaptureDigest, captured: captured, ruleSourceExecutionSchema: ruleSourceExecutionSchema, includeSourcebooks: includeSourcebooks, expectedSourcebooks: expectedSourcebooks);
            if (!policyConsumption && knowledgeModifiers && includeConsumerPolicy && request.IncludeKarmaPurchasePolicy)
                return LoadFromObservation(view, resolver, characterQueries, request, cancellationToken,
                    includeLoadout, true, true, expectedPolicyDigest, expectedInputsDigest, knowledgeModifiers: true,
                    policyConsumption: true, includeOriginalCharacter: includeOriginalCharacter,
                    includeRuleSourceExecution: includeRuleSourceExecution, retainedCapture: retainedCapture,
                    expectedCaptureDigest: expectedCaptureDigest, captured: captured, ruleSourceExecutionSchema: ruleSourceExecutionSchema, includeSourcebooks: includeSourcebooks, expectedSourcebooks: expectedSourcebooks);
            return Reject([CharacterCreationCompletionReviewSchemas.SnapshotConflict], CharacterCreationFoundationOutcomes.Conflict);
        }
        return new(CharacterCreationFoundationOutcomes.Success,
            WorkspaceDocumentAuxiliaryStateJsonConverter.DetachCreationCompletion(inputs), []);
    }

    internal static bool TryCaptureCompletionSourcebooks(ICharacterCreationRuleSourceCapture producer,
        string characterXml, string schema, bool includeVehicles, string? expectedCaptureDigest,
        out CharacterCreationRuleSourceCapture? capture)
    {
        // Historical requests select their exact original capture. A retained
        // resolver already has an interpretation and must never be rebound.
        bool captured = includeVehicles
            ? producer.TryCaptureVehicleCompletionRuleSources(characterXml, out capture)
            : producer.TryCaptureSourcebookRuleSources(characterXml, out capture);
        if (!captured || capture is null) return false;
        // A no-vehicle proposal can originate from a vehicle-enabled V4 opening.
        // Only a distinct expected digest may select that recipe; fresh
        // sourcebook-only reads retain their original capture.
        bool matchExpectedCapture = !includeVehicles && !string.IsNullOrEmpty(expectedCaptureDigest)
            && capture.IntegrityDigest != expectedCaptureDigest;
        if ((!includeVehicles && !matchExpectedCapture)
            || schema != CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
            || capture.CompatibilityProfile is not null
            || expectedCaptureDigest is not null && capture.IntegrityDigest == expectedCaptureDigest)
            return true;
        if (producer is not ICharacterRetainedSettingsExportSource { IsLiveSource: true } completeSource)
            return true;

        // New V4 requests use the same compatible source selection as roaming
        // export. The profile and dependency recipe are real input bindings,
        // not interchangeable digest headers. Capture them from the admitted
        // source scope, then build all completion inputs from that exact replay.
        // Only the export producer's specific unsupported-filter diagnostic
        // permits the successor profile; no failed capture falls back to stock.
        capture = null;
        var completeResolver = completeSource.ForCompleteSourceExport();
        using var completeScope = (completeResolver as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
        if ((completeScope ?? completeResolver) is not ICharacterCreationRuleSourceCapture completeProducer) return false;
        string profile = Chummer5aLegacyImportCompatibility.ProfileV2;
        if (!completeProducer.TryCaptureChummer5aRuleSources(characterXml, profile,
                out var compatible, out var diagnostics))
        {
            var blockers = diagnostics.Select(row => row.MessageKey).Where(key => !string.IsNullOrWhiteSpace(key))
                .Distinct(StringComparer.Ordinal).ToArray();
            if (blockers is not ["chummer5a-import.unsupported-xpathfilter"]) return false;
            profile = Chummer5aLegacyImportCompatibility.ProfileV3;
            if (!completeProducer.TryCaptureChummer5aRuleSources(characterXml, profile, out compatible, out _)) return false;
        }
        if (compatible is null || compatible.CompatibilityProfile != profile || !compatible.MatchesOriginalCharacter(characterXml)
            || compatible.CreateReplayResolver().ForCreationSourceExecution(schema)
                is not ICharacterCreationRuleSourceCapture retained) return false;
        return retained.TryCaptureVehicleCompletionRuleSources(characterXml, out capture)
            && capture is not null && capture.CompatibilityProfile == compatible.CompatibilityProfile
            && (!matchExpectedCapture || capture.IntegrityDigest == expectedCaptureDigest);
    }

    // Explicit queries and an already owner-bound observation are mandatory.
    // A source resolver is never used to discover an ambient query service.
    internal static CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> LoadForCompositeEdit(
        WorkspaceStoredDocument workspace, ICharacterSourceDataResolver resolver, ICharacterFileQueries? queries,
        CharacterCreationContactsService.CompletionPreviewReuse? contactsPreviewReuse = null)
    {
        using var history = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        if (queries is null || !CharacterCreationCompositeBaselineReader.TryRead(workspace, out var composite)
            || composite is null)
            return Reject([CharacterCreationCompositeBaselineReader.RebaseRequired]);
        var entry = workspace.Document.AuxiliaryState.CharacterCreationCompletionDrafts![^1];
        if (!CharacterCreationCompletionReplayCodec.TryDecode(entry.Baseline.SelectedReplay, out _, out var historical))
            return Reject([CharacterCreationCompositeBaselineReader.Invalid]);
        // History chooses the consumer version only. Every authority is read
        // afresh from the explicit live resolver below.
        return LoadFromObservation(new WorkspaceContinuationReadView(workspace), resolver, queries,
            new(workspace.Id) { IncludeKarmaPurchasePolicy = composite.Selections.SkillKarmaPurchases is not null },
            CancellationToken.None, includeLoadout: composite.Selections.Loadout is not null,
            includeEffectivePolicy: historical.EffectivePolicy is not null,
            includeConsumerPolicy: historical.EffectivePolicy?.Consumers is not null,
            knowledgeModifiers: historical.EffectivePolicy?.Consumers?.Schema == CharacterCreationCompletionConsumerPolicy.SchemaV5,
            policyConsumption: historical.EffectivePolicy?.SettingObservations is not null,
            contactsPreviewReuse: contactsPreviewReuse);
    }

    // Caller already owns the exact lease and validated history/recovery scope.
    // History selects execution versions and choices, never current sources or
    // campaign authority. This result is consumed only as a continuation check.
    internal static CharacterCreationFoundationResult<CharacterCreationCompletionReview> ObserveComposite(
        WorkspaceStoredDocument workspace, ICharacterSourceDataResolver resolver,
        ICharacterFileQueries queries, CancellationToken cancellationToken)
        => ObserveCompositeWithInputs(workspace, resolver, queries, cancellationToken, out _);

    internal static CharacterCreationFoundationResult<CharacterCreationCompletionReview> ObserveComposite(
        WorkspaceStoredDocument workspace, ICharacterSourceDataResolver resolver,
        ICharacterFileQueries queries, CancellationToken cancellationToken,
        OwnerContextStamp expectedOwner, IOwnerContextLease admittedOwner)
    {
        if (admittedOwner is null || admittedOwner.Stamp != expectedOwner)
            return new(CharacterCreationFoundationOutcomes.Blocked, null,
                [CharacterCreationCompletionReviewSchemas.SnapshotConflict]);
        return ObserveCompositeWithInputs(workspace, resolver, queries, cancellationToken, out _,
            expectedOwner.Owner.Value);
    }

    internal static CharacterCreationFoundationResult<CharacterCreationCompletionReview> ObserveCompositeWithInputs(
        WorkspaceStoredDocument workspace, ICharacterSourceDataResolver resolver,
        ICharacterFileQueries queries, CancellationToken cancellationToken, out CharacterCreationCompletionReviewInputs? observedInputs, string? admittedOwnerId = null)
        => ObserveCompositeWithSources(workspace, resolver, queries, cancellationToken,
            out observedInputs, out _, admittedOwnerId);

    internal static CharacterCreationFoundationResult<CharacterCreationCompletionReview> ObserveCompositeWithSources(
        WorkspaceStoredDocument workspace, ICharacterSourceDataResolver resolver,
        ICharacterFileQueries queries, CancellationToken cancellationToken,
        out CharacterCreationCompletionReviewInputs? observedInputs,
        out CharacterCreationRuleSourceExecutionContext? observedSources, string? admittedOwnerId = null)
    {
        observedInputs = null;
        observedSources = null;
        using var history = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        CharacterCreationCompletionDraftTransaction.RestoreValidatedCompositeHistory(workspace);
        cancellationToken.ThrowIfCancellationRequested();
        if (!CharacterCreationCompositeBaselineReader.TryRead(workspace, out var composite)
            || composite is null)
            return new(CharacterCreationFoundationOutcomes.Blocked, null,
                [CharacterCreationCompositeBaselineReader.Invalid]);
        var entry = workspace.Document.AuxiliaryState.CharacterCreationCompletionDrafts![^1];
        if (!CharacterCreationCompletionReplayCodec.TryDecode(entry.Baseline.SelectedReplay, out _, out var historical))
            return new(CharacterCreationFoundationOutcomes.Blocked, null,
                [CharacterCreationCompositeBaselineReader.Invalid]);
        var previous = entry.Baseline.Review.Review.Request;
        CharacterCreationRuleSourceCapture? capture = null;
        var loaded = LoadFromObservation(new WorkspaceContinuationReadView(workspace), resolver, queries,
            new(workspace.Id)
            {
                IncludeKarmaPurchasePolicy = historical.Skills.KarmaPurchasePolicy is not null
                    || composite.Selections.SkillKarmaPurchases is not null,
                // Even a reviewed decision to buy no vehicles needs a current catalog
                // before we can reobserve that decision for the admitted owner below.
                IncludeVehicleCompletion = composite.Selections.Vehicles is not null
            }, cancellationToken,
            includeLoadout: historical.Loadout is not null || composite.Selections.Loadout is not null,
            includeEffectivePolicy: historical.EffectivePolicy is not null,
            includeConsumerPolicy: historical.EffectivePolicy?.Consumers is not null,
            knowledgeModifiers: historical.EffectivePolicy?.Consumers?.Schema == CharacterCreationCompletionConsumerPolicy.SchemaV5,
            policyConsumption: historical.EffectivePolicy?.SettingObservations is not null,
            includeOriginalCharacter: previous.OriginalCharacterExecutionSchema is not null,
            includeRuleSourceExecution: previous.RuleSourceExecutionSchema is not null,
            captured: value => capture = value,
            ruleSourceExecutionSchema: previous.RuleSourceExecutionSchema ?? CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV1,
            includeSourcebooks: previous.SourcebookSelection is not null);
        if (loaded.Value is not { } inputs || loaded.Blockers.Count != 0)
            return new(loaded.Outcome, null, loaded.Blockers);
        var request = previous with
        {
            InputsSnapshotDigest = inputs.SnapshotDigest, Selections = composite.Selections,
            EffectivePolicyDigest = inputs.EffectivePolicy?.PolicyDigest,
            RuleSourceCaptureDigest = inputs.RuleSourceCaptureDigest,
            SourcebookSelection = inputs.SourcebookSelection
        };
        observedInputs = inputs;
        var execution = capture is null ? null
            : new CharacterCreationRuleSourceExecutionContext(capture, queries, admittedOwnerId, workspace);
        if (request.Selections.Vehicles is { } vehicles)
        {
            // Choices are historical; observation identities are not. Reobserve
            // the same choices using this exact current capture and bound owner.
            // The old receipt/request remains untouched, and normal evaluation
            // still checks prices, source availability, permission and limits.
            if (admittedOwnerId is null || vehicles.OwnerId != admittedOwnerId
                || execution?.ObserveCompletionVehicles(inputs, request, admittedOwnerId, cancellationToken) is not { } fresh)
                return new(CharacterCreationFoundationOutcomes.Blocked, null,
                    [CharacterCreationVehicleCompletionBlockers.Authority]);
            request = request with { Selections = request.Selections with
                { Vehicles = vehicles with { ObservationDigest = fresh.ObservationDigest } } };
        }
        var result = CharacterCreationCompletionReviewService.ObserveComposite(inputs, request,
            cancellationToken, execution);
        if (result.Blockers.Count == 0 && result.Value is { Blockers.Count: 0 }) observedSources = execution;
        return result;
    }

    internal static CharacterCreationFoundationResult<CharacterCreationCompletionReview> ReviewCompositeEdit(
        WorkspaceStoredDocument workspace, CharacterCreationCompletionReviewInputs inputs,
        CharacterCreationCompletionSelections choices, CharacterCreationCompositeEditStage stage,
        CharacterCreationContactsService.CompletionPreviewReuse? contactsPreviewReuse = null)
    {
        if (inputs.Skills.CompositeBaseline?.Selections is not { } original)
            return new(CharacterCreationFoundationOutcomes.Blocked, null, [CharacterCreationCompositeBaselineReader.Invalid]);
        var expected = stage switch
        {
            CharacterCreationCompositeEditStage.Magic => original with { MagicSelections = choices.MagicSelections },
            CharacterCreationCompositeEditStage.Qualities => original with { QualityOptionIds = choices.QualityOptionIds },
            CharacterCreationCompositeEditStage.Resources => original with { TotalKarmaInvestment = choices.TotalKarmaInvestment },
            CharacterCreationCompositeEditStage.Gear => original with { Gear = choices.Gear },
            CharacterCreationCompositeEditStage.Loadout => original with { Loadout = choices.Loadout },
            CharacterCreationCompositeEditStage.Contacts => original with { Contacts = choices.Contacts },
            CharacterCreationCompositeEditStage.Lifestyles => original with
            {
                Lifestyles = choices.Lifestyles,
                StartingLifestyleId = CharacterCreationCompositeBaselineReader.ResolveStartingLifestyle(
                    original.StartingLifestyleId, choices.Lifestyles)
            },
            _ => original
        };
        if (!CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(expected, choices))
            return new(CharacterCreationFoundationOutcomes.Blocked, null, [CharacterCreationCompletionReviewSchemas.SelectionPreservationConflict]);
        var previous = workspace.Document.AuxiliaryState.CharacterCreationCompletionDrafts![^1]
            .Baseline.Review.Review.Request;
        return CharacterCreationCompletionReviewService.ReviewCompositeEdit(inputs, previous with
        {
            InputsSnapshotDigest = inputs.SnapshotDigest, Selections = choices,
            EffectivePolicyDigest = inputs.EffectivePolicy?.PolicyDigest
        }, stage, contactsPreviewReuse);
    }

    private static bool TryResolvePolicy(ICharacterSourceDataContext context, bool consumption,
        out CharacterCreationEffectivePolicyContext? policy)
    {
        if (!consumption) return context.TryResolveCreationEffectivePolicy(out policy);
        policy = null;
        return context is ICharacterCreationPolicyConsumptionSource source && source.TryResolveCreationPolicyConsumption(out policy);
    }

    private static CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs> Reject(
        IReadOnlyList<string> blockers, string outcome = CharacterCreationFoundationOutcomes.Blocked)
        => new(outcome, null, blockers.Count == 0
            ? [CharacterCreationCompletionReviewSchemas.AuthorityUnavailable] : blockers.ToArray());
}

// Pure rule readiness is separate from editor/save readiness. No semantic,
// source, history or revision blocker is waived, and CanEdit is never granted.
public static class CharacterCreationCompletionReadiness
{
    public static bool CanPreviewAttributes(CharacterCreationAttributesState state)
        => RulesReady(state.CanEdit, state.Blockers, CharacterCreationAttributesBlockers.PersistenceAuthorityRequired);

    internal static bool RulesReady(bool canEdit, IReadOnlyList<string>? blockers, string persistenceBlocker)
        => blockers is not null && (canEdit ? blockers.Count == 0
            : blockers.Count == 1 && blockers[0] == persistenceBlocker);
}


internal interface IRetainedCreationStarterStore
{
    CharacterCreationFoundationResult<CharacterCreationCompletionDraftReview> ReviewStarterDraft(
        IOwnerContextAccessor owners, IOwnerContextLease lease, OwnerContextStamp expectedOwner,
        Chummer.Contracts.Workspaces.CharacterWorkspaceId workspaceId, CharacterCreationCompletionReviewRequest proposal,
        CancellationToken cancellationToken);

    CharacterCreationFoundationResult<CharacterCreationCompletionDraftReceipt> ApplyStarterDraft(
        IOwnerContextAccessor owners, IOwnerContextLease lease, OwnerContextStamp expectedOwner,
        CharacterCreationCompletionDraftApplyRequest request, CancellationToken cancellationToken);

    CharacterCreationFoundationResult<CharacterCreationCompletionReviewInputs>? ReadStarterInputs(
        IOwnerContextAccessor owners, OwnerContextStamp expectedOwner, CharacterCreationSkillsLoadRequest request,
        CancellationToken cancellationToken);
}
