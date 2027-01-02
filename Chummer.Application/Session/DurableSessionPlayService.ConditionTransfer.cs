using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Application.Session;

public sealed partial class DurableSessionPlayService
{
    public SessionApiResult<SessionConditionTransferReview> ReviewConditionTransfer(OwnerScope owner, string characterId,
        string operationId, ISessionConditionTransferStore canonicalStore) => Guard(() => store.Execute(owner, characterId, tx =>
    {
        Identity(operationId, "operation-id-required");
        var origin = Origin(tx, owner, characterId, out _);
        var operations = tx.ReadOperations();
        Conflict(operations.All(o => o.Result is not null && o.Intent.OperationId != operationId)
            && tx.ReadConditionTransfers().All(t => t.Intent.Review.OperationId != operationId), "original-operation-needs-inspection");
        var current = canonicalStore.Read(owner, characterId);
        return BuildConditionTransferReview(tx, owner, characterId, operationId, origin, operations, current);
    }));

    // A caller can retain its review before Core has published any intent. Inspect
    // both stores under their ordinary lock order. Never initialize a missing
    // origin, settle an edge or submit another transfer on this path.
    public SessionApiResult<SessionConditionTransferAbsence> InspectUnpublishedConditionTransfer(
        OwnerScope owner, string characterId, SessionConditionTransferReview review,
        ISessionConditionTransferInspection canonicalStore) => Guard(() => store.Inspect(owner, characterId, reader =>
    {
        SessionConditionTransferRules.ValidateReview(review, owner, characterId);
        Conflict(reader is not null && reader.CanExcludePendingPublications, "condition-transfer-journal-unavailable");
        var origin = reader!.ReadOrigin();
        Conflict(origin is not null && origin.OverlayId == review.OverlayId && Digest(origin) == review.OriginDigest,
            "condition-transfer-origin-changed");
        var operations = reader.ReadOperations();
        string id = review.OperationId;
        Conflict(operations.All(o => o.Result is not null && o.Intent.OperationId != id)
            && reader.ReadConditionTransfers().All(t => t.Receipt is not null && t.Intent.Review.OperationId != id)
            && reader.ReadNaturalRecoveries().All(r => r.IsTerminal && r.Intent.Command.Request.OperationId.ToString("D") != id)
            && reader.ReadFocusContinuations7490().All(f => f.Receipt is not null
                && f.Intent.ExpectedReceipt.Command.Request.OperationId.ToString("D") != id)
            && reader.ReadCalendarContinuations().All(c => c.Receipt.OperationId.ToString() != id),
            "original-operation-needs-inspection");

        var current = canonicalStore.InspectUnpublished(owner, characterId, id);
        // A restart changes the transient owner lease. The store has checked
        // today's lease. Compare all durable state and the entire replay against
        // the original review, including the saved and live ammunition bindings.
        var observed = BuildConditionTransferReview(reader, owner, characterId, id, origin!, operations, current);
        var comparable = observed with {
            Canonical = observed.Canonical with { OwnerAuthorityDigest = review.Canonical.OwnerAuthorityDigest },
            Digest = ""
        };
        Conflict(Digest(comparable) == review.Digest && reader.CanExcludePendingPublications,
            "condition-transfer-review-changed");
        return new SessionConditionTransferAbsence(id, review.Digest);
    }));

    private SessionConditionTransferReview BuildConditionTransferReview(ISessionPlayReader tx, OwnerScope owner,
        string characterId, string operationId, SessionPlayOrigin origin,
        IReadOnlyList<SessionPlayStoredOperation> operations, SessionConditionTransferBinding current)
    {
        ValidateAuthority(current.Authority, owner, characterId);
        Conflict(MatchesOrigin5082(origin.Authority, ValidateContinuation(tx, current.Authority, current)), "canonical-base-or-runtime-changed");
        var snapshot = Replay(tx, origin, History(operations),
            operations.LastOrDefault(o => o.Result?.Snapshot is not null)?.Intent.OperationId ?? "");
        CheckReplay(tx, operations, snapshot);
        Require(snapshot.Play?.Condition5412 is not null || snapshot.Play?.AiCondition10904 is not null, "condition-transfer-authority-required");
        var review = new SessionConditionTransferReview(operationId, owner.NormalizedValue, characterId,
            origin.OverlayId, Digest(origin), snapshot.Play!.ReplicaCursor, snapshot.Play.Condition5412!, current, "") {
            AiCondition = snapshot.Play.AiCondition10904,
            Ammunition = snapshot.Play.AiCondition10904 is null ? SessionAmmunitionSettlementRules5712.Review(tx, current.Authority.Ammunition, snapshot.Play.Ammunition) : null
        };
        return review with { Digest = Digest(review) };
    }

    public SessionApiResult<SessionConditionTransferReceipt> TransferCondition(OwnerScope owner, string characterId,
        SessionConditionTransferReview review, bool explicitlyConfirmed, ISessionConditionTransferStore canonicalStore)
        => Guard(() => store.Execute(owner, characterId, tx =>
    {
        review = System.Text.Json.JsonSerializer.Deserialize<SessionConditionTransferReview>(
            System.Text.Json.JsonSerializer.Serialize(review, Json), Json)!;
        SessionConditionTransferRules.ValidateReview(review, owner, characterId);
        var prior = tx.ReadConditionTransfers().SingleOrDefault(t => t.Intent.Review.OperationId == review.OperationId);
        if (prior is not null)
        {
            Conflict(prior.Intent.Review.Digest == review.Digest, "condition-transfer-payload-mismatch");
            return prior.Receipt ?? ReconcileConditionTransfer(tx, owner, characterId, prior, canonicalStore);
        }
        Require(explicitlyConfirmed, "condition-transfer-explicit-review-required");
        var origin = Origin(tx, owner, characterId, out _);
        var operations = tx.ReadOperations();
        Conflict(operations.All(o => o.Result is not null && o.Intent.OperationId != review.OperationId), "original-operation-needs-inspection");
        var snapshot = Replay(tx, origin, History(operations),
            operations.LastOrDefault(o => o.Result?.Snapshot is not null)?.Intent.OperationId ?? "");
        CheckReplay(tx, operations, snapshot);
        Conflict(review.OriginDigest == Digest(origin) && review.OverlayId == origin.OverlayId
            && review.Cursor == snapshot.Play?.ReplicaCursor && review.Condition == snapshot.Play?.Condition5412
            && review.AiCondition == snapshot.Play?.AiCondition10904,
            "condition-transfer-live-review-stale");
        SessionConditionTransferStored? prepared = null;
        SessionConditionTransferCommit Prepare(SessionConditionTransferBinding current)
        {
            Conflict(Digest(current) == Digest(review.Canonical), "condition-transfer-canonical-review-stale");
            Conflict(Digest(review.Ammunition) == Digest(snapshot.Play!.AiCondition10904 is null ? SessionAmmunitionSettlementRules5712.Review(tx,
                current.Authority.Ammunition, snapshot.Play.Ammunition) : null), "ammunition-settlement-live-review-stale");
            if (review.Ammunition is not null)
                Conflict(!SessionAmmunitionSettlementRules5712.SameQuantities(review.Ammunition.Before, review.Ammunition.After)
                    || current.Authority.InitialCondition5412?.CanonicalCondition != review.Condition!.Current
                    || SessionAmmunitionSettlementRules5712.RequiresSettlement(tx, current.PlayCheckpoint5712),
                    "ammunition-settlement-already-canonical");
            Conflict(MatchesOrigin5082(origin.Authority, ValidateContinuation(tx, current.Authority, current)), "canonical-base-or-runtime-changed");
            if (review.AiCondition is { } ai)
                Conflict(ai.Current != current.Authority.AiCondition10904!.Initial, "ai-condition-already-canonical");
            var intent = new SessionConditionTransferIntent(review, DateTimeOffset.UtcNow);
            var continuation = review.Ammunition is null ? null : CaptureSettlement5712(tx, intent);
            return new SessionConditionTransferCommit(intent, value => prepared = tx.PrepareConditionTransfer(value), continuation);
        }

        // The journal is already held. Only a store with a leased preflight can
        // supply the fresh binding as part of Commit. Other stores still Read first.
        SessionConditionTransferCanonicalReceipt receipt;
        if (review.Ammunition is { Operations.Count: > 0 } && canonicalStore is ISessionConditionTransferPreflightStore leased)
        {
            var preflight = new SessionConditionTransferPreflight(review.OperationId, Prepare);
            try { receipt = leased.CommitReviewed(owner, characterId, preflight); }
            finally { preflight.Close(); }
        }
        else
        {
            var admission = Prepare(canonicalStore.Read(owner, characterId));
            receipt = canonicalStore.Commit(owner, characterId, admission);
        }
        Conflict(prepared is not null, "condition-transfer-intent-not-published");
        SessionConditionTransferRules.ValidateReceipt(receipt, prepared!.Intent);
        return AcknowledgeConditionTransfer(tx, owner, characterId, prepared, receipt, canonicalStore);
    }));

    public SessionApiResult<SessionConditionTransferReceipt> RecoverConditionTransfer(OwnerScope owner, string characterId,
        string originalOperationId, ISessionConditionTransferStore canonicalStore) => Guard(() => store.Execute(owner, characterId, tx =>
    {
        Identity(originalOperationId, "operation-id-required");
        var original = tx.ReadConditionTransfers().SingleOrDefault(t => t.Intent.Review.OperationId == originalOperationId)
            ?? throw new SessionPlayException(SessionPlayFailures.Conflict("condition-transfer-not-prepared"));
        return original.Receipt ?? ReconcileConditionTransfer(tx, owner, characterId, original, canonicalStore);
    }));

    public SessionApiResult<SessionConditionTransferReceipt> InspectConditionTransfer(OwnerScope owner, string characterId,
        string originalOperationId) => Guard(() => store.Inspect(owner, characterId, reader =>
    {
        Identity(originalOperationId, "operation-id-required");
        var original = reader?.ReadConditionTransfers().SingleOrDefault(t => t.Intent.Review.OperationId == originalOperationId)
            ?? throw new SessionPlayException(SessionPlayFailures.Conflict("condition-transfer-not-prepared"));
        return original.Receipt ?? throw TransferPending(originalOperationId);
    }));

    private static SessionConditionTransferReceipt ReconcileConditionTransfer(ISessionPlayTransaction tx, OwnerScope owner,
        string characterId, SessionConditionTransferStored original, ISessionConditionTransferStore canonicalStore)
    {
        // Never call Commit here. A missing/unknown durable outcome remains blocked under this exact identity.
        var receipt = canonicalStore.Lookup(owner, characterId, original.Intent.Review.OperationId);
        if (receipt is null) throw TransferPending(original.Intent.Review.OperationId);
        SessionConditionTransferRules.ValidateReceipt(receipt, original.Intent);
        return AcknowledgeConditionTransfer(tx, owner, characterId, original, receipt, canonicalStore);
    }

    private static SessionConditionTransferReceipt AcknowledgeConditionTransfer(ISessionPlayTransaction tx, OwnerScope owner,
        string characterId, SessionConditionTransferStored original, SessionConditionTransferCanonicalReceipt canonical,
        ISessionConditionTransferStore canonicalStore)
    {
        var current = canonicalStore.ReadCommittedAuthority(owner, characterId, canonical);
        ValidateAuthority(current, owner, characterId);
        var receipt = new SessionConditionTransferReceipt(canonical, current, "");
        receipt = receipt with { Digest = Digest(receipt) };
        SessionConditionTransferRules.ValidateAcknowledgement(receipt, original.Intent);
        tx.AcknowledgeConditionTransfer(original, receipt);
        return receipt;
    }

    private SessionPlayAuthority ResolveCurrentWithContinuation(ISessionPlayReader reader, OwnerScope owner, string characterId,
        Action<SessionConditionTransferBinding>? observe = null, ISessionPlayOperationAuthority1139? operation = null,
        CancellationToken cancellationToken = default, WorkspaceAmmunitionPreviewRead? equipmentPreview = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Check the durable fence before any current-source read or new action.
        if (reader.ReadFocusContinuations7490().LastOrDefault(x => x.Receipt is null) is { } focus) throw FocusPending7490(focus);
        var pending = reader.ReadConditionTransfers().LastOrDefault(t => t.Receipt is null);
        if (pending is not null) throw TransferPending(pending.Intent.Review.OperationId);
        if (reader.ReadNaturalRecoveries().LastOrDefault(t => !t.IsTerminal) is { } recovery)
            throw RecoveryPending(recovery.Intent.Command.Request.OperationId);
        if (reader.ReadOrigin() is null)
        {
            // A missing origin is not permission to discard orphaned or pending
            // history. Only a genuinely empty transaction may initialize Play.
            Conflict(reader.ReadOperations().Count == 0 && reader.ReadConditionTransfers().Count == 0
                && reader.ReadNaturalRecoveries().Count == 0 && reader.ReadFocusContinuations7490().Count == 0
                && reader.ReadCalendarContinuations().Count == 0, "journal-origin-missing");
            return authority.ResolveInitial(owner, characterId, cancellationToken);
        }
        if (observe is null && reader.ReadConditionTransfers().Count == 0 && reader.ReadNaturalRecoveries().Count == 0
            && reader.ReadFocusContinuations7490().Count == 0 && reader.ReadCalendarContinuations().Count == 0)
        {
            var direct = equipmentPreview is null
                ? operation?.Resolve() ?? authority.Resolve(owner, characterId, cancellationToken)
                : authority is LeaseBoundAuthority5262 bound && operation is null
                    ? bound.Resolve(owner, characterId, cancellationToken, equipmentPreview)
                    : throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-store-unavailable"));
            // The direct read already consumed the calculation, even when a
            // changed version also requires independent continuation custody.
            equipmentPreview = null;
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.ReadOperations().Count == 0 || direct.Binding.Version == reader.ReadOrigin()!.Authority.Binding.Version)
                return SessionPlayAuthorityDiagnostics.AtBoundary(reader.ReadOrigin()!.Authority, direct);
        }
        // An adopted/continued authority cannot donate evidence to this operation.
        operation?.Dispose();
        var current = observe is not null ? authority.ResolveRecoveryCurrent(owner, characterId)
            : equipmentPreview is null ? authority.ResolveContinuation(owner, characterId, cancellationToken)
            : authority is LeaseBoundAuthority5262 continued && operation is null
                ? continued.ResolveContinuation(owner, characterId, cancellationToken, equipmentPreview)
                : throw new SessionPlayException(SessionPlayFailures.Unavailable("session-continuation-custody-unavailable"));
        cancellationToken.ThrowIfCancellationRequested();
        ValidateAuthority(current.Authority, owner, characterId);
        var origin = reader.ReadOrigin()!;
        var expected = reader.ReadConditionTransfers().Where(x => x.Receipt is not null).Select(x => x.Receipt!.ContinuedAuthority)
            .Concat(reader.ReadNaturalRecoveries().Where(x => x.Receipt is not null).Select(x => x.Receipt!.ContinuedAuthority))
            .Concat(reader.ReadFocusContinuations7490().Where(x => x.Receipt is not null).Select(x => x.Receipt!.ContinuedAuthority))
            .Concat(reader.ReadCalendarContinuations().Select(x => x.After)).Append(origin.Authority)
            .OrderBy(x => long.Parse(x.Binding.Version.VersionId, System.Globalization.CultureInfo.InvariantCulture)).Last();
        if (expected.Binding.Version != current.Authority.Binding.Version)
        {
            // Validate the complete historical chain before admitting a new source-backed edge.
            Conflict(MatchesOrigin5082(origin.Authority,
                ValidateContinuation(reader, expected, current with { Authority = expected })), "calendar-continuation-predecessor-diverged");
            Conflict(reader is ISessionPlayTransaction && reader.ReadOperations().All(x => x.Result is not null),
                "calendar-continuation-pending-operation");
            var observed = authority.ResolveCalendarContinuation(owner, characterId, expected);
            Conflict(Digest(observed.After) == Digest(current.Authority), "calendar-continuation-current-changed");
            var events = History(reader.ReadOperations());
            var edge = observed with { OriginDigest = Digest(origin), EventCount = events.Length, Cursor = Cursor(events) };
            edge = edge with { Digest = Digest(edge with { Digest = "" }) };
            SessionCalendarContinuationRules.Validate(edge);
            Conflict(current.CurrentWizardReceipts?.Count(x => x.OperationId == edge.Receipt.OperationId
                && Digest(x) == Digest(edge.Receipt)) == 1, "calendar-continuation-canonical-receipt-changed");
            ((ISessionPlayTransaction)reader).AcknowledgeCalendarContinuation(edge);
        }
        foreach (var calendar in reader.ReadCalendarContinuations())
            Conflict(current.CurrentWizardReceipts?.Count(x => x.OperationId == calendar.Receipt.OperationId
                && Digest(x) == Digest(calendar.Receipt)) == 1, "calendar-continuation-canonical-receipt-changed");
        var validated = ValidateContinuation(reader, current.Authority, current);
        cancellationToken.ThrowIfCancellationRequested();
        observe?.Invoke(current);
        return validated;
    }

    private static SessionPlayAuthority ValidateContinuation(ISessionPlayReader reader, SessionPlayAuthority current,
        SessionConditionTransferBinding? custody = null)
    {
        var focuses = reader.ReadFocusContinuations7490();
        if (focuses.LastOrDefault(x => x.Receipt is null) is { } focus) throw FocusPending7490(focus);
        var transfers = reader.ReadConditionTransfers();
        var recoveries = reader.ReadNaturalRecoveries();
        if (transfers.LastOrDefault(t => t.Receipt is null) is { } pending) throw TransferPending(pending.Intent.Review.OperationId);
        if (recoveries.LastOrDefault(t => !t.IsTerminal) is { } recovery) throw RecoveryPending(recovery.Intent.Command.Request.OperationId);
        var origin = reader.ReadOrigin();
        var calendars = reader.ReadCalendarContinuations();
        if (transfers.Count == 0 && recoveries.Count == 0 && focuses.Count == 0 && calendars.Count == 0) return current;
        Conflict(origin is not null, "journal-origin-missing");
        // Archived edges remain observable; only this fresh, source-admitted custody permits LIVE work.
        Conflict(custody is not null && !string.IsNullOrWhiteSpace(custody.IncarnationId)
            && !string.IsNullOrWhiteSpace(custody.SlotGeneration) && Digest(custody.Authority) == Digest(current),
            "canonical-continuation-custody-unavailable");
        void CheckCustody(SessionConditionTransferBinding before) => Conflict(
            before.IncarnationId == custody!.IncarnationId && before.SlotGeneration == custody.SlotGeneration,
            "canonical-continuation-custody-changed");
        var edges = new List<(SessionPlayAuthority Before, SessionPlayAuthority After)>();
        foreach (var transfer in transfers)
        {
            SessionConditionTransferRules.ValidateAcknowledgement(transfer.Receipt!, transfer.Intent);
            CheckCustody(transfer.Intent.Review.Canonical);
            Conflict(transfer.Intent.Review.OriginDigest == Digest(origin), "condition-transfer-chain-divergence");
            edges.Add((transfer.Intent.Review.Canonical.Authority, transfer.Receipt!.ContinuedAuthority));
        }
        foreach (var item in recoveries)
        {
            Conflict(item.Intent.Review.OriginDigest == Digest(origin), "recovery-chain-divergence");
            CheckCustody(item.Intent.Review.Canonical);
            if (item.NoEffect is { } noEffect)
            {
                SessionNaturalRecoveryRules.ValidateNoEffect(noEffect, item.Intent);
                Conflict(item.Receipt is null && item.Unresolved is null, "recovery-no-effect-divergence");
                continue; // No canonical authority edge and no healing checkpoint.
            }
            var before = item.Intent.Review.Canonical.Authority;
            if (item.Unresolved is { } fence)
            {
                SessionNaturalRecoveryRules.ValidateReceipt(fence, item.Intent);
                edges.Add((before, fence.ContinuedAuthority)); before = fence.ContinuedAuthority;
            }
            SessionNaturalRecoveryRules.ValidateReceipt(item.Receipt!, item.Intent);
            edges.Add((before, item.Receipt!.ContinuedAuthority));
        }
        foreach (var item in focuses)
        {
            var edge = SessionFocusContinuationRules7490.Admitted(item);
            CheckCustody(edge.Before);
            Conflict(edge.OriginDigest == Digest(origin), "focus-continuation-chain-divergence");
            var prefix = History(reader.ReadOperations()).Take(edge.EventCount).ToArray();
            Conflict(prefix.Length == edge.EventCount && Cursor(prefix) == edge.Cursor,
                "focus-continuation-cursor-divergence");
            edges.Add((edge.Before.Authority, item.Receipt!.ContinuedAuthority));
        }
        foreach (var calendar in calendars)
        {
            SessionCalendarContinuationRules.Validate(calendar);
            CheckCustody(calendar.Before);
            var prefix = History(reader.ReadOperations()).Take(calendar.EventCount).ToArray();
            Conflict(calendar.OriginDigest == Digest(origin) && prefix.Length == calendar.EventCount
                && Cursor(prefix) == calendar.Cursor, "calendar-continuation-history-divergence");
            edges.Add((calendar.Before.Authority, calendar.After));
        }

        SessionPlayAuthority expected = origin!.Authority;
        SessionPlayAuthority? historicalAuthority7494 = null;
        while (edges.Count > 0)
        {
            var matches = edges.Where(x => MatchesOrigin5082(expected, x.Before)).ToArray();
            Conflict(matches.Length == 1, "canonical-continuation-chain-divergence");
            historicalAuthority7494 ??= matches[0].Before;
            expected = matches[0].After; edges.Remove(matches[0]);
        }
        // Only this exact source/version/environment is authorized. No arbitrary rebase or wildcard revision.
        // Preserve the final historical edge when today's resolver can additionally capture
        // spirit-focus raw pools. Every source, version and pre-existing capability still binds.
        var compatible = SessionPlayMagicUpgrade5311.Rebind(SessionPlaySpiritFocus11098.AtBoundary(expected,
            SessionPlayAuthorityDiagnostics.AtBoundary(expected, current)));
        Conflict(Digest(expected) == Digest(compatible), "canonical-base-or-runtime-changed");
        // A focus chain retains the source-admitted capabilities at its first preimage.
        // The immutable origin may predate explicit magic adoption. Returning it here
        // would erase that adoption's validation authority; returning the latest edge
        // would instead apply future focus changes to old receipts. Replay still starts
        // from the unchanged origin. CapabilityHistory7494 selects each adoption's
        // source checkpoint separately from the capabilities available for new offers.
        return focuses.Count == 0 && !History(reader.ReadOperations()).Any(e => e.EventType == SessionPlayAmmunitionUpgrade11207.EventType)
            ? origin.Authority : historicalAuthority7494!;
    }

    private static SessionPlayException TransferPending(string operationId) => new(
        SessionPlayFailures.Unavailable("condition-transfer-requires-original-recovery") with { OperationId = operationId });
}
