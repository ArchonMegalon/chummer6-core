using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Application.Session;

public sealed record SessionNaturalRecoveryAbsence(Guid OperationId, string CommandDigest);

public sealed partial class DurableSessionPlayService
{
    public SessionApiResult<SessionNaturalRecoveryReview> ReviewNaturalRecovery(OwnerScope owner, string characterId,
        Sr5RecoveryRequest request, ISessionNaturalRecoveryStore canonicalStore)
        => ReviewNaturalRecovery(owner, characterId, request, canonicalStore, null);

    // An open Play screen must never silently become a new session. Project
    // the current journal and review the request under the same transaction.
    // The canonical quote and subsequent commit still make independent reads.
    public SessionApiResult<SessionNaturalRecoveryReview> ReviewExistingNaturalRecovery(OwnerScope owner,
        string characterId, Sr5RecoveryRequest request, ISessionNaturalRecoveryStore canonicalStore, long savedRevision)
        => ReviewNaturalRecovery(owner, characterId, request, canonicalStore, savedRevision);

    private SessionApiResult<SessionNaturalRecoveryReview> ReviewNaturalRecovery(OwnerScope owner, string characterId,
        Sr5RecoveryRequest request, ISessionNaturalRecoveryStore canonicalStore, long? savedRevision)
        => Guard(() => store.Execute(owner, characterId, tx =>
    {
        Require(request.WorkspaceId.Value == characterId && CharacterSr5NaturalRecoveryTransaction.ValidRequest(request), "recovery-request-invalid");
        // Inspect the original before resolving current source or creating any journal origin.
        Conflict(tx.ReadNaturalRecoveries().All(x => x.Intent.Command.Request.OperationId != request.OperationId), "recovery-original-needs-inspection");
        SessionPlayOrigin origin;
        SessionConditionTransferBinding? observed = null;
        SessionOverlaySnapshot? projected = null;
        if (savedRevision is { } expected)
        {
            Conflict(expected > 0 && tx.ReadOrigin() is not null, "recovery-original-session-required");
            projected = ProjectCharacter(tx, owner, characterId, value => observed = value,
                refreshUnused: false, out origin).Overlay;
            Conflict(observed is not null && observed.SavedRevision == expected && observed.ContentRevision == expected,
                "recovery-live-review-stale");
            Require(projected.Play?.Condition5412 is not null && projected.Play.AiCondition10904 is null,
                "recovery-condition-authority-required");
            if (request.Action != Sr5RecoveryAction.Cancel)
            {
                Conflict(projected.Play!.Condition5412!.Current == SessionNaturalRecoveryRules.CanonicalCondition(observed!.Authority)
                    && !SessionAmmunitionSettlementRules5712.RequiresSettlement(tx, observed.PlayCheckpoint5712),
                    "recovery-requires-condition-transfer");
            }
        }
        else origin = Origin(tx, owner, characterId, out _);
        var operations = tx.ReadOperations();
        Conflict(operations.All(x => x.Result is not null && x.Intent.OperationId != request.OperationId.ToString("D"))
            && tx.ReadConditionTransfers().All(x => x.Intent.Review.OperationId != request.OperationId.ToString("D")), "original-operation-needs-inspection");
        var current = canonicalStore.Review(owner, characterId, request);
        // Only the display observation includes the live settlement checkpoint.
        if (observed is not null)
            Conflict(Digest(observed with { PlayCheckpoint5712 = null }) == Digest(current.Canonical),
                "recovery-live-review-stale");
        Conflict(MatchesOrigin5082(origin.Authority, ValidateContinuation(tx, current.Canonical.Authority, current.Canonical)), "canonical-base-or-runtime-changed");
        var snapshot = projected ?? Replay(tx, origin, History(operations), operations.LastOrDefault(x => x.Result?.Snapshot is not null)?.Intent.OperationId ?? "");
        if (projected is null) CheckReplay(tx, operations, snapshot);
        Require(snapshot.Play?.Condition5412 is not null, "recovery-condition-authority-required");
        var review = new SessionNaturalRecoveryReview(current.Recovery, owner.NormalizedValue, characterId,
            origin.OverlayId, Digest(origin), snapshot.Play!.ReplicaCursor, operations.LastOrDefault()?.Ordinal ?? 0,
            History(operations).Length, snapshot.Play.Condition5412!, current.Canonical, "");
        review = review with { Digest = Digest(review) };
        SessionNaturalRecoveryRules.ValidateReview(review, owner, characterId);
        return review;
    }));

    public SessionApiResult<SessionNaturalRecoveryReceipt> ExecuteNaturalRecovery(OwnerScope owner, string characterId,
        SessionNaturalRecoveryReview review, bool explicitlyConfirmed, ISessionNaturalRecoveryStore canonicalStore,
        CancellationToken token = default) => Guard(() => store.Execute(owner, characterId, tx =>
    {
        review = System.Text.Json.JsonSerializer.Deserialize<SessionNaturalRecoveryReview>(System.Text.Json.JsonSerializer.Serialize(review, Json), Json)!;
        SessionNaturalRecoveryRules.ValidateReview(review, owner, characterId);
        var request = review.Recovery.Command.Request;
        var prior = tx.ReadNaturalRecoveries().SingleOrDefault(x => x.Intent.Command.Request.OperationId == request.OperationId);
        if (prior is not null)
        {
            Conflict(prior.Intent.Review.Digest == review.Digest, "recovery-original-payload-mismatch");
            return prior.Receipt is { } priorAcknowledged ? ConfirmNaturalRecoveryAcknowledgement5485(tx, owner, characterId, priorAcknowledged, canonicalStore)
                : ReconcileNaturalRecovery(tx, owner, characterId, prior, canonicalStore);
        }
        var command = review.Recovery.Command with { ExplicitlyConfirmed = true };
        var original = canonicalStore.Lookup(owner, characterId, request.OperationId, CharacterSr5NaturalRecoveryTransaction.Digest(command));
        Conflict(original.Outcome == Sr5RecoveryOutcome.NotFound, "recovery-canonical-original-needs-inspection");
        Require(explicitlyConfirmed, "recovery-explicit-review-required");
        Require(!token.IsCancellationRequested, "recovery-cancelled-before-dispatch");
        var origin = Origin(tx, owner, characterId, out _);
        var operations = tx.ReadOperations();
        var snapshot = Replay(tx, origin, History(operations), operations.LastOrDefault(x => x.Result?.Snapshot is not null)?.Intent.OperationId ?? "");
        CheckReplay(tx, operations, snapshot);
        Conflict(operations.All(x => x.Result is not null) && (operations.LastOrDefault()?.Ordinal ?? 0) == review.PlayOrdinal
            && Digest(origin) == review.OriginDigest && origin.OverlayId == review.OverlayId
            && snapshot.Play?.ReplicaCursor == review.Cursor && snapshot.Play?.Condition5412 == review.Condition,
            "recovery-live-review-stale");
        var current = canonicalStore.Review(owner, characterId, request);
        Conflict(Digest(current.Canonical) == Digest(review.Canonical) && Digest(current.Recovery) == Digest(review.Recovery), "recovery-canonical-review-stale");
        Conflict(MatchesOrigin5082(origin.Authority, ValidateContinuation(tx, current.Canonical.Authority, current.Canonical)),
            "canonical-base-or-runtime-changed");
        // Freeze the intent, including its timestamp, before validating the exact
        // journal write. An ordinary refusal must precede any canonical plan.
        var intent = new SessionNaturalRecoveryIntent(review, command, DateTimeOffset.UtcNow);
        tx.ValidateNaturalRecovery(intent);
        SessionNaturalRecoveryStored? prepared = null;
        var admission = new SessionNaturalRecoveryCommit(intent,
            publishedIntent => prepared = tx.PrepareNaturalRecovery(publishedIntent), receipt => {
                Conflict(prepared is not null, "recovery-intent-not-published");
                tx.AcknowledgeNaturalRecovery(prepared!, receipt);
            });
        try { canonicalStore.Execute(owner, characterId, admission, token); }
        catch (Exception e) when (CharacterSr5NaturalRecoveryService.Expected(e) || e is SessionPlayException)
        {
            // Dispatch is never repeated, even if the publication response was lost.
        }
        var observed = tx.ReadNaturalRecoveries().SingleOrDefault(x => x.Intent.Command.Request.OperationId == request.OperationId);
        if (observed is null) throw RecoveryPending(request.OperationId);
        return observed.Receipt is { } observedAcknowledged ? ConfirmNaturalRecoveryAcknowledgement5485(tx, owner, characterId, observedAcknowledged, canonicalStore)
            : ReconcileNaturalRecovery(tx, owner, characterId, observed, canonicalStore);
    }));

    public SessionApiResult<SessionNaturalRecoveryReceipt> RecoverNaturalRecovery(OwnerScope owner, string characterId,
        Guid originalOperationId, ISessionNaturalRecoveryStore canonicalStore) => Guard(() => store.Execute(owner, characterId, tx =>
    {
        var original = tx.ReadNaturalRecoveries().SingleOrDefault(x => x.Intent.Command.Request.OperationId == originalOperationId)
            ?? throw RecoveryPending(originalOperationId);
        return original.Receipt is { } receipt ? ConfirmNaturalRecoveryAcknowledgement5485(tx, owner, characterId, receipt, canonicalStore)
            : ReconcileNaturalRecovery(tx, owner, characterId, original, canonicalStore);
    }));

    // Explicit no-effect resolution, never an inspection side effect or a Reserve retry.
    public SessionApiResult<SessionNaturalRecoveryNoEffect> ResolveInterruptedNaturalRecoveryReservation(
        OwnerScope owner, string characterId, Guid originalOperationId, SessionNaturalRecoveryReview expectedReview,
        ISessionNaturalRecoveryStore canonicalStore)
        => Guard(() => store.Execute(owner, characterId, tx =>
    {
        SessionNaturalRecoveryRules.ValidateReview(expectedReview, owner, characterId);
        Conflict(expectedReview.Recovery.Command.Request.OperationId == originalOperationId, "recovery-original-review-mismatch");
        var originals = tx.ReadNaturalRecoveries();
        var original = originals.SingleOrDefault(x => x.Intent.Command.Request.OperationId == originalOperationId)
            ?? throw RecoveryPending(originalOperationId);
        var intent = original.Intent; var review = intent.Review;
        SessionNaturalRecoveryRules.ValidateReview(review, owner, characterId);
        // The player approved the pending review on this device. An operation ID
        // alone cannot authorize retiring a different retained reservation.
        Conflict(Digest(review) == Digest(expectedReview), "recovery-original-review-mismatch");
        Require(intent.Command.Request.Action == Sr5RecoveryAction.Reserve, "recovery-reservation-required");
        Conflict(original.Receipt is null && original.Unresolved is null, "recovery-committed-original-requires-recovery");
        Conflict(canonicalStore is ISessionNaturalRecoveryNoEffectStore, "recovery-no-effect-proof-unavailable");
        // A retained journal temporary is unresolved publication, even in a fresh process.
        Conflict(tx.CanProveNoWriteAttempted, "recovery-journal-publication-unresolved");
        if (original.NoEffect is null)
        {
            Conflict(originals.All(x => x.Ordinal == original.Ordinal || x.IsTerminal), "recovery-original-needs-inspection");
            var operations = tx.ReadOperations();
            string id = originalOperationId.ToString("D");
            Conflict(operations.All(x => x.Result is not null && x.Intent.OperationId != id)
                && tx.ReadConditionTransfers().All(x => x.Receipt is not null && x.Intent.Review.OperationId != id)
                && tx.ReadFocusContinuations7490().All(x => x.Receipt is not null
                    && x.Intent.ExpectedReceipt.Command.Request.OperationId != originalOperationId), "original-operation-needs-inspection");
            var origin = tx.ReadOrigin();
            Conflict(origin is not null && Digest(origin) == review.OriginDigest && origin.OverlayId == review.OverlayId,
                "recovery-origin-divergence");
            var events = History(operations);
            var snapshot = Replay(tx, origin!, events, operations.LastOrDefault(x => x.Result?.Snapshot is not null)?.Intent.OperationId ?? "");
            CheckReplay(tx, operations, snapshot);
            Conflict((operations.LastOrDefault()?.Ordinal ?? 0) == review.PlayOrdinal && events.Length == review.EventCount
                && snapshot.Play?.ReplicaCursor == review.Cursor && snapshot.Play?.Condition5412 == review.Condition,
                "recovery-live-review-stale");
        }
        ((ISessionNaturalRecoveryNoEffectStore)canonicalStore).ResolveUncommittedReservation(owner, characterId,
            new(original, result => tx.ResolveNaturalRecoveryNoEffect(original, result)));
        return tx.ReadNaturalRecoveries().Single(x => x.Ordinal == original.Ordinal).NoEffect
            ?? throw RecoveryPending(originalOperationId);
    }));

    public SessionApiResult<SessionNaturalRecoveryNoEffect> InspectNaturalRecoveryReservationResolution(
        OwnerScope owner, string characterId, Guid originalOperationId) => Guard(() => store.Inspect(owner, characterId, reader =>
        reader?.ReadNaturalRecoveries().SingleOrDefault(x => x.Intent.Command.Request.OperationId == originalOperationId)?.NoEffect
            ?? throw RecoveryPending(originalOperationId)));

    // Read-only proof for an explicitly dismissed reservation. A missing live intent alone
    // is insufficient: one canonical observation must exclude plans and publications
    // as well as an operation, while retaining the unchanged reviewed source.
    public SessionApiResult<SessionNaturalRecoveryAbsence> InspectUncommittedNaturalRecoveryReservation(
        OwnerScope owner, string characterId, SessionNaturalRecoveryReview review,
        ISessionNaturalRecoveryStore canonicalStore) => Guard(() => store.Inspect(owner, characterId, reader =>
    {
        SessionNaturalRecoveryRules.ValidateReview(review, owner, characterId);
        var command = review.Recovery.Command with { ExplicitlyConfirmed = true };
        var request = command.Request;
        Require(request.Action == Sr5RecoveryAction.Reserve, "recovery-reservation-required");
        Conflict(reader is not null && reader.ReadOrigin() is not null, "recovery-origin-required");
        Conflict(reader!.ReadNaturalRecoveries().All(x => x.IsTerminal
            && x.Intent.Command.Request.OperationId != request.OperationId), "recovery-original-needs-inspection");
        Conflict(reader.CanExcludePendingPublications, "recovery-journal-publication-unresolved");
        var operations = reader.ReadOperations();
        Conflict(operations.All(x => x.Result is not null && x.Intent.OperationId != request.OperationId.ToString("D"))
            && reader.ReadConditionTransfers().All(x => x.Receipt is not null && x.Intent.Review.OperationId != request.OperationId.ToString("D"))
            && reader.ReadFocusContinuations7490().All(x => x.Receipt is not null
                && x.Intent.ExpectedReceipt.Command.Request.OperationId != request.OperationId),
            "original-operation-needs-inspection");
        var origin = reader.ReadOrigin()!;
        var events = History(operations);
        var snapshot = Replay(reader, origin, events, operations.LastOrDefault(x => x.Result?.Snapshot is not null)?.Intent.OperationId ?? "");
        CheckReplay(reader, operations, snapshot);
        Conflict(Digest(origin) == review.OriginDigest && origin.OverlayId == review.OverlayId
            && (operations.LastOrDefault()?.Ordinal ?? 0) == review.PlayOrdinal
            && events.Length == review.EventCount
            && snapshot.Play?.ReplicaCursor == review.Cursor && snapshot.Play?.Condition5412 == review.Condition,
            "recovery-live-review-stale");
        string digest = CharacterSr5NaturalRecoveryTransaction.Digest(command);
        Conflict(CharacterSr5NaturalRecoveryTransaction.ValidCommand(command), "recovery-review-invalid");
        var current = canonicalStore.InspectUncommittedReservation(owner, characterId, command);
        // A fresh process has a new owner-admission stamp and recovery runtime quote.
        // Compare the complete durable binding from this admitted observation.
        // Never reuse the old stamp to execute.
        Conflict(Digest(current.Canonical with { OwnerAuthorityDigest = "" })
            == Digest(review.Canonical with { OwnerAuthorityDigest = "" }), "recovery-canonical-review-stale");
        Conflict(MatchesOrigin5082(origin.Authority, ValidateContinuation(reader, current.Canonical.Authority, current.Canonical)),
            "canonical-base-or-runtime-changed");
        return new SessionNaturalRecoveryAbsence(request.OperationId, digest);
    }));

    public SessionApiResult<SessionNaturalRecoveryReceipt> InspectNaturalRecovery(OwnerScope owner, string characterId,
        Guid originalOperationId) => Guard(() => store.Inspect(owner, characterId, reader =>
        reader?.ReadNaturalRecoveries().SingleOrDefault(x => x.Intent.Command.Request.OperationId == originalOperationId)?.Receipt
            ?? throw RecoveryPending(originalOperationId)));

    private static SessionNaturalRecoveryReceipt ReconcileNaturalRecovery(ISessionPlayTransaction tx, OwnerScope owner,
        string characterId, SessionNaturalRecoveryStored original, ISessionNaturalRecoveryStore canonicalStore)
    {
        var id = original.Intent.Command.Request.OperationId;
        if (original.NoEffect is not null)
            throw new SessionPlayException(SessionPlayFailures.Conflict("recovery-reservation-not-applied") with { OperationId = id.ToString("D") });
        var result = canonicalStore.Lookup(owner, characterId, id, CharacterSr5NaturalRecoveryTransaction.Digest(original.Intent.Command));
        if (result.Operation is not { } operation || result.Outcome is not (Sr5RecoveryOutcome.Recovered or Sr5RecoveryOutcome.Unknown))
            throw RecoveryPending(id);
        var receipt = canonicalStore.ReadCommitted(owner, characterId, original.Intent, operation);
        SessionNaturalRecoveryRules.ValidateReceipt(receipt, original.Intent);
        tx.AcknowledgeNaturalRecovery(original, receipt);
        if (operation.Activity.Phase == Sr5RecoveryPhase.RollUnresolved) throw RecoveryPending(id);
        return ConfirmNaturalRecoveryAcknowledgement5485(tx, owner, characterId, receipt, canonicalStore);
    }
    private static SessionNaturalRecoveryReceipt ConfirmNaturalRecoveryAcknowledgement5485(ISessionPlayReader reader,
        OwnerScope owner, string characterId, SessionNaturalRecoveryReceipt receipt, ISessionNaturalRecoveryStore canonicalStore)
    {
        if (receipt.Operation.Activity.Phase is (Sr5RecoveryPhase.Completed or Sr5RecoveryPhase.Cancelled)
            && canonicalStore is ISessionNaturalRecoveryAcknowledgementStore acknowledgements)
        {
            var acknowledged = reader.ReadNaturalRecoveries().SingleOrDefault(x =>
                x.Intent.Command.Request.OperationId == receipt.Operation.Command.Request.OperationId)?.Receipt;
            Conflict(acknowledged is not null && Digest(acknowledged) == Digest(receipt), "recovery-acknowledgement-unproven");
            acknowledgements.ConfirmAcknowledgement(owner, characterId, new(receipt));
        }
        return receipt;
    }
    private static SessionPlayException RecoveryPending(Guid id) => new(
        SessionPlayFailures.Unavailable("natural-recovery-requires-original-recovery") with { OperationId = id.ToString("D") });

    private static IReadOnlyList<SessionNaturalRecoveryCheckpoint> RecoveryCheckpoints(ISessionPlayReader reader, long? beforeOrdinal = null)
        => reader.ReadNaturalRecoveries().Where(x => x.Receipt?.Operation.Activity.Phase == Sr5RecoveryPhase.Completed
            && (beforeOrdinal is null || x.Intent.Review.PlayOrdinal < beforeOrdinal.Value))
            .Select(x => new SessionNaturalRecoveryCheckpoint(x.Intent.Review.EventCount, x.Intent.Review.PlayOrdinal,
                x.Receipt!.Digest, x.Intent.Review.Condition.Current, x.Receipt.Condition)).ToArray();
    private static SessionOverlaySnapshot Replay(ISessionPlayReader reader, SessionPlayOrigin origin,
        IReadOnlyList<SessionEventEnvelope> events, string operationId)
        => ReplaySettlement5712(reader, origin, events, operationId, null, out _);
    private static SessionOverlaySnapshot Replay(ISessionPlayReader reader, SessionPlayOrigin origin,
        IReadOnlyList<SessionEventEnvelope> events, string operationId, out SessionPlayElementalProjection elemental)
        => ReplaySettlement5712(reader, origin, events, operationId, null, out elemental);
}
