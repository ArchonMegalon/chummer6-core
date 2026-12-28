using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Content;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Application.Workspaces.TypedWizard;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(false, true)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(true, false)]
    public void ConditionReadReuse_lends_bounded_history_only_within_one_read_and_rejects_exact_byte_drift(
        bool mutableQueries, bool currentSource)
    {
        var timer = Stopwatch.StartNew();
        void Phase(string name, ConditionReadReuseImports? imports = null)
        {
            TestContext.WriteLine($"mutable={mutableQueries} current={currentSource} {name} " +
                $"elapsedMs={timer.ElapsedMilliseconds} imports={imports?.TotalImports} " +
                $"importMs={imports?.ImportTime.TotalMilliseconds:F1}");
            timer.Restart();
        }

        using var context = ReviewedApplyContext4637();
        Phase("fixture");
        // Local capture and saved condition history require canonical custody.
        // Introduce mutable queries only after production queries save that history.
        var prepared = CompleteLeasedProjection(context, context.Queries);
        Phase("complete and retain");
        var setup = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ConditionReadReuseRuntime(),
            new ConditionReadReuseProfiles(), context.Resolver);
        var owners = prepared.Owners;
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            ConditionReadReuseHistory(context, setup, owners, stamp, lease!);
            Phase("condition history");
            using var publication = new ReviewedRecoveryPublication(Record418(context));
            var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, publication);
            var persisted = PersistedBytes925(context);
            int archiveCount = ConditionReadReuseArchiveCount(context);
            string sourcePath = LeasedProjectionSource(context, prepared, current: currentSource);
            byte[] source = File.ReadAllBytes(sourcePath), changed = source.ToArray();
            changed[^1] ^= 1;
            DateTime sourceTime = File.GetLastWriteTimeUtc(sourcePath);
            var canonical = new WorkspaceSessionConditionTransferStore(store, resolver, owners, stamp, lease!);

            if (mutableQueries)
            {
                var files = new MutableCharacterFileService4846();
                var queries = new XmlCharacterFileQueries(files);
                AssertArchiveQueryGate4846(queries, expectedStateless: false);
                var mutableStore = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries, publication);
                var mutable = new WorkspaceSessionConditionTransferStore(mutableStore, resolver, owners, stamp, lease!);
                int replays = 0;
                using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => { });
                var firstRefusal = RefuseMutable();
                var secondRefusal = RefuseMutable();
                CollectionAssert.AreEqual(firstRefusal.Imports, secondRefusal.Imports);
                Assert.AreEqual(firstRefusal.TotalImports, secondRefusal.TotalImports,
                    "A second operation on the same store and lease must import independently.");

                int beforeChange = replays, readsBeforeChange = files.ChangedSummaryReads;
                files.ReportCreated = true;
                try
                {
                    using var counts = new ConditionReadReuseImports();
                    Assert.ThrowsExactly<InvalidDataException>(() => mutable.Read(stamp.Owner, context.WorkspaceId.Value));
                    Assert.AreEqual(1, counts.Imports.Count, "Changed archive answers must fail in outer admission.");
                    Assert.IsTrue(counts.Imports[0] >= archiveCount);
                    Assert.IsTrue(replays > beforeChange, "Changed answers must be observed by a real fallback replay.");
                    Assert.IsTrue(files.ChangedSummaryReads > readsBeforeChange);
                    Phase("changed query", counts);
                    AssertPersistedBytes925(context, persisted);
                }
                finally { files.ReportCreated = false; }
                var restoredAnswers = RefuseMutable();
                CollectionAssert.AreEqual(firstRefusal.Imports, restoredAnswers.Imports);
                Assert.AreEqual(firstRefusal.TotalImports, restoredAnswers.TotalImports);

                // Mutable queries cannot reach the nested admission hook below.
                // Invalidate the selected/current or historical file before their
                // outer admission, and prove that fresh bytes precede even replay.
                int beforeInvalidation = replays;
                try
                {
                    File.WriteAllBytes(sourcePath, changed);
                    File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                    using var counts = new ConditionReadReuseImports();
                    Assert.ThrowsExactly<IOException>(() => mutable.Read(stamp.Owner, context.WorkspaceId.Value));
                    Assert.AreEqual(1, counts.Imports.Count);
                    Assert.AreEqual(beforeInvalidation, replays, "Invalid archive bytes must fail before selected replay.");
                    Phase("changed source", counts);
                    Assert.AreEqual(source.LongLength, new FileInfo(sourcePath).Length);
                    Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
                    CollectionAssert.AreEqual(changed, File.ReadAllBytes(sourcePath));
                }
                finally
                {
                    File.WriteAllBytes(sourcePath, source);
                    File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                }
                var restoredBytes = RefuseMutable();
                CollectionAssert.AreEqual(firstRefusal.Imports, restoredBytes.Imports);
                Assert.AreEqual(firstRefusal.TotalImports, restoredBytes.TotalImports);
                AssertPersistedBytes925(context, persisted);

                (int[] Imports, int TotalImports) RefuseMutable()
                {
                    int before = replays;
                    using var counts = new ConditionReadReuseImports();
                    var refused = Assert.ThrowsExactly<WorkspaceCurrentRuleEnvironmentUnavailableException>(
                        () => mutable.Read(stamp.Owner, context.WorkspaceId.Value));
                    CollectionAssert.AreEqual(new[] { "current-rule-environment-canonical-consumption-unavailable" },
                        refused.Blockers.ToArray());
                    Assert.AreEqual(1, counts.Imports.Count,
                        "Mutable queries cannot hold canonical custody or reach the nested loan admission.");
                    Assert.IsTrue(counts.Imports[0] >= archiveCount, "Every operation must import its own retained history.");
                    Assert.IsTrue(replays > before, "Matching or restored mutable answers still require fallback replay.");
                    Phase("fallback replay", counts);
                    return (counts.Imports.ToArray(), counts.TotalImports);
                }
            }

            // The immutable positive control retains the actual late-drift seam:
            // the nested admission must reread every lent capture's exact bytes.
            AssertArchiveQueryGate4846(context.Queries, expectedStateless: true);
            (SessionConditionTransferBinding Binding, int[] Imports, int TotalImports) Read()
            {
                int selected = 0;
                using var observation = CompletionReadbackListener5035(() => true, () => selected++, () => { });
                using var counts = new ConditionReadReuseImports();
                var binding = canonical.Read(stamp.Owner, context.WorkspaceId.Value);
                Assert.AreEqual(1, selected, "Each independent read must calculate once, including after restoration.");
                Assert.AreEqual(2, counts.Imports.Count,
                    "Both outer recovery and immediate nested store admission must still run.");
                Assert.IsTrue(counts.Imports[0] > 0, "Every operation must import its own current capture.");
                Assert.AreEqual(archiveCount, counts.Imports[0], "Each retained archive is decoded once by its owning read.");
                Assert.AreEqual(archiveCount, counts.TotalImports,
                    "Later projection and observation fences must reread bytes without decoding the same history again.");
                Assert.AreEqual(0, counts.Imports[1],
                    "Immutable queries lend selected and historical captures only after fresh reads.");
                Assert.IsNotNull(binding.Authority.InitialCondition5412);
                Assert.AreEqual(3, binding.Authority.InitialCondition5412.PhysicalFilled);
                Assert.AreEqual(2, binding.Authority.InitialCondition5412.StunFilled);
                Phase("canonical read", counts);
                return (binding, counts.Imports.ToArray(), counts.TotalImports);
            }

            var first = Read();
            var second = Read();
            Assert.AreEqual(SessionPlayEncoding.Digest(first.Binding), SessionPlayEncoding.Digest(second.Binding));
            CollectionAssert.AreEqual(first.Imports, second.Imports,
                "A second call on the same store and owner lease must start with an independent import.");
            Assert.AreEqual(first.TotalImports, second.TotalImports);
            AssertPersistedBytes925(context, persisted);

            int mutations = 0;
            try
            {
                using var counts = new ConditionReadReuseImports(() =>
                {
                    // This runs after the outer captures have been admitted and lent,
                    // immediately before the nested admission reopens its archive.
                    File.WriteAllBytes(sourcePath, changed);
                    File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                    mutations++;
                });
                Assert.Throws<SessionPlayException>(() => canonical.Read(stamp.Owner, context.WorkspaceId.Value));
                Assert.AreEqual(1, mutations);
                Phase("late source drift", counts);
                Assert.AreEqual(2, counts.Imports.Count);
                Assert.IsTrue(counts.Imports[0] > 0);
                Assert.AreEqual(source.LongLength, new FileInfo(sourcePath).Length);
                Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
                CollectionAssert.AreEqual(changed, File.ReadAllBytes(sourcePath));
            }
            finally
            {
                File.WriteAllBytes(sourcePath, source);
                File.SetLastWriteTimeUtc(sourcePath, sourceTime);
            }

            // Retirement on both success and failure must not survive into the next
            // operation. Restoring bytes permits a newly admitted read, not revival.
            var restored = Read();
            Assert.AreEqual(SessionPlayEncoding.Digest(first.Binding), SessionPlayEncoding.Digest(restored.Binding));
            CollectionAssert.AreEqual(first.Imports, restored.Imports);
            Assert.AreEqual(first.TotalImports, restored.TotalImports);
            Assert.AreEqual(0, publication.Flushed);
            Assert.AreEqual(0, publication.Replaced);
            AssertPersistedBytes925(context, persisted);
        }
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    [TestMethod]
    [DataRow("none")]
    [DataRow("current")]
    [DataRow("history")]
    [DataRow("cancellation")]
    public void ConditionReadReuse_claimed_write_lends_history_but_rechecks_sources_after_flush(string fault)
    {
        using var context = ReviewedApplyContext4637();
        var prepared = CompleteLeasedProjection(context, context.Queries);
        using var publication = new ReviewedRecoveryPublication(Record418(context));
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, publication);
        var owners = prepared.Owners;
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            ConditionReadReuseHistory(context, store, owners, stamp, lease!);
            int archiveCount = ConditionReadReuseArchiveCount(context);
            var request = ConditionReadReuseCorrection(context, store, owners, lease!, physical: false, boxes: 4);
            var preview = store.PreviewWizardMutation(owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome);
            Assert.IsNotNull(preview.Command);
            var committed = PersistedBytes925(context);
            string sourcePath = LeasedProjectionSource(context, prepared, current: fault == "current");
            byte[] source = File.ReadAllBytes(sourcePath), changed = source.ToArray();
            changed[^1] ^= 1;
            DateTime sourceTime = File.GetLastWriteTimeUtc(sourcePath);
            int flushed = publication.Flushed, replaced = publication.Replaced, mutations = 0;
            using var cancellation = new CancellationTokenSource();
            publication.AfterFlush = () =>
            {
                mutations++;
                if (fault == "cancellation") cancellation.Cancel();
                else if (fault != "none")
                {
                    File.WriteAllBytes(sourcePath, changed);
                    File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                }
            };
            try
            {
                using var counts = new ConditionReadReuseImports();
                var result = store.CommitWizardMutation(owners, stamp, lease!, preview.Command!, cancellation.Token);
                Assert.AreEqual(fault == "none" ? WorkspaceWizardOutcome.Applied : WorkspaceWizardOutcome.Unknown, result.Outcome);
                if (fault != "none") Assert.IsNull(result.Receipt);
                Assert.AreEqual(1, mutations, "The fault must follow the actual workspace temp-file flush.");
                Assert.AreEqual(flushed + 1, publication.Flushed);
                Assert.AreEqual(replaced + (fault == "none" ? 1 : 0), publication.Replaced);
                Assert.AreEqual(fault == "cancellation", cancellation.IsCancellationRequested);
                Assert.IsTrue(counts.Imports.Count >= 3, "Outer, nested and claimed writer admissions must all run.");
                Assert.AreEqual(archiveCount, counts.Imports[0]);
                Assert.AreEqual(0, counts.Imports[1], "The nested observation may borrow the verified read set.");
                Assert.AreEqual(archiveCount + 1, counts.TotalsBeforeAdmission[2],
                    "Publication must independently reopen the new capture before writer admission.");
                Assert.AreEqual(archiveCount, counts.Imports[2],
                    "Only selected BEFORE may be borrowed. The writer must import AFTER and all older history.");
                // A failed publication performs a new read to resolve the original.
                // Its imports are independent of the three admissions above.
                if (fault is "current" or "history")
                {
                    Assert.AreEqual(source.LongLength, new FileInfo(sourcePath).Length);
                    Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
                    CollectionAssert.AreEqual(changed, File.ReadAllBytes(sourcePath));
                }
            }
            finally
            {
                publication.AfterFlush = null;
                if (fault is "current" or "history")
                {
                    File.WriteAllBytes(sourcePath, source);
                    File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                }
            }
            if (fault != "none")
            {
                var after = PersistedBytes925(context);
                foreach (var pair in committed) CollectionAssert.AreEqual(pair.Value, after[pair.Key]);
                Assert.IsFalse(after.Keys.Any(path => Path.GetFileName(path).Contains(".tmp.", StringComparison.Ordinal)));
                // A new read must admit its own inputs after the failed writer retires.
                using var counts = new ConditionReadReuseImports();
                var fresh = store.PreviewWizardMutation(owners, stamp, lease!, request);
                Assert.AreEqual(WorkspaceWizardOutcome.Available, fresh.Outcome);
                Assert.AreEqual(archiveCount, counts.Imports[0]);
                Assert.AreEqual(0, counts.Imports[1]);
                Assert.AreEqual(flushed + 1, publication.Flushed, "Readback must not retry the refused commit.");
            }
        }
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    private static int ConditionReadReuseArchiveCount(ReadyContext context)
    {
        using var record = JsonDocument.Parse(File.ReadAllBytes(Record418(context)));
        var references = record.RootElement.GetProperty("RetainedRuleSources").GetProperty("References").EnumerateArray().ToArray();
        Assert.IsTrue(references.Length > 3 && references.Length <= 8,
            "Physical and Stun history must exceed the old three-capture limit and fit the bounded loan.");
        Assert.IsTrue(references.All(reference => reference.GetProperty("ByteLength").GetInt64() <= 8 * 1024 * 1024));
        Assert.IsTrue(references.Sum(reference => reference.GetProperty("ByteLength").GetInt64()) <= 32 * 1024 * 1024);
        return references.Length;
    }

    private static void ConditionReadReuseHistory(ReadyContext context, FileWorkspaceStore store,
        IOwnerContextLeaseAccessor owners, OwnerContextStamp stamp, IOwnerContextLease lease)
    {
        AssertArchiveQueryGate4846(context.Queries, expectedStateless: true);
        (int Physical, int Stun) expected = (0, 0);
        foreach (var (physical, boxes) in new[] { (true, 1), (false, 2), (true, 3) })
        {
            var request = ConditionReadReuseCorrection(context, store, owners, lease, physical, boxes, expected);
            var preview = store.PreviewWizardMutation(owners, stamp, lease, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome);
            Assert.IsNotNull(preview.Command);
            Assert.AreEqual(WorkspaceWizardOutcome.Applied,
                store.CommitWizardMutation(owners, stamp, lease, preview.Command!).Outcome);
            expected = physical ? (boxes, expected.Stun) : (expected.Physical, boxes);
        }
    }

    private static WorkspaceWizardRequest ConditionReadReuseCorrection(ReadyContext context, FileWorkspaceStore store,
        IOwnerContextLeaseAccessor owners, IOwnerContextLease lease, bool physical, int boxes,
        (int Physical, int Stun)? expected = null)
    {
        var observed = store.ReadNaturalRecovery(owners, lease, context.WorkspaceId, context.Resolver,
            (saved, sources, _, _) =>
            {
                try
                {
                    return (Saved: saved, Monitor: CharacterCurrentConditionMonitorQuery.Project(saved, sources));
                }
                catch (InvalidDataException error)
                {
                    // Keep the canonical query as the positive control. Only a failed
                    // read repeats its exact display projection to expose the reason
                    // hidden by the monitor's generic exception; never substitute it.
                    var sheet = CharacterSheetDerivedQuery.ParseConditionDisplay9590(saved, sources, recovery: null);
                    var root = XDocument.Parse(saved.Document.Content.TrimStart('\uFEFF')).Root!;
                    throw new InvalidDataException(
                        $"Canonical condition history setup failed before {(physical ? "Physical" : "Stun")}={boxes}; "
                        + $"revision={saved.ContentRevision}; ruleset={saved.Document.State.RulesetId}; "
                        + $"settings={root.Element("settings")?.Value}; "
                        + $"physicalFilled={root.Element("physicalcmfilled")?.Value}; "
                        + $"stunFilled={root.Element("stuncmfilled")?.Value}; "
                        + $"overflow={root.Element("physicalcmoverflow")?.Value}; "
                        + $"sheet={sheet.UnavailableReason ?? "available"}; authority={sheet.AuthorityDigest is not null}; "
                        + $"physicalMaximum={sheet.Condition?.PhysicalMaximum}; stunMaximum={sheet.Condition?.StunMaximum}.",
                        error);
                }
            });
        Assert.IsTrue(observed.Monitor.SourceDerivedEditAvailable);
        if (expected is { } damage)
        {
            Assert.AreEqual(damage.Physical, observed.Monitor.PhysicalFilled,
                "The next canonical read must retain the preceding Physical correction.");
            Assert.AreEqual(damage.Stun, observed.Monitor.StunFilled,
                "The next canonical read must retain the preceding Stun correction.");
        }
        var action = new WorkspaceConditionCorrection(
            physical, physical ? observed.Monitor.PhysicalFilled : observed.Monitor.StunFilled,
            physical ? checked(observed.Monitor.PhysicalTrack + observed.Monitor.PhysicalOverflow)
                : observed.Monitor.StunTrack, boxes, observed.Monitor.SourceAuthorityDigest!, Confirmed: true);
        return new(context.WorkspaceId, observed.Saved.ContentRevision,
            WorkspaceWizardTransaction.OperationIdentity(context.WorkspaceId, observed.Saved.ContentRevision, action), action);
    }

    private sealed class ConditionReadReuseImports : IDisposable
    {
        private readonly ActivityListener _listener;
        internal List<int> Imports { get; } = [];
        internal List<int> TotalsBeforeAdmission { get; } = [];
        internal int TotalImports { get; private set; }
        internal TimeSpan ImportTime { get; private set; }

        internal ConditionReadReuseImports(Action? beforeNestedAdmission = null, Action? afterFirstImport = null)
        {
            int thread = Environment.CurrentManagedThreadId;
            Activity? admission = null;
            int index = -1;
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity =>
                {
                    if (Environment.CurrentManagedThreadId != thread) return;
                    if (activity.OperationName == "record-rule-sources")
                    {
                        admission = activity;
                        index = Imports.Count;
                        TotalsBeforeAdmission.Add(TotalImports);
                        Imports.Add(0);
                        if (Imports.Count == 2) beforeNestedAdmission?.Invoke();
                    }
                    if (activity.OperationName == "record-capture-import")
                    {
                        TotalImports++;
                        if (admission is not null) Imports[index]++;
                    }
                },
                ActivityStopped = activity =>
                {
                    if (Environment.CurrentManagedThreadId != thread) return;
                    if (activity.OperationName == "record-capture-import") ImportTime += activity.Duration;
                    if (admission is not null && activity.OperationName == "record-capture-import" && TotalImports == 1)
                        afterFirstImport?.Invoke();
                    if (ReferenceEquals(admission, activity))
                        admission = null;
                }
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public void Dispose() => _listener.Dispose();
    }

    private sealed class ConditionReadReuseRuntime : IActiveRuntimeStatusService
    {
        public ActiveRuntimeStatusProjection? GetActiveProfileStatus(OwnerScope owner, string? rulesetId = null)
            => new("profile", "Profile", "sr5", "runtime-1", "installed");
    }

    private sealed class ConditionReadReuseProfiles : ISessionProfileSelectionStore
    {
        public SessionProfileBinding? Get(OwnerScope owner, string characterId) => null;
        public IReadOnlyList<SessionProfileBinding> List(OwnerScope owner) => [];
        public SessionProfileBinding Upsert(OwnerScope owner, SessionProfileBinding binding)
            => throw new NotSupportedException();
    }
}
