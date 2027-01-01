using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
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
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    [TestMethod]
    public void Initial_projection_cancellation_inside_owner_lease_leaves_no_origin_or_operation()
    {
        var directory = Directory.CreateTempSubdirectory("chummer-initial-cancellation-");
        try
        {
            var owners = new ReadbackOwners1414();
            var stamp = owners.Capture();
            Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
            using (lease)
            using (var cancellation = new CancellationTokenSource())
            using (var fresh = new CancellationTokenSource())
            {
                const string characterId = "initial-cancellation-character";
                var journal = new FileSessionLedgerStore(directory.FullName);
                var resolver = new InitialProjectionCancellationProbe(cancellation);
                var play = new DurableSessionPlayService(journal, resolver).WithOwnerLease(owners, stamp, lease!);

                var error = Assert.ThrowsExactly<OperationCanceledException>(() =>
                    play.GetCharacterProjection(stamp.Owner, characterId, cancellation.Token));
                Assert.AreEqual(cancellation.Token, error.CancellationToken);
                Assert.AreEqual(1, resolver.InitialReads, "Cancellation must occur inside the original leased initial read.");
                Assert.AreEqual(cancellation.Token, resolver.Token, "The initial resolver must observe the caller token.");
                Assert.AreSame(owners, resolver.Owners);
                Assert.AreEqual(stamp, resolver.Expected);
                Assert.AreSame(lease, resolver.Lease);
                Assert.AreEqual(characterId, resolver.CharacterId);
                AssertEmptyJournal();

                var retry = play.GetCharacterProjection(stamp.Owner, characterId, fresh.Token);
                Assert.IsNotNull(retry.Failure, "The fresh call must reach the diagnostic initial resolver.");
                Assert.AreEqual("initial-projection-probe-reached", retry.Failure.Code);
                Assert.AreEqual(2, resolver.InitialReads, "The same journal and owner must admit another initial read.");
                Assert.AreEqual(fresh.Token, resolver.Token, "The retry must use its own uncancelled token.");
                AssertEmptyJournal();

                void AssertEmptyJournal()
                {
                    var state = journal.Inspect(stamp.Owner, characterId,
                        reader => (Origin: reader?.ReadOrigin(), Operations: reader?.ReadOperations().Count ?? 0));
                    Assert.IsNull(state.Origin, "A cancelled or unavailable initial read must not publish an origin.");
                    Assert.AreEqual(0, state.Operations, "An initial projection read must not publish an operation.");
                }
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void Initial_projection_cancellation_preserves_exactly_one_successful_source_capture_across_reopen()
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true);
        Finalize(fixture);
        var owners = new ReadbackOwners1414();
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var id = fixture.WorkspaceId;
            var path = Directory.EnumerateFiles(fixture.Directory, id.Value + ".json", SearchOption.AllDirectories).Single();
            var before = File.ReadAllBytes(path);
            var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
            using var preparation = new CancellationTokenSource();
            var interrupted = new WorkspaceSessionPlaySource(store,
                new InitialCaptureObserver1414(fixture.Resolver, preparation.Cancel));
            var cancelled = Assert.ThrowsExactly<OperationCanceledException>(() =>
                interrupted.ReadInitial(owners, stamp, lease!, id.Value,
                    (_, _, _, _) => throw new AssertFailedException("Cancelled preparation reached projection."), preparation.Token));
            Assert.AreEqual(preparation.Token, cancelled.CancellationToken);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path), "Cancelled preparation must leave the saved runner alone.");

            int evaluations = 0, projections = 0;
            using var listener = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = a => { if (a.OperationName == "admission-evaluate") evaluations++; }
            };
            ActivitySource.AddActivityListener(listener);
            using var readback = new CancellationTokenSource();
            var source = new WorkspaceSessionPlaySource(store, fixture.Resolver);
            var stopped = Assert.ThrowsExactly<OperationCanceledException>(() =>
                source.ReadInitial(owners, stamp, lease!, id.Value, (_, _, _, _) =>
                {
                    projections++;
                    readback.Cancel();
                    return ReadbackAuthority1414();
                }, readback.Token));
            Assert.AreEqual(readback.Token, stopped.CancellationToken);
            Assert.AreEqual(1, projections);
            Assert.AreEqual(1, evaluations, "Cancellable readback must retain the single enrollment evaluation.");
            var committed = File.ReadAllBytes(path);
            using var record = JsonDocument.Parse(committed);
            Assert.AreEqual(1, record.RootElement.GetProperty("RetainedRuleSources").GetProperty("RestoreReceipts").GetArrayLength());

            using var fresh = new CancellationTokenSource();
            var reopened = new WorkspaceSessionPlaySource(
                FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries), fixture.Resolver);
            var frame = reopened.ReadInitial(owners, stamp, lease!, id.Value, (_, _, _, _) => ReadbackAuthority1414(), fresh.Token);
            Assert.AreEqual(ReadbackAuthority1414().Binding, frame.Binding);
            Assert.AreEqual(2, evaluations, "The reopened runner must admit a fresh projection.");
            CollectionAssert.AreEqual(committed, File.ReadAllBytes(path), "Reopening must not enroll a second time.");
        }
    }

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

            foreach (string point in new[] { "before-read", "archive", "source", "projection" })
            {
                using var cancellation = new CancellationTokenSource();
                probe.Reset();
                probe.AfterProjection = point == "projection" ? cancellation.Cancel : null;
                probe.AfterSourceRead = point == "source" ? cancellation.Cancel : null;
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
                Assert.AreEqual(point is "source" or "projection" ? 1 : 0, probe.Projections);
                if (point == "before-read") Assert.AreEqual(0, probe.DirectReads + probe.ContinuationReads);
                else
                {
                    Assert.AreEqual(cancellation.Token, probe.Token);
                    Assert.AreEqual(continued ? 0 : 1, probe.DirectReads);
                    Assert.AreEqual(continued ? 1 : 0, probe.ContinuationReads);
                }
                if (point == "archive") Assert.AreEqual(1, imports, "Cancellation must stop before another archive replay.");
                if (point == "before-read") Assert.AreEqual(0, imports);
                if (point == "source")
                    Assert.AreEqual(1, probe.SourceReads, "Cancellation during grant capture must stop before sheet source evaluation.");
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

            probe.Reset();
            using (var projectionCancellation = new CancellationTokenSource())
            {
                probe.AfterProjection = projectionCancellation.Cancel;
                var projectionError = Assert.ThrowsExactly<OperationCanceledException>(() =>
                    play.GetCharacterProjection(stamp.Owner, saved.Id.Value, projectionCancellation.Token));
                Assert.AreEqual(projectionCancellation.Token, projectionError.CancellationToken);
                Assert.AreEqual(projectionCancellation.Token, probe.Token,
                    "An existing origin must pass the caller token to its current-source read.");
                Assert.AreEqual(1, probe.Projections, "Cancellation must occur inside the existing-origin projection.");
                AssertUnchanged();
            }
            probe.Reset();
            var freshProjection = play.GetCharacterProjection(stamp.Owner, saved.Id.Value, freshCancellation.Token);
            Assert.IsNull(freshProjection.Failure, freshProjection.Failure?.Code);
            Assert.IsNotNull(freshProjection.Payload);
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

    [TestMethod]
    public void Cancelling_during_an_owner_lookup_stops_before_source_validation_or_the_next_item()
    {
        using var cancelled = new CancellationTokenSource();
        var context = new CancellingOwnerSource(cancelled);
        var root = new XElement("character", new XElement("qualities",
            Enumerable.Range(0, 2).Select(_ => new XElement("quality",
                new XElement("guid", Guid.NewGuid()), new XElement("sourceid", Guid.NewGuid())))));
        var original = new XElement(root);
        var checks = new List<Func<bool>>();
        CharacterSheetOwnerGraph? traits = null;

        var error = Assert.ThrowsExactly<OperationCanceledException>(() =>
            CharacterSheetOwnerGraph.Resolve(root, context, checks, new XElement("metatype"),
                new XElement("settings"), Guid.NewGuid(), out traits, cancellationToken: cancelled.Token));

        Assert.AreEqual(cancelled.Token, error.CancellationToken);
        Assert.AreEqual(1, context.Reads);
        Assert.HasCount(0, checks);
        Assert.IsNull(traits);
        Assert.IsTrue(XNode.DeepEquals(original, root));
    }

    private sealed class CancellingOwnerSource(CancellationTokenSource cancelled) : ICharacterSourceDataContext
    {
        internal int Reads { get; private set; }

        public bool TryResolveCareerQualitySource(Guid sourceId, out CharacterCareerQualitySource? source)
        {
            Reads++;
            cancelled.Cancel();
            source = null;
            return false;
        }

        public bool TryResolveCyberwareGradeDeviceRating(string gradeName, string improvementSource, out int deviceRating)
            => throw new AssertFailedException("Unexpected grade read.");

        public bool TryResolveVehicleModBonuses(string sourceId, string name, out CharacterVehicleModSourceBonuses bonuses)
            => throw new AssertFailedException("Unexpected vehicle read.");
    }

    [TestMethod]
    public void Imported_ammunition_preview_stops_at_the_first_cancelled_retained_read()
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(
            includeGearReview: true, includeNonEmptyPurchases: false,
            buildMethod: CharacterCreationBuildMethods.Priority);
        var (_, saved, _) = CreateManualPistol(fixture, buyAmmunition: true, CharacterCreationBuildMethods.Priority);
        // Import a mundane Priority character under the shipped full settings row.
        // The imported observation has no native completion or purchase history.
        var character = XElement.Parse(saved.Document.Content);
        character.Elements(CharacterCreationLifestyleMechanicsRules.CapabilityElement).Remove();
        var profiles = XDocument.Load(Path.Combine(
            CharacterCreationFinalizationServiceTests.ReadyContext.FindCoreRoot(),
            "Chummer", "data", "settings-all-sources.xml"));
        var priority = profiles.Descendants("setting")
            .Single(row => row.Element("buildmethod")?.Value == CharacterCreationBuildMethods.Priority);
        character.SetElementValue("settings", priority.Element("id")!.Value);
        var xml = character.ToString(SaveOptions.DisableFormatting);
        var imported = new WorkspaceStoredDocument(new(Guid.NewGuid().ToString("N")),
            new WorkspaceDocument(xml, "sr5"), 1, 1, DateTimeOffset.UnixEpoch);
        var provider = fixture.Resolver as ICharacterCreationRuleSourceCapture;
        Assert.IsNotNull(provider);
        Assert.IsTrue(provider.TryCaptureChummer5aRuleSources(xml,
            Chummer5aLegacyImportCompatibility.ProfileV2, out var capture, out _));
        Assert.IsNotNull(capture);
        var admitted = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(
            imported, capture, fixture.Queries);
        Assert.IsNotNull(admitted);
        Assert.AreEqual(CharacterCurrentRuleStage.Career, admitted.Stage);
        Assert.AreEqual(CurrentCharacterRuleSourceSemantics.ProfileV9, admitted.SemanticsProfile);
        Assert.AreEqual(CurrentCharacterRuleSourceSemantics.FingerprintV9, admitted.SemanticsFingerprint);
        var initial = CharacterSheetDerivedQuery.ParsePlayAmmunition5701(imported, fixture.Resolver, [],
            out var initialWeapons, out var initialAmmunition, admitted, CancellationToken.None);
        Assert.IsNull(initial.UnavailableReason, initial.UnavailableReason);
        Assert.HasCount(1, initialWeapons);
        Assert.IsNotNull(initialAmmunition);

        // Wrap the retained resolver after admission. The ambient resolver is never
        // the authority for an imported sheet. All source data come from the capture.
        using var cancelled = new CancellationTokenSource();
        int reads = 0;
        var observed = new ObservedImportCapture(capture, () =>
        {
            if (++reads == 1) cancelled.Cancel();
        });
        var current = new CharacterCurrentRuleEnvironmentContext(imported, observed, fixture.Queries,
            admitted.Stage, admitted.SemanticsProfile, admitted.SemanticsFingerprint);
        Assert.AreEqual(admitted.BindingDigest, current.BindingDigest);
        var files = Directory.GetFiles(fixture.Directory, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        var error = Assert.ThrowsExactly<OperationCanceledException>(() =>
            CharacterSheetDerivedQuery.ParsePlayAmmunition5701(imported, fixture.Resolver, [],
                out _, out _, current, cancelled.Token));
        Assert.AreEqual(cancelled.Token, error.CancellationToken);
        Assert.AreEqual(1, reads, "The cancelled imported sheet continued into another retained read.");

        reads = 0;
        using var fresh = new CancellationTokenSource();
        var sheet = CharacterSheetDerivedQuery.ParsePlayAmmunition5701(imported, fixture.Resolver, [],
            out var weapons, out var ammunition, current, fresh.Token);
        Assert.IsNull(sheet.UnavailableReason, sheet.UnavailableReason);
        Assert.IsTrue(reads > 1, "The control must reach a later retained read.");
        Assert.HasCount(1, weapons);
        Assert.IsNotNull(ammunition);
        Assert.AreEqual(xml, imported.Document.Content);
        CollectionAssert.AreEquivalent(files.Keys.ToArray(), Directory.GetFiles(fixture.Directory, "*", SearchOption.AllDirectories));
        foreach (var file in files) CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(file.Key), file.Key);
    }

    private sealed class InitialProjectionCancellationProbe(CancellationTokenSource cancellation)
        : ISessionPlayAuthorityResolver
    {
        internal int InitialReads;
        internal CancellationToken Token;
        internal IOwnerContextLeaseAccessor? Owners;
        internal OwnerContextStamp Expected;
        internal IOwnerContextLease? Lease;
        internal string? CharacterId;

        public SessionPlayAuthority Resolve(OwnerScope owner, string characterId)
            => throw new AssertFailedException("The original owner lease must reach the initial resolver.");

        public SessionPlayAuthority ResolveInitialWithOwnerLease(IOwnerContextLeaseAccessor owners,
            OwnerContextStamp expected, IOwnerContextLease lease, string characterId)
            => throw new AssertFailedException("The initial owner-lease read must receive the caller token.");

        public SessionPlayAuthority ResolveInitialWithOwnerLease(IOwnerContextLeaseAccessor owners,
            OwnerContextStamp expected, IOwnerContextLease lease, string characterId, CancellationToken cancellationToken)
        {
            InitialReads++;
            Owners = owners;
            Expected = expected;
            Lease = lease;
            CharacterId = characterId;
            Token = cancellationToken;
            if (InitialReads == 1) cancellation.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            throw new SessionPlayException(SessionPlayFailures.Unavailable("initial-projection-probe-reached"));
        }
    }

    private sealed class ObservedImportCapture(CharacterCreationRuleSourceCapture inner, Action afterRead)
        : CharacterCreationRuleSourceCapture
    {
        public override string IntegrityDigest => inner.IntegrityDigest;
        public override string EffectivePolicyDigest => inner.EffectivePolicyDigest;
        public override string? CompatibilityProfile => inner.CompatibilityProfile;
        public override string CompatibilityStatus => inner.CompatibilityStatus;
        public override string? RequiredPackageSetDigest => inner.RequiredPackageSetDigest;
        public override IReadOnlyList<ArtifactVersionReference> RequiredRulePacks => inner.RequiredRulePacks;
        public override IReadOnlyList<RulePackAssetDescriptor> RequiredAssets => inner.RequiredAssets;
        public override IReadOnlyList<RulePackAssetDescriptor> OrderedCustomSources => inner.OrderedCustomSources;
        public override IReadOnlyList<RulePackResolutionDiagnostic> CompatibilityDiagnostics => inner.CompatibilityDiagnostics;
        public override CharacterCreationSourcebookSelectionAuthority? SourcebookSelection => inner.SourcebookSelection;
        public override byte[] ExportPrivateInputs() => inner.ExportPrivateInputs();
        public override ICharacterSourceDataResolver CreateReplayResolver() => inner.CreateReplayResolver();
        public override bool MatchesOriginalCharacter(string xml) => inner.MatchesOriginalCharacter(xml);
        public override CharacterCreationRuleSourceResolution? CreateCurrentEnvironmentResolution(
            string semanticsProfile, string semanticsFingerprint)
            => inner.CreateCurrentEnvironmentResolution(semanticsProfile, semanticsFingerprint) is { } retained
                ? new ObservedImportResolution(retained, afterRead) : null;
    }

    private sealed class ObservedImportResolution(CharacterCreationRuleSourceResolution inner, Action afterRead)
        : CharacterCreationRuleSourceResolution
    {
        public override ICharacterSourceDataResolver Resolver { get; } =
            new CancellationSourceResolver(inner.Resolver, afterRead);
        public override IReadOnlyDictionary<string, string> ConsumeSkillLimits(IReadOnlyDictionary<string, int> completedLimits)
            => inner.ConsumeSkillLimits(completedLimits);
    }

    private sealed class ForeignEquipmentRead : WorkspaceAmmunitionPreviewRead
    {
        internal bool Disposed { get; private set; }
        public override void Dispose() => Disposed = true;
    }

    private sealed class CancellationSourceResolver(ICharacterSourceDataResolver inner, Action afterRead)
        : ICharacterSourceDataResolver
    {
        public ICharacterSourceDataContext? TryCreateContext(string xml)
        {
            var context = inner.TryCreateContext(xml);
            afterRead();
            return context;
        }
    }

    private sealed class AmmunitionReadProbe(WorkspaceSessionPlaySource inner) : ISessionPlayWorkspaceAuthoritySource
    {
        internal int DirectReads, ContinuationReads, Projections, SourceReads;
        internal CancellationToken Token;
        internal Action? AfterProjection, AfterSourceRead;
        internal void Reset() { DirectReads = ContinuationReads = Projections = SourceReads = 0; Token = default; AfterProjection = AfterSourceRead = null; }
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
            { Projections++; var value = project(saved, AfterSourceRead is null ? sources
                    : new CancellationSourceResolver(sources, () => { SourceReads++; AfterSourceRead!(); }), environment, context); AfterProjection?.Invoke(); return value; }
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
            { Projections++; var value = project(saved, AfterSourceRead is null ? sources
                    : new CancellationSourceResolver(sources, () => { SourceReads++; AfterSourceRead!(); }), environment, context); AfterProjection?.Invoke(); return value; }
        }
    }
}
