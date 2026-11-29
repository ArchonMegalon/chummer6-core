using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Chummer.Application.Session;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class WorkspaceRuleEnvironmentTransportVerifierTests
{
    [TestMethod]
    public void Typed_original_is_bound_without_rewriting_its_committed_dictionary()
    {
        var item = TransportFixture.Create();
        var verifier = TransportFixture.Observe(item.Archive);
        Assert.AreNotEqual(item.Export.SnapshotDigest, verifier.ContinuationDigest);
        Assert.ThrowsExactly<InvalidDataException>(() => verifier.Complete(item.Transfer));
        byte[] original = item.Archive.ToArray();
        verifier.BindCanonicalContinuation(item.Continuation);
        verifier = JsonSerializer.Deserialize<WorkspaceRuleEnvironmentTransportVerifier>(JsonSerializer.Serialize(verifier))!;
        verifier.Complete(WorkspaceRoamingRuleEnvironmentSnapshot.From(item.Export, item.Transfer), item.Export.Snapshot.OwnerId);
        CollectionAssert.AreEqual(original, item.Archive);
        Assert.IsTrue(WorkspaceContinuationCodec.TryDecodeCandidate(item.Continuation, TransportFixture.Limit, out var decoded));
        CollectionAssert.AreEqual(item.Continuation, WorkspaceContinuationCodec.Encode(decoded!, TransportFixture.Limit));
        var receipt = decoded!.Snapshot.Workspace.Document.AuxiliaryState.SessionConditionTransfers!.Single();
        SessionConditionTransferRules.ValidateReview(receipt.Intent.Review, new(receipt.Intent.Review.OwnerId), receipt.Intent.Review.CharacterId);
        SessionConditionTransferRules.ValidateReceipt(receipt, receipt.Intent);
        var expected = item.Export.Snapshot.Workspace.Document.AuxiliaryState.SessionConditionTransfers!.Single();
        Assert.AreEqual(expected.Digest, receipt.Digest);
        CollectionAssert.AreEqual(expected.Intent.Review.Canonical.Authority.Derived.OtherPoolsAndModifiers.Keys.ToArray(),
            receipt.Intent.Review.Canonical.Authority.Derived.OtherPoolsAndModifiers.Keys.ToArray());
    }

    [TestMethod]
    public void Reordered_original_fields_are_accepted_but_cannot_substitute_for_observed_bytes()
    {
        var item = TransportFixture.Create();
        var node = JsonNode.Parse(item.Continuation)!.AsObject();
        var workspace = node["Snapshot"]!["Workspace"]!.AsObject();
        node["Snapshot"]!["Workspace"] = new JsonObject(workspace.Reverse().Select(p =>
            new KeyValuePair<string, JsonNode?>(p.Key, p.Value?.DeepClone())));
        byte[] reordered = JsonSerializer.SerializeToUtf8Bytes(node, new JsonSerializerOptions { WriteIndented = true });
        Assert.IsTrue(WorkspaceContinuationCodec.TryDecodeCandidate(reordered, TransportFixture.Limit, out _));
        var originalObservation = TransportFixture.Observe(item.Archive);
        Assert.ThrowsExactly<InvalidDataException>(() => originalObservation.BindCanonicalContinuation(reordered));
        var reorderedItem = TransportFixture.Frame(item.Export, reordered);
        var observed = TransportFixture.Observe(reorderedItem.Archive);
        observed.BindCanonicalContinuation(reordered);
        observed.Complete(reorderedItem.Transfer);
    }

    [TestMethod]
    public void Missing_or_edited_continuation_source_and_rules_bindings_are_not_repaired()
    {
        var item = TransportFixture.Create();
        foreach (string property in new[] { "SnapshotDigest", "SourceDigest", "EnvironmentDigest" })
        foreach (bool remove in new[] { false, true })
        {
            var node = JsonNode.Parse(item.Continuation)!;
            bool changed = ChangeFirst(node, property, remove);
            Assert.IsTrue(changed, property);
            var altered = TransportFixture.Frame(item.Export, JsonSerializer.SerializeToUtf8Bytes(node));
            var verifier = TransportFixture.Observe(altered.Archive);
            Assert.ThrowsExactly<InvalidDataException>(() => verifier.BindCanonicalContinuation(altered.Continuation));
        }
    }

    [TestMethod]
    public void Completion_still_binds_owner_revisions_sources_campaigns_and_original_archive()
    {
        var item = TransportFixture.Create();
        var verifier = TransportFixture.Observe(item.Archive);
        verifier.BindCanonicalContinuation(item.Continuation);
        var binding = item.Transfer.Binding;
        foreach (var bad in new[] {
            binding with { OwnerId = "another-owner" }, binding with { WorkspaceId = new("other-workspace") },
            binding with { ContentRevision = 3 }, binding with { SavedRevision = 1 },
            binding with { ContinuationDigest = new('0',64) }, binding with { ClosureDigest = "sha256:" + new string('0',64) },
            binding with { CurrentEnvironmentDigest = null }, binding with { CurrentEnvironmentDigest = "sha256:" + new string('0',64) },
            binding with { ArchiveCount = 2 }, binding with { ArchiveBytes = binding.ArchiveBytes + 1 }, binding with { CampaignCount = 1 } })
            Assert.ThrowsExactly<InvalidDataException>(() => verifier.Complete(item.Transfer with { Binding = bad }));
        var pointer = WorkspaceRoamingRuleEnvironmentSnapshot.From(item.Export, item.Transfer);
        Assert.ThrowsExactly<InvalidDataException>(() => verifier.Complete(pointer, "another-owner"));
        Assert.ThrowsExactly<InvalidDataException>(() => verifier.Complete(pointer with { RulesetId = "sr6" }, item.Export.Snapshot.OwnerId));
        Assert.ThrowsExactly<InvalidDataException>(() => verifier.Complete(pointer with { UpdatedAtUtc = pointer.UpdatedAtUtc.AddTicks(1) }, item.Export.Snapshot.OwnerId));
        var wrong = item.Archive.ToArray(); wrong[^1] ^= 1;
        Assert.ThrowsExactly<InvalidDataException>(() => { var v = TransportFixture.Observe(wrong); v.BindCanonicalContinuation(item.Continuation); v.Complete(item.Transfer); });
    }

    [TestMethod]
    public void Alternate_valid_snapshot_and_typed_receipt_order_are_not_trusted_as_admission()
    {
        var item = TransportFixture.Create();
        var alternate = TransportFixture.Create(payloadPadding: 1);
        var verifier = TransportFixture.Observe(item.Archive);
        Assert.ThrowsExactly<InvalidDataException>(() => verifier.BindCanonicalContinuation(alternate.Continuation));
        var node = JsonNode.Parse(item.Continuation)!;
        var derived = node["Snapshot"]!["Workspace"]!["Document"]!["State"]!["AuxiliaryState"]!
            ["SessionConditionTransfers"]![0]!["Intent"]!["Review"]!["Canonical"]!["Authority"]!["Derived"]!;
        var pools = derived["OtherPoolsAndModifiers"]!.AsObject();
        derived["OtherPoolsAndModifiers"] = new JsonObject(pools.Reverse().Select(p =>
            new KeyValuePair<string, JsonNode?>(p.Key, p.Value?.DeepClone())));
        var changed = TransportFixture.Frame(item.Export, JsonSerializer.SerializeToUtf8Bytes(node));
        Assert.ThrowsExactly<InvalidDataException>(() => verifier.BindCanonicalContinuation(changed.Continuation));
        // Custody does not grant receipt authority: an independently framed changed
        // order keeps the semantic digest, but Core still rejects its receipt.
        Assert.IsTrue(WorkspaceContinuationCodec.TryDecodeCandidate(changed.Continuation, TransportFixture.Limit, out var decoded));
        var receipt = decoded!.Snapshot.Workspace.Document.AuxiliaryState.SessionConditionTransfers!.Single();
        Assert.ThrowsExactly<SessionPlayException>(() => SessionConditionTransferRules.ValidateReceipt(receipt, receipt.Intent));
    }

    private static bool ChangeFirst(JsonNode? node, string property, bool remove)
    {
        if (node is JsonObject obj)
        {
            if (obj.ContainsKey(property)) { if (remove) obj.Remove(property); else obj[property] = new string('0',64); return true; }
            foreach (var pair in obj) if (ChangeFirst(pair.Value, property, remove)) return true;
        }
        else if (node is JsonArray array) foreach (var child in array) if (ChangeFirst(child, property, remove)) return true;
        return false;
    }
}

// Deterministic, invented custody framing. It is deliberately not a Core source
// admission fixture, account proof, real installation or native play journey.
internal static class TransportFixture
{
    internal const int Limit = WorkspacePrivateRuleSourceClosureBinding.MaximumContinuationBytes;
    internal sealed record Item(WorkspaceContinuationExport Export, byte[] Continuation, byte[] Archive, WorkspaceRuleEnvironmentTransfer Transfer);
    internal static Item Create(string owner = "local-single-user", int payloadPadding = 0)
    {
        var receipt = WorkspaceContinuationReceiptOrderFixture.Create();
        if (owner != "local-single-user")
        {
            Assert.AreEqual(receipt.Digest, Hash(receipt with { Digest = "" }));
            var review = receipt.Intent.Review;
            var authority = review.Canonical.Authority;
            var initial = authority.InitialCondition5412! with { OwnerId = owner, Digest = "" };
            initial = initial with { Digest = Hash(initial) };
            authority = authority with { InitialCondition5412 = initial, Binding = authority.Binding with { OwnerId = owner, AuthorityDigest = "" } };
            authority = authority with { Binding = authority.Binding with { AuthorityDigest = Hash(authority) } };
            review = review with { OwnerId = owner, OperationId = "33333333-3333-4333-8333-333333333333",
                OverlayId = SessionPlayEncoding.OverlayId(authority.Binding), Condition = review.Condition! with { InitialDigest = initial.Digest },
                Canonical = review.Canonical with { Authority = authority }, Digest = "" };
            review = review with { Digest = Hash(review) };
            receipt = receipt with { Intent = receipt.Intent with { Review = review }, Digest = "" };
            receipt = receipt with { Digest = Hash(receipt) };
        }
        var document = new WorkspaceDocument("<character><name>Synthetic typed transport</name><notes>" + new string('x', payloadPadding) + "</notes></character>", "sr5");
        document = document with { State = document.State with { AuxiliaryState = new() { SessionConditionTransfers = [receipt] } } };
        var snapshot = new WorkspaceContinuationSnapshot(owner,
            new(new(receipt.Intent.Review.CharacterId), document, new(2026,11,28,12,0,0,TimeSpan.Zero), 2, 2), []);
        var export = new WorkspaceContinuationExport(snapshot, WorkspaceContinuationSnapshotDigest.Compute(snapshot));
        return Frame(export, WorkspaceContinuationCodec.Encode(export, Limit));
    }
    private static string Hash<T>(T value) => SessionPlayEncoding.Digest(value);
    internal static Item Frame(WorkspaceContinuationExport export, byte[] continuation)
    {
        byte[] source = Encoding.UTF8.GetBytes("synthetic amend_a_ranges.xml;amend_z_ranges.xml;frozen modifiers");
        byte[] environment = Encoding.UTF8.GetBytes("synthetic-current-environment-observation");
        using var buffer = new MemoryStream(); using var writer = new BinaryWriter(buffer, Encoding.UTF8, true);
        void Part(byte[] bytes) { writer.Write(bytes.Length); writer.Write(bytes); }
        Part(Encoding.UTF8.GetBytes(WorkspacePrivateRuleSourceClosureBinding.SchemaV2)); Part(continuation);
        writer.Write(1); Part(Encoding.UTF8.GetBytes(WorkspaceRuleEnvironmentTransfer.ArchiveDigest(source))); Part(source);
        Part("[]"u8.ToArray()); Part(environment);
        byte[] archive = buffer.ToArray();
        var w = export.Snapshot.Workspace;
        var binding = new WorkspacePrivateRuleSourceClosureBinding(WorkspacePrivateRuleSourceClosureBinding.SchemaV2,
            export.Snapshot.OwnerId, w.Id, w.ContentRevision, w.SavedRevision, export.SnapshotDigest,
            WorkspaceRuleEnvironmentTransfer.ArchiveDigest(archive), 1, source.Length, 0)
            { CurrentEnvironmentDigest = WorkspaceRuleEnvironmentTransfer.ArchiveDigest(environment) };
        return new(export, continuation, archive, new(WorkspaceRuleEnvironmentTransfer.SchemaV1, binding, archive.Length));
    }
    internal static WorkspaceRuleEnvironmentTransportVerifier Observe(byte[] bytes)
    {
        var verifier = new WorkspaceRuleEnvironmentTransportVerifier();
        for (int offset = 0; offset < bytes.Length; offset += WorkspaceRuleEnvironmentTransfer.ChunkBytes)
        {
            verifier.Append(bytes.AsSpan(offset, Math.Min(WorkspaceRuleEnvironmentTransfer.ChunkBytes, bytes.Length - offset)));
            verifier = JsonSerializer.Deserialize<WorkspaceRuleEnvironmentTransportVerifier>(JsonSerializer.Serialize(verifier))!;
        }
        return verifier;
    }
}
