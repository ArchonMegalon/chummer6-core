using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

// Native factories require a confirmed workspace selection. The separate V9
// factory accepts actual Windows-persisted selection fields bound to a retained
// current context. Neither factory accepts saved effects or a serialized plan
// as authority; both replay selected sources on every use and final fence.
internal sealed partial class CharacterCreationPriorityGrantAuthority3563
{
    private readonly CharacterCreationPrerequisiteDraft prerequisite;
    private readonly CharacterWorkspaceId workspaceId;
    private readonly long revision;
    private readonly string rawDigest;
    private readonly string sourceDigest;
    // In-memory only. A Creation grant alone cannot authorize Career custody.
    private string? CareerCustodyGraph { get; init; }

    internal bool CoversCareerCustody(XElement root)
        => CareerCustodyGraph is { } digest
            && digest == CharacterCreationOwnedGearGraph1233.GraphDigest(root);

    internal bool SameNativeGrant(CharacterCreationPriorityGrantAuthority3563? other)
        => !IsImported5693 && other is { IsImported5693: false }
            && CharacterCreationFinalizationDigest.IsCanonical(sourceDigest)
            && sourceDigest == other.sourceDigest;

    // During finalization no receipt exists yet. The already validated loaded
    // stock must come from this same workspace, revision, draft and sources
    // (all included in sourceDigest), and match the actual Career inventory.
    internal CharacterCreationPriorityGrantAuthority3563 ForTransferredStock(
        CharacterCreationOriginalInventory3475 loaded, XElement career, ICharacterSourceDataResolver resolver)
    {
        if (IsImported5693 || prerequisite?.TalentSelection?.Value != "Technomancer"
            || CareerCustodyGraph is not null || !loaded.IsLoadedCreationStockFor(this)
            || !loaded.MatchesExactPhysicalInventory3861(career, resolver)) return this;
        return new(prerequisite, workspaceId, revision, rawDigest, sourceDigest)
        {
            CareerCustodyGraph = CharacterCreationOwnedGearGraph1233.GraphDigest(career)
        };
    }

    private CharacterCreationPriorityGrantAuthority3563(CharacterCreationPrerequisiteDraft prerequisite,
        CharacterWorkspaceId workspaceId, long revision, string rawDigest, string sourceDigest)
    {
        this.prerequisite = prerequisite; this.workspaceId = workspaceId;
        this.revision = revision; this.rawDigest = rawDigest; this.sourceDigest = sourceDigest;
    }

    internal static CharacterCreationPriorityGrantAuthority3563? Capture(
        WorkspaceStoredDocument observation, ICharacterSourceDataResolver? resolver, ICharacterCreationRuleSourceRecovery? recovery = null)
        => Capture(observation, resolver, recovery, CancellationToken.None);

    internal static CharacterCreationPriorityGrantAuthority3563? Capture(
        WorkspaceStoredDocument observation, ICharacterSourceDataResolver? resolver, ICharacterCreationRuleSourceRecovery? recovery, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CharacterCreationPriorityGrantAuthority3563? result;
        try
        {
            using var operation = (resolver as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
            cancellationToken.ThrowIfCancellationRequested();
            var context = (operation ?? resolver)?.TryCreateContext(observation.Document.Content);
            cancellationToken.ThrowIfCancellationRequested();
            result = Capture(observation, context, recovery, cancellationToken);
        }
        catch (Exception error) when (Malformed(error)) { result = Unavailable(); }
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    internal static CharacterCreationPriorityGrantAuthority3563? Capture(
        WorkspaceStoredDocument observation, ICharacterSourceDataContext? context, ICharacterCreationRuleSourceRecovery? recovery = null)
        => Capture(observation, context, recovery, CancellationToken.None);

    internal static CharacterCreationPriorityGrantAuthority3563? Capture(
        WorkspaceStoredDocument observation, ICharacterSourceDataContext? context, ICharacterCreationRuleSourceRecovery? recovery, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CharacterCreationPriorityGrantAuthority3563? result;
        try
        {
            result = ReadHistory();
        }
        catch (Exception error) when (Malformed(error)) { result = Unavailable(); }
        cancellationToken.ThrowIfCancellationRequested();
        return result;

        CharacterCreationPriorityGrantAuthority3563? ReadHistory()
        {
            if (!TryReadCaptureHistory(ref observation,
                    out var history, out long historyRevision, recovery)) return Unavailable();
            cancellationToken.ThrowIfCancellationRequested();
            if (history.CharacterCreationPrerequisiteDraft is null)
                return CaptureLegacySumToTen10801(observation, context);
            // An invalid/missing proof for recorded grants must not become the
            // no-grants path, even if an attacker removes every saved grant row.
            // Reexecute even a missing/zero plan before concluding that this
            // selection grants nothing. Resealing a removed plan is insufficient.
            if (context is null || !TryCaptureValidated(observation, context, history, historyRevision, out var proof, cancellationToken))
                return Unavailable();
            // A confirmed talent still determines special-attribute ranges and
            // selection-only unlocks when it grants no positive skill ratings.
            // Null is reserved for the genuinely absent-prerequisite legacy path.
            return proof;
        }
    }

    private static CharacterCreationPriorityGrantAuthority3563 Unavailable()
        => new(null!, default, 0, "", "");

    private static bool TryReadCaptureHistory(ref WorkspaceStoredDocument observation,
        out WorkspaceDocumentAuxiliaryState history, out long historyRevision,
        ICharacterCreationRuleSourceRecovery? recovery)
    {
        var auxiliary = observation.Document.AuxiliaryState;
        var archive = auxiliary.CharacterCreationFinalizationArchive;
        if (archive?.State?.CharacterCreationPrerequisiteDraft?.TalentSelection?.Value != "Technomancer")
            return CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(observation,
                out history, out historyRevision, recovery);

        history = null!;
        historyRevision = 0;
        // Historical replay alone cannot authorize arbitrary current XML. Even
        // legacy archives must still match the receipt exactly at its revision.
        if (auxiliary.CharacterCreationFinalizationReceipts is not { Count: 1 } receipts
            || receipts[0]?.Receipt is not { } receipt || receipt.WorkspaceId != observation.Id
            || observation.ContentRevision < receipt.ContentRevision
            || observation.ContentRevision == receipt.ContentRevision
                && CharacterCreationFinalizationDigest.ComputeUtf8(observation.Document.Content) != receipt.RawCharacterXmlDigest)
            return false;
        var proof = observation.CreationReceiptHistory3659;
        // A newly supplied recovery context must still authorize any captured
        // rule sources and campaign in the completion. Ordinary finalization
        // has neither, but must still pass the live retained-source check.
        if (proof?.IsCurrentDocumentBoundTo(observation) == true
            && (recovery is null || archive.CompletionAuthority is null))
            return (recovery is null || recovery.ValidateRetainedRuleSources())
                && proof.TryRead(observation, out history, out historyRevision);

        if (proof is not null && !proof.IsBoundTo(observation)) return false;
        // This detached read validates both current and historical state in one
        // pass. An archive-only check here would repeat the expensive replay.
        var completed = CharacterCreationReceiptHistory3659.ValidateCompletedRead(observation, recovery);
        if (completed?.CreationReceiptHistory3659 is not { } completedProof) return false;
        observation = completed;
        return completedProof.TryRead(observation, out history, out historyRevision);
    }

    internal static bool TryCapture(WorkspaceStoredDocument observation, ICharacterSourceDataContext context,
        out CharacterCreationPriorityGrantAuthority3563? evidence, ICharacterCreationRuleSourceRecovery? recovery = null)
    {
        evidence = null;
        try
        {
            return TryReadCaptureHistory(ref observation, out var history, out long historyRevision, recovery)
                && TryCaptureValidated(observation, context, history, historyRevision, out evidence);
        }
        catch (Exception error) when (Malformed(error)) { return false; }
    }

    private static bool TryCaptureValidated(WorkspaceStoredDocument observation, ICharacterSourceDataContext context,
        WorkspaceDocumentAuxiliaryState history, long historyRevision,
        out CharacterCreationPriorityGrantAuthority3563? evidence, CancellationToken cancellationToken = default)
    {
        evidence = null;
        cancellationToken.ThrowIfCancellationRequested();
        if (history.CharacterCreationPrerequisiteDraft is not { } draft) return false;
        // Snapshot nested mutable collections before validation. Never retain caller DTOs.
        var copy = JsonSerializer.Deserialize<CharacterCreationPrerequisiteDraft>(JsonSerializer.Serialize(draft))!;
        string raw = observation.Document.AuxiliaryState.CharacterCreationFinalizationArchive is null
            ? CharacterCreationFoundationDraftLedgerIntegrity.ComputeRawCharacterXmlDigest(observation.Document.Content)
            : observation.Document.AuxiliaryState.CharacterCreationFinalizationReceipts![0].Receipt.PreviousRawCharacterXmlDigest;
        var candidate = new CharacterCreationPriorityGrantAuthority3563(copy, observation.Id,
            historyRevision, raw, "");
        if (!candidate.Read(context, out _, out _, out _, out string digest, cancellationToken)) return false;
        cancellationToken.ThrowIfCancellationRequested();
        string? careerCustodyGraph = null;
        if (copy.TalentSelection?.Value == "Technomancer"
            && observation.Document.AuxiliaryState.CharacterCreationFinalizationArchive is not null)
        {
            careerCustodyGraph = CharacterCreationOwnedGearGraph1233.GraphDigest(
                CharacterSheetOwnerGraph.Parse(observation.Document.Content));
            // Fence mutable auxiliary data again after the live source reads.
            if (observation.CreationReceiptHistory3659?.IsCurrentDocumentBoundTo(observation) != true) return false;
        }
        evidence = new(copy, observation.Id, historyRevision, raw, digest)
        {
            CareerCustodyGraph = careerCustodyGraph
        };
        return true;
    }

    internal bool TryResolve(XElement root, ICharacterSourceDataContext context,
        out CharacterCreationTalentSkillGrants grants,
        out IReadOnlyList<CharacterCreationTalentQualitySource> qualities, out string digest)
        => TryResolveSelection3785(root, context, out grants, out _, out qualities, out digest);

    // Selection authority is independent of positive rating grants. Reexecute the
    // private snapshot against current sources before exposing the same complete
    // group choices used by native finalization; saved effects never select them.
    internal bool TryResolveSelection3785(XElement root, ICharacterSourceDataContext context,
        out CharacterCreationTalentSkillGrants grants, out IReadOnlyList<string> selectedGroupNames,
        out IReadOnlyList<CharacterCreationTalentQualitySource> qualities, out string digest)
    {
        grants = null!; selectedGroupNames = []; qualities = []; digest = "";
        try
        {
            if (legacySumToTen10801 is not null)
                return legacySumToTen10801.TryResolve(root, context, out grants, out selectedGroupNames,
                    out qualities, out _, out _, out digest);
            if (imported5693 is not null)
                return imported5693.TryResolve(root, context, out grants, out selectedGroupNames,
                    out qualities, out _, out _, out digest);
            if (!Read(context, out var current, out grants, out qualities, out digest)
                || digest != sourceDigest || !MatchesSelection(root, current)) return false;
            selectedGroupNames = CharacterCreationSkillsAccessRules.SelectedGroups(current);
            return true;
        }
        catch (Exception error) when (Malformed(error)) { return false; }
    }

    // Current native Career consumers may project the verified historical
    // selection, but cannot manufacture choices from saved improvement rows.
    internal bool TryResolveNativeSelection9569(XElement root, ICharacterSourceDataContext context,
        out CharacterCreationPrerequisiteDraft selection)
    {
        selection = null!;
        if (IsImported5693) return false;
        try
        {
            if (!Read(context, out var current, out _, out _, out string digest)
                || digest != sourceDigest || !MatchesSelection(root, current)) return false;
            selection = current;
            return true;
        }
        catch (Exception error) when (Malformed(error)) { return false; }
    }

    private bool Read(ICharacterSourceDataContext context, out CharacterCreationPrerequisiteDraft current,
        out CharacterCreationTalentSkillGrants grants,
        out IReadOnlyList<CharacterCreationTalentQualitySource> qualities, out string digest, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        current = null!; grants = null!; qualities = []; digest = "";
        if (prerequisite is null || !context.TryResolveCreationPrerequisiteAuthority(out var authority))
            return false;
        cancellationToken.ThrowIfCancellationRequested();
        if (!CharacterCreationPrerequisiteDraftIntegrity.TryEvaluateCurrentPending3053(prerequisite,
                workspaceId, revision, rawDigest, authority, context, out var evaluated) || evaluated is null)
            return false;
        cancellationToken.ThrowIfCancellationRequested();
        if (!CharacterCreationPrerequisiteService.TryExecuteSourceSelection718(authority, evaluated, out var executed)
            || executed is null)
            return false;
        cancellationToken.ThrowIfCancellationRequested();
        if (!context.TryResolveCreationSkillsCatalog(out var catalog)) return false;
        cancellationToken.ThrowIfCancellationRequested();
        if (!CharacterCreationSkillsCatalogAuthority.IsValid(catalog)
            || catalog!.SettingsProfileId != authority.SettingsProfileId
            || catalog.RawProfileInputsDigest != authority.RawProfileInputsDigest
            || catalog.SkillsInputsDigest != authority.EffectiveSkillsInputsDigest)
            return false;
        cancellationToken.ThrowIfCancellationRequested();
        if (!context.TryResolveCareerSettingsProfile(out string settingsXml, out string settingsState)) return false;
        cancellationToken.ThrowIfCancellationRequested();
        var settings = CharacterSheetOwnerGraph.Parse(settingsXml);
        if (!CharacterCreationStandardPrioritySkillsRules.TryReadCreationRatingLimit(settings,
                "maxskillratingcreate", "maxskillrating", out int maximum)
            || !CharacterCreationStandardPrioritySkillsRules.IsSupportedCreationRatingLimit(maximum))
            return false;
        cancellationToken.ThrowIfCancellationRequested();
        if (!CharacterCreationTalentSkillGrants.TryResolveCatalog3563(executed, catalog, maximum, out grants))
            return false;
        cancellationToken.ThrowIfCancellationRequested();
        if (!CharacterCreationTalentQualityGrants.TryResolveTalent(executed, context, out var magic, out var talent))
            return false;
        cancellationToken.ThrowIfCancellationRequested();
        current = executed;
        qualities = talent.GrantedQualitySources!;
        // The Play journal binds the entire Priority catalog, including choices
        // this runner never picked. Only after today's selection and grants have
        // passed every check above, reproduce the saved source proof using its
        // exact catalog and a second execution of the original selection.
        var evidenceSelection = current;
        var evidenceAuthority = authority;
        string magicDigest = magic.AuthorityDigest;
        if (prerequisite.AuthorityDigest != authority.AuthorityDigest
            && CharacterCreationPriorityAuthorityCompatibility.TryReconstructLegacyPendingDraftAuthority(
                prerequisite, authority, out var historical))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (historical is null
                || !CharacterCreationPrerequisiteService.TryExecuteSourceSelection718(
                    historical, prerequisite, out var original)
                || original is null)
                return false;
            // Magic embeds the same prerequisite fingerprint even for mundane
            // runners. Preserve every other field from the validated authority.
            if (magic.PrerequisiteAuthorityDigest != authority.AuthorityDigest) return false;
            magicDigest = CharacterCreationMagicResonanceDigest.Compute(magic with
            {
                PrerequisiteAuthorityDigest = historical.AuthorityDigest,
                AuthorityDigest = string.Empty
            });
            evidenceSelection = original;
            evidenceAuthority = historical;
        }
        cancellationToken.ThrowIfCancellationRequested();
        digest = CharacterCreationFinalizationDigest.Compute(new
        {
            Semantics = "priority-skill-grant-source/v1", Workspace = workspaceId, Revision = revision, Raw = rawDigest,
            Selection = evidenceSelection, PrerequisiteSource = evidenceAuthority, SkillsSource = catalog,
            MagicSource = magicDigest, Talent = talent, Settings = settingsState
        });
        return true;
    }

    private static bool MatchesSelection(XElement root, CharacterCreationPrerequisiteDraft draft)
    {
        if (CharacterSheetOwnerGraph.Text(root, "settings") != draft.SettingsProfileId
            || CharacterSheetOwnerGraph.Text(root, "buildmethod") != draft.BuildMethod
            || CharacterSheetOwnerGraph.Text(root, "prioritytalent") != draft.TalentSelection!.Value
            || CharacterSheetOwnerGraph.Text(root, "metatype") != draft.HeritageSelection!.MetatypeName
            || CharacterSheetOwnerGraph.Text(root, "metavariant", "") != (draft.HeritageSelection.MetavariantName ?? "")) return false;
        foreach (var assignment in draft.Assignments)
        {
            string field = assignment.CategoryId switch
            {
                CharacterCreationPriorityCategoryIds.Heritage => "prioritymetatype",
                CharacterCreationPriorityCategoryIds.Talent => "priorityspecial",
                CharacterCreationPriorityCategoryIds.Attributes => "priorityattributes",
                CharacterCreationPriorityCategoryIds.Skills => "priorityskills",
                CharacterCreationPriorityCategoryIds.Resources => "priorityresources",
                _ => throw new InvalidDataException("Unknown Priority category.")
            };
            string value = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{assignment.Rank},{assignment.SumToTenValue}");
            if (CharacterSheetOwnerGraph.Text(root, field) != value) return false;
        }
        return true;
    }

    private static bool Malformed(Exception error) => error is IOException or XmlException or JsonException
        or InvalidDataException or ArgumentException or InvalidOperationException or FormatException or OverflowException or NullReferenceException;
}
