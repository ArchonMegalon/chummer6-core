using Chummer.Contracts.Characters;

namespace Chummer.Contracts.Session;

/// <summary>Frozen, source-admitted AI condition authority. Biological tracks confer no AI authority.</summary>
public sealed record SessionPlayAiConditionAuthority(string OwnerId, CharacterVersionReference Version,
    string SourceDigest, string EnvironmentDigest, string DerivedDigest, CharacterSheetAiConditionValues Initial);

public enum SessionPlayAiConditionTarget { Core, HomeMatrix }

/// <summary>Damage in the durable run overlay; not a canonical character checkpoint.</summary>
public sealed record SessionPlayAiConditionProjection(string InitialDigest, string Revision,
    CharacterSheetAiConditionValues Current);

/// <summary>Record an already resolved positive damage result, below terminal capacity.
/// This is neither a resistance test nor a healing, reboot, migration or destruction rule.</summary>
public sealed record SessionPlayAiDamageCommand(string InitialDigest, string ExpectedRevision, string Cursor,
    string TableActionId, SessionPlayAiConditionTarget Target, Guid? HomeInstanceId,
    int Boxes, string Evidence, bool ExplicitlyApplyOwned)
{
    public const string EventType = "ai.condition.damage.10904";
}
