using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using Chummer.Contracts.Trackers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class SessionPlayInitiativeLifecycleTests
{
    private static SessionPlayOrigin Origin(string edition = "sr5") => new("overlay", new(
        new("owner", new("runner", "1", edition, "runtime"), "source", "authority"),
        [new("physical", TrackerCategories.Condition, "Physical", 0, 0, 10, []),
         new("stun", TrackerCategories.Condition, "Stun", 0, 0, 10, [])],
        new CharacterSheetDerivedSection([], [], new(8, 1, 1, 4, 4, 0, 0, 0, 0, true, "Physical", "Physical"),
            6, 4, 4, 4, 6m, null), true, [], []), DateTimeOffset.UnixEpoch);

    private static SessionEventEnvelope Event(SessionPlayOrigin origin, int sequence, string type,
        IReadOnlyDictionary<string, RulesetCapabilityValue> payload) => new(
        "event-" + sequence, origin.OverlayId, origin.Authority.Binding.Version, "device", "owner",
        sequence, type, payload, DateTimeOffset.UnixEpoch.AddSeconds(sequence),
        ParentEventId: sequence == 1 ? null : "event-" + (sequence - 1));

    private static Dictionary<string, RulesetCapabilityValue> End(bool confirmed = true) => new()
        { ["gmEndedEncounter"] = new(RulesetCapabilityValueKinds.Boolean, BooleanValue: confirmed) };

    private static SessionEventEnvelope Roll(SessionPlayOrigin origin, int sequence) => Event(origin, sequence,
        SessionPlayEventTypes.InitiativeRoll, new Dictionary<string, RulesetCapabilityValue>
        { ["dice"] = new(RulesetCapabilityValueKinds.List, Items: [new(RulesetCapabilityValueKinds.Integer, IntegerValue: 1)]) });

    [TestMethod]
    public void Zero_stays_active_until_explicit_end_and_a_new_roll_reenters()
    {
        var origin = Origin();
        Assert.IsNull(SessionPlayReducer.Replay(origin, [], "initial").Play!.InitiativeScore);
        var roll = Roll(origin, 1); // No mode: an old physical-only saved event.
        var rolled = SessionPlayReducer.Replay(origin, [roll], "rolled");
        Assert.AreEqual(9, rolled.Play!.InitiativeScore);
        var pass = Event(origin, 2, SessionPlayEventTypes.InitiativePass, new Dictionary<string, RulesetCapabilityValue>());
        var zero = SessionPlayReducer.Replay(origin, [roll, pass], "zero");
        Assert.AreEqual(0, zero.Play!.InitiativeScore);
        var end = Event(origin, 3, SessionPlayEventTypes.InitiativeEnd, End());
        var ended = SessionPlayReducer.Replay(origin, [roll, pass, end], "ended");
        Assert.IsNull(ended.Play!.InitiativeScore);
        Assert.IsNull(ended.Play.InitiativeMode);
        Assert.AreEqual(JsonSerializer.Serialize(new[] { roll, pass }), JsonSerializer.Serialize(ended.Play.History.Take(2)));
        Assert.AreEqual(JsonSerializer.Serialize(zero.Trackers), JsonSerializer.Serialize(ended.Trackers));
        Assert.AreEqual(JsonSerializer.Serialize(rolled), JsonSerializer.Serialize(SessionPlayReducer.Replay(origin, [roll], "rolled")));
        var serialized = JsonSerializer.Serialize(ended.Play.History);
        var reopened = SessionPlayReducer.Replay(origin, JsonSerializer.Deserialize<SessionEventEnvelope[]>(serialized)!, "ended");
        Assert.AreEqual(JsonSerializer.Serialize(ended), JsonSerializer.Serialize(reopened));
        Assert.AreEqual(9, SessionPlayReducer.Replay(origin, [roll, pass, end, Roll(origin, 4)], "next").Play!.InitiativeScore);
    }

    [TestMethod]
    public void End_requires_active_sr5_owner_bound_ordered_explicit_confirmation()
    {
        var origin = Origin();
        var roll = Roll(origin, 1);
        var end = Event(origin, 2, SessionPlayEventTypes.InitiativeEnd, End());
        Assert.IsNull(SessionPlayReducer.Replay(origin, [roll, end], "end-positive-score").Play!.InitiativeScore);
        void Reject(params SessionEventEnvelope[] events) => Assert.ThrowsExactly<SessionPlayException>(
            () => SessionPlayReducer.Replay(origin, events, "invalid"));
        Reject(Event(origin, 1, SessionPlayEventTypes.InitiativeEnd, End()));
        Reject(roll, end with { Payload = End(false) });
        Reject(roll, end with { ActorId = "other-owner" });
        Reject(roll, end with { ParentEventId = null });
        Reject(roll, end, Event(origin, 3, SessionPlayEventTypes.InitiativeEnd, End()));
        Reject(roll, end, Event(origin, 3, SessionPlayEventTypes.InitiativePass, new Dictionary<string, RulesetCapabilityValue>()));
        var sr6 = Origin("sr6");
        Assert.ThrowsExactly<SessionPlayException>(() => SessionPlayReducer.Replay(sr6,
            [Roll(sr6, 1), Event(sr6, 2, SessionPlayEventTypes.InitiativeEnd, End())], "sr6"));
    }
}
