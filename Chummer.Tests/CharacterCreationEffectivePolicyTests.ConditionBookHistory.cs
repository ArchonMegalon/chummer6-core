using System.Security.Cryptography;
using Chummer.Application.Characters;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void ConditionBookHistory_accepts_pristine_restored_book_without_live_source_files()
    {
        using var fixture = InventoryFixture5778();
        string xml = fixture.Store.Get(fixture.WorkspaceId).Value!.Document.Content;
        var source = CaptureInventory5778((ICharacterCreationRuleSourceCapture)fixture.Resolver, xml);
        byte[] archive = source.ExportPrivateInputs();
        string digest = source.IntegrityDigest;
        Directory.Delete(Path.Combine(fixture.Directory, "source"), recursive: true);

        var restored = RestoreConditionBookHistory(archive.ToArray(), digest);
        Assert.AreNotSame(source, restored);
        Assert.IsNotNull(restored.SourcebookSelection);
        AssertInventoryCapture5778(source, restored);
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            restored, archive.ToArray(), digest, CancellationToken.None));
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            restored, archive, digest, CancellationToken.None));
    }

    [TestMethod]
    public void ConditionBookHistory_refuses_live_books_and_exact_restored_plain_payloads()
    {
        using var fixture = InventoryFixture5778();
        string xml = fixture.Store.Get(fixture.WorkspaceId).Value!.Document.Content;
        var source = CaptureInventory5778((ICharacterCreationRuleSourceCapture)fixture.Resolver, xml);
        byte[] archive = source.ExportPrivateInputs();
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            source, archive, source.IntegrityDigest, CancellationToken.None));

        // A book payload has its own dependency recipe. Capture a genuine
        // plain archive from this same character for the independent control.
        Assert.IsTrue(((ICharacterCreationRuleSourceCapture)fixture.Resolver)
            .TryCaptureRuleSources(xml, out var ordinary));
        Assert.IsNotNull(ordinary);
        byte[] plainArchive = ordinary.ExportPrivateInputs();
        string plainDigest = ordinary.IntegrityDigest;
        var plain = RestoreConditionBookHistory(plainArchive, plainDigest);
        Assert.IsNull(plain.SourcebookSelection);
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            plain, plainArchive, plainDigest, CancellationToken.None));
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            plain, archive, source.IntegrityDigest, CancellationToken.None));
    }

    [TestMethod]
    public void ConditionBookHistory_rejects_changed_bytes_and_digest_without_poisoning_pristine_history()
    {
        using var fixture = InventoryFixture5778();
        string xml = fixture.Store.Get(fixture.WorkspaceId).Value!.Document.Content;
        var source = CaptureInventory5778((ICharacterCreationRuleSourceCapture)fixture.Resolver, xml);
        byte[] archive = source.ExportPrivateInputs();
        string digest = source.IntegrityDigest;
        var restored = RestoreConditionBookHistory(archive, digest);
        byte[] changed = archive.ToArray();
        changed[^1] ^= 1;
        string changedDigest = ConditionBookHistoryDigest(changed);
        Assert.AreNotEqual(digest, changedDigest);

        Assert.IsFalse(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            restored, changed, digest, CancellationToken.None));
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            restored, changed, changedDigest, CancellationToken.None));
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            restored, archive, changedDigest, CancellationToken.None));
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            restored, Array.Empty<byte>(), digest, CancellationToken.None));
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            restored, archive, digest, CancellationToken.None));
        CollectionAssert.AreEqual(archive, restored.ExportPrivateInputs());
    }

    [TestMethod]
    public void ConditionBookHistory_cancellation_throws_for_matching_and_ineligible_candidates()
    {
        using var fixture = InventoryFixture5778();
        string xml = fixture.Store.Get(fixture.WorkspaceId).Value!.Document.Content;
        var source = CaptureInventory5778((ICharacterCreationRuleSourceCapture)fixture.Resolver, xml);
        byte[] archive = source.ExportPrivateInputs();
        string digest = source.IntegrityDigest;
        var restored = RestoreConditionBookHistory(archive, digest);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var matching = Assert.ThrowsExactly<OperationCanceledException>(() =>
            FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
                restored, archive, digest, cancellation.Token));
        Assert.AreEqual(cancellation.Token, matching.CancellationToken);
        var live = Assert.ThrowsExactly<OperationCanceledException>(() =>
            FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
                source, archive, digest, cancellation.Token));
        Assert.AreEqual(cancellation.Token, live.CancellationToken);
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
                restored, Array.Empty<byte>(), digest, cancellation.Token));
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            restored, archive, digest, CancellationToken.None));
    }

    [TestMethod]
    public void ConditionBookHistory_does_not_grant_restored_portable_export_reuse()
    {
        using var fixture = InventoryFixture5778();
        string xml = fixture.Store.Get(fixture.WorkspaceId).Value!.Document.Content;
        var source = CaptureInventory5778((ICharacterCreationRuleSourceCapture)fixture.Resolver, xml);
        byte[] archive = source.ExportPrivateInputs();
        string digest = source.IntegrityDigest;
        var restored = RestoreConditionBookHistory(archive, digest);

        Assert.IsFalse(FileSystemCharacterSourceDataResolver.TryReuseRestoredPortableExportCapture(
            source, archive, digest, CancellationToken.None, out var liveExport));
        Assert.IsNull(liveExport);
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            restored, archive, digest, CancellationToken.None));
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.TryReuseRestoredPortableExportCapture(
            restored, archive, digest, CancellationToken.None, out var restoredExport));
        Assert.IsNull(restoredExport);
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            restored, archive, digest, CancellationToken.None));
    }

    [TestMethod]
    public void ConditionBookHistory_import_buffer_and_exported_mutations_cannot_change_restored_bytes()
    {
        using var fixture = InventoryFixture5778();
        string xml = fixture.Store.Get(fixture.WorkspaceId).Value!.Document.Content;
        var source = CaptureInventory5778((ICharacterCreationRuleSourceCapture)fixture.Resolver, xml);
        byte[] pristine = source.ExportPrivateInputs();
        string digest = source.IntegrityDigest;
        byte[] importBuffer = pristine.ToArray();
        var restored = RestoreConditionBookHistory(importBuffer, digest);
        importBuffer[^1] ^= 1;
        byte[] detached = restored.ExportPrivateInputs();
        byte[] independent = restored.ExportPrivateInputs();
        Assert.AreNotSame(detached, independent);
        detached[0] ^= 1;

        CollectionAssert.AreEqual(pristine, independent);
        CollectionAssert.AreEqual(pristine, restored.ExportPrivateInputs());
        CollectionAssert.AreEqual(pristine, source.ExportPrivateInputs());
        Assert.AreEqual(digest, restored.IntegrityDigest);
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            restored, importBuffer, digest, CancellationToken.None));
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            restored, detached, digest, CancellationToken.None));
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            restored, pristine, digest, CancellationToken.None));
    }

    [TestMethod]
    public void ConditionBookHistory_matching_keeps_execution_and_replay_resolvers_fresh()
    {
        using var fixture = InventoryFixture5778();
        string xml = fixture.Store.Get(fixture.WorkspaceId).Value!.Document.Content;
        var source = CaptureInventory5778((ICharacterCreationRuleSourceCapture)fixture.Resolver, xml);
        byte[] archive = source.ExportPrivateInputs();
        string digest = source.IntegrityDigest;
        var restored = RestoreConditionBookHistory(archive, digest);
        Directory.Delete(Path.Combine(fixture.Directory, "source"), recursive: true);

        var firstReplay = restored.CreateReplayResolver();
        var firstExecution = restored.CreateExecutionResolution();
        Assert.IsNotNull(firstExecution);
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            restored, archive, digest, CancellationToken.None));
        var secondReplay = restored.CreateReplayResolver();
        var secondExecution = restored.CreateExecutionResolution();
        Assert.IsNotNull(secondExecution);
        Assert.AreNotSame(firstReplay, secondReplay);
        Assert.AreNotSame(firstExecution, secondExecution);
        Assert.AreNotSame(firstExecution.Resolver, secondExecution.Resolver);
        Assert.AreNotSame(firstReplay, firstExecution.Resolver);
        Assert.AreNotSame(secondReplay, secondExecution.Resolver);

        var firstObserved = CaptureInventory5778((ICharacterCreationRuleSourceCapture)firstReplay, xml);
        var secondObserved = CaptureInventory5778((ICharacterCreationRuleSourceCapture)secondReplay, xml);
        Assert.AreNotSame(firstObserved, secondObserved);
        AssertInventoryCapture5778(restored, firstObserved);
        AssertInventoryCapture5778(restored, secondObserved);
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            firstObserved, archive, digest, CancellationToken.None));
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            secondObserved, archive, digest, CancellationToken.None));
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.MatchesRestoredConditionHistory(
            restored, archive, digest, CancellationToken.None));
    }

    private static CharacterCreationRuleSourceCapture RestoreConditionBookHistory(byte[] archive, string digest)
    {
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(archive, digest, out var restored));
        Assert.IsNotNull(restored);
        CollectionAssert.AreEqual(archive, restored.ExportPrivateInputs());
        return restored;
    }

    private static string ConditionBookHistoryDigest(byte[] archive)
        => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(archive));
}
