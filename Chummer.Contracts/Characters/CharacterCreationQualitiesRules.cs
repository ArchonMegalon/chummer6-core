using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Chummer.Contracts.Workspaces;

namespace Chummer.Contracts.Characters;

public static class CharacterCreationQualitiesSchemas
{
    public const string AuthorityV1 = "chummer.sr5.priority-creation-qualities-authority.v1";
    public const string StateV1 = "chummer.sr5.priority-creation-qualities-state.v1";
    public const string PreviewV1 = "chummer.sr5.priority-creation-qualities-preview.v1";
    public const string DraftV1 = "chummer.sr5.priority-creation-qualities-draft.v1";
    public const string PlanV1 = "chummer.sr5.priority-creation-qualities-draft-plan.v1";
    public const string ReceiptV1 = "chummer.sr5.priority-creation-qualities-draft-receipt.v1";
}

public static class CharacterCreationQualitiesBlockers
{
    public const string AuthorityUnavailable = "creation-qualities-authority-unavailable";
    public const string CreatedCharacter = "creation-qualities-created-character";
    public const string DraftInvalid = "creation-qualities-draft-invalid";
    public const string DuplicateSelection = "creation-qualities-duplicate-selection";
    public const string EligibilityUnresolved = "creation-qualities-eligibility-unresolved";
    public const string EffectsNotProjectable = "creation-qualities-effects-not-projectable";
    public const string ExplicitConfirmationRequired = "creation-qualities-explicit-confirmation-required";
    public const string IdempotencyConflict = "creation-qualities-idempotency-conflict";
    public const string IdempotencyKeyInvalid = "creation-qualities-idempotency-key-invalid";
    public const string InvalidSelection = "creation-qualities-invalid-selection";
    public const string KarmaExceeded = "creation-qualities-karma-exceeded";
    public const string MetagenicImbalanced = "creation-qualities-metagenic-imbalanced";
    public const string MetagenicLimitExceeded = "creation-qualities-metagenic-limit-exceeded";
    public const string NegativeLimitExceeded = "creation-qualities-negative-limit-exceeded";
    public const string PositiveLimitExceeded = "creation-qualities-positive-limit-exceeded";
    public const string PrerequisiteDraftRequired = "creation-qualities-prerequisite-draft-required";
    public const string AttributesDraftRequired = "creation-qualities-attributes-draft-required";
    public const string PreviewChanged = "creation-qualities-preview-changed";
    public const string PersistenceAuthorityRequired = "creation-qualities-persistence-authority-required";
    public const string ReceiptLedgerInvalid = "creation-qualities-receipt-ledger-invalid";
    public const string RevisionConflict = "creation-qualities-revision-conflict";
    public const string UnsupportedBuildMethod = "creation-qualities-unsupported-build-method";
    public const string UnsupportedRuleset = "creation-qualities-unsupported-ruleset";
}

public enum CharacterCreationQualityType
{
    Positive,
    Negative
}

/// <summary>
/// One completely projected purchase choice. OptionId is the only value a renderer sends
/// back. Rating, cost, follow-up choice, legality and sources remain Core-owned facts.
/// </summary>
public sealed record CharacterCreationQualityCatalogOption(
    string OptionId,
    Guid SourceId,
    string SelectionKey,
    string Name,
    CharacterCreationQualityType Type,
    int Rating,
    int KarmaCost,
    int MaximumSelections,
    bool IsMetagenic,
    bool CountsAgainstQualityLimit,
    bool CountsAgainstKarma,
    bool IsFreeOrGranted,
    bool IsSelectable,
    bool EligibilityIsExact,
    string? DisableReasonKey,
    string? FollowUpChoiceId,
    string? FollowUpChoiceLabel,
    IReadOnlyList<string> SourceAnchorIds,
    string SourceNodeXml,
    string SourceNodeDigest,
    string OptionDigest)
{
    // Core-resolved anatomy, never a renderer input. Omit absent context so
    // historical fixed-limit options and their digests remain byte-compatible.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ResolvedArmCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CharacterCreationOwnedQualityPrerequisite? OwnedPrerequisite { get; init; }
    // Explicit source grammar, bound by the option/selection digest; never ambient authority.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceExecutionSchema { get; init; }
}

/// <summary>
/// A metatype, heritage, Life Module or other already-granted quality projection. The
/// granting authority decides whether it contributes to creation Karma and quality limits.
/// </summary>
public sealed record CharacterCreationGrantedQuality(
    string GrantId,
    Guid SourceId,
    string SelectionKey,
    string Name,
    CharacterCreationQualityType Type,
    int Rating,
    int KarmaCost,
    bool IsMetagenic,
    bool CountsAgainstQualityLimit,
    bool CountsAgainstKarma,
    string Origin,
    IReadOnlyList<string> SourceAnchorIds,
    string GrantDigest);

public sealed record CharacterCreationQualitiesAuthority(
    string Schema,
    string RulesetId,
    string SettingsProfileId,
    int QualityKarmaLimit,
    bool MayExceedPositiveQualityLimit,
    bool MayExceedNegativeQualityLimit,
    int MetagenicLimit,
    IReadOnlyList<CharacterCreationQualityCatalogOption> Options,
    IReadOnlyList<CharacterCreationGrantedQuality> GrantedQualities,
    IReadOnlyList<string> SourceAnchorIds,
    IReadOnlyList<string> Blockers,
    bool IsAuthoritative,
    string SourceDigest,
    string ProfileDigest,
    string GmPolicyDigest,
    string RuntimeDigest,
    string AuthorityDigest)
{
    // Null is the historical v1 arithmetic (multiplier one, no excess adjustments).
    // Omission preserves historical authority digests for the same default policy.
    // Source resolvers must publish non-default policies explicitly; never rewrite
    // an already confirmed draft's authority.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CharacterCreationQualityCostPolicy? CostPolicy { get; init; }

    public static CharacterCreationQualitiesAuthority Unavailable { get; } = new(
        CharacterCreationQualitiesSchemas.AuthorityV1,
        string.Empty,
        string.Empty,
        0,
        false,
        false,
        0,
        [],
        [],
        [],
        [CharacterCreationQualitiesBlockers.AuthorityUnavailable],
        false,
        string.Empty,
        string.Empty,
        string.Empty,
        string.Empty,
        string.Empty);
}

public sealed record CharacterCreationQualitiesBinding(
    CharacterWorkspaceId WorkspaceId,
    long ContentRevision,
    long SavedRevision,
    string RawCharacterXmlDigest,
    string AuxiliaryStateDigest,
    long PrerequisiteDraftRevision,
    string PrerequisiteDraftDigest,
    long AttributesDraftRevision,
    string AttributesDraftDigest,
    string RulesetId,
    string BuildMethod,
    bool CharacterCreated,
    int CreationKarmaTotal,
    int CreationKarmaUsedBeforeQualities,
    string AuthorityDigest,
    string RuntimeDigest);

public sealed record CharacterCreationQualitiesInput(
    CharacterCreationQualitiesBinding Binding,
    CharacterCreationQualitiesAuthority Authority,
    IReadOnlyList<string> SelectedOptionIds);

public sealed record CharacterCreationQualitiesLoadRequest(CharacterWorkspaceId WorkspaceId);

public sealed record CharacterCreationQualitiesPreviewRequest(
    CharacterCreationQualitiesBinding Binding,
    IReadOnlyList<string> SelectedOptionIds);

public sealed record CharacterCreationQualitiesConfirmRequest(
    CharacterCreationQualitiesBinding Binding,
    IReadOnlyList<string> SelectedOptionIds,
    string PreviewDigest,
    string IdempotencyKey,
    Guid TransactionId,
    bool ExplicitlyConfirmed);

public sealed record CharacterCreationQualitySelection(
    string OptionId,
    Guid SourceId,
    string SelectionKey,
    string Name,
    CharacterCreationQualityType Type,
    int Rating,
    int KarmaCost,
    bool IsMetagenic,
    bool CountsAgainstQualityLimit,
    bool CountsAgainstKarma,
    bool IsFreeOrGranted,
    string? FollowUpChoiceId,
    string? FollowUpChoiceLabel,
    IReadOnlyList<string> SourceAnchorIds,
    string SourceNodeXml,
    string SourceNodeDigest,
    string OptionDigest)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ResolvedArmCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CharacterCreationOwnedQualityPrerequisite? OwnedPrerequisite { get; init; }
    // Explicit source grammar, bound by the option/selection digest; never ambient authority.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceExecutionSchema { get; init; }
}

public sealed record CharacterCreationQualitiesBudget(
    int Total,
    int Used,
    int Remaining,
    bool MayExceed,
    IReadOnlyList<string> Blockers);

public sealed record CharacterCreationQualitiesPreview(
    string Schema,
    CharacterCreationQualitiesBinding Binding,
    string AuthorityDigest,
    IReadOnlyList<CharacterCreationQualitySelection> Selections,
    IReadOnlyList<CharacterCreationGrantedQuality> GrantedQualities,
    CharacterCreationQualitiesBudget PositiveQualityBudget,
    CharacterCreationQualitiesBudget NegativeQualityBudget,
    int MetagenicPositiveKarma,
    int MetagenicNegativeKarma,
    int KarmaRemaining,
    IReadOnlyList<string> SourceAnchorIds,
    IReadOnlyList<string> Blockers,
    bool RequiresExplicitConfirmation,
    bool CanConfirm,
    string PreviewDigest)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CompositeReviewDigest { get; init; }
}

public sealed record CharacterCreationQualitiesDraft(
    string Schema,
    CharacterWorkspaceId WorkspaceId,
    long DraftRevision,
    long BaseContentRevision,
    string BaseRawCharacterXmlDigest,
    long PrerequisiteDraftRevision,
    string PrerequisiteDraftDigest,
    long AttributesDraftRevision,
    string AttributesDraftDigest,
    string AuthorityDigest,
    string RuntimeDigest,
    IReadOnlyList<string> SelectedOptionIds,
    IReadOnlyList<CharacterCreationQualitySelection> Selections,
    int PositiveKarmaUsed,
    int NegativeKarmaUsed,
    int KarmaRemaining,
    IReadOnlyList<string> SourceAnchorIds,
    bool CharacterEffectsApplied,
    string LastIdempotencyKeyDigest,
    string LastPreviewDigest,
    string LastCommandDigest,
    string DraftDigest);

public sealed record CharacterCreationQualitiesState(
    string Schema,
    CharacterCreationQualitiesBinding Binding,
    CharacterCreationQualitiesAuthority Authority,
    CharacterCreationPrerequisiteDraft? PrerequisiteDraft,
    CharacterCreationAttributesDraft? AttributesDraft,
    CharacterCreationQualitiesDraft? PendingDraft,
    CharacterCreationQualitiesPreview Preview,
    IReadOnlyList<string> Blockers,
    bool CanEdit,
    string SnapshotDigest)
{
    /// <summary>Read-only edit admission; saved draft validation and finalization remain available.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsAugmentationContextLocked { get; init; }
}

/// <summary>
/// A confirmed plan persists creation-draft state only. It must not write the canonical
/// character document or mark the character Created; finalization owns those mutations.
/// </summary>
public sealed record CharacterCreationQualitiesDraftPlan(
    string Schema,
    Guid TransactionId,
    CharacterWorkspaceId WorkspaceId,
    long ExpectedContentRevision,
    long TargetContentRevision,
    long ExpectedSavedRevision,
    long TargetSavedRevision,
    string ExpectedRawCharacterXmlDigest,
    string ExpectedAuxiliaryStateDigest,
    string AuthorityDigest,
    string RuntimeDigest,
    string PreviewDigest,
    string IdempotencyKeyDigest,
    string CommandDigest,
    IReadOnlyList<CharacterCreationQualitySelection> Selections,
    int PositiveKarmaUsed,
    int NegativeKarmaUsed,
    int KarmaRemaining,
    bool CharacterDocumentChanged,
    string PlanDigest);

public sealed record CharacterCreationQualitiesDraftReceipt(
    string Schema,
    Guid TransactionId,
    CharacterWorkspaceId WorkspaceId,
    long PreviousContentRevision,
    long ContentRevision,
    long PreviousSavedRevision,
    long SavedRevision,
    string AuthorityDigest,
    string RuntimeDigest,
    string PreviewDigest,
    string IdempotencyKeyDigest,
    string CommandDigest,
    string PlanDigest,
    string DraftDigest,
    string PreviousReceiptDigest,
    bool CharacterDocumentChanged,
    string ReceiptDigest);

/// <summary>
/// Deterministic SR5 Priority creation-quality validation. Source parsing, requirement
/// evaluation and GM policy projection happen before this boundary; clients cannot submit
/// costs, ratings, free flags, labels or rule answers.
/// </summary>
public static class CharacterCreationQualitiesRules
{
    public const int MaximumSourceNodeLength = 1_000_000;
    public static string ReceiptLedgerRootDigest { get; } =
        CharacterCreationQualitiesDigest.ComputeUtf8(
            "chummer.sr5.priority-creation-qualities-receipt-ledger.root.v1");

    public static string ComputeSourceNodeDigest(string sourceNodeXml) =>
        CharacterCreationQualitiesDigest.ComputeSourceNode(sourceNodeXml);

    public static CharacterCreationQualitiesPreview Evaluate(CharacterCreationQualitiesInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return EvaluateCore(input, ValidateEnvelope(input.Binding, input.Authority), Catalog(input.Authority));
    }

    /// <summary>
    /// Quote each possible addition to one selection using the same rules as Evaluate.
    /// The entire authority is copied and validated once for this synchronous operation;
    /// no caller-owned collections, cache or reusable admission token are retained.
    /// Preview/commit services must still reload and admit the current workspace.
    /// </summary>
    public static IReadOnlyList<CharacterCreationQualitiesPreview> EvaluateAdditions(
        CharacterCreationQualitiesInput input,
        IReadOnlyList<string> additionalOptionIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(additionalOptionIds);
        cancellationToken.ThrowIfCancellationRequested();
        string[] additions = BoundedCopy(additionalOptionIds);
        string[] selected = BoundedCopy(input.SelectedOptionIds ?? []);
        CharacterCreationQualitiesAuthority authority = input.Authority with
        {
            Options = Array.AsReadOnly(BoundedCopy(input.Authority.Options).Select(option =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return option with { SourceAnchorIds = Array.AsReadOnly(BoundedCopy(option.SourceAnchorIds)) };
            }).ToArray()),
            GrantedQualities = Array.AsReadOnly(BoundedCopy(input.Authority.GrantedQualities).Select(grant =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return grant with { SourceAnchorIds = Array.AsReadOnly(BoundedCopy(grant.SourceAnchorIds)) };
            }).ToArray()),
            SourceAnchorIds = Array.AsReadOnly(BoundedCopy(input.Authority.SourceAnchorIds)),
            Blockers = Array.AsReadOnly(BoundedCopy(input.Authority.Blockers))
        };
        cancellationToken.ThrowIfCancellationRequested();
        List<string> envelope = ValidateEnvelope(input.Binding, authority);
        var catalog = Catalog(authority);
        var previews = new CharacterCreationQualitiesPreview[additions.Length];
        for (int index = 0; index < additions.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            previews[index] = EvaluateCore(new(input.Binding, authority, [.. selected, additions[index]]),
                envelope, catalog);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Array.AsReadOnly(previews);

        static T[] BoundedCopy<T>(IReadOnlyList<T> values)
        {
            ArgumentNullException.ThrowIfNull(values);
            if (values.Count > 65_536)
                throw new ArgumentException("The quality quote collection exceeds its bound.", nameof(values));
            return values.ToArray();
        }
    }

    private static Dictionary<string, CharacterCreationQualityCatalogOption> Catalog(
        CharacterCreationQualitiesAuthority authority)
        => authority.Options
            .Where(static option => option is not null && !string.IsNullOrWhiteSpace(option.OptionId))
            .GroupBy(static option => option.OptionId, StringComparer.Ordinal)
            .Where(static group => group.Count() == 1)
            .ToDictionary(static group => group.Key, static group => group.Single(), StringComparer.Ordinal);

    private static CharacterCreationQualitiesPreview EvaluateCore(
        CharacterCreationQualitiesInput input,
        IReadOnlyList<string> envelope,
        Dictionary<string, CharacterCreationQualityCatalogOption> catalog)
    {
        var evaluation = EvaluateSelectionCore(input, envelope, catalog, input.Binding.CreationKarmaUsedBeforeQualities);
        var preview = new CharacterCreationQualitiesPreview(
            CharacterCreationQualitiesSchemas.PreviewV1,
            input.Binding,
            evaluation.AuthorityDigest,
            evaluation.Selections,
            evaluation.GrantedQualities,
            evaluation.PositiveQualityBudget,
            evaluation.NegativeQualityBudget,
            evaluation.MetagenicPositiveKarma,
            evaluation.MetagenicNegativeKarma,
            evaluation.KarmaRemaining,
            evaluation.SourceAnchorIds,
            evaluation.Blockers,
            RequiresExplicitConfirmation: true,
            CanConfirm: evaluation.Blockers.Count == 0,
            PreviewDigest: string.Empty);
        return preview with { PreviewDigest = CharacterCreationQualitiesDigest.Compute(preview) };
    }

    /// <summary>
    /// Read-only quality math with an explicitly proposed Attributes cost. The
    /// original binding is not rewritten to invent a saved Attributes draft.
    /// Source admission and attribute evaluation belong to the completion reader;
    /// this result cannot be passed to TryPlan or Confirm.
    /// </summary>
    public static CharacterCreationQualitiesCompletionEvaluation EvaluateCompletion(
        CharacterCreationQualitiesInput input, int proposedAttributeKarmaUsed)
    {
        ArgumentNullException.ThrowIfNull(input);
        return EvaluateCompletionCore(input, proposedAttributeKarmaUsed,
            ValidateEnvelope(input.Binding, input.Authority), Catalog(input.Authority));
    }

    /// <summary>
    /// Admit an empty quality baseline before requesting the proposed Attributes
    /// cost. Both evaluations use one binding and a privately detached full catalog.
    /// Null means the baseline or Attributes were refused; no result authorizes a write.
    /// </summary>
    public static CharacterCreationQualitiesCompletionEvaluation? EvaluateCompletionFromEmpty(
        CharacterCreationQualitiesInput proposal,
        Func<int?> getProposedAttributeKarma,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentNullException.ThrowIfNull(getProposedAttributeKarma);
        cancellationToken.ThrowIfCancellationRequested();
        var authority = proposal.Authority;
        if (authority.Options.Count > 65_536 || authority.GrantedQualities.Count > 65_536)
            return null;
        var detached = authority with
        {
            Options = Array.AsReadOnly(authority.Options.Select(option =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return option with
                {
                    SourceAnchorIds = Array.AsReadOnly(option.SourceAnchorIds.ToArray()),
                    OwnedPrerequisite = option.OwnedPrerequisite is null ? null : Detach(option.OwnedPrerequisite)
                };
            }).ToArray()),
            GrantedQualities = Array.AsReadOnly(authority.GrantedQualities.Select(grant =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return grant with { SourceAnchorIds = Array.AsReadOnly(grant.SourceAnchorIds.ToArray()) };
            }).ToArray()),
            SourceAnchorIds = Array.AsReadOnly(authority.SourceAnchorIds.ToArray()),
            Blockers = Array.AsReadOnly(authority.Blockers.ToArray()),
            CostPolicy = authority.CostPolicy is null ? null : Detach(authority.CostPolicy)
        };
        // Keep the ordinary evaluator's oversized-selection rejection without
        // copying an arbitrarily large proposal. No caller-owned list survives admission.
        proposal = proposal with { Authority = detached,
            SelectedOptionIds = proposal.SelectedOptionIds?.Take(65_537).ToArray() ?? [] };
        cancellationToken.ThrowIfCancellationRequested();
        var envelope = ValidateEnvelope(proposal.Binding, detached);
        var catalog = Catalog(detached);
        var baseline = EvaluateCompletionCore(proposal with { SelectedOptionIds = [] },
            proposal.Binding.CreationKarmaUsedBeforeQualities, new(envelope), catalog);
        cancellationToken.ThrowIfCancellationRequested();
        if (baseline.Blockers.Count != 0) return null;

        int? attributeKarma = getProposedAttributeKarma();
        cancellationToken.ThrowIfCancellationRequested();
        if (attributeKarma is null) return null;
        var result = EvaluateCompletionCore(proposal, attributeKarma.Value, new(envelope), catalog);
        cancellationToken.ThrowIfCancellationRequested();
        return result;

        static T Detach<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value))!;
    }

    private static CharacterCreationQualitiesCompletionEvaluation EvaluateCompletionCore(
        CharacterCreationQualitiesInput input, int proposedAttributeKarmaUsed,
        List<string> envelope, Dictionary<string, CharacterCreationQualityCatalogOption> catalog)
    {
        // Only this distinct, non-confirmable path accepts the exact absence of
        // saved Attributes. Ordinary ValidateEnvelope and Evaluate are unchanged.
        if (input.Binding.AttributesDraftRevision == 0 && input.Binding.AttributesDraftDigest == string.Empty)
            envelope.Remove(CharacterCreationQualitiesBlockers.AttributesDraftRequired);
        if (proposedAttributeKarmaUsed < 0 || proposedAttributeKarmaUsed > input.Binding.CreationKarmaTotal)
            envelope.Add(CharacterCreationQualitiesBlockers.KarmaExceeded);
        return EvaluateSelectionCore(input, envelope, catalog, proposedAttributeKarmaUsed);
    }

    public static string ComputeCompletionInputsDigest(CharacterCreationQualitiesCompletionInputs inputs)
        => CharacterCreationQualitiesDigest.Compute(inputs with { SnapshotDigest = string.Empty });

    public static string ComputeCompletionPreviewDigest(CharacterCreationAttributeQualitiesPreview preview)
        => CharacterCreationQualitiesDigest.Compute(preview with { ProposalDigest = string.Empty });

    /// <summary>
    /// Capture historical pricing evidence only after validating the unchanged,
    /// complete authority, including unused rows. This does not admit a workspace
    /// or authorize a write. The caller must admit the source and bind both ID sets
    /// to the actual original history and reviewed proposal before retaining it.
    /// </summary>
    public static bool TryCaptureSelectedAuthority(
        CharacterCreationQualitiesAuthority authority,
        IReadOnlyList<string> originalOptionIds,
        IReadOnlyList<string> proposedOptionIds,
        out CharacterCreationSelectedQualitiesAuthority? witness)
    {
        witness = null;
        if (authority is null || !HasBoundedSelectedRows(authority.Options, authority.GrantedQualities,
                authority.SourceAnchorIds)
            || authority.Blockers is null || authority.Blockers.Count > 65_536
            || !HasBoundedIds(originalOptionIds) || !HasBoundedIds(proposedOptionIds))
            return false;

        // Validate detached full bytes before pruning; a duplicate or corrupt
        // unselected row must not disappear into an apparently valid witness.
        var full = authority with
        {
            Options = CopySelectedOptions(authority.Options),
            GrantedQualities = CopySelectedGrants(authority.GrantedQualities),
            SourceAnchorIds = Array.AsReadOnly(authority.SourceAnchorIds.ToArray()),
            Blockers = Array.AsReadOnly(authority.Blockers.ToArray())
        };
        string[] original = originalOptionIds.OrderBy(static id => id, StringComparer.Ordinal).ToArray();
        string[] proposed = proposedOptionIds.OrderBy(static id => id, StringComparer.Ordinal).ToArray();
        if (!IsCanonicalSelectedIds(original) || !IsCanonicalSelectedIds(proposed)
            || !IsValidAuthority(full))
            return false;
        var retainedIds = original.Concat(proposed).ToHashSet(StringComparer.Ordinal);
        CharacterCreationQualityCatalogOption[] options = full.Options
            .Where(option => retainedIds.Contains(option.OptionId))
            .OrderBy(static option => option.OptionId, StringComparer.Ordinal).ToArray();
        if (options.Length != retainedIds.Count)
            return false;
        var candidate = new CharacterCreationSelectedQualitiesAuthority(
            CharacterCreationSelectedQualitiesAuthority.SchemaV1, full.AuthorityDigest,
            full.RulesetId, full.SettingsProfileId, full.SourceDigest, full.ProfileDigest,
            full.GmPolicyDigest, full.RuntimeDigest, full.QualityKarmaLimit,
            full.MayExceedPositiveQualityLimit, full.MayExceedNegativeQualityLimit,
            full.MetagenicLimit, full.CostPolicy, Array.AsReadOnly(original), Array.AsReadOnly(proposed),
            Array.AsReadOnly(options), full.GrantedQualities, full.SourceAnchorIds, string.Empty);
        witness = candidate with { WitnessDigest = ComputeSelectedAuthorityDigest(candidate) };
        return true;
    }

    public static string ComputeSelectedAuthorityDigest(CharacterCreationSelectedQualitiesAuthority witness)
        => CharacterCreationQualitiesDigest.Compute(witness with { WitnessDigest = string.Empty });

    /// <summary>
    /// Validate selected historical evidence, not membership in a current full
    /// catalogue. ProvenanceAuthorityDigest is an identity, never a digest claim
    /// about this reduced Options collection or an independent authorization.
    /// </summary>
    public static bool IsValidSelectedAuthority(CharacterCreationSelectedQualitiesAuthority? witness)
    {
        if (witness is null
            || witness.Schema != CharacterCreationSelectedQualitiesAuthority.SchemaV1
            || !string.Equals(witness.RulesetId, "sr5", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(witness.SettingsProfileId)
            || witness.QualityKarmaLimit < 0 || witness.MetagenicLimit < 0
            || witness.CostPolicy is { KarmaMultiplier: < 0 }
            || !IsCanonicalDigest(witness.ProvenanceAuthorityDigest)
            || !IsCanonicalDigest(witness.SourceDigest) || !IsCanonicalDigest(witness.ProfileDigest)
            || !IsCanonicalDigest(witness.GmPolicyDigest) || !IsCanonicalDigest(witness.RuntimeDigest)
            || !HasBoundedSelectedRows(witness.Options, witness.GrantedQualities, witness.SourceAnchorIds)
            || !IsCanonicalSelectedIds(witness.OriginalOptionIds)
            || !IsCanonicalSelectedIds(witness.ProposedOptionIds)
            || witness.SourceAnchorIds.Count == 0
            || witness.SourceAnchorIds.Any(string.IsNullOrWhiteSpace)
            || witness.SourceAnchorIds.Distinct(StringComparer.Ordinal).Count() != witness.SourceAnchorIds.Count
            || !witness.Options.All(IsValidOption) || !witness.GrantedQualities.All(IsValidGrant)
            || witness.GrantedQualities.Select(static grant => grant.GrantId)
                .Distinct(StringComparer.Ordinal).Count() != witness.GrantedQualities.Count)
            return false;

        // Exactly the union, including different levels sharing one SourceId.
        // No absent choice, duplicate row or unrelated catalogue row is admitted.
        string[] expectedIds = witness.OriginalOptionIds.Concat(witness.ProposedOptionIds)
            .Distinct(StringComparer.Ordinal).OrderBy(static id => id, StringComparer.Ordinal).ToArray();
        return witness.Options.Select(static option => option.OptionId).SequenceEqual(expectedIds, StringComparer.Ordinal)
            && IsCanonicalDigest(witness.WitnessDigest)
            && DigestsEqual(witness.WitnessDigest, ComputeSelectedAuthorityDigest(witness));
    }

    /// <summary>
    /// Reprice a subset of the retained choices with the ordinary quality math.
    /// True means an evaluation was produced, not that it is unblocked or can be
    /// applied. Result.AuthorityDigest identifies WitnessDigest, not the original
    /// full catalogue. No saved binding/draft is manufactured for this entry point.
    /// </summary>
    public static bool TryEvaluateSelectedAuthority(
        CharacterCreationSelectedQualitiesAuthority witness,
        IReadOnlyList<string> selectedOptionIds,
        int creationKarmaTotal,
        int attributeKarmaUsed,
        out CharacterCreationQualitiesCompletionEvaluation? evaluation)
    {
        evaluation = null;
        if (witness is null || !HasBoundedSelectedRows(witness.Options, witness.GrantedQualities, witness.SourceAnchorIds)
            || !HasBoundedIds(witness.OriginalOptionIds) || !HasBoundedIds(witness.ProposedOptionIds)
            || !HasBoundedIds(selectedOptionIds))
            return false;
        var detached = witness with
        {
            OriginalOptionIds = Array.AsReadOnly(witness.OriginalOptionIds.ToArray()),
            ProposedOptionIds = Array.AsReadOnly(witness.ProposedOptionIds.ToArray()),
            Options = CopySelectedOptions(witness.Options),
            GrantedQualities = CopySelectedGrants(witness.GrantedQualities),
            SourceAnchorIds = Array.AsReadOnly(witness.SourceAnchorIds.ToArray())
        };
        string[] selected = selectedOptionIds.ToArray();
        if (!IsValidSelectedAuthority(detached)) return false;
        List<string> blockers = [];
        if (creationKarmaTotal < 0 || attributeKarmaUsed < 0 || attributeKarmaUsed > creationKarmaTotal)
            blockers.Add(CharacterCreationQualitiesBlockers.KarmaExceeded);
        evaluation = EvaluateSelectionCore(selected, creationKarmaTotal, attributeKarmaUsed,
            new SelectionPolicy(detached.QualityKarmaLimit, detached.MayExceedPositiveQualityLimit,
                detached.MayExceedNegativeQualityLimit, detached.MetagenicLimit, detached.CostPolicy),
            detached.GrantedQualities, detached.SourceAnchorIds, detached.WitnessDigest, blockers,
            detached.Options.ToDictionary(static option => option.OptionId, StringComparer.Ordinal));
        return true;
    }

    private static bool HasBoundedIds(IReadOnlyList<string>? ids)
        => ids is { Count: <= 65_536 } && ids.All(static id => !string.IsNullOrWhiteSpace(id));

    private static bool IsCanonicalSelectedIds(IReadOnlyList<string>? ids)
    {
        if (!HasBoundedIds(ids)) return false;
        var values = ids!;
        for (int index = 1; index < values.Count; index++)
            if (StringComparer.Ordinal.Compare(values[index - 1], values[index]) >= 0) return false;
        return true;
    }

    private static bool HasBoundedSelectedRows(IReadOnlyList<CharacterCreationQualityCatalogOption>? options,
        IReadOnlyList<CharacterCreationGrantedQuality>? grants, IReadOnlyList<string>? anchors)
        => options is { Count: <= 65_536 } && grants is { Count: <= 65_536 }
            && anchors is { Count: <= 65_536 }
            && options.All(static option => option is not null && option.SourceAnchorIds is { Count: <= 65_536 })
            && grants.All(static grant => grant is not null && grant.SourceAnchorIds is { Count: <= 65_536 });

    private static System.Collections.ObjectModel.ReadOnlyCollection<CharacterCreationQualityCatalogOption> CopySelectedOptions(
        IReadOnlyList<CharacterCreationQualityCatalogOption> options)
        => Array.AsReadOnly(options.Select(static option => option with
            { SourceAnchorIds = Array.AsReadOnly(option.SourceAnchorIds.ToArray()) }).ToArray());

    private static System.Collections.ObjectModel.ReadOnlyCollection<CharacterCreationGrantedQuality> CopySelectedGrants(
        IReadOnlyList<CharacterCreationGrantedQuality> grants)
        => Array.AsReadOnly(grants.Select(static grant => grant with
            { SourceAnchorIds = Array.AsReadOnly(grant.SourceAnchorIds.ToArray()) }).ToArray());

    private static CharacterCreationQualitiesCompletionEvaluation EvaluateSelectionCore(
        CharacterCreationQualitiesInput input,
        IReadOnlyList<string> envelope,
        Dictionary<string, CharacterCreationQualityCatalogOption> catalog,
        int attributeKarmaUsed)
        => EvaluateSelectionCore(input.SelectedOptionIds, input.Binding.CreationKarmaTotal,
            attributeKarmaUsed, new SelectionPolicy(input.Authority.QualityKarmaLimit,
                input.Authority.MayExceedPositiveQualityLimit, input.Authority.MayExceedNegativeQualityLimit,
                input.Authority.MetagenicLimit, input.Authority.CostPolicy), input.Authority.GrantedQualities,
            input.Authority.SourceAnchorIds, input.Authority.AuthorityDigest, envelope, catalog);

    // Shared arithmetic only. The ordinary and selected historical entry points
    // validate their own distinct envelopes before arriving here. No saved binding
    // or full-catalogue identity is manufactured for selected-source replay.
    private static CharacterCreationQualitiesCompletionEvaluation EvaluateSelectionCore(
        IReadOnlyList<string>? requestedOptionIds,
        int creationKarmaTotal,
        int attributeKarmaUsed,
        SelectionPolicy policy,
        IReadOnlyList<CharacterCreationGrantedQuality> grants,
        IReadOnlyList<string> authorityAnchors,
        string evaluationAuthorityDigest,
        IReadOnlyList<string> envelope,
        Dictionary<string, CharacterCreationQualityCatalogOption> catalog)
    {
        List<string> blockers = new(envelope);
        var selected = new List<CharacterCreationQualitySelection>();
        string[] optionIds;
        if (requestedOptionIds is { Count: > 65_536 })
        {
            blockers.Add(CharacterCreationQualitiesBlockers.InvalidSelection);
            optionIds = [];
        }
        else
        {
            optionIds = requestedOptionIds?.ToArray() ?? [];
        }
        if (optionIds.Any(string.IsNullOrWhiteSpace)
            || optionIds.Distinct(StringComparer.Ordinal).Count() != optionIds.Length)
        {
            blockers.Add(CharacterCreationQualitiesBlockers.DuplicateSelection);
        }

        foreach (string optionId in optionIds.Distinct(StringComparer.Ordinal))
        {
            if (!catalog.TryGetValue(optionId, out CharacterCreationQualityCatalogOption? option)
                || !IsValidOption(option))
            {
                blockers.Add(CharacterCreationQualitiesBlockers.InvalidSelection);
                continue;
            }
            if (!option.IsSelectable)
            {
                blockers.Add(option.DisableReasonKey
                    ?? CharacterCreationQualitiesBlockers.InvalidSelection);
                continue;
            }
            if (!option.EligibilityIsExact)
            {
                blockers.Add(CharacterCreationQualitiesBlockers.EligibilityUnresolved);
                continue;
            }
            if (!CharacterCreationForbiddenQualities.CanProject(option.SourceNodeXml, option.OwnedPrerequisite))
            {
                blockers.Add(CharacterCreationOwnedQualityPrerequisites.Unresolved);
                continue;
            }
            selected.Add(Project(option));
        }

        // Evaluate the complete selection plus Core-bound grants, in both
        // directions. Never validate only the last added option or its UI label.
        var identities = selected.Select(item => (item.SourceId, item.Name))
            .Concat(grants.Select(item => (item.SourceId, item.Name))).ToArray();
        foreach (var item in selected)
            if (!CharacterCreationForbiddenQualities.Allows(item.SourceNodeXml, identities))
                blockers.Add(CharacterCreationOwnedQualityPrerequisites.Unresolved);
        foreach (var grant in grants)
        {
            var sources = catalog.Values.Where(option => option.SourceId == grant.SourceId)
                .Select(option => option.SourceNodeXml).Distinct(StringComparer.Ordinal).ToArray();
            if (sources.Length == 1 && CharacterCreationForbiddenQualities.IsSupported(sources[0])
                && !CharacterCreationForbiddenQualities.Allows(sources[0], identities))
                blockers.Add(CharacterCreationOwnedQualityPrerequisites.Unresolved);
        }

        foreach (IGrouping<string, CharacterCreationQualitySelection> group in selected.GroupBy(
                     static item => item.SelectionKey,
                     StringComparer.Ordinal))
        {
            int maximum = catalog[group.First().OptionId].MaximumSelections;
            if (group.Count() + grants.Count(grant => grant.SelectionKey == group.Key) > maximum)
                blockers.Add(CharacterCreationQualitiesBlockers.DuplicateSelection);
        }

        CharacterCreationQualityCostItem[] all = selected.Select(ToCost)
            .Concat(grants.Where(IsValidGrant).Select(ToCost))
            .ToArray();
        if (!CharacterCreationQualityCostRules.TryCalculate(
                policy.CostPolicy ?? CharacterCreationQualityCostPolicy.Default,
                policy.QualityKarmaLimit, all, out var costs))
            blockers.Add(CharacterCreationQualitiesBlockers.AuthorityUnavailable);
        int positiveUsed = costs.PositiveLimitKarma;
        int negativeUsed = costs.NegativeLimitKarma;
        int metagenicPositive = costs.MetagenicPositiveKarma;
        int metagenicNegative = costs.MetagenicNegativeKarma;
        int karmaUsed = costs.NetKarmaSpent;
        int karmaRemaining;
        try
        {
            karmaRemaining = checked(
                creationKarmaTotal
                - attributeKarmaUsed
                - karmaUsed);
        }
        catch (OverflowException)
        {
            karmaRemaining = int.MinValue;
            blockers.Add(CharacterCreationQualitiesBlockers.KarmaExceeded);
        }

        if (positiveUsed > policy.QualityKarmaLimit
            && !policy.MayExceedPositiveQualityLimit)
            blockers.Add(CharacterCreationQualitiesBlockers.PositiveLimitExceeded);
        if (negativeUsed > policy.QualityKarmaLimit
            && !policy.MayExceedNegativeQualityLimit)
            blockers.Add(CharacterCreationQualitiesBlockers.NegativeLimitExceeded);
        if (karmaRemaining < 0)
            blockers.Add(CharacterCreationQualitiesBlockers.KarmaExceeded);
        if (metagenicPositive > policy.MetagenicLimit
            || metagenicNegative > policy.MetagenicLimit)
            blockers.Add(CharacterCreationQualitiesBlockers.MetagenicLimitExceeded);
        if ((metagenicPositive != 0 || metagenicNegative != 0)
            && metagenicNegative != metagenicPositive
            && metagenicNegative != metagenicPositive - 1)
            blockers.Add(CharacterCreationQualitiesBlockers.MetagenicImbalanced);

        string[] normalizedBlockers = blockers
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static item => item, StringComparer.Ordinal)
            .ToArray();
        CharacterCreationQualitySelection[] normalizedSelections = selected
            .OrderBy(static item => item.OptionId, StringComparer.Ordinal)
            .ToArray();
        CharacterCreationGrantedQuality[] normalizedGrants = grants
            .OrderBy(static item => item.GrantId, StringComparer.Ordinal)
            .ToArray();
        string[] anchors = normalizedSelections.SelectMany(static item => item.SourceAnchorIds)
            .Concat(normalizedGrants.SelectMany(static item => item.SourceAnchorIds))
            .Concat(policy.CostPolicy is null ? [] : authorityAnchors)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static item => item, StringComparer.Ordinal)
            .ToArray();
        return new CharacterCreationQualitiesCompletionEvaluation(
            evaluationAuthorityDigest,
            attributeKarmaUsed,
            normalizedSelections,
            normalizedGrants,
            Budget(policy.QualityKarmaLimit, positiveUsed,
                policy.MayExceedPositiveQualityLimit,
                CharacterCreationQualitiesBlockers.PositiveLimitExceeded),
            Budget(policy.QualityKarmaLimit, negativeUsed,
                policy.MayExceedNegativeQualityLimit,
                CharacterCreationQualitiesBlockers.NegativeLimitExceeded),
            metagenicPositive,
            metagenicNegative,
            karmaRemaining,
            anchors,
            normalizedBlockers);
    }

    private sealed record SelectionPolicy(int QualityKarmaLimit,
        bool MayExceedPositiveQualityLimit, bool MayExceedNegativeQualityLimit,
        int MetagenicLimit, CharacterCreationQualityCostPolicy? CostPolicy);

    public static bool TryPlan(
        CharacterCreationQualitiesPreview preview,
        string expectedPreviewDigest,
        string idempotencyKey,
        bool explicitlyConfirmed,
        bool transactionIdAlreadyExists,
        Guid transactionId,
        out CharacterCreationQualitiesDraftPlan plan)
    {
        ArgumentNullException.ThrowIfNull(preview);
        plan = null!;
        if (!explicitlyConfirmed
            || transactionId == Guid.Empty
            || transactionIdAlreadyExists
            || !preview.CanConfirm
            || preview.Blockers.Count != 0
            || string.IsNullOrWhiteSpace(idempotencyKey)
            || idempotencyKey.Length > 200
            || !string.Equals(idempotencyKey, idempotencyKey.Trim(), StringComparison.Ordinal)
            || !CharacterCreationQualitiesDigest.EqualsFixedTime(
                preview.PreviewDigest,
                expectedPreviewDigest)
            || !CharacterCreationQualitiesDigest.EqualsFixedTime(
                preview.PreviewDigest,
                CharacterCreationQualitiesDigest.Compute(
                    preview with { PreviewDigest = string.Empty })))
        {
            return false;
        }

        long targetContent;
        long targetSaved;
        try
        {
            targetContent = checked(preview.Binding.ContentRevision + 1);
            targetSaved = checked(preview.Binding.SavedRevision + 1);
        }
        catch (OverflowException)
        {
            return false;
        }
        string idempotencyKeyDigest = CharacterCreationQualitiesDigest.ComputeUtf8(idempotencyKey);
        string commandDigest = ComputeCommandDigest(preview);
        var candidate = new CharacterCreationQualitiesDraftPlan(
            CharacterCreationQualitiesSchemas.PlanV1,
            transactionId,
            preview.Binding.WorkspaceId,
            preview.Binding.ContentRevision,
            targetContent,
            preview.Binding.SavedRevision,
            targetSaved,
            preview.Binding.RawCharacterXmlDigest,
            preview.Binding.AuxiliaryStateDigest,
            preview.AuthorityDigest,
            preview.Binding.RuntimeDigest,
            preview.PreviewDigest,
            idempotencyKeyDigest,
            commandDigest,
            preview.Selections,
            preview.PositiveQualityBudget.Used,
            preview.NegativeQualityBudget.Used,
            preview.KarmaRemaining,
            CharacterDocumentChanged: false,
            PlanDigest: string.Empty);
        plan = candidate with
        {
            PlanDigest = CharacterCreationQualitiesDigest.Compute(
                candidate with { PlanDigest = string.Empty })
        };
        return true;
    }

    public static bool IsValidReceipt(
        CharacterCreationQualitiesDraftReceipt? receipt,
        CharacterCreationQualitiesDraftPlan plan,
        string observedDraftDigest)
        => receipt is not null
           && string.Equals(receipt.Schema, CharacterCreationQualitiesSchemas.ReceiptV1, StringComparison.Ordinal)
           && receipt.TransactionId == plan.TransactionId
           && receipt.WorkspaceId == plan.WorkspaceId
           && receipt.PreviousContentRevision == plan.ExpectedContentRevision
           && receipt.ContentRevision == plan.TargetContentRevision
           && receipt.PreviousSavedRevision == plan.ExpectedSavedRevision
           && receipt.SavedRevision == plan.TargetSavedRevision
           && !receipt.CharacterDocumentChanged
           && CharacterCreationQualitiesDigest.EqualsFixedTime(receipt.AuthorityDigest, plan.AuthorityDigest)
           && CharacterCreationQualitiesDigest.EqualsFixedTime(receipt.RuntimeDigest, plan.RuntimeDigest)
           && CharacterCreationQualitiesDigest.EqualsFixedTime(receipt.PreviewDigest, plan.PreviewDigest)
           && CharacterCreationQualitiesDigest.EqualsFixedTime(receipt.IdempotencyKeyDigest, plan.IdempotencyKeyDigest)
           && CharacterCreationQualitiesDigest.EqualsFixedTime(receipt.CommandDigest, plan.CommandDigest)
           && CharacterCreationQualitiesDigest.EqualsFixedTime(receipt.PlanDigest, plan.PlanDigest)
           && CharacterCreationQualitiesDigest.EqualsFixedTime(receipt.DraftDigest, observedDraftDigest)
           && CharacterCreationQualitiesDigest.IsCanonical(receipt.PreviousReceiptDigest)
           && CharacterCreationQualitiesDigest.EqualsFixedTime(
               receipt.ReceiptDigest,
               CharacterCreationQualitiesDigest.Compute(receipt with { ReceiptDigest = string.Empty }));

    public static string ComputeOptionDigest(CharacterCreationQualityCatalogOption option) =>
        CharacterCreationQualitiesDigest.ComputeOption(option);

    public static string ComputeGrantDigest(CharacterCreationGrantedQuality grant) =>
        CharacterCreationQualitiesDigest.Compute(grant with { GrantDigest = string.Empty });

    public static string ComputeAuthorityDigest(CharacterCreationQualitiesAuthority authority) =>
        CharacterCreationQualitiesDigest.ComputeAuthority(authority);

    public static string ComputeReceiptDigest(CharacterCreationQualitiesDraftReceipt receipt) =>
        CharacterCreationQualitiesDigest.Compute(receipt with { ReceiptDigest = string.Empty });

    public static string ComputeDraftDigest(CharacterCreationQualitiesDraft draft) =>
        CharacterCreationQualitiesDigest.Compute(draft with { DraftDigest = string.Empty });

    public static string ComputePreviewDigest(CharacterCreationQualitiesPreview preview) =>
        CharacterCreationQualitiesDigest.Compute(preview with { PreviewDigest = string.Empty });

    public static string ComputeStateDigest(CharacterCreationQualitiesState state) =>
        CharacterCreationQualitiesDigest.ComputeState(state);

    public static string ComputeIdempotencyKeyDigest(string idempotencyKey) =>
        CharacterCreationQualitiesDigest.ComputeUtf8(idempotencyKey);

    public static string ComputeCommandDigest(CharacterCreationQualitiesPreview preview) =>
        ComputeCommandDigest(
            preview.Binding,
            preview.Selections.Select(static item => item.OptionId).ToArray(),
            preview.PreviewDigest);

    public static string ComputeCommandDigest(
        CharacterCreationQualitiesBinding binding,
        IReadOnlyList<string> selectedOptionIds,
        string previewDigest) => CharacterCreationQualitiesDigest.Compute(new
        {
            Schema = "chummer.sr5.priority-creation-qualities-command.v1",
            Binding = binding,
            AuthorityDigest = binding.AuthorityDigest,
            SelectedOptionIds = (selectedOptionIds ?? [])
                .OrderBy(static item => item, StringComparer.Ordinal)
                .ToArray(),
            PreviewDigest = previewDigest
        });

    public static bool DigestsEqual(string? left, string? right) =>
        CharacterCreationQualitiesDigest.EqualsFixedTime(left, right);

    public static bool IsCanonicalDigest(string? value) =>
        CharacterCreationQualitiesDigest.IsCanonical(value);

    public static bool IsStructurallyValidReceipt(
        CharacterCreationQualitiesDraftReceipt? receipt,
        CharacterWorkspaceId workspaceId,
        long persistedContentRevision)
        => receipt is not null
           && string.Equals(receipt.Schema, CharacterCreationQualitiesSchemas.ReceiptV1, StringComparison.Ordinal)
           && receipt.TransactionId != Guid.Empty
           && receipt.WorkspaceId == workspaceId
           && receipt.PreviousContentRevision > 0
           && receipt.ContentRevision == receipt.PreviousContentRevision + 1
           && receipt.ContentRevision <= persistedContentRevision
           && receipt.PreviousSavedRevision > 0
           && receipt.SavedRevision == receipt.PreviousSavedRevision + 1
           && receipt.SavedRevision <= persistedContentRevision
           && !receipt.CharacterDocumentChanged
           && CharacterCreationQualitiesDigest.IsCanonical(receipt.AuthorityDigest)
           && CharacterCreationQualitiesDigest.IsCanonical(receipt.RuntimeDigest)
           && CharacterCreationQualitiesDigest.IsCanonical(receipt.PreviewDigest)
           && CharacterCreationQualitiesDigest.IsCanonical(receipt.IdempotencyKeyDigest)
           && CharacterCreationQualitiesDigest.IsCanonical(receipt.CommandDigest)
           && CharacterCreationQualitiesDigest.IsCanonical(receipt.PlanDigest)
           && CharacterCreationQualitiesDigest.IsCanonical(receipt.DraftDigest)
           && CharacterCreationQualitiesDigest.IsCanonical(receipt.PreviousReceiptDigest)
           && CharacterCreationQualitiesDigest.EqualsFixedTime(
               receipt.ReceiptDigest,
               ComputeReceiptDigest(receipt));

    private static List<string> ValidateEnvelope(
        CharacterCreationQualitiesBinding binding,
        CharacterCreationQualitiesAuthority authority)
    {
        var blockers = new List<string>();
        if (binding.CharacterCreated)
            blockers.Add(CharacterCreationQualitiesBlockers.CreatedCharacter);
        if (!string.Equals(binding.RulesetId, "sr5", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(authority.RulesetId, "sr5", StringComparison.OrdinalIgnoreCase))
            blockers.Add(CharacterCreationQualitiesBlockers.UnsupportedRuleset);
        if (binding.BuildMethod is not (CharacterCreationBuildMethods.Priority
            or CharacterCreationBuildMethods.SumToTen))
            blockers.Add(CharacterCreationQualitiesBlockers.UnsupportedBuildMethod);
        if (string.IsNullOrWhiteSpace(binding.WorkspaceId.Value)
            || binding.ContentRevision <= 0
            || binding.SavedRevision <= 0
            || binding.ContentRevision != binding.SavedRevision
            || !CharacterCreationQualitiesDigest.IsCanonical(binding.RawCharacterXmlDigest)
            || !CharacterCreationQualitiesDigest.IsCanonicalAuxiliaryStateDigest(
                binding.AuxiliaryStateDigest))
            blockers.Add(CharacterCreationQualitiesBlockers.RevisionConflict);
        if (binding.CreationKarmaTotal < 0
            || binding.CreationKarmaUsedBeforeQualities < 0
            || binding.CreationKarmaUsedBeforeQualities > binding.CreationKarmaTotal)
            blockers.Add(CharacterCreationQualitiesBlockers.KarmaExceeded);
        if (binding.PrerequisiteDraftRevision <= 0
            || !CharacterCreationQualitiesDigest.IsCanonical(binding.PrerequisiteDraftDigest))
            blockers.Add(CharacterCreationQualitiesBlockers.PrerequisiteDraftRequired);
        if (binding.AttributesDraftRevision <= 0
            || !CharacterCreationQualitiesDigest.IsCanonical(binding.AttributesDraftDigest))
            blockers.Add(CharacterCreationQualitiesBlockers.AttributesDraftRequired);
        if (authority.Options.Any(option => !CharacterCreationOwnedQualityPrerequisites.MatchesBinding(option.OwnedPrerequisite, binding)))
            blockers.Add(CharacterCreationOwnedQualityPrerequisites.Unresolved);
        if (!IsValidAuthority(authority)
            || !CharacterCreationQualitiesDigest.EqualsFixedTime(binding.AuthorityDigest, authority.AuthorityDigest)
            || !CharacterCreationQualitiesDigest.EqualsFixedTime(binding.RuntimeDigest, authority.RuntimeDigest))
            blockers.Add(CharacterCreationQualitiesBlockers.AuthorityUnavailable);
        return blockers;
    }

    private static bool IsValidAuthority(CharacterCreationQualitiesAuthority authority)
        => authority.IsAuthoritative
           && string.Equals(authority.Schema, CharacterCreationQualitiesSchemas.AuthorityV1, StringComparison.Ordinal)
           && string.Equals(authority.RulesetId, "sr5", StringComparison.OrdinalIgnoreCase)
           && !string.IsNullOrWhiteSpace(authority.SettingsProfileId)
           && authority.QualityKarmaLimit >= 0
           && authority.MetagenicLimit >= 0
           && (authority.CostPolicy is null || authority.CostPolicy.KarmaMultiplier >= 0)
           && CharacterCreationQualitiesDigest.IsCanonical(authority.SourceDigest)
           && CharacterCreationQualitiesDigest.IsCanonical(authority.ProfileDigest)
           && CharacterCreationQualitiesDigest.IsCanonical(authority.GmPolicyDigest)
           && CharacterCreationQualitiesDigest.IsCanonical(authority.RuntimeDigest)
           && authority.Blockers.Count == 0
           && authority.Options.Count <= 65_536
           && authority.GrantedQualities.Count <= 65_536
           && authority.SourceAnchorIds.Count > 0
           && authority.SourceAnchorIds.All(static item => !string.IsNullOrWhiteSpace(item))
           && authority.SourceAnchorIds.Distinct(StringComparer.Ordinal).Count()
              == authority.SourceAnchorIds.Count
           && authority.Options.All(IsValidOption)
           && authority.Options.Select(static item => item.OptionId)
               .Distinct(StringComparer.Ordinal).Count() == authority.Options.Count
           && authority.GrantedQualities.All(IsValidGrant)
           && authority.GrantedQualities.Select(static item => item.GrantId)
               .Distinct(StringComparer.Ordinal).Count() == authority.GrantedQualities.Count
           && CharacterCreationQualitiesDigest.EqualsFixedTime(
               authority.AuthorityDigest,
               ComputeAuthorityDigest(authority));

    private static bool IsValidOption(CharacterCreationQualityCatalogOption option)
        => !string.IsNullOrWhiteSpace(option.OptionId)
           && option.SourceId != Guid.Empty
           && !string.IsNullOrWhiteSpace(option.SelectionKey)
           && !string.IsNullOrWhiteSpace(option.Name)
           && option.Rating > 0
           && (option.ResolvedArmCount is null or (>= 2 and <= 101))
           && (option.SourceExecutionSchema is null or CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4)
           && (option.OwnedPrerequisite is null || CharacterCreationForbiddenQualities.CanProject(option.SourceNodeXml, option.OwnedPrerequisite))
           && option.MaximumSelections > 0
           && option.SourceAnchorIds.All(static item => !string.IsNullOrWhiteSpace(item))
           && option.SourceAnchorIds.Distinct(StringComparer.Ordinal).Count()
              == option.SourceAnchorIds.Count
           && (option.Type == CharacterCreationQualityType.Positive
               ? option.KarmaCost >= 0
               : option.KarmaCost <= 0)
           && option.SourceAnchorIds.Count > 0
           && option.SourceNodeXml is { Length: > 0 and <= MaximumSourceNodeLength }
           && CharacterCreationQualitiesDigest.IsCanonical(option.SourceNodeDigest)
           && CharacterCreationQualitiesDigest.EqualsFixedTime(
               option.SourceNodeDigest,
               ComputeSourceNodeDigest(option.SourceNodeXml))
           && (option.EligibilityIsExact || !option.IsSelectable)
           && CharacterCreationQualitiesDigest.EqualsFixedTime(
               option.OptionDigest,
               ComputeOptionDigest(option));

    private static bool IsValidGrant(CharacterCreationGrantedQuality grant)
        => !string.IsNullOrWhiteSpace(grant.GrantId)
           && grant.SourceId != Guid.Empty
           && !string.IsNullOrWhiteSpace(grant.SelectionKey)
           && !string.IsNullOrWhiteSpace(grant.Name)
           && !string.IsNullOrWhiteSpace(grant.Origin)
           && grant.Rating > 0
           && grant.SourceAnchorIds.All(static item => !string.IsNullOrWhiteSpace(item))
           && grant.SourceAnchorIds.Distinct(StringComparer.Ordinal).Count()
              == grant.SourceAnchorIds.Count
           && (grant.Type == CharacterCreationQualityType.Positive
               ? grant.KarmaCost >= 0
               : grant.KarmaCost <= 0)
           && grant.SourceAnchorIds.Count > 0
           && CharacterCreationQualitiesDigest.EqualsFixedTime(
               grant.GrantDigest,
               ComputeGrantDigest(grant));

    private static CharacterCreationQualitySelection Project(CharacterCreationQualityCatalogOption option) => new(
        option.OptionId,
        option.SourceId,
        option.SelectionKey,
        option.Name,
        option.Type,
        option.Rating,
        option.KarmaCost,
        option.IsMetagenic,
        option.CountsAgainstQualityLimit,
        option.CountsAgainstKarma,
        option.IsFreeOrGranted,
        option.FollowUpChoiceId,
        option.FollowUpChoiceLabel,
        option.SourceAnchorIds,
        option.SourceNodeXml,
        option.SourceNodeDigest,
        option.OptionDigest)
    {
        ResolvedArmCount = option.ResolvedArmCount,
        OwnedPrerequisite = option.OwnedPrerequisite,
        SourceExecutionSchema = option.SourceExecutionSchema
    };

    private static CharacterCreationQualityCostItem ToCost(CharacterCreationQualitySelection item) => new(
        item.KarmaCost,
        item.CountsAgainstQualityLimit,
        item.CountsAgainstKarma,
        item.IsMetagenic);

    private static CharacterCreationQualityCostItem ToCost(CharacterCreationGrantedQuality item) => new(
        item.KarmaCost,
        item.CountsAgainstQualityLimit,
        item.CountsAgainstKarma,
        item.IsMetagenic && item.Origin != "Heritage");

    private static CharacterCreationQualitiesBudget Budget(
        int total,
        int used,
        bool mayExceed,
        string blocker) => new(
        total,
        used,
        total - used,
        mayExceed,
        used > total && !mayExceed ? [blocker] : []);

}

internal static class CharacterCreationQualitiesDigest
{
    private const string Prefix = "sha256:";

    public static string ComputeSourceNode(string? sourceNodeXml)
    {
        // Exactly the historical v1 JSON in ordinal property order. Every
        // catalog option validates these same raw XML bytes; avoid serializing,
        // parsing and escaping a JSON DOM for each validation. Never normalize
        // the XML or retain a digest across invocations.
        using var buffer = new CreationDigestBufferWriter();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("Schema", "chummer.sr5.priority-creation-quality-source-node.v1");
            writer.WriteString("Xml", sourceNodeXml ?? string.Empty);
            writer.WriteEndObject();
        }
        return Prefix + buffer.GetDigest();
    }

    public static string ComputeAuthority(CharacterCreationQualitiesAuthority authority)
    {
        ArgumentNullException.ThrowIfNull(authority);
        using var buffer = new CreationDigestBufferWriter();
        using (var writer = new Utf8JsonWriter(buffer))
            WriteAuthority(authority, writer, string.Empty);
        return Prefix + buffer.GetDigest();
    }

    public static string ComputeState(CharacterCreationQualitiesState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        using var buffer = new CreationDigestBufferWriter();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            WriteProperty(writer, nameof(state.AttributesDraft), state.AttributesDraft);
            writer.WritePropertyName(nameof(state.Authority));
            if (state.Authority is null) writer.WriteNullValue();
            else WriteAuthority(state.Authority, writer, state.Authority.AuthorityDigest);
            WriteProperty(writer, nameof(state.Binding), state.Binding);
            WriteProperty(writer, nameof(state.Blockers), state.Blockers);
            writer.WriteBoolean(nameof(state.CanEdit), state.CanEdit);
            WriteProperty(writer, nameof(state.PendingDraft), state.PendingDraft);
            WriteProperty(writer, nameof(state.PrerequisiteDraft), state.PrerequisiteDraft);
            WriteProperty(writer, nameof(state.Preview), state.Preview);
            writer.WriteString(nameof(state.Schema), state.Schema);
            writer.WriteString(nameof(state.SnapshotDigest), string.Empty);
            writer.WriteEndObject();
        }
        return Prefix + buffer.GetDigest();
    }

    private static void WriteAuthority(CharacterCreationQualitiesAuthority authority,
        Utf8JsonWriter writer, string? digest)
    {
        // Exactly the historical v1 JSON in ordinal property order. The large
        // option catalog is already a fixed shape: do not serialize, parse and
        // escape its source XML twice for each authority/state validation.
        // Read every field every time, including embedded option/grant digests;
        // this is not a cache or a substitute for any source/owner admission.
        writer.WriteStartObject();
        writer.WriteString(nameof(authority.AuthorityDigest), digest);
        WriteProperty(writer, nameof(authority.Blockers), authority.Blockers);
        if (authority.CostPolicy is not null)
            WriteProperty(writer, nameof(authority.CostPolicy), authority.CostPolicy);
        writer.WriteString(nameof(authority.GmPolicyDigest), authority.GmPolicyDigest);
        WriteProperty(writer, nameof(authority.GrantedQualities), authority.GrantedQualities);
        writer.WriteBoolean(nameof(authority.IsAuthoritative), authority.IsAuthoritative);
        writer.WriteBoolean(nameof(authority.MayExceedNegativeQualityLimit), authority.MayExceedNegativeQualityLimit);
        writer.WriteBoolean(nameof(authority.MayExceedPositiveQualityLimit), authority.MayExceedPositiveQualityLimit);
        writer.WriteNumber(nameof(authority.MetagenicLimit), authority.MetagenicLimit);
        writer.WritePropertyName(nameof(authority.Options));
        if (authority.Options is null) writer.WriteNullValue();
        else
        {
            writer.WriteStartArray();
            foreach (var option in authority.Options)
            {
                if (option is null) writer.WriteNullValue();
                else WriteOption(option, writer, option.OptionDigest);
            }
            writer.WriteEndArray();
        }
        writer.WriteString(nameof(authority.ProfileDigest), authority.ProfileDigest);
        writer.WriteNumber(nameof(authority.QualityKarmaLimit), authority.QualityKarmaLimit);
        writer.WriteString(nameof(authority.RulesetId), authority.RulesetId);
        writer.WriteString(nameof(authority.RuntimeDigest), authority.RuntimeDigest);
        writer.WriteString(nameof(authority.Schema), authority.Schema);
        writer.WriteString(nameof(authority.SettingsProfileId), authority.SettingsProfileId);
        WriteProperty(writer, nameof(authority.SourceAnchorIds), authority.SourceAnchorIds);
        writer.WriteString(nameof(authority.SourceDigest), authority.SourceDigest);
        writer.WriteEndObject();
    }

    private static void WriteProperty<T>(Utf8JsonWriter writer, string name, T value)
    {
        writer.WritePropertyName(name);
        using JsonDocument document = JsonSerializer.SerializeToDocument(value);
        WriteCanonical(document.RootElement, writer);
    }

    public static string ComputeOption(CharacterCreationQualityCatalogOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        // Same canonical JSON as Compute(option with { OptionDigest = "" }).
        // Catalog validation hashes every option repeatedly. Write this fixed
        // scalar shape in ordinal property order instead of creating a record,
        // serializing/parsing a DOM, sorting it and escaping its XML twice.
        // No memoization: caller-owned strings/collections are read each time.
        using var buffer = new CreationDigestBufferWriter();
        using (var writer = new Utf8JsonWriter(buffer))
            WriteOption(option, writer, string.Empty);
        return Prefix + buffer.GetDigest();
    }

    public static string ComputeKarmaCatalog(CharacterCreationKarmaQualitiesCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        // The catalog can contain megabytes of repeated source XML. Preserve
        // its historical canonical bytes, but do not build and re-escape a DOM
        // for every option. This still reads every field on every invocation.
        using var buffer = new CreationDigestBufferWriter();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString(nameof(catalog.CatalogDigest), string.Empty);
            writer.WritePropertyName(nameof(catalog.Options));
            if (catalog.Options is null) writer.WriteNullValue();
            else
            {
                writer.WriteStartArray();
                foreach (var option in catalog.Options)
                {
                    if (option is null) writer.WriteNullValue();
                    else WriteOption(option, writer, option.OptionDigest);
                }
                writer.WriteEndArray();
            }
            writer.WritePropertyName(nameof(catalog.Policy));
            using JsonDocument policy = JsonSerializer.SerializeToDocument(catalog.Policy);
            WriteCanonical(policy.RootElement, writer);
            writer.WriteString(nameof(catalog.Schema), catalog.Schema);
            writer.WriteEndObject();
        }
        return Prefix + buffer.GetDigest();
    }

    private static void WriteOption(CharacterCreationQualityCatalogOption option, Utf8JsonWriter writer, string? digest)
    {
        writer.WriteStartObject();
        writer.WriteBoolean(nameof(option.CountsAgainstKarma), option.CountsAgainstKarma);
        writer.WriteBoolean(nameof(option.CountsAgainstQualityLimit), option.CountsAgainstQualityLimit);
        writer.WriteString(nameof(option.DisableReasonKey), option.DisableReasonKey);
        writer.WriteBoolean(nameof(option.EligibilityIsExact), option.EligibilityIsExact);
        writer.WriteString(nameof(option.FollowUpChoiceId), option.FollowUpChoiceId);
        writer.WriteString(nameof(option.FollowUpChoiceLabel), option.FollowUpChoiceLabel);
        writer.WriteBoolean(nameof(option.IsFreeOrGranted), option.IsFreeOrGranted);
        writer.WriteBoolean(nameof(option.IsMetagenic), option.IsMetagenic);
        writer.WriteBoolean(nameof(option.IsSelectable), option.IsSelectable);
        writer.WriteNumber(nameof(option.KarmaCost), option.KarmaCost);
        writer.WriteNumber(nameof(option.MaximumSelections), option.MaximumSelections);
        writer.WriteString(nameof(option.Name), option.Name);
        writer.WriteString(nameof(option.OptionDigest), digest);
        writer.WriteString(nameof(option.OptionId), option.OptionId);
        if (option.OwnedPrerequisite is not null)
            WriteProperty(writer, nameof(option.OwnedPrerequisite), option.OwnedPrerequisite);
        writer.WriteNumber(nameof(option.Rating), option.Rating);
        if (option.ResolvedArmCount is int arms)
            writer.WriteNumber(nameof(option.ResolvedArmCount), arms);
        writer.WriteString(nameof(option.SelectionKey), option.SelectionKey);
        writer.WritePropertyName(nameof(option.SourceAnchorIds));
        if (option.SourceAnchorIds is null) writer.WriteNullValue();
        else
        {
            writer.WriteStartArray();
            foreach (string anchor in option.SourceAnchorIds) writer.WriteStringValue(anchor);
            writer.WriteEndArray();
        }
        if (option.SourceExecutionSchema is not null)
            writer.WriteString(nameof(option.SourceExecutionSchema), option.SourceExecutionSchema);
        writer.WriteString(nameof(option.SourceId), option.SourceId);
        writer.WriteString(nameof(option.SourceNodeDigest), option.SourceNodeDigest);
        writer.WriteString(nameof(option.SourceNodeXml), option.SourceNodeXml);
        writer.WriteNumber(nameof(option.Type), (int)option.Type);
        writer.WriteEndObject();
    }

    public static string Compute<T>(T value)
    {
        using JsonDocument document = JsonSerializer.SerializeToDocument(value);
        using var buffer = new CreationDigestBufferWriter();
        using (var writer = new Utf8JsonWriter(buffer))
            WriteCanonical(document.RootElement, writer);
        return Prefix + buffer.GetDigest();
    }

    public static string ComputeUtf8(string value) => Prefix + Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(value ?? string.Empty)));

    public static bool IsCanonical(string? value) => value is { Length: 71 }
        && value.StartsWith(Prefix, StringComparison.Ordinal)
        && value.AsSpan(Prefix.Length).ToArray().All(static character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static bool IsCanonicalAuxiliaryStateDigest(string? value) =>
        value is { Length: 64 }
        && value.All(static character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static bool EqualsFixedTime(string? left, string? right)
    {
        byte[] leftBytes = Encoding.UTF8.GetBytes(left ?? string.Empty);
        byte[] rightBytes = Encoding.UTF8.GetBytes(right ?? string.Empty);
        return leftBytes.Length == rightBytes.Length
               && CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static void WriteCanonical(JsonElement element, Utf8JsonWriter writer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (JsonProperty property in element.EnumerateObject()
                             .OrderBy(static property => property.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(property.Value, writer);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement item in element.EnumerateArray())
                    WriteCanonical(item, writer);
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
            case JsonValueKind.Number:
                element.WriteTo(writer);
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                writer.WriteNullValue();
                break;
            default:
                throw new InvalidOperationException("Unsupported Qualities canonical JSON value kind.");
        }
    }
}
