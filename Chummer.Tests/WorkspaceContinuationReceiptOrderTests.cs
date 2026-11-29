using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Chummer.Application.Session;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class WorkspaceContinuationReceiptOrderTests
{
    private const int MaximumBytes = 128 * 1024;

    [TestMethod]
    public void Typed_Play_receipt_preserves_original_pool_order_and_identity()
    {
        var original = Receipt();
        Validate(original);
        var expectedKeys = original.Intent.Review.Canonical.Authority.Derived.OtherPoolsAndModifiers.Keys.ToArray();
        Assert.IsFalse(expectedKeys.SequenceEqual(expectedKeys.Order(StringComparer.Ordinal)),
            "The synthetic receipt must exercise noncanonical insertion order.");
        var expected = Export(new() { SessionConditionTransfers = [original] });
        byte[] encoded = WorkspaceContinuationCodec.Encode(expected, MaximumBytes);
        var decoded = Decode(encoded);
        var actual = decoded.Snapshot.Workspace.Document.AuxiliaryState.SessionConditionTransfers!.Single();

        CollectionAssert.AreEqual(expectedKeys, actual.Intent.Review.Canonical.Authority.Derived.OtherPoolsAndModifiers.Keys.ToArray());
        Assert.AreEqual(JsonSerializer.Serialize(original), JsonSerializer.Serialize(actual));
        Assert.AreEqual(original.Digest, actual.Digest);
        Assert.AreEqual(original.Intent.Review.Digest, actual.Intent.Review.Digest);
        Assert.AreEqual(expected.SnapshotDigest, decoded.SnapshotDigest);
        Validate(actual);
        CollectionAssert.AreEqual(encoded, WorkspaceContinuationCodec.Encode(decoded, MaximumBytes));
    }

    [TestMethod]
    public void Changed_committed_order_is_still_rejected_by_receipt_validation()
    {
        var original = Receipt();
        Validate(original);
        var export = Export(new() { SessionConditionTransfers = [original] });
        var wire = JsonNode.Parse(WorkspaceContinuationCodec.Encode(export, MaximumBytes))!;
        var derived = wire["Snapshot"]!["Workspace"]!["Document"]!["State"]!["AuxiliaryState"]!
            ["SessionConditionTransfers"]![0]!["Intent"]!["Review"]!["Canonical"]!["Authority"]!["Derived"]!;
        var pools = derived["OtherPoolsAndModifiers"]!.AsObject();
        derived["OtherPoolsAndModifiers"] = new JsonObject(pools.Reverse().Select(pair =>
            new KeyValuePair<string, JsonNode?>(pair.Key, pair.Value?.DeepClone())));

        // Snapshot identity canonicalizes all objects; a decoded candidate is
        // deliberately untrusted. Receipt validation must still reject this order.
        var changed = Decode(JsonSerializer.SerializeToUtf8Bytes(wire)).Snapshot.Workspace.Document
            .AuxiliaryState.SessionConditionTransfers!.Single();
        Assert.ThrowsExactly<SessionPlayException>(() => SessionConditionTransferRules.ValidateReview(
            changed.Intent.Review, OwnerScope.LocalSingleUser, changed.Intent.Review.CharacterId));
        Assert.ThrowsExactly<SessionPlayException>(() => SessionConditionTransferRules.ValidateReceipt(changed, changed.Intent));

        derived["OtherPoolsAndModifiers"]!.AsObject()[pools.First().Key] = pools.First().Value!.GetValue<int>() + 1;
        Assert.IsFalse(WorkspaceContinuationCodec.TryDecodeCandidate(JsonSerializer.SerializeToUtf8Bytes(wire),
            MaximumBytes, out var candidate));
        Assert.IsNull(candidate);
    }

    [TestMethod]
    public void Same_named_user_JSON_and_copied_sheet_shapes_remain_canonical()
    {
        // Include an entire copied typed shape and arrays, not just a lone name.
        var derived = Receipt().Intent.Review.Canonical.Authority.Derived;
        var auxiliary = new WorkspaceDocumentAuxiliaryState
        {
            ExtensionData = new Dictionary<string, JsonElement>
            {
                ["OtherPoolsAndModifiers"] = JsonSerializer.SerializeToElement(new { z = 7, a = 3 }),
                ["CopiedSheet"] = JsonSerializer.SerializeToElement(derived),
                ["Nested"] = JsonSerializer.SerializeToElement(new[] { new { OtherPoolsAndModifiers = new { z = 4, a = 2 } } })
            }
        };
        var export = Export(auxiliary);
        byte[] canonical = WorkspaceContinuationCodec.Encode(export, MaximumBytes);
        var node = JsonNode.Parse(canonical)!;
        var actualAuxiliary = node["Snapshot"]!["Workspace"]!["Document"]!["State"]!["AuxiliaryState"]!;
        AssertSorted(actualAuxiliary["OtherPoolsAndModifiers"]!);
        AssertSorted(actualAuxiliary["CopiedSheet"]!["OtherPoolsAndModifiers"]!);
        AssertSorted(actualAuxiliary["Nested"]![0]!["OtherPoolsAndModifiers"]!);
        var reordered = Decode(JsonSerializer.SerializeToUtf8Bytes(ReverseObjects(node)));
        Assert.AreEqual(export.SnapshotDigest, reordered.SnapshotDigest);
        CollectionAssert.AreEqual(canonical, WorkspaceContinuationCodec.Encode(reordered, MaximumBytes));
    }

    [TestMethod]
    public void Legacy_sorted_carriers_remain_readable_without_repairing_damaged_receipts()
    {
        var expected = Export(new() { SessionConditionTransfers = [Receipt()] });
        // Reproduce the old codec's recursively sorted carrier, retaining its
        // original digest. Reading it cannot recover the lost receipt order.
        var oldWire = SortObjects(JsonNode.Parse(WorkspaceContinuationCodec.Encode(expected, MaximumBytes)));
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(oldWire);
        var decoded = Decode(bytes);
        CollectionAssert.AreEqual(bytes, WorkspaceContinuationCodec.Encode(decoded, MaximumBytes));
        Assert.AreEqual(expected.SnapshotDigest, decoded.SnapshotDigest);
        var damaged = decoded.Snapshot.Workspace.Document.AuxiliaryState.SessionConditionTransfers!.Single();
        Assert.ThrowsExactly<SessionPlayException>(() => Validate(damaged));
    }

    [TestMethod]
    public void Canonical_empty_and_user_JSON_fixed_vectors_are_unchanged()
    {
        var empty = Export(WorkspaceDocumentAuxiliaryState.Empty);
        var userJson = Export(new()
        {
            ExtensionData = new Dictionary<string, JsonElement>
            {
                ["OtherPoolsAndModifiers"] = JsonSerializer.SerializeToElement(new { z = 7, a = 3 })
            }
        });
        AssertVector(empty, "433c39dccd997f88e42a9d4ae9922473f7dd28c9201ba40b00b6523c0310ddd6", "ab66208cc28f1ce32a57ce5a57fe347f8f4909dbc28a57fb11e635ff4a6eb5d4");
        AssertVector(userJson, "9a78e699d74366583cf4250379824ee028dada6b407b0543b9e33168e4cd258e", "0a40189dbe1bfe828c71e95d627c668134dd54f7bad96c7ae05505573df7fc90");
    }

    private static void AssertVector(WorkspaceContinuationExport export, string digest, string wireHash)
    {
        Assert.AreEqual(digest, export.SnapshotDigest);
        byte[] bytes = WorkspaceContinuationCodec.Encode(export, MaximumBytes);
        Assert.AreEqual(wireHash, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        CollectionAssert.AreEqual(bytes, WorkspaceContinuationCodec.Encode(Decode(bytes), MaximumBytes));
    }

    private static void AssertSorted(JsonNode node)
    {
        string[] keys = node.AsObject().Select(pair => pair.Key).ToArray();
        CollectionAssert.AreEqual(keys.Order(StringComparer.Ordinal).ToArray(), keys);
    }

    private static void Validate(SessionConditionTransferCanonicalReceipt receipt)
    {
        SessionConditionTransferRules.ValidateReview(receipt.Intent.Review, OwnerScope.LocalSingleUser, receipt.Intent.Review.CharacterId);
        SessionConditionTransferRules.ValidateReceipt(receipt, receipt.Intent);
    }

    private static SessionConditionTransferCanonicalReceipt Receipt() =>
        WorkspaceContinuationReceiptOrderFixture.Create();

    private static WorkspaceContinuationExport Export(WorkspaceDocumentAuxiliaryState auxiliary)
    {
        var document = new WorkspaceDocument("<character><name>Test Codec Ω</name></character>", "sr5");
        document = document with { State = document.State with { AuxiliaryState = auxiliary } };
        WorkspaceContinuationSnapshot snapshot = new(OwnerScope.LocalSingleUser.NormalizedValue,
            new(new("TestWorkspace"), document, new DateTimeOffset(2001, 2, 3, 4, 5, 6, TimeSpan.Zero), 2, 2), []);
        return new(snapshot, WorkspaceContinuationSnapshotDigest.Compute(snapshot));
    }

    private static WorkspaceContinuationExport Decode(byte[] bytes)
    {
        Assert.IsTrue(WorkspaceContinuationCodec.TryDecodeCandidate(bytes, MaximumBytes, out var candidate));
        Assert.IsNotNull(candidate);
        return candidate;
    }

    private static JsonNode? ReverseObjects(JsonNode? node) => TransformObjects(node, false);
    private static JsonNode? SortObjects(JsonNode? node) => TransformObjects(node, true);
    private static JsonNode? TransformObjects(JsonNode? node, bool sort) => node switch
    {
        JsonObject obj => new JsonObject((sort ? obj.OrderBy(pair => pair.Key, StringComparer.Ordinal) : obj.Reverse())
            .Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, TransformObjects(pair.Value, sort)))),
        JsonArray array => new JsonArray(array.Select(item => TransformObjects(item, sort)).ToArray()),
        _ => node?.DeepClone()
    };
}
