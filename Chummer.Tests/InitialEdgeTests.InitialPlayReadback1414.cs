using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Chummer.Application.Content;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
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
