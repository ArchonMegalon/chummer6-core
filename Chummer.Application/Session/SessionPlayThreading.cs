using Chummer.Application.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Application.Session;

internal static class SessionPlayThreading
{
    internal static SessionPlayThreadingAuthority? Capture(CharacterComplexFormThreadingCatalog catalog,
        SessionPlayBinding binding, string custody)
    {
        if (!catalog.IsApplicable) return null;
        var choices = catalog.Choices.Select(c => new SessionPlayThreadingChoice(
            Digest(new { binding, custody, c }), c.OwnerId, c.SourceId, c.Name, c.SourceBook, c.SourcePage,
            c.SourceDigest, c.Resonance, c.ThreadingPool, c.FadingResistancePool, c.FadingExpression)).ToArray();
        var result = new SessionPlayThreadingAuthority("", choices, catalog.Blockers);
        return result with { Digest = Digest(result) };
    }

    internal static SessionPlayThreadingOutcome Apply(SessionPlayAuthority authority,
        IReadOnlyList<SessionPlayMechanicalEffect>? sustained, IReadOnlyDictionary<string, int> values,
        SessionEventEnvelope e, IEnumerable<SessionEventEnvelope> prior)
    {
        Require(authority.StandardWoundRules && authority.ThreadingAuthority is not null,
            "threading-authority-unavailable");
        var source = authority.ThreadingAuthority!;
        Conflict(source.Digest == Digest(source with { Digest = "" }), "threading-authority-invalid");
        string[] keys = ["authority", "cursor", "capability", "level", "rolls", "ordinary"];
        Require(e.EventType == SessionPlayEventTypes.ComplexFormThread && e.Payload.Count == keys.Length
            && keys.All(e.Payload.ContainsKey), "threading-payload-shape");
        Conflict(Text(e.Payload["authority"]) == source.Digest && Text(e.Payload["cursor"]) == Cursor(prior),
            "threading-review-changed");
        var choices = source.Choices.Where(c => c.CapabilityId == Text(e.Payload["capability"])).ToArray();
        Require(choices.Length == 1, "threading-form-unavailable");
        var choice = choices[0];
        Require(e.Payload["ordinary"] == new RulesetCapabilityValue(RulesetCapabilityValueKinds.Boolean, BooleanValue: true),
            "threading-ordinary-no-glitch-declaration-required");
        var condition = Condition(authority, values);
        Require(condition is not null && condition.PhysicalDamage < condition.Rules.PhysicalMaximum
            && condition.StunDamage < condition.Rules.StunMaximum, "threading-current-condition-unsupported");
        int pool = Math.Max(0, checked(choice.ThreadingPool + condition!.Rules.WoundModifier));
        Require(sustained is null || !sustained.Any(e => e.Active), "threading-sustaining-unsupported");
        var c = new CharacterComplexFormThreadingChoice(choice.FormId, choice.SourceId, choice.DisplayName,
            choice.SourceDigest, choice.SourceBook, choice.SourcePage, choice.Resonance, pool,
            choice.FadingResistancePool, choice.FadingExpression);
        Require(CharacterComplexFormThreadingRules.TryPrepare(c, Integer(e.Payload["level"]), true, out var setup),
            "threading-level-or-source-unsupported");
        var rolls = e.Payload["rolls"];
        Require(rolls.Kind == RulesetCapabilityValueKinds.List && rolls.Items?.Count == 4
            && rolls.StringValue is null && rolls.IntegerValue is null && rolls.BooleanValue is null
            && rolls.DecimalValue is null && rolls.NumberValue is null && rolls.Properties is null, "threading-roll-shape");
        int opposition = Integer(rolls.Items![0]), hits = Integer(rolls.Items[1]),
            opposed = Integer(rolls.Items[2]), resisted = Integer(rolls.Items[3]);
        Require(opposition is >= 0 and <= 200 && hits >= 0 && hits <= setup!.Pool
            && opposed >= 0 && opposed <= opposition && resisted >= 0 && resisted <= setup!.FadingResistancePool,
            "threading-hits-outside-pool");
        // Ordinary TechnomancerForm: SR5 251–253. Limit the Threading test before
        // comparing its hits with Resonance; opposed net hits determine the table effect only.
        int limited = Math.Min(hits, setup!.Limit), net = Math.Max(0, limited - opposed);
        int boxes = Math.Max(0, setup.FadingValue - resisted);
        string fadingTrack = limited > choice.Resonance ? "physical" : "stun";
        int before = values[fadingTrack], after = checked(before + boxes);
        Require(after <= authority.Trackers.Single(t => t.TrackerId == fadingTrack).MaximumValue,
            "threading-fading-overflow-unavailable");
        return new(e.EventId, choice.FormId, choice.DisplayName, setup.Level, choice.Resonance, setup.Pool,
            hits, limited, opposition, opposed, net, net, setup.FadingValue, setup.FadingResistancePool,
            resisted, fadingTrack, boxes, before, after);
    }

    internal static SessionPlayThreadingCondition? Condition(SessionPlayAuthority authority,
        IReadOnlyDictionary<string, int> values)
    {
        if (!authority.StandardWoundRules || authority.Derived.Condition is not { } rules
            || rules.WoundThreshold <= 0
            || !values.TryGetValue("physical", out int physical) || !values.TryGetValue("stun", out int stun)
            || physical < 0 || physical > rules.PhysicalMaximum || stun < 0 || stun > rules.StunMaximum
            || authority.Trackers.Count(t => t.TrackerId == "physical" && t.MaximumValue == rules.PhysicalMaximum) != 1
            || authority.Trackers.Count(t => t.TrackerId == "stun" && t.MaximumValue == rules.StunMaximum) != 1)
            return null;
        // Same retained threshold/offset/ignore rules as recovery and other live Play actions.
        // Fading resistance is damage resistance; its source pool receives no wound penalty.
        return new(physical, stun, rules.WithDamage(physical, stun));
    }

    private static string Text(RulesetCapabilityValue v)
    {
        Require(v.Kind == RulesetCapabilityValueKinds.String && v.StringValue is not null && v.IntegerValue is null
            && v.BooleanValue is null && v.NumberValue is null && v.DecimalValue is null && v.Items is null && v.Properties is null,
            "threading-string-required");
        return v.StringValue!;
    }
    private static int Integer(RulesetCapabilityValue v)
    {
        Require(v.Kind == RulesetCapabilityValueKinds.Integer && v.IntegerValue is not null && v.StringValue is null
            && v.BooleanValue is null && v.NumberValue is null && v.DecimalValue is null && v.Items is null && v.Properties is null,
            "threading-integer-required");
        return checked((int)v.IntegerValue!.Value);
    }
}
