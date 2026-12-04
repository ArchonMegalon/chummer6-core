using System.Text.Json;
using System.Text.Json.Nodes;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCareerGearIncludedReceiptTests
{
    [TestMethod]
    public void Reopening_a_bundled_purchase_preserves_the_digest_and_all_child_source_fields()
    {
        JsonObject wire = JsonSerializer.SerializeToNode(StandaloneReceipt())!.AsObject();
        const string childXml = "<gear><name>Camera</name><rating>1</rating></gear>";
        var child = new JsonObject
        {
            ["SourceId"] = "093e2c36-2083-40bb-985b-2495a4924152",
            ["SourceNodeXml"] = childXml,
            ["SourceNodeDigest"] = CharacterCreationGearRules.ComputeSourceNodeDigest(childXml)
        };
        wire["Quote"]!["Source"]!["Included"] = new JsonObject
        {
            ["Sources"] = new JsonArray(child),
            ["AuthorityDigest"] = CharacterCareerGearPurchaseTransaction.Hash("fixture source authority")
        };

        string expected = CharacterCareerGearPurchaseTransaction.Hash(
            "chummer.core.sr5-career-gear-purchase-receipt/v1\0" + wire.ToJsonString());
        var reopened = wire.Deserialize<CharacterCareerGearPurchaseReceipt>()!;
        Assert.AreEqual(expected, CharacterCareerGearPurchaseTransaction.ReceiptDigest(reopened));
        Assert.IsTrue(JsonNode.DeepEquals(wire, JsonSerializer.SerializeToNode(reopened)));

        child["SourceNodeXml"] = "<gear><name>Changed camera</name></gear>";
        Assert.AreNotEqual(expected, CharacterCareerGearPurchaseTransaction.ReceiptDigest(
            wire.Deserialize<CharacterCareerGearPurchaseReceipt>()!));
    }

    [TestMethod]
    public void Standalone_purchases_keep_the_original_wire_shape()
    {
        var receipt = StandaloneReceipt();
        JsonObject wire = JsonSerializer.SerializeToNode(receipt)!.AsObject();
        Assert.IsFalse(wire["Quote"]!["Source"]!.AsObject().ContainsKey("Included"));
        Assert.AreEqual(CharacterCareerGearPurchaseTransaction.ReceiptDigest(receipt),
            CharacterCareerGearPurchaseTransaction.ReceiptDigest(wire.Deserialize<CharacterCareerGearPurchaseReceipt>()!));
    }

    private static CharacterCareerGearPurchaseReceipt StandaloneReceipt()
    {
        var workspace = new CharacterWorkspaceId("career-gear-wire-test");
        var sourceId = Guid.Parse("84824715-facb-435b-a6aa-bd475a598a60");
        string digest = CharacterCareerGearPurchaseTransaction.Hash("fixture");
        var source = new CharacterCareerGearPurchaseSource(sourceId, "Commlink", "SR5",
            "<gear><name>Commlink</name></gear>", digest, digest, digest);
        var operation = Guid.Parse("bb43ca6a-a04f-4dc7-b833-498b1b62ea13");
        var gear = Guid.Parse("495b4854-01f4-4d15-b161-2dbb19808fbd");
        var expense = Guid.Parse("312f0134-4bd0-4648-84d9-ff3fc423ab9a");
        var request = new CharacterCareerGearPurchaseRequest(workspace, operation, sourceId, 0, 1m,
            new DateTime(2080, 1, 1));
        var binding = new CharacterCareerGearPurchaseBinding("fixture-owner", workspace, 1,
            digest, digest, digest, digest);
        var quote = new CharacterCareerGearPurchaseQuote(source, "<settings />", digest,
            1000m, 100m, 100m, 900m, 0, "", gear, expense, "<gear />");
        return new(new(request, binding, true, digest), quote, digest, 2, digest, digest, "");
    }
}
