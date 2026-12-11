using System.Text.Json;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Application.Session;

public sealed partial class DurableSessionPlayService
{
    public SessionApiResult<SessionPlayOperationResult> ApplyRccConfiguration(OwnerScope owner, string characterId,
        SessionRccConfigurationCommand request, ISessionRccConfigurationSource source) => Guard(() =>
    {
        var command = SessionRccConfiguration.Freeze(request);
        return store.Execute(owner, characterId, tx =>
        {
            var operations = tx.ReadOperations();
            var original = operations.SingleOrDefault(o => o.Intent.OperationId == command.OperationId);
            if (original is not null)
            {
                Conflict(original.Intent.Events.Count == 1 && original.Intent.Events[0].EventType == SessionRccConfiguration.EventType,
                    "operation-identity-already-used");
                Conflict(Digest(SessionRccConfiguration.Decode(original.Intent.Events[0]).Command) == Digest(command), "operation-payload-mismatch");
                if (original.Result is not null) return original.Result;
            }
            Conflict(operations.All(o => o.Result is not null || o == original), "pending-operation-requires-recovery");
            Conflict(tx.ReadConditionTransfers().All(t => t.Intent.Review.OperationId != command.OperationId), "operation-identity-already-used");
            try
            {
            return source.WithCurrent(owner, characterId, (current, fullCatalog, validate) =>
            {
                ValidateAuthority(current, owner, characterId);
                var origin = tx.ReadOrigin();
                Conflict(origin is not null, "journal-origin-missing");
                Conflict(MatchesOrigin5082(origin!.Authority, current), "canonical-base-or-runtime-changed");
                Conflict(command.OverlayId == origin.OverlayId && command.BaseCharacterVersion == current.Binding.Version,
                    "operation-base-runtime-edition-mismatch");
                var history = History(operations);
                var before = Replay(tx, origin, history, operations.LastOrDefault(o => o.Result?.Snapshot is not null)?.Intent.OperationId ?? "");
                CheckReplay(tx, operations, before);
                SessionPlayMagicUpgrade5311.ValidateCurrent(origin, current, history, CapabilityHistory7494(tx));
                Conflict(command.ExpectedCursor == before.Play!.ReplicaCursor, "replica-cursor-divergence");
                Require(command.Context != SessionRccConfigurationContext.Preparation || before.Play.InitiativeScore is null,
                    "rcc-preparation-during-initiative");
                // Preserve just the source authority this operation consumes. No purchase or authoring payload is stored.
                var catalog = new CharacterCareerGearEquipmentCatalog(fullCatalog.Binding, [])
                    { Autosofts = fullCatalog.Autosofts, AutosoftError = fullCatalog.AutosoftError };
                var eventId = "rcc-" + Digest(command.OperationId)[..32];
                var validated = SessionRccConfiguration.Validate(command, catalog, before.Play.RccConfiguration?.Configurations ?? [], eventId, owner.NormalizedValue);
                var record = new SessionRccAppliedRecord(command, catalog, validated.Action);
                var encoded = JsonSerializer.Serialize(record, Json);
                Require(encoded.Length <= SessionRccConfiguration.MaxCharacters, "rcc-event-capacity-reached");
                var e = new SessionEventEnvelope(eventId, origin.OverlayId, command.BaseCharacterVersion, command.DeviceId,
                    owner.NormalizedValue, history.Length + 1L, SessionRccConfiguration.EventType,
                    new Dictionary<string, RulesetCapabilityValue> { ["rcc"] = new("string", StringValue: encoded) },
                    original?.Intent.Events[0].CreatedAtUtc ?? DateTimeOffset.UtcNow,
                    ParentEventId: history.LastOrDefault()?.EventId);
                Require(history.Length < SessionPlayLimits.MaxEvents && history.All(x => x.EventId != eventId), "event-identity-already-used");
                SessionPlayReducer.ValidateEnvelope(origin, e);
                var intent = new SessionPlayOperation(command.OperationId,
                    OperationDigest("apply", origin.OverlayId, command.BaseCharacterVersion, [e], command.ExpectedCursor),
                    "apply", origin.OverlayId, command.BaseCharacterVersion, [e], command.ExpectedCursor,
                    original?.Intent.PreparedAtUtc ?? DateTimeOffset.UtcNow);
                Conflict(original is null || original.Intent.PayloadDigest == intent.PayloadDigest, "rcc-pending-parent-changed");
                var after = Replay(tx, origin, history.Append(e).ToArray(), command.OperationId);
                var result = new SessionPlayOperationResult(command.OperationId, intent.PayloadDigest, after, null, null, intent.PreparedAtUtc);
                Require(JsonSerializer.SerializeToUtf8Bytes(result, Json).Length <= SessionPlayLimits.MaxRecordBytes - 512,
                    "projection-storage-capacity-reached");
                validate();
                var prepared = original ?? tx.Prepare(intent);
                validate();
                tx.Complete(prepared, result);
                return result;
            });
            }
            catch (SessionPlayException error) when (original is not null && error.Failure.Kind != "unavailable"
                && error.Failure.Code != "session-owner-lease-changed")
            {
                // A definite stale/invalid pending proposal has no state effect. Close its original intent so
                // the previous projection remains readable; an I/O/authority uncertainty remains pending.
                var rejected = Rejected(tx.ReadOrigin()!, original.Intent, error.Failure);
                tx.Complete(original, rejected);
                return rejected;
            }
        });
    });

    public SessionApiResult<SessionPlayOperationResult> RecoverRccConfiguration(OwnerScope owner, string characterId,
        string operationId, ISessionRccConfigurationSource source) => Guard(() =>
    {
        Identity(operationId, "operation-id-required");
        var original = store.Inspect(owner, characterId, reader => reader?.ReadOperations().SingleOrDefault(o => o.Intent.OperationId == operationId))
            ?? throw new SessionPlayException(SessionPlayFailures.Conflict("operation-not-prepared"));
        Conflict(original.Intent.Events.Count == 1 && original.Intent.Events[0].EventType == SessionRccConfiguration.EventType,
            "operation-identity-already-used");
        if (original.Result is not null) return original.Result;
        var result = ApplyRccConfiguration(owner, characterId, SessionRccConfiguration.Decode(original.Intent.Events[0]).Command, source);
        if (result.Failure is not null) throw new SessionPlayException(result.Failure);
        return result.Payload!;
    });
}
