#nullable enable annotations

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public partial class WorkspaceServiceTests
{
    private const string PreservationHeroLabJson = """
        {"metadata":{"gameCode":"SR6","gameName":"Shadowrun Sixth World",
          "hloVersion":"6.5.0","exportVersion":"2026.07"},
         "actors":{"actor_1":{"name":"Preserved HLO Runner","gameValues":{
          "alias":"Source Keeper","metatype":"Human","buildMethod":"Priority",
          "karma":"12","nuyen":"3400"},"items":{}}}}
        """;

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Replace_rejects_invalid_completed_sr5_without_changing_stored_observation(bool disk, bool scoped)
    {
        WithPreservationStore(disk, (store, reopen) =>
        {
            OwnerScope owner = PreservationOwner(scoped);
            WorkspaceService service = CreatePortableRoundTripService(store);
            WorkspaceImportResult imported = service.Import(owner, new(PortableRoundTripXml("sr5"), "sr5"));
            Assert.IsTrue(service.Save(owner, imported.Id, imported.ContentRevision).Success);
            Assert.IsTrue(service.UpdateMetadata(owner, imported.Id, imported.ContentRevision,
                new("Unsaved name", "Unsaved alias", "Keep notes")
                { GameNotes = "Keep game notes", GroupNotes = "Keep group notes" }).Success);
            WorkspaceStoredDocument before = ReadPreservedWorkspace(store, owner, imported.Id);
            Assert.AreEqual(2L, before.ContentRevision);
            Assert.AreEqual(1L, before.SavedRevision);
            if (disk) Assert.IsNotNull(before.LocalHistory);

            foreach (string payload in new[]
            {
                before.Document.Content.Replace("<metatype>Human</metatype>", "", StringComparison.Ordinal),
                "<character>"
            })
            {
                WorkspaceDocument invalid = before.Document with
                { State = before.Document.State with { Payload = payload } };
                var result = service.ReplaceWorkspaceDocument(owner, imported.Id, before.ContentRevision, invalid);

                Assert.IsFalse(result.Success);
                Assert.AreEqual(WorkspaceOperationOutcome.Corrupt, result.OperationOutcome);
                AssertPreservedWorkspace(before, ReadPreservedWorkspace(store, owner, imported.Id));
                AssertPreservedWorkspace(before, ReadPreservedWorkspace(reopen(), owner, imported.Id));
            }
        });
    }

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Metadata_rejects_invalid_result_without_changing_stored_observation(bool disk, bool scoped)
    {
        WithPreservationStore(disk, (store, reopen) =>
        {
            OwnerScope owner = PreservationOwner(scoped);
            WorkspaceService service = CreatePortableRoundTripService(store);
            WorkspaceImportResult imported = service.Import(owner, new(PortableRoundTripXml("sr5"), "sr5"));
            Assert.IsTrue(service.Save(owner, imported.Id, imported.ContentRevision).Success);
            WorkspaceStoredDocument before = ReadPreservedWorkspace(store, owner, imported.Id);

            var result = service.UpdateMetadata(owner, imported.Id, before.ContentRevision,
                new("", "", "Must not be written"));

            Assert.IsFalse(result.Success);
            Assert.AreEqual(WorkspaceOperationOutcome.Corrupt, result.OperationOutcome);
            AssertPreservedWorkspace(before, ReadPreservedWorkspace(store, owner, imported.Id));
            AssertPreservedWorkspace(before, ReadPreservedWorkspace(reopen(), owner, imported.Id));
        });
    }

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Invalid_candidates_preserve_owner_and_revision_failure_precedence(bool disk, bool scoped)
    {
        WithPreservationStore(disk, (store, reopen) =>
        {
            OwnerScope owner = PreservationOwner(scoped);
            WorkspaceService service = CreatePortableRoundTripService(store);
            WorkspaceImportResult imported = service.Import(owner, new(PortableRoundTripXml("sr5"), "sr5"));
            Assert.IsTrue(service.UpdateMetadata(owner, imported.Id, imported.ContentRevision,
                new("Current name", "Current alias", "Current notes")).Success);
            WorkspaceStoredDocument before = ReadPreservedWorkspace(store, owner, imported.Id);
            WorkspaceDocument invalid = before.Document with
            { State = before.Document.State with { Payload = "<character>" } };
            OwnerScope otherOwner = new("other-preservation-owner@example.com");

            Assert.AreEqual(WorkspaceOperationOutcome.Conflict,
                service.ReplaceWorkspaceDocument(owner, imported.Id, imported.ContentRevision, invalid).OperationOutcome);
            Assert.AreEqual(WorkspaceOperationOutcome.Conflict,
                service.UpdateMetadata(owner, imported.Id, imported.ContentRevision, new("", "", "")).OperationOutcome);
            Assert.AreEqual(WorkspaceOperationOutcome.Missing,
                service.ReplaceWorkspaceDocument(otherOwner, imported.Id, imported.ContentRevision, invalid).OperationOutcome);
            Assert.AreEqual(WorkspaceOperationOutcome.Missing,
                service.UpdateMetadata(otherOwner, imported.Id, imported.ContentRevision, new("", "", "")).OperationOutcome);
            AssertPreservedWorkspace(before, ReadPreservedWorkspace(reopen(), owner, imported.Id));
        });
    }

    [DataTestMethod]
    [DataRow(false, "sr5", "Priority")]
    [DataRow(true, "sr5", "Priority")]
    [DataRow(false, "sr5", "Karma")]
    [DataRow(true, "sr5", "Karma")]
    [DataRow(false, "sr5", "SumtoTen")]
    [DataRow(true, "sr5", "SumtoTen")]
    [DataRow(false, "sr5", "LifeModule")]
    [DataRow(true, "sr5", "LifeModule")]
    [DataRow(false, "sr6", "Priority")]
    [DataRow(true, "sr6", "Priority")]
    [DataRow(false, "sr6", "SumtoTen")]
    [DataRow(true, "sr6", "SumtoTen")]
    [DataRow(false, "sr6", "PointBuy")]
    [DataRow(true, "sr6", "PointBuy")]
    [DataRow(false, "sr6", "LifePath")]
    [DataRow(true, "sr6", "LifePath")]
    [DataRow(false, "sr6", "Karma")]
    [DataRow(true, "sr6", "Karma")]
    public void Validation_guards_preserve_pending_creation_drafts(bool disk, string ruleset, string method)
    {
        WithPreservationStore(disk, (store, reopen) =>
        {
            string xml = PortableRoundTripXml(ruleset)
                .Replace("<metatype>Human</metatype>", "", StringComparison.Ordinal)
                .Replace("<created>True</created>", "<created>False</created>", StringComparison.Ordinal)
                .Replace("<buildmethod>Priority</buildmethod>", $"<buildmethod>{method}</buildmethod>", StringComparison.Ordinal);
            WorkspaceService service = CreatePortableRoundTripService(store);
            WorkspaceImportResult imported = service.Import(new(xml, ruleset));
            WorkspaceStoredDocument original = ReadPreservedWorkspace(store, OwnerScope.LocalSingleUser, imported.Id);
            WorkspaceDocument replacement = original.Document with
            { State = original.Document.State with { Payload = xml.Replace("Round Trip", "Pending replacement", StringComparison.Ordinal) } };

            var replaced = service.ReplaceWorkspaceDocument(imported.Id, original.ContentRevision, replacement);
            Assert.IsTrue(replaced.Success);
            var updated = service.UpdateMetadata(imported.Id, replaced.Value!.ContentRevision,
                new("Renamed pending runner", "Pending alias", "Pending notes"));
            Assert.IsTrue(updated.Success);
            Assert.IsTrue(service.Save(imported.Id, updated.Value!.ContentRevision).Success);

            WorkspaceService restarted = CreatePortableRoundTripService(reopen());
            Assert.IsTrue(restarted.Validate(imported.Id)!.IsValid);
            WorkspaceDocument persisted = restarted.GetWorkspace(imported.Id).Value!.Document;
            Assert.IsFalse(persisted.Content.Contains("<metatype", StringComparison.Ordinal));
            StringAssert.Contains(persisted.Content, $"<buildmethod>{method}</buildmethod>");
        });
    }

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Hlo_json_persists_native_format_and_source_provenance_across_download_reopen(bool disk, bool scoped)
    {
        WithPreservationStore(disk, (store, reopen) =>
        {
            OwnerScope owner = PreservationOwner(scoped);
            WorkspaceService service = CreatePortableRoundTripService(store);
            WorkspaceImportResult imported = service.Import(owner,
                new(PreservationHeroLabJson, "sr6", WorkspaceDocumentFormat.Json));
            WorkspaceDocument document = service.GetWorkspace(owner, imported.Id).Value!.Document;
            Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, document.Format);
            Assert.AreEqual("sr6/chum6-xml", document.PayloadKind);
            Assert.AreEqual(HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(
                PreservationHeroLabJson, "workspace-import.json"), document.Content);
            Assert.AreEqual(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(PreservationHeroLabJson))).ToLowerInvariant(),
                imported.Portability!.PayloadSha256);
            Assert.AreEqual(WorkspacePortabilityFormatIds.PortableDossierV1, imported.Portability.Provenance!.SourceFormatId);
            StringAssert.Contains(imported.Portability.ProvenanceSummary, "from Json");
            StringAssert.Contains(document.Content, "<createdversion>2026.07</createdversion>");
            StringAssert.Contains(document.Content, "<appversion>6.5.0</appversion>");
            Assert.IsTrue(service.Save(owner, imported.Id, imported.ContentRevision).Success);

            WorkspaceService restarted = CreatePortableRoundTripService(reopen());
            Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, restarted.GetWorkspace(owner, imported.Id).Value!.Document.Format);
            Assert.IsTrue(restarted.Validate(owner, imported.Id)!.IsValid);
            WorkspaceDownloadReceipt download = restarted.Download(owner, imported.Id).Value!;
            Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, download.Format);
            StringAssert.EndsWith(download.FileName, ".chum6");
            string downloadedXml = Encoding.UTF8.GetString(Convert.FromBase64String(download.ContentBase64));
            Assert.AreEqual(document.Content, downloadedXml);

            WorkspaceService receiver = CreatePortableRoundTripService();
            WorkspaceImportResult received = receiver.Import(new(downloadedXml, null, download.Format));
            Assert.AreEqual("sr6", received.RulesetId);
            Assert.AreEqual(imported.Summary, received.Summary);
            Assert.IsTrue(receiver.Validate(received.Id)!.IsValid);
            Assert.AreEqual(document.Content, receiver.GetWorkspace(received.Id).Value!.Document.Content);
        });
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Legacy_sr6_json_label_downloads_native_without_mutating_saved_observation(bool disk)
    {
        WithPreservationStore(disk, (store, reopen) =>
        {
            string xml = HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(PreservationHeroLabJson, "workspace-import.json");
            WorkspaceStoreMutationResult created = store.CreateWorkspaceDocument(new WorkspaceDocument(
                new WorkspacePayloadEnvelope("sr6", 1, "sr6/chum6-xml", xml), WorkspaceDocumentFormat.Json));
            Assert.IsTrue(created.Success);
            CharacterWorkspaceId id = created.Entry!.Value.Id;
            Assert.IsTrue(store.SaveCheckpoint(id, created.Entry.Value.ContentRevision).Success);
            WorkspaceStoredDocument before = ReadPreservedWorkspace(store, OwnerScope.LocalSingleUser, id);
            WorkspaceService restarted = CreatePortableRoundTripService(reopen());
            Assert.IsTrue(restarted.Validate(id)!.IsValid);

            WorkspaceDownloadReceipt download = restarted.Download(id).Value!;
            Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, download.Format);
            StringAssert.EndsWith(download.FileName, ".chum6");
            string downloadedXml = Encoding.UTF8.GetString(Convert.FromBase64String(download.ContentBase64));
            Assert.AreEqual(xml, downloadedXml);
            WorkspaceService receiver = CreatePortableRoundTripService();
            WorkspaceImportResult imported = receiver.Import(new(downloadedXml, null, download.Format));
            Assert.AreEqual("sr6", imported.RulesetId);
            Assert.IsTrue(receiver.Validate(imported.Id)!.IsValid);
            AssertPreservedWorkspace(before, ReadPreservedWorkspace(reopen(), OwnerScope.LocalSingleUser, id));
        });
    }

    private static OwnerScope PreservationOwner(bool scoped)
        => scoped ? new OwnerScope("preservation-owner@example.com") : OwnerScope.LocalSingleUser;

    private static WorkspaceStoredDocument ReadPreservedWorkspace(IWorkspaceStore store, OwnerScope owner, CharacterWorkspaceId id)
    {
        WorkspaceStoreReadResult read = owner.IsLocalSingleUser ? store.Get(id) : store.Get(owner, id);
        Assert.IsTrue(read.Success);
        Assert.IsNotNull(read.Value);
        return read.Value;
    }

    private static void AssertPreservedWorkspace(WorkspaceStoredDocument before, WorkspaceStoredDocument after)
        => Assert.AreEqual(JsonSerializer.Serialize(before), JsonSerializer.Serialize(after),
            "Rejected writes and downloads must preserve payload, metadata, auxiliary/local history, timestamp, and both revisions.");

    private static void WithPreservationStore(bool disk, Action<IWorkspaceStore, Func<IWorkspaceStore>> action)
    {
        if (!disk)
        {
            IWorkspaceStore memory = new InMemoryWorkspaceStore();
            action(memory, () => memory);
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), "chummer-c9-preservation-" + Guid.NewGuid().ToString("N"));
        try
        {
            action(new FileWorkspaceStore(directory), () => new FileWorkspaceStore(directory));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
