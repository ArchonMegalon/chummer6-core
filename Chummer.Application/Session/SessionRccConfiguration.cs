using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Application.Session;

internal sealed record SessionRccAppliedRecord(SessionRccConfigurationCommand Command,
    CharacterCareerGearEquipmentCatalog Catalog, SessionRccActionReceipt Action);

internal static class SessionRccConfiguration
{
    internal const string EventType = "rcc.configuration.apply";
    internal const int MaxCharacters = 60000;

    internal static SessionRccConfigurationCommand Freeze(SessionRccConfigurationCommand command)
    {
        Require(command is not null && command.Configuration?.ExpectedParent is not null
            && command.Configuration.Selection is not null && command.BaseCharacterVersion is not null,
            "rcc-complete-request-required");
        var s = command!.Configuration.Selection;
        Require(s.ConnectedDroneIds is { Count: <= 300 } && s.RunningAutosofts is { Count: <= 100 }
            && s.LocalProgramIds is { Count: <= 100 } && s.RunningAutosofts.All(p => p is not null), "rcc-complete-rosters-required");
        Identity(command.OperationId, "operation-id-required"); Identity(command.DeviceId, "device-id-required");
        Require(Enum.IsDefined(command.Context), "rcc-context-required");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(command, Json);
        Require(bytes.Length <= SessionPlayLimits.MaxRequestBytes, "request-capacity-reached");
        var copy = JsonSerializer.Deserialize<SessionRccConfigurationCommand>(bytes, Json)!;
        s = copy.Configuration.Selection;
        return copy with { Configuration = copy.Configuration with { Selection = s with {
            ConnectedDroneIds = s.ConnectedDroneIds.Order().ToArray(),
            RunningAutosofts = s.RunningAutosofts.OrderBy(p => p.ProgramId).ToArray(),
            LocalProgramIds = s.LocalProgramIds.Order().ToArray() } } };
    }

    internal static SessionRccAppliedRecord Decode(SessionEventEnvelope e)
    {
        Require(e.EventType == EventType && e.Payload.Count == 1 && e.Payload.TryGetValue("rcc", out var value)
            && value.Kind == "string" && value.StringValue is { Length: > 0 and <= MaxCharacters }
            && value.Items is null && value.Properties is null, "rcc-event-invalid");
        return JsonSerializer.Deserialize<SessionRccAppliedRecord>(e.Payload["rcc"].StringValue!, Json)
            ?? throw new SessionPlayException(SessionPlayFailures.Invalid("rcc-event-invalid"));
    }

    internal static (SessionRccConfigurationState State, SessionRccActionReceipt Action) Validate(
        SessionRccConfigurationCommand command, CharacterCareerGearEquipmentCatalog catalog,
        IReadOnlyList<SessionRccConfigurationState> states, string eventId, string actorId)
    {
        command = Freeze(command);
        Conflict(catalog.Binding.OwnerId == actorId && catalog.Binding.WorkspaceId.Value == command.BaseCharacterVersion.CharacterId,
            "rcc-owner-workspace-mismatch");
        var review = CharacterRccConfigurationQuery.Review(command.BaseCharacterVersion.RulesetId, catalog, command.Configuration);
        Require(review.CanConfigure, "rcc-" + (review.Conflicts.FirstOrDefault()?.Code ?? "configuration-unavailable"));
        var s = command.Configuration.Selection;
        var old = states.SingleOrDefault(c => c.Selection.ConsoleId == s.ConsoleId);
        Conflict(command.ExpectedConfigurationDigest == old?.Digest, "rcc-configuration-changed");
        Conflict(states.Where(c => c.Selection.ConsoleId != s.ConsoleId)
            .All(c => !c.Selection.ConnectedDroneIds.Intersect(s.ConnectedDroneIds).Any()), "rcc-drone-already-connected");
        Conflict(old is null || Digest(old.Selection) != Digest(s), "rcc-configuration-unchanged");
        SessionRccActionReceipt action;
        if (command.Context == SessionRccConfigurationContext.Preparation)
            action = new(eventId, actorId, "Preparation outside initiative; setup actions resolved outside this ledger", null, 0, "SR5", "267,269-270");
        else
        {
            Require(old is not null, "rcc-live-configuration-required");
            // Live connection/program changes need their own resolved action policy. Never invent a bundle cost.
            Require(Digest(old!.Selection with { Sharing = s.Sharing, NoiseReduction = s.NoiseReduction }) == Digest(s),
                "rcc-live-roster-action-unavailable");
            action = new(eventId, actorId, "Change Device Mode", "Simple", 1, "SR5", "164,267");
        }
        var state = new SessionRccConfigurationState(command.OperationId, eventId, review.Parent, s, review.QuoteDigest!, "");
        return (state with { Digest = Digest(state) }, action);
    }

    internal static void Replay(List<SessionRccConfigurationState> states, List<SessionRccActionReceipt> actions,
        SessionEventEnvelope e)
    {
        var record = Decode(e);
        Conflict(record.Command.OverlayId == e.OverlayId && record.Command.BaseCharacterVersion == e.BaseCharacterVersion,
            "rcc-event-parent-mismatch");
        var result = Validate(record.Command, record.Catalog, states, e.EventId, e.ActorId);
        Conflict(Digest(result.Action) == Digest(record.Action), "rcc-action-receipt-mismatch");
        states.RemoveAll(c => c.Selection.ConsoleId == result.State.Selection.ConsoleId);
        states.Add(result.State); actions.Add(result.Action);
    }
}
