using System.Text.Json;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Application.Session;

/// <summary>Uses the existing ordered session journal and source authority. No biological aliases.</summary>
public static class SessionPlayAiCondition10904
{
    private const string Core = "ai10904.core", Home = "ai10904.home";

    public static void Seed(SessionPlayAuthority authority, IDictionary<string, int> values)
    {
        if (authority.AiCondition10904 is not { } a) return;
        Require(!authority.StandardWoundRules && authority.InitialCondition5412 is null
            && authority.Derived.Condition is null && authority.Derived.AiCondition == a.Initial
            && authority.Derived.UnavailableReason is null
            && a.OwnerId == authority.Binding.OwnerId && a.Version == authority.Binding.Version
            && a.SourceDigest == authority.Binding.SourceDigest
            && a.DerivedDigest == authority.Derived.AuthorityDigest
            && !string.IsNullOrWhiteSpace(a.EnvironmentDigest)
            && a.Initial.Core.Maximum > 0 && a.Initial.Core.Filled >= 0
            && a.Initial.WoundThreshold > 0, "ai-condition-authority-unavailable");
        values.Add(Core, a.Initial.Core.Filled);
        if (a.Initial.HomeMatrix is { } h)
        {
            Require(h.OwnerId != Guid.Empty && h.SourceId != Guid.Empty
                && !string.IsNullOrWhiteSpace(h.SourceDigest) && h.Condition.Maximum > 0
                && h.Condition.Filled >= 0, "ai-home-authority-unavailable");
            values.Add(Home, h.Condition.Filled);
        }
    }

    public static SessionPlayAiConditionProjection? Project(SessionPlayAuthority authority, IDictionary<string, int> values)
    {
        if (authority.AiCondition10904 is not { } a) return null;
        var current = a.Initial with
        {
            Core = a.Initial.Core with { Filled = values[Core] },
            HomeMatrix = a.Initial.HomeMatrix is { } h
                ? h with { Condition = h.Condition with { Filled = values[Home] } } : null,
            WoundModifier = a.Initial.IgnoreCoreWounds ? 0 : checked(Math.Min(0,
                a.Initial.CoreThresholdOffset - Math.Min(values[Core], a.Initial.Core.Maximum)) / a.Initial.WoundThreshold)
        };
        return new(Digest(a), Digest(current), current);
    }

    public static CharacterSheetAiConditionValues Preview(SessionPlayAiConditionProjection before, SessionPlayAiDamageCommand c)
    {
        Conflict(c.InitialDigest == before.InitialDigest && c.ExpectedRevision == before.Revision,
            "ai-condition-review-changed");
        Require(c.ExplicitlyApplyOwned && Guid.TryParseExact(c.TableActionId, "D", out var id) && id != Guid.Empty
            && c.Boxes > 0 && c.Boxes <= 100 && !string.IsNullOrWhiteSpace(c.Evidence)
            && c.Evidence.Length <= 512, "ai-damage-receipt-required");
        var current = before.Current;
        CharacterSheetAiConditionTrack track;
        switch (c.Target)
        {
            case SessionPlayAiConditionTarget.Core:
                Require(c.HomeInstanceId is null, "ai-core-target-mismatch");
                track = current.Core;
                break;
            case SessionPlayAiConditionTarget.HomeMatrix:
                Require(current.HomeMatrix is { } h && c.HomeInstanceId == h.OwnerId,
                    "ai-selected-home-required");
                track = current.HomeMatrix!.Condition;
                break;
            default: throw new SessionPlayException(SessionPlayFailures.Invalid("ai-condition-target-unavailable"));
        }
        // Terminal effects, migration and restoration require further rule authority.
        // Never clamp, discard boxes, invent overflow, or reuse biological consequences.
        int filled = checked(track.Filled + c.Boxes);
        Require(filled < track.Maximum, "ai-terminal-damage-rule-unavailable");
        if (c.Target == SessionPlayAiConditionTarget.HomeMatrix)
            return current with { HomeMatrix = current.HomeMatrix! with { Condition = track with { Filled = filled } } };
        return current with
        {
            Core = track with { Filled = filled },
            WoundModifier = current.IgnoreCoreWounds ? 0
                : checked(Math.Min(0, current.CoreThresholdOffset - filled) / current.WoundThreshold)
        };
    }

    public static IReadOnlyDictionary<string, RulesetCapabilityValue> Encode(SessionPlayAiDamageCommand command)
        => new Dictionary<string, RulesetCapabilityValue>
        { ["aiCondition"] = new(RulesetCapabilityValueKinds.String, StringValue: JsonSerializer.Serialize(command, Json)) };

    public static SessionPlayAiDamageCommand Decode(SessionEventEnvelope e)
    {
        Require(e.EventType == SessionPlayAiDamageCommand.EventType && e.Payload.Count == 1
            && e.Payload.ContainsKey("aiCondition"), "ai-condition-event-shape");
        var v = e.Payload["aiCondition"];
        Require(v is not null && v.Kind == RulesetCapabilityValueKinds.String
            && v.StringValue is { Length: > 0 and <= 2048 } && v.IntegerValue is null && v.BooleanValue is null
            && v.NumberValue is null && v.DecimalValue is null && v.Items is null && v.Properties is null,
            "ai-condition-event-shape");
        SessionPlayAiDamageCommand? c;
        try { c = JsonSerializer.Deserialize<SessionPlayAiDamageCommand>(v.StringValue!, Json); }
        catch (JsonException) { throw new SessionPlayException(SessionPlayFailures.Invalid("ai-condition-event-shape")); }
        Require(c is not null && JsonSerializer.Serialize(c, Json) == v.StringValue, "ai-condition-event-shape");
        return c!;
    }

    public static void Apply(SessionPlayAuthority authority, IDictionary<string, int> values,
        SessionEventEnvelope e, IEnumerable<SessionEventEnvelope> prefix)
    {
        var c = Decode(e);
        var before = Project(authority, values);
        Require(before is not null, "ai-condition-authority-unavailable");
        Conflict(c.Cursor == Cursor(prefix), "ai-condition-cursor-changed");
        Conflict(!prefix.Where(x => x.EventType == SessionPlayAiDamageCommand.EventType)
            .Any(x => Decode(x).TableActionId == c.TableActionId), "ai-table-action-already-recorded");
        var after = Preview(before!, c);
        values[Core] = after.Core.Filled;
        if (after.HomeMatrix is { } h) values[Home] = h.Condition.Filled;
    }
}
