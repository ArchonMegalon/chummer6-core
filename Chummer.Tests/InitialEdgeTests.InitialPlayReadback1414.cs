using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Content;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    [TestMethod]
    public void Initial_play_reads_once_and_releases_workspace_before_source_callback()
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true);
        Finalize(fixture);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
        var owners = new ReadbackOwners1414();
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            int initialReads = 0, callbacks = 0;
            bool observingInitialRead = true;
            using var listener = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity =>
                {
                    if (observingInitialRead && activity.OperationName == "workspace-open") initialReads++;
                }
            };
            ActivitySource.AddActivityListener(listener);
            var sources = new InitialCaptureObserver1414(fixture.Resolver, () =>
            {
                callbacks++;
                Assert.AreEqual(1, initialReads, "The ID route must validate one initial saved observation.");
                observingInitialRead = false;
                // This synchronous reentry needs a new store lease. It cannot
                // succeed if first-use still holds the initial workspace lock.
                var reentered = store.Get(fixture.WorkspaceId);
                Assert.IsTrue(reentered.Success, reentered.Error);
                throw new InitialCaptureProbe1414();
            });
            var source = new WorkspaceSessionPlaySource(store, sources);
            Assert.ThrowsExactly<InitialCaptureProbe1414>(() => source.ReadInitial(owners, stamp, lease!,
                fixture.WorkspaceId.Value, (_, _, _, _) => throw new AssertFailedException("Capture must precede projection.")));
            Assert.AreEqual(1, callbacks, "A failing source callback must never be replayed.");
        }
    }

    [TestMethod]
    [DataRow("saved-record")]
    [DataRow("rules-source")]
    public void Initial_play_refuses_competing_changes_after_source_callback_returns(string change)
    {
        string? rulesPath = null;
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true,
            prepareSource: change == "rules-source" ? root => rulesPath = Path.Combine(root, "data", "metatypes.xml") : null);
        Finalize(fixture);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
        var saved = store.Get(fixture.WorkspaceId).Value!;
        string path = Directory.EnumerateFiles(fixture.Directory, saved.Id.Value + ".json",
            SearchOption.AllDirectories).Single();
        var expectedRecord = File.ReadAllBytes(path);
        var expectedRecordWritten = File.GetLastWriteTimeUtc(path);
        Assert.IsNull(JsonNode.Parse(expectedRecord)!["RetainedRuleSources"]);
        byte[]? changedRules = null;
        DateTime changedRulesWritten = default;
        WorkspaceStoredDocument? competing = null;
        var owners = new ReadbackOwners1414();
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            int callbacks = 0, callbacksReturned = 0;
            var sources = new InitialCaptureObserver1414(fixture.Resolver, () =>
            {
                callbacks++;
                if (change == "saved-record" && callbacks == 1)
                {
                    // A real competing save reenters the released workspace lease.
                    var codec = new Sr5WorkspaceCodec(fixture.Queries,
                        new XmlCharacterSectionQueries(new CharacterSectionService(fixture.Resolver)),
                        new XmlCharacterMetadataCommands(new CharacterFileService()));
                    var workspaces = new WorkspaceService(store, new RulesetWorkspaceCodecResolver([codec]),
                        new WorkspaceImportRulesetDetector());
                    var edited = workspaces.UpdateMetadata(stamp.Owner, saved.Id, saved.ContentRevision,
                        new UpdateWorkspaceMetadata(null, "Competing first Play save", null));
                    Assert.IsTrue(edited.Success, edited.Error);
                    var checkpoint = workspaces.Save(stamp.Owner, saved.Id, edited.Value!.ContentRevision);
                    Assert.IsTrue(checkpoint.Success, checkpoint.Error);
                    var reread = store.Get(saved.Id);
                    Assert.IsTrue(reread.Success, reread.Error);
                    competing = reread.Value!;
                    Assert.IsTrue(competing.ContentRevision > saved.ContentRevision);
                    Assert.AreEqual(competing.ContentRevision, competing.SavedRevision);
                    Assert.AreNotEqual(saved.Document.Content, competing.Document.Content);
                    expectedRecord = File.ReadAllBytes(path);
                    expectedRecordWritten = File.GetLastWriteTimeUtc(path);
                }
                else if (change == "rules-source" && callbacks == 2)
                {
                    // The first capture has already admitted the default Human's
                    // rules. Change a relevant limit before the fresh capture.
                    Assert.IsNotNull(rulesPath);
                    var rules = XDocument.Load(rulesPath);
                    var maximum = rules.Root!.Element("metatypes")!.Elements("metatype")
                        .Single(item => item.Element("name")?.Value == "Human").Element("bodmax")!;
                    Assert.AreEqual("6", maximum.Value);
                    var written = File.GetLastWriteTimeUtc(rulesPath);
                    maximum.Value = "7";
                    rules.Save(rulesPath);
                    File.SetLastWriteTimeUtc(rulesPath, written.AddSeconds(1));
                    changedRules = File.ReadAllBytes(rulesPath);
                    changedRulesWritten = File.GetLastWriteTimeUtc(rulesPath);
                }
                callbacksReturned++;
            });
            var journal = new FileSessionLedgerStore(fixture.Directory);
            Assert.IsNull(journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader?.ReadOrigin()));
            var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
                new ReadbackProfiles1601(), sources, new WorkspaceSessionPlaySource(store, sources));
            var play = new DurableSessionPlayService(journal, resolver).WithOwnerLease(owners, stamp, lease!);
            var rejected = play.GetCharacterProjection(stamp.Owner, saved.Id.Value);
            Assert.IsNotNull(rejected.Failure, "The original admission must refuse instead of following the competing change.");
            Assert.IsNull(rejected.Payload, "A refused admission cannot expose playable authority.");
            Assert.AreEqual(2, callbacks, "Both captures run once; refusal must never replay source preparation.");
            Assert.AreEqual(callbacks, callbacksReturned, "Every source callback must return normally.");
            if (change == "saved-record")
            {
                Assert.IsNotNull(competing);
                Assert.AreEqual("session-initial-source-capture-conflict", rejected.Failure.Code);
            }
            else
            {
                Assert.IsNotNull(changedRules, "The second capture must observe the rules change.");
                CollectionAssert.AreEqual(changedRules, File.ReadAllBytes(rulesPath!));
                Assert.AreEqual(changedRulesWritten, File.GetLastWriteTimeUtc(rulesPath!));
                Assert.AreEqual("7", XDocument.Load(rulesPath!).Root!.Element("metatypes")!.Elements("metatype")
                    .Single(item => item.Element("name")?.Value == "Human").Element("bodmax")!.Value);
            }
            CollectionAssert.AreEqual(expectedRecord, File.ReadAllBytes(path), "Refusal must preserve the exact saved record.");
            Assert.AreEqual(expectedRecordWritten, File.GetLastWriteTimeUtc(path));
            var after = store.Get(saved.Id);
            Assert.IsTrue(after.Success, after.Error);
            Assert.AreEqual(competing?.ContentRevision ?? saved.ContentRevision, after.Value!.ContentRevision);
            Assert.AreEqual(competing?.Document.Content ?? saved.Document.Content, after.Value.Document.Content);
            Assert.IsNull(after.Value.LocalHistory!.LastRestore, "No stale enrollment receipt may be published.");
            Assert.IsNull(JsonNode.Parse(File.ReadAllBytes(path))!["RetainedRuleSources"]);
            Assert.IsNull(journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader?.ReadOrigin()));
            Assert.IsFalse(journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader?.ReadOperations().Any() == true));
        }
    }

    [TestMethod]
    [DataRow("history")]
    [DataRow("revision")]
    [DataRow("saved-revision")]
    [DataRow("timestamp")]
    [DataRow("bytes")]
    public void Native_enrollment_freshly_refuses_stale_supplied_document_without_writes(string change)
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true);
        Finalize(fixture);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
        var saved = store.Get(fixture.WorkspaceId).Value!;
        var stale = change switch
        {
            "history" => saved with { LocalHistory = saved.LocalHistory! with { IncarnationId = Guid.NewGuid().ToString("N") } },
            "revision" => saved with { ContentRevision = saved.ContentRevision + 1, SavedRevision = saved.SavedRevision + 1 },
            "saved-revision" => saved with { SavedRevision = saved.SavedRevision - 1 },
            "timestamp" => saved with { LastUpdatedUtc = saved.LastUpdatedUtc.AddTicks(1) },
            "bytes" => saved with { Document = saved.Document with
                { State = saved.Document.State with { Payload = saved.Document.Content + " " } } },
            _ => throw new AssertFailedException("Unknown stale observation.")
        };
        var owners = new ReadbackOwners1414();
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            int reads = 0;
            using var listener = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity => { if (activity.OperationName == "workspace-open") reads++; }
            };
            ActivitySource.AddActivityListener(listener);
            var files = Directory.EnumerateFiles(fixture.Directory, "*", SearchOption.AllDirectories)
                .ToDictionary(file => file, file => (Bytes: File.ReadAllBytes(file), Written: File.GetLastWriteTimeUtc(file)));
            var directories = Directory.GetDirectories(fixture.Directory, "*", SearchOption.AllDirectories);
            var sources = new InitialCaptureObserver1414(fixture.Resolver,
                () => throw new AssertFailedException("Stale supplied data must fail before source capture."));
            Assert.ThrowsExactly<InvalidOperationException>(() => store.EnrollExistingNativePlaySources(
                owners, stamp, lease!, stale, sources, fixture.Queries));
            Assert.AreEqual(1, reads, "Supplied data must be checked against its own fresh store read.");
            CollectionAssert.AreEquivalent(files.Keys.ToArray(), Directory.GetFiles(fixture.Directory, "*", SearchOption.AllDirectories));
            CollectionAssert.AreEquivalent(directories, Directory.GetDirectories(fixture.Directory, "*", SearchOption.AllDirectories));
            foreach (var file in files)
            {
                CollectionAssert.AreEqual(file.Value.Bytes, File.ReadAllBytes(file.Key), file.Key);
                Assert.AreEqual(file.Value.Written, File.GetLastWriteTimeUtc(file.Key), file.Key);
            }
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Native_enrollment_validates_reputation_history_when_completion_reuse_is_ineligible(bool laterMetadataRevision)
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true);
        Finalize(fixture);
        var reputation = new WorkspaceCharacterCareerReputationService(fixture.Store, fixture.Resolver);
        var preview = reputation.Preview(new(fixture.WorkspaceId, Guid.NewGuid(),
            CharacterCareerReputationOperation.AdjustManualAwards, new(1, null, null), "Before first Play"));
        Assert.AreEqual(CharacterCareerReputationOutcome.Available, preview.Outcome, preview.Error);
        var applied = reputation.Commit(preview.Preview!.Command with { ExplicitlyConfirmed = true });
        Assert.AreEqual(CharacterCareerReputationOutcome.Applied, applied.Outcome, applied.Error);

        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
        var saved = store.Get(fixture.WorkspaceId).Value!;
        var latest = saved.Document.AuxiliaryState.CharacterCareerReputationReceipts!.Single();
        Assert.AreEqual(saved.ContentRevision, latest.CommittedWorkspaceRevision);
        Assert.IsTrue(CharacterCareerReputationTransaction.IsValidHistory(saved));
        // The real legacy finalizer has no selected completion authority, so
        // IncomingCompletion.Bind returns null without a test parser or seam.
        Assert.IsNotNull(saved.Document.AuxiliaryState.CharacterCreationFinalizationArchive);
        Assert.IsNull(saved.Document.AuxiliaryState.CharacterCreationFinalizationArchive.CompletionAuthority);
        string path = Directory.EnumerateFiles(fixture.Directory, saved.Id.Value + ".json",
            SearchOption.AllDirectories).Single();

        if (laterMetadataRevision)
        {
            var codec = new Sr5WorkspaceCodec(fixture.Queries,
                new XmlCharacterSectionQueries(new CharacterSectionService(fixture.Resolver)),
                new XmlCharacterMetadataCommands(new CharacterFileService()));
            var workspaces = new WorkspaceService(store, new RulesetWorkspaceCodecResolver([codec]),
                new WorkspaceImportRulesetDetector());
            var edited = workspaces.UpdateMetadata(OwnerScope.LocalSingleUser, saved.Id, saved.ContentRevision,
                new UpdateWorkspaceMetadata(null, "Legal later native save", null));
            Assert.IsTrue(edited.Success, edited.Error);
            var checkpoint = workspaces.Save(OwnerScope.LocalSingleUser, saved.Id, edited.Value!.ContentRevision);
            Assert.IsTrue(checkpoint.Success, checkpoint.Error);
        }
        else
        {
            // Preserve the genuine receipt and its hashes; change only the XML
            // bytes at that receipt's exact revision, without changing mechanics.
            var record = JsonNode.Parse(File.ReadAllBytes(path))!;
            record["Envelope"]!["Payload"] = saved.Document.Content + " ";
            File.WriteAllText(path, record.ToJsonString());
        }

        var read = store.Get(saved.Id);
        Assert.IsTrue(read.Success, read.Error);
        saved = read.Value!;
        Assert.AreEqual(saved.ContentRevision, saved.SavedRevision);
        Assert.AreEqual(laterMetadataRevision, saved.ContentRevision > latest.CommittedWorkspaceRevision);
        Assert.AreEqual(JsonSerializer.Serialize(latest),
            JsonSerializer.Serialize(saved.Document.AuxiliaryState.CharacterCareerReputationReceipts!.Single()));
        Assert.IsTrue(WorkspaceAuxiliaryStateIntegrity.IsValidShape(saved.Id, saved.ContentRevision,
            saved.Document.AuxiliaryState), "Receipt shape alone cannot detect the current XML mismatch.");
        Assert.AreEqual(laterMetadataRevision, CharacterCareerReputationTransaction.IsValidHistory(saved));
        NativeSessionPlayInitialization.ValidateNativeSavedRunner(saved);

        var owners = new ReadbackOwners1414();
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var before = JsonNode.Parse(File.ReadAllBytes(path))!;
            Assert.IsNull(before["RetainedRuleSources"]);
            if (!laterMetadataRevision)
            {
                var files = Directory.EnumerateFiles(fixture.Directory, "*", SearchOption.AllDirectories)
                    .ToDictionary(file => file, file => (Bytes: File.ReadAllBytes(file), Written: File.GetLastWriteTimeUtc(file)));
                var directories = Directory.GetDirectories(fixture.Directory, "*", SearchOption.AllDirectories);
                Assert.ThrowsExactly<InvalidOperationException>(() => store.EnrollExistingNativePlaySources(
                    owners, stamp, lease!, saved, fixture.Resolver, fixture.Queries));
                CollectionAssert.AreEquivalent(files.Keys.ToArray(),
                    Directory.GetFiles(fixture.Directory, "*", SearchOption.AllDirectories));
                CollectionAssert.AreEquivalent(directories,
                    Directory.GetDirectories(fixture.Directory, "*", SearchOption.AllDirectories));
                foreach (var file in files)
                {
                    CollectionAssert.AreEqual(file.Value.Bytes, File.ReadAllBytes(file.Key), file.Key);
                    Assert.AreEqual(file.Value.Written, File.GetLastWriteTimeUtc(file.Key), file.Key);
                }
                return;
            }

            var receipt = store.EnrollExistingNativePlaySources(
                owners, stamp, lease!, saved, fixture.Resolver, fixture.Queries);
            Assert.AreEqual(saved.ContentRevision, receipt.ContentRevision);
            Assert.AreEqual(saved.SavedRevision, receipt.SavedRevision);
            var after = JsonNode.Parse(File.ReadAllBytes(path))!;
            Assert.IsNotNull(after["RetainedRuleSources"]!["CurrentEnvironment"]);
            Assert.HasCount(1, after["RetainedRuleSources"]!["RestoreReceipts"]!.AsArray());
            foreach (string field in new[] { "Envelope", "AuxiliaryState", "ContentRevision", "SavedRevision",
                         "DelegatedGmCharacterEdits", "DelegatedGmHistorySegmentStarts" })
                Assert.IsTrue(JsonNode.DeepEquals(before[field], after[field]), field);
        }
    }

    [TestMethod]
    public void Initial_play_readback_admits_real_scoped_projection_before_one_edge_spend()
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true);
        Finalize(fixture);
        var owners = new ReadbackOwners1414();
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
            var saved = store.Get(fixture.WorkspaceId).Value!;
            var journal = new FileSessionLedgerStore(fixture.Directory);
            var edge = new WorkspaceCharacterCareerGearEquipmentService(store, fixture.Resolver, owners, journal)
                .ReadInitialEdge(stamp, saved.Id, saved.ContentRevision);
            Assert.IsNotNull(edge);
            var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
                new ReadbackProfiles1601(), fixture.Resolver, new WorkspaceSessionPlaySource(store, fixture.Resolver));
            var play = new DurableSessionPlayService(journal, resolver).WithOwnerLease(owners, stamp, lease!);
            int evaluations = 0;
            using var listener = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity => { if (activity.OperationName == "admission-evaluate") evaluations++; }
            };
            ActivitySource.AddActivityListener(listener);
            var full = play.GetCharacterProjection(stamp.Owner, saved.Id.Value);
            Assert.IsNull(full.Failure, full.Failure?.Code);
            Assert.IsNotNull(full.Payload);
            Assert.AreEqual(1, evaluations, "The production scoped projection must admit the fifth readback witness.");
            var frame = full.Payload.Overlay;
            Assert.AreEqual(0, frame.Play!.History.Count);
            Assert.AreEqual(edge.State.Edge.AvailableEdge, frame.Trackers.Single(t => t.Definition.TrackerId == "edge").CurrentValue);
            var request = new SessionPatchRequest(frame.OverlayId, frame.BaseCharacterVersion,
                [new("readback-edge-event", frame.OverlayId, frame.BaseCharacterVersion, "readback-device",
                    stamp.Owner.NormalizedValue, 1, SessionEventTypes.ResourceSpend,
                    new System.Collections.Generic.Dictionary<string, RulesetCapabilityValue> {
                        ["trackerId"] = new("string", StringValue: "edge"), ["amount"] = new("integer", IntegerValue: 1)
                    }, DateTimeOffset.UtcNow)]) { OperationId = "readback-edge-confirm" };
            var applied = play.ApplyCharacterPatches(stamp.Owner, saved.Id.Value, request);
            Assert.IsNull(applied.Failure, applied.Failure?.Code);
            Assert.AreEqual(2, evaluations, "Confirmation owns a separate fresh admission.");
            Assert.AreEqual(1, applied.Payload!.Play!.History.Count);
            Assert.AreEqual(edge.State.Edge.AvailableEdge - 1,
                applied.Payload.Trackers.Single(t => t.Definition.TrackerId == "edge").CurrentValue);
        }
    }

    [TestMethod]
    public void Initial_play_readback_reuses_enrollment_but_later_reads_admit_fresh()
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true);
        Finalize(fixture);
        var owners = new ReadbackOwners1414();
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            int evaluations = 0, projections = 0;
            using var listener = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity => { if (activity.OperationName == "admission-evaluate") evaluations++; }
            };
            ActivitySource.AddActivityListener(listener);
            SessionPlayAuthority Project() { projections++; return ReadbackAuthority1414(); }
            var source = new WorkspaceSessionPlaySource(
                FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries), fixture.Resolver);
            var first = source.ReadInitial(owners, stamp, lease!, fixture.WorkspaceId.Value, (_, _, _, _) => Project());
            Assert.AreEqual(1, evaluations, "Enrollment and its immediate readback share one full semantic evaluation.");
            Assert.AreEqual(1, projections);
            var later = source.ReadInitial(owners, stamp, lease!, fixture.WorkspaceId.Value, (_, _, _, _) => Project());
            Assert.AreEqual(2, evaluations, "A separate read of the retained runner must admit afresh.");
            var reopened = new WorkspaceSessionPlaySource(
                FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries), fixture.Resolver);
            _ = reopened.ReadInitial(owners, stamp, lease!, fixture.WorkspaceId.Value, (_, _, _, _) => Project());
            Assert.AreEqual(3, evaluations, "Reopening cannot inherit the prior enrollment observation.");
            Assert.AreEqual(first.Binding, later.Binding);
        }
    }

    [TestMethod]
    [DataRow("owner")]
    [DataRow("record")]
    [DataRow("archive")]
    public void Initial_play_readback_refuses_changes_during_projection(string change)
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true);
        Finalize(fixture);
        var owners = new ReadbackOwners1414();
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var source = new WorkspaceSessionPlaySource(
                FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries), fixture.Resolver);
            int projections = 0;
            bool refused = false;
            try
            {
                _ = source.ReadInitial(owners, stamp, lease!, fixture.WorkspaceId.Value, (_, _, _, _) =>
                {
                    projections++;
                    if (change == "owner") owners.Generation++;
                    else
                    {
                        string path = change == "record"
                            ? Directory.EnumerateFiles(fixture.Directory, fixture.WorkspaceId.Value + ".json",
                                SearchOption.AllDirectories).Single()
                            : Directory.EnumerateFiles(fixture.Directory, "*.bin", SearchOption.AllDirectories).Single();
                        // Equal length and timestamp: freshness is not a stat-only check.
                        var timestamp = File.GetLastWriteTimeUtc(path);
                        var bytes = File.ReadAllBytes(path);
                        bytes[0] ^= 1;
                        File.WriteAllBytes(path, bytes);
                        File.SetLastWriteTimeUtc(path, timestamp);
                    }
                    return ReadbackAuthority1414();
                });
            }
            catch (Exception error) when (error is SessionPlayException or IOException or InvalidOperationException or System.Text.Json.JsonException)
            { refused = true; }
            Assert.IsTrue(refused, "A changed readback must refuse, never retry enrollment or return a projection.");
            Assert.AreEqual(1, projections, "The callback ran once; a refusal must not replay it.");
        }
    }

    private static SessionPlayAuthority ReadbackAuthority1414() => new(
        new(OwnerScope.LocalSingleUser.NormalizedValue, new("runner", "1", "sr5", "runtime-1"), "source", "authority"),
        [], null!, false, [], []);

    private sealed class InitialCaptureProbe1414 : Exception { }

    private sealed class InitialCaptureObserver1414(ICharacterSourceDataResolver inner, Action beforeCapture)
        : ICharacterSourceDataResolver, ICharacterRetainedSettingsExportSource
    {
        public ICharacterSourceDataContext? TryCreateContext(string characterXml) => inner.TryCreateContext(characterXml);
        public ICharacterSourceDataResolver ForCompleteSourceExport()
        {
            beforeCapture();
            return inner is ICharacterRetainedSettingsExportSource export ? export.ForCompleteSourceExport() : inner;
        }
    }

    private sealed class ReadbackRuntime1601 : IActiveRuntimeStatusService
    {
        public ActiveRuntimeStatusProjection? GetActiveProfileStatus(OwnerScope owner, string? rulesetId = null)
            => new("profile", "Profile", "sr5", "runtime-1", "installed");
    }

    private sealed class ReadbackProfiles1601 : ISessionProfileSelectionStore
    {
        public SessionProfileBinding? Get(OwnerScope owner, string characterId) => null;
        public System.Collections.Generic.IReadOnlyList<SessionProfileBinding> List(OwnerScope owner) => [];
        public SessionProfileBinding Upsert(OwnerScope owner, SessionProfileBinding binding) => throw new NotSupportedException();
    }

    private sealed class ReadbackOwners1414 : IOwnerContextLeaseAccessor
    {
        internal int Generation;
        public OwnerScope Current => OwnerScope.LocalSingleUser;
        public OwnerContextStamp Capture() => new(Current, "initial-readback-test", Generation);
        public bool TryAcquire(OwnerContextStamp expected,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IOwnerContextLease? lease)
        {
            lease = expected == Capture() ? new Lease(expected) : null;
            return lease is not null;
        }
        private sealed class Lease(OwnerContextStamp stamp) : IOwnerContextLease
        {
            public OwnerContextStamp Stamp => stamp;
            public void Dispose() { }
        }
    }
}

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Initial_native_completion_replays_once_through_first_semantic_validation(bool orderedHistory)
    {
        using var context = DisplayReceiptHistoryContext4975(orderedHistory);
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = CompleteDisplayReceiptHistory4975(context, store, writes, orderedHistory);
        var saved = store.Get(context.WorkspaceId).Value!;
        var committed = PersistedBytes925(context);
        Assert.IsNull(JsonNode.Parse(File.ReadAllBytes(Record418(context)))!["RetainedRuleSources"]!["CurrentEnvironment"]);
        int replays = 0, admissions = 0;
        int thread = Environment.CurrentManagedThreadId;
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (Environment.CurrentManagedThreadId != thread) return;
                if (activity.OperationName == "SelectedReplay") replays++;
                if (activity.OperationName == "admission-evaluate")
                {
                    admissions++;
                    // This is after WithValidatedCreationReceiptHistory, and
                    // before candidate preparation or any enrollment write.
                    throw new NativeCompletionStop1414();
                }
            }
        };
        ActivitySource.AddActivityListener(listener);

        ReadUntilEvaluation(supplied: false);
        Assert.AreEqual(1, replays, "The ID target read and first semantic history check share one selected calculation.");
        ReadUntilEvaluation(supplied: false);
        Assert.AreEqual(2, replays, "Another operation must earn a new calculation even under the same owner.");
        ReadUntilEvaluation(supplied: true);
        Assert.AreEqual(4, replays, "The independent supplied-document path still performs both selected replays.");
        Assert.AreEqual(3, admissions, "Every attempt reaches its first semantic evaluation exactly once.");
        AssertPersistedBytes925(context, committed);
        writes.AssertSingleSaveAttempt(prepared);

        void ReadUntilEvaluation(bool supplied)
        {
            var parent = Activity.Current;
            try
            {
                Assert.ThrowsExactly<NativeCompletionStop1414>(() => DisplayLease4975(prepared.Owners, lease =>
                    supplied ? store.EnrollExistingNativePlaySources(prepared.Owners, prepared.Owners.Capture(), lease,
                        saved, context.Resolver, context.Queries)
                    : store.EnrollInitialNativePlaySources(prepared.Owners, prepared.Owners.Capture(), lease,
                        context.WorkspaceId, context.Resolver)));
            }
            finally { Activity.Current = parent; }
        }
    }

    [TestMethod]
    [DataRow(false, "source")]
    [DataRow(true, "source")]
    [DataRow(false, "receipt")]
    [DataRow(true, "receipt")]
    [DataRow(false, "authority")]
    [DataRow(true, "authority")]
    [DataRow(false, "campaign")]
    [DataRow(true, "campaign")]
    [DataRow(false, "owner")]
    [DataRow(true, "owner")]
    public void Initial_native_completion_refuses_changed_inputs_before_semantic_borrow(bool orderedHistory, string change)
    {
        using var context = DisplayReceiptHistoryContext4975(orderedHistory);
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = CompleteDisplayReceiptHistory4975(context, store, writes, orderedHistory);
        string recordPath = Record418(context), sourcePath = DisplaySource4975(context, prepared);
        var expectedRecord = File.ReadAllBytes(recordPath);
        var expectedSource = File.ReadAllBytes(sourcePath);
        var recordTime = File.GetLastWriteTimeUtc(recordPath);
        var sourceTime = File.GetLastWriteTimeUtc(sourcePath);
        var owners = new NativeCompletionOwners1414();
        var stamp = owners.Capture();
        int recoveries = 0, replays = 0, callbacksReturned = 0, admissions = 0;
        int thread = Environment.CurrentManagedThreadId;
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (Environment.CurrentManagedThreadId != thread) return;
                if (activity.OperationName == "SelectedReplay") replays++;
                if (activity.OperationName == "admission-evaluate") admissions++;
            },
            ActivityStopped = activity =>
            {
                if (Environment.CurrentManagedThreadId != thread || activity.OperationName != "record-rule-sources"
                    || ++recoveries != 2) return;
                Assert.AreEqual(1, replays, "Mutation follows the initial target's selected replay.");
                // The independent enrollment recovery has opened. Return
                // normally after tampering; no injected failure causes refusal.
                if (change == "owner") owners.Generation++;
                else if (change == "source")
                {
                    expectedSource[^1] ^= 1;
                    File.WriteAllBytes(sourcePath, expectedSource);
                    File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                }
                else
                {
                    var record = JsonNode.Parse(expectedRecord)!;
                    JsonNode target = change switch
                    {
                        "receipt" => record["AuxiliaryState"]!["CharacterCreationFinalizationReceipts"]![0]!["Receipt"]!,
                        "authority" => record["AuxiliaryState"]!["CharacterCreationFinalizationArchive"]!["CompletionAuthority"]!,
                        "campaign" => record["RetainedRuleSources"]!["CommittedCampaign"]!,
                        _ => throw new AssertFailedException("Unknown input.")
                    };
                    string field = change == "authority" ? "AuthorityDigest" : "ReceiptDigest";
                    string digest = target[field]!.GetValue<string>();
                    target[field] = digest[..^1] + (digest[^1] == '0' ? "1" : "0");
                    File.WriteAllText(recordPath, record.ToJsonString());
                    File.SetLastWriteTimeUtc(recordPath, recordTime);
                    expectedRecord = File.ReadAllBytes(recordPath);
                }
                callbacksReturned++;
            }
        };
        ActivitySource.AddActivityListener(listener);
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            bool refused = false;
            try { store.EnrollInitialNativePlaySources(owners, stamp, lease!, context.WorkspaceId, context.Resolver); }
            catch (Exception error) when (error is IOException or InvalidOperationException or SessionPlayException)
            { refused = true; }
            Assert.IsTrue(refused, "Changed inputs must refuse without publication or an independent replay fallback.");
        }
        Assert.AreEqual(1, callbacksReturned, "The mutation callback must return normally exactly once.");
        Assert.AreEqual(1, replays, "A stale borrower cannot replay to replace its original observation.");
        Assert.AreEqual(0, admissions);
        CollectionAssert.AreEqual(expectedRecord, File.ReadAllBytes(recordPath));
        CollectionAssert.AreEqual(expectedSource, File.ReadAllBytes(sourcePath));
        Assert.AreEqual(recordTime, File.GetLastWriteTimeUtc(recordPath));
        Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
        Assert.IsNull(JsonNode.Parse(expectedRecord)!["RetainedRuleSources"]!["CurrentEnvironment"]);
        Assert.IsNull(JsonNode.Parse(expectedRecord)!["LocalHistory"]!["LastRestore"]);
        // CompleteDisplayReceiptHistory4975 already checked the original digest.
        // A refused enrollment must leave even a deliberately damaged capture untouched.
        writes.AssertSingleSaveWrites(sourcePath);
        string digestAfterRefusal = RetainedCharacterRuleSourceInputs.Digest(expectedSource);
        if (change == "source")
            Assert.AreNotEqual(prepared.Command.Proposal.RuleSourceCaptureDigest, digestAfterRefusal);
        else
            Assert.AreEqual(prepared.Command.Proposal.RuleSourceCaptureDigest, digestAfterRefusal);
    }

    private sealed class NativeCompletionStop1414 : Exception { }

    private sealed class NativeCompletionOwners1414 : IOwnerContextLeaseAccessor
    {
        internal int Generation;
        public OwnerScope Current => OwnerScope.LocalSingleUser;
        public OwnerContextStamp Capture() => new(Current, "initial-native-completion-test", Generation);
        public bool TryAcquire(OwnerContextStamp expected,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IOwnerContextLease? lease)
        {
            lease = expected == Capture() ? new Lease(expected) : null;
            return lease is not null;
        }
        private sealed class Lease(OwnerContextStamp stamp) : IOwnerContextLease
        {
            public OwnerContextStamp Stamp => stamp;
            public void Dispose() { }
        }
    }
}
