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
    public static IEnumerable<object[]> LocalRoutes()
    {
        foreach (string route in new[] { "direct", "indirect-single", "indirect-area", "note", "tracker", "batch", "empty" })
            foreach (bool sync in new[] { false, true }) yield return [route, sync];
    }

    [TestMethod]
    [DynamicData(nameof(LocalRoutes), DynamicDataSourceType.Method)]
    public void Local_routes_keep_the_original_one_time_result_after_reopen(string route, bool sync)
    {
        using var f = new Fixture(route);
        var request = LocalRequest(f.Frame(), "original", route);
        if (route is "direct" or "indirect-single" or "indirect-area")
        {
            var preview = f.Play().PreviewCharacterCasting(OwnerScope.LocalSingleUser, Fixture.Id, request);
            Assert.IsNull(preview.Failure, preview.Failure?.Code);
            Assert.AreEqual(0, f.Stored().Count);
            AssertLocalEffect(f.Frame(), route, false);
            if (route != "direct")
            {
                Assert.AreEqual(route, preview.Payload!.Outcome!.Indirect!.Kind);
                Assert.AreEqual(route == "indirect-area" ? 2 : 1, preview.Payload.Outcome.Indirect.Targets.Count);
                Assert.IsTrue(preview.Payload.Outcome.Indirect.Targets.All(t => t.Boxes > 0));
            }
        }
        Assert.IsNull(Dispatch(f.Play(), request, sync));
        var original = f.Stored().Single();
        AssertLocalEffect(f.Frame(), route, true);
        AssertOriginal(f, request, sync, original);
        if (sync)
        {
            Assert.AreEqual(request.Events.Count, original.Result!.Sync!.Replay.AcceptedEventCount);
            Assert.AreEqual(0, original.Result.Sync.Replay.ReplayedEventCount);
        }
    }

    [TestMethod]
    [DynamicData(nameof(LocalRoutes), DynamicDataSourceType.Method)]
    public void A_proven_read_failure_before_any_write_does_not_create_an_operation(string route, bool sync)
    {
        foreach (bool existingOrigin in new[] { false, true })
        {
            using var f = new Fixture(route);
            var request = LocalRequest(existingOrigin ? f.Frame() : f.InitialFrame(), "no-write", route);
            var source = f.Source(); source.FailRead = 1;
            var result = DispatchBeforePrepare(f.Play(source), request, sync);
            AssertLocalNotApplied(result, route, request.OperationId!);
            Assert.AreEqual(0, f.Stored().Count);
            Assert.AreEqual(SessionPlayLookupStatus.NotFound, f.Play().InspectCharacterOperation(
                OwnerScope.LocalSingleUser, Fixture.Id, request).Payload!.Status);
            Assert.AreEqual("operation-not-prepared", f.Play().RecoverCharacterOperation(
                OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!).Failure!.Code);
            // No invented receipt consumed the identity: the first actual dispatch still works once.
            Assert.IsNull(Dispatch(f.Play(), request, sync));
            AssertOriginal(f, request, sync, f.Stored().Single());
            AssertLocalEffect(f.Frame(), route, true);
        }
    }

    [TestMethod]
    [DynamicData(nameof(LocalRoutes), DynamicDataSourceType.Method)]
    public void Fresh_local_candidate_read_failures_are_terminal_no_effect_results(string route, bool sync)
    {
        foreach (bool scoped in new[] { false, true })
        foreach (int read in new[] { 2, 3 })
        foreach (string fault in new[] { "io", "access", "unavailable", "json", "xml", "argument", "invalid-operation" })
        {
            using var f = new Fixture(route);
            var request = LocalRequest(f.Frame(), "interrupted", route);
            var source = f.Source(scoped); source.FailRead = read; source.Fault = fault;
            AssertLocalNotApplied(Dispatch(f.Play(source), request, sync), route, request.OperationId!);
            Assert.AreEqual(read, source.Reads);
            var original = f.Stored().Single();
            Assert.IsNull(original.Result!.Snapshot);
            AssertLocalNotApplied(original.Result.Failure, route, request.OperationId!);
            AssertOriginal(f, request, sync, original);
            AssertLocalEffect(f.Frame(), route, false);
            if (sync)
            {
                Assert.AreEqual(0, original.Result.Sync!.Replay.AcceptedEventCount);
                Assert.AreEqual(0, original.Result.Sync.Replay.ReplayedEventCount);
                Assert.IsTrue(original.Result.Sync.Replay.ManualResolutionRequired);
                Assert.AreEqual("local-replica", original.Result.Sync.Transport);
                Assert.AreEqual(original.Result.Failure!.Code, original.Result.Sync.Conflicts.Single().Kind);
                Assert.IsNull(original.Result.Sync.ServerCursor);
            }
            var alteredVersion = request.BaseCharacterVersion with { VersionId = "2" };
            var altered = request with { BaseCharacterVersion = alteredVersion,
                Events = request.Events.Select(e => e with { BaseCharacterVersion = alteredVersion }).ToArray() };
            Assert.AreEqual("operation-payload-mismatch", DispatchBeforePrepare(f.Play(), altered, sync)!.Code);
            Assert.IsNull(Dispatch(f.Play(), LocalRequest(f.Frame(), "later", route), sync));
            AssertLocalEffect(f.Frame(), route, true);
            Assert.AreEqual(Digest(original), Digest(f.Stored()[0]));
        }
    }

    [TestMethod]
    [DynamicData(nameof(LocalRoutes), DynamicDataSourceType.Method)]
    public void Observation_open_and_journal_read_share_the_local_candidate_boundary(string route, bool sync)
    {
        foreach (string fault in new[] { "begin", "read-after-prepare" })
        {
            using var f = new Fixture(route);
            var request = LocalRequest(f.Frame(), "observation", route);
            var source = f.Source(); source.Fault = fault;
            var store = fault == "begin" ? (ISessionPlayStore)f.Store() : new FaultStore(f.Store(), fault, f.DirectoryPath);
            AssertLocalNotApplied(Dispatch(f.Play(source, store), request, sync), route, request.OperationId!);
            AssertOriginal(f, request, sync, f.Stored().Single());
            AssertLocalEffect(f.Frame(), route, false);
        }
    }

    [TestMethod]
    [DynamicData(nameof(LocalRoutes), DynamicDataSourceType.Method)]
    public void Interrupted_publication_requires_evidence_before_reconciling_a_pure_local_batch(string route, bool sync)
    {
        foreach (string fault in new[] { "after-prepare", "before-complete", "during-complete" })
        foreach (bool reject in new[] { false, true })
        {
            using var f = new Fixture(route);
            var request = LocalRequest(f.Frame(), "uncertain", route);
            var source = f.Source(); source.FailRead = reject ? 3 : 0;
            var failure = DispatchBeforePrepare(f.Play(source, new FaultStore(f.Store(), fault, f.DirectoryPath)), request, sync);
            Assert.AreEqual(fault == "during-complete" ? "unexpected-journal-subdirectory"
                : "journal-io-recover-original-operation", failure!.Code);
            var original = f.Stored().Single();
            Assert.IsNull(original.Result);
            f.RemovePublicationObstacle();
            string bytes = f.JournalBytes();
            if (route is "note" or "tracker" or "batch" or "empty")
            {
                // A failed observation cannot turn the old intent into a no-effect receipt.
                var unavailable = f.Source(); unavailable.FailRead = 1;
                Assert.AreEqual("journal-io-recover-original-operation", f.Play(unavailable).RecoverCharacterOperation(
                    OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!).Failure!.Code);
                Assert.AreEqual(bytes, f.JournalBytes());
                Assert.IsNull(f.Stored().Single().Result);
                // With healthy source and the exact v1 layout, the result file is the only
                // possible local publication. Reconciliation derives it once from history.
                Assert.IsNull(Dispatch(f.Play(), request, sync));
                AssertOriginal(f, request, sync, f.Stored().Single());
                AssertLocalEffect(f.Frame(), route, true);
                continue;
            }
            // Mechanical commands retain their existing specialized recovery boundary.
            var healthy = f.Source();
            Assert.AreEqual(UncertainCode(route), DispatchBeforePrepare(f.Play(healthy), request, sync)!.Code);
            Assert.AreEqual(0, healthy.Reads);
            var broken = f.Source(); broken.FailRead = 1;
            var recovery = f.Play(broken).RecoverCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!);
            Assert.AreEqual(UncertainCode(route), recovery.Failure!.Code);
            Assert.AreEqual(0, broken.Reads);
            var inspection = f.Play().InspectCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, request);
            if (sync)
            {
                // This lookup takes a patch request. A sync batch with the same ID has a different digest.
                Assert.AreEqual("operation-payload-mismatch", inspection.Failure?.Code);
                Assert.IsNull(inspection.Payload);
                Assert.IsNull(f.Stored().Single().Result);
            }
            else
            {
                Assert.IsNull(inspection.Failure);
                Assert.AreEqual(SessionPlayLookupStatus.PreparedOnly, inspection.Payload!.Status);
            }
            Assert.AreEqual("pending-operation-requires-recovery", f.Play().GetCharacterProjection(
                OwnerScope.LocalSingleUser, Fixture.Id).Failure!.Code);
            Assert.AreEqual(bytes, f.JournalBytes());
            Assert.AreEqual(Digest(original), Digest(f.Stored().Single()));
        }
    }

    [TestMethod]
    [DynamicData(nameof(LocalRoutes), DynamicDataSourceType.Method)]
    public void Lost_local_success_or_rejection_response_returns_the_exact_committed_result(string route, bool sync)
    {
        foreach (bool reject in new[] { false, true })
        {
            using var f = new Fixture(route);
            var request = LocalRequest(f.Frame(), "lost-response", route);
            var source = f.Source(); source.FailRead = reject ? 3 : 0;
            Assert.AreEqual("journal-io-recover-original-operation", DispatchBeforePrepare(
                f.Play(source, new FaultStore(f.Store(), "after-complete", f.DirectoryPath)), request, sync)!.Code);
            var original = f.Stored().Single();
            Assert.IsNotNull(original.Result);
            if (reject) AssertLocalNotApplied(original.Result.Failure, route, request.OperationId!);
            else Assert.IsNull(original.Result.Failure);
            AssertOriginal(f, request, sync, original);
            AssertLocalEffect(f.Frame(), route, !reject);
        }
    }

    [TestMethod]
    [DataRow("note")]
    [DataRow("tracker")]
    [DataRow("batch")]
    [DataRow("empty")]
    public void Legacy_v1_pure_intents_reconcile_once_from_exact_files_and_current_authority(string route)
    {
        foreach (bool sync in new[] { false, true })
        {
            using var f = new Fixture();
            var request = LocalRequest(f.Frame(), "legacy", route);
            var intent = StoredIntent(request, sync);
            WriteLegacyRecord(f, "000001.intent.json", intent);
            var before = f.Stored().Single();
            var recovered = f.Play().RecoverCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, intent.OperationId);
            Assert.IsNull(recovered.Failure, recovered.Failure?.Code);
            Assert.IsNull(recovered.Payload!.Failure);
            Assert.AreEqual(Digest(before.Intent), Digest(f.Stored().Single().Intent));
            AssertOriginal(f, request, sync, f.Stored().Single());
            AssertLocalEffect(f.Frame(), route, true);
            AssertNext(f, 0, route is "tracker" or "batch" ? 2 : 0);
        }
    }

    [TestMethod]
    public void Reconciliation_holds_its_new_authority_observation_through_result_publication()
    {
        using var f = new Fixture();
        var request = LocalRequest(f.Frame(), "legacy-observation", "tracker");
        WriteLegacyRecord(f, "000001.intent.json", StoredIntent(request, false));
        var source = f.Source(scoped: true);
        int completions = 0;
        var store = new FaultStore(f.Store(), "observe-complete", f.DirectoryPath, () => {
            Assert.AreEqual(1, source.ActiveObservations);
            completions++;
        });
        var recovered = f.Play(source, store).RecoverCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!);
        Assert.IsNull(recovered.Failure, recovered.Failure?.Code);
        Assert.IsNull(recovered.Payload!.Failure);
        Assert.AreEqual(1, completions);
        Assert.AreEqual(0, source.ActiveObservations);
        AssertOriginal(f, request, false, f.Stored().Single());
        AssertLocalEffect(f.Frame(), "tracker", true);
    }

    [TestMethod]
    public void Recovered_sync_deduplicates_an_event_already_published_by_an_earlier_operation()
    {
        using var f = new Fixture();
        var first = LocalRequest(f.Frame(), "first-tracker", "tracker");
        Assert.IsNull(Dispatch(f.Play(), first, false));
        var repeated = first with { OperationId = "legacy-repeated-event" };
        WriteLegacyRecord(f, "000002.intent.json", StoredIntent(repeated, true));
        var recovered = f.Play().RecoverCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, repeated.OperationId);
        Assert.IsNull(recovered.Failure, recovered.Failure?.Code);
        Assert.IsNull(recovered.Payload!.Failure);
        Assert.AreEqual(0, recovered.Payload.Sync!.Replay.AcceptedEventCount);
        Assert.AreEqual(1, recovered.Payload.Sync.Replay.ReplayedEventCount);
        AssertLocalEffect(f.Frame(), "tracker", true);
        string bytes = f.JournalBytes();
        Assert.IsNull(Dispatch(f.Play(), repeated, true));
        Assert.AreEqual(Digest(recovered.Payload), Digest(f.Play().RecoverCharacterOperation(
            OwnerScope.LocalSingleUser, Fixture.Id, repeated.OperationId).Payload));
        Assert.AreEqual(bytes, f.JournalBytes());
        Assert.AreEqual(2, f.Stored().Count);
    }

    [TestMethod]
    [DataRow("kind", "invalid-operation-shape")]
    [DataRow("digest", "journal-intent-payload-divergence")]
    public void Legacy_empty_intents_require_the_original_local_kind_and_canonical_digest(string altered, string expected)
    {
        using var f = new Fixture();
        var request = LocalRequest(f.Frame(), "legacy-empty", "empty");
        var intent = StoredIntent(request, false);
        intent = altered == "kind" ? intent with { Kind = "future-external-command" }
            : intent with { PayloadDigest = "invalid-old-payload-digest" };
        WriteLegacyRecord(f, "000001.intent.json", intent);
        string bytes = f.JournalBytes();
        var source = f.Source();
        Assert.AreEqual(expected, f.Play(source).RecoverCharacterOperation(
            OwnerScope.LocalSingleUser, Fixture.Id, intent.OperationId).Failure!.Code);
        Assert.AreEqual(0, source.Reads);
        Assert.IsNull(f.Stored().Single().Result);
        Assert.AreEqual(bytes, f.JournalBytes());
    }

    [TestMethod]
    [DataRow("note")]
    [DataRow("tracker")]
    [DataRow("empty")]
    public void Legacy_local_authority_failures_never_become_no_effect_receipts(string route)
    {
        foreach (string fault in new[] { "io", "owner", "revision", "unavailable" })
        foreach (int read in new[] { 1, 2 })
        {
            using var f = new Fixture();
            var request = LocalRequest(f.Frame(), "legacy-fenced", route);
            WriteLegacyRecord(f, "000001.intent.json", StoredIntent(request, false));
            string bytes = f.JournalBytes();
            var source = f.Source(); source.FailRead = read; source.Fault = fault;
            var recovered = f.Play(source).RecoverCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!);
            Assert.IsNotNull(recovered.Failure);
            Assert.AreEqual(fault switch { "io" => "journal-io-recover-original-operation",
                "owner" => "resolved-owner-character-edition-mismatch",
                "revision" => "calendar-continuation-pending-operation", _ => "source-unavailable" }, recovered.Failure.Code);
            Assert.IsNull(f.Stored().Single().Result);
            Assert.AreEqual(bytes, f.JournalBytes());
            Assert.IsNull(Dispatch(f.Play(), request, false));
            AssertOriginal(f, request, false, f.Stored().Single());
            AssertLocalEffect(f.Frame(), route, true);
        }
    }

    [TestMethod]
    [DataRow(".pending-prior.tmp")]
    [DataRow("future-publication.json")]
    [DataRow("000001.transfer-intent.json")]
    public void Additional_durable_entries_keep_old_local_intents_ambiguous(string name)
    {
        foreach (string route in new[] { "note", "tracker", "empty" })
        {
            using var f = new Fixture();
            var request = LocalRequest(f.Frame(), "ambiguous", route);
            WriteLegacyRecord(f, "000001.intent.json", StoredIntent(request, false));
            string origin = Directory.EnumerateFiles(f.DirectoryPath, "origin.json", SearchOption.AllDirectories).Single();
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(origin)!, name), "Retained uncertain publication");
            string bytes = f.JournalBytes();
            var source = f.Source(); source.FailRead = 1;
            Assert.AreEqual("local-operation-prepared-outcome-uncertain", f.Play(source).RecoverCharacterOperation(
                OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!).Failure!.Code);
            Assert.AreEqual("local-operation-prepared-outcome-uncertain", DispatchBeforePrepare(f.Play(source), request, false)!.Code);
            Assert.AreEqual(0, source.Reads);
            Assert.IsNull(f.Stored().Single().Result);
            Assert.AreEqual(bytes, f.JournalBytes());
        }
    }

    [TestMethod]
    public void Stores_without_prepared_reconciliation_evidence_and_foreign_legacy_actors_fail_closed()
    {
        using var f = new Fixture();
        var request = LocalRequest(f.Frame(), "unproven-legacy", "note");
        WriteLegacyRecord(f, "000001.intent.json", StoredIntent(request, false));
        string bytes = f.JournalBytes();
        Assert.AreEqual("local-operation-prepared-outcome-uncertain", f.Play(store: new FaultStore(f.Store(), "none", f.DirectoryPath))
            .RecoverCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!).Failure!.Code);
        Assert.AreEqual(bytes, f.JournalBytes());
        var foreign = request with { Events = [request.Events[0] with { ActorId = "other" }] };
        WriteLegacyRecord(f, "000001.intent.json", StoredIntent(foreign, false));
        bytes = f.JournalBytes();
        Assert.AreEqual("operation-owner-character-mismatch", f.Play().RecoverCharacterOperation(
            OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!).Failure!.Code);
        Assert.IsNull(f.Stored().Single().Result);
        Assert.AreEqual(bytes, f.JournalBytes());
    }

    [TestMethod]
    [DataRow("note", "provider", "local-operation-prepared-outcome-uncertain")]
    [DataRow("future.external.operation", "", "local-operation-prepared-outcome-uncertain")]
    [DataRow(SessionRccConfiguration.EventType, "", "rcc-typed-recovery-required")]
    [DataRow(SessionPlayConditionCommand5412.EventType, "", "condition-prepared-outcome-uncertain")]
    [DataRow(SessionPlayEventTypes.ElementalFollowup, "", "elemental-followup-prepared-outcome-uncertain")]
    [DataRow(SessionPlayEventTypes.MagicCapabilitiesAdopt, "", "magic-adoption-prepared-outcome-uncertain")]
    [DataRow(SessionPlayAmmunitionUpgrade11207.EventType, "", "ammunition-adoption-prepared-outcome-uncertain")]
    [DataRow(SessionPlayEventTypes.IndirectSpellCast, "", "casting-prepared-outcome-uncertain")]
    [DataRow(SessionPlayEventTypes.SustainingApply, "", "sustaining-prepared-outcome-uncertain")]
    public void Legacy_external_unknown_and_mechanical_intents_preserve_specialized_refusals(string type, string provider, string expected)
    {
        using var f = new Fixture();
        var request = LocalRequest(f.Frame(), "legacy-special", "note");
        var envelope = request.Events[0] with { EventType = type == "note" ? SessionEventTypes.NoteAppend : type,
            ProviderId = provider.Length == 0 ? null : provider };
        WriteLegacyRecord(f, "000001.intent.json", StoredIntent(request with { Events = [envelope] }, false));
        string bytes = f.JournalBytes();
        var source = f.Source(); source.FailRead = 1;
        Assert.AreEqual(expected, f.Play(source).RecoverCharacterOperation(
            OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!).Failure!.Code);
        Assert.AreEqual(0, source.Reads);
        Assert.IsNull(f.Stored().Single().Result);
        Assert.AreEqual(bytes, f.JournalBytes());
    }

    [TestMethod]
    [DynamicData(nameof(LocalRoutes), DynamicDataSourceType.Method)]
    public void Local_candidate_failures_keep_authority_fences_as_conflicts(string route, bool sync)
    {
        foreach (string fault in new[] { "owner", "revision" })
        {
            using var f = new Fixture(route);
            var request = LocalRequest(f.Frame(), "fenced", route);
            var source = f.Source(); source.FailRead = 3; source.Fault = fault;
            var failure = Dispatch(f.Play(source), request, sync);
            Assert.IsNotNull(failure);
            Assert.AreEqual("conflict", failure.Kind);
            Assert.AreEqual(fault == "owner" ? "resolved-owner-character-edition-mismatch"
                : "calendar-continuation-pending-operation", failure.Code);
            AssertOriginal(f, request, sync, f.Stored().Single());
            AssertLocalEffect(f.Frame(), route, false);
        }
    }

    [TestMethod]
    [DynamicData(nameof(LocalRoutes), DynamicDataSourceType.Method)]
    public void An_unreadable_committed_result_is_uncertain_until_the_original_can_be_read(string route, bool sync)
    {
        foreach (bool reject in new[] { false, true })
        {
            using var f = new Fixture(route);
            var request = LocalRequest(f.Frame(), "unreadable-result", route);
            var source = f.Source(); source.FailRead = reject ? 3 : 0;
            Dispatch(f.Play(source), request, sync);
            var original = f.Stored().Single();
            Assert.IsNotNull(original.Result);
            string path = Directory.EnumerateFiles(f.DirectoryPath, "000001.result.json", SearchOption.AllDirectories).Single();
            var healthy = f.Source();
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.AreEqual("journal-io-recover-original-operation", DispatchBeforePrepare(f.Play(healthy), request, sync)!.Code);
                Assert.AreEqual("journal-io-recover-original-operation", f.Play(healthy).RecoverCharacterOperation(
                    OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!).Failure!.Code);
                Assert.AreEqual(0, healthy.Reads, "A missing receipt read is not permission to dispatch again.");
            }
            AssertOriginal(f, request, sync, original);
            AssertLocalEffect(f.Frame(), route, !reject);
        }
    }

    private static SessionPlayFailure? DispatchBeforePrepare(DurableSessionPlayService play, SessionPatchRequest request, bool sync)
        => sync ? play.SyncCharacterLedger(OwnerScope.LocalSingleUser, Fixture.Id,
            new(request.OverlayId, request.BaseCharacterVersion, request.Events) { OperationId = request.OperationId }).Failure
            : play.ApplyCharacterPatches(OwnerScope.LocalSingleUser, Fixture.Id, request).Failure;

    private static string UncertainCode(string route) => route is "direct" or "indirect-single" or "indirect-area"
        ? "casting-prepared-outcome-uncertain" : "local-operation-prepared-outcome-uncertain";

    private static void AssertLocalNotApplied(SessionPlayFailure? failure, string route, string operationId)
    {
        Assert.IsNotNull(failure);
        Assert.AreEqual(route == "direct" ? "casting-operation-not-applied" : "local-operation-not-applied", failure.Code);
        Assert.AreEqual(operationId, failure.OperationId);
        Assert.AreEqual(SessionOperationRetryClasses.ContinueWithCurrentState, failure.Recovery.RetryClass);
        Assert.IsFalse(failure.Recovery.Retriable);
        Assert.IsTrue(failure.Recovery.CanContinue);
        Assert.AreEqual(SessionOperationSafeActionIds.Continue, failure.Recovery.PrimaryAction!.ActionId);
    }

    private static void AssertOriginal(Fixture f, SessionPatchRequest request, bool sync, SessionPlayStoredOperation original)
    {
        string bytes = f.JournalBytes();
        var recovered = f.Play().RecoverCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!);
        Assert.IsNull(recovered.Failure, recovered.Failure?.Code);
        Assert.AreEqual(Digest(original.Result!), Digest(recovered.Payload!));
        var source = f.Source();
        if (sync)
        {
            var repeated = f.Play(source).SyncCharacterLedger(OwnerScope.LocalSingleUser, Fixture.Id,
                new(request.OverlayId, request.BaseCharacterVersion, request.Events) { OperationId = request.OperationId });
            Assert.IsNull(repeated.Failure, repeated.Failure?.Code);
            Assert.AreEqual(Digest(original.Result!.Sync!), Digest(repeated.Payload!));
        }
        else
        {
            var repeated = f.Play(source).ApplyCharacterPatches(OwnerScope.LocalSingleUser, Fixture.Id, request);
            Assert.AreEqual(original.Result!.Failure?.Code, repeated.Failure?.Code);
            if (original.Result.Snapshot is not null) Assert.AreEqual(Digest(original.Result.Snapshot), Digest(repeated.Payload!));
            var inspected = f.Play().InspectCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, request);
            Assert.AreEqual(SessionPlayLookupStatus.Completed, inspected.Payload!.Status);
        }
        Assert.AreEqual(0, source.Reads, "A completed identity cannot acquire a fresh observation or apply again.");
        Assert.AreEqual(bytes, f.JournalBytes());
        Assert.AreEqual(Digest(original), Digest(f.Stored().Single()));
    }

    private static void AssertLocalEffect(SessionOverlaySnapshot frame, string route, bool applied)
    {
        bool cast = route is "direct" or "indirect-single" or "indirect-area";
        AssertCast(frame, applied && cast ? 1 : 0, applied && (cast || route is "tracker" or "batch") ? 2 : 0);
        Assert.AreEqual(!applied || route == "empty" ? 0 : route == "batch" ? 2 : 1, frame.Play!.History.Count);
        Assert.AreEqual(0, frame.Trackers.Single(t => t.Definition.TrackerId == "physical").CurrentValue);
        if (applied && route is "indirect-single" or "indirect-area")
            Assert.AreEqual(route, frame.Play.Casting!.History.Single().Indirect!.Kind);
    }

    private static SessionPatchRequest LocalRequest(SessionOverlaySnapshot frame, string id, string route)
    {
        if (route == "empty") return new(frame.OverlayId, frame.BaseCharacterVersion, []) { OperationId = id };
        if (route == "note") return Request(frame, id, SessionEventTypes.NoteAppend,
            new Dictionary<string, RulesetCapabilityValue> { ["text"] = Text("Local note") });
        if (route == "tracker") return Request(frame, id, SessionEventTypes.TrackerIncrement,
            new Dictionary<string, RulesetCapabilityValue> { ["trackerId"] = Text("stun"), ["amount"] = Number(2) });
        if (route == "batch")
        {
            var first = LocalRequest(frame, id, "note");
            var next = LocalRequest(frame, id + "-tracker", "tracker").Events.Single() with {
                Sequence = first.Events[0].Sequence + 1, ParentEventId = first.Events[0].EventId };
            return first with { Events = [first.Events[0], next] };
        }
        var request = Cast(frame, id);
        if (route == "direct") return request;
        bool area = route == "indirect-area";
        RulesetCapabilityValue Row(string label) => new("list", Items: [Text(label), Number(area ? 0 : 4),
            Number(area ? 0 : 4), Number(area ? 0 : 1), Number(4), Number(6), Number(1)]);
        var payload = request.Events[0].Payload.ToDictionary(p => p.Key, p => p.Value);
        payload["rolls"] = new("list", Items: [Number(0), Number(3), Number(0), Number(0)]);
        payload["indirect"] = new("list", Items: [Text("Declared targets"), new("boolean", BooleanValue: true),
            new("list", Items: []), new("list", Items: area ? [Row("First"), Row("Second")] : [Row("First")])]);
        return request with { Events = [request.Events[0] with { EventType = SessionPlayEventTypes.IndirectSpellCast, Payload = payload }] };
    }
}
