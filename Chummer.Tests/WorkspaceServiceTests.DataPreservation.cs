#nullable enable annotations

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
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
    [DataRow(false, false, "format")]
    [DataRow(false, true, "format")]
    [DataRow(true, false, "format")]
    [DataRow(true, true, "format")]
    [DataRow(false, false, "schema")]
    [DataRow(false, true, "schema")]
    [DataRow(true, false, "schema")]
    [DataRow(true, true, "schema")]
    public void Replace_rejects_noncanonical_completed_sr5_envelope_before_store_mutation(
        bool disk, bool scoped, string mutation)
    {
        WithPreservationStore(disk, (store, reopen, directory) =>
        {
            OwnerScope owner = PreservationOwner(scoped);
            WorkspaceService service = CreatePortableRoundTripService(store);
            WorkspaceImportDocument source = new(PortableRoundTripXml("sr5"), "sr5");
            WorkspaceImportResult imported = scoped ? service.Import(owner, source) : service.Import(source);
            Assert.IsTrue((scoped
                ? service.Save(owner, imported.Id, imported.ContentRevision)
                : service.Save(imported.Id, imported.ContentRevision)).Success);
            UpdateWorkspaceMetadata metadata = new("Unsaved name", "Unsaved alias", "Keep notes")
            { GameNotes = "Keep game notes", GroupNotes = "Keep group notes" };
            Assert.IsTrue((scoped
                ? service.UpdateMetadata(owner, imported.Id, imported.ContentRevision, metadata)
                : service.UpdateMetadata(imported.Id, imported.ContentRevision, metadata)).Success);
            WorkspaceStoredDocument before = ReadPreservedWorkspace(store, owner, imported.Id);
            byte[] beforeBytes = ReadPreservationBytes(store, owner, imported.Id, directory);
            Assert.AreEqual(2L, before.ContentRevision);
            Assert.AreEqual(1L, before.SavedRevision);
            if (disk) Assert.IsNotNull(before.LocalHistory);
            Assert.IsTrue(service.Validate(owner, imported.Id)!.IsValid);

            WorkspaceDocument invalid = mutation switch
            {
                "format" => before.Document with { Format = WorkspaceDocumentFormat.Json },
                "schema" => before.Document with
                { State = before.Document.State with { SchemaVersion = before.Document.SchemaVersion + 1 } },
                _ => throw new ArgumentOutOfRangeException(nameof(mutation))
            };
            Assert.AreEqual(before.Document.Content, invalid.Content);
            Assert.IsTrue(new CharacterFileService().ValidateXml(invalid.Content).IsValid);

            var result = scoped
                ? service.ReplaceWorkspaceDocument(owner, imported.Id, before.ContentRevision, invalid)
                : service.ReplaceWorkspaceDocument(imported.Id, before.ContentRevision, invalid);

            Assert.IsFalse(result.Success);
            Assert.IsNull(result.Value);
            Assert.AreEqual(WorkspaceOperationOutcome.Corrupt, result.OperationOutcome);
            AssertPreservedWorkspace(before, ReadPreservedWorkspace(store, owner, imported.Id));
            CollectionAssert.AreEqual(beforeBytes, ReadPreservationBytes(store, owner, imported.Id, directory));
            IWorkspaceStore reopened = reopen();
            AssertPreservedWorkspace(before, ReadPreservedWorkspace(reopened, owner, imported.Id));
            CollectionAssert.AreEqual(beforeBytes, ReadPreservationBytes(reopened, owner, imported.Id, directory));
            WorkspaceService restarted = CreatePortableRoundTripService(reopened);
            Assert.IsTrue(restarted.Validate(owner, imported.Id)!.IsValid);
            Assert.IsTrue(restarted.Download(owner, imported.Id).Success);
        });
    }

    [DataTestMethod]
    [DataRow(false, false, "sr4")]
    [DataRow(false, true, "sr4")]
    [DataRow(true, false, "sr4")]
    [DataRow(true, true, "sr4")]
    [DataRow(false, false, "sr5")]
    [DataRow(false, true, "sr5")]
    [DataRow(true, false, "sr5")]
    [DataRow(true, true, "sr5")]
    [DataRow(false, false, "sr6")]
    [DataRow(false, true, "sr6")]
    [DataRow(true, false, "sr6")]
    [DataRow(true, true, "sr6")]
    public void Replace_accepts_canonical_completed_document_and_preserves_exact_payload_across_reopen(
        bool disk, bool scoped, string ruleset)
    {
        WithPreservationStore(disk, (store, reopen, directory) =>
        {
            OwnerScope owner = PreservationOwner(scoped);
            WorkspaceService service = CreatePortableRoundTripService(store);
            WorkspaceImportDocument source = new(PortableRoundTripXml(ruleset), ruleset);
            WorkspaceImportResult imported = scoped ? service.Import(owner, source) : service.Import(source);
            Assert.IsTrue((scoped
                ? service.Save(owner, imported.Id, imported.ContentRevision)
                : service.Save(imported.Id, imported.ContentRevision)).Success);
            WorkspaceStoredDocument before = ReadPreservedWorkspace(store, owner, imported.Id);
            string payload = before.Document.Content
                .Replace("Round Trip", "Replacement Runner", StringComparison.Ordinal)
                .Replace("</character>", "<!-- preserve replacement whitespace -->\r\n</character>", StringComparison.Ordinal);
            WorkspaceDocument candidate = before.Document with
            { State = before.Document.State with { Payload = payload } };

            var result = scoped
                ? service.ReplaceWorkspaceDocument(owner, imported.Id, before.ContentRevision, candidate)
                : service.ReplaceWorkspaceDocument(imported.Id, before.ContentRevision, candidate);

            Assert.IsTrue(result.Success, result.Error);
            Assert.AreEqual(WorkspaceOperationOutcome.Success, result.OperationOutcome);
            Assert.AreEqual(before.ContentRevision + 1, result.Value!.ContentRevision);
            Assert.AreEqual(before.SavedRevision, result.Value.SavedRevision);
            WorkspaceStoredDocument after = ReadPreservedWorkspace(store, owner, imported.Id);
            Assert.AreEqual(JsonSerializer.Serialize(candidate), JsonSerializer.Serialize(after.Document));
            Assert.AreEqual(result.Value.ContentRevision, after.ContentRevision);
            Assert.AreEqual(result.Value.SavedRevision, after.SavedRevision);
            if (disk) Assert.IsNotNull(after.LocalHistory);
            byte[] afterBytes = ReadPreservationBytes(store, owner, imported.Id, directory);
            IWorkspaceStore reopened = reopen();
            AssertPreservedWorkspace(after, ReadPreservedWorkspace(reopened, owner, imported.Id));
            CollectionAssert.AreEqual(afterBytes, ReadPreservationBytes(reopened, owner, imported.Id, directory));
            WorkspaceService restarted = CreatePortableRoundTripService(reopened);
            Assert.IsTrue(restarted.Validate(owner, imported.Id)!.IsValid);
            WorkspaceDownloadReceipt download = restarted.Download(owner, imported.Id).Value!;
            Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, download.Format);
            CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(payload), Convert.FromBase64String(download.ContentBase64));
            Assert.AreEqual("Replacement Runner", restarted.GetProfile(owner, imported.Id)!.Name);
        });
    }

    [DataTestMethod]
    [DataRow("xml")]
    [DataRow("metatype")]
    [DataRow("karma")]
    public void Shared_replacement_validation_preserves_codec_diagnostics(string mutation)
    {
        string xml = PortableRoundTripXml("sr5");
        string invalid = mutation switch
        {
            "xml" => "<character>",
            "metatype" => xml.Replace("<metatype>Human</metatype>", "", StringComparison.Ordinal),
            "karma" => xml.Replace("<karma>12</karma>", "<karma>not-a-number</karma>", StringComparison.Ordinal),
            _ => throw new ArgumentOutOfRangeException(nameof(mutation))
        };
        var expected = new CharacterFileService().ValidateXml(invalid);
        Assert.IsFalse(expected.IsValid);
        InMemoryWorkspaceStore store = new();
        WorkspaceStoreMutationResult created = store.CreateWorkspaceDocument(new WorkspaceDocument(
            new WorkspacePayloadEnvelope("sr5", 1, "sr5/chum5-xml", invalid)));
        Assert.IsTrue(created.Success);

        var actual = CreatePortableRoundTripService(store).Validate(created.Entry!.Value.Id);

        Assert.IsNotNull(actual);
        Assert.AreEqual(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual),
            "Keep codec issue codes, paths, messages and severities even when parsing the summary would throw.");
    }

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
        WithPreservationStore(disk, (store, reopen, directory) =>
        {
            OwnerScope owner = PreservationOwner(scoped);
            WorkspaceService service = CreatePortableRoundTripService(store);
            WorkspaceImportResult imported = service.Import(owner, new(PortableRoundTripXml("sr5"), "sr5"));
            Assert.IsTrue(service.UpdateMetadata(owner, imported.Id, imported.ContentRevision,
                new("Current name", "Current alias", "Current notes")).Success);
            WorkspaceStoredDocument before = ReadPreservedWorkspace(store, owner, imported.Id);
            byte[] beforeBytes = ReadPreservationBytes(store, owner, imported.Id, directory);
            OwnerScope otherOwner = new("other-preservation-owner@example.com");

            foreach (WorkspaceDocument invalid in new[]
            {
                before.Document with { State = before.Document.State with { Payload = "<character>" } },
                before.Document with { Format = WorkspaceDocumentFormat.Json },
                before.Document with { State = before.Document.State with { SchemaVersion = before.Document.SchemaVersion + 1 } }
            })
            {
                var stale = scoped
                    ? service.ReplaceWorkspaceDocument(owner, imported.Id, imported.ContentRevision, invalid)
                    : service.ReplaceWorkspaceDocument(imported.Id, imported.ContentRevision, invalid);
                Assert.AreEqual(WorkspaceOperationOutcome.Conflict, stale.OperationOutcome);
                Assert.AreEqual(WorkspaceOperationOutcome.Missing,
                    service.ReplaceWorkspaceDocument(otherOwner, imported.Id, before.ContentRevision, invalid).OperationOutcome);
            }
            Assert.AreEqual(WorkspaceOperationOutcome.Conflict,
                service.UpdateMetadata(owner, imported.Id, imported.ContentRevision, new("", "", "")).OperationOutcome);
            Assert.AreEqual(WorkspaceOperationOutcome.Missing,
                service.UpdateMetadata(otherOwner, imported.Id, imported.ContentRevision, new("", "", "")).OperationOutcome);
            AssertPreservedWorkspace(before, ReadPreservedWorkspace(store, owner, imported.Id));
            CollectionAssert.AreEqual(beforeBytes, ReadPreservationBytes(store, owner, imported.Id, directory));
            IWorkspaceStore reopened = reopen();
            AssertPreservedWorkspace(before, ReadPreservedWorkspace(reopened, owner, imported.Id));
            CollectionAssert.AreEqual(beforeBytes, ReadPreservationBytes(reopened, owner, imported.Id, directory));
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

    private static byte[] ReadPreservationBytes(
        IWorkspaceStore store, OwnerScope owner, CharacterWorkspaceId id, string? directory)
        => directory is null
            ? JsonSerializer.SerializeToUtf8Bytes(ReadPreservedWorkspace(store, owner, id))
            : File.ReadAllBytes(Directory.GetFiles(directory, id.Value + ".json", SearchOption.AllDirectories).Single());

    private static void WithPreservationStore(bool disk, Action<IWorkspaceStore, Func<IWorkspaceStore>> action)
        => WithPreservationStore(disk, (store, reopen, _) => action(store, reopen));

    private static void WithPreservationStore(bool disk, Action<IWorkspaceStore, Func<IWorkspaceStore>, string?> action)
    {
        if (!disk)
        {
            IWorkspaceStore memory = new InMemoryWorkspaceStore();
            action(memory, () => memory, null);
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), "chummer-c9-preservation-" + Guid.NewGuid().ToString("N"));
        try
        {
            action(new FileWorkspaceStore(directory), () => new FileWorkspaceStore(directory), directory);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
