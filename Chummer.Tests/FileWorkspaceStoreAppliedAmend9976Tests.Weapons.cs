using System.Diagnostics.CodeAnalysis;
using Chummer.Application.Owners;
using Chummer.Contracts.Owners;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    private const string DisplayWeaponId = "11111111-1111-1111-1111-111111111111";

    // DisplayImport10716 finalizes an explicitly empty gear selection. Keep its
    // native bytes intact so the authenticated history uses real import authority.
    private static SavedRunner WeaponsRunner()
        => new(false, authenticatedHistory: true, nativeDisplayEnvelope: true, createImport: DisplayImport10716);

    // These synthetic rows exercise unbound projection only, including a stale
    // parent. They are not a canonical equipment import for retained history.
    private static XElement UnboundWeaponsXml() => XElement.Parse($$"""
        <weapons>
          <weapon><guid>{{DisplayWeaponId}}</guid><name>Equipped test weapon</name>
            <equipped>True</equipped><wirelesson>True</wirelesson><rating>3</rating>
            <devicerating>{Rating}</devicerating><matrixcmfilled>2</matrixcmfilled></weapon>
          <weapon><guid>22222222-2222-2222-2222-222222222222</guid><name>Stale parent weapon</name>
            <equipped>False</equipped><parentid>missing-parent</parentid><devicerating>3</devicerating></weapon>
        </weapons>
        """);

    [TestMethod]
    public void CurrentWeapons_retained_service_and_observation_use_captured_sources_without_ordinary_access()
    {
        using var f = WeaponsRunner();
        Directory.Delete(f.Sources, true);
        var codecs = new RefuseWeaponsAmbientCodecs();
        var service = new WorkspaceService(f.Store, codecs, new RefuseWeaponsImportDetector());
        Assert.IsNull(service.GetSection(f.Id, "weapons"), "Ordinary Get must still refuse retained records.");
        var expected = f.Store.WithCurrentRuleEnvironment(f.Owners, f.Owners.Capture(), f.Id,
            (saved, resolver) => new CharacterSectionService(resolver).ParseWeapons(saved.Document.Content));
        Assert.AreEqual(0, expected.Weapons.Count, "The finalized native fixture keeps its empty equipment selection.");
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(path);
        DateTime timestamp = File.GetLastWriteTimeUtc(path);
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        using (var observation = service.BeginCurrentDisplayObservation(f.Owners, stamp, f.Id))
        {
            var result = ((IWorkspaceCurrentWeaponsCapability)service)
                .GetCurrentDisplayWeapons(f.Owners, stamp, lease!, f.Id);
            AssertEmptyWeaponsProjection(result);
            Assert.AreEqual(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(result.Value));
            Assert.IsInstanceOfType<IWorkspaceCurrentWeaponsObservation>(observation);
            var weapons = (IWorkspaceCurrentWeaponsObservation)observation!;
            Assert.IsTrue(weapons.SupportsWeapons);
            Assert.IsTrue(observation!.GetWorkspace(lease!).Success);
            for (int i = 0; i < 2; i++)
            {
                var observed = weapons.GetWeapons(lease!);
                AssertEmptyWeaponsProjection(observed);
                Assert.AreEqual(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(observed.Value));
            }
        }
        Assert.AreEqual(0, codecs.Calls);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(path));
    }

    [TestMethod]
    public void CurrentWeaponsSnapshot_returns_snapshot_and_weapons_from_one_admitted_read()
    {
        using var f = WeaponsRunner();
        Directory.Delete(f.Sources, true);
        var codecs = new RefuseWeaponsAmbientCodecs();
        int projections = 0;
        var fault = new StageFault9981(FileWorkspaceStoreFaultStage.BeforeBoundDisplayProjection,
            (_, _) => projections++, throwAfter: false);
        var store = f.CreateFaultingStore(fault);
        var service = new WorkspaceService(store, codecs, new RefuseWeaponsImportDetector());
        var expectedWeapons = f.Store.WithCurrentRuleEnvironment(f.Owners, f.Owners.Capture(), f.Id,
            (saved, resolver) => new CharacterSectionService(resolver).ParseWeapons(saved.Document.Content));
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(path);
        DateTime timestamp = File.GetLastWriteTimeUtc(path);
        var archives = Directory.GetFiles(f.State, "*.bin", SearchOption.AllDirectories)
            .ToDictionary(file => file, file => new { Bytes = File.ReadAllBytes(file), Timestamp = File.GetLastWriteTimeUtc(file) });
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        using (var baseline = f.Store.BeginCurrentDisplayObservation(f.Owners, stamp, f.Id, codecs))
        using (var observation = service.BeginCurrentDisplayObservation(f.Owners, stamp, f.Id))
        {
            Assert.IsNotNull(baseline);
            var expectedSnapshot = baseline!.GetWorkspace(lease!);
            Assert.IsTrue(expectedSnapshot.Success, expectedSnapshot.Error);
            Assert.IsNotNull(expectedSnapshot.Value);
            Assert.IsNotNull(expectedSnapshot.Value.CurrentDisplayRecordFingerprint);
            Assert.IsInstanceOfType<IWorkspaceCurrentWeaponsSnapshotObservation>(observation);
            var weapons = (IWorkspaceCurrentWeaponsSnapshotObservation)observation!;
            for (int i = 1; i <= 2; i++)
            {
                var result = weapons.GetWeaponsSnapshot(lease!);
                AssertEmptyWeaponsSnapshot(result);
                Assert.AreEqual(i, projections, "The pair must use exactly one admitted projection per call.");
                Assert.IsNotNull(result.Value!.Snapshot.CurrentDisplayRecordFingerprint);
                Assert.AreEqual(expectedSnapshot.Value.CurrentDisplayRecordFingerprint, result.Value.Snapshot.CurrentDisplayRecordFingerprint);
                Assert.AreEqual(JsonSerializer.Serialize(expectedSnapshot.Value), JsonSerializer.Serialize(result.Value!.Snapshot));
                Assert.AreEqual(JsonSerializer.Serialize(expectedWeapons), JsonSerializer.Serialize(result.Value.Weapons));
            }
        }
        Assert.AreEqual(0, codecs.Calls);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(path));
        CollectionAssert.AreEquivalent(archives.Keys.ToArray(), Directory.GetFiles(f.State, "*.bin", SearchOption.AllDirectories));
        foreach (var archive in archives)
        {
            CollectionAssert.AreEqual(archive.Value.Bytes, File.ReadAllBytes(archive.Key));
            Assert.AreEqual(archive.Value.Timestamp, File.GetLastWriteTimeUtc(archive.Key));
        }
    }

    [TestMethod]
    public void CurrentWeapons_empty_retained_projection_survives_reopen_without_changing_native_bytes()
    {
        using var f = WeaponsRunner();
        var document = f.ReadCurrent().Document;
        Assert.IsFalse(XElement.Parse(document.Content).Elements("weapons").Elements("weapon").Any(),
            "The native import must really keep its empty equipment selection.");
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(path);
        DateTime timestamp = File.GetLastWriteTimeUtc(path);
        var archives = Directory.GetFiles(f.State, "*.bin", SearchOption.AllDirectories)
            .ToDictionary(file => file, file => new { Bytes = File.ReadAllBytes(file), Timestamp = File.GetLastWriteTimeUtc(file) });
        Assert.IsTrue(archives.Count > 0);
        Directory.Delete(f.Sources, true);
        f.Reopen();
        var codecs = new RefuseWeaponsAmbientCodecs();
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        using (var observation = f.Store.BeginCurrentDisplayObservation(f.Owners, stamp, f.Id, codecs))
        {
            AssertEmptyWeaponsProjection(f.Store.GetCurrentDisplayWeapons(f.Owners, stamp, lease!, f.Id, codecs));
            Assert.IsInstanceOfType<IWorkspaceCurrentWeaponsObservation>(observation);
            var weapons = (IWorkspaceCurrentWeaponsObservation)observation!;
            Assert.IsTrue(weapons.SupportsWeapons);
            AssertEmptyWeaponsProjection(weapons.GetWeapons(lease!));
        }
        Assert.AreEqual(0, codecs.Calls);
        Assert.AreEqual(JsonSerializer.Serialize(document), JsonSerializer.Serialize(f.ReadCurrent().Document));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(path));
        CollectionAssert.AreEquivalent(archives.Keys.ToArray(), Directory.GetFiles(f.State, "*.bin", SearchOption.AllDirectories));
        foreach (var archive in archives)
        {
            CollectionAssert.AreEqual(archive.Value.Bytes, File.ReadAllBytes(archive.Key));
            Assert.AreEqual(archive.Value.Timestamp, File.GetLastWriteTimeUtc(archive.Key));
        }
    }

    [TestMethod]
    public void CurrentWeapons_missing_retained_authority_never_uses_ambient_codecs()
    {
        using var f = WeaponsRunner();
        var store = new FileWorkspaceStore(f.State);
        var codecs = new RefuseWeaponsAmbientCodecs();
        var stamp = f.Owners.Capture();
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(path);
        Assert.IsNull(store.BeginCurrentDisplayObservation(f.Owners, stamp, f.Id, codecs));
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease) AssertWeaponsRefused(store.GetCurrentDisplayWeapons(f.Owners, stamp, lease!, f.Id, codecs));
        AssertWeaponsRefused(f.Store.GetCurrentDisplayWeapons(f.Owners, stamp, null!, f.Id, codecs));
        Assert.AreEqual(0, codecs.Calls);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    [DataRow("record", false, false)]
    [DataRow("source", false, false)]
    [DataRow("owner", false, false)]
    [DataRow("record", true, false)]
    [DataRow("source", true, false)]
    [DataRow("owner", true, false)]
    [DataRow("record", false, true)]
    [DataRow("source", false, true)]
    [DataRow("owner", false, true)]
    [DataRow("record", true, true)]
    [DataRow("source", true, true)]
    [DataRow("owner", true, true)]
    public void CurrentWeapons_drift_refuses_projection_and_retires_observation(
        string drift, bool duringProjection, bool includeSnapshot)
    {
        using var f = WeaponsRunner();
        Directory.Delete(f.Sources, true);
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] record = File.ReadAllBytes(path);
        DateTime recordTime = File.GetLastWriteTimeUtc(path);
        using var json = JsonDocument.Parse(record);
        string digest = json.RootElement.GetProperty("RetainedRuleSources").GetProperty("CurrentEnvironment")
            .GetProperty("CaptureDigest").GetString()!;
        string archive = Directory.GetFiles(f.State, digest["sha256:".Length..] + ".bin", SearchOption.AllDirectories).Single();
        byte[] source = File.ReadAllBytes(archive);
        DateTime sourceTime = File.GetLastWriteTimeUtc(archive);
        var stamp = f.Owners.Capture();
        var authority = new WeaponsOwnerDrift(f.Owners);
        bool armed = false, changed = false;
        byte[] expectedRecord = record, expectedSource = source;
        void Change()
        {
            if (drift == "owner") authority.Drift = true;
            if (drift == "record")
            {
                File.WriteAllText(path, File.ReadAllText(path).Replace("unchanged", "changed!!", StringComparison.Ordinal));
                File.SetLastWriteTimeUtc(path, recordTime);
            }
            if (drift == "source")
            {
                byte[] corrupt = source.ToArray(); corrupt[^1] ^= 1;
                File.WriteAllBytes(archive, corrupt);
                File.SetLastWriteTimeUtc(archive, sourceTime);
            }
            expectedRecord = File.ReadAllBytes(path);
            expectedSource = File.ReadAllBytes(archive);
            changed = true;
        }
        var fault = new StageFault9981(FileWorkspaceStoreFaultStage.BeforeBoundDisplayProjection,
            (_, _) => { if (armed) { armed = false; Change(); } }, throwAfter: false);
        var store = duringProjection ? f.CreateFaultingStore(fault) : f.Store;
        var codecs = new RefuseWeaponsAmbientCodecs();
        using var observation = store.BeginCurrentDisplayObservation(authority, stamp, f.Id, codecs);
        Assert.IsInstanceOfType<IWorkspaceCurrentWeaponsObservation>(observation);
        var weapons = (IWorkspaceCurrentWeaponsObservation)observation!;
        Assert.IsInstanceOfType<IWorkspaceCurrentWeaponsSnapshotObservation>(observation);
        var snapshots = (IWorkspaceCurrentWeaponsSnapshotObservation)observation!;
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var first));
        using (first)
        {
            if (includeSnapshot) AssertEmptyWeaponsSnapshot(snapshots.GetWeaponsSnapshot(first!));
            else AssertEmptyWeaponsProjection(weapons.GetWeapons(first!));
        }
        if (duringProjection) armed = true; else Change();
        Assert.IsTrue(f.Owners.TryAcquire(f.Owners.Capture(), out var second));
        using (second)
        {
            if (includeSnapshot) AssertWeaponsSnapshotRefused(snapshots.GetWeaponsSnapshot(second!));
            else AssertWeaponsRefused(weapons.GetWeapons(second!));
        }
        Assert.IsTrue(changed, "The selected fault must complete before refusal.");
        Assert.AreEqual(drift == "owner", stamp != authority.Capture());
        Assert.AreEqual(drift == "record", !record.SequenceEqual(expectedRecord));
        Assert.AreEqual(drift == "source", !source.SequenceEqual(expectedSource));
        authority.Drift = false;
        CollectionAssert.AreEqual(expectedRecord, File.ReadAllBytes(path));
        CollectionAssert.AreEqual(expectedSource, File.ReadAllBytes(archive));
        Assert.AreEqual(recordTime, File.GetLastWriteTimeUtc(path));
        Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(archive));
        File.WriteAllBytes(path, record); File.SetLastWriteTimeUtc(path, recordTime);
        File.WriteAllBytes(archive, source); File.SetLastWriteTimeUtc(archive, sourceTime);
        Assert.IsTrue(f.Owners.TryAcquire(f.Owners.Capture(), out var third));
        using (third)
        {
            AssertWeaponsSnapshotRefused(snapshots.GetWeaponsSnapshot(third!));
            AssertWeaponsRefused(weapons.GetWeapons(third!));
            // Only a fresh admitted operation may read restored inputs.
            AssertEmptyWeaponsProjection(store.GetCurrentDisplayWeapons(f.Owners, f.Owners.Capture(), third!, f.Id, codecs));
        }
        Assert.AreEqual(0, codecs.Calls);
        CollectionAssert.AreEqual(record, File.ReadAllBytes(path));
    }

    [TestMethod]
    public void CurrentWeapons_cancellation_retires_the_bounded_observation()
    {
        using var f = WeaponsRunner();
        var codecs = new RefuseWeaponsAmbientCodecs();
        var service = new WorkspaceService(f.Store, codecs, new RefuseWeaponsImportDetector());
        var stamp = f.Owners.Capture();
        using var observation = service.BeginCurrentDisplayObservation(f.Owners, stamp, f.Id);
        Assert.IsInstanceOfType<IWorkspaceCurrentWeaponsObservation>(observation);
        var weapons = (IWorkspaceCurrentWeaponsObservation)observation!;
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            Assert.ThrowsExactly<OperationCanceledException>(() => service.GetCurrentDisplayWeapons(
                f.Owners, stamp, lease!, f.Id, cancellation.Token));
            Assert.ThrowsExactly<OperationCanceledException>(() => weapons.GetWeapons(lease!, cancellation.Token));
            AssertWeaponsRefused(weapons.GetWeapons(lease!));
        }
        Assert.AreEqual(0, codecs.Calls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CurrentWeaponsSnapshot_cancellation_retires_the_bounded_observation(bool duringProjection)
    {
        using var f = WeaponsRunner();
        Directory.Delete(f.Sources, true);
        using var cancellation = new CancellationTokenSource();
        bool armed = false, cancelledDuringProjection = false;
        var fault = new StageFault9981(FileWorkspaceStoreFaultStage.BeforeBoundDisplayProjection,
            (_, _) =>
            {
                if (!armed) return;
                armed = false;
                cancelledDuringProjection = true;
                cancellation.Cancel();
            }, throwAfter: false);
        var codecs = new RefuseWeaponsAmbientCodecs();
        var store = f.CreateFaultingStore(fault);
        var stamp = f.Owners.Capture();
        using var observation = store.BeginCurrentDisplayObservation(f.Owners, stamp, f.Id, codecs);
        Assert.IsInstanceOfType<IWorkspaceCurrentWeaponsSnapshotObservation>(observation);
        var weapons = (IWorkspaceCurrentWeaponsSnapshotObservation)observation!;
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(path);
        DateTime timestamp = File.GetLastWriteTimeUtc(path);
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            AssertEmptyWeaponsSnapshot(weapons.GetWeaponsSnapshot(lease!));
            if (duringProjection) armed = true; else cancellation.Cancel();
            Assert.ThrowsExactly<OperationCanceledException>(() => weapons.GetWeaponsSnapshot(lease!, cancellation.Token));
            Assert.AreEqual(duringProjection, cancelledDuringProjection);
            AssertWeaponsSnapshotRefused(weapons.GetWeaponsSnapshot(lease!));
            AssertWeaponsRefused(((IWorkspaceCurrentWeaponsObservation)observation!).GetWeapons(lease!));
        }
        Assert.AreEqual(0, codecs.Calls);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(path));
    }

    [TestMethod]
    [DataRow("sr5")]
    [DataRow("sr6")]
    public void CurrentWeapons_preserves_unbound_sr5_without_broadening_other_editions(string ruleset)
    {
        string root = Path.Combine(Path.GetTempPath(), "chummer-current-weapons-" + Guid.NewGuid().ToString("N"));
        try
        {
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var store = new FileWorkspaceStore(root);
            string xml = $"<character><name>Weapons fixture</name><metatype>Human</metatype><buildmethod>Priority</buildmethod>"
                + $"<createdversion>5.225.0</createdversion><appversion>5.225.0</appversion><karma>0</karma><nuyen>0</nuyen>"
                + $"<created>True</created><gameedition>{ruleset.ToUpperInvariant()}</gameedition>{UnboundWeaponsXml()}</character>";
            var document = new WorkspaceDocument(new WorkspacePayloadEnvelope(ruleset, 1,
                ruleset == "sr5" ? "sr5/chum5-xml" : "sr6/chum6-xml", xml));
            var created = store.CreateWorkspaceDocument(document);
            Assert.IsTrue(created.Success, created.Error);
            var id = created.Entry!.Value.Id;
            var deniedCodecs = new RefuseWeaponsAmbientCodecs();
            IRulesetWorkspaceCodecResolver codecs = ruleset == "sr5" ? DisplayCodecs10716() : deniedCodecs;
            var service = new WorkspaceService(store, codecs, new RefuseWeaponsImportDetector());
            var stamp = owners.Capture();
            Assert.IsNull(service.BeginCurrentDisplayObservation(owners, stamp, id),
                "A store without immutable retained queries must not acquire optional observations.");
            Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
            using (lease)
            {
                var result = service.GetCurrentDisplayWeapons(owners, stamp, lease!, id);
                if (ruleset == "sr5")
                {
                    Assert.IsTrue(result.Success, result.Error);
                    Assert.AreEqual(WorkspaceOperationOutcome.Success, result.Outcome);
                    Assert.IsNotNull(result.Value);
                    var section = result.Value!;
                    Assert.AreEqual(2, section.Weapons.Count);
                    var weapon = section.Weapons.Single(item => item.Guid == DisplayWeaponId);
                    Assert.IsTrue(weapon.CareerEditable);
                    Assert.IsTrue(weapon.MatrixConditionMaximumExact);
                    Assert.AreEqual(10, weapon.MatrixConditionMaximum);
                    // A missing parent uses the weapon's own Matrix state, as in the
                    // ordinary section reader and the existing Chummer5 compatibility rule.
                    var stale = section.Weapons.Single(item => item.Name == "Stale parent weapon");
                    Assert.IsTrue(stale.MatrixConditionMaximumExact);
                    Assert.AreEqual(10, stale.MatrixConditionMaximum);
                    Assert.AreEqual(JsonSerializer.Serialize(service.GetSection(id, "weapons")), JsonSerializer.Serialize(result.Value));
                }
                else AssertWeaponsRefused(result);
            }
            Assert.AreEqual(0, deniedCodecs.Calls);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    [DataRow("sr5")]
    [DataRow("sr6")]
    public void CurrentWeaponsSnapshot_immutable_unbound_projection_preserves_edition_boundary(string ruleset)
    {
        string root = Path.Combine(Path.GetTempPath(), "chummer-current-weapons-snapshot-" + Guid.NewGuid().ToString("N"));
        try
        {
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var (store, id) = CreateImmutableUnboundWeaponsWorkspace(root, ruleset);
            var deniedCodecs = new RefuseWeaponsAmbientCodecs();
            IRulesetWorkspaceCodecResolver codecs = ruleset == "sr5" ? DisplayCodecs10716() : deniedCodecs;
            var service = new WorkspaceService(store, codecs, new RefuseWeaponsImportDetector());
            string? expectedWeapons = ruleset == "sr5" ? JsonSerializer.Serialize(service.GetSection(id, "weapons")) : null;
            string path = Directory.GetFiles(root, id.Value + ".json", SearchOption.AllDirectories).Single();
            byte[] before = File.ReadAllBytes(path);
            DateTime timestamp = File.GetLastWriteTimeUtc(path);
            var stamp = owners.Capture();
            Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
            using (lease)
            using (var observation = service.BeginCurrentDisplayObservation(owners, stamp, id))
            {
                Assert.IsInstanceOfType<IWorkspaceCurrentWeaponsSnapshotObservation>(observation);
                var weapons = (IWorkspaceCurrentWeaponsSnapshotObservation)observation!;
                var expectedSnapshot = observation!.GetWorkspace(lease!);
                Assert.IsTrue(expectedSnapshot.Success, expectedSnapshot.Error);
                Assert.IsNotNull(expectedSnapshot.Value);
                Assert.IsNull(expectedSnapshot.Value.CurrentDisplayRecordFingerprint);
                if (ruleset == "sr5")
                {
                    for (int i = 0; i < 2; i++)
                    {
                        var result = weapons.GetWeaponsSnapshot(lease!);
                        Assert.IsTrue(result.Success, result.Error);
                        Assert.AreEqual(WorkspaceOperationOutcome.Success, result.Outcome);
                        Assert.IsNotNull(result.Value);
                        Assert.IsNotNull(result.Value.Snapshot);
                        Assert.IsNull(result.Value.Snapshot.CurrentDisplayRecordFingerprint);
                        Assert.IsNotNull(result.Value.Weapons);
                        Assert.AreEqual(2, result.Value.Weapons.Weapons.Count);
                        Assert.AreEqual(JsonSerializer.Serialize(expectedSnapshot.Value), JsonSerializer.Serialize(result.Value.Snapshot));
                        Assert.AreEqual(expectedWeapons, JsonSerializer.Serialize(result.Value.Weapons));
                    }
                }
                else
                {
                    AssertWeaponsSnapshotRefused(weapons.GetWeaponsSnapshot(lease!));
                    AssertWeaponsRefused(((IWorkspaceCurrentWeaponsObservation)observation).GetWeapons(lease!));
                }
            }
            Assert.AreEqual(0, deniedCodecs.Calls);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
            Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(path));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CurrentWeaponsSnapshot_immutable_unbound_drift_during_projection_retires_observation(bool whitespaceOnly)
    {
        string root = Path.Combine(Path.GetTempPath(), "chummer-current-weapons-snapshot-drift-" + Guid.NewGuid().ToString("N"));
        try
        {
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var (store, id) = CreateImmutableUnboundWeaponsWorkspace(root, "sr5");
            string path = Directory.GetFiles(root, id.Value + ".json", SearchOption.AllDirectories).Single();
            if (whitespaceOnly)
            {
                // Exercise the non-reusing reader even when a new save supplied
                // an Empty auxiliary graph. Both forms represent the same JSON.
                var persisted = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
                persisted["AuxiliaryState"] = null;
                File.WriteAllBytes(path, System.Text.Encoding.UTF8.GetBytes(persisted.ToJsonString() + " "));
            }
            byte[] before = File.ReadAllBytes(path);
            DateTime timestamp = File.GetLastWriteTimeUtc(path);
            string original = System.Text.Encoding.UTF8.GetString(before);
            Assert.IsTrue(original.Contains("Equipped test weapon", StringComparison.Ordinal));
            byte[] drifted = System.Text.Encoding.UTF8.GetBytes(whitespaceOnly
                ? original[..^1] + "\t"
                : original.Replace("Equipped test weapon", "Replaced test weapon", StringComparison.Ordinal));
            Assert.AreEqual(before.Length, drifted.Length);
            CollectionAssert.AreNotEqual(before, drifted);
            bool armed = false, changed = false;
            int projections = 0;
            var codecs = new WeaponsProjectionCodecs(DisplayCodecs10716(), () =>
            {
                projections++;
                if (!armed) return;
                armed = false;
                File.WriteAllBytes(path, drifted);
                File.SetLastWriteTimeUtc(path, timestamp);
                changed = true;
            });
            var stamp = owners.Capture();
            using var observation = store.BeginCurrentDisplayObservation(owners, stamp, id, codecs);
            Assert.IsInstanceOfType<IWorkspaceCurrentWeaponsSnapshotObservation>(observation);
            var weapons = (IWorkspaceCurrentWeaponsSnapshotObservation)observation!;
            Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
            using (lease)
            {
                var baseline = weapons.GetWeaponsSnapshot(lease!);
                Assert.IsTrue(baseline.Success, baseline.Error);
                Assert.IsNotNull(baseline.Value);
                Assert.IsNull(baseline.Value.Snapshot.CurrentDisplayRecordFingerprint);
                Assert.AreEqual(2, baseline.Value.Weapons.Weapons.Count);
                Assert.AreEqual(1, projections);
                armed = true;
                AssertWeaponsSnapshotRefused(weapons.GetWeaponsSnapshot(lease!));
                Assert.IsTrue(changed, "The payload write must complete during codec projection before refusal.");
                Assert.AreEqual(2, projections);
                Assert.AreEqual(stamp, owners.Capture());
                CollectionAssert.AreEqual(drifted, File.ReadAllBytes(path));
                Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(path));
                File.WriteAllBytes(path, before);
                File.SetLastWriteTimeUtc(path, timestamp);
                AssertWeaponsSnapshotRefused(weapons.GetWeaponsSnapshot(lease!));
                AssertWeaponsRefused(((IWorkspaceCurrentWeaponsObservation)observation!).GetWeapons(lease!));
                Assert.AreEqual(2, projections, "Restored bytes must not revive the retired observation.");
                using var fresh = store.BeginCurrentDisplayObservation(owners, stamp, id, codecs);
                Assert.IsInstanceOfType<IWorkspaceCurrentWeaponsSnapshotObservation>(fresh);
                var restored = ((IWorkspaceCurrentWeaponsSnapshotObservation)fresh!).GetWeaponsSnapshot(lease!);
                Assert.IsTrue(restored.Success, restored.Error);
                Assert.AreEqual(WorkspaceOperationOutcome.Success, restored.Outcome);
                Assert.IsNotNull(restored.Value);
                Assert.IsNull(restored.Value.Snapshot.CurrentDisplayRecordFingerprint);
                Assert.AreEqual(JsonSerializer.Serialize(baseline.Value), JsonSerializer.Serialize(restored.Value));
                Assert.AreEqual(3, projections);
            }
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
            Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(path));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static (FileWorkspaceStore Store, CharacterWorkspaceId Id) CreateImmutableUnboundWeaponsWorkspace(
        string root, string ruleset)
    {
        var queries = new XmlCharacterFileQueries(new CharacterFileService());
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(root, queries,
            new FileWorkspaceStore.OriginTrustDomain(Path.Combine(root, ".workspace-origin-custody")));
        string xml = $"<character><name>Weapons fixture</name><metatype>Human</metatype><buildmethod>Priority</buildmethod>"
            + $"<createdversion>5.225.0</createdversion><appversion>5.225.0</appversion><karma>0</karma><nuyen>0</nuyen>"
            + $"<created>True</created><gameedition>{ruleset.ToUpperInvariant()}</gameedition>{UnboundWeaponsXml()}</character>";
        var document = new WorkspaceDocument(new WorkspacePayloadEnvelope(ruleset, 1,
            ruleset == "sr5" ? "sr5/chum5-xml" : "sr6/chum6-xml", xml));
        var created = store.CreateWorkspaceDocument(document);
        Assert.IsTrue(created.Success, created.Error);
        return (store, created.Entry!.Value.Id);
    }

    private sealed class WeaponsProjectionCodecs(IRulesetWorkspaceCodecResolver codecs, Action beforeResolve)
        : IRulesetWorkspaceCodecResolver
    {
        public IRulesetWorkspaceCodec Resolve(string? rulesetId)
        {
            beforeResolve();
            return codecs.Resolve(rulesetId);
        }
    }

    private static void AssertEmptyWeaponsProjection(CommandResult<CharacterWeaponsSection> result)
    {
        Assert.IsTrue(result.Success, result.Error);
        Assert.AreEqual(WorkspaceOperationOutcome.Success, result.Outcome);
        Assert.IsNotNull(result.Value);
        Assert.AreEqual(0, result.Value!.Weapons.Count, "An admitted empty projection must return a real section.");
    }

    private static void AssertWeaponsRefused(CommandResult<CharacterWeaponsSection> result)
    {
        Assert.IsFalse(result.Success);
        Assert.IsNull(result.Value);
        Assert.AreNotEqual(WorkspaceOperationOutcome.Success, result.Outcome);
    }

    private static void AssertEmptyWeaponsSnapshot(CommandResult<WorkspaceWeaponsSnapshot> result)
    {
        Assert.IsTrue(result.Success, result.Error);
        Assert.AreEqual(WorkspaceOperationOutcome.Success, result.Outcome);
        Assert.IsNotNull(result.Value);
        Assert.IsNotNull(result.Value!.Snapshot);
        Assert.IsNotNull(result.Value.Weapons);
        Assert.AreEqual(0, result.Value.Weapons.Weapons.Count, "An admitted empty projection must return a real section.");
    }

    private static void AssertWeaponsSnapshotRefused(CommandResult<WorkspaceWeaponsSnapshot> result)
    {
        Assert.IsFalse(result.Success);
        Assert.IsNull(result.Value, "Refusal must expose neither a snapshot nor a weapons projection.");
        Assert.AreNotEqual(WorkspaceOperationOutcome.Success, result.Outcome);
    }

    // Expose an inconsistent stamp without asking the real test owner to
    // switch under a lease. An exception there would otherwise fake a refusal.
    private sealed class WeaponsOwnerDrift(IOwnerContextLeaseAccessor authority) : IOwnerContextLeaseAccessor
    {
        public bool Drift { get; set; }
        public OwnerScope Current => authority.Current;
        public OwnerContextStamp Capture()
        {
            var stamp = authority.Capture();
            return Drift ? stamp with { TransitionRevision = stamp.TransitionRevision + 1 } : stamp;
        }
        public bool TryAcquire(OwnerContextStamp expected, [NotNullWhen(true)] out IOwnerContextLease? lease)
            => authority.TryAcquire(expected, out lease);
    }

    private sealed class RefuseWeaponsAmbientCodecs : IRulesetWorkspaceCodecResolver
    {
        internal int Calls { get; private set; }
        public IRulesetWorkspaceCodec Resolve(string? rulesetId)
        {
            Calls++;
            throw new InvalidOperationException("Retained weapons must not consult ambient codecs.");
        }
    }

    private sealed class RefuseWeaponsImportDetector : IWorkspaceImportRulesetDetector
    {
        public string? Detect(WorkspaceImportDocument document)
            => throw new InvalidOperationException("Display must not import a workspace.");
    }
}
