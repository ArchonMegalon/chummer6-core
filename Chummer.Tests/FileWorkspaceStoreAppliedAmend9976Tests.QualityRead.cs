using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    private static SavedRunner QualityRead3533_CreateRunner()
        => new(false, authenticatedHistory: true, createImport: sources =>
        {
            var character = XElement.Parse(CreatePriorityImport10101(sources));
            character.SetElementValue("karma", 100);
            return character.ToString(SaveOptions.DisableFormatting);
        });

    private static CharacterCareerQualityWorkspaceSnapshot? QualityRead3533_Read(
        SavedRunner f, CancellationToken cancellationToken = default)
    {
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
            return f.Store.ReadCurrentCareerQuality(f.Owners, stamp, lease!, f.Id,
                new OwnerManagedCareerQualityAuthorityResolver(f.Resolver()), cancellationToken);
    }

    private static Dictionary<string, (byte[] Bytes, DateTime Timestamp)> QualityRead3533_State(SavedRunner f)
        => Directory.GetFiles(f.State, "*", SearchOption.AllDirectories).ToDictionary(
            path => path, path => (File.ReadAllBytes(path), File.GetLastWriteTimeUtc(path)), StringComparer.Ordinal);

    private static void QualityRead3533_AssertState(SavedRunner f,
        IReadOnlyDictionary<string, (byte[] Bytes, DateTime Timestamp)> expected)
    {
        CollectionAssert.AreEquivalent(expected.Keys.ToArray(), Directory.GetFiles(f.State, "*", SearchOption.AllDirectories),
            "A Quality read must not create or remove state files.");
        foreach (var (path, state) in expected)
        {
            CollectionAssert.AreEqual(state.Bytes, File.ReadAllBytes(path), Path.GetFileName(path));
            Assert.AreEqual(state.Timestamp, File.GetLastWriteTimeUtc(path), Path.GetFileName(path));
        }
    }

    private static void QualityRead3533_AssertCompletedReadCounts((int Admissions, int Imports, int Revalidations) counts)
    {
        Assert.AreEqual(2, counts.Admissions, "Both retained source admissions must run.");
        Assert.AreEqual(1, counts.Imports, "The eligible current capture must be decoded only once.");
        Assert.AreEqual(1, counts.Revalidations, "The read must finish with one terminal observation.");
    }

    [TestMethod]
    public void QualityRead3533_usable_read_admits_both_sources_decodes_once_and_observes_once_without_writes()
    {
        using var f = QualityRead3533_CreateRunner();
        var saved = f.ReadCurrent();
        var before = QualityRead3533_State(f);
        CharacterCareerQualityWorkspaceSnapshot? result = null;

        // Exclude fixture imports and setup reads from the measured native operation.
        var counts = ObserveRunContactsSourceReads(() => result = QualityRead3533_Read(f));

        Assert.IsNotNull(result, "The retained Career Quality catalog must be usable.");
        Assert.AreEqual(f.Owners.Current.NormalizedValue, result.Binding.OwnerId);
        Assert.AreEqual(f.Id.Value, result.Binding.WorkspaceId);
        Assert.AreEqual(saved.ContentRevision, result.Binding.WorkspaceRevision);
        Assert.AreEqual(saved.SavedRevision, result.Binding.SavedRevision);
        var candidate = result.Candidates.Single(row => row.Definition.Name == "Erased"
            && row.Operation == CharacterCareerQualityOperation.AcquireLevel);
        Assert.AreEqual(result.Binding, candidate.Binding);
        Assert.AreEqual(100, candidate.AvailableKarma);
        Assert.IsTrue(CharacterCareerQualityRules.TryCreateQuote(candidate, out var quote));
        Assert.IsNotNull(quote);
        Assert.IsTrue(quote.CanApply, quote.Blocker.ToString());
        Assert.AreEqual(16, quote.RuleKarmaCost);
        Assert.AreEqual(-16, quote.CharacterKarmaDelta);
        Assert.AreEqual(0, result.Transactions.Count);
        Assert.AreEqual(0, result.Corrections.Count);
        Assert.AreEqual(0, result.ReservedTransactionIds.Count);
        QualityRead3533_AssertCompletedReadCounts(counts);
        QualityRead3533_AssertState(f, before);
    }

    [TestMethod]
    public void QualityRead3533_same_metadata_archive_change_between_admissions_fails_closed_without_writes()
    {
        using var f = QualityRead3533_CreateRunner();
        _ = f.ReadCurrent();
        var before = QualityRead3533_State(f);
        string record = before.Keys.Single(path => Path.GetFileName(path) == f.Id.Value + ".json");
        using var document = JsonDocument.Parse(before[record].Bytes);
        string digest = document.RootElement.GetProperty("RetainedRuleSources")
            .GetProperty("CurrentEnvironment").GetProperty("CaptureDigest").GetString()!;
        string archive = before.Keys.Single(path => Path.GetFileName(path) == digest["sha256:".Length..] + ".bin");
        var original = before[archive];
        Assert.IsTrue(original.Bytes.Length > 0);
        byte[] changedBytes = original.Bytes.ToArray();
        changedBytes[0] ^= 0x40;
        bool changed = false;
        CharacterCareerQualityWorkspaceSnapshot? result = null;

        try
        {
            var counts = ObserveRunContactsSourceReads(() => result = QualityRead3533_Read(f),
                beforeSecondAdmission: imports =>
                {
                    Assert.AreEqual(1, imports, "Change the archive after the original capture has been decoded.");
                    File.WriteAllBytes(archive, changedBytes);
                    File.SetLastWriteTimeUtc(archive, original.Timestamp);
                    Assert.AreEqual(original.Bytes.LongLength, new FileInfo(archive).Length);
                    Assert.AreEqual(original.Timestamp, File.GetLastWriteTimeUtc(archive));
                    changed = true;
                });

            Assert.IsTrue(changed, "The second admission must check fresh archive bytes before borrowing the capture.");
            Assert.IsNull(result);
            Assert.AreEqual(2, counts.Admissions);
            Assert.AreEqual(1, counts.Imports);
            Assert.AreEqual(0, counts.Revalidations, "An invalid archive must be refused before the terminal observation.");
            var expected = new Dictionary<string, (byte[] Bytes, DateTime Timestamp)>(before)
            {
                [archive] = (changedBytes, original.Timestamp)
            };
            QualityRead3533_AssertState(f, expected);
        }
        finally
        {
            File.WriteAllBytes(archive, original.Bytes);
            File.SetLastWriteTimeUtc(archive, original.Timestamp);
        }
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void QualityRead3533_storage_drift_during_terminal_observation_fails_closed_without_writes(bool timestampOnly)
    {
        using var f = QualityRead3533_CreateRunner();
        var saved = f.ReadCurrent();
        var before = QualityRead3533_State(f);
        string record = before.Keys.Single(path => Path.GetFileName(path) == f.Id.Value + ".json");
        var original = before[record];
        var changedRecord = JsonNode.Parse(original.Bytes)!;
        Assert.AreEqual(saved.ContentRevision, changedRecord["ContentRevision"]!.GetValue<long>());
        changedRecord["ContentRevision"] = saved.ContentRevision + 1;
        byte[] changedBytes = timestampOnly ? original.Bytes : JsonSerializer.SerializeToUtf8Bytes(changedRecord);
        DateTime changedTimestamp = timestampOnly ? original.Timestamp.AddSeconds(5) : original.Timestamp;
        bool changed = false;
        CharacterCareerQualityWorkspaceSnapshot? result = null;

        try
        {
            var counts = ObserveRunContactsSourceReads(() => result = QualityRead3533_Read(f),
                duringReadRevalidation: revalidations =>
                {
                    Assert.AreEqual(1, revalidations);
                    CollectionAssert.AreEqual(original.Bytes, File.ReadAllBytes(record));
                    Assert.AreEqual(original.Timestamp, File.GetLastWriteTimeUtc(record));
                    // This callback runs after the observation's opening storage fence.
                    if (!timestampOnly) File.WriteAllBytes(record, changedBytes);
                    File.SetLastWriteTimeUtc(record, changedTimestamp);
                    changed = true;
                });

            Assert.IsTrue(changed, "The terminal observation must be reached.");
            Assert.IsNull(result, "A catalog observed across storage drift must not escape.");
            QualityRead3533_AssertCompletedReadCounts(counts);
            var expected = new Dictionary<string, (byte[] Bytes, DateTime Timestamp)>(before)
            {
                [record] = (changedBytes, changedTimestamp)
            };
            QualityRead3533_AssertState(f, expected);
        }
        finally
        {
            File.WriteAllBytes(record, original.Bytes);
            File.SetLastWriteTimeUtc(record, original.Timestamp);
        }
    }

    [TestMethod]
    public void QualityRead3533_cancellation_during_terminal_observation_returns_no_catalog_and_writes_nothing()
    {
        using var f = QualityRead3533_CreateRunner();
        _ = f.ReadCurrent();
        var before = QualityRead3533_State(f);
        using var cancellation = new CancellationTokenSource();
        CharacterCareerQualityWorkspaceSnapshot? result = null;

        var counts = ObserveRunContactsSourceReads(() => result = QualityRead3533_Read(f, cancellation.Token),
            duringReadRevalidation: revalidations =>
            {
                Assert.AreEqual(1, revalidations);
                cancellation.Cancel();
            });

        Assert.IsTrue(cancellation.IsCancellationRequested, "Cancellation must occur inside the terminal observation.");
        Assert.IsNull(result);
        QualityRead3533_AssertCompletedReadCounts(counts);
        QualityRead3533_AssertState(f, before);
    }
}
