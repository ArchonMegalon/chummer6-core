using System.Text.Json;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Application.Session;

public sealed partial class DurableSessionPlayService
{
    public SessionApiResult<SessionOverlaySnapshot> ConfirmCharacterAmmunitionUpgrade11207(
        OwnerScope owner, string characterId, SessionPatchRequest request, bool confirmed) => Guard(() =>
    {
        Require(confirmed, "explicit-confirmation-required");
        Require(request is not null && request.Events.Count == 1 &&
            request.Events[0].EventType == SessionPlayAmmunitionUpgrade11207.EventType,
            "ammunition-adoption-requires-single-event");
        var result = ApplyCharacterPatches(owner, characterId, request!);
        if (result.Failure is not null) throw new SessionPlayException(result.Failure);
        return result.Payload!;
    });
}

// No historical origin or receipt is edited. The first new custody capability is an
// explicit event, so replay before that boundary still has no weapons/ammunition.
internal static class SessionPlayAmmunitionUpgrade11207
{
    internal const string EventType = "ammunition-capabilities-adopt/v1";
    private sealed record Added(SessionPlayAmmunition Ammunition, IReadOnlyList<CharacterWeaponFireState> Weapons);
    private static readonly SessionPlayDiagnostic Diagnostic = new("ammunition-local-custody", "ammo-reload",
        "Ammunition actions change this run's loaded and reserve quantities. Confirm After Run settlement to save those exact quantities to the character before export or return sync. Attack tests do not spend ammunition; record each shot once using its separate ammunition action. No damage or ammunition effects are applied.");

    // Both emitted descriptions represent the same custody capability. Keep the
    // historical resolver's bytes intact; normalize only at explicit adoption.
    private static readonly SessionPlayDiagnostic HistoricalDiagnostic = new("ammunition-local-custody", "ammo-reload",
        "Round custody and consumption persist only in this device's play ledger/history. Character XML and PDF exports remain canonical and do not include these round changes. No damage or ammunition effects are applied.");
    private static bool IsCustodyDiagnostic(SessionPlayDiagnostic value) => value == Diagnostic || value == HistoricalDiagnostic;

    private static bool Empty(SessionPlayAuthority value) => value.Ammunition is null && value.Weapons.Count == 0
        && value.SettledOperations5712 is not { Count: > 0 }
        && !value.Diagnostics.Any(x => x.Capability == "ammo-reload" || x.Code == Diagnostic.Code);

    internal static SessionPlayAuthority AtBoundary(SessionPlayAuthority boundary, SessionPlayAuthority value)
    {
        // Only the two exact emitted custody descriptions can disappear at this boundary.
        // All other diagnostics, source/grant/owner/version bytes and derived facts bind.
        if (!Empty(boundary) || value.Ammunition is null || value.Weapons.Count == 0 ||
            value.SettledOperations5712 is { Count: > 0 } || value.Diagnostics.Count(IsCustodyDiagnostic) != 1)
            return value;
        return value with { Ammunition = null, Weapons = [], Diagnostics = value.Diagnostics.Where(x => !IsCustodyDiagnostic(x)).ToArray() };
    }

    internal static SessionPlayAuthority AtCapabilities(SessionPlayOrigin origin, SessionPlayAuthority value,
        SessionPlayAuthority current, IEnumerable<SessionEventEnvelope> prefix)
    {
        if (!prefix.Any(e => e.EventType == EventType)) return AtBoundary(origin.Authority, value);
        return value with { Ammunition = current.Ammunition, Weapons = current.Weapons,
            Diagnostics = value.Diagnostics.Where(x => !IsCustodyDiagnostic(x)).Concat(current.Diagnostics.Where(IsCustodyDiagnostic).Select(_ => Diagnostic)).ToArray() };
    }

    private static SessionPlayAuthority Prefix(SessionPlayOrigin origin, IReadOnlyList<SessionEventEnvelope> prefix,
        SessionPlayCapabilityHistory7494? continuation)
    {
        if (continuation is not null) return continuation.At(origin, prefix);
        var prior = origin.Authority;
        for (int i = 0; i < prefix.Count; i++)
        {
            var e = prefix[i]; var before = prefix.Take(i);
            prior = e.EventType switch
            {
                SessionPlayEventTypes.MagicCapabilitiesAdopt => SessionPlayMagicUpgrade5311.Replay(prior, e, before),
                SessionPlayEventTypes.IndirectCastingAdopt => SessionPlayIndirectUpgrade5338.Replay(prior, e, before),
                SessionPlayEventTypes.InitiativeCapabilitiesAdopt => SessionPlayInitiativeUpgrade5110.Replay(prior, e, before),
                EventType => Replay(prior, e, before),
                _ => prior
            };
        }
        return prior;
    }

    private static SessionPlayAuthority Add(SessionPlayAuthority prior, Added added)
    {
        Require(Empty(prior) && added.Ammunition is not null && added.Weapons is { Count: > 0 },
            "ammunition-adoption-unavailable");
        SessionPlayAmmunitionReducer.Validate(added.Ammunition!, added.Weapons!.ToDictionary(w => w.Identity.WeaponId.ToString("D"), StringComparer.Ordinal));
        return SessionPlayMagicUpgrade5311.Rebind(prior with { Ammunition = added.Ammunition,
            Weapons = added.Weapons, Diagnostics = prior.Diagnostics.Append(Diagnostic).ToArray() });
    }

    internal static SessionPlayAmmunitionUpgradeOffer11207? Offer(SessionPlayOrigin origin, SessionPlayAuthority current,
        SessionOverlaySnapshot before, SessionPlayCapabilityHistory7494? continuation = null)
    {
        if (!Empty(origin.Authority) || before.Play is not { Ammunition: null } play ||
            play.History.Any(e => e.EventType == EventType) || current.Ammunition is null || current.Weapons.Count == 0 ||
            current.Diagnostics.Count(IsCustodyDiagnostic) != 1 || current.SettledOperations5712 is { Count: > 0 }) return null;
        var added = new Added(current.Ammunition, current.Weapons);
        var next = Add(Prefix(origin, play.History, continuation), added);
        string json = JsonSerializer.Serialize(added, Json);
        var chunks = Enumerable.Range(0, (json.Length + 1023) / 1024)
            .Select(i => Text(json.Substring(i * 1024, Math.Min(1024, json.Length - i * 1024)))).ToArray();
        var payload = new Dictionary<string, RulesetCapabilityValue>(StringComparer.Ordinal)
        {
            ["authority"] = Text(next.Binding.AuthorityDigest), ["cursor"] = Text(play.ReplicaCursor),
            ["capabilities"] = new(RulesetCapabilityValueKinds.List, Items: chunks)
        };
        if (chunks.Length > 64 || JsonSerializer.SerializeToUtf8Bytes(payload, Json).Length >
            Math.Min(SessionPlayLimits.MaxRequestBytes - 4096, 60000)) return null;
        return new(added.Ammunition, added.Weapons, payload);
    }

    internal static void ValidateNew(SessionPlayOrigin origin, SessionPlayAuthority current, SessionOverlaySnapshot before,
        SessionEventEnvelope e, int count, SessionPlayCapabilityHistory7494? continuation)
    {
        Require(count == 1, "ammunition-adoption-requires-single-event");
        var offer = Offer(origin, current, before, continuation);
        Conflict(offer is not null, "ammunition-adoption-unavailable");
        Conflict(Digest(e.Payload.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray()) ==
            Digest(offer!.Payload.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray()), "ammunition-adoption-review-changed");
    }

    internal static void ValidateCurrent(SessionPlayOrigin origin, SessionPlayAuthority current,
        IReadOnlyList<SessionEventEnvelope> history, SessionPlayCapabilityHistory7494? continuation)
    {
        var adoption = history.SingleOrDefault(e => e.EventType == EventType);
        if (adoption is null) return;
        Conflict(current.Ammunition is not null, "ammunition-capability-authority-changed");
        var prefix = history.TakeWhile(e => e.EventId != adoption.EventId).ToArray();
        var source = continuation?.SourceAt(current, prefix.Length) ?? current;
        Conflict(source.Ammunition is not null, "ammunition-capability-authority-changed");
        var next = Add(Prefix(origin, prefix, continuation), new(source.Ammunition!, source.Weapons));
        Conflict(next.Binding.AuthorityDigest == adoption.Payload["authority"].StringValue,
            "ammunition-capability-authority-changed");
    }

    internal static SessionPlayAuthority Replay(SessionPlayAuthority prior, SessionEventEnvelope e, IEnumerable<SessionEventEnvelope> prefix)
    {
        Require(e.Payload.Count == 3 && e.Payload.ContainsKey("authority") && e.Payload.ContainsKey("cursor") &&
            e.Payload.TryGetValue("capabilities", out var c) && c.Kind == RulesetCapabilityValueKinds.List &&
            c.Items is { Count: > 0 and <= 64 }, "ammunition-adoption-invalid");
        Conflict(e.Payload["cursor"].StringValue == Cursor(prefix), "ammunition-adoption-cursor-changed");
        var items = e.Payload["capabilities"].Items!;
        Require(items.All(i => i.Kind == RulesetCapabilityValueKinds.String && i.StringValue is { Length: > 0 and <= 1024 }),
            "ammunition-adoption-invalid");
        var added = JsonSerializer.Deserialize<Added>(string.Concat(items.Select(i => i.StringValue)), Json);
        Require(added is not null, "ammunition-adoption-invalid");
        var next = Add(prior, added!);
        Conflict(next.Binding.AuthorityDigest == e.Payload["authority"].StringValue, "ammunition-adoption-authority-invalid");
        return next;
    }
    private static RulesetCapabilityValue Text(string value) => new(RulesetCapabilityValueKinds.String, StringValue: value);
}
