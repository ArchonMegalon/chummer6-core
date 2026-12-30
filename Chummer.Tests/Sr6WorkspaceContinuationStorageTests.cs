using System.Text.Json;
using System.Text.Json.Nodes;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageOwners = Chummer.Tests.CharacterCreationAttributesServiceTests.AllocationOwners;

namespace Chummer.Tests;

// Shares the real bootstrap/finalization Fixture in Sr6CareerAttributeAdvancementTests
// and the canonical catalog locator in Sr6WorkspaceContinuationJourneyTests.
public sealed partial class Sr6CareerAttributeAdvancementTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Sr6_storage_export_and_observation_work_with_private_capability_enabled(bool playFirst)
    {
        using var f = new Fixture(2);
        if (playFirst) StartSr6StorageSession(f);
        Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, f.Advance(f.Command(f.Quote())).Outcome);
        if (!playFirst) StartSr6StorageSession(f);
        var store = Sr6StorageWithPrivateSupport(f.Directory);
        var owners = new StorageOwners(); // Refuses nested owner leases.
        var service = new WorkspaceContinuationExportService(store, owners);
        byte[] before = File.ReadAllBytes(f.RecordPath);
        DateTime timestamp = File.GetLastWriteTimeUtc(f.RecordPath);

        var exported = RequireSr6StorageExport(service, owners.Capture(), f.Id);
        Assert.IsNotNull(exported.Snapshot.Workspace.Document.AuxiliaryState.Sr6CareerAttributeReceipts);
        Assert.IsNotNull(exported.Snapshot.Workspace.Document.AuxiliaryState.Sr6PlayReceipts);
        var ordinary = service.Export(owners.Capture(), f.Id);
        Assert.IsTrue(ordinary.Success, ordinary.Error);
        Assert.AreEqual(ordinary.Value!.SnapshotDigest, exported.SnapshotDigest);

        var observed = service.ObserveStorage(owners.Capture(), exported);
        Assert.IsTrue(observed.Success, observed.Error);
        Assert.IsNotNull(observed.Value);
        Assert.AreEqual(store.InspectRestoreTarget(owners.Current, f.Id).Target, observed.Value);
        Assert.AreEqual(exported.SnapshotDigest, observed.Value.SnapshotDigest);
        Assert.AreEqual(f.Read().LocalHistory!.IncarnationId, observed.Value.IncarnationId);
        Assert.IsTrue(Guid.TryParseExact(observed.Value.SlotGeneration, "N", out var slot));
        Assert.AreNotEqual(Guid.Empty, slot);

        var cold = new WorkspaceContinuationExportService(Sr6StorageWithPrivateSupport(f.Directory), owners);
        Assert.AreEqual(observed.Value, cold.ObserveStorage(owners.Capture(), exported).Value);
        Assert.AreEqual(0, owners.ActiveLeases);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
        Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(f.RecordPath));
    }

    [TestMethod]
    public void Sr6_storage_observation_recaptures_current_slot_and_incarnation_after_restore()
    {
        using var f = new Fixture(2);
        StartSr6StorageSession(f);
        var store = Sr6StorageWithPrivateSupport(f.Directory);
        var service = new WorkspaceContinuationExportService(store, f.Owner);
        var exported = RequireSr6StorageExport(service, f.Owner.Capture(), f.Id);
        var before = service.ObserveStorage(f.Owner.Capture(), exported);
        Assert.IsTrue(before.Success, before.Error);
        Assert.IsNotNull(before.Value);
        Assert.IsTrue(store.Delete(f.Id, exported.Snapshot.Workspace.ContentRevision).Success);
        Assert.IsFalse(service.ObserveStorage(f.Owner.Capture(), exported).Success);

        const int maximumBytes = 2 * 1024 * 1024;
        var restore = new WorkspaceContinuationRestoreService(store, f.Owner, new RejectSr5(),
            new XmlCharacterFileQueries(new CharacterFileService()), ContinuationLifeModulesCatalog(), maximumBytes,
            sr6Validator: new Sr6WorkspaceContinuationValidator());
        using var review = restore.Review(f.Owner.Capture(), WorkspaceContinuationCodec.Encode(exported, maximumBytes));
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome,
            JsonSerializer.Serialize(review.Result));
        var restored = restore.Confirm(review, explicitlyConfirmed: true);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, restored.Outcome,
            JsonSerializer.Serialize(restored));
        Assert.IsNotNull(restored.Receipt);

        byte[] current = File.ReadAllBytes(f.RecordPath);
        var observed = service.ObserveStorage(f.Owner.Capture(), exported);
        Assert.IsTrue(observed.Success, observed.Error);
        Assert.IsNotNull(observed.Value);
        Assert.AreEqual(exported.SnapshotDigest, observed.Value.SnapshotDigest);
        Assert.AreEqual(restored.Receipt.IncarnationId, observed.Value.IncarnationId);
        Assert.AreNotEqual(before.Value.IncarnationId, observed.Value.IncarnationId);
        Assert.AreNotEqual(before.Value.SlotGeneration, observed.Value.SlotGeneration);
        Assert.AreEqual(store.InspectRestoreTarget(f.Owner.Current, f.Id).Target, observed.Value);
        CollectionAssert.AreEqual(current, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    public void Sr6_storage_observation_refuses_stale_snapshot_without_overwriting_newer_changes()
    {
        using var f = new Fixture(2);
        var owners = new StorageOwners();
        var service = new WorkspaceContinuationExportService(Sr6StorageWithPrivateSupport(f.Directory), owners);
        var original = RequireSr6StorageExport(service, owners.Capture(), f.Id);
        var originalTarget = service.ObserveStorage(owners.Capture(), original).Value;
        Assert.IsNotNull(originalTarget);
        Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, f.Advance(f.Command(f.Quote())).Outcome);
        byte[] current = File.ReadAllBytes(f.RecordPath);
        DateTime timestamp = File.GetLastWriteTimeUtc(f.RecordPath);

        var stale = service.ObserveStorage(owners.Capture(), original);
        Assert.IsFalse(stale.Success);
        Assert.IsNull(stale.Value);
        var fresh = RequireSr6StorageExport(service, owners.Capture(), f.Id);
        var observed = service.ObserveStorage(owners.Capture(), fresh);
        Assert.IsTrue(observed.Success, observed.Error);
        Assert.IsNotNull(observed.Value);
        Assert.AreNotEqual(original.SnapshotDigest, fresh.SnapshotDigest);
        Assert.AreEqual(originalTarget.IncarnationId, observed.Value.IncarnationId);
        Assert.AreEqual(originalTarget.SlotGeneration, observed.Value.SlotGeneration);
        Assert.AreEqual(fresh.Snapshot.Workspace.ContentRevision, observed.Value.ContentRevision);
        CollectionAssert.AreEqual(current, File.ReadAllBytes(f.RecordPath));
        Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(f.RecordPath));
    }

    [TestMethod]
    [DataRow("owner")]
    [DataRow("edition")]
    [DataRow("unfinalized")]
    [DataRow("archive")]
    [DataRow("unsaved")]
    [DataRow("schema")]
    [DataRow("private-carrier")]
    [DataRow("authenticated-history")]
    [DataRow("legacy-edition")]
    [DataRow("duplicate-envelope")]
    [DataRow("malformed-json")]
    public void Sr6_storage_export_and_observation_reject_invalid_current_state(string corruption)
    {
        using var f = new Fixture(2);
        StartSr6StorageSession(f);
        var service = new WorkspaceContinuationExportService(Sr6StorageWithPrivateSupport(f.Directory), f.Owner);
        var exported = RequireSr6StorageExport(service, f.Owner.Capture(), f.Id);
        var record = JsonNode.Parse(File.ReadAllText(f.RecordPath))!.AsObject();
        var auxiliary = record["AuxiliaryState"]!;
        switch (corruption)
        {
            case "owner":
                auxiliary["Sr6PlayReceipts"]![0]!["Command"]!["Review"]!["OwnerId"] = "another-owner";
                break;
            case "edition": record["Envelope"]!["RulesetId"] = "sr5"; break;
            case "unfinalized": auxiliary["Sr6CreationFinalizationArchive"] = null; break;
            case "archive":
                auxiliary["Sr6CreationFinalizationArchive"]!["Review"]!["ReviewDigest"] = new string('0', 64);
                break;
            case "unsaved": record["SavedRevision"] = record["ContentRevision"]!.GetValue<long>() - 1; break;
            case "schema": record["RecordSchemaVersion"] = 6; break;
            case "private-carrier": record["RetainedRuleSources"] = new JsonObject(); break;
            case "authenticated-history":
                record["AuthenticatedHistory"] = new JsonObject { ["Transitions"] = new JsonArray() };
                break;
            case "legacy-edition": record["RulesetId"] = "sr5"; break;
        }
        string damaged = record.ToJsonString();
        if (corruption == "duplicate-envelope")
            damaged = damaged.Insert(1, "\"Envelope\":" + record["Envelope"]!.ToJsonString() + ",");
        if (corruption == "malformed-json") damaged = damaged[..^1];
        File.WriteAllText(f.RecordPath, damaged);
        byte[] before = File.ReadAllBytes(f.RecordPath);
        DateTime timestamp = File.GetLastWriteTimeUtc(f.RecordPath);

        var refused = service.ExportSr6(f.Owner.Capture(), f.Id);
        Assert.IsFalse(refused.Success, corruption);
        Assert.IsNull(refused.Value, corruption);
        var observed = service.ObserveStorage(f.Owner.Capture(), exported);
        Assert.IsFalse(observed.Success, corruption);
        Assert.IsNull(observed.Value, corruption);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
        Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(f.RecordPath));
    }

    [TestMethod]
    public void Sr6_storage_export_requires_fresh_actual_owner_authority_without_nested_leases()
    {
        using var f = new Fixture(2);
        var owners = new StorageOwners();
        var service = new WorkspaceContinuationExportService(Sr6StorageWithPrivateSupport(f.Directory), owners);
        var stamp = owners.Capture();
        var exported = RequireSr6StorageExport(service, stamp, f.Id);
        byte[] before = File.ReadAllBytes(f.RecordPath);
        Assert.IsFalse(service.ExportSr6(f.Owner.Capture(), f.Id).Success, "Foreign authority instance.");
        owners.Set(new OwnerScope("another-owner"));
        Assert.IsFalse(service.ExportSr6(owners.Capture(), f.Id).Success);
        Assert.IsFalse(service.ObserveStorage(owners.Capture(), exported).Success);
        owners.Set(OwnerScope.LocalSingleUser);
        Assert.IsFalse(service.ExportSr6(stamp, f.Id).Success, "Owner switched away and back.");
        Assert.IsFalse(service.ObserveStorage(stamp, exported).Success);
        Assert.AreEqual(exported.SnapshotDigest, RequireSr6StorageExport(service, owners.Capture(), f.Id).SnapshotDigest);
        Assert.IsTrue(service.ObserveStorage(owners.Capture(), exported).Success);
        owners.Set(new OwnerScope(OwnerScope.LocalSingleUser.NormalizedValue));
        Assert.IsFalse(service.ExportSr6(owners.Capture(), f.Id).Success, "Untrusted local owner spelling.");
        Assert.IsFalse(service.ObserveStorage(owners.Capture(), exported).Success);
        Assert.AreEqual(0, owners.ActiveLeases);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    [DataRow("owner")]
    [DataRow("edition")]
    [DataRow("digest")]
    public void Sr6_storage_observation_rejects_mixed_admitted_identity(string mismatch)
    {
        using var f = new Fixture(2);
        var service = new WorkspaceContinuationExportService(Sr6StorageWithPrivateSupport(f.Directory), f.Owner);
        var exported = RequireSr6StorageExport(service, f.Owner.Capture(), f.Id);
        var snapshot = exported.Snapshot;
        if (mismatch == "owner") snapshot = snapshot with { OwnerId = "another-owner" };
        if (mismatch == "edition") snapshot = snapshot with { Workspace = snapshot.Workspace with
        {
            Document = snapshot.Workspace.Document with
            { State = snapshot.Workspace.Document.State with { RulesetId = "sr5" } }
        } };
        var mixed = new WorkspaceContinuationExport(snapshot,
            mismatch == "digest" ? new string('0', 64) : WorkspaceContinuationSnapshotDigest.Compute(snapshot));
        byte[] before = File.ReadAllBytes(f.RecordPath);
        var observed = service.ObserveStorage(f.Owner.Capture(), mixed);
        Assert.IsFalse(observed.Success);
        Assert.IsNull(observed.Value);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    public void Sr6_candidate_read_skips_sr5_history_and_never_downgrades_private_export_failure()
    {
        using var f = new Fixture(2);
        var id = new CharacterWorkspaceId("legacy-sr5-continuation");
        var store = Sr6StorageWithPrivateSupport(f.Directory);
        var owners = new StorageOwners();
        var service = new WorkspaceContinuationExportService(store, owners);
        Assert.IsTrue(store.CreateWorkspaceDocument(id,
            new WorkspaceDocument("<character><name>Legacy runner</name></character>", "sr5")).Success);
        Assert.IsTrue(store.SaveCheckpoint(id, 1).Success);
        string path = Path.Combine(f.Directory, "workspaces", id.Value + ".json");
        byte[] before = File.ReadAllBytes(path);

        var legacy = service.Export(owners.Capture(), id);
        Assert.IsTrue(legacy.Success, legacy.Error);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            store.ExportPrivateRuleSourceClosure(owners, owners.Capture(), id, maximumBytes: 1));
        var refused = service.ExportSr6(owners.Capture(), id);
        Assert.IsFalse(refused.Success);
        Assert.IsNull(refused.Value);
        Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, refused.Outcome);
        Assert.AreEqual(legacy.Value!.SnapshotDigest, service.Export(owners.Capture(), id).Value!.SnapshotDigest);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));

        // Valid JSON with deliberately undecodable SR5 history. The SR6 probe
        // must reject the edition without materializing or replaying that graph.
        var record = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        record["AuxiliaryState"] = 42;
        File.WriteAllText(path, record.ToJsonString());
        before = File.ReadAllBytes(path);
        refused = service.ExportSr6(owners.Capture(), id);
        Assert.IsFalse(refused.Success);
        Assert.IsNull(refused.Value);
        Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, refused.Outcome);
        Assert.AreEqual(WorkspaceOperationOutcome.Corrupt, service.Export(owners.Capture(), id).Outcome);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            store.ExportPrivateRuleSourceClosure(owners, owners.Capture(), id, maximumBytes: 512 * 1024));
        Assert.IsFalse(service.ObserveStorage(owners.Capture(), legacy.Value).Success);
        Assert.AreEqual(0, owners.ActiveLeases);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    private static FileWorkspaceStore Sr6StorageWithPrivateSupport(string directory)
    {
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(directory,
            new XmlCharacterFileQueries(new CharacterFileService()));
        Assert.IsTrue(store.SupportsWorkspacePrivateRuleSourceClosureRestore);
        return store;
    }

    private static WorkspaceContinuationExport RequireSr6StorageExport(WorkspaceContinuationExportService service,
        OwnerContextStamp owner, CharacterWorkspaceId id)
    {
        var exported = service.ExportSr6(owner, id);
        Assert.IsTrue(exported.Success, exported.Error);
        Assert.AreEqual(WorkspaceOperationOutcome.Success, exported.Outcome);
        Assert.IsNotNull(exported.Value);
        return exported.Value;
    }

    private static void StartSr6StorageSession(Fixture f)
    {
        var service = new Sr6PlayService(f.Store, f.Owner);
        var review = service.Review(f.Owner.Capture(), f.Id);
        Assert.AreEqual(Sr6PlayOutcome.Available, review.Outcome, review.Error);
        Assert.IsNotNull(review.Review);
        var applied = service.Apply(f.Owner.Capture(), new(review.Review, Sr6PlayAction.StartSession,
            review.Review.Before with { AvailableEdge = review.Review.StartingEdge }, Guid.NewGuid(), true));
        Assert.AreEqual(Sr6PlayOutcome.Applied, applied.Outcome, applied.Error);
    }
}
