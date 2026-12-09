using Chummer.Contracts.Workspaces;

namespace Chummer.Contracts.Characters;

// This is the native sustained-object registration operation for a resolved
// spell, not spellcasting, drain settlement or a spell-specific effect evaluator.
public sealed record CharacterSustainedSpellOption(Guid SpellId, Guid SourceId,
    string DisplayName, string SourceBook, string SourcePage);

public sealed record CharacterSustainedSpellPreparationState(
    IReadOnlyList<CharacterSustainedSpellOption> Options,
    IReadOnlyList<CharacterSustainedObjectState> Objects,
    int PenalizedObjectCount, int DicePoolPenalty)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CanQuicken { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int QuickeningMaximumForce { get; init; }
}

public sealed record CharacterSustainedSpellPreparationRequest(Guid SpellId, int Force, int NetHits)
{
    // A separate decision about an existing occurrence; zero preserves the original
    // registration command and its JSON receipt digest. No implicit Karma spend.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int QuickeningKarma { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int? ExistingOccurrence { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public DateTime? QuickeningExpenseDateLocal { get; init; }
}

public sealed record CharacterSustainedSpellPreparationBinding(string OwnerId, bool TrustedLocalOwner,
    CharacterWorkspaceId WorkspaceId, long ContentRevision, long SavedRevision,
    string SourceDigest, string AuxiliaryDigest, string EnvironmentDigest);

public sealed record CharacterSustainedSpellPreparationReview(
    CharacterSustainedSpellPreparationBinding Binding,
    CharacterSustainedSpellPreparationRequest Request,
    CharacterSustainedObjectIdentity AddedIdentity, string DisplayName,
    int DicePoolPenaltyBefore, int DicePoolPenaltyAfter,
    string SheetAuthorityBefore, string SheetAuthorityAfter)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int? KarmaBefore { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int? KarmaAfter { get; init; }
}
