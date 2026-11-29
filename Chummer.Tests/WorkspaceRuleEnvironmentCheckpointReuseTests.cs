using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class WorkspaceRuleEnvironmentCheckpointReuseTests
{
    [TestMethod]
    public void Accepted_digest_has_no_public_setter_and_survives_private_JSON_checkpoint()
    {
        Assert.IsNull(typeof(WorkspaceRuleEnvironmentTransportVerifier)
            .GetProperty(nameof(WorkspaceRuleEnvironmentTransportVerifier.CanonicalContinuationDigest))!.GetSetMethod());
        var item = Create();
        var checkpoint = Bound(item);
        var restored = Restore(checkpoint);
        Assert.AreEqual(item.Export.SnapshotDigest, restored.CanonicalContinuationDigest);
        restored.Complete(item.Snapshot, item.Export.Snapshot.OwnerId);
        var fresh = Observe(item.Archive);
        fresh.ReuseCanonicalContinuation(restored, item.Snapshot, item.Export.Snapshot.OwnerId);
        fresh.Complete(item.Snapshot, item.Export.Snapshot.OwnerId);
        Assert.AreEqual(checkpoint.CanonicalContinuationDigest, fresh.CanonicalContinuationDigest);
    }

    [TestMethod]
    public void Reuse_rejects_corrupted_source_checkpoint_and_fresh_state_without_assigning_digest()
    {
        var item = Create();
        Action<WorkspaceRuleEnvironmentTransportVerifier>[] corruptions = [
            v => v.ContinuationDigest = new('0', 64),
            v => v.Identity["Snapshot.OwnerId"] = "different-synthetic-owner",
            v => v.Identity["SnapshotDigest"] = new('0', 64),
            v => v.Archive.Length--,
            v => v.EnvironmentDigest = "sha256:" + new string('0', 64),
            v => v.Archives++, v => v.ArchiveBytes++, v => v.Campaigns++,
            v => v.Stage = 4, v => v.IntegerBytes = 1,
            v => v.HistoryDigest = "sha256:" + new string('0', 64)
        ];
        foreach (var change in corruptions)
        {
            var checkpoint = Restore(Bound(item));
            change(checkpoint);
            var fresh = Observe(item.Archive);
            Assert.ThrowsExactly<InvalidDataException>(() => fresh.ReuseCanonicalContinuation(
                checkpoint, item.Snapshot, item.Export.Snapshot.OwnerId));
            Assert.IsNull(fresh.CanonicalContinuationDigest);

            checkpoint = Restore(Bound(item));
            fresh = Observe(item.Archive);
            change(fresh);
            Assert.ThrowsExactly<InvalidDataException>(() => fresh.ReuseCanonicalContinuation(
                checkpoint, item.Snapshot, item.Export.Snapshot.OwnerId));
            Assert.IsNull(fresh.CanonicalContinuationDigest);
        }
        var json = JsonSerializer.SerializeToNode(Bound(item))!.AsObject();
        json[nameof(WorkspaceRuleEnvironmentTransportVerifier.CanonicalContinuationDigest)] = new string('0', 64);
        var damaged = json.Deserialize<WorkspaceRuleEnvironmentTransportVerifier>()!;
        var target = Observe(item.Archive);
        Assert.ThrowsExactly<InvalidDataException>(() => target.ReuseCanonicalContinuation(
            damaged, item.Snapshot, item.Export.Snapshot.OwnerId));
        Assert.IsNull(target.CanonicalContinuationDigest);
    }

    [TestMethod]
    public void Reuse_rejects_other_snapshot_owner_and_stale_selection()
    {
        var item = Create();
        var other = Create(payload: "<character><name>Another synthetic fixture</name></character>");
        var checkpoint = Bound(item);
        var target = Observe(other.Archive);
        Assert.ThrowsExactly<InvalidDataException>(() => target.ReuseCanonicalContinuation(
            checkpoint, other.Snapshot, other.Export.Snapshot.OwnerId));
        Assert.IsNull(target.CanonicalContinuationDigest);
        target = Observe(item.Archive);
        Assert.ThrowsExactly<InvalidDataException>(() => target.ReuseCanonicalContinuation(
            checkpoint, item.Snapshot, "different-synthetic-owner"));
        Assert.ThrowsExactly<InvalidDataException>(() => target.ReuseCanonicalContinuation(
            checkpoint, item.Snapshot with { UpdatedAtUtc = item.Snapshot.UpdatedAtUtc.AddTicks(1) }, item.Export.Snapshot.OwnerId));
        Assert.IsNull(target.CanonicalContinuationDigest);
    }

    [TestMethod]
    public void Binding_requires_original_raw_snapshot_and_observed_envelope_identity()
    {
        var item = Create();
        byte[] canonical = WorkspaceContinuationCodec.Encode(item.Export, Limit);
        Assert.IsTrue(WorkspaceContinuationCodec.TryDecodeCandidate(item.Continuation, Limit, out _));
        var target = Observe(item.Archive);
        Assert.ThrowsExactly<InvalidDataException>(() => target.BindCanonicalContinuation(canonical));
        Assert.IsNull(target.CanonicalContinuationDigest);
        Assert.ThrowsExactly<InvalidDataException>(() => target.BindCanonicalContinuation("{\"ContractName\":\"\\q\"}"u8.ToArray()));
        Assert.IsNull(target.CanonicalContinuationDigest);
        target.Identity["SnapshotDigest"] = new('0', 64);
        Assert.ThrowsExactly<InvalidDataException>(() => target.BindCanonicalContinuation(item.Continuation));
        Assert.IsNull(target.CanonicalContinuationDigest);
    }

    [TestMethod]
    public void Legacy_sorted_checkpoint_without_optional_digest_remains_readable()
    {
        var item = Create(reordered: false);
        var checkpoint = Observe(item.Archive);
        Assert.AreEqual(item.Export.SnapshotDigest, checkpoint.ContinuationDigest);
        var json = JsonSerializer.SerializeToNode(checkpoint)!.AsObject();
        json.Remove(nameof(WorkspaceRuleEnvironmentTransportVerifier.CanonicalContinuationDigest));
        var legacy = json.Deserialize<WorkspaceRuleEnvironmentTransportVerifier>()!;
        Assert.IsNull(legacy.CanonicalContinuationDigest);
        legacy.Complete(item.Snapshot, item.Export.Snapshot.OwnerId);
    }

    private const int Limit = WorkspacePrivateRuleSourceClosureBinding.MaximumContinuationBytes;
    private sealed record Item(WorkspaceContinuationExport Export, byte[] Continuation, byte[] Archive,
        WorkspaceRoamingRuleEnvironmentSnapshot Snapshot);

    // Deliberately constructed synthetic data; no retained character, account or receipt.
    private static Item Create(bool reordered = true, string payload = "<character><name>Synthetic checkpoint</name></character>")
    {
        var snapshot = new WorkspaceContinuationSnapshot("synthetic-checkpoint-owner",
            new(new("synthetic-workspace"), new WorkspaceDocument(payload, "sr5"),
                new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), 2, 2), []);
        var export = new WorkspaceContinuationExport(snapshot, WorkspaceContinuationSnapshotDigest.Compute(snapshot));
        byte[] continuation = WorkspaceContinuationCodec.Encode(export, Limit);
        if (reordered)
        {
            var root = JsonNode.Parse(continuation)!.AsObject();
            var original = root["Snapshot"]!.AsObject();
            root["Snapshot"] = new JsonObject(original.Reverse().Select(p =>
                new KeyValuePair<string, JsonNode?>(p.Key, p.Value?.DeepClone())));
            continuation = JsonSerializer.SerializeToUtf8Bytes(root);
        }
        byte[] source = "synthetic rule source"u8.ToArray();
        byte[] environment = "synthetic environment"u8.ToArray();
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, true);
        void Part(byte[] bytes) { writer.Write(bytes.Length); writer.Write(bytes); }
        Part(Encoding.UTF8.GetBytes(WorkspacePrivateRuleSourceClosureBinding.SchemaV2));
        Part(continuation);
        writer.Write(1);
        Part(Encoding.UTF8.GetBytes(WorkspaceRuleEnvironmentTransfer.ArchiveDigest(source)));
        Part(source); Part("[]"u8.ToArray()); Part(environment);
        byte[] archive = buffer.ToArray();
        var w = snapshot.Workspace;
        var binding = new WorkspacePrivateRuleSourceClosureBinding(WorkspacePrivateRuleSourceClosureBinding.SchemaV2,
            snapshot.OwnerId, w.Id, w.ContentRevision, w.SavedRevision, export.SnapshotDigest,
            WorkspaceRuleEnvironmentTransfer.ArchiveDigest(archive), 1, source.Length, 0)
            { CurrentEnvironmentDigest = WorkspaceRuleEnvironmentTransfer.ArchiveDigest(environment) };
        var transfer = new WorkspaceRuleEnvironmentTransfer(WorkspaceRuleEnvironmentTransfer.SchemaV1, binding, archive.Length);
        return new(export, continuation, archive, WorkspaceRoamingRuleEnvironmentSnapshot.From(export, transfer));
    }

    private static WorkspaceRuleEnvironmentTransportVerifier Observe(byte[] archive)
    {
        var verifier = new WorkspaceRuleEnvironmentTransportVerifier();
        verifier.Append(archive);
        return Restore(verifier);
    }
    private static WorkspaceRuleEnvironmentTransportVerifier Bound(Item item)
    {
        var verifier = Observe(item.Archive);
        verifier.BindCanonicalContinuation(item.Continuation);
        verifier.Complete(item.Snapshot, item.Export.Snapshot.OwnerId);
        return verifier;
    }
    private static WorkspaceRuleEnvironmentTransportVerifier Restore(WorkspaceRuleEnvironmentTransportVerifier verifier)
        => JsonSerializer.Deserialize<WorkspaceRuleEnvironmentTransportVerifier>(JsonSerializer.Serialize(verifier))!;
}
