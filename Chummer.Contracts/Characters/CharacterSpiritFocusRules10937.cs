namespace Chummer.Contracts.Characters;

/// <summary>Ordinary Summoning/Binding foci and the six SR5 spirit types. No category-to-type inference.</summary>
public static class CharacterSpiritFocusRules10937
{
    public static IReadOnlyList<string> SpiritTypes { get; } = Array.AsReadOnly(new[]
    {
        "Spirit of Air", "Spirit of Earth", "Spirit of Beasts",
        "Spirit of Fire", "Spirit of Man", "Spirit of Water"
    });

    public static string? Skill(string focus) => focus switch
    {
        "Summoning Focus" => "Summoning", "Binding Focus" => "Binding", _ => null
    };

    // Selection/bonding authority is independent of authority to calculate a test bonus.
    public static bool RequiresSpiritType(string focus) => focus == "Banishing Focus" || Skill(focus) is not null;

    public const string BanishingEffectUnavailable = "Banishing Focus calculations are unavailable until its numerical rule is verified. The bond and spirit type can still be saved.";

    public static bool IsSpiritType(string? value) => value is not null && SpiritTypes.Contains(value, StringComparer.Ordinal);
}

/// <summary>A conditional test pool, not a change to the general skill or Drain pool.</summary>
public sealed record CharacterSpiritFocusTest10937(Guid GearId, string Skill, string SpiritType, int Force,
    int? DicePool, int AdditionalDice, string? UnavailableReason = null)
{
    /// <summary>Session-captured signed pool before wounds/sustaining, including the one scoped
    /// focus contribution. Not an additional bonus. Null on sheet-only and historical rows:
    /// those rows do not authorize a live Play total. Display DicePool only when this is present.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? UnpenalizedDicePool { get; init; }
}
