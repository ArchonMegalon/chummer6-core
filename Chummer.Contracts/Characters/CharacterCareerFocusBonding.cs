using System.Text.Json.Serialization;
using Chummer.Contracts.Workspaces;

namespace Chummer.Contracts.Characters;

public enum CharacterCareerFocusBondingOutcome
{
    Available, Applied, Replayed, NeverApplied, NotFound, IdempotencyConflict,
    Conflict, Corrupt, Unavailable, Missing, UnknownOutcome, Canceled
}

public sealed record CharacterCareerFocusBondingRequest(
    CharacterWorkspaceId WorkspaceId, Guid OperationId, Guid GearId,
    bool Bonded, DateTime ExpenseDateLocal)
{
    // Preserve existing command/receipt JSON when no spirit choice is supplied.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SpiritType { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? WeaponId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? PowerId { get; init; }
}

public sealed record CharacterCareerFocusBondingBinding(
    string OwnerId, bool LocalSingleUser, string OwnerAuthorityInstanceId, long OwnerTransitionRevision,
    CharacterWorkspaceId WorkspaceId, long WorkspaceRevision, string LocalHistoryIncarnationId,
    string SourceDigest, string AuxiliaryStateDigest, string RuleStateDigest, string RuntimeDigest);

public sealed record CharacterCareerFocusBondingCommand(
    CharacterCareerFocusBondingRequest Request, CharacterCareerFocusBondingBinding Binding,
    bool ExplicitlyConfirmed = false, string? ExpectedPreviewDigest = null);

public sealed record CharacterCareerFocusBondingState(
    Guid GearId, Guid SourceId, Guid? FocusId, string Name, string Extra, int Force,
    bool Bonded, bool Equipped, int BondedCount, int TotalForce,
    int Magic, int? AdeptMagic, bool IgnoreRules)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? WeaponId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? PowerId { get; init; }
}

public sealed record CharacterCareerFocusBondingQuote(
    CharacterCareerFocusBondingState State, string PriceField, int ProfileMultiplier,
    decimal EffectiveMultiplier, decimal Addition, int BindingKarma,
    int KarmaCost, int KarmaBefore, int KarmaAfter, bool ChangesState,
    string SourceNodeDigest, string OwnedEffectsDigest)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CharacterCareerFocusBondingPowerEffect? PowerEffect { get; init; }
}

public sealed record CharacterCareerFocusBondingPreview(
    CharacterCareerFocusBondingCommand Command, CharacterCareerFocusBondingQuote Quote, string PreviewDigest);

public sealed record CharacterCareerFocusBondingReceipt(
    CharacterCareerFocusBondingCommand Command, CharacterCareerFocusBondingQuote? Quote,
    string CommandDigest, Guid? ExpenseId, long CommittedWorkspaceRevision,
    string CharacterPayloadDigestAfter, string PreviousReceiptDigest, string ReceiptDigest)
{
    // Missing/false remains an applied receipt. A terminal non-application has no economics.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NeverApplied { get; init; }
}

public sealed record CharacterCareerFocusBondingPreviewResult(
    CharacterCareerFocusBondingOutcome Outcome, CharacterCareerFocusBondingPreview? Preview = null,
    long? CurrentWorkspaceRevision = null, string? Error = null);

public sealed record CharacterCareerFocusBondingResult(
    CharacterCareerFocusBondingOutcome Outcome, CharacterCareerFocusBondingReceipt? Receipt = null,
    long? CurrentWorkspaceRevision = null, string? Error = null);

public sealed record CharacterCareerFocusBondingEntry(Guid GearId, string Name, int Force, bool Bonded,
    string? UnsupportedReason = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SpiritType { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? WeaponId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? PowerId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CharacterCareerFocusBondingWeapon>? Weapons { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CharacterCareerFocusBondingPower>? Powers { get; init; }
}
public sealed record CharacterCareerFocusBondingWeapon(Guid WeaponId, string Name)
{
    public override string ToString() => Name + " · " + WeaponId.ToString("N")[..8];
}

public sealed record CharacterCareerFocusBondingListResult(CharacterCareerFocusBondingOutcome Outcome,
    IReadOnlyList<CharacterCareerFocusBondingEntry>? Entries = null, long? CurrentWorkspaceRevision = null, string? Error = null);

public sealed record CharacterCareerFocusBondingPower(Guid PowerId, string Name, string Extra)
{
    public string DisplayName => Extra.Length == 0 ? Name : Name + " (" + Extra + ")";
    public override string ToString() => DisplayName;
}
public sealed record CharacterCareerFocusBondingPowerEffect(Guid PowerId, string Name,
    int CurrentRating, int ProposedRating, decimal GrantedPoints, decimal CurrentUsedPoints,
    decimal ProposedUsedPoints, string AuthorityDigest);
