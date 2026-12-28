using System.Diagnostics;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>Exact live admission and historical reconstruction. Storage alone owns the atomic write.</summary>
public static partial class CharacterCreationCompletionTransaction
{
    private static readonly ActivitySource Activities8568 = new(CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion.ActivitySourceName);
    public static string AuthorityDigest(CharacterCreationCompletionAuthority authority)
        => CharacterCreationFinalizationDigest.Compute(authority with { AuthorityDigest = string.Empty });

    public static bool IsConfirmed(CharacterCreationCompletionApplyRequest? request)
        => request is { ExplicitlyConfirmed: true, Binding: { } binding, Proposal: { Selections: not null } proposal,
                StartingCash: { DiceTotal: >= 0 } cash }
            && binding.BuildMethod is CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen
            && binding.ContentRevision is > 0 and < long.MaxValue && binding.SavedRevision == binding.ContentRevision
            && !string.IsNullOrWhiteSpace(binding.WorkspaceId.Value)
            && CharacterCreationFinalizationDigest.IsCanonical(binding.RawCharacterXmlDigest)
            && CharacterCreationFinalizationDigest.IsCanonical(binding.AuthorityDigest)
            && CharacterCareerReputationTransaction.IsDigest(binding.AuxiliaryStateDigest)
            && CharacterCreationFinalizationDigest.IsCanonical(proposal.InputsSnapshotDigest)
            && CharacterCreationFinalizationDigest.IsCanonical(request.CompletionReviewDigest)
            && CharacterCreationFinalizationDigest.IsCanonical(request.ProjectionDigest)
            && CharacterCreationFinalizationDigest.IsCanonical(cash.SourceAuthorityDigest)
            && request.IdempotencyKey is { Length: >= 8 and <= 200 }
            && request.IdempotencyKey == request.IdempotencyKey.Trim()
            && !request.IdempotencyKey.Any(char.IsControl);

    public static CharacterCreationCompletionApplyRequest Freeze(CharacterCreationCompletionApplyRequest request)
        => JsonSerializer.Deserialize<CharacterCreationCompletionApplyRequest>(JsonSerializer.Serialize(request))
            ?? throw new InvalidDataException("Completion command could not be detached.");

    public static string CommandDigest(CharacterCreationCompletionApplyRequest request)
        => CharacterCreationFinalizationDigest.Compute(new
        {
            Schema = "chummer.character-creation-completion-command.v1",
            request.Binding, request.Proposal, request.CompletionReviewDigest, request.StartingCash,
            request.ProjectionDigest, request.ExplicitlyConfirmed
        });

    public static bool TryAdmit(IWorkspaceStore admittedStore, OwnerScope owner, WorkspaceStoredDocument workspace,
        ICharacterSourceDataResolver resolver, ICharacterFileQueries queries,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationStartingCashChoice startingCash,
        CancellationToken cancellationToken,
        out CharacterCreationCompletionAuthority? authority,
        out CharacterCreationCompletionFinalizationProjection? projection, out IReadOnlyList<string> blockers,
        Action<CharacterCreationRuleSourceExecutionContext>? capturedRuleSources = null,
        ICharacterCreationRuleSourceRecovery? recovery = null,
        CharacterCreationCampaignExecutionContext? campaign = null)
        => TryAdmitCurrent8568(admittedStore, owner, workspace, resolver, queries, proposal, startingCash,
            cancellationToken, out authority, out projection, out blockers, out _, capturedRuleSources, recovery, campaign);

    private static bool TryAdmitCurrent8568(IWorkspaceStore admittedStore, OwnerScope owner, WorkspaceStoredDocument workspace,
        ICharacterSourceDataResolver resolver, ICharacterFileQueries queries,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationStartingCashChoice startingCash,
        CancellationToken cancellationToken,
        out CharacterCreationCompletionAuthority? authority,
        out CharacterCreationCompletionFinalizationProjection? projection, out IReadOnlyList<string> blockers,
        out CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion? currentReview8568,
        Action<CharacterCreationRuleSourceExecutionContext>? capturedRuleSources = null,
        ICharacterCreationRuleSourceRecovery? recovery = null,
        CharacterCreationCampaignExecutionContext? campaign = null,
        bool calculationOnly = false,
        Action<CharacterCreationCompletionFinalizationProjector.EvaluatedProjection, string>? capturedCalculation = null)
    {
        using var validation = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        authority = null; projection = null; currentReview8568 = null;
        blockers = [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid];
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            // Only the private split Review path supplies a calculation context.
            // Public admission and Apply still require live authority below.
            if (calculationOnly && (campaign is null || !campaign.MatchesCalculationOriginal(
                    owner.Value, workspace, proposal.CampaignAuthority, cancellationToken)))
            { blockers = [CharacterCreationCampaignExecutionContext.Blocker]; return false; }
            if (!WorkspaceAuxiliaryStateIntegrity.IsValidShape(workspace.Id, workspace.ContentRevision,
                    workspace.Document.AuxiliaryState, recovery)) return false;
            // A new real source observation for every admission, including the one
            // after temp-file flush. Archived sources are never passed here.
            var admitted = resolver.ForCreationSourceExecution(proposal.RuleSourceExecutionSchema);
            if (admitted is null) return false;
            using ICharacterSourceDataResolverOperationScope? scope =
                (admitted as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
            var live = scope ?? admitted;
            var context = live.TryCreateContext(workspace.Document.Content);
            if (context is null || !CharacterCreationCompletionBootstrapSnapshot.TryCapture(
                    context, workspace.Document.Content, out var bootstrap)) return false;
            var view = new CompletionObservationStore(admittedStore, owner, workspace);
            // Write admission comes from the actual store and owner lease,
            // independently of the pure rule loaders' read-only readiness.
            if (!view.SupportsWorkspaceAuxiliaryStateAtomicCommit)
            { blockers = [CharacterCreationAttributesBlockers.PersistenceAuthorityRequired]; return false; }
            // Retained purchases validate their actual saved draft graph and
            // resolve source authority over its read-only projected XML too.
            // Keep the real operation-scoped resolver, as the ordinary owner
            // completion reader does; an original-XML-only resolver would reject
            // that historical admission. No proposed draft is supplied here.
            CharacterCreationCompletionReviewInputs inputs;
            CharacterCreationRuleSourceExecutionContext? ruleSources = null;
            CharacterCreationRuleSourceCapture? sourceCapture = null;
            if (proposal.EffectivePolicyDigest is not null || proposal.PolicyRequirement != CharacterCreationPolicyRequirement.None)
            {
                // Reconstruct the same capability-free policy input identity as
                // the public reader, including present-but-empty selections.
                var loaded = OwnerBoundCharacterCreationCompletionReader.LoadForProposal(
                    view, live, queries, new(workspace.Id)
                        { IncludeKarmaPurchasePolicy = proposal.Selections.SkillKarmaPurchases is not null },
                    proposal, cancellationToken, captured: value =>
                    {
                        sourceCapture = value;
                        ruleSources = new(value, queries, owner.Value, workspace);
                    });
                if (loaded.Outcome != CharacterCreationFoundationOutcomes.Success || loaded.Value is null)
                { blockers = loaded.Blockers; return false; }
                inputs = loaded.Value;
            }
            else
            {
                // Keep the original V1/V2 capability and optional-input identity.
                var skills = new CharacterCreationSkillsService(view, live).LoadCompletionInputs(new(workspace.Id)
                    { IncludeKarmaPurchasePolicy = proposal.Selections.SkillKarmaPurchases is not null });
                if (skills.Value is null) { blockers = skills.Blockers; return false; }
                cancellationToken.ThrowIfCancellationRequested();
                var magic = new CharacterCreationMagicResonanceService(view, live).LoadCompletionInputs(new(workspace.Id));
                if (magic.Value is null) { blockers = magic.Blockers; return false; }
                cancellationToken.ThrowIfCancellationRequested();
                var lifestyles = new CharacterCreationLifestylesService(view, live, queries).LoadCompletionInputs(new(workspace.Id));
                if (lifestyles.Value is null) { blockers = lifestyles.Blockers; return false; }
                cancellationToken.ThrowIfCancellationRequested();
                var contacts = new CharacterCreationContactsService(view, live, queries).LoadCompletionInputs(new(workspace.Id));
                if (contacts.Value is null) { blockers = contacts.Blockers; return false; }
                inputs = new CharacterCreationCompletionReviewInputs(CharacterCreationCompletionReviewSchemas.InputsV1,
                    skills.Value, magic.Value, lifestyles.Value, contacts.Value, string.Empty);
                if (proposal.Selections.Loadout is not null)
                {
                    var loadout = CharacterCreationLoadoutCompletionService.LoadFromObservation(workspace, live,
                        requireAuthority: true);
                    if (loadout.Outcome != CharacterCreationFoundationOutcomes.Success || loadout.Value is null)
                    { blockers = loadout.Blockers; return false; }
                    inputs = inputs with { Schema = CharacterCreationCompletionReviewSchemas.InputsV2, Loadout = loadout.Value };
                }
                inputs = inputs with { SnapshotDigest = CharacterCreationCompletionReviewRules.ComputeInputsDigest(inputs) };
            }
            string? privateInputsDigest = calculationOnly ? sourceCapture?.ComputePrivateInputsDigest() : null;
            if (calculationOnly && (privateInputsDigest is null
                || sourceCapture!.IntegrityDigest != proposal.RuleSourceCaptureDigest))
            { blockers = [CharacterCreationCompletionReviewSchemas.SnapshotConflict]; return false; }
            if ((proposal.CampaignAuthority is null) != (campaign is null)
                || campaign is not null && (campaign.Phase is not (CharacterCreationCampaignPhase.Review or CharacterCreationCampaignPhase.Apply)
                    || !(calculationOnly
                        ? campaign.MatchesCalculationOriginal(owner.Value, workspace, proposal.CampaignAuthority, cancellationToken)
                        : campaign.AuthorizesOriginal(owner.Value, workspace, proposal.CampaignAuthority, campaign.Phase, cancellationToken))))
            { blockers = [CharacterCreationCampaignExecutionContext.Blocker]; return false; }
            using var replayPreparation = CharacterCreationSelectedCompletionEvaluator.PrepareSelectedReplay(
                ruleSources, sourceCapture, queries, owner.Value, campaign, cancellationToken);
            var evaluated = CharacterCreationCompletionFinalizationProjector.ReviewProjectAndCapture(workspace, bootstrap, inputs,
                proposal, sourceId => TryResolveStartingCash(context, sourceId, out var source) ? source : null,
                startingCash, cancellationToken, ruleSources, campaign);
            if (evaluated.Outcome != CharacterCreationFoundationOutcomes.Success || evaluated.Value is not { } prepared)
            { blockers = evaluated.Blockers; return false; }
            var cashSource = prepared.Projection.StartingCash.Source;
            if (prepared.Witness is not { } witness)
            { blockers = [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid]; return false; }
            var selected = ProjectSelectedCore(workspace, prepared.Bootstrap, witness, prepared.Proposal,
                cashSource, startingCash, cancellationToken, ruleSources, campaign, prepared.CurrentReview8563,
                usePreparedReplay: true);
            // End before source revalidation, archive encoding or any continuation
            // capture. Independent historical proof cannot consume this handoff.
            replayPreparation.Dispose();
            // A compact history must reproduce the entire full-source result,
            // including XML, source anchors, deterministic IDs and every delta.
            // An internally consistent selected budget alone is insufficient.
            if (selected.Outcome != CharacterCreationFoundationOutcomes.Success || selected.Value is null
                || !Same(selected.Value, prepared.Projection)
                || !CharacterCreationCompletionReplayCodec.TryEncode(prepared.Bootstrap, witness, out var replay))
            { blockers = [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid]; return false; }
            // The captured context must still represent the same source/profile.
            // Keep this after capture, replay and compression, not before them.
            if (!CharacterCreationCompletionBootstrapSnapshot.TryCapture(context, workspace.Document.Content, out var after)
                || after.SnapshotDigest != bootstrap.SnapshotDigest
                || !calculationOnly && inputs.EffectivePolicy is not null
                    && OwnerBoundCharacterCreationCompletionReader.LoadForProposal(
                        new WorkspaceContinuationReadView(workspace), live, queries,
                        new(workspace.Id) { IncludeKarmaPurchasePolicy = proposal.Selections.SkillKarmaPurchases is not null },
                        proposal, cancellationToken).Outcome != CharacterCreationFoundationOutcomes.Success
                || !TryResolveStartingCash(context, prepared.StartingLifestyleSourceId, out var cashAfter)
                || !Same(cashSource, cashAfter))
            { blockers = [CharacterCreationCompletionReviewSchemas.SnapshotConflict]; return false; }
            // Complete will independently observe these inputs again. Here the
            // captured private bytes bind the actual calculation without repeating
            // the expensive full input/history reconstruction used by live admission.
            if (calculationOnly && (CharacterCreationCompletionDraftReviewer.CaptureCurrentSources(
                    live, workspace.Document.Content, proposal) is not { } currentCapture
                || currentCapture.IntegrityDigest != proposal.RuleSourceCaptureDigest
                || currentCapture.ComputePrivateInputsDigest() != privateInputsDigest))
            { blockers = [CharacterCreationCompletionReviewSchemas.SnapshotConflict]; return false; }
            cancellationToken.ThrowIfCancellationRequested();
            var candidate = new CharacterCreationCompletionAuthority(prepared.Projection.SkillGroupOrderAuthority is null
                ? CharacterCreationCompletionAuthority.SchemaV3 : CharacterCreationCompletionAuthority.SchemaV4,
                workspace.Document.Content, null, null, prepared.Proposal, cashSource, startingCash, string.Empty)
                { SelectedReplay = replay };
            if (campaign is not null && !(calculationOnly
                    ? campaign.MatchesCalculationOriginal(owner.Value, workspace, proposal.CampaignAuthority, cancellationToken)
                    : campaign.AuthorizesOriginal(owner.Value, workspace, proposal.CampaignAuthority, campaign.Phase, cancellationToken)))
            { blockers = [CharacterCreationCampaignExecutionContext.Blocker]; return false; }
            authority = candidate with { AuthorityDigest = AuthorityDigest(candidate) };
            projection = prepared.Projection;
            currentReview8568 = prepared.CurrentReview8563;
            blockers = [];
            if (calculationOnly) capturedCalculation?.Invoke(prepared, privateInputsDigest!);
            if (ruleSources is not null) capturedRuleSources?.Invoke(ruleSources);
            return true;
        }
        catch (Exception error) when (IsAdmissionFailure(error)) { return false; }
    }

    public static CharacterCreationFoundationResult<CharacterCreationFinalizationReceipt>? Lookup(
        WorkspaceStoredDocument workspace, CharacterCreationCompletionApplyRequest request,
        ICharacterCreationRuleSourceRecovery? recovery = null, CharacterCreationCampaignExecutionContext? campaign = null)
    {
        // Exact durable receipt lookup is not admission to run a new command.
        // The owner-scoped store validates history with private recovery first.
        if (CharacterCreationCompletionDraftTransaction.HasKey(workspace.Document.AuxiliaryState,
                CharacterCreationFinalizationDigest.ComputeIdempotencyKeyDigest(request.IdempotencyKey)))
            return Blocked(CharacterCreationFinalizationBlockers.IdempotencyConflict);
        var ledger = workspace.Document.AuxiliaryState.CharacterCreationFinalizationReceipts;
        if (ledger is null) return null;
        if (!IsConfirmed(request) || !WorkspaceAuxiliaryStateIntegrity.IsValidShape(workspace.Id,
                workspace.ContentRevision, workspace.Document.AuxiliaryState, recovery))
            return Blocked(CharacterCreationFinalizationBlockers.DraftAuthorityInvalid);
        string key = CharacterCreationFinalizationDigest.ComputeIdempotencyKeyDigest(request.IdempotencyKey);
        var entry = ledger.SingleOrDefault(item => item.IdempotencyKeyDigest == key);
        if (entry is null) return Blocked(CharacterCreationFinalizationBlockers.CharacterAlreadyCreated);
        return entry.Receipt.CompletionAuthorityDigest is not null
            && entry.CommandDigest == CommandDigest(request)
            && workspace.CanReplayReceipt(entry.Receipt.ContentRevision)
            ? new(CharacterCreationFoundationOutcomes.Success, entry.Receipt, [])
            : Blocked(CharacterCreationFinalizationBlockers.IdempotencyConflict);
    }

    public static bool TryBuild(IWorkspaceStore admittedStore, OwnerScope owner, WorkspaceStoredDocument workspace,
        ICharacterSourceDataResolver resolver, ICharacterFileQueries queries,
        CharacterCreationCompletionApplyRequest request, CancellationToken cancellationToken,
        out WorkspaceDocument? replacement, out CharacterCreationFinalizationReceipt? receipt,
        Action<CharacterCreationRuleSourceExecutionContext>? capturedRuleSources = null,
        ICharacterCreationRuleSourceRecovery? recovery = null,
        CharacterCreationCampaignExecutionContext? campaign = null)
        => TryBuild(admittedStore, owner, workspace, resolver, queries, request, cancellationToken,
            out replacement, out receipt, out _, capturedRuleSources, recovery, campaign);

    internal static bool TryBuild(IWorkspaceStore admittedStore, OwnerScope owner, WorkspaceStoredDocument workspace,
        ICharacterSourceDataResolver resolver, ICharacterFileQueries queries,
        CharacterCreationCompletionApplyRequest request, CancellationToken cancellationToken,
        out WorkspaceDocument? replacement, out CharacterCreationFinalizationReceipt? receipt,
        out CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion? admittedReview,
        Action<CharacterCreationRuleSourceExecutionContext>? capturedRuleSources = null,
        ICharacterCreationRuleSourceRecovery? recovery = null,
        CharacterCreationCampaignExecutionContext? campaign = null)
    {
        using var validation = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        replacement = null; receipt = null; admittedReview = null;
        CharacterCreationRuleSourceExecutionContext? captured = null;
        if ((request.Proposal.CampaignAuthority is null) != (campaign is null)
            || campaign is not null && !campaign.AuthorizesOriginal(owner.Value, workspace,
                request.Proposal.CampaignAuthority, CharacterCreationCampaignPhase.Apply, cancellationToken)
            || !IsConfirmed(request) || Lookup(workspace, request, recovery, campaign) is not null) return false;

        CharacterCreationCompletionAuthority? authority;
        CharacterCreationCompletionFinalizationProjection? projection;
        CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion? currentReview8568;
        if (campaign?.VerifiedApply is { } continuation)
        {
            // Both the original admission and the post-flush check run this branch.
            // A mismatch terminates this operation without falling back to a fresh calculation.
            if (!continuation.TryReadForApply(admittedStore, owner, workspace, resolver, queries, request, campaign,
                    cancellationToken, out authority, out projection, out currentReview8568, out captured, recovery))
                return false;
        }
        else if (!TryAdmitCurrent8568(admittedStore, owner, workspace, resolver, queries, request.Proposal, request.StartingCash,
                     cancellationToken, out authority, out projection, out _, out currentReview8568,
                     value => captured = value, recovery, campaign)) return false;
        try
        {
            if (authority is null || projection is null || projection.Binding != request.Binding
                || projection.ReviewDigest != request.CompletionReviewDigest
                || projection.ProjectionDigest != request.ProjectionDigest) return false;
            if (!TryMaterialize(workspace, request, authority!, projection, currentReview8568, captured,
                    cancellationToken, out replacement, out receipt, capturedRuleSources, recovery, campaign)) return false;
            admittedReview = currentReview8568;
            return true;
        }
        finally { campaign?.VerifiedApply?.EndMaterialization(); }
    }

    /// <summary>Bind history to the stored result at completion and to retained
    /// order-bound native identities after Career edits. No live source read.</summary>
    public static bool IsValidCurrentDocument(WorkspaceDocument document, long contentRevision,
        ICharacterCreationRuleSourceRecovery? recovery = null)
        => IsValidCurrentDocument(document, contentRevision, recovery, null);

    private static bool IsValidCurrentDocument(WorkspaceDocument document, long contentRevision,
        ICharacterCreationRuleSourceRecovery? recovery, CharacterCreationCompletionFinalizationProjection? projection)
    {
        var archive = document.AuxiliaryState.CharacterCreationFinalizationArchive;
        if (archive?.CompletionAuthority is not { } authority) return true;
        var receipts = document.AuxiliaryState.CharacterCreationFinalizationReceipts;
        if (receipts is not { Count: 1 }) return false;
        var receipt = receipts[0].Receipt;
        if (receipt is null || contentRevision < receipt.ContentRevision) return false;
        if (contentRevision == receipt.ContentRevision)
            return CharacterCreationFinalizationDigest.ComputeUtf8(document.Content) == receipt.RawCharacterXmlDigest;
        // V2/V3 have their historical native seed and admission behavior. Only
        // V4 promises the order-bound skill/group identities introduced in V3 projection.
        if (authority.Schema != CharacterCreationCompletionAuthority.SchemaV4) return true;
        try
        {
            if (projection is null && !TryValidateArchive(receipt.WorkspaceId, archive, receipt, out projection, recovery))
                return false;
            return projection?.SkillGroupOrderAuthority is not null
                && ReadNativeSkillIdentities(projection.CharacterXml).Overlaps(ReadNativeSkillIdentities(document.Content));
        }
        catch (Exception error) when (IsAdmissionFailure(error)) { return false; }
    }

    // Every completion skill/group instance is derived from the same projection
    // authority digest, including source order. Thus any surviving instance binds
    // the whole order, even after a native removal/re-add gives another row a new ID.
    // Generic CAS replacement has no per-skill deletion receipt: do not invent one
    // or mistake an absent row for retained evidence. Losing every anchor fails
    // closed; importing a replacement character starts a new workspace/history.
    // Ratings, specializations, membership/break state and XML formatting are not
    // identity. Read only the native parent GUIDs / group IDs, never spec GUIDs.
    private static HashSet<(string Container, Guid Id)> ReadNativeSkillIdentities(string xml)
    {
        if (xml.Length > CharacterCareerReputationProjector.MaximumCharacterXmlLength)
            throw new InvalidDataException("Character XML exceeds the native identity read limit.");
        using var text = new StringReader(xml);
        using var reader = XmlReader.Create(text, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = CharacterCareerReputationProjector.MaximumCharacterXmlLength
        });
        var root = XDocument.Load(reader).Root;
        if (root?.Name != "character") throw new InvalidDataException("Missing native character root.");
        var skills = root.Elements("newskills").Single();
        var identities = new HashSet<(string Container, Guid Id)>();
        var unique = new HashSet<Guid>();
        foreach (string name in new[] { "skills", "knoskills", "groups" })
        {
            var container = skills.Elements(name).Single();
            string rowName = name == "groups" ? "group" : "skill";
            string idName = name == "groups" ? "id" : "guid";
            int count = 0;
            foreach (var row in container.Elements(rowName))
            {
                if (++count > CharacterCareerReputationProjector.MaximumRowsPerContainer
                    || !Guid.TryParse(row.Elements(idName).Single().Value, out var id)
                    || id == Guid.Empty || !unique.Add(id))
                    throw new InvalidDataException("Ambiguous native skill/group identity.");
                identities.Add((name, id));
            }
        }
        return identities;
    }

    public static bool IsValidArchive(CharacterWorkspaceId id, CharacterCreationFinalizationArchive archive,
        CharacterCreationFinalizationReceipt receipt, ICharacterCreationRuleSourceRecovery? recovery = null,
        CharacterCreationCampaignExecutionContext? campaign = null)
        => TryValidateArchive(id, archive, receipt, out _, recovery, campaign);

    internal static bool IsValidArchive(CharacterWorkspaceId id, CharacterCreationFinalizationArchive archive,
        CharacterCreationFinalizationReceipt receipt, ICharacterCreationRuleSourceRecovery? recovery,
        CharacterCreationCampaignExecutionContext? campaign, CancellationToken cancellationToken)
        => TryValidateArchive(id, archive, receipt, out _, recovery, campaign, cancellationToken);

    internal static bool IsValidArchive(CharacterWorkspaceId id, CharacterCreationFinalizationArchive archive,
        CharacterCreationFinalizationReceipt receipt, ICharacterCreationRuleSourceRecovery? recovery,
        CharacterCreationCampaignExecutionContext? campaign, CancellationToken cancellationToken,
        CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion? currentReview8568,
        WorkspaceDocument? currentDocument = null, long currentContentRevision = 0)
        => TryReadValidatedArchive(id, archive, receipt, recovery, campaign, cancellationToken,
            currentReview8568, currentDocument, currentContentRevision, out _);

    // Export only immutable reconstructed inventory after the ordinary archive
    // checks. Receipt-history issuance binds it to the complete stored observation.
    internal static bool TryReadValidatedArchive(CharacterWorkspaceId id, CharacterCreationFinalizationArchive archive,
        CharacterCreationFinalizationReceipt receipt, ICharacterCreationRuleSourceRecovery? recovery,
        CharacterCreationCampaignExecutionContext? campaign, CancellationToken cancellationToken,
        CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion? currentReview8568,
        WorkspaceDocument? currentDocument, long currentContentRevision, out string? completionXml)
    {
        completionXml = null;
        if (!TryValidateArchive(id, archive, receipt, out var projection, recovery, campaign,
                cancellationToken, currentReview8568)) return false;
        if (currentDocument is not null)
        {
            // No caller can supply a prior projection or reuse validation for
            // another receipt, workspace or revision.
            var state = currentDocument.AuxiliaryState;
            if (id != receipt.WorkspaceId
                || !ReferenceEquals(state.CharacterCreationFinalizationArchive, archive)
                || state.CharacterCreationFinalizationReceipts is not { Count: 1 } receipts
                || !ReferenceEquals(receipts[0].Receipt, receipt)
                || !IsValidCurrentDocument(currentDocument, currentContentRevision, recovery, projection)) return false;
        }
        completionXml = projection?.CharacterXml;
        return true;
    }

    private static bool TryValidateArchive(CharacterWorkspaceId id, CharacterCreationFinalizationArchive archive,
        CharacterCreationFinalizationReceipt receipt, out CharacterCreationCompletionFinalizationProjection? validatedProjection,
        ICharacterCreationRuleSourceRecovery? recovery = null,
        CharacterCreationCampaignExecutionContext? campaign = null, CancellationToken cancellationToken = default,
        CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion? currentReview8568 = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var validation = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
        validatedProjection = null;
        var authority = archive.CompletionAuthority;
        if (receipt.CompletionAuthorityDigest is null) return authority is null;
        if (authority is not { RawCharacterXml.Length: > 0 }
            || archive.State is null || archive.State.CharacterCreationFinalizationArchive is not null
            || archive.State.CharacterCreationFinalizationReceipts is not null
            || authority.Schema is not (CharacterCreationCompletionAuthority.SchemaV2 or CharacterCreationCompletionAuthority.SchemaV3
                or CharacterCreationCompletionAuthority.SchemaV4)
            || archive.KarmaAuthority is not null || archive.LifeModuleAuthority is not null || archive.StartingCash is not null
            || receipt.BuildMethod is not (CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen)
            || !CharacterCreationFinalizationDigest.IsCanonical(authority.AuthorityDigest)) return false;
        try
        {
            if (receipt.CompletionAuthorityDigest != authority.AuthorityDigest
                || authority.AuthorityDigest != AuthorityDigest(authority)) return false;
            var document = new WorkspaceDocument(authority.RawCharacterXml, "sr5");
            document = document with { State = document.State with { AuxiliaryState = archive.State } };
            var original = new WorkspaceStoredDocument(id, document, receipt.PreviousContentRevision,
                receipt.PreviousSavedRevision, DateTimeOffset.UnixEpoch);
            if (document.AuxiliaryStateDigest != receipt.PreviousAuxiliaryStateDigest
                || CharacterCreationFinalizationDigest.ComputeUtf8(authority.RawCharacterXml) != receipt.PreviousRawCharacterXmlDigest)
                return false;
            // Validate the original draft prefixes with explicit recovery before nested
            // pure readers reuse their canonical identities within this operation.
            if (!WorkspaceAuxiliaryStateIntegrity.IsValidShape(id, receipt.PreviousContentRevision, archive.State, recovery, cancellationToken))
                return false;
            if (authority.Proposal.CampaignAuthority is { } campaignBinding)
            {
                if (campaign is null && (recovery is null
                    || !recovery.TryRecoverCampaignAuthority(campaignBinding, receipt.ReceiptDigest, out campaign))) return false;
                if (campaign is null || campaign.Phase == CharacterCreationCampaignPhase.Preparation
                    || !campaign.AuthorizesOriginal(campaignBinding.RetainedIdentity.OwnerId, original,
                        campaignBinding, campaign.Phase, cancellationToken)) return false;
            }
            else if (campaign is not null) return false;
            CharacterCreationCompletionFinalizationProjection projection;
            if (authority.Schema == CharacterCreationCompletionAuthority.SchemaV2)
            {
                // Preserve the original full-envelope reader and byte identity.
                // A V2 history must never borrow V3's reduced source semantics.
                if (authority.SelectedReplay is not null || authority.Inputs is null
                    || authority.Inputs.Skills.KarmaCompensationSourceOrder is not null
                    || authority.Inputs.Loadout is not null || authority.Proposal.Selections.Loadout is not null
                    || authority.Inputs.EffectivePolicy is not null || authority.Proposal.EffectivePolicyDigest is not null
                    || authority.Proposal.PolicyRequirement != CharacterCreationPolicyRequirement.None
                    || authority.BootstrapSourceSnapshot is not { ValueKind: JsonValueKind.Object } snapshot)
                    return false;
                var bootstrap = snapshot.Deserialize<CharacterCreationCompletionBootstrapSnapshot>();
                if (bootstrap is null || !bootstrap.IsValid()
                    || !Same(snapshot, JsonSerializer.SerializeToElement(bootstrap))) return false;
                var full = CharacterCreationCompletionFinalizationProjector.ReviewAndProject(original, bootstrap,
                    authority.Inputs, authority.Proposal, _ => authority.StartingCashSource, authority.StartingCash, cancellationToken);
                if (full.Outcome != CharacterCreationFoundationOutcomes.Success || full.Value is null) return false;
                projection = full.Value.Projection;
            }
            else
            {
                if (authority.Inputs is not null || authority.BootstrapSourceSnapshot is not null
                    || !CharacterCreationCompletionReplayCodec.TryDecode(authority.SelectedReplay,
                        out var bootstrap, out var witness) || !bootstrap.IsValid()) return false;
                // Reject downgrades and missing-order V4 shapes before projection.
                // V2/V3 were stored before ordered compensation was introduced.
                if ((authority.Schema == CharacterCreationCompletionAuthority.SchemaV4)
                    != (witness.Skills.KarmaCompensationSourceOrder is not null)) return false;
                // Restore only the pre-composite historical observation, including
                // known-empty origins. The skill reader still checks the original
                // bootstrap and saved choice chain; no live history is supplied.
                // Composite successors keep their ordinary admitted origins.
                if (archive.State.CharacterCreationCompletionDrafts is null
                    && witness.Skills.AdmittedChoiceOrigins is { } origins)
                    original = original with { CompletionReplaySkillOrigins = origins.ToArray() };
                CharacterCreationRuleSourceExecutionContext? restored = null;
                if (authority.Proposal.RuleSourceExecutionSchema is not null
                    && (recovery is null || !recovery.ValidateRetainedRuleSources()
                        || !recovery.TryRecoverRuleSources(authority.Proposal.RuleSourceCaptureDigest!, out restored)
                        || restored is null)) return false;
                using var archiveReview8568 = currentReview8568 is null ? null
                    : Activities8568.StartActivity("CandidateArchiveReputation");
                // Only the exact document and the already authenticated in-flight
                // command can use an independently replayed archive projection.
                // One byte-matched durable acknowledgement may use the writer's
                // detached observation below. A current-display calculation slot
                // also needs this read's fresh recovery before substituting a projection.
                var continuation = campaign?.VerifiedApply
                    ?? (recovery as VerifiedWriteRecovery)?.Continuation;
                // An injected parser can change its answers while keeping the
                // same object identity. Re-run ordinary projection in that case.
                if (continuation is not null && continuation.IsCurrentReceipt(receipt)
                    && restored is { HasStatelessArchiveQueries: true })
                {
                    if (!continuation.TryReadArchiveProjection(authority, receipt, campaign, restored,
                            cancellationToken, out projection) || projection is null) return false;
                    CharacterCreationCompletionCost3340.RecordVerifiedArchiveRead4807();
                }
                else if (recovery is CompletionReadbackObservation.Recovery readback
                    && readback.TryReadArchiveProjection(authority, receipt, campaign, restored,
                        cancellationToken, out var observedProjection))
                {
                    projection = observedProjection!;
                }
                else if (recovery is CompletionArchiveDisplayObservation.Recovery display
                    && display.TryReadArchiveProjection(authority, receipt, campaign, restored,
                        cancellationToken, out var displayProjection))
                {
                    projection = displayProjection!;
                }
                else
                {
                    var selected = ProjectSelected(original, bootstrap, witness, authority.Proposal,
                        authority.StartingCashSource, authority.StartingCash, cancellationToken, ruleSources: restored,
                        campaign: campaign, currentReview8563: currentReview8568);
                    if (selected.Outcome != CharacterCreationFoundationOutcomes.Success || selected.Value is null) return false;
                    projection = selected.Value;
                    (recovery as CompletionArchiveDisplayObservation.Recovery)?.RememberArchiveProjection(
                        authority, receipt, campaign, restored, projection, cancellationToken);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            var request = new CharacterCreationCompletionApplyRequest(projection.Binding, authority.Proposal,
                projection.ReviewDigest, authority.StartingCash, projection.ProjectionDigest, "historical-validation", true);
            bool valid = IsConfirmed(request) && projection.Binding.WorkspaceId == id
                && projection.Binding.ContentRevision == receipt.PreviousContentRevision
                && projection.Binding.SavedRevision == receipt.PreviousSavedRevision
                && projection.Binding.AuxiliaryStateDigest == receipt.PreviousAuxiliaryStateDigest
                && projection.Binding.BuildMethod == receipt.BuildMethod
                && projection.Binding.AuthorityDigest == receipt.AuthorityDigest
                && projection.ReviewDigest == receipt.PreviewDigest && projection.ProjectionDigest == receipt.PlanDigest
                && projection.ExpectedResultRawCharacterXmlDigest == receipt.RawCharacterXmlDigest
                && Same(projection.CarryoverPolicy, receipt.CarryoverPolicy)
                && projection.StartingCash.Choice == receipt.StartingCash
                && projection.StartingCash.AuthorityDigest == receipt.StartingCashAuthorityDigest
                && CommandDigest(request) == receipt.CommandDigest
                && ReceiptId(id, receipt.IdempotencyKeyDigest, receipt.CommandDigest) == receipt.ReceiptId;
            if (valid) validatedProjection = projection;
            return valid;
        }
        catch (Exception error) when (IsAdmissionFailure(error)) { return false; }
    }

    public static CharacterCreationFoundationResult<CharacterCreationFinalizationReceipt> Blocked(string blocker)
        => new(CharacterCreationFoundationOutcomes.Blocked, null, [blocker]);

    internal static CharacterCreationFoundationResult<CharacterCreationCompletionFinalizationProjection> ProjectSelected(
        WorkspaceStoredDocument original, CharacterCreationCompletionBootstrapSnapshot bootstrap,
        CharacterCreationSelectedCompletionWitness witness, CharacterCreationCompletionReviewRequest proposal,
        CharacterCreationStartingNuyenSource startingCashSource, CharacterCreationStartingCashChoice startingCash,
        CancellationToken cancellationToken = default,
        CharacterCreationRuleSourceExecutionContext? ruleSources = null,
        CharacterCreationCampaignExecutionContext? campaign = null,
        CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion? currentReview8563 = null)
        => ProjectSelectedCore(original, bootstrap, witness, proposal, startingCashSource, startingCash,
            cancellationToken, ruleSources, campaign, currentReview8563, usePreparedReplay: false);

    private static CharacterCreationFoundationResult<CharacterCreationCompletionFinalizationProjection> ProjectSelectedCore(
        WorkspaceStoredDocument original, CharacterCreationCompletionBootstrapSnapshot bootstrap,
        CharacterCreationSelectedCompletionWitness witness, CharacterCreationCompletionReviewRequest proposal,
        CharacterCreationStartingNuyenSource startingCashSource, CharacterCreationStartingCashChoice startingCash,
        CancellationToken cancellationToken, CharacterCreationRuleSourceExecutionContext? ruleSources,
        CharacterCreationCampaignExecutionContext? campaign,
        CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion? currentReview8563, bool usePreparedReplay)
    {
        var replay = usePreparedReplay
            ? CharacterCreationSelectedCompletionEvaluator.ReplayPrepared(original, bootstrap, witness, proposal,
                cancellationToken, ruleSources, campaign)
            : CharacterCreationSelectedCompletionEvaluator.Replay(original, bootstrap, witness, proposal,
                cancellationToken, ruleSources, campaign);
        if (replay.Outcome != CharacterCreationFoundationOutcomes.Success || replay.Value is not { } evaluated
            || replay.Blockers.Count != 0)
            return new(replay.Outcome, null, replay.Blockers);
        if (evaluated.Balances.RemainingCreationKarma is not int remainingKarma
            || evaluated.Balances.RemainingNuyen is not decimal remainingNuyen)
            return new(CharacterCreationFoundationOutcomes.Blocked, null,
                [CharacterCreationFinalizationBlockers.GlobalKarmaExceeded]);
        if (!CharacterCreationSkillsService.TryCaptureCompletionGroupOrderAuthority(witness.Skills, out var groupOrder))
            return new(CharacterCreationFoundationOutcomes.Blocked, null,
                [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid]);
        CharacterCreationCompletionFinalizationProjector.ReputationHandoff? reputation = null;
        CharacterCreationCompleteRuleSourceExecution? essence1222 = null;
        if (CharacterCreationCompleteRuleSourceExecution.WantsEssence1222(proposal) && ruleSources is null)
            return new(CharacterCreationFoundationOutcomes.Blocked, null, [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid]);
        if (ruleSources is not null)
        {
            var reconstructed = ruleSources.Resolve(original, proposal, cancellationToken);
            if (CharacterCreationCompleteRuleSourceExecution.WantsEssence1222(proposal)) essence1222 = reconstructed;
            if (reconstructed is null
                || !CharacterCreationOriginalCharacterSource.TryFromSelected(original, bootstrap, witness, proposal,
                    out var originalSource, cancellationToken))
                return new(CharacterCreationFoundationOutcomes.Blocked, null,
                    [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid]);
            var authority = CharacterCreationCompleteAssessmentService.FromSelectedAuthority(witness, proposal,
                CharacterCreationCompletionPreservationRules.SnapshotOriginal(reconstructed.Inputs),
                reconstructed.Inputs.Contacts.OriginalEffects, reconstructed);
            var effects = CharacterCreationSelectedEffectsConsumer.FromSelected(witness, proposal, evaluated, authority,
                reconstructed.Inputs.Loadout?.PendingDraft?.Instances, cancellationToken, originalSource, essence1222);
            if (effects is null || !ruleSources.TryEvaluateReputation(original, bootstrap, proposal,
                    originalSource!, authority, effects, out var execution, out _, cancellationToken, campaign, currentReview8563))
                return new(CharacterCreationFoundationOutcomes.Blocked, null,
                    [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid]);
            reputation = new(execution!, bootstrap, proposal);
        }
        // Full input/review digests remain explicit original provenance seeds.
        // They are not reattached as the digest of a trimmed full authority.
        var graph = new CharacterCreationCompletionFinalizationProjector.EvaluatedGraphInputs(
            original, witness.ProvenanceInputsSnapshotDigest, witness.ProvenanceReviewDigest,
            bootstrap.SnapshotDigest, witness.Skills.PrerequisiteDraft, evaluated.Skills,
            witness.Skills.SelectedActiveSkillPoints, witness.Skills.SelectedSkillGroupPoints,
            witness.Skills.Authority.SourceAnchorIds,
            new(evaluated.Qualities.Selections, evaluated.Qualities.KarmaRemaining, evaluated.Qualities.SourceAnchorIds),
            new(evaluated.Resources.SelectedOption, evaluated.Resources.Budget),
            new(evaluated.Gear, evaluated.GearBudget, evaluated.GearSourceAnchorIds),
            new(evaluated.Lifestyles.Authority, evaluated.Lifestyles.Lifestyles,
                evaluated.Lifestyles.StartingLifestyleId, evaluated.Lifestyles.SourceAnchorIds),
            new(witness.ContactsPolicy, proposal.Selections.Contacts,
                witness.Qualities.CostPolicy ?? CharacterCreationQualityCostPolicy.Default,
                witness.Qualities.QualityKarmaLimit, witness.Qualities.MayExceedPositiveQualityLimit,
                evaluated.Contacts.GroupKarma), witness.CarryoverPolicy,
            remainingKarma, remainingNuyen,
            new CharacterCreationCompletionFinalizationProjector.SelectedAwakenedGraphInputs(
                witness.Magic, witness.Skills.Attributes.Attributes, evaluated.Magic.Proposed.SourceAnchorIds))
            { VehicleFunds = remainingNuyen + (evaluated.Vehicles?.QuotedCost ?? 0), LifecycleResultSchema = proposal.LifecycleResultSchema, RuleSourceExecutionSchema = proposal.RuleSourceExecutionSchema, PhysicalInitiative886 = witness.PhysicalInitiative886,
            Loadout = evaluated.Loadout, AmmunitionAssignments = proposal.Selections.AmmunitionAssignments,
                InitialAmmunitionLoads3847 = proposal.Selections.InitialAmmunitionLoads3847,
                SkillGroupOrderAuthority = groupOrder, Reputation = reputation, Essence1222 = essence1222 };
        return CharacterCreationCompletionFinalizationProjector.ProjectEvaluated(graph,
            startingCashSource, startingCash, cancellationToken);
    }

    private static bool TryResolveStartingCash(ICharacterSourceDataContext context,
        Guid? lifestyleSourceId, out CharacterCreationStartingNuyenSource? source)
        => (lifestyleSourceId is Guid sourceId
            ? context.TryResolveCreationPriorityStartingNuyen(sourceId, out source)
            : context.TryResolveCreationDefaultStartingNuyen(out source)) && source is not null;

    private static string ReceiptId(CharacterWorkspaceId id, string key, string command)
        => CharacterCreationFinalizationDigest.Compute(new
        { Schema = CharacterCreationFinalizationSchemas.ReceiptV1, Id = id, idempotencyDigest = key, commandDigest = command });

    private static bool Same<T>(T left, T right)
        => CharacterCreationFinalizationDigest.Compute(left!) == CharacterCreationFinalizationDigest.Compute(right!);

    private static bool IsAdmissionFailure(Exception error)
        => error is ArgumentException or InvalidOperationException or IOException or InvalidDataException or UnauthorizedAccessException
            or System.Xml.XmlException or OverflowException or FormatException or JsonException;

    /// <summary>
    /// Carries the actual admitted store's capability observation to the ordinary
    /// source loaders, without giving them an Apply or write capability. Unlike a
    /// hypothetical continuation view, this keeps the exact store observation,
    /// including LocalHistory. Its caller holds the real owner/workspace lease.
    /// No Get is reissued against the file store while its operation lease is held.
    /// </summary>
    internal static IWorkspaceStore Observe(IWorkspaceStore store, OwnerScope owner, WorkspaceStoredDocument observation)
        => new CompletionObservationStore(store, owner, observation);

    private sealed class CompletionObservationStore(
        IWorkspaceStore admittedStore, OwnerScope owner, WorkspaceStoredDocument observation)
        : IWorkspaceStore, IWorkspaceAuxiliaryStateAtomicCommitCapability
    {
        public bool SupportsWorkspaceAuxiliaryStateAtomicCommit
        {
            get
            {
                if (string.IsNullOrWhiteSpace(owner.Value)
                    || owner.UsesLocalSingleUserValue && !owner.IsLocalSingleUser) return false;
                // This existing view translates an exact linked-owner lease into
                // local-shaped evaluator methods. Its cached Get also checks that
                // the lease is still active and belongs to this observation.
                if (admittedStore is OwnerBoundCreationWorkspaceStore scoped)
                    return scoped.SupportsWorkspaceAuxiliaryStateAtomicCommit
                        && ReferenceEquals(scoped.Get(owner, observation.Id).Value, observation);
                return owner.IsLocalSingleUser
                    ? admittedStore is IWorkspaceAuxiliaryStateAtomicCommitCapability
                        { SupportsWorkspaceAuxiliaryStateAtomicCommit: true }
                    : admittedStore is IOwnerScopedWorkspaceAuxiliaryStateAtomicCommitCapability
                        { SupportsOwnerScopedWorkspaceAuxiliaryStateAtomicCommit: true };
            }
        }

        public WorkspaceStoreReadResult Get(CharacterWorkspaceId id)
            => id == observation.Id
                && (admittedStore is not OwnerBoundCreationWorkspaceStore scoped
                    || ReferenceEquals(scoped.Get(owner, observation.Id).Value, observation))
                ? new(WorkspaceOperationOutcome.Success, observation)
                : new(WorkspaceOperationOutcome.Missing);
        public WorkspaceStoreReadResult Get(OwnerScope requestedOwner, CharacterWorkspaceId id)
            => requestedOwner == owner ? Get(id) : new(WorkspaceOperationOutcome.Missing);
        public IReadOnlyList<WorkspaceStoreEntry> List() => [];
        public IReadOnlyList<WorkspaceStoreEntry> List(OwnerScope requestedOwner) => [];
        public WorkspaceStoreMutationResult CreateWorkspaceDocument(WorkspaceDocument document) => Denied();
        public WorkspaceStoreMutationResult CreateWorkspaceDocument(OwnerScope requestedOwner, WorkspaceDocument document) => Denied();
        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(CharacterWorkspaceId id,
            long expectedContentRevision, WorkspaceDocument document) => Denied();
        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(OwnerScope requestedOwner, CharacterWorkspaceId id,
            long expectedContentRevision, WorkspaceDocument document) => Denied();
        public WorkspaceStoreMutationResult ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(
            CharacterWorkspaceId id, long expectedContentRevision, string expectedAuxiliaryStateDigest,
            WorkspaceDocument document) => Denied();
        public WorkspaceStoreMutationResult SaveCheckpoint(CharacterWorkspaceId id, long expectedContentRevision) => Denied();
        public WorkspaceStoreMutationResult SaveCheckpoint(OwnerScope requestedOwner, CharacterWorkspaceId id,
            long expectedContentRevision) => Denied();
        public WorkspaceStoreMutationResult Delete(CharacterWorkspaceId id, long expectedContentRevision) => Denied();
        public WorkspaceStoreMutationResult Delete(OwnerScope requestedOwner, CharacterWorkspaceId id,
            long expectedContentRevision) => Denied();
        private static WorkspaceStoreMutationResult Denied()
            => new(WorkspaceOperationOutcome.Unavailable, Error: "Completion admission is read-only.");
    }
}
