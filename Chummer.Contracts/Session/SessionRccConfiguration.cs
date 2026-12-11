using Chummer.Contracts.Characters;

namespace Chummer.Contracts.Session;

/// <summary>Preparation is outside initiative; it does not assert that setup costs no actions.
/// Live manual allocation uses Change Device Mode. Other live transitions remain unavailable.</summary>
public enum SessionRccConfigurationContext { Preparation, ManualAllocation }

public sealed record SessionRccConfigurationCommand(string OperationId, string DeviceId, string OverlayId,
    CharacterVersionReference BaseCharacterVersion, string ExpectedCursor, string? ExpectedConfigurationDigest,
    CharacterRccConfigurationRequest Configuration, SessionRccConfigurationContext Context);

public sealed record SessionRccActionReceipt(string EventId, string ActorId, string Action,
    string? ActionClass, int Count, string Book, string Pages);

public sealed record SessionRccConfigurationState(string OperationId, string EventId,
    CharacterRccConfigurationParent Parent, CharacterRccConfigurationSelection Selection,
    string QuoteDigest, string Digest);

/// <summary>Durable configuration and named action accounting, not shared attack or turn-budget authority.</summary>
public sealed record SessionRccConfigurationProjection(IReadOnlyList<SessionRccConfigurationState> Configurations,
    IReadOnlyList<SessionRccActionReceipt> Actions)
{
    public bool CanUseSharedPrograms { get; }
    public bool EnforcesTurnActionBudget { get; }
}
