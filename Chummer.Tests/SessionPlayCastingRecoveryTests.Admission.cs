using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Chummer.Application.Session;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Tests;

public sealed partial class SessionPlayCastingRecoveryTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Local_read_failure_never_admits_a_foreign_owner_or_character(bool sync)
    {
        using var f = new Fixture("indirect-area");
        var request = LocalRequest(f.Frame(), "foreign", "indirect-area");
        var wrongOwner = request with { Events = [request.Events[0] with { ActorId = "other" }] };
        var wrongVersion = request.BaseCharacterVersion with { CharacterId = "other-runner" };
        var wrongCharacter = request with { BaseCharacterVersion = wrongVersion,
            Events = [request.Events[0] with { BaseCharacterVersion = wrongVersion }] };
        string bytes = f.JournalBytes();
        foreach (var foreign in new[] { wrongOwner, wrongCharacter })
        {
            var source = f.Source(); source.FailRead = 1;
            Assert.AreEqual("operation-owner-character-mismatch", DispatchBeforePrepare(f.Play(source), foreign, sync)!.Code);
            Assert.AreEqual(0, source.Reads);
            Assert.AreEqual("operation-owner-character-mismatch", f.Play().InspectCharacterOperation(
                OwnerScope.LocalSingleUser, Fixture.Id, foreign).Failure!.Code);
            Assert.AreEqual(bytes, f.JournalBytes());
            Assert.AreEqual(0, f.Stored().Count);
        }
        var other = new OwnerScope("other");
        Assert.AreEqual("operation-not-prepared", f.Play().RecoverCharacterOperation(other, Fixture.Id, "foreign").Failure!.Code);
        Assert.AreEqual(bytes, f.JournalBytes());
    }

    [TestMethod]
    public void Inspection_is_read_only_and_an_escaped_transaction_cannot_mutate_after_its_lock()
    {
        using var f = new Fixture();
        var frame = f.Frame();
        var request = LocalRequest(frame, "closed", "note");
        var intent = StoredIntent(request, false);
        ISessionPlayReader? escapedReader = null;
        f.Store().Inspect(OwnerScope.LocalSingleUser, Fixture.Id, reader => {
            Assert.IsNotNull(reader);
            Assert.IsFalse(reader is ISessionPlayTransaction, "Inspection cannot be cast to a writer.");
            escapedReader = reader;
            Assert.AreEqual(frame.OverlayId, reader.ReadOrigin()!.OverlayId);
            return 0;
        });
        ISessionPlayTransaction? escapedWriter = null;
        f.Store().Execute(OwnerScope.LocalSingleUser, Fixture.Id, tx => {
            Assert.IsTrue(tx.CanProveNoWriteAttempted);
            Assert.IsFalse(tx.AsReadOnly() is ISessionPlayTransaction);
            escapedWriter = tx;
            return 0;
        });
        string bytes = f.JournalBytes();
        Assert.AreEqual("journal-transaction-closed", Assert.ThrowsExactly<SessionPlayException>(
            () => escapedReader!.ReadOrigin()).Failure.Code);
        Assert.AreEqual("journal-transaction-closed", Assert.ThrowsExactly<SessionPlayException>(
            () => escapedWriter!.Prepare(intent)).Failure.Code);
        Assert.AreEqual("journal-transaction-closed", Assert.ThrowsExactly<SessionPlayException>(
            () => _ = escapedWriter!.CanProveNoWriteAttempted).Failure.Code);
        Assert.AreEqual("journal-transaction-closed", Assert.ThrowsExactly<SessionPlayException>(
            () => escapedWriter!.CanReconcilePreparedLocal(new(1, intent, null))).Failure.Code);
        Assert.AreEqual(bytes, f.JournalBytes());
    }

    [TestMethod]
    public void Prepare_rejects_foreign_scope_before_writing_and_write_attempt_evidence_is_sticky()
    {
        using var f = new Fixture();
        var request = LocalRequest(f.Frame(), "scope", "note");
        var intent = StoredIntent(request, false);
        f.Store().Execute(OwnerScope.LocalSingleUser, Fixture.Id, tx => {
            var foreign = intent with { Events = [intent.Events[0] with { ActorId = "other" }] };
            Assert.AreEqual("operation-owner-character-mismatch", Assert.ThrowsExactly<SessionPlayException>(
                () => tx.Prepare(foreign)).Failure.Code);
            Assert.IsTrue(tx.CanProveNoWriteAttempted);
            Assert.AreEqual(0, tx.ReadOperations().Count);
            var prepared = tx.Prepare(intent);
            Assert.IsFalse(tx.CanProveNoWriteAttempted);
            // Obstruct the real result destination. Write marks its attempt before even
            // the journal layout check; that validation failure cannot reset the evidence.
            string path = Directory.EnumerateFiles(f.DirectoryPath, "000001.intent.json", SearchOption.AllDirectories).Single();
            Directory.CreateDirectory(path.Replace(".intent.json", ".result.json", StringComparison.Ordinal));
            var result = new SessionPlayOperationResult(intent.OperationId, intent.PayloadDigest, null, null,
                SessionPlayFailures.Invalid("test-rejection"), intent.PreparedAtUtc);
            Assert.AreEqual("unexpected-journal-subdirectory", Assert.ThrowsExactly<SessionPlayException>(
                () => tx.Complete(prepared, result)).Failure.Code);
            Assert.IsFalse(tx.CanProveNoWriteAttempted);
            return 0;
        });
        f.RemovePublicationObstacle();
        Assert.IsNull(f.Stored().Single().Result);
        var recovered = f.Play().RecoverCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, intent.OperationId);
        Assert.IsNull(recovered.Failure, recovered.Failure?.Code);
        Assert.IsNull(recovered.Payload!.Failure);
        AssertOriginal(f, request, false, f.Stored().Single());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Rejected_local_result_cannot_be_replaced_by_a_late_success(bool sync)
    {
        using var f = new Fixture("indirect-single");
        var frame = f.Frame(); var request = LocalRequest(frame, "rejected", "indirect-single");
        var source = f.Source(); source.FailRead = 3;
        AssertLocalNotApplied(Dispatch(f.Play(source), request, sync), "indirect-single", request.OperationId!);
        var stored = f.Stored().Single();
        string bytes = f.JournalBytes();
        var error = Assert.ThrowsExactly<SessionPlayException>(() => f.Store().Execute(OwnerScope.LocalSingleUser, Fixture.Id,
            tx => { tx.Complete(stored with { Result = null }, stored.Result! with { Failure = null, Snapshot = frame }); return 0; }));
        Assert.AreEqual("operation-completion-divergence", error.Failure.Code);
        Assert.AreEqual(bytes, f.JournalBytes());
        AssertOriginal(f, request, sync, stored);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Unknown_and_provider_events_never_gain_local_no_effect_evidence(bool sync)
    {
        using var f = new Fixture();
        var request = Request(f.Frame(), "unknown", "future.provider.operation", new Dictionary<string, RulesetCapabilityValue>());
        var source = f.Source(); source.FailRead = 2;
        Assert.AreEqual("journal-io-recover-original-operation", DispatchBeforePrepare(f.Play(source), request, sync)!.Code);
        Assert.IsNull(f.Stored().Single().Result);
        string bytes = f.JournalBytes();
        Assert.AreEqual("local-operation-prepared-outcome-uncertain", f.Play().RecoverCharacterOperation(
            OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!).Failure!.Code);
        Assert.AreEqual(bytes, f.JournalBytes());

        var provider = request with { Events = [request.Events[0] with { ProviderId = "provider" }] };
        Assert.AreEqual("invalid-event-binding-metadata", DispatchBeforePrepare(f.Play(), provider, sync)!.Code);
        Assert.AreEqual(bytes, f.JournalBytes());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Existing_condition_codes_survive_source_failure_and_old_prepared_recovery(bool sync)
    {
        using var f = new Fixture();
        // The failure is before reduction; this test deliberately needs no condition capability.
        var request = Request(f.Frame(), "condition", SessionPlayConditionCommand5412.EventType,
            new Dictionary<string, RulesetCapabilityValue>());
        var source = f.Source(); source.FailRead = 2;
        var failure = Dispatch(f.Play(source), request, sync);
        Assert.AreEqual("condition-operation-not-applied", failure!.Code);
        Assert.AreEqual(SessionOperationRetryClasses.ContinueWithCurrentState, failure.Recovery.RetryClass);
        AssertOriginal(f, request, sync, f.Stored().Single());
        var pendingRequest = request with { OperationId = "old-condition" };
        f.Store().Execute(OwnerScope.LocalSingleUser, Fixture.Id, tx => tx.Prepare(StoredIntent(pendingRequest, sync)));
        string bytes = f.JournalBytes();
        Assert.AreEqual("condition-prepared-outcome-uncertain", f.Play().RecoverCharacterOperation(
            OwnerScope.LocalSingleUser, Fixture.Id, pendingRequest.OperationId).Failure!.Code);
        Assert.AreEqual(bytes, f.JournalBytes());
    }

    [TestMethod]
    public void A_store_without_write_attempt_proof_does_not_claim_a_before_prepare_no_effect_result()
    {
        using var f = new Fixture();
        var request = LocalRequest(f.Frame(), "unproven", "note");
        var source = f.Source(); source.FailRead = 1;
        Assert.AreEqual("journal-io-recover-original-operation", DispatchBeforePrepare(
            f.Play(source, new FaultStore(f.Store(), "none", f.DirectoryPath)), request, false)!.Code);
        Assert.AreEqual(0, f.Stored().Count);
    }

    [TestMethod]
    public void Retained_temporary_bytes_are_not_erased_or_treated_as_no_write_evidence_after_reopen()
    {
        using var f = new Fixture();
        var request = LocalRequest(f.Frame(), "prior-write", "empty");
        string origin = Directory.EnumerateFiles(f.DirectoryPath, "origin.json", SearchOption.AllDirectories).Single();
        string pending = Path.Combine(Path.GetDirectoryName(origin)!, ".pending-prior.tmp");
        File.WriteAllText(pending, "Uncertain bytes from a prior write");
        string bytes = f.JournalBytes();
        var source = f.Source(); source.FailRead = 1;
        Assert.AreEqual("journal-io-recover-original-operation", DispatchBeforePrepare(f.Play(source), request, false)!.Code);
        f.Store().Execute(OwnerScope.LocalSingleUser, Fixture.Id, tx => {
            Assert.IsFalse(tx.CanProveNoWriteAttempted);
            return 0;
        });
        Assert.AreEqual(bytes, f.JournalBytes());
        Assert.AreEqual(0, f.Stored().Count);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Attributed_recovery_fences_are_never_reclassified_as_local_no_effect(bool sync)
    {
        foreach (int read in new[] { 1, 2, 3 })
        {
            using var f = new Fixture("indirect-area");
            var request = LocalRequest(f.Frame(), "fenced-cast", "indirect-area");
            var source = f.Source(); source.FailRead = read; source.Fault = "pending";
            var failure = DispatchBeforePrepare(f.Play(source), request, sync);
            Assert.AreEqual("natural-recovery-requires-original-recovery", failure!.Code);
            Assert.AreEqual("pending-recovery", failure.OperationId);
            if (read == 1) Assert.AreEqual(0, f.Stored().Count);
            else
            {
                Assert.IsNull(f.Stored().Single().Result);
                Assert.AreEqual("casting-prepared-outcome-uncertain", f.Play().RecoverCharacterOperation(
                    OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!).Failure!.Code);
            }
        }
    }

    [TestMethod]
    [DataRow("provider-outcome-uncertain")]
    [DataRow("casting-prepared-outcome-uncertain")]
    [DataRow("condition-prepared-outcome-uncertain")]
    [DataRow("session-initial-source-capture-recovery-required")]
    [DataRow("session-continuation-custody-unavailable")]
    [DataRow("session-current-source-admission-unavailable")]
    [DataRow("session-imported-current-context-changed")]
    [DataRow("future-authority-unavailable")]
    public void Unattributed_authority_failures_keep_their_recovery_contract(string code)
    {
        foreach (bool sync in new[] { false, true })
        foreach (int read in new[] { 1, 2, 3 })
        {
            using var f = new Fixture("indirect-area");
            var request = LocalRequest(f.Frame(), "authority-fence", "indirect-area");
            var source = f.Source(); source.FailRead = read; source.Fault = "typed";
            source.TypedFailure = SessionPlayFailures.Unavailable(code);
            var failure = DispatchBeforePrepare(f.Play(source), request, sync);
            Assert.AreEqual(Digest(source.TypedFailure), Digest(failure));
            if (read == 1) Assert.AreEqual(0, f.Stored().Count);
            else Assert.IsNull(f.Stored().Single().Result);
        }
    }

    [TestMethod]
    public void Normalized_owner_scope_keeps_literal_actor_binding_and_legacy_results_readable()
    {
        using var f = new Fixture(owner: new OwnerScope("  OwNeR-A  "));
        var frame = f.Frame();
        var request = LocalRequest(frame, "normalized", "note");
        request = request with { Events = [request.Events[0] with { ActorId = f.Owner.NormalizedValue }] };
        var first = f.Play().ApplyCharacterPatches(f.Owner, Fixture.Id, request);
        Assert.IsNull(first.Failure, first.Failure?.Code);
        Assert.AreEqual(Digest(first.Payload), Digest(f.Play().ApplyCharacterPatches(new OwnerScope("owner-a"),
            Fixture.Id, request).Payload));
        var inspected = f.Play().InspectCharacterOperation(f.Owner, Fixture.Id, request);
        Assert.AreEqual(SessionPlayLookupStatus.Completed, inspected.Payload!.Status);

        // The base reducer binds literal actor bytes; OwnerScope normalization must not
        // rewrite an event's actor or digest, including old imports with rejected actors.
        var foreign = LocalRequest(frame, "old-rejected-actor", "note");
        var intent = StoredIntent(foreign, false);
        var rejection = new SessionPlayOperationResult(intent.OperationId, intent.PayloadDigest, null, null,
            SessionPlayFailures.Conflict("event-owner-overlay-mismatch") with { OperationId = intent.OperationId }, intent.PreparedAtUtc);
        WriteLegacyRecord(f, "000002.intent.json", intent);
        WriteLegacyRecord(f, "000002.result.json", rejection);
        string bytes = f.JournalBytes();
        Assert.AreEqual(rejection.Failure!.Code, f.Play().ApplyCharacterPatches(f.Owner, Fixture.Id, foreign).Failure!.Code);
        Assert.AreEqual(Digest(rejection), Digest(f.Play().RecoverCharacterOperation(
            f.Owner, Fixture.Id, foreign.OperationId!).Payload));
        Assert.AreEqual(bytes, f.JournalBytes());
    }

    [TestMethod]
    public void Native_core_lookup_exposes_durable_no_effect_inside_the_completed_result()
    {
        using var f = new Fixture("indirect-single");
        var request = LocalRequest(f.Frame(), "native-result", "indirect-single");
        var source = f.Source(); source.FailRead = 3;
        AssertLocalNotApplied(Dispatch(f.Play(source), request, false), "indirect-single", request.OperationId!);
        var lookup = f.Play().InspectCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, request);
        Assert.IsNull(lookup.Failure);
        Assert.AreEqual(SessionPlayLookupStatus.Completed, lookup.Payload!.Status);
        AssertLocalNotApplied(lookup.Payload.Result!.Failure, "indirect-single", request.OperationId!);
        var recovered = f.Play().RecoverCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!);
        Assert.IsNull(recovered.Failure);
        AssertLocalNotApplied(recovered.Payload!.Failure, "indirect-single", request.OperationId!);
        Assert.IsNull(recovered.Payload.Snapshot);
        AssertNext(f, 0, 0);
    }

    private static void WriteLegacyRecord<T>(Fixture f, string name, T payload)
    {
        string origin = Directory.EnumerateFiles(f.DirectoryPath, "origin.json", SearchOption.AllDirectories).Single();
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(origin)!, name), System.Text.Json.JsonSerializer.Serialize(
            new { Schema = "chummer.session.local-journal/v1", Digest = Digest(payload), Payload = payload }, Json));
    }

    private static SessionPlayOperation StoredIntent(SessionPatchRequest request, bool sync)
    {
        string kind = sync ? "sync" : "apply";
        var events = request.Events.Select(e => e with { Payload = e.Payload.OrderBy(p => p.Key, StringComparer.Ordinal)
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal) }).ToArray();
        if (sync) events = events.OrderBy(e => e.Sequence).ThenBy(e => e.EventId, StringComparer.Ordinal).ToArray();
        return new(request.OperationId!, OperationDigest(kind, request.OverlayId, request.BaseCharacterVersion, events, null),
            kind, request.OverlayId, request.BaseCharacterVersion, events, null, DateTimeOffset.UnixEpoch);
    }
}
