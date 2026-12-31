using System.Text.Json.Nodes;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

// Reuses the real bootstrap/finalization fixture and typed SR6 commands.
public sealed partial class Sr6CareerAttributeAdvancementTests
{
    private const int ContinuationWriterMaximumBytes = 16 * 1024 * 1024;

    [TestMethod]
    [DataRow("payload", false)]
    [DataRow("owner", false)]
    [DataRow("revision", false)]
    [DataRow("incarnation", false)]
    [DataRow("import-boundary", false)]
    [DataRow("restore-receipt", false)]
    [DataRow("timestamp", false)]
    [DataRow("import-boundary", true)]
    [DataRow("timestamp", true)]
    public void Sr6_restore_rejects_staged_snapshot_or_private_provenance_changes(string change, bool existingTarget)
    {
        using var source = new Fixture(3);
        using var target = new ContinuationWriterTarget();
        if (existingTarget)
        {
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied,
                RestoreForWriter(target, ExportForWriter(source.Store, source.Owner, source.Id)).Outcome);
            Assert.AreEqual(1, target.Fault.WorkspacePublications);
        }
        var play = PlayReview(source);
        ApplyPlay(source, PlayCommand(play, Sr6PlayAction.RecordCondition, play.Before with { Physical = 1 }));
        Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, source.Advance(source.Command(source.Quote())).Outcome);
        byte[] sourceBefore = File.ReadAllBytes(source.RecordPath);
        var exported = ExportForWriter(source.Store, source.Owner, source.Id);
        byte[]? targetBefore = existingTarget ? File.ReadAllBytes(target.RecordPath(source.Id)) : null;
        int publications = target.Fault.WorkspacePublications;
        target.Fault.BeforePublication = (_, stagedPath) =>
        {
            DateTime timestamp = File.GetLastWriteTimeUtc(stagedPath);
            if (change == "timestamp")
            {
                File.SetLastWriteTimeUtc(stagedPath, timestamp.AddMinutes(1));
                return;
            }
            var record = JsonNode.Parse(File.ReadAllText(stagedPath))!.AsObject();
            switch (change)
            {
                case "payload":
                    record["Envelope"]!["Payload"] = record["Envelope"]!["Payload"]!.GetValue<string>() + " ";
                    break;
                case "owner":
                    record["AuxiliaryState"]!["Sr6PlayReceipts"]![0]!["Command"]!["Review"]!["OwnerId"] = "different-owner";
                    break;
                case "revision":
                    record["ContentRevision"] = record["ContentRevision"]!.GetValue<long>() + 1;
                    record["SavedRevision"] = record["ContentRevision"]!.GetValue<long>();
                    break;
                case "incarnation":
                    record["LocalHistory"]!["IncarnationId"] = Guid.NewGuid().ToString("N");
                    break;
                case "import-boundary":
                    record["LocalHistory"]!["ImportedThroughRevision"] = 0;
                    record["LocalHistory"]!["ImportedSnapshotDigest"] = null;
                    record["LocalHistory"]!["LastRestore"] = null;
                    break;
                case "restore-receipt":
                    record["LocalHistory"]!["LastRestore"]!["SourceDigest"] = new string('a', 64);
                    break;
            }
            File.WriteAllText(stagedPath, record.ToJsonString());
            File.SetLastWriteTimeUtc(stagedPath, timestamp);
        };

        var result = RestoreForWriter(target, exported);

        Assert.IsTrue(target.Fault.Modified, "The test must reach durable staging.");
        Assert.AreEqual(publications, target.Fault.WorkspacePublications);
        Assert.AreNotEqual(WorkspaceContinuationRestoreOutcome.Applied, result.Outcome);
        if (targetBefore is null)
            Assert.IsFalse(File.Exists(target.RecordPath(source.Id)));
        else
            CollectionAssert.AreEqual(targetBefore, File.ReadAllBytes(target.RecordPath(source.Id)));
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available,
            target.Store.InspectRestoreTarget(source.Owner.Capture().Owner, source.Id).Outcome);
        CollectionAssert.AreEqual(sourceBefore, File.ReadAllBytes(source.RecordPath));
    }

    [TestMethod]
    [DataRow("play")]
    [DataRow("career")]
    [DataRow("interleaved-prefix")]
    public void Sr6_restore_rejects_branch_replacement_and_actions_inserted_before_destination_revision(string branch)
    {
        using var source = new Fixture(3);
        using var target = new ContinuationWriterTarget();
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied,
            RestoreForWriter(target, ExportForWriter(source.Store, source.Owner, source.Id)).Outcome);

        if (branch == "career")
        {
            Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, source.Advance(source.Command(source.Quote())).Outcome);
            var service = new Sr6CareerAttributeAdvancementService(target.Store, target.Owner);
            var quote = service.Quote(target.Owner.Capture(), source.Id, "Body").Quote;
            Assert.IsNotNull(quote);
            Assert.AreEqual(Sr6CareerAttributeOutcome.Applied,
                service.Advance(target.Owner.Capture(), source.Command(quote)).Outcome);
        }
        else
        {
            var review = PlayReview(source);
            ApplyPlay(source, PlayCommand(review, Sr6PlayAction.RecordCondition, review.Before with { Physical = 1 }));
            if (branch == "play")
            {
                var service = new Sr6PlayService(target.Store, target.Owner);
                var targetReview = service.Review(target.Owner.Capture(), source.Id).Review;
                Assert.IsNotNull(targetReview);
                Assert.AreEqual(Sr6PlayOutcome.Applied, service.Apply(target.Owner.Capture(),
                    PlayCommand(targetReview, Sr6PlayAction.RecordCondition, targetReview.Before with { Physical = 2 })).Outcome);
            }
            else
            {
                // Reserve the same revision locally without adding a receipt.
                // The returning branch must not backfill a Play action there.
                var saved = target.Store.Get(source.Id).Value!;
                var xml = XDocument.Parse(saved.Document.Content);
                xml.Root!.Element("name")!.Value = "Destination revision";
                Assert.IsTrue(target.Store.ReplaceWorkspaceDocumentAndCheckpoint(source.Id, saved.ContentRevision,
                    saved.Document with { State = saved.Document.State with { Payload = xml.ToString(SaveOptions.DisableFormatting) } }).Success);
            }
        }
        if (branch == "career")
        {
            var review = PlayReview(source);
            ApplyPlay(source, PlayCommand(review, Sr6PlayAction.RecordCondition, review.Before with { Physical = 1 }));
        }
        else
            Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, source.Advance(source.Command(source.Quote())).Outcome);

        var exported = ExportForWriter(source.Store, source.Owner, source.Id);
        var serviceForRestore = WriterRestoreService(target);
        using var admittedReview = serviceForRestore.Review(target.Owner.Capture(),
            WorkspaceContinuationCodec.Encode(exported, ContinuationWriterMaximumBytes));
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, admittedReview.Result.Outcome,
            string.Join(",", admittedReview.Result.Blockers ?? []));
        byte[] before = File.ReadAllBytes(target.RecordPath(source.Id));
        DateTime beforeTime = File.GetLastWriteTimeUtc(target.RecordPath(source.Id));
        int publications = target.Fault.WorkspacePublications;

        var result = serviceForRestore.Confirm(admittedReview, explicitlyConfirmed: true);

        Assert.AreNotEqual(WorkspaceContinuationRestoreOutcome.Applied, result.Outcome);
        Assert.AreEqual(publications, target.Fault.WorkspacePublications);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(target.RecordPath(source.Id)));
        Assert.AreEqual(beforeTime, File.GetLastWriteTimeUtc(target.RecordPath(source.Id)));
    }

    [TestMethod]
    public void Sr6_imported_play_history_cannot_be_published_through_generic_save()
    {
        using var source = new Fixture(3);
        using var target = new ContinuationWriterTarget();
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied,
            RestoreForWriter(target, ExportForWriter(source.Store, source.Owner, source.Id)).Outcome);
        var play = PlayReview(source);
        var command = PlayCommand(play, Sr6PlayAction.RecordCondition, play.Before with { Physical = 1 });
        ApplyPlay(source, command);
        var saved = target.Store.Get(source.Id).Value!;
        byte[] before = File.ReadAllBytes(target.RecordPath(source.Id));

        var result = target.Store.ReplaceWorkspaceDocumentAndCheckpoint(source.Id,
            saved.ContentRevision, source.Read().Document);

        Assert.IsFalse(result.Success);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(target.RecordPath(source.Id)));
        Assert.IsNull(target.Store.Get(source.Id).Value!.Document.AuxiliaryState.Sr6PlayReceipts);
    }

    private static WorkspaceContinuationExport ExportForWriter(FileWorkspaceStore store,
        LocalOwnerContextAccessor owner, CharacterWorkspaceId id)
    {
        var result = new WorkspaceContinuationExportService(store, owner).Export(owner.Capture(), id);
        Assert.IsTrue(result.Success, result.Error);
        Assert.IsNotNull(result.Value);
        return result.Value;
    }

    private static WorkspaceContinuationRestoreService WriterRestoreService(ContinuationWriterTarget target) =>
        new(target.Store, target.Owner, new RejectSr5(), new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlLifeModulesCatalogService(Path.Combine(target.Directory, "unused-sr5-lifemodules.xml")),
            ContinuationWriterMaximumBytes, sr6Validator: new Sr6WorkspaceContinuationValidator());

    private static WorkspaceContinuationRestoreResult RestoreForWriter(ContinuationWriterTarget target,
        WorkspaceContinuationExport exported)
    {
        var service = WriterRestoreService(target);
        using var review = service.Review(target.Owner.Capture(),
            WorkspaceContinuationCodec.Encode(exported, ContinuationWriterMaximumBytes));
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome,
            string.Join(",", review.Result.Blockers ?? []));
        return service.Confirm(review, explicitlyConfirmed: true);
    }

    private sealed class ContinuationWriterTarget : IDisposable
    {
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), "sr6-continuation-writer-" + Guid.NewGuid().ToString("N"));
        public ContinuationWriterFault Fault { get; } = new();
        public LocalOwnerContextAccessor Owner { get; } = new();
        public FileWorkspaceStore Store { get; }
        public ContinuationWriterTarget() => Store = new(Directory, Fault);
        public string RecordPath(CharacterWorkspaceId id) => Path.Combine(Directory, "workspaces", id.Value + ".json");
        public void Dispose() { if (System.IO.Directory.Exists(Directory)) System.IO.Directory.Delete(Directory, true); }
    }

    private sealed class ContinuationWriterFault : IFileWorkspaceStoreFaultInjector
    {
        public Action<string, string>? BeforePublication { get; set; }
        public bool Modified { get; private set; }
        public int WorkspacePublications { get; private set; }
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            if (!targetPath.EndsWith(".json", StringComparison.Ordinal)) return;
            if (stage == FileWorkspaceStoreFaultStage.AfterTargetReplaced) WorkspacePublications++;
            if (stage == FileWorkspaceStoreFaultStage.AfterTempFileFlushed && !Modified && BeforePublication is { } change)
            {
                Modified = true;
                change(targetPath, tempPath);
            }
        }
    }
}
