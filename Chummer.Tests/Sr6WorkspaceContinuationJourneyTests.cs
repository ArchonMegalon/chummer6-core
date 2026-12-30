using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

// Uses the same real bootstrap, foundation and finalization fixture as the career/play tests.
public sealed partial class Sr6CareerAttributeAdvancementTests
{
    private const int Sr6ContinuationMaximumBytes = 16 * 1024 * 1024;

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Finalized_SR6_continuation_round_trips_two_stores_in_both_ledger_orders(bool playFirst)
    {
        using var f = new Fixture(2);
        SeedContinuationHistory(f, playFirst);
        var first = f.Read();
        var firstPlay = ContinuationPlayReview(f.Store, f.Owner, f.Id);
        var archive = first.Document.AuxiliaryState.Sr6CreationFinalizationArchive!;
        Assert.AreEqual(85, ReadContinuationKarma(first));
        Assert.AreEqual(10, firstPlay.PhysicalCapacity);
        Assert.AreEqual(6, firstPlay.OverflowCapacity);
        Assert.AreEqual(playFirst ? 9 : 10, firstPlay.Before.Physical);
        Assert.AreEqual(1, firstPlay.Before.Overflow);
        Assert.AreEqual(7, firstPlay.Before.AvailableEdge);
        var firstPlayReceipts = first.Document.AuxiliaryState.Sr6PlayReceipts!;
        long firstAttributeRevision = first.Document.AuxiliaryState.Sr6CareerAttributeReceipts!.Single().CommittedRevision;
        Assert.IsTrue(playFirst
            ? firstPlayReceipts.All(receipt => receipt.CommittedRevision < firstAttributeRevision)
            : firstPlayReceipts.All(receipt => receipt.CommittedRevision > firstAttributeRevision));

        var outbound = ExportSr6Continuation(f.Store, f.Owner, f.Id);
        byte[] sourceBefore = File.ReadAllBytes(f.RecordPath);
        string secondDirectory = Path.Combine(f.Directory, "device-b");
        Directory.CreateDirectory(secondDirectory);
        var secondOwner = new LocalOwnerContextAccessor();
        var secondStore = new FileWorkspaceStore(secondDirectory);
        var firstRestore = RestoreSr6Continuation(secondStore, secondOwner, outbound);
        CollectionAssert.AreEqual(sourceBefore, File.ReadAllBytes(f.RecordPath));

        // All observations and commands on B use a newly opened store.
        secondStore = new FileWorkspaceStore(secondDirectory);
        var imported = AssertSr6ContinuationRestored(secondStore, secondOwner, outbound, first, firstPlay, firstRestore);
        Assert.AreNotEqual(first.LocalHistory!.IncarnationId, imported.LocalHistory!.IncarnationId);
        AssertImportedSr6OperationsCannotReplay(secondStore, secondOwner, f.Id, secondDirectory);

        Sr6PlayCommand secondPlay;
        Sr6CareerAttributeCommand secondAttribute;
        if (playFirst)
        {
            secondPlay = CommitContinuationCondition(secondStore, secondOwner, f.Id, secondDirectory);
            secondAttribute = CommitContinuationAttribute(secondStore, secondOwner, f.Id, secondDirectory);
        }
        else
        {
            secondAttribute = CommitContinuationAttribute(secondStore, secondOwner, f.Id, secondDirectory);
            secondPlay = CommitContinuationCondition(secondStore, secondOwner, f.Id, secondDirectory);
        }
        var second = new FileWorkspaceStore(secondDirectory).Get(f.Id).Value!;
        AssertSr6HistoryPrefix(first, second);
        Assert.AreEqual(imported.LocalHistory, second.LocalHistory);
        Assert.IsFalse(second.LocalHistory!.IsImportedRevision(second.ContentRevision));
        Assert.AreEqual(65, ReadContinuationKarma(second));
        Assert.HasCount(2, XDocument.Parse(second.Document.Content).Root!.Element("expenses")!.Elements().ToArray());
        var secondReview = ContinuationPlayReview(new FileWorkspaceStore(secondDirectory), secondOwner, f.Id);
        Assert.AreEqual(firstPlay.Before with { Physical = firstPlay.Before.Physical - 1, Stun = 3 }, secondReview.Before);
        Assert.AreEqual(10, secondReview.PhysicalCapacity);
        Assert.AreEqual(8, secondReview.OverflowCapacity);
        AssertLocalSr6OperationsReplay(new FileWorkspaceStore(secondDirectory), secondOwner, secondDirectory,
            secondPlay, secondAttribute);

        // B's new local operations become imported history when A receives the return trip.
        var inbound = ExportSr6Continuation(new FileWorkspaceStore(secondDirectory), secondOwner, f.Id);
        byte[] secondBefore = File.ReadAllBytes(ContinuationRecordPath(secondDirectory, f.Id));
        var returnRestore = RestoreSr6Continuation(new FileWorkspaceStore(f.Directory), f.Owner, inbound);
        CollectionAssert.AreEqual(secondBefore, File.ReadAllBytes(ContinuationRecordPath(secondDirectory, f.Id)));
        var returnedStore = new FileWorkspaceStore(f.Directory);
        var returned = AssertSr6ContinuationRestored(returnedStore, f.Owner, inbound, second, secondReview, returnRestore);
        Assert.AreNotEqual(first.LocalHistory.IncarnationId, returned.LocalHistory!.IncarnationId);
        Assert.AreNotEqual(second.LocalHistory.IncarnationId, returned.LocalHistory.IncarnationId);
        AssertImportedSr6OperationsCannotReplay(returnedStore, f.Owner, f.Id, f.Directory);

        var freshPlay = CommitContinuationCondition(returnedStore, f.Owner, f.Id, f.Directory);
        var freshAttribute = CommitContinuationAttribute(returnedStore, f.Owner, f.Id, f.Directory);
        var finalStore = new FileWorkspaceStore(f.Directory);
        var final = finalStore.Get(f.Id).Value!;
        AssertSr6HistoryPrefix(second, final);
        Assert.AreEqual(returned.LocalHistory, final.LocalHistory);
        Assert.IsFalse(final.LocalHistory!.IsImportedRevision(final.ContentRevision));
        Assert.AreEqual(40, ReadContinuationKarma(final));
        Assert.HasCount(3, final.Document.AuxiliaryState.Sr6CareerAttributeReceipts!);
        Assert.HasCount(6, final.Document.AuxiliaryState.Sr6PlayReceipts!);
        Assert.HasCount(3, XDocument.Parse(final.Document.Content).Root!.Element("expenses")!.Elements().ToArray());
        Assert.AreEqual(JsonSerializer.Serialize(archive),
            JsonSerializer.Serialize(final.Document.AuxiliaryState.Sr6CreationFinalizationArchive));
        var finalReview = ContinuationPlayReview(finalStore, f.Owner, f.Id);
        Assert.AreEqual(11, finalReview.PhysicalCapacity);
        Assert.AreEqual(10, finalReview.OverflowCapacity);
        Assert.AreEqual(secondReview.Before with { Physical = secondReview.Before.Physical - 1 }, finalReview.Before);
        AssertLocalSr6OperationsReplay(finalStore, f.Owner, f.Directory, freshPlay, freshAttribute);
    }

    [TestMethod]
    [DataRow("foreign-owner")]
    [DataRow("receipt-owner")]
    [DataRow("play-capacity")]
    [DataRow("attribute-maximum")]
    [DataRow("play-prefix")]
    [DataRow("attribute-prefix")]
    [DataRow("xml")]
    [DataRow("archive")]
    public void Finalized_SR6_continuation_refuses_rehashed_tampering_without_writing(string tampering)
    {
        using var f = new Fixture(2);
        SeedContinuationHistory(f, playFirst: true);
        var exported = ExportSr6Continuation(f.Store, f.Owner, f.Id);
        var snapshot = exported.Snapshot;
        var document = snapshot.Workspace.Document;
        var auxiliary = document.AuxiliaryState;
        if (tampering == "foreign-owner") snapshot = snapshot with { OwnerId = new OwnerScope("foreign-owner").NormalizedValue };
        else if (tampering is "receipt-owner" or "play-capacity")
        {
            var receipts = auxiliary.Sr6PlayReceipts!.ToArray();
            var review = receipts[0].Command.Review;
            review = tampering == "receipt-owner"
                ? review with { OwnerId = new OwnerScope("foreign-owner").NormalizedValue }
                : review with { PhysicalCapacity = review.PhysicalCapacity + 1 };
            review = review with { BindingDigest = Sr6PlayIntegrity.BindingDigest(review) };
            var changed = receipts[0] with { Command = receipts[0].Command with { Review = review } };
            receipts[0] = changed with { ReceiptDigest = Sr6PlayIntegrity.ReceiptDigest(changed) };
            auxiliary = auxiliary with { Sr6PlayReceipts = receipts };
        }
        else if (tampering == "attribute-maximum")
        {
            var receipt = auxiliary.Sr6CareerAttributeReceipts!.Single();
            var quote = receipt.Command.Quote with { NaturalMaximum = receipt.Command.Quote.NaturalMaximum + 1 };
            quote = quote with { BindingDigest = Sr6CareerAttributeIntegrity.BindingDigest(quote) };
            receipt = receipt with { Command = receipt.Command with { Quote = quote } };
            auxiliary = auxiliary with { Sr6CareerAttributeReceipts =
                [receipt with { ReceiptDigest = Sr6CareerAttributeIntegrity.ReceiptDigest(receipt) }] };
        }
        else if (tampering == "play-prefix") auxiliary = auxiliary with { Sr6PlayReceipts = auxiliary.Sr6PlayReceipts!.Skip(1).ToArray() };
        else if (tampering == "attribute-prefix") auxiliary = auxiliary with { Sr6CareerAttributeReceipts = null };
        else if (tampering == "xml")
        {
            var root = XDocument.Parse(document.Content).Root!;
            root.SetElementValue("physicalcmfilled", 0);
            document = document with { State = document.State with { Payload = root.ToString(SaveOptions.DisableFormatting) } };
        }
        else if (tampering == "archive")
        {
            var archive = auxiliary.Sr6CreationFinalizationArchive!;
            auxiliary = auxiliary with { Sr6CreationFinalizationArchive = archive with
                { Review = archive.Review with { ReviewDigest = Sr6PlayIntegrity.Digest("changed-archive") } } };
        }
        else Assert.Fail("Unknown tampering case");
        snapshot = snapshot with { Workspace = snapshot.Workspace with
            { Document = document with { State = document.State with { AuxiliaryState = auxiliary } } } };
        var changedExport = new WorkspaceContinuationExport(snapshot, WorkspaceContinuationSnapshotDigest.Compute(snapshot));
        byte[] wire = EncodeSr6Continuation(changedExport);
        Assert.IsTrue(WorkspaceContinuationCodec.TryDecodeCandidate(wire, Sr6ContinuationMaximumBytes, out _),
            "The outer canonical wire and snapshot digest must remain valid.");

        string targetDirectory = Path.Combine(f.Directory, "refused-target");
        Directory.CreateDirectory(targetDirectory);
        var target = new FileWorkspaceStore(targetDirectory);
        var owner = new LocalOwnerContextAccessor();
        byte[] sourceBefore = File.ReadAllBytes(f.RecordPath);
        using var reviewResult = Sr6ContinuationRestoreService(target, owner).Review(owner.Capture(), wire);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Rejected, reviewResult.Result.Outcome,
            JsonSerializer.Serialize(reviewResult.Result));
        Assert.IsNull(reviewResult.Result.Receipt);
        Assert.AreEqual(WorkspaceOperationOutcome.Missing, target.Get(f.Id).Outcome);
        Assert.IsFalse(File.Exists(ContinuationRecordPath(targetDirectory, f.Id)));
        CollectionAssert.AreEqual(sourceBefore, File.ReadAllBytes(f.RecordPath));
    }

    [TestMethod]
    public void Finalized_SR6_continuation_refuses_a_valid_alternate_receipt_prefix()
    {
        using var f = new Fixture(2);
        // A byte-preserving local backup lets real services produce another valid history.
        string branchDirectory = Path.Combine(f.Directory, "alternate-history");
        Directory.CreateDirectory(Path.Combine(branchDirectory, "workspaces"));
        File.Copy(f.RecordPath, ContinuationRecordPath(branchDirectory, f.Id));
        SeedContinuationHistory(f, playFirst: true);
        var branchStore = new FileWorkspaceStore(branchDirectory);
        var branchOwner = new LocalOwnerContextAccessor();
        var start = ContinuationPlayReview(branchStore, branchOwner, f.Id);
        Assert.AreEqual(Sr6PlayOutcome.Applied, new Sr6PlayService(branchStore, branchOwner).Apply(branchOwner.Capture(),
            PlayCommand(start, Sr6PlayAction.StartSession, start.Before with { AvailableEdge = start.StartingEdge })).Outcome);
        CommitContinuationAttribute(branchStore, branchOwner, f.Id, branchDirectory);
        // Advance beyond the original target so refusal cannot be explained by an older revision.
        for (int physical = 1; physical <= 4; physical++)
        {
            var current = ContinuationPlayReview(branchStore, branchOwner, f.Id);
            Assert.AreEqual(Sr6PlayOutcome.Applied, new Sr6PlayService(branchStore, branchOwner).Apply(branchOwner.Capture(),
                PlayCommand(current, Sr6PlayAction.RecordCondition, current.Before with { Physical = physical })).Outcome);
        }
        var branch = branchStore.Get(f.Id).Value!;
        Assert.IsTrue(branch.ContentRevision > f.Read().ContentRevision);
        var incoming = ExportSr6Continuation(branchStore, branchOwner, f.Id);
        var portable = incoming.Snapshot.Workspace;
        var candidate = new WorkspaceStoredDocument(portable.Id, portable.Document, portable.ContentRevision,
            portable.SavedRevision, portable.LastUpdatedUtc);
        Assert.IsTrue(new Sr6WorkspaceContinuationValidator().TryValidate(candidate,
            branchOwner.Capture().Owner, out var digest));
        Assert.IsFalse(string.IsNullOrWhiteSpace(digest));
        byte[] before = File.ReadAllBytes(f.RecordPath);
        byte[] branchBefore = File.ReadAllBytes(ContinuationRecordPath(branchDirectory, f.Id));
        var service = Sr6ContinuationRestoreService(new FileWorkspaceStore(f.Directory), f.Owner);
        using var review = service.Review(f.Owner.Capture(), EncodeSr6Continuation(incoming));
        var result = review.Result.Outcome == WorkspaceContinuationRestoreOutcome.Available
            ? service.Confirm(review, explicitlyConfirmed: true) : review.Result;
        Assert.IsTrue(result.Outcome is WorkspaceContinuationRestoreOutcome.Rejected
            or WorkspaceContinuationRestoreOutcome.Conflict or WorkspaceContinuationRestoreOutcome.Unavailable,
            JsonSerializer.Serialize(result));
        Assert.IsNull(result.Receipt);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(f.RecordPath));
        CollectionAssert.AreEqual(branchBefore, File.ReadAllBytes(ContinuationRecordPath(branchDirectory, f.Id)));
    }

    [TestMethod]
    public void Finalized_SR6_continuation_without_ledgers_requires_opt_in_then_accepts_local_actions()
    {
        using var f = new Fixture(2);
        var expected = f.Read();
        var expectedPlay = PlayReview(f);
        Assert.IsNull(expected.Document.AuxiliaryState.Sr6CareerAttributeReceipts);
        Assert.IsNull(expected.Document.AuxiliaryState.Sr6PlayReceipts);
        var exported = ExportSr6Continuation(f.Store, f.Owner, f.Id);
        string directory = Path.Combine(f.Directory, "default-service");
        Directory.CreateDirectory(directory);
        var store = new FileWorkspaceStore(directory);
        var owner = new LocalOwnerContextAccessor();
        var service = new WorkspaceContinuationRestoreService(store, owner, new RejectSr5(),
            new XmlCharacterFileQueries(new CharacterFileService()), ContinuationLifeModulesCatalog(), Sr6ContinuationMaximumBytes);
        using var review = service.Review(owner.Capture(), EncodeSr6Continuation(exported));
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Rejected, review.Result.Outcome);
        Assert.IsNull(review.Result.Receipt);
        Assert.AreEqual(WorkspaceOperationOutcome.Missing, store.Get(f.Id).Outcome);
        var receipt = RestoreSr6Continuation(store, owner, exported);
        var cold = new FileWorkspaceStore(directory);
        var imported = AssertSr6ContinuationRestored(cold, owner, exported, expected, expectedPlay, receipt);
        Assert.AreNotEqual(expected.LocalHistory!.IncarnationId, imported.LocalHistory!.IncarnationId);
        AssertImportedSr6OperationsCannotReplay(cold, owner, f.Id, directory);
        var start = ContinuationPlayReview(cold, owner, f.Id);
        var command = PlayCommand(start, Sr6PlayAction.StartSession, start.Before with { AvailableEdge = start.StartingEdge });
        Assert.AreEqual(Sr6PlayOutcome.Applied, new Sr6PlayService(cold, owner).Apply(owner.Capture(), command).Outcome);
        var attribute = CommitContinuationAttribute(cold, owner, f.Id, directory);
        AssertLocalSr6OperationsReplay(new FileWorkspaceStore(directory), owner, directory, command, attribute);
    }

    private static void SeedContinuationHistory(Fixture f, bool playFirst)
    {
        if (!playFirst) CommitContinuationAttribute(f.Store, f.Owner, f.Id, f.Directory);
        var review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.StartSession, review.Before with { AvailableEdge = review.StartingEdge }));
        review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordCondition, review.Before with { Physical = review.PhysicalCapacity, Stun = 2 }));
        review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordCondition, review.Before with { Overflow = 1 }));
        review = PlayReview(f);
        ApplyPlay(f, PlayCommand(review, Sr6PlayAction.RecordEdge, review.Before with { AvailableEdge = 7 }));
        if (playFirst) CommitContinuationAttribute(f.Store, f.Owner, f.Id, f.Directory);
    }

    private static WorkspaceContinuationExport ExportSr6Continuation(FileWorkspaceStore store,
        LocalOwnerContextAccessor owner, CharacterWorkspaceId id)
    {
        var result = new WorkspaceContinuationExportService(store, owner).Export(owner.Capture(), id);
        Assert.IsTrue(result.Success, result.Error);
        Assert.IsNotNull(result.Value);
        byte[] wire = EncodeSr6Continuation(result.Value);
        Assert.IsTrue(WorkspaceContinuationCodec.TryDecodeCandidate(wire, Sr6ContinuationMaximumBytes, out var decoded));
        Assert.IsNotNull(decoded);
        Assert.AreEqual(result.Value.SnapshotDigest, decoded.SnapshotDigest);
        Assert.AreEqual(JsonSerializer.Serialize(result.Value.Snapshot), JsonSerializer.Serialize(decoded.Snapshot));
        return decoded;
    }

    private static byte[] EncodeSr6Continuation(WorkspaceContinuationExport exported)
        => WorkspaceContinuationCodec.Encode(exported, Sr6ContinuationMaximumBytes);

    private static WorkspaceContinuationRestoreService Sr6ContinuationRestoreService(FileWorkspaceStore store,
        LocalOwnerContextAccessor owner) => new(store, owner, new RejectSr5(),
        new XmlCharacterFileQueries(new CharacterFileService()), ContinuationLifeModulesCatalog(), Sr6ContinuationMaximumBytes,
        sr6Validator: new Sr6WorkspaceContinuationValidator());

    private static XmlLifeModulesCatalogService ContinuationLifeModulesCatalog()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string path = Path.Combine(directory.FullName, "Chummer", "data", "lifemodules.xml");
            if (File.Exists(path)) return new(path);
        }
        throw new DirectoryNotFoundException("Canonical Life Modules data is missing.");
    }

    private static WorkspaceContinuationRestoreReceipt RestoreSr6Continuation(FileWorkspaceStore target,
        LocalOwnerContextAccessor owner, WorkspaceContinuationExport exported)
    {
        var service = Sr6ContinuationRestoreService(target, owner);
        using var review = service.Review(owner.Capture(), EncodeSr6Continuation(exported));
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome, JsonSerializer.Serialize(review.Result));
        var applied = service.Confirm(review, explicitlyConfirmed: true);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, applied.Outcome, JsonSerializer.Serialize(applied));
        Assert.IsNotNull(applied.Receipt);
        return applied.Receipt;
    }

    private static WorkspaceStoredDocument AssertSr6ContinuationRestored(FileWorkspaceStore cold,
        LocalOwnerContextAccessor owner, WorkspaceContinuationExport exported, WorkspaceStoredDocument expected,
        Sr6PlayReview expectedPlay, WorkspaceContinuationRestoreReceipt receipt)
    {
        var actual = cold.Get(expected.Id).Value!;
        var reexport = ExportSr6Continuation(cold, owner, expected.Id);
        Assert.AreEqual(exported.SnapshotDigest, reexport.SnapshotDigest);
        Assert.AreEqual(JsonSerializer.Serialize(exported.Snapshot), JsonSerializer.Serialize(reexport.Snapshot));
        Assert.AreEqual(expected.Document.Content, actual.Document.Content);
        Assert.AreEqual(expected.ContentRevision, actual.ContentRevision);
        Assert.AreEqual(expected.SavedRevision, actual.SavedRevision);
        Assert.AreEqual(JsonSerializer.Serialize(expected.Document.AuxiliaryState.Sr6CreationFinalizationArchive),
            JsonSerializer.Serialize(actual.Document.AuxiliaryState.Sr6CreationFinalizationArchive));
        Assert.AreEqual(JsonSerializer.Serialize(expected.Document.AuxiliaryState.Sr6PlayReceipts),
            JsonSerializer.Serialize(actual.Document.AuxiliaryState.Sr6PlayReceipts));
        Assert.AreEqual(JsonSerializer.Serialize(expected.Document.AuxiliaryState.Sr6CareerAttributeReceipts),
            JsonSerializer.Serialize(actual.Document.AuxiliaryState.Sr6CareerAttributeReceipts));
        var root = XDocument.Parse(actual.Document.Content).Root!;
        Assert.AreEqual(XDocument.Parse(expected.Document.Content).Root!.Element("expenses")?.ToString(SaveOptions.DisableFormatting),
            root.Element("expenses")?.ToString(SaveOptions.DisableFormatting));
        Assert.AreEqual(ReadContinuationKarma(expected), ReadContinuationKarma(actual));
        var play = ContinuationPlayReview(cold, owner, expected.Id);
        Assert.AreEqual(expectedPlay.Before, play.Before);
        Assert.AreEqual(expectedPlay.PhysicalCapacity, play.PhysicalCapacity);
        Assert.AreEqual(expectedPlay.StunCapacity, play.StunCapacity);
        Assert.AreEqual(expectedPlay.OverflowCapacity, play.OverflowCapacity);
        Assert.AreEqual(expectedPlay.EdgeCapacity, play.EdgeCapacity);
        Assert.AreEqual(expectedPlay.StartingEdge, play.StartingEdge);
        Assert.AreEqual(play.Before.Physical, (int?)root.Element("physicalcmfilled") ?? 0);
        Assert.AreEqual(play.Before.Stun, (int?)root.Element("stuncmfilled") ?? 0);
        Assert.AreEqual(play.Before.Overflow, (int?)root.Element("physicalcmoverflow") ?? 0);
        Assert.AreEqual(play.Before.AvailableEdge, (int?)root.Element("sr6availableedge"));
        Assert.IsNotNull(actual.LocalHistory);
        Assert.IsTrue(actual.LocalHistory.IsValid(actual.ContentRevision));
        Assert.AreEqual(expected.ContentRevision, actual.LocalHistory.ImportedThroughRevision);
        Assert.AreEqual(exported.SnapshotDigest, actual.LocalHistory.ImportedSnapshotDigest);
        Assert.AreEqual(receipt, actual.LocalHistory.LastRestore);
        Assert.AreEqual(receipt.IncarnationId, actual.LocalHistory.IncarnationId);
        Assert.AreEqual(actual.LocalHistory.IncarnationId, play.IncarnationId);
        return actual;
    }

    private static void AssertImportedSr6OperationsCannotReplay(FileWorkspaceStore store,
        LocalOwnerContextAccessor owner, CharacterWorkspaceId id, string directory)
    {
        var saved = store.Get(id).Value!;
        var state = saved.Document.AuxiliaryState;
        var archive = state.Sr6CreationFinalizationArchive!;
        var creation = new Sr6CreationFoundationService(store, owner);
        byte[] before = File.ReadAllBytes(ContinuationRecordPath(directory, id));
        Assert.IsTrue(saved.LocalHistory!.IsImportedRevision(archive.Receipt.ContentRevision));
        Assert.IsNull(creation.ConfirmFinalization(owner.Capture(), archive.Receipt.Command).Value);
        foreach (var decision in archive.OriginalState.Sr6CreationFoundationDecisions!)
        {
            Assert.IsTrue(saved.LocalHistory.IsImportedRevision(decision.CommittedContentRevision));
            Assert.IsNull(creation.Confirm(owner.Capture(), decision.Command).Value);
        }
        var play = new Sr6PlayService(store, owner);
        foreach (var receipt in state.Sr6PlayReceipts ?? [])
        {
            Assert.IsTrue(saved.LocalHistory.IsImportedRevision(receipt.CommittedRevision));
            var lookup = play.Lookup(owner.Capture(), receipt.Command);
            var apply = play.Apply(owner.Capture(), receipt.Command);
            Assert.AreEqual(Sr6PlayOutcome.IdempotencyConflict, lookup.Outcome, lookup.Error);
            Assert.AreEqual(Sr6PlayOutcome.IdempotencyConflict, apply.Outcome, apply.Error);
            Assert.IsNull(lookup.Receipt);
            Assert.IsNull(apply.Receipt);
        }
        var career = new Sr6CareerAttributeAdvancementService(store, owner);
        foreach (var receipt in state.Sr6CareerAttributeReceipts ?? [])
        {
            Assert.IsTrue(saved.LocalHistory.IsImportedRevision(receipt.CommittedRevision));
            var lookup = career.Lookup(owner.Capture(), receipt.Command);
            var advance = career.Advance(owner.Capture(), receipt.Command);
            Assert.AreEqual(Sr6CareerAttributeOutcome.IdempotencyConflict, lookup.Outcome, lookup.Error);
            Assert.AreEqual(Sr6CareerAttributeOutcome.IdempotencyConflict, advance.Outcome, advance.Error);
            Assert.IsNull(lookup.Receipt);
            Assert.IsNull(advance.Receipt);
        }
        CollectionAssert.AreEqual(before, File.ReadAllBytes(ContinuationRecordPath(directory, id)));
    }

    private static Sr6PlayCommand CommitContinuationCondition(FileWorkspaceStore store,
        LocalOwnerContextAccessor owner, CharacterWorkspaceId id, string directory)
    {
        var before = store.Get(id).Value!;
        var review = ContinuationPlayReview(store, owner, id);
        var command = PlayCommand(review, Sr6PlayAction.RecordCondition,
            review.Before with { Physical = review.Before.Physical - 1, Stun = 3 });
        var result = new Sr6PlayService(store, owner).Apply(owner.Capture(), command);
        Assert.AreEqual(Sr6PlayOutcome.Applied, result.Outcome, result.Error);
        Assert.IsNotNull(result.Receipt);
        var after = store.Get(id).Value!;
        Assert.AreEqual(before.ContentRevision + 1, after.ContentRevision);
        Assert.AreEqual(after.ContentRevision, after.SavedRevision);
        Assert.HasCount((before.Document.AuxiliaryState.Sr6PlayReceipts?.Count ?? 0) + 1,
            after.Document.AuxiliaryState.Sr6PlayReceipts!);
        byte[] bytes = File.ReadAllBytes(ContinuationRecordPath(directory, id));
        var replay = new Sr6PlayService(new FileWorkspaceStore(directory), owner).Apply(owner.Capture(), command);
        Assert.AreEqual(Sr6PlayOutcome.Replayed, replay.Outcome, replay.Error);
        Assert.AreEqual(JsonSerializer.Serialize(result.Receipt), JsonSerializer.Serialize(replay.Receipt));
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(ContinuationRecordPath(directory, id)));
        return command;
    }

    private static Sr6CareerAttributeCommand CommitContinuationAttribute(FileWorkspaceStore store,
        LocalOwnerContextAccessor owner, CharacterWorkspaceId id, string directory)
    {
        var before = store.Get(id).Value!;
        var service = new Sr6CareerAttributeAdvancementService(store, owner);
        var quote = service.Quote(owner.Capture(), id, "Body");
        Assert.AreEqual(Sr6CareerAttributeOutcome.Available, quote.Outcome, quote.Error);
        Assert.IsNotNull(quote.Quote);
        Assert.IsTrue(quote.Quote.CanAdvance, quote.Quote.Blocker);
        var command = new Sr6CareerAttributeCommand(quote.Quote, Guid.NewGuid(), new DateTime(2080, 1, 2), true);
        var result = service.Advance(owner.Capture(), command);
        Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, result.Outcome, result.Error);
        Assert.IsNotNull(result.Receipt);
        var after = store.Get(id).Value!;
        Assert.AreEqual(before.ContentRevision + 1, after.ContentRevision);
        Assert.AreEqual(after.ContentRevision, after.SavedRevision);
        Assert.HasCount((before.Document.AuxiliaryState.Sr6CareerAttributeReceipts?.Count ?? 0) + 1,
            after.Document.AuxiliaryState.Sr6CareerAttributeReceipts!);
        Assert.AreEqual(ReadContinuationKarma(before) - quote.Quote.KarmaCost, ReadContinuationKarma(after));
        byte[] bytes = File.ReadAllBytes(ContinuationRecordPath(directory, id));
        var replay = new Sr6CareerAttributeAdvancementService(new FileWorkspaceStore(directory), owner).Advance(owner.Capture(), command);
        Assert.AreEqual(Sr6CareerAttributeOutcome.Replayed, replay.Outcome, replay.Error);
        Assert.AreEqual(JsonSerializer.Serialize(result.Receipt), JsonSerializer.Serialize(replay.Receipt));
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(ContinuationRecordPath(directory, id)));
        return command;
    }

    private static void AssertLocalSr6OperationsReplay(FileWorkspaceStore cold, LocalOwnerContextAccessor owner,
        string directory, Sr6PlayCommand playCommand, Sr6CareerAttributeCommand attributeCommand)
    {
        byte[] before = File.ReadAllBytes(ContinuationRecordPath(directory, playCommand.Review.WorkspaceId));
        var play = new Sr6PlayService(cold, owner);
        var career = new Sr6CareerAttributeAdvancementService(cold, owner);
        Assert.AreEqual(Sr6PlayOutcome.Replayed, play.Lookup(owner.Capture(), playCommand).Outcome);
        Assert.AreEqual(Sr6PlayOutcome.Replayed, play.Apply(owner.Capture(), playCommand).Outcome);
        Assert.AreEqual(Sr6CareerAttributeOutcome.Replayed, career.Lookup(owner.Capture(), attributeCommand).Outcome);
        Assert.AreEqual(Sr6CareerAttributeOutcome.Replayed, career.Advance(owner.Capture(), attributeCommand).Outcome);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(ContinuationRecordPath(directory, playCommand.Review.WorkspaceId)));
    }

    private static void AssertSr6HistoryPrefix(WorkspaceStoredDocument prefix, WorkspaceStoredDocument extended)
    {
        var prior = prefix.Document.AuxiliaryState;
        var next = extended.Document.AuxiliaryState;
        Assert.AreEqual(JsonSerializer.Serialize(prior.Sr6CreationFinalizationArchive), JsonSerializer.Serialize(next.Sr6CreationFinalizationArchive));
        Assert.AreEqual(JsonSerializer.Serialize(prior.Sr6PlayReceipts),
            JsonSerializer.Serialize(next.Sr6PlayReceipts!.Take(prior.Sr6PlayReceipts!.Count).ToArray()));
        Assert.AreEqual(JsonSerializer.Serialize(prior.Sr6CareerAttributeReceipts),
            JsonSerializer.Serialize(next.Sr6CareerAttributeReceipts!.Take(prior.Sr6CareerAttributeReceipts!.Count).ToArray()));
    }

    private static Sr6PlayReview ContinuationPlayReview(FileWorkspaceStore store, LocalOwnerContextAccessor owner,
        CharacterWorkspaceId id)
    {
        var result = new Sr6PlayService(store, owner).Review(owner.Capture(), id);
        Assert.AreEqual(Sr6PlayOutcome.Available, result.Outcome, result.Error);
        Assert.IsNotNull(result.Review);
        return result.Review;
    }

    private static int ReadContinuationKarma(WorkspaceStoredDocument saved)
        => (int)XDocument.Parse(saved.Document.Content).Root!.Element("karma")!;

    private static string ContinuationRecordPath(string directory, CharacterWorkspaceId id)
        => Path.Combine(directory, "workspaces", id.Value + ".json");
}
