namespace Chummer.Contracts.Characters;

/// <summary>
/// Read-only observations of the native SR6 passive/derived projection. These
/// saved values are not authenticated rule, payment, cost or mutation authority.
/// Null means absent, malformed or ambiguous; no legacy calculation fills gaps.
/// </summary>
public sealed record Sr6SheetDerivedSection(
    IReadOnlyList<Sr6SheetPassiveAttributeValue> Attributes,
    int? PhysicalMonitor,
    int? StunMonitor,
    int? OverflowCapacity,
    int? InitiativeBase,
    int? InitiativeDice,
    int? UnarmoredDefenseRating,
    int? DefenseDicePool,
    int? UnarmedAttackRating,
    string? UnavailableReason)
{
    public const string Semantics = "chummer.sr6.persisted-sheet-derived/v1";

    /// <summary>Persisted filled boxes, separate from monitor capacities.
    /// Missing or invalid counters remain unknown rather than implying no injury.</summary>
    public int? PhysicalDamage { get; init; }
    public int? StunDamage { get; init; }
    public int? OverflowDamage { get; init; }

    /// <summary>Persisted session points, separate from the natural Edge attribute.
    /// Null does not imply a session has started or that points equal the attribute.</summary>
    public int? AvailableEdge { get; init; }

    public static Sr6SheetDerivedSection Unavailable(string reason)
        => new([], null, null, null, null, null, null, null, null, reason);
}

/// <summary>Natural rating, permanent bonus and effective rating stay distinct.
/// An effective rating is displayed only when the saved components agree.</summary>
public sealed record Sr6SheetPassiveAttributeValue(
    string AttributeId, int? NaturalRating, int? PermanentBonus, int? EffectiveRating);
