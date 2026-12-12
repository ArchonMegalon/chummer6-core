using System.Text.Json;
using System.Xml;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Application.Session;

public sealed partial class DurableSessionPlayService
{
    private SessionPlayOperationResult ReconcilePreparedLocal(ISessionPlayTransaction tx, OwnerScope owner,
        string characterId, IReadOnlyList<SessionPlayStoredOperation> operations, SessionPlayStoredOperation original)
    {
        var intent = original.Intent;
        // These v1 reducers only derive a snapshot from history. No canonical/provider
        // write occurs and a result file is their sole publication. Do not infer this
        // from an empty batch alone: require the store's exact durable evidence too.
        bool pure = intent.Events.All(e => e.ProviderId is null && e.PackId is null
            && e.EventType is SessionEventTypes.NoteAppend or SessionEventTypes.TrackerIncrement
                or SessionEventTypes.TrackerDecrement or SessionEventTypes.ResourceSpend or SessionEventTypes.ResourceRestore);
        if (!pure || !tx.CanReconcilePreparedLocal(original)) throw PreparedReplayRefusal(intent);
        Conflict(intent.BaseCharacterVersion.CharacterId == characterId
            && intent.Events.All(e => e.ActorId == owner.NormalizedValue), "operation-owner-character-mismatch");
        Conflict(Canonical(intent.OperationId, intent.Kind, intent.OverlayId, intent.BaseCharacterVersion,
            intent.Events, intent.ClientCursor).PayloadDigest == intent.PayloadDigest, "journal-intent-payload-divergence");
        var origin = tx.ReadOrigin() ?? throw new SessionPlayException(SessionPlayFailures.Conflict("journal-origin-missing"));
        // Finish revalidates the original digest, envelopes, history and live authority
        // through a read-only reader. A read/authority failure cannot erase an old intent.
        return Finish(tx, owner, characterId, origin, operations, original, null, reconcilingPrepared: true);
    }

    // Closed set of candidate-only reducers in the generic Play route. Typed canonical
    // writes (including RCC), unknown events and provider-facing operations are excluded.
    // An empty batch is local too, but an old empty intent still proves nothing.
    private static bool IsLocalCandidate(SessionPlayOperation intent)
        => intent.Events.All(e => e.ProviderId is null && e.EventType is
            SessionEventTypes.TrackerIncrement or SessionEventTypes.TrackerDecrement
            or SessionEventTypes.ResourceSpend or SessionEventTypes.ResourceRestore
            or SessionEventTypes.NoteAppend or SessionEventTypes.EffectAdd or SessionEventTypes.EffectRemove
            or SessionPlayEventTypes.WeaponFire or SessionPlayEventTypes.WeaponReload or SessionPlayEventTypes.WeaponUnload
            or SessionPlayEventTypes.InitiativeRoll or SessionPlayEventTypes.InitiativePass or SessionPlayEventTypes.InitiativeEnd
            or SessionPlayEventTypes.InitiativeCapabilitiesAdopt or SessionPlayEventTypes.MagicCapabilitiesAdopt
            or SessionPlayEventTypes.IndirectCastingAdopt or SessionPlayAmmunitionUpgrade11207.EventType
            or SessionPlayEventTypes.SpellCast or SessionPlayEventTypes.IndirectSpellCast or SessionPlayEventTypes.ComplexFormThread
            or SessionPlayEventTypes.SustainingApply or SessionPlayEventTypes.SustainingEnd
            or SessionPlayEventTypes.ElementalFollowup or SessionPlayConditionCommand5412.EventType
            or SessionPlayAiDamageCommand.EventType);

    private static bool UnpublishedLocalSourceFailure(SessionPlayOperation intent, Exception error)
        // An attributed failure may be an existing canonical/transfer recovery fence.
        // It must retain its operation identity and recovery instructions. Unattributed
        // provider/custody/admission failures are not generic I/O either: only these
        // known source-read failures may use the fresh local no-effect boundary.
        => IsLocalCandidate(intent) && error is not SessionPlayException { Failure.OperationId: not null }
            && error is IOException or UnauthorizedAccessException or JsonException or XmlException
            or ArgumentException or InvalidOperationException
            or SessionPlayException { Failure.Kind: "unavailable", Failure.Code:
                "source-unavailable" or "owner-workspace-unavailable" or "effective-runtime-unavailable"
                or "session-current-source-store-unavailable" or "session-imported-retained-resolution-unavailable"
                or "drug-dose-calculation-unavailable" };

    private static SessionPlayFailure LocalNotApplied(SessionPlayOperation intent)
    {
        // These public codes and recovery contracts predate the common boundary.
        if (IsConditionOperation5412(intent)) return ConditionNotApplied5412();
        if (intent.Events.Count == 1 && intent.Events[0].EventType == SessionPlayEventTypes.SpellCast)
            return DirectCastNotApplied();
        return new("local-operation-not-applied", "unavailable", new(
            "session-play", SessionOperationFailureClasses.Interrupted,
            SessionOperationRetryClasses.ContinueWithCurrentState, false, false, true,
            "session.play.local-operation-not-applied",
            [new(SessionOperationSafeActionIds.Continue, "session.recovery.action.continue_current_state", true)]));
    }
}
