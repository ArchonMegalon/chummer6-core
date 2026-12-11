using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using static Chummer.Application.Session.SessionPlayEncoding;
namespace Chummer.Application.Session;
public sealed partial class DurableSessionPlayService
{
    public SessionApiResult<SessionPlayThreadingReview> PreviewCharacterThreading(OwnerScope owner,
        string characterId, SessionPatchRequest request) => Guard(() =>
    {
        var intent = Canonical(request.OperationId, "apply", request.OverlayId, request.BaseCharacterVersion, request.Events, null);
        Require(intent.Events.Count == 1 && intent.Events[0].EventType == SessionPlayEventTypes.ComplexFormThread, "threading-requires-single-event");
        return store.Inspect(owner, characterId, reader =>
        {
            var origin = reader?.ReadOrigin() ?? throw new SessionPlayException(SessionPlayFailures.Conflict("journal-origin-missing"));
            var operations = reader!.ReadOperations();
            Conflict(operations.All(o => o.Result is not null && o.Intent.OperationId != intent.OperationId), "original-operation-needs-inspection");
            var current = ResolveCurrentWithContinuation(reader!, owner, characterId);
            ValidateAuthority(current, owner, characterId);
            Conflict(MatchesOrigin5082(origin.Authority, current) && intent.OverlayId == origin.OverlayId
                && intent.BaseCharacterVersion == CurrentPlayVersion5712(reader!, current), "canonical-base-or-runtime-changed");
            var history = History(operations);
            SessionPlayMagicUpgrade5311.ValidateCurrent(origin, current, history, CapabilityHistory7494(reader!));
            var before = Replay(reader!, origin, history, operations.LastOrDefault(o => o.Result?.Snapshot is not null)?.Intent.OperationId ?? "");
            CheckReplay(reader!, operations, before);
            ValidateCurrentEnvelope5712(reader!, origin, intent.Events[0]);
            Conflict(intent.Events[0].Sequence == history.Length + 1L && intent.Events[0].ParentEventId == history.LastOrDefault()?.EventId,
                "event-order-divergence");
            var reviewedRequest = new SessionPatchRequest(intent.OverlayId, intent.BaseCharacterVersion, intent.Events) { OperationId = intent.OperationId };
            var after = Replay(reader!, origin, history.Concat(intent.Events).ToArray(), intent.OperationId);
            var outcome = after.Play?.Threading?.History.SingleOrDefault(c => c.EventId == intent.Events[0].EventId);
            Require(outcome is not null, "threading-authority-unavailable");
            return new SessionPlayThreadingReview(reviewedRequest, intent.PayloadDigest, outcome!)
            {
                Condition = SessionPlayThreading.Condition(current, before.Trackers.ToDictionary(t => t.Definition.TrackerId, t => t.CurrentValue)),
                RawThreadingPool = current.ThreadingAuthority!.Choices.Single(c => c.FormId == outcome!.FormId).ThreadingPool
            };
        });
    });
}
