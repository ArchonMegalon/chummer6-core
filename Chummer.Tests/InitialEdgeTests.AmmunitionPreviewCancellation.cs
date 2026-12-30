using System.Diagnostics;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Ammunition_preview_cancels_under_lease_and_preserves_direct_or_continued_reads(bool continued)
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(
            includeGearReview: true, includeNonEmptyPurchases: false,
            buildMethod: CharacterCreationBuildMethods.Priority);
        var (store, saved, _) = CreateManualPistol(fixture, buyAmmunition: true, CharacterCreationBuildMethods.Priority);
        var owners = new ReadbackOwners1414();
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var journal = new FileSessionLedgerStore(fixture.Directory);
            var source = new WorkspaceSessionPlaySource(store, fixture.Resolver);
            var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
                new ReadbackProfiles1601(), fixture.Resolver, source);
            var play = new DurableSessionPlayService(journal, resolver).WithOwnerLease(owners, stamp, lease!);
            var initial = play.GetCharacterProjection(stamp.Owner, saved.Id.Value);
            Assert.IsNull(initial.Failure, initial.Failure?.Code);
            Assert.IsNotNull(initial.Payload);
            var frame = initial.Payload.Overlay;
            var weapon = frame.Play!.Weapons.Single();
            var ammunition = frame.Play.Ammunition!;
            var reload = new SessionPatchRequest(frame.OverlayId, frame.BaseCharacterVersion,
                [new("cancel-preview-reload-event", frame.OverlayId, frame.BaseCharacterVersion,
                    "cancel-preview-device", stamp.Owner.NormalizedValue, 1, SessionPlayEventTypes.WeaponReload,
                    new Dictionary<string, RulesetCapabilityValue>
                    {
                        ["weaponId"] = new("string", StringValue: weapon.Identity.WeaponId.ToString("D")),
                        ["gearId"] = new("string", StringValue: ammunition.Inventory.Single().GearId.ToString("D")),
                        ["feed"] = new("string", StringValue: ammunition.Weapons.Single().Feeds.Single().Id),
                        ["rounds"] = new("integer", IntegerValue: 6),
                        ["kind"] = new("string", StringValue: nameof(SessionPlayAmmoTransferKind.Reload)),
                        ["revision"] = new("string", StringValue: weapon.Revision),
                        ["ammoRevision"] = new("string", StringValue: ammunition.Revision)
                    }, new DateTimeOffset(2080, 1, 1, 0, 0, 0, TimeSpan.Zero))])
            { OperationId = "cancel-preview-reload" };
            var review = play.PreviewCharacterAmmunition5701(stamp.Owner, saved.Id.Value, reload);
            Assert.IsNull(review.Failure, review.Failure?.Code);
            Assert.IsNotNull(review.Payload);
            var loaded = play.ConfirmCharacterAmmunition5701(stamp.Owner, saved.Id.Value, review.Payload, true);
            Assert.IsNull(loaded.Failure, loaded.Failure?.Code);
            Assert.IsNotNull(loaded.Payload);
            frame = loaded.Payload;
            if (continued)
            {
                var canonical = new WorkspaceSessionConditionTransferStore(store, resolver, owners, stamp, lease!);
                var transfer = play.ReviewConditionTransfer(stamp.Owner, saved.Id.Value, "cancel-preview-transfer", canonical);
                Assert.IsNull(transfer.Failure, transfer.Failure?.Code);
                Assert.IsNotNull(transfer.Payload);
                var applied = play.TransferCondition(stamp.Owner, saved.Id.Value, transfer.Payload, true, canonical);
                Assert.IsNull(applied.Failure, applied.Failure?.Code);
                var projection = play.GetCharacterProjection(stamp.Owner, saved.Id.Value);
                Assert.IsNull(projection.Failure, projection.Failure?.Code);
                Assert.IsNotNull(projection.Payload);
                frame = projection.Payload.Overlay;
            }

            weapon = frame.Play!.Weapons.Single();
            var fire = new SessionPatchRequest(frame.OverlayId, frame.BaseCharacterVersion,
                [new("cancel-preview-fire-event", frame.OverlayId, frame.BaseCharacterVersion,
                    "cancel-preview-device", stamp.Owner.NormalizedValue, frame.Play.History.Count + 1L,
                    SessionPlayEventTypes.WeaponFire, new Dictionary<string, RulesetCapabilityValue>
                    {
                        ["weaponId"] = new("string", StringValue: weapon.Identity.WeaponId.ToString("D")),
                        ["revision"] = new("string", StringValue: weapon.Revision),
                        ["mode"] = new("string", StringValue: nameof(CharacterWeaponFireMode.SingleShot)),
                        ["confirmPartial"] = new("boolean", BooleanValue: false)
                    }, new DateTimeOffset(2080, 1, 1, 0, 0, 1, TimeSpan.Zero),
                    ParentEventId: frame.Play.History.Last().EventId)])
            { OperationId = "cancel-preview-fire" };
            var before = Directory.EnumerateFiles(fixture.Directory, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, File.ReadAllBytes);
            // The journal now contains a real reload and, in the continued case, a
            // completed condition transfer. Ignoring a supplied read here would
            // return a valid fire preview against the freshly loaded six rounds.
            var foreign = new ForeignEquipmentRead();
            var rejected = play.PreviewCharacterAmmunition5701(stamp.Owner, saved.Id.Value,
                fire, CancellationToken.None, foreign);
            Assert.IsNotNull(rejected.Failure);
            Assert.IsNull(rejected.Payload);
            Assert.IsTrue(foreign.Disposed);
            AssertUnchanged();

            var canceled = new ForeignEquipmentRead();
            var canceledToken = new CancellationToken(canceled: true);
            var canceledError = Assert.ThrowsExactly<OperationCanceledException>(() =>
                play.PreviewCharacterAmmunition5701(stamp.Owner, saved.Id.Value, fire, canceledToken, canceled));
            Assert.AreEqual(canceledToken, canceledError.CancellationToken);
            Assert.IsTrue(canceled.Disposed);
            AssertUnchanged();

            var probe = new AmmunitionReadProbe(source);
            resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
                new ReadbackProfiles1601(), fixture.Resolver, probe);
            play = new DurableSessionPlayService(journal, resolver).WithOwnerLease(owners, stamp, lease!);

            // This probe supports the ordinary authority reads but cannot accept
            // an equipment calculation. The service must not silently retry cold.
            var unsupported = new ForeignEquipmentRead();
            var refused = play.PreviewCharacterAmmunition5701(stamp.Owner, saved.Id.Value,
                fire, CancellationToken.None, unsupported);
            Assert.AreEqual(continued ? "session-continuation-custody-unavailable" :
                "session-current-source-store-unavailable", refused.Failure?.Code);
            Assert.IsTrue(unsupported.Disposed);
            Assert.AreEqual(0, probe.DirectReads + probe.ContinuationReads + probe.Projections);
            AssertUnchanged();

            foreach (string point in new[] { "before-read", "archive", "projection" })
            {
                using var cancellation = new CancellationTokenSource();
                probe.Reset();
                probe.AfterProjection = point == "projection" ? cancellation.Cancel : null;
                int thread = Environment.CurrentManagedThreadId;
                int imports = 0;
                using var listener = new ActivityListener
                {
                    ShouldListenTo = activitySource => activitySource.Name == "Chummer.Startup.Shell8910",
                    Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                    ActivityStarted = activity =>
                    {
                        if (Environment.CurrentManagedThreadId != thread || activity.OperationName != "record-capture-import") return;
                        imports++;
                        if (point == "archive") cancellation.Cancel();
                    }
                };
                ActivitySource.AddActivityListener(listener);
                if (point == "before-read") cancellation.Cancel();
                var error = Assert.ThrowsExactly<OperationCanceledException>(() =>
                    play.PreviewCharacterAmmunition5701(stamp.Owner, saved.Id.Value, fire, cancellation.Token));
                Assert.AreEqual(cancellation.Token, error.CancellationToken);
                Assert.AreEqual(point == "projection" ? 1 : 0, probe.Projections);
                if (point == "before-read") Assert.AreEqual(0, probe.DirectReads + probe.ContinuationReads);
                else
                {
                    Assert.AreEqual(cancellation.Token, probe.Token);
                    Assert.AreEqual(continued ? 0 : 1, probe.DirectReads);
                    Assert.AreEqual(continued ? 1 : 0, probe.ContinuationReads);
                }
                if (point == "archive") Assert.AreEqual(1, imports, "Cancellation must stop before another archive replay.");
                if (point == "before-read") Assert.AreEqual(0, imports);
                AssertUnchanged();
            }

            probe.Reset();
            // A fresh token and the old API both reopen/admit the real source after
            // cancellation. Neither may inherit cancellation or a retired read scope.
            using var freshCancellation = new CancellationTokenSource();
            var fresh = play.PreviewCharacterAmmunition5701(stamp.Owner, saved.Id.Value, fire, freshCancellation.Token);
            var legacy = play.PreviewCharacterAmmunition5701(stamp.Owner, saved.Id.Value, fire);
            Assert.IsNull(fresh.Failure, fresh.Failure?.Code);
            Assert.IsNull(legacy.Failure, legacy.Failure?.Code);
            Assert.IsNotNull(fresh.Payload);
            Assert.AreEqual(JsonSerializer.Serialize(fresh.Payload), JsonSerializer.Serialize(legacy.Payload));
            Assert.AreEqual(continued ? 0 : 2, probe.DirectReads);
            Assert.AreEqual(continued ? 2 : 0, probe.ContinuationReads);
            Assert.AreEqual(2, probe.Projections);
            Assert.AreEqual(6, fresh.Payload.Before.Weapons.Single().LoadedRounds);
            Assert.AreEqual(5, fresh.Payload.After.Weapons.Single().LoadedRounds);
            var repeated = play.PreviewCharacterAmmunition5701(stamp.Owner, saved.Id.Value,
                fire with { OperationId = reload.OperationId }, freshCancellation.Token);
            Assert.AreEqual("original-operation-needs-inspection", repeated.Failure?.Code);
            var reordered = play.PreviewCharacterAmmunition5701(stamp.Owner, saved.Id.Value,
                fire with { Events = [fire.Events.Single() with { ParentEventId = null }] }, freshCancellation.Token);
            Assert.AreEqual("event-order-divergence", reordered.Failure?.Code);
            AssertUnchanged();
            freshCancellation.Cancel();
            var confirmed = play.ConfirmCharacterAmmunition5701(stamp.Owner, saved.Id.Value, fresh.Payload, true);
            Assert.IsNull(confirmed.Failure, confirmed.Failure?.Code);
            Assert.HasCount(2, journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadOperations()));

            void AssertUnchanged()
            {
                CollectionAssert.AreEquivalent(before.Keys.ToArray(), Directory.GetFiles(fixture.Directory, "*", SearchOption.AllDirectories));
                foreach (var file in before) CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(file.Key), file.Key);
            }
        }
    }

    private sealed class ForeignEquipmentRead : WorkspaceAmmunitionPreviewRead
    {
        internal bool Disposed { get; private set; }
        public override void Dispose() => Disposed = true;
    }

    private sealed class AmmunitionReadProbe(WorkspaceSessionPlaySource inner) : ISessionPlayWorkspaceAuthoritySource
    {
        internal int DirectReads, ContinuationReads, Projections;
        internal CancellationToken Token;
        internal Action? AfterProjection;
        internal void Reset() { DirectReads = ContinuationReads = Projections = 0; Token = default; AfterProjection = null; }
        public SessionPlayAuthority Read(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected, IOwnerContextLease lease,
            string characterId, Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, SessionPlayAuthority> project)
            => throw new AssertFailedException("The cancellable current-source path must be used.");
        public SessionPlayAuthority ReadCurrent5699(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
            IOwnerContextLease lease, string characterId,
            Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
            CancellationToken cancellationToken)
        {
            DirectReads++; Token = cancellationToken;
            return inner.ReadCurrent5699(owners, expected, lease, characterId, Project, cancellationToken);
            SessionPlayAuthority Project(WorkspaceStoredDocument saved, ICharacterSourceDataResolver sources,
                string? environment, CharacterCurrentRuleEnvironmentContext? context)
            { Projections++; var value = project(saved, sources, environment, context); AfterProjection?.Invoke(); return value; }
        }
        public SessionConditionTransferBinding ReadContinuationCurrent5699(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
            IOwnerContextLease lease, string characterId,
            Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
            CancellationToken cancellationToken)
        {
            ContinuationReads++; Token = cancellationToken;
            return inner.ReadContinuationCurrent5699(owners, expected, lease, characterId, Project, cancellationToken);
            SessionPlayAuthority Project(WorkspaceStoredDocument saved, ICharacterSourceDataResolver sources,
                string? environment, CharacterCurrentRuleEnvironmentContext? context)
            { Projections++; var value = project(saved, sources, environment, context); AfterProjection?.Invoke(); return value; }
        }
    }
}
