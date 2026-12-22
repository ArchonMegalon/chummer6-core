using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    private static WorkspaceStoreReadResult ReadCareerContacts3546(SavedRunner f)
    {
        Assert.IsTrue(f.Owners.TryAcquire(f.Owners.Capture(), out var lease));
        using (lease) return f.Store.ReadCareerContactsWorkspace(f.Owners, lease!, f.Id);
    }

    private static CharacterCareerContactsReceipt CommitCareerContact3546(SavedRunner f)
    {
        Assert.IsTrue(f.Owners.TryAcquire(f.Owners.Capture(), out var lease));
        using (lease)
        {
            var request = new CharacterCareerContactsRequest(f.Id, Guid.NewGuid(), new(RunContactA, Loyalty: 4));
            var preview = f.Store.PreviewCareerContacts(f.Owners, lease!, request, f.Resolver());
            Assert.AreEqual(CharacterCareerContactsOutcome.Available, preview.Outcome, preview.Error);
            Assert.IsNotNull(preview.Preview);
            var applied = f.Store.CommitCareerContacts(f.Owners, lease!,
                preview.Preview.Command with { ExplicitlyConfirmed = true }, f.Resolver());
            Assert.AreEqual(CharacterCareerContactsOutcome.Applied, applied.Outcome, applied.Error);
            Assert.IsNotNull(applied.Receipt);
            return applied.Receipt;
        }
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CareerContacts3546_read_shares_only_same_call_capture_and_preserves_receipts(bool linkedOwner)
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: RunContactsImport,
            owner: linkedOwner ? new OwnerScope("install-account-v1:" + new string('b', 64)) : null);
        var saved = f.ReadCurrent();
        Assert.IsTrue(CharacterCareerContactsTransaction.IsValidHistory(saved));
        string record = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(record);
        byte[] receipts = JsonSerializer.SerializeToUtf8Bytes(saved.Document.AuxiliaryState.CharacterCareerContactsReceipts);
        Assert.IsTrue(f.Owners.TryAcquire(f.Owners.Capture(), out var lease));
        using (lease)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var counts = ObserveRunContactsSourceReads(() =>
                {
                    var read = f.Store.ReadCareerContactsWorkspace(f.Owners, lease!, f.Id);
                    Assert.IsTrue(read.Success, read.Error);
                    Assert.IsNotNull(read.Value);
                    Assert.AreEqual(saved.ContentRevision, read.Value.ContentRevision);
                    Assert.AreEqual(saved.SavedRevision, read.Value.SavedRevision);
                    Assert.AreEqual(saved.Document.Content, read.Value.Document.Content);
                    Assert.IsTrue(CharacterCareerContactsTransaction.IsValidHistory(read.Value));
                    CollectionAssert.AreEqual(receipts,
                        JsonSerializer.SerializeToUtf8Bytes(read.Value.Document.AuxiliaryState.CharacterCareerContactsReceipts));
                });
                Assert.AreEqual(2, counts.Admissions, "Both retained source boundaries must run on every call.");
                Assert.AreEqual(1, counts.Imports, "Only this call's nested read may borrow its decoded capture.");
                Assert.AreEqual(1, counts.Revalidations, "Observe once, after Career Contacts history validation.");
                CollectionAssert.AreEqual(before, File.ReadAllBytes(record));
            }
        }
        // A real commit changes the record and retains another historical capture.
        // Later reads must see its receipt; historical imports are not counted as
        // redundant current-capture decoding by the assertion above.
        var receipt = CommitCareerContact3546(f);
        byte[] committed = File.ReadAllBytes(record);
        Assert.IsTrue(receipt.CommittedWorkspaceRevision > saved.ContentRevision);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var read = ReadCareerContacts3546(f);
            Assert.IsTrue(read.Success, read.Error);
            Assert.IsNotNull(read.Value);
            Assert.AreEqual(receipt.CommittedWorkspaceRevision, read.Value.ContentRevision);
            Assert.AreEqual(receipt.CommittedWorkspaceRevision, read.Value.SavedRevision);
            Assert.AreNotEqual(saved.Document.Content, read.Value.Document.Content);
            Assert.IsTrue(CharacterCareerContactsTransaction.IsValidHistory(read.Value));
            CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(new[] { receipt }),
                JsonSerializer.SerializeToUtf8Bytes(read.Value.Document.AuxiliaryState.CharacterCareerContactsReceipts));
            var lookup = CharacterCareerContactsTransaction.Lookup(f.Owners.Current, read.Value,
                receipt.Command.Request.OperationId, receipt.CommandDigest);
            Assert.AreEqual(CharacterCareerContactsOutcome.Replayed, lookup.Outcome, lookup.Error);
            CollectionAssert.AreEqual(committed, File.ReadAllBytes(record));
        }
        f.Reopen();
        var reopened = ReadCareerContacts3546(f);
        Assert.IsTrue(reopened.Success, reopened.Error);
        CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(new[] { receipt }),
            JsonSerializer.SerializeToUtf8Bytes(reopened.Value!.Document.AuxiliaryState.CharacterCareerContactsReceipts));
        CollectionAssert.AreEqual(committed, File.ReadAllBytes(record));
    }

    [DataTestMethod]
    [DataRow("before-read")]
    [DataRow("between-admissions")]
    [DataRow("terminal-observation")]
    public void CareerContacts3546_read_refuses_changed_archive_bytes_with_same_metadata(string boundary)
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: RunContactsImport);
        Assert.IsTrue(ReadCareerContacts3546(f).Success);
        string record = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(record);
        using var document = JsonDocument.Parse(before);
        string digest = document.RootElement.GetProperty("RetainedRuleSources")
            .GetProperty("CurrentEnvironment").GetProperty("CaptureDigest").GetString()!;
        string archive = Directory.GetFiles(f.State, digest["sha256:".Length..] + ".bin", SearchOption.AllDirectories).Single();
        byte[] original = File.ReadAllBytes(archive);
        DateTime timestamp = File.GetLastWriteTimeUtc(archive);
        Assert.IsTrue(original.Length > 0);
        byte[] changed = original.ToArray();
        changed[0] ^= 0x40;
        bool mutated = false;
        void ChangeArchive()
        {
            File.WriteAllBytes(archive, changed);
            File.SetLastWriteTimeUtc(archive, timestamp);
            Assert.AreEqual(original.LongLength, new FileInfo(archive).Length);
            Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(archive));
            mutated = true;
        }
        try
        {
            if (boundary == "before-read") ChangeArchive();
            var counts = ObserveRunContactsSourceReads(() =>
            {
                var read = ReadCareerContacts3546(f);
                Assert.IsFalse(read.Success, read.Error);
                Assert.IsNull(read.Value);
            }, imports =>
            {
                if (boundary != "between-admissions") return;
                Assert.AreEqual(1, imports, "Mutate only after the outer recovery decoded its capture.");
                ChangeArchive();
            }, revalidations =>
            {
                if (boundary != "terminal-observation" || revalidations != 1) return;
                // This activity starts after the observation's opening storage fence.
                ChangeArchive();
            });
            Assert.IsTrue(mutated);
            if (boundary != "before-read") Assert.AreEqual(2, counts.Admissions);
            if (boundary == "terminal-observation") Assert.AreEqual(1, counts.Revalidations);
            CollectionAssert.AreEqual(changed, File.ReadAllBytes(archive));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(record));
        }
        finally
        {
            File.WriteAllBytes(archive, original);
            File.SetLastWriteTimeUtc(archive, timestamp);
        }
        Assert.IsTrue(ReadCareerContacts3546(f).Success, "Restored sources must be admitted by a fresh call.");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(record));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CareerContacts3546_read_refuses_owner_change_before_or_during_observation(bool duringObservation)
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: RunContactsImport);
        string record = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(record);
        var owners = new CareerContactsOwners3546(f.Owners);
        Assert.IsTrue(owners.TryAcquire(owners.Capture(), out var lease));
        using (lease)
        {
            Assert.IsTrue(f.Store.ReadCareerContactsWorkspace(owners, lease!, f.Id).Success);
            owners.Changed = !duringObservation;
            var counts = ObserveRunContactsSourceReads(() =>
            {
                var read = f.Store.ReadCareerContactsWorkspace(owners, lease!, f.Id);
                Assert.IsFalse(read.Success, read.Error);
                Assert.IsNull(read.Value);
            }, duringReadRevalidation: revalidations =>
            {
                if (duringObservation && revalidations == 1) owners.Changed = true;
            });
            Assert.IsTrue(owners.Changed);
            Assert.AreEqual(duringObservation ? 1 : 0, counts.Revalidations);
            owners.Changed = false;
            Assert.IsTrue(f.Store.ReadCareerContactsWorkspace(owners, lease!, f.Id).Success);
        }
        CollectionAssert.AreEqual(before, File.ReadAllBytes(record));
    }

    // Keep the real fixture lease, but model an authority whose current stamp
    // changes while a read is in flight. No production query or fence is replaced.
    private sealed class CareerContactsOwners3546(IOwnerContextLeaseAccessor inner) : IOwnerContextLeaseAccessor
    {
        internal bool Changed { get; set; }
        public OwnerScope Current => Capture().Owner;
        public OwnerContextStamp Capture()
        {
            var stamp = inner.Capture();
            return Changed ? stamp with { TransitionRevision = stamp.TransitionRevision + 1 } : stamp;
        }
        public bool TryAcquire(OwnerContextStamp expected, [NotNullWhen(true)] out IOwnerContextLease? lease)
            => inner.TryAcquire(expected, out lease);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CareerContacts3546_read_refuses_record_or_timestamp_drift_after_opening_fence(bool timestampOnly)
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: RunContactsImport);
        string record = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(record);
        DateTime timestamp = File.GetLastWriteTimeUtc(record);
        var changed = JsonNode.Parse(before)!;
        changed["ContentRevision"] = changed["ContentRevision"]!.GetValue<long>() + 1;
        byte[] expected = timestampOnly ? before : JsonSerializer.SerializeToUtf8Bytes(changed);
        DateTime expectedTimestamp = timestampOnly ? timestamp.AddSeconds(5) : timestamp;
        bool mutated = false;
        try
        {
            var counts = ObserveRunContactsSourceReads(() =>
            {
                var read = ReadCareerContacts3546(f);
                Assert.IsFalse(read.Success, read.Error);
                Assert.IsNull(read.Value);
            }, duringReadRevalidation: revalidations =>
            {
                if (revalidations != 1) return;
                if (!timestampOnly) File.WriteAllBytes(record, expected);
                File.SetLastWriteTimeUtc(record, expectedTimestamp);
                mutated = true;
            });
            Assert.IsTrue(mutated);
            Assert.AreEqual(1, counts.Revalidations);
            CollectionAssert.AreEqual(expected, File.ReadAllBytes(record));
            Assert.AreEqual(expectedTimestamp, File.GetLastWriteTimeUtc(record));
        }
        finally
        {
            File.WriteAllBytes(record, before);
            File.SetLastWriteTimeUtc(record, timestamp);
        }
        Assert.IsTrue(ReadCareerContacts3546(f).Success);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(record));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CareerContacts3546_read_refuses_damaged_local_or_contact_history(bool contactHistory)
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: RunContactsImport);
        CommitCareerContact3546(f);
        Assert.IsTrue(ReadCareerContacts3546(f).Success);
        string record = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(record);
        DateTime timestamp = File.GetLastWriteTimeUtc(record);
        var changed = JsonNode.Parse(before)!;
        if (contactHistory)
        {
            var receipts = changed["AuxiliaryState"]!["CharacterCareerContactsReceipts"]!.AsArray();
            Assert.AreEqual(1, receipts.Count);
            receipts[0]!["ReceiptDigest"] = "invalid";
        }
        else
        {
            Assert.IsNotNull(changed["LocalHistory"]);
            changed["LocalHistory"]!["IncarnationId"] = "invalid";
        }
        byte[] damaged = JsonSerializer.SerializeToUtf8Bytes(changed);
        try
        {
            File.WriteAllBytes(record, damaged);
            File.SetLastWriteTimeUtc(record, timestamp);
            var read = ReadCareerContacts3546(f);
            Assert.IsFalse(read.Success, read.Error);
            Assert.IsNull(read.Value);
            CollectionAssert.AreEqual(damaged, File.ReadAllBytes(record));
        }
        finally
        {
            File.WriteAllBytes(record, before);
            File.SetLastWriteTimeUtc(record, timestamp);
        }
        var restored = ReadCareerContacts3546(f);
        Assert.IsTrue(restored.Success, restored.Error);
        Assert.IsTrue(CharacterCareerContactsTransaction.IsValidHistory(restored.Value!));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(record));
    }
}
