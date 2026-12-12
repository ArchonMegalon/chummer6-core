using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using Chummer.Contracts.Trackers;
using Chummer.Infrastructure.Files;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Tests;

[TestClass]
public sealed partial class SessionPlayCastingRecoveryTests
{
    [TestMethod]
    public void Ordinary_direct_cast_preview_commit_reconcile_and_reopen_keep_one_cast()
    {
        using var f = new Fixture();
        var request = Cast(f.Frame(), "cast");
        var preview = f.Play().PreviewCharacterCasting(OwnerScope.LocalSingleUser, Fixture.Id, request);
        Assert.IsNull(preview.Failure, preview.Failure?.Code);
        Assert.AreEqual(2, preview.Payload!.Outcome!.DrainBoxes);
        Assert.AreEqual(2, preview.Payload.Outcome.NetHits);
        Assert.AreEqual(0, f.Stored().Count, "Preview cannot prepare a cast.");
        var first = f.Play().ApplyCharacterPatches(OwnerScope.LocalSingleUser, Fixture.Id, request);
        Assert.IsNull(first.Failure, first.Failure?.Code);
        var replay = f.Play().ApplyCharacterPatches(OwnerScope.LocalSingleUser, Fixture.Id, request);
        Assert.AreEqual(Digest(first.Payload!), Digest(replay.Payload!));
        Assert.AreEqual(Digest(first.Payload!), Digest(f.Play().RecoverCharacterOperation(
            OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!).Payload!.Snapshot!));
        AssertCast(f.Frame(), 1, 2);
        Assert.AreEqual(1, f.Stored().Count);
        AssertNext(f, 1, 2);
    }

    [TestMethod]
    [DataRow(false, false, 2, "io")]
    [DataRow(false, false, 3, "io")]
    [DataRow(false, true, 2, "io")]
    [DataRow(false, true, 3, "io")]
    [DataRow(true, false, 2, "io")]
    [DataRow(true, false, 3, "io")]
    [DataRow(true, true, 2, "io")]
    [DataRow(true, true, 3, "io")]
    [DataRow(false, false, 2, "unavailable")]
    [DataRow(false, false, 3, "unavailable")]
    [DataRow(false, true, 3, "access")]
    public void Definite_source_failure_before_publication_finishes_without_casting(bool sync, bool scoped, int read, string fault)
    {
        using var f = new Fixture();
        var request = Cast(f.Frame(), "interrupted");
        var source = f.Source(scoped);
        source.FailRead = read; source.Fault = fault;
        var failure = Dispatch(f.Play(source), request, sync);
        var retry = Dispatch(f.Play(), request, sync);
        var recovery = f.Play().RecoverCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!);
        var reopened = f.Play().GetCharacterProjection(OwnerScope.LocalSingleUser, Fixture.Id);
        Assert.IsNull(reopened.Failure, $"dispatch={failure?.Code}; same request={retry?.Code}; recovery={recovery.Failure?.Code}; reopen={reopened.Failure?.Code}");
        AssertNotApplied(failure);
        Assert.AreEqual(read, source.Reads);
        var original = f.Stored().Single();
        var sent = request.Events.Single();
        var retained = original.Intent.Events.Single();
        Assert.AreEqual(Digest(sent with { Payload = retained.Payload }), Digest(retained));
        Assert.AreEqual(sent.Payload.Count, retained.Payload.Count);
        foreach (var pair in sent.Payload) Assert.AreEqual(Digest(pair.Value), Digest(retained.Payload[pair.Key]));
        AssertNotApplied(original.Result!.Failure);
        Assert.IsNull(original.Result.Snapshot);
        Assert.AreEqual(request.OperationId, original.Result.Failure!.OperationId);
        if (sync) Assert.AreEqual(0, original.Result.Sync!.Replay.AcceptedEventCount);

        // All of these use new service/store instances over the same files.
        var healthy = f.Source();
        AssertNotApplied(Dispatch(f.Play(healthy), request, sync));
        Assert.AreEqual(0, healthy.Reads, "A completed identity must not cast again.");
        AssertNotApplied(f.Play().RecoverCharacterOperation(OwnerScope.LocalSingleUser,
            Fixture.Id, request.OperationId!).Payload!.Failure);
        if (!sync)
            Assert.AreEqual(SessionPlayLookupStatus.Completed, f.Play().InspectCharacterOperation(
                OwnerScope.LocalSingleUser, Fixture.Id, request).Payload!.Status);
        var altered = request with { Events = [request.Events[0] with { CreatedAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(1) }] };
        Assert.AreEqual("operation-payload-mismatch", Dispatch(f.Play(), altered, sync)!.Code);
        AssertCast(f.Frame(), 0, 0);
        AssertNext(f, 0, 0);
        Assert.AreEqual(Digest(original), Digest(f.Stored()[0]), "The original request/result stays immutable.");

        // A newly reviewed cast still works after the unrelated next Play action.
        Assert.IsNull(Dispatch(f.Play(), Cast(f.Frame(), "later-cast"), false));
        AssertCast(f.Frame(), 1, 2);
    }

    [TestMethod]
    public void Opening_the_unscoped_finish_observation_can_fail_without_stranding_a_cast()
    {
        using var f = new Fixture();
        var request = Cast(f.Frame(), "begin-failed");
        var source = f.Source(); source.Fault = "begin";
        AssertNotApplied(Dispatch(f.Play(source), request, false));
        AssertNotApplied(f.Stored().Single().Result!.Failure);
        AssertCast(f.Frame(), 0, 0);
        AssertNext(f, 0, 0);
    }

    [TestMethod]
    public void Local_journal_read_failure_after_prepare_keeps_a_durable_no_effect_result()
    {
        using var f = new Fixture();
        var request = Cast(f.Frame(), "read-failed");
        AssertNotApplied(Dispatch(f.Play(store: new FaultStore(f.Store(), "read-after-prepare", f.DirectoryPath)), request, false));
        AssertNotApplied(f.Stored().Single().Result!.Failure);
        AssertNotApplied(Dispatch(f.Play(), request, false));
        AssertCast(f.Frame(), 0, 0);
        AssertNext(f, 0, 0);
    }

    [TestMethod]
    public void Failure_before_prepare_does_not_consume_the_cast_identity()
    {
        using var f = new Fixture();
        var request = Cast(f.Frame(), "unprepared");
        var source = f.Source(); source.FailRead = 1;
        Assert.IsNotNull(Dispatch(f.Play(source), request, false));
        Assert.AreEqual(0, f.Stored().Count);
        Assert.AreEqual(SessionPlayLookupStatus.NotFound, f.Play().InspectCharacterOperation(
            OwnerScope.LocalSingleUser, Fixture.Id, request).Payload!.Status);
        Assert.IsNull(Dispatch(f.Play(), request, false));
        AssertCast(f.Frame(), 1, 2);
    }

    [TestMethod]
    [DataRow("owner")]
    [DataRow("revision")]
    public void Authority_fences_reject_without_reclassifying_or_casting(string fault)
    {
        using var f = new Fixture();
        var request = Cast(f.Frame(), "fenced");
        var source = f.Source(); source.FailRead = 3; source.Fault = fault;
        var failure = Dispatch(f.Play(source), request, false);
        Assert.IsNotNull(failure);
        Assert.AreEqual("conflict", failure.Kind);
        Assert.AreEqual(fault == "owner" ? "resolved-owner-character-edition-mismatch"
            : "calendar-continuation-pending-operation", failure.Code);
        Assert.AreEqual(failure.Code, f.Stored().Single().Result!.Failure!.Code);
        AssertCast(f.Frame(), 0, 0);
        AssertNext(f, 0, 0);
    }

    [TestMethod]
    [DataRow("after-prepare", false)]
    [DataRow("before-complete", false)]
    [DataRow("during-complete", false)]
    [DataRow("before-complete", true)]
    [DataRow("during-complete", true)]
    public void Uncertain_prepare_or_result_write_never_replays_or_becomes_no_effect(string fault, bool reject)
    {
        using var f = new Fixture();
        var request = Cast(f.Frame(), "uncertain");
        var source = f.Source(); source.FailRead = reject ? 3 : 0;
        Assert.IsNotNull(Dispatch(f.Play(source, new FaultStore(f.Store(), fault, f.DirectoryPath)), request, false));
        var original = f.Stored().Single();
        Assert.IsNull(original.Result);
        f.RemovePublicationObstacle(); // Healthy storage does not prove whether a prior write applied.
        string bytes = f.JournalBytes();
        Assert.AreEqual(SessionPlayLookupStatus.PreparedOnly, f.Play().InspectCharacterOperation(
            OwnerScope.LocalSingleUser, Fixture.Id, request).Payload!.Status);
        Assert.AreEqual("casting-prepared-outcome-uncertain", Dispatch(f.Play(), request, false)!.Code);
        Assert.AreEqual("casting-prepared-outcome-uncertain", f.Play().RecoverCharacterOperation(
            OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!).Failure!.Code);
        Assert.AreEqual("pending-operation-requires-recovery", f.Play().GetCharacterProjection(
            OwnerScope.LocalSingleUser, Fixture.Id).Failure!.Code);
        Assert.AreEqual(bytes, f.JournalBytes(), "Recovery cannot reset or overwrite an uncertain journal.");
        Assert.AreEqual(Digest(original), Digest(f.Stored().Single()));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Lost_result_response_reconciles_the_original_success_or_rejection(bool reject)
    {
        using var f = new Fixture();
        var request = Cast(f.Frame(), "lost-response");
        var source = f.Source(); source.FailRead = reject ? 3 : 0;
        Assert.IsNotNull(Dispatch(f.Play(source, new FaultStore(f.Store(), "after-complete", f.DirectoryPath)), request, false));
        var stored = f.Stored().Single();
        Assert.IsNotNull(stored.Result);
        var recovered = f.Play().RecoverCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!);
        Assert.AreEqual(Digest(stored.Result), Digest(recovered.Payload!));
        var replayFailure = Dispatch(f.Play(), request, false);
        if (reject) AssertNotApplied(replayFailure); else Assert.IsNull(replayFailure);
        AssertCast(f.Frame(), reject ? 0 : 1, reject ? 0 : 2);
        AssertNext(f, reject ? 0 : 1, reject ? 0 : 2);
    }

    [TestMethod]
    public void Late_or_fabricated_completion_cannot_replace_the_no_effect_receipt()
    {
        using var f = new Fixture();
        var frame = f.Frame(); var request = Cast(frame, "final");
        var source = f.Source(); source.FailRead = 3;
        AssertNotApplied(Dispatch(f.Play(source), request, false));
        var stored = f.Stored().Single();
        string bytes = f.JournalBytes();
        var fake = stored.Result! with { Failure = null, Snapshot = frame };
        var error = Assert.ThrowsExactly<SessionPlayException>(() => f.Store().Execute(
            OwnerScope.LocalSingleUser, Fixture.Id, tx => { tx.Complete(stored with { Result = null }, fake); return 0; }));
        Assert.AreEqual("operation-completion-divergence", error.Failure.Code);
        Assert.AreEqual(bytes, f.JournalBytes());
        AssertNotApplied(f.Play().RecoverCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!).Payload!.Failure);
    }

    private static void AssertNotApplied(SessionPlayFailure? failure)
    {
        Assert.IsNotNull(failure);
        Assert.AreEqual("casting-operation-not-applied", failure.Code);
        Assert.AreEqual(SessionOperationRetryClasses.ContinueWithCurrentState, failure.Recovery.RetryClass);
        Assert.IsFalse(failure.Recovery.Retriable);
        Assert.IsTrue(failure.Recovery.CanContinue);
        Assert.AreEqual(SessionOperationSafeActionIds.Continue, failure.Recovery.PrimaryAction!.ActionId);
    }
    private static void AssertCast(SessionOverlaySnapshot frame, int count, int stun)
    {
        Assert.AreEqual(count, frame.Play!.Casting!.History.Count);
        Assert.AreEqual(stun, frame.Trackers.Single(t => t.Definition.TrackerId == "stun").CurrentValue);
    }
    private static void AssertNext(Fixture f, int casts, int stun)
    {
        var frame = f.Frame();
        var request = Request(frame, "next", SessionEventTypes.NoteAppend,
            new Dictionary<string, RulesetCapabilityValue> { ["text"] = Text("Next independent Play operation") });
        Assert.IsNull(Dispatch(f.Play(), request, false));
        AssertCast(f.Frame(), casts, stun);
        Assert.AreEqual(SessionEventTypes.NoteAppend, f.Frame().Play!.History.Last().EventType);
    }
    private static SessionPlayFailure? Dispatch(DurableSessionPlayService play, SessionPatchRequest request, bool sync)
    {
        if (!sync) return play.ApplyCharacterPatches(OwnerScope.LocalSingleUser, Fixture.Id, request).Failure;
        var result = play.SyncCharacterLedger(OwnerScope.LocalSingleUser, Fixture.Id,
            new(request.OverlayId, request.BaseCharacterVersion, request.Events) { OperationId = request.OperationId });
        return result.Failure ?? play.RecoverCharacterOperation(OwnerScope.LocalSingleUser, Fixture.Id, request.OperationId!).Payload!.Failure;
    }
    private static RulesetCapabilityValue Text(string value) => new("string", StringValue: value);
    private static RulesetCapabilityValue Number(int value) => new("integer", IntegerValue: value);
    private static SessionPatchRequest Cast(SessionOverlaySnapshot frame, string id)
        => Request(frame, id, SessionPlayEventTypes.SpellCast, new Dictionary<string, RulesetCapabilityValue> {
            ["authority"] = Text(frame.Play!.Casting!.AuthorityDigest), ["cursor"] = Text(frame.Play.ReplicaCursor),
            ["capability"] = Text(frame.Play.Casting.Choices.Single().Choice.CapabilityId), ["force"] = Number(4),
            ["rolls"] = new("list", Items: [Number(4), Number(3), Number(1), Number(0)]),
            ["ordinary"] = new("boolean", BooleanValue: true) });
    private static SessionPatchRequest Request(SessionOverlaySnapshot frame, string id, string type,
        IReadOnlyDictionary<string, RulesetCapabilityValue> payload)
        => new(frame.OverlayId, frame.BaseCharacterVersion, [new(id + "-event", frame.OverlayId, frame.BaseCharacterVersion,
            "casting-test", OwnerScope.LocalSingleUser.NormalizedValue, frame.Play!.History.Count + 1L, type, payload,
            DateTimeOffset.UnixEpoch, ParentEventId: frame.Play.History.LastOrDefault()?.EventId)]) { OperationId = id };

    // Admitted SR5 direct/indirect capability fixtures and source pools, with real Core reduction and durable files.
    // Character creation/provider admission is deliberately outside this journal regression.
    private sealed class Fixture : IDisposable
    {
        public const string Id = "mage";
        public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "casting-recovery-" + Guid.NewGuid().ToString("N"));
        public OwnerScope Owner { get; }
        private readonly SessionPlayAuthority authority;
        public Fixture(string castingKind = "direct", OwnerScope? owner = null)
        {
            Owner = owner ?? OwnerScope.LocalSingleUser;
            var casting = new SessionPlayCastingAuthority("", [new("manabolt-capability",
                Guid.Parse("879c032b-46c9-4428-904f-e9279ff36a24"), Guid.Parse("9d6fe492-cdc8-4165-9d2d-ff24c0fd959a"),
                "Manabolt", "SR5", "284", "spell-source", "WIL", "P", "F-3", -3, 6, 12, 10)], []);
            if (castingKind is "indirect-single" or "indirect-area")
                casting = casting with { Choices = [], Indirect = new([
                    casting.Choices.Single() with { CapabilityId = castingKind, DisplayName = castingKind,
                        DefenseAttribute = "REA+INT", IndirectKind = castingKind }], []) };
            var value = new SessionPlayAuthority(new(Owner.NormalizedValue,
                new(Id, "1", "sr5", "runtime"), "source", ""),
                [new("physical", TrackerCategories.Condition, "Physical", 0, 0, 10, []),
                 new("stun", TrackerCategories.Condition, "Stun", 0, 0, 10, [])],
                new([new("BOD", 4), new("WIL", 4), new("MAG", 6)], [], null, 6, 4, 4, 4, 6m, null), true, [], [])
                { CastingAuthority = casting with { Digest = Digest(casting) } };
            authority = value with { Binding = value.Binding with { AuthorityDigest = Digest(value) } };
        }
        public FaultAuthority Source(bool scoped = false) => new(authority, scoped);
        public SessionOverlaySnapshot InitialFrame() => SessionPlayReducer.Replay(
            new(OverlayId(authority.Binding), authority, DateTimeOffset.UnixEpoch), [], "");
        public FileSessionLedgerStore Store() => new(DirectoryPath);
        public DurableSessionPlayService Play(FaultAuthority? source = null, ISessionPlayStore? store = null) => new(store ?? Store(), source ?? Source());
        public SessionOverlaySnapshot Frame()
        {
            var result = Play().GetCharacterProjection(Owner, Id);
            Assert.IsNull(result.Failure, result.Failure?.Code);
            return result.Payload!.Overlay;
        }
        public IReadOnlyList<SessionPlayStoredOperation> Stored() => Store().Inspect(Owner, Id, r => r?.ReadOperations() ?? []);
        public string JournalBytes() => string.Join("|", Directory.EnumerateFiles(DirectoryPath, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(p => p + ":" + Convert.ToBase64String(File.ReadAllBytes(p))));
        public void RemovePublicationObstacle()
        {
            foreach (var directory in Directory.EnumerateDirectories(DirectoryPath, "*.result.json", SearchOption.AllDirectories))
                Directory.Delete(directory);
        }
        public void Dispose() { if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, true); }
    }
    private sealed class FaultAuthority(SessionPlayAuthority value, bool scoped) : ISessionPlayAuthorityResolver
    {
        public int Reads;
        public int FailRead;
        public string Fault = "io";
        public SessionPlayFailure? TypedFailure;
        public int ActiveObservations;
        private int begins;
        public ISessionPlayOperationAuthority1139? BeginOperation1139(OwnerScope owner, string id)
        {
            if (++begins == 2 && Fault == "begin") throw new IOException("opening observation");
            if (!scoped) return null;
            ActiveObservations++;
            return new Observation(() => Resolve(owner, id), () => ActiveObservations--);
        }
        public SessionPlayAuthority Resolve(OwnerScope owner, string id)
        {
            if (++Reads != FailRead && !(Fault == "revision" && FailRead > 0 && Reads > FailRead)) return value;
            if (Fault is "owner" or "revision")
            {
                var changed = value with { Binding = value.Binding with { AuthorityDigest = "",
                    OwnerId = Fault == "owner" ? "other" : value.Binding.OwnerId,
                    Version = Fault == "revision" ? value.Binding.Version with { VersionId = "2" } : value.Binding.Version } };
                return changed with { Binding = changed.Binding with { AuthorityDigest = Digest(changed) } };
            }
            throw Fault switch {
                "typed" => new SessionPlayException(TypedFailure!),
                "unavailable" => new SessionPlayException(SessionPlayFailures.Unavailable("source-unavailable")),
                "pending" => new SessionPlayException(SessionPlayFailures.Unavailable("natural-recovery-requires-original-recovery")
                    with { OperationId = "pending-recovery" }),
                "access" => new UnauthorizedAccessException("source access lost"),
                "json" => new System.Text.Json.JsonException("source read failed"),
                "xml" => new System.Xml.XmlException("source read failed"),
                "argument" => new ArgumentException("source read failed"),
                "invalid-operation" => new InvalidOperationException("source read failed"),
                _ => new IOException("source read interrupted") };
        }
        public SessionConditionTransferBinding ResolveRecoveryCurrent(OwnerScope owner, string id)
        {
            var current = Resolve(owner, id);
            long revision = long.Parse(current.Binding.Version.VersionId, System.Globalization.CultureInfo.InvariantCulture);
            return new(current, revision, revision, "incarnation", "slot", "auxiliary", "owner-observation");
        }
        public SessionConditionTransferBinding ResolveContinuation(OwnerScope owner, string id)
            => ResolveRecoveryCurrent(owner, id);
        private sealed class Observation(Func<SessionPlayAuthority> resolve, Action dispose) : ISessionPlayOperationAuthority1139
        {
            private bool disposed;
            public SessionPlayAuthority Resolve() => resolve();
            public void Dispose() { if (!disposed) { disposed = true; dispose(); } }
        }
    }
    private sealed class FaultStore(ISessionPlayStore inner, string fault, string directory, Action? onComplete = null) : ISessionPlayStore
    {
        public T Execute<T>(OwnerScope owner, string id, Func<ISessionPlayTransaction, T> action)
            => inner.Execute(owner, id, tx => action(new Transaction(tx, fault, directory, onComplete)));
        public T Inspect<T>(OwnerScope owner, string id, Func<ISessionPlayReader?, T> action) => inner.Inspect(owner, id, action);
        private sealed class Transaction(ISessionPlayTransaction inner, string fault, string directory, Action? onComplete) : ISessionPlayTransaction
        {
            private bool prepared;
            public bool CanReconcilePreparedLocal(SessionPlayStoredOperation operation)
                => fault == "observe-complete" && inner.CanReconcilePreparedLocal(operation);
            public SessionPlayOrigin? ReadOrigin()
            {
                if (prepared && fault == "read-after-prepare") throw new IOException("journal read interrupted");
                return inner.ReadOrigin();
            }
            public IReadOnlyList<SessionPlayStoredOperation> ReadOperations() => inner.ReadOperations();
            public IReadOnlyList<SessionConditionTransferStored> ReadConditionTransfers() => inner.ReadConditionTransfers();
            public IReadOnlyList<SessionNaturalRecoveryStored> ReadNaturalRecoveries() => inner.ReadNaturalRecoveries();
            public IReadOnlyList<SessionCalendarContinuation> ReadCalendarContinuations() => inner.ReadCalendarContinuations();
            public IReadOnlyList<SessionFocusContinuationStored7490> ReadFocusContinuations7490() => inner.ReadFocusContinuations7490();
            public void CreateOrigin(SessionPlayOrigin origin) => inner.CreateOrigin(origin);
            public SessionPlayStoredOperation Prepare(SessionPlayOperation intent)
            {
                var operation = inner.Prepare(intent);
                prepared = true;
                if (fault == "after-prepare") throw new IOException("lost prepare response");
                return operation;
            }
            public void Complete(SessionPlayStoredOperation operation, SessionPlayOperationResult result)
            {
                onComplete?.Invoke();
                if (fault == "before-complete") throw new IOException("publication interrupted");
                if (fault == "during-complete")
                {
                    string path = Directory.EnumerateFiles(directory, "000001.intent.json", SearchOption.AllDirectories).Single();
                    Directory.CreateDirectory(path.Replace(".intent.json", ".result.json", StringComparison.Ordinal));
                }
                inner.Complete(operation, result);
                if (fault == "after-complete") throw new IOException("lost result response");
            }
        }
    }
}
