using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class WorkspaceAtomicCheckpointStoreTests
{
    [TestMethod]
    public void File_store_atomically_replaces_and_checkpoints_the_new_revision()
    {
        string stateDirectory = CreateTempStateDirectory();
        try
        {
            FileWorkspaceStore store = new(stateDirectory);
            WorkspaceStoreEntry created = Create(store, Document("created"));

            WorkspaceStoreMutationResult committed = store.ReplaceWorkspaceDocumentAndCheckpoint(
                created.Id,
                expectedContentRevision: 1,
                Document("checkpointed replacement"));

            AssertMutation(committed, 2, 2);
            AssertRead(store.Get(created.Id), 2, 2, "checkpointed replacement");
        }
        finally
        {
            Directory.Delete(stateDirectory, recursive: true);
        }
    }

    [TestMethod]
    [DataRow("unchanged")]
    [DataRow("implant")]
    [DataRow("spirit")]
    [DataRow("sprite")]
    [DataRow("focus")]
    [DataRow("martial")]
    [DataRow("gear-equipment")]
    [DataRow("sustained")]
    [DataRow("gear-sale")]
    [DataRow("specialization")]
    public void File_store_preserves_career_ledgers_in_same_write_checkpoints_and_enforces_restore_boundaries(string ledger)
    {
        string stateDirectory = CreateTempStateDirectory();
        try
        {
            string coreRoot = FindCoreRoot();
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(coreRoot, coreRoot, null));
            var queries = new XmlCharacterFileQueries(new CharacterFileService());
            FileWorkspaceStore source = new(Path.Combine(stateDirectory, "source"));
            var sourceDocument = new WorkspaceDocument("""
                <character><name>Receipt checkpoint</name><metatype>Human</metatype>
                <buildmethod>Priority</buildmethod><createdversion>5.225.0</createdversion><appversion>5.225.0</appversion>
                <settings>223a11ff-80e0-428b-89a9-6ef1c243b8b6</settings><created>True</created>
                <karma>130</karma><nuyen>1000</nuyen><streetcred>1</streetcred><notoriety>2</notoriety>
                <publicawareness>1</publicawareness><burntstreetcred>0</burntstreetcred>
                <expenses/><improvements/><contacts/></character>
                """, "sr5");
            var created = Create(source, sourceDocument);
            AssertMutation(source.ReplaceWorkspaceDocumentAndCheckpoint(created.Id, 1, sourceDocument), 2, 2);
            FileWorkspaceStore store = new(stateDirectory);
            LocalOwnerContextAccessor owner = new();
            var service = new WorkspaceContinuationRestoreService(store, owner, resolver, queries,
                new XmlLifeModulesCatalogService(Path.Combine(coreRoot, "Chummer", "data", "lifemodules.xml")),
                MaximumContinuationBytes);
            var exported = source.ReadContinuation(created.Id);
            Assert.IsTrue(exported.Success, exported.Error);
            var original = exported.Value!.Workspace.Document;
            var histories = original.AuxiliaryState with
            {
                CharacterCareerImplantCommerceReceipts = [],
                CharacterCareerSpiritFetteringReceipts = [],
                CharacterCareerFreeSpriteConversionReceipts = [],
                CharacterCareerFocusBondingReceipts = [],
                CharacterCareerMartialAcquisitionReceipts = [],
                CharacterCareerGearEquipmentReceipts = [],
                CharacterSustainedSpellReceipts = [ImportedSustainedReceipt(created.Id, original)],
                CharacterCareerGearSaleReceipts = [],
                CharacterCareerSpecializationReceipts = []
            };
            var initial = exported.Value with
            {
                Workspace = exported.Value.Workspace with
                {
                    Document = original with { State = original.State with { AuxiliaryState = histories } }
                }
            };
            Assert.IsTrue(CharacterSustainedSpellTransaction.IsValidLedger(created.Id, 2,
                histories.CharacterSustainedSpellReceipts));
            // A real new-target restore admits these histories as imported, never replayable authority.
            using (var import = service.Review(owner.Capture(), EncodeContinuation(initial)))
            {
                Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, import.Result.Outcome,
                    JsonSerializer.Serialize(import.Result));
                var imported = service.Confirm(import, explicitlyConfirmed: true);
                Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, imported.Outcome,
                    JsonSerializer.Serialize(imported));
            }

            var current = store.Get(created.Id);
            Assert.IsTrue(current.Success, current.Error);
            var saved = current.Value!;
            long dirtyRevision = saved.ContentRevision + 1;
            AssertMutation(store.ReplaceWorkspaceDocument(saved.Id, saved.ContentRevision, saved.Document),
                dirtyRevision, saved.SavedRevision);
            // SavedRevision lags here, so this checkpoint must actually write the record.
            AssertMutation(store.SaveCheckpoint(saved.Id, dirtyRevision), dirtyRevision, dirtyRevision);
            long checkpointRevision = dirtyRevision + 1;
            AssertMutation(store.ReplaceWorkspaceDocumentAndCheckpoint(saved.Id, dirtyRevision, saved.Document),
                checkpointRevision, checkpointRevision);

            var checkpoint = new FileWorkspaceStore(stateDirectory).ReadContinuation(saved.Id);
            Assert.IsTrue(checkpoint.Success, checkpoint.Error);
            Assert.AreEqual(JsonSerializer.Serialize(histories),
                JsonSerializer.Serialize(checkpoint.Value!.Workspace.Document.AuxiliaryState));
            var amended = ledger switch
            {
                "unchanged" => histories,
                "implant" => histories with { CharacterCareerImplantCommerceReceipts = null },
                "spirit" => histories with { CharacterCareerSpiritFetteringReceipts = null },
                "sprite" => histories with { CharacterCareerFreeSpriteConversionReceipts = null },
                "focus" => histories with { CharacterCareerFocusBondingReceipts = null },
                "martial" => histories with { CharacterCareerMartialAcquisitionReceipts = null },
                "gear-equipment" => histories with { CharacterCareerGearEquipmentReceipts = null },
                "sustained" => histories with { CharacterSustainedSpellReceipts = null },
                "gear-sale" => histories with { CharacterCareerGearSaleReceipts = null },
                "specialization" => histories with { CharacterCareerSpecializationReceipts = null },
                _ => throw new ArgumentOutOfRangeException(nameof(ledger))
            };
            var candidate = checkpoint.Value with
            {
                Workspace = checkpoint.Value.Workspace with
                {
                    ContentRevision = checkpointRevision + 1,
                    SavedRevision = checkpointRevision + 1,
                    Document = saved.Document with { State = saved.Document.State with { AuxiliaryState = amended } }
                }
            };
            string path = GetTargetPath(stateDirectory, saved.Id);
            byte[] before = File.ReadAllBytes(path);
            DateTime beforeLastWriteUtc = File.GetLastWriteTimeUtc(path);
            if (ledger != "unchanged")
            {
                var changedDocument = candidate.Workspace.Document;
                void AssertLedgerConflict(WorkspaceStoreMutationResult rejected)
                {
                    Assert.AreEqual(WorkspaceOperationOutcome.Conflict, rejected.Outcome, ledger);
                    Assert.AreEqual(checkpointRevision, rejected.Entry?.ContentRevision);
                    Assert.AreEqual(checkpointRevision, rejected.Entry?.SavedRevision);
                    Assert.AreEqual("Workspace auxiliary state does not match the expected authoritative state.", rejected.Error);
                }
                AssertLedgerConflict(store.ReplaceWorkspaceDocument(saved.Id, checkpointRevision, changedDocument));
                AssertLedgerConflict(store.ReplaceWorkspaceDocumentAndCheckpoint(saved.Id, checkpointRevision, changedDocument));
                CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
                Assert.AreEqual(beforeLastWriteUtc, File.GetLastWriteTimeUtc(path));
            }
            // These four ledgers permit an imported history replacement only when restore
            // creates a new incarnation. The preceding five retain their stricter guard.
            bool restoreAllowed = ledger is "unchanged" or "gear-equipment" or "sustained" or "gear-sale" or "specialization";
            using var review = service.Review(owner.Capture(), EncodeContinuation(candidate));
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome,
                JsonSerializer.Serialize(review.Result));
            var result = service.Confirm(review, explicitlyConfirmed: true);
            Assert.AreEqual(restoreAllowed ? WorkspaceContinuationRestoreOutcome.Applied
                : WorkspaceContinuationRestoreOutcome.Unavailable, result.Outcome, JsonSerializer.Serialize(result));
            if (!restoreAllowed)
            {
                Assert.IsNull(result.Receipt);
                CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
                Assert.AreEqual(beforeLastWriteUtc, File.GetLastWriteTimeUtc(path));
            }
            var reopened = new FileWorkspaceStore(stateDirectory).ReadContinuation(saved.Id);
            Assert.IsTrue(reopened.Success, reopened.Error);
            Assert.AreEqual(restoreAllowed ? checkpointRevision + 1 : checkpointRevision,
                reopened.Value!.Workspace.ContentRevision);
            Assert.AreEqual(reopened.Value.Workspace.ContentRevision, reopened.Value.Workspace.SavedRevision);
            Assert.AreEqual(JsonSerializer.Serialize(restoreAllowed ? amended : histories),
                JsonSerializer.Serialize(reopened.Value.Workspace.Document.AuxiliaryState));
        }
        finally
        {
            Directory.Delete(stateDirectory, recursive: true);
        }
    }

    [TestMethod]
    [DataRow(".gear-equipped-outcomes.v1.json", false)]
    [DataRow(".gear-equipped-outcomes.v1.json", true)]
    [DataRow(".gear-sale-outcomes.v1.json", false)]
    [DataRow(".gear-sale-outcomes.v1.json", true)]
    [DataRow(".specialization-outcomes.v1.json", false)]
    [DataRow(".specialization-outcomes.v1.json", true)]
    public void File_store_checkpoint_rechecks_independent_career_archives_without_receipts(string suffix, bool checkpointOnly)
    {
        string stateDirectory = CreateTempStateDirectory();
        try
        {
            RecordingFaultInjector recorder = new();
            FileWorkspaceStore store = new(stateDirectory, recorder);
            var created = Create(store, Document("original"));
            // Prime the same store with absent sidecars and a dirty, receipt-free record.
            AssertMutation(store.ReplaceWorkspaceDocument(created.Id, 1, Document("dirty")), 2, 0);
            string path = GetTargetPath(stateDirectory, created.Id);
            string archivePath = path + suffix;
            File.WriteAllText(archivePath, "{");
            byte[] archiveBefore = File.ReadAllBytes(archivePath);
            byte[] before = File.ReadAllBytes(path);
            DateTime beforeLastWriteUtc = File.GetLastWriteTimeUtc(path);
            int stageCallsBefore = recorder.StageCallCount;

            var result = checkpointOnly
                ? store.SaveCheckpoint(created.Id, 2)
                : store.ReplaceWorkspaceDocumentAndCheckpoint(created.Id, 2, Document("rejected"));

            Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, result.Outcome);
            Assert.AreEqual(stageCallsBefore, recorder.StageCallCount);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
            Assert.AreEqual(beforeLastWriteUtc, File.GetLastWriteTimeUtc(path));
            CollectionAssert.AreEqual(archiveBefore, File.ReadAllBytes(archivePath));
            AssertRead(new FileWorkspaceStore(stateDirectory).Get(created.Id), 2, 0, "dirty");
            Assert.IsFalse(Directory.EnumerateFiles(Path.GetDirectoryName(path)!,
                $"{Path.GetFileName(path)}.tmp.*").Any());
        }
        finally
        {
            Directory.Delete(stateDirectory, recursive: true);
        }
    }

    [TestMethod]
    public void File_store_stale_atomic_replace_and_checkpoint_performs_no_write()
    {
        string stateDirectory = CreateTempStateDirectory();
        try
        {
            FileWorkspaceStore store = new(stateDirectory);
            WorkspaceStoreEntry created = Create(store, Document("created"));
            AssertMutation(
                store.ReplaceWorkspaceDocument(created.Id, 1, Document("winner")),
                2,
                0);
            string targetPath = GetTargetPath(stateDirectory, created.Id);
            byte[] before = File.ReadAllBytes(targetPath);
            DateTime beforeLastWriteUtc = File.GetLastWriteTimeUtc(targetPath);
            RecordingFaultInjector recorder = new();
            FileWorkspaceStore staleStore = new(stateDirectory, recorder);

            WorkspaceStoreMutationResult stale = staleStore.ReplaceWorkspaceDocumentAndCheckpoint(
                created.Id,
                expectedContentRevision: 1,
                Document("stale"));

            Assert.AreEqual(WorkspaceOperationOutcome.Conflict, stale.Outcome);
            Assert.AreEqual(0, recorder.StageCallCount);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(targetPath));
            Assert.AreEqual(beforeLastWriteUtc, File.GetLastWriteTimeUtc(targetPath));
            AssertRead(store.Get(created.Id), 2, 0, "winner");
        }
        finally
        {
            Directory.Delete(stateDirectory, recursive: true);
        }
    }

    [TestMethod]
    public void File_store_atomic_replace_and_checkpoint_write_fault_rolls_back()
    {
        string stateDirectory = CreateTempStateDirectory();
        try
        {
            FileWorkspaceStore normalStore = new(stateDirectory);
            WorkspaceStoreEntry created = Create(normalStore, Document("original"));
            string targetPath = GetTargetPath(stateDirectory, created.Id);
            byte[] before = File.ReadAllBytes(targetPath);
            FileWorkspaceStore failingStore = new(
                stateDirectory,
                new ThrowingIOExceptionFaultInjector(
                    FileWorkspaceStoreFaultStage.AfterTempFileFlushed));

            WorkspaceStoreMutationResult failed = failingStore.ReplaceWorkspaceDocumentAndCheckpoint(
                created.Id,
                expectedContentRevision: 1,
                Document("rejected replacement"));

            Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, failed.Outcome);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(targetPath));
            AssertRead(new FileWorkspaceStore(stateDirectory).Get(created.Id), 1, 0, "original");
            Assert.IsFalse(Directory.EnumerateFiles(
                Path.GetDirectoryName(targetPath)!,
                $"{Path.GetFileName(targetPath)}.tmp.*").Any());
        }
        finally
        {
            Directory.Delete(stateDirectory, recursive: true);
        }
    }

    [TestMethod]
    public void File_store_reopen_preserves_atomic_replacement_document_and_equal_revisions()
    {
        string stateDirectory = CreateTempStateDirectory();
        try
        {
            FileWorkspaceStore firstStore = new(stateDirectory);
            WorkspaceStoreEntry created = Create(firstStore, Document("created"));
            WorkspaceDocument replacement = Document("reopen equality");

            AssertMutation(
                firstStore.ReplaceWorkspaceDocumentAndCheckpoint(
                    created.Id,
                    expectedContentRevision: 1,
                    replacement),
                2,
                2);

            WorkspaceStoreReadResult reopened = new FileWorkspaceStore(stateDirectory).Get(created.Id);
            Assert.IsTrue(reopened.Success, reopened.Error);
            Assert.AreEqual(replacement, reopened.Value?.Document);
            Assert.AreEqual(2L, reopened.Value?.ContentRevision);
            Assert.AreEqual(reopened.Value?.ContentRevision, reopened.Value?.SavedRevision);
        }
        finally
        {
            Directory.Delete(stateDirectory, recursive: true);
        }
    }

    [TestMethod]
    public void Workspace_store_default_atomic_replace_and_checkpoint_fails_closed()
    {
        IWorkspaceStore store = new DefaultAtomicCheckpointWorkspaceStore();

        WorkspaceStoreMutationResult result = store.ReplaceWorkspaceDocumentAndCheckpoint(
            new CharacterWorkspaceId("unsupported"),
            expectedContentRevision: 1,
            Document("must not commit"));

        Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, result.Outcome);
        Assert.IsFalse(result.Success);
    }

    private static WorkspaceStoreEntry Create(IWorkspaceStore store, WorkspaceDocument document)
    {
        WorkspaceStoreMutationResult result = store.CreateWorkspaceDocument(document);
        Assert.IsTrue(result.Success, result.Error);
        Assert.IsNotNull(result.Entry);
        return result.Entry.Value;
    }

    private static void AssertMutation(
        WorkspaceStoreMutationResult result,
        long contentRevision,
        long savedRevision)
    {
        Assert.IsTrue(result.Success, result.Error);
        Assert.AreEqual(contentRevision, result.Entry?.ContentRevision);
        Assert.AreEqual(savedRevision, result.Entry?.SavedRevision);
    }

    private static void AssertRead(
        WorkspaceStoreReadResult result,
        long contentRevision,
        long savedRevision,
        string expectedContent)
    {
        Assert.IsTrue(result.Success, result.Error);
        Assert.AreEqual(contentRevision, result.Value?.ContentRevision);
        Assert.AreEqual(savedRevision, result.Value?.SavedRevision);
        StringAssert.Contains(result.Value?.Document.Content ?? string.Empty, expectedContent);
    }

    private static WorkspaceDocument Document(string name)
    {
        return new WorkspaceDocument(
            $"<character><name>{name}</name></character>",
            RulesetId: "sr5");
    }

    private static CharacterSustainedSpellReceipt ImportedSustainedReceipt(CharacterWorkspaceId id, WorkspaceDocument document)
    {
        string digest = new('a', 64);
        var preparation = new CharacterSustainedSpellPreparationBinding(OwnerScope.LocalSingleUser.NormalizedValue,
            true, id, 1, 1, digest, digest, digest);
        var binding = new CharacterSustainedSpellBinding(preparation, digest,
            Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), "imported-owner-authority", 0);
        Guid spellId = Guid.NewGuid();
        var review = new CharacterSustainedSpellPreparationReview(preparation, new(spellId, 3, 1),
            new("Spell", spellId, 0), "Imported sustained spell", 0, -2, "before", "after");
        var command = new CharacterSustainedSpellCommand(Guid.NewGuid(), binding, review, ExplicitlyConfirmed: true);
        var receipt = new CharacterSustainedSpellReceipt(command, CharacterSustainedSpellTransaction.CommandDigest(command),
            2, CharacterCareerGearEquipmentTransaction.Hash(document.Content), "");
        return receipt with { ReceiptDigest = CharacterSustainedSpellTransaction.ReceiptDigest(receipt) };
    }

    private const int MaximumContinuationBytes = 16 * 1024 * 1024;

    private static byte[] EncodeContinuation(WorkspaceContinuationSnapshot snapshot)
        => WorkspaceContinuationCodec.Encode(new(snapshot, WorkspaceContinuationSnapshotDigest.Compute(snapshot)),
            MaximumContinuationBytes);

    private static string FindCoreRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Chummer", "data", "settings.xml")))
                return directory.FullName;
        }
        throw new DirectoryNotFoundException("Exact Core content tree is unavailable.");
    }

    private static string CreateTempStateDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "chummer-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static string GetTargetPath(string stateDirectory, CharacterWorkspaceId id)
    {
        return Path.Combine(stateDirectory, "workspaces", $"{id.Value}.json");
    }

    private sealed class RecordingFaultInjector : IFileWorkspaceStoreFaultInjector
    {
        public int StageCallCount { get; private set; }

        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            StageCallCount++;
        }
    }

    private sealed class ThrowingIOExceptionFaultInjector : IFileWorkspaceStoreFaultInjector
    {
        private readonly FileWorkspaceStoreFaultStage _stage;

        public ThrowingIOExceptionFaultInjector(FileWorkspaceStoreFaultStage stage)
        {
            _stage = stage;
        }

        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            if (stage == _stage)
            {
                throw new IOException("Injected workspace write failure.");
            }
        }
    }

    private sealed class DefaultAtomicCheckpointWorkspaceStore : IWorkspaceStore
    {
        private static WorkspaceStoreMutationResult UnsupportedMutation()
            => new(WorkspaceOperationOutcome.Unavailable);

        public WorkspaceStoreMutationResult CreateWorkspaceDocument(WorkspaceDocument document)
            => UnsupportedMutation();

        public WorkspaceStoreMutationResult CreateWorkspaceDocument(
            OwnerScope owner,
            WorkspaceDocument document)
            => UnsupportedMutation();

        public IReadOnlyList<WorkspaceStoreEntry> List() => [];

        public IReadOnlyList<WorkspaceStoreEntry> List(OwnerScope owner) => [];

        public WorkspaceStoreReadResult Get(CharacterWorkspaceId id)
            => new(WorkspaceOperationOutcome.Unavailable);

        public WorkspaceStoreReadResult Get(OwnerScope owner, CharacterWorkspaceId id)
            => new(WorkspaceOperationOutcome.Unavailable);

        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(
            CharacterWorkspaceId id,
            long expectedContentRevision,
            WorkspaceDocument document)
            => UnsupportedMutation();

        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(
            OwnerScope owner,
            CharacterWorkspaceId id,
            long expectedContentRevision,
            WorkspaceDocument document)
            => UnsupportedMutation();

        public WorkspaceStoreMutationResult SaveCheckpoint(
            CharacterWorkspaceId id,
            long expectedContentRevision)
            => UnsupportedMutation();

        public WorkspaceStoreMutationResult SaveCheckpoint(
            OwnerScope owner,
            CharacterWorkspaceId id,
            long expectedContentRevision)
            => UnsupportedMutation();

        public WorkspaceStoreMutationResult Delete(
            CharacterWorkspaceId id,
            long expectedContentRevision)
            => UnsupportedMutation();

        public WorkspaceStoreMutationResult Delete(
            OwnerScope owner,
            CharacterWorkspaceId id,
            long expectedContentRevision)
            => UnsupportedMutation();
    }
}
