using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AppliedAmend9976_Windows_journal_decoder_binds_the_supplied_owner(bool linkedOwner)
    {
        OwnerScope owner = linkedOwner
            ? new OwnerScope("install-account-v1:" + new string('a', 64)) : OwnerScope.LocalSingleUser;
        using var f = new SavedRunner(false, authenticatedHistory: true, owner: owner);
        var original = f.Export();
        f.StageAmend();
        using var review = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), original.Binding, f.Resolver());
        Assert.IsNotNull(review.UpdatePreview);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, f.Service.Confirm(review, true).Outcome);
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        string workspace = Path.GetDirectoryName(path)!;
        byte[] record = File.ReadAllBytes(path);
        DateTime timestamp = File.GetLastWriteTimeUtc(path);
        string stem = ".rule-update-branches/" + f.Id.Value + "/" + review.OperationId.ToString("N");
        var files = new Dictionary<string, byte[]>();
        // Authored updates retain both the original and the chosen closure.
        foreach (string suffix in new[] { ".json", ".closure", ".attempt", ".chosen" })
            files.Add(stem + suffix, File.ReadAllBytes(Path.Combine(workspace, stem + suffix)));
        var manifest = JsonNode.Parse(record)!["RetainedRuleSources"]!;
        foreach (var reference in manifest["References"]!.AsArray())
        {
            string relative = ".retained-rule-sources/" + f.Id.Value + "/" + manifest["IncarnationId"]!.GetValue<string>()
                + "/" + reference!["CaptureDigest"]!.GetValue<string>()[7..] + ".bin";
            files.Add(relative, File.ReadAllBytes(Path.Combine(workspace, relative)));
        }
        string? slot = File.Exists(path + ".slot") ? File.ReadAllText(path + ".slot") : null;
        if (slot is not null) files.Add(f.Id.Value + ".json.slot", File.ReadAllBytes(path + ".slot"));
        byte[] Encode(byte[] image) => JsonSerializer.SerializeToUtf8Bytes(new
        {
            Schema = "chummer.windows-rule-update-journal/v1", OperationId = review.OperationId,
            Record = image, TimestampUtc = timestamp, OriginalTimestampUtc = (DateTime?)null, Slot = slot, Files = files
        });
        var decode = typeof(FileWorkspaceStore).GetMethod("DecodeWindowsRuleUpdateJournal", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.IsNotNull(decode);
        object Decode(OwnerScope supplied, string target, byte[] bytes) => decode.Invoke(f.Store, [supplied, target, bytes])!;
        void Refused(OwnerScope supplied, string target, byte[] bytes)
        {
            var failure = Assert.ThrowsExactly<TargetInvocationException>(() => Decode(supplied, target, bytes));
            Assert.IsInstanceOfType<IOException>(failure.InnerException);
        }

        byte[] encoded = Encode(record);
        object decoded = Decode(owner, path, encoded);
        // The persisted schema and strict canonical-byte decoder remain unchanged.
        CollectionAssert.AreEqual(encoded, JsonSerializer.SerializeToUtf8Bytes(decoded, decoded.GetType()));
        byte[] chosen = files[stem + ".chosen"];
        files.Remove(stem + ".chosen");
        Refused(owner, path, Encode(record));
        files[stem + ".chosen"] = [];
        Refused(owner, path, Encode(record));
        files[stem + ".chosen"] = (byte[])chosen.Clone();
        files[stem + ".chosen"][0] ^= 1;
        Refused(owner, path, Encode(record));
        files[stem + ".chosen"] = chosen;
        byte[] originalProof = files[stem + ".json"];
        files[stem + ".json"] = new byte[32 * 1024 + 1];
        Refused(owner, path, Encode(record));
        files[stem + ".json"] = originalProof;
        Refused(default, path, encoded);
        Refused(new OwnerScope("local-single-user"), path, encoded);
        Refused(new OwnerScope("install-account-v1:" + new string('b', 64)), path, encoded);
        Refused(owner, Path.Combine(workspace, "another-workspace.json"), encoded);
        if (linkedOwner) Refused(OwnerScope.LocalSingleUser, path, encoded);

        var changed = JsonNode.Parse(record)!;
        changed["RetainedRuleSources"]!["OwnerId"] = "install-account-v1:" + new string('b', 64);
        Refused(owner, path, Encode(JsonSerializer.SerializeToUtf8Bytes(changed)));
        var proof = JsonNode.Parse(files[stem + ".json"])!;
        proof["OwnerId"] = "install-account-v1:" + new string('b', 64);
        files[stem + ".json"] = JsonSerializer.SerializeToUtf8Bytes(proof);
        Refused(owner, path, Encode(record));
        files[stem + ".json"] = originalProof;
        decoded = Decode(owner, path, Encode(record));
        CollectionAssert.AreEqual(encoded, JsonSerializer.SerializeToUtf8Bytes(decoded, decoded.GetType()));
        foreach (var file in files)
            CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(Path.Combine(workspace, file.Key)));
        CollectionAssert.AreEqual(record, File.ReadAllBytes(path));
        Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(path));
    }
}
