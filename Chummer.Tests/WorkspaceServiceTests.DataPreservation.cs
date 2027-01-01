#nullable enable annotations

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Api;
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
    public void Replace_rejects_foreign_or_ambiguous_native_editions_without_changing_observation(
        bool disk, bool scoped, string ruleset)
    {
        WithPreservationStore(disk, (store, reopen, directory) =>
        {
            OwnerScope owner = PreservationOwner(scoped);
            WorkspaceService service = CreatePortableRoundTripService(store);
            WorkspaceImportDocument source = new(PortableRoundTripXml(ruleset), ruleset);
            WorkspaceImportResult imported = scoped ? service.Import(owner, source) : service.Import(source);
            Assert.IsTrue(service.Save(owner, imported.Id, imported.ContentRevision).Success);
            Assert.IsTrue(service.UpdateMetadata(owner, imported.Id, imported.ContentRevision,
                new("Unsaved name", "Unsaved alias", "Keep notes")
                { GameNotes = "Keep game notes", GroupNotes = "Keep group notes" }).Success);
            WorkspaceStoredDocument before = ReadPreservedWorkspace(store, owner, imported.Id);
            byte[] beforeBytes = ReadPreservationBytes(store, owner, imported.Id, directory);
            Assert.AreEqual(2L, before.ContentRevision);
            Assert.AreEqual(1L, before.SavedRevision);
            if (disk) Assert.IsNotNull(before.LocalHistory);
            string marker = $"<gameedition>{ruleset.ToUpperInvariant()}</gameedition>";
            string edition = $"<edition>{ruleset.ToUpperInvariant()}</edition>";
            string[] invalidFields =
            [
                .. new[] { "SR4", "SR5", "SR6" }
                    .Where(value => value != ruleset.ToUpperInvariant())
                    .SelectMany(value => new[]
                    {
                        $"<gameedition>{value}</gameedition>", $"<edition>{value}</edition>",
                        marker + $"<edition>{value}</edition>", $"<edition>{value}</edition>" + marker
                    }),
                marker + marker, edition + edition,
                "<gameedition/>", "<edition> </edition>",
                "<gameedition>unsupported</gameedition>", marker + "<edition>unsupported</edition>",
                $"<edition><name>{ruleset}</name></edition>",
                $"<gameedition><name>{ruleset}</name></gameedition>"
            ];
            foreach (string fields in invalidFields)
            {
                WorkspaceDocument candidate = before.Document with
                { State = before.Document.State with { Payload = before.Document.Content.Replace(marker, fields, StringComparison.Ordinal) } };
                var result = scoped
                    ? service.ReplaceWorkspaceDocument(owner, imported.Id, before.ContentRevision, candidate)
                    : service.ReplaceWorkspaceDocument(imported.Id, before.ContentRevision, candidate);

                AssertCorruptOutput(result);
                AssertPreservedWorkspace(before, ReadPreservedWorkspace(store, owner, imported.Id));
                CollectionAssert.AreEqual(beforeBytes, ReadPreservationBytes(store, owner, imported.Id, directory));
                IWorkspaceStore reopened = reopen();
                AssertPreservedWorkspace(before, ReadPreservedWorkspace(reopened, owner, imported.Id));
                CollectionAssert.AreEqual(beforeBytes, ReadPreservationBytes(reopened, owner, imported.Id, directory));
            }
        });
    }

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Replace_preserves_markerless_sr5_completed_characters_and_pending_drafts(bool disk, bool scoped)
    {
        WithPreservationStore(disk, (store, reopen, directory) =>
        {
            OwnerScope owner = PreservationOwner(scoped);
            foreach (string method in new[] { "completed", "Priority", "Karma", "SumtoTen", "LifeModule" })
            {
                string payload = PortableRoundTripXml("sr5")
                    .Replace("<gameedition>SR5</gameedition>", "", StringComparison.Ordinal);
                if (method != "completed")
                    payload = payload.Replace("<metatype>Human</metatype>", "", StringComparison.Ordinal)
                        .Replace("<created>True</created>", "<created>False</created>", StringComparison.Ordinal)
                        .Replace("<buildmethod>Priority</buildmethod>", $"<buildmethod>{method}</buildmethod>", StringComparison.Ordinal);
                WorkspaceService service = CreatePortableRoundTripService(store);
                WorkspaceImportDocument source = new(payload, "sr5");
                WorkspaceImportResult imported = scoped ? service.Import(owner, source) : service.Import(source);
                Assert.IsTrue(service.Save(owner, imported.Id, imported.ContentRevision).Success);
                WorkspaceStoredDocument before = ReadPreservedWorkspace(store, owner, imported.Id);
                payload = payload.Replace("Round Trip", "Markerless replacement", StringComparison.Ordinal)
                    .Replace("</character>", "<!-- <edition>SR6</edition> -->\r\n<notes><edition>SR4</edition></notes>"
                        + "<vendor:edition xmlns:vendor=\"urn:test:source\">SR6</vendor:edition></character>", StringComparison.Ordinal);
                WorkspaceDocument candidate = before.Document with
                { State = before.Document.State with { Payload = payload } };

                var replaced = scoped
                    ? service.ReplaceWorkspaceDocument(owner, imported.Id, before.ContentRevision, candidate)
                    : service.ReplaceWorkspaceDocument(imported.Id, before.ContentRevision, candidate);

                Assert.IsTrue(replaced.Success, replaced.Error);
                Assert.AreEqual(before.ContentRevision + 1, replaced.Value!.ContentRevision);
                Assert.AreEqual(before.SavedRevision, replaced.Value.SavedRevision);
                WorkspaceStoredDocument after = ReadPreservedWorkspace(store, owner, imported.Id);
                Assert.AreEqual(JsonSerializer.Serialize(candidate), JsonSerializer.Serialize(after.Document));
                byte[] afterBytes = ReadPreservationBytes(store, owner, imported.Id, directory);
                IWorkspaceStore reopened = reopen();
                AssertPreservedWorkspace(after, ReadPreservedWorkspace(reopened, owner, imported.Id));
                CollectionAssert.AreEqual(afterBytes, ReadPreservationBytes(reopened, owner, imported.Id, directory));
                WorkspaceService restarted = CreatePortableRoundTripService(reopened);
                Assert.IsTrue(restarted.Validate(owner, imported.Id)!.IsValid);
                var downloaded = restarted.Download(owner, imported.Id);
                Assert.IsTrue(downloaded.Success, downloaded.Error);
                CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(payload), Convert.FromBase64String(downloaded.Value!.ContentBase64));
                var exported = restarted.Export(owner, imported.Id);
                Assert.IsTrue(exported.Success, exported.Error);
                WorkspaceService receiver = CreatePortableRoundTripService();
                WorkspaceImportResult restored = receiver.Import(WorkspaceImportDocument.FromUtf8Bytes(
                    Convert.FromBase64String(exported.Value!.ContentBase64), "sr5", exported.Value.Format));
                Assert.AreEqual(payload, receiver.GetWorkspace(restored.Id).Value!.Document.Content);
                Assert.IsTrue(receiver.Validate(restored.Id)!.IsValid);
            }
        });
    }

    [DataTestMethod]
    [DataRow("sr4", "Shadowrun Fourth Edition")]
    [DataRow("sr5", "5")]
    [DataRow("sr6", "Shadowrun 6th Edition")]
    public void Replace_accepts_matching_structural_edition_aliases(string ruleset, string alias)
    {
        InMemoryWorkspaceStore store = new();
        WorkspaceService service = CreatePortableRoundTripService(store);
        WorkspaceImportResult imported = service.Import(new(PortableRoundTripXml(ruleset), ruleset));
        WorkspaceStoredDocument before = ReadPreservedWorkspace(store, OwnerScope.LocalSingleUser, imported.Id);
        string originalPayload = before.Document.Content;
        string marker = $"<gameedition>{ruleset.ToUpperInvariant()}</gameedition>";
        string edition = $"<edition> {alias} </edition>";
        foreach (string fields in new[] { edition, marker + edition, edition + marker })
        {
            string payload = originalPayload.Replace(marker, fields, StringComparison.Ordinal);
            WorkspaceDocument candidate = before.Document with
            { State = before.Document.State with { Payload = payload } };
            var replaced = service.ReplaceWorkspaceDocument(imported.Id, before.ContentRevision, candidate);

            Assert.IsTrue(replaced.Success, replaced.Error);
            Assert.AreEqual(before.ContentRevision + 1, replaced.Value!.ContentRevision);
            Assert.AreEqual(before.SavedRevision, replaced.Value.SavedRevision);
            Assert.AreEqual(payload, service.GetWorkspace(imported.Id).Value!.Document.Content);
            Assert.IsTrue(service.Validate(imported.Id)!.IsValid);
            before = ReadPreservedWorkspace(store, OwnerScope.LocalSingleUser, imported.Id);
        }
    }

    [DataTestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(false, false, true)]
    [DataRow(false, true, true)]
    [DataRow(true, false, true)]
    [DataRow(true, true, true)]
    public void Export_rejects_invalid_sr6_progress_and_keeps_native_repair_bytes(bool disk, bool scoped, bool legacy)
    {
        WithPreservationStore(disk, (store, reopen, directory) =>
        {
            OwnerScope owner = PreservationOwner(scoped);
            foreach (string payload in new[]
            {
                PortableRoundTripXml("sr6").Replace("<karma>12</karma>", "<karma>12.5</karma>", StringComparison.Ordinal),
                PortableRoundTripXml("sr6").Replace("</character>", "<totaless>bad</totaless></character>", StringComparison.Ordinal),
                PortableRoundTripXml("sr6").Replace("<nuyen>2500</nuyen>", "<nuyen>bad</nuyen>", StringComparison.Ordinal),
                PortableRoundTripXml("sr6").Replace("<karma>12</karma>", "<karma>bad</karma>", StringComparison.Ordinal)
            })
            {
                WorkspaceService service = CreatePortableRoundTripService(store);
                CharacterWorkspaceId id;
                long revision;
                bool malformedSummary = payload.Contains("<nuyen>bad", StringComparison.Ordinal)
                    || payload.Contains("<karma>bad", StringComparison.Ordinal);
                if (legacy || malformedSummary)
                {
                    // Historical envelopes can enter through a store without native import.
                    WorkspaceDocument document = new(new WorkspacePayloadEnvelope("sr6", 1, legacy ? "workspace" : "sr6/chum6-xml", payload));
                    WorkspaceStoreMutationResult created = scoped
                        ? store.CreateWorkspaceDocument(owner, document) : store.CreateWorkspaceDocument(document);
                    Assert.IsTrue(created.Success);
                    id = created.Entry!.Value.Id;
                    revision = created.Entry.Value.ContentRevision;
                }
                else
                {
                    WorkspaceImportDocument source = new(payload, "sr6");
                    WorkspaceImportResult imported = scoped ? service.Import(owner, source) : service.Import(source);
                    id = imported.Id;
                    revision = imported.ContentRevision;
                }
                // Seed malformed historical summary fields without asking the save
                // receipt builder to parse the very corruption under test.
                if (malformedSummary)
                {
                    // Store owner overloads reject the local sentinel; WorkspaceService
                    // normally routes that trusted owner to the unscoped store overload.
                    WorkspaceStoreMutationResult checkpoint = scoped
                        ? store.SaveCheckpoint(owner, id, revision)
                        : store.SaveCheckpoint(id, revision);
                    Assert.IsTrue(checkpoint.Success, checkpoint.Error);
                }
                else
                    Assert.IsTrue(service.Save(owner, id, revision).Success);
                WorkspaceStoredDocument before = ReadPreservedWorkspace(store, owner, id);
                Assert.AreEqual(revision, before.ContentRevision);
                Assert.AreEqual(revision, before.SavedRevision);
                byte[] beforeBytes = ReadPreservationBytes(store, owner, id, directory);

                AssertCorruptOutput(scoped ? service.Export(owner, id) : service.Export(id));
                AssertPreservedWorkspace(before, ReadPreservedWorkspace(store, owner, id));
                CollectionAssert.AreEqual(beforeBytes, ReadPreservationBytes(store, owner, id, directory));
                IWorkspaceStore reopened = reopen();
                WorkspaceService restarted = CreatePortableRoundTripService(reopened);
                AssertCorruptOutput(scoped ? restarted.Export(owner, id) : restarted.Export(id));
                var downloaded = scoped ? restarted.Download(owner, id) : restarted.Download(id);
                Assert.IsTrue(downloaded.Success, downloaded.Error);
                CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(payload), Convert.FromBase64String(downloaded.Value!.ContentBase64));
                AssertPreservedWorkspace(before, ReadPreservedWorkspace(reopened, owner, id));
                CollectionAssert.AreEqual(beforeBytes, ReadPreservationBytes(reopened, owner, id, directory));
            }
        });
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Local_owner_scoped_checkpoint_rejection_preserves_native_repair_bytes(bool disk)
    {
        WithPreservationStore(disk, (store, reopen, directory) =>
        {
            OwnerScope owner = OwnerScope.LocalSingleUser;
            string payload = PortableRoundTripXml("sr6")
                .Replace("<nuyen>2500</nuyen>", "<nuyen>bad</nuyen>", StringComparison.Ordinal);
            WorkspaceStoreMutationResult created = store.CreateWorkspaceDocument(new WorkspaceDocument(
                new WorkspacePayloadEnvelope("sr6", 1, "sr6/chum6-xml", payload)));
            Assert.IsTrue(created.Success, created.Error);
            CharacterWorkspaceId id = created.Entry!.Value.Id;
            WorkspaceStoredDocument before = ReadPreservedWorkspace(store, owner, id);
            Assert.AreNotEqual(before.ContentRevision, before.SavedRevision);
            byte[] beforeBytes = ReadPreservationBytes(store, owner, id, directory);

            WorkspaceStoreMutationResult rejected = store.SaveCheckpoint(owner, id, before.ContentRevision);

            Assert.IsFalse(rejected.Success);
            Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, rejected.Outcome);
            AssertPreservedWorkspace(before, ReadPreservedWorkspace(store, owner, id));
            CollectionAssert.AreEqual(beforeBytes, ReadPreservationBytes(store, owner, id, directory));
            IWorkspaceStore reopened = reopen();
            AssertPreservedWorkspace(before, ReadPreservedWorkspace(reopened, owner, id));
            CollectionAssert.AreEqual(beforeBytes, ReadPreservationBytes(reopened, owner, id, directory));

            WorkspaceStoreMutationResult checkpoint = reopened.SaveCheckpoint(id, before.ContentRevision);
            Assert.IsTrue(checkpoint.Success, checkpoint.Error);
            WorkspaceStoredDocument saved = ReadPreservedWorkspace(reopened, owner, id);
            Assert.AreEqual(before.ContentRevision, saved.ContentRevision);
            Assert.AreEqual(before.ContentRevision, saved.SavedRevision);
            Assert.AreEqual(JsonSerializer.Serialize(before.Document), JsonSerializer.Serialize(saved.Document));
            byte[] savedBytes = ReadPreservationBytes(reopened, owner, id, directory);
            IWorkspaceStore restarted = reopen();
            AssertPreservedWorkspace(saved, ReadPreservedWorkspace(restarted, owner, id));
            CollectionAssert.AreEqual(savedBytes, ReadPreservationBytes(restarted, owner, id, directory));
            var downloaded = CreatePortableRoundTripService(restarted).Download(id);
            Assert.IsTrue(downloaded.Success, downloaded.Error);
            CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(payload), Convert.FromBase64String(downloaded.Value!.ContentBase64));
            AssertPreservedWorkspace(saved, ReadPreservedWorkspace(restarted, owner, id));
            CollectionAssert.AreEqual(savedBytes, ReadPreservationBytes(restarted, owner, id, directory));
        });
    }

    [DataTestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(false, false, true)]
    [DataRow(false, true, true)]
    [DataRow(true, false, true)]
    [DataRow(true, true, true)]
    public void Export_round_trips_valid_sr6_progress_without_changing_saved_observation(bool disk, bool scoped, bool legacy)
    {
        WithPreservationStore(disk, (store, reopen, directory) =>
        {
            OwnerScope owner = PreservationOwner(scoped);
            string payload = PortableRoundTripXml("sr6")
                .Replace("<karma>12</karma>", "<karma>12.0</karma>", StringComparison.Ordinal)
                .Replace("<nuyen>2500</nuyen>", "<nuyen>2500.25</nuyen>", StringComparison.Ordinal)
                .Replace("</character>", "<startingnuyen>123.45</startingnuyen><totaless>5.75</totaless></character>", StringComparison.Ordinal);
            WorkspaceDocument document = new(new WorkspacePayloadEnvelope("sr6", 1,
                legacy ? "workspace" : "sr6/chum6-xml", payload));
            WorkspaceStoreMutationResult created = scoped
                ? store.CreateWorkspaceDocument(owner, document) : store.CreateWorkspaceDocument(document);
            Assert.IsTrue(created.Success);
            CharacterWorkspaceId id = created.Entry!.Value.Id;
            WorkspaceService service = CreatePortableRoundTripService(store);
            Assert.IsTrue(service.Save(owner, id, created.Entry.Value.ContentRevision).Success);
            WorkspaceStoredDocument before = ReadPreservedWorkspace(store, owner, id);
            byte[] beforeBytes = ReadPreservationBytes(store, owner, id, directory);

            var exported = scoped ? service.Export(owner, id) : service.Export(id);
            Assert.IsTrue(exported.Success, exported.Error);
            using JsonDocument package = JsonDocument.Parse(Convert.FromBase64String(exported.Value!.ContentBase64));
            JsonElement exportedProgress = package.RootElement.GetProperty("Progress");
            Assert.AreEqual(12m, exportedProgress.GetProperty("Karma").GetDecimal());
            Assert.AreEqual(2500.25m, exportedProgress.GetProperty("Nuyen").GetDecimal());
            Assert.AreEqual(123.45m, exportedProgress.GetProperty("StartingNuyen").GetDecimal());
            Assert.AreEqual(5.75m, exportedProgress.GetProperty("TotalEssence").GetDecimal());
            WorkspaceService receiver = CreatePortableRoundTripService();
            WorkspaceImportResult restored = receiver.Import(WorkspaceImportDocument.FromUtf8Bytes(
                Convert.FromBase64String(exported.Value!.ContentBase64), "", exported.Value.Format));
            Assert.AreEqual("sr6", restored.RulesetId);
            Assert.AreEqual(payload, receiver.GetWorkspace(restored.Id).Value!.Document.Content);
            Assert.IsTrue(receiver.Validate(restored.Id)!.IsValid);
            var progress = receiver.GetProgress(restored.Id)!;
            Assert.AreEqual(12m, progress.Karma);
            Assert.AreEqual(2500.25m, progress.Nuyen);
            Assert.AreEqual(123.45m, progress.StartingNuyen);
            Assert.AreEqual(5.75m, progress.TotalEssence);
            Assert.AreEqual(exported.Value.ContentBase64, receiver.Export(restored.Id).Value!.ContentBase64);
            AssertPreservedWorkspace(before, ReadPreservedWorkspace(store, owner, id));
            CollectionAssert.AreEqual(beforeBytes, ReadPreservationBytes(store, owner, id, directory));
            IWorkspaceStore reopened = reopen();
            WorkspaceService restarted = CreatePortableRoundTripService(reopened);
            Assert.AreEqual(exported.Value.ContentBase64, restarted.Export(owner, id).Value!.ContentBase64);
            AssertPreservedWorkspace(before, ReadPreservedWorkspace(reopened, owner, id));
            CollectionAssert.AreEqual(beforeBytes, ReadPreservationBytes(reopened, owner, id, directory));
        });
    }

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
                before.Document with { State = before.Document.State with { Payload = before.Document.Content
                    .Replace("<gameedition>SR5</gameedition>", "<gameedition>SR6</gameedition>", StringComparison.Ordinal) } },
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
    public void Priority_creation_draft_survives_replacement_persistence_and_portable_roundtrip(bool disk, bool scoped)
        => AssertPendingSr5DraftPortableRoundTrip(disk, scoped, "Priority");

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Sum_to_Ten_creation_draft_survives_replacement_persistence_and_portable_roundtrip(bool disk, bool scoped)
        => AssertPendingSr5DraftPortableRoundTrip(disk, scoped, "SumtoTen");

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

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Legacy_sr6_json_label_with_invalid_progress_recovers_only_native_bytes(bool disk, bool scoped)
    {
        WithPreservationStore(disk, (store, reopen, directory) =>
        {
            OwnerScope owner = PreservationOwner(scoped);
            foreach ((string field, string value) in new[]
            {
                ("nuyen", "bad"), ("totaless", "bad"), ("startingnuyen", "bad"),
                ("karma", "bad"), ("karma", "12.5"), ("karma", "2147483648")
            })
            {
                string xml = PortableRoundTripXml("sr6");
                string invalidNode = $"<{field}>{value}</{field}>";
                xml = field switch
                {
                    "nuyen" => xml.Replace("<nuyen>2500</nuyen>", invalidNode, StringComparison.Ordinal),
                    "karma" => xml.Replace("<karma>12</karma>", invalidNode, StringComparison.Ordinal),
                    _ => xml.Replace("</character>", invalidNode + "</character>", StringComparison.Ordinal)
                };
                xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<!-- keep repair bytes -->\r\n"
                    + xml.Replace("\n", "\r\n", StringComparison.Ordinal);
                WorkspaceDocument document = new(new WorkspacePayloadEnvelope("sr6", 1, "sr6/chum6-xml", xml),
                    WorkspaceDocumentFormat.Json);
                WorkspaceStoreMutationResult created = scoped
                    ? store.CreateWorkspaceDocument(owner, document) : store.CreateWorkspaceDocument(document);
                Assert.IsTrue(created.Success, created.Error);
                CharacterWorkspaceId id = created.Entry!.Value.Id;
                long revision = created.Entry.Value.ContentRevision;
                Assert.IsTrue((scoped ? store.SaveCheckpoint(owner, id, revision) : store.SaveCheckpoint(id, revision)).Success);
                WorkspaceStoredDocument before = ReadPreservedWorkspace(store, owner, id);
                byte[] beforeBytes = ReadPreservationBytes(store, owner, id, directory);

                IWorkspaceStore reopened = reopen();
                WorkspaceService service = CreatePortableRoundTripService(reopened);
                Assert.IsFalse((scoped ? service.Validate(owner, id) : service.Validate(id))!.IsValid);
                AssertCorruptOutput(scoped ? service.Export(owner, id) : service.Export(id));
                var result = scoped ? service.Download(owner, id) : service.Download(id);
                Assert.IsTrue(result.Success, result.Error);
                WorkspaceDownloadReceipt download = result.Value!;
                Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, download.Format);
                Assert.AreEqual("sr6", download.RulesetId);
                StringAssert.EndsWith(download.FileName, ".chum6");
                CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(xml), Convert.FromBase64String(download.ContentBase64));
                Assert.IsNotNull(download.WorkflowDeterministicReceipt);
                CollectionAssert.AreEquivalent(
                    new[] { "workflow:workflow-state", "workflow:contacts", "workflow:lifestyles" },
                    download.WorkflowDeterministicReceipt.MissingWorkflowRouteIds.ToArray());
                AssertCorruptOutput(scoped ? service.Export(owner, id) : service.Export(id));
                AssertPreservedWorkspace(before, ReadPreservedWorkspace(reopened, owner, id));
                CollectionAssert.AreEqual(beforeBytes, ReadPreservationBytes(reopened, owner, id, directory));
                AssertPreservedWorkspace(before, ReadPreservedWorkspace(reopen(), owner, id));
            }
        });
    }

    [DataTestMethod]
    [DataRow("raw-json")]
    [DataRow("plain-text")]
    [DataRow("malformed-xml")]
    [DataRow("wrong-root")]
    [DataRow("namespace")]
    [DataRow("dtd")]
    [DataRow("missing-edition")]
    [DataRow("foreign-edition")]
    [DataRow("conflicting-edition")]
    [DataRow("duplicate-edition")]
    [DataRow("nested-edition")]
    [DataRow("missing-required-field")]
    [DataRow("invalid-boolean")]
    [DataRow("duplicate-name")]
    [DataRow("oversized-name")]
    [DataRow("missing-progress-node")]
    [DataRow("nested-progress-node")]
    [DataRow("duplicate-progress-node")]
    [DataRow("zero-schema")]
    [DataRow("future-schema")]
    [DataRow("legacy-kind")]
    [DataRow("foreign-kind")]
    [DataRow("unsupported-format")]
    public void Legacy_sr6_json_label_progress_repair_rejects_noncanonical_data(string mutation)
    {
        string xml = PortableRoundTripXml("sr6")
            .Replace("<nuyen>2500</nuyen>", "<nuyen>bad</nuyen>", StringComparison.Ordinal);
        string payload = mutation switch
        {
            "raw-json" => PreservationHeroLabJson,
            "plain-text" => "not XML",
            "malformed-xml" => xml.Replace("</character>", "", StringComparison.Ordinal),
            "wrong-root" => xml.Replace("<character>", "<runner>", StringComparison.Ordinal)
                .Replace("</character>", "</runner>", StringComparison.Ordinal),
            "namespace" => xml.Replace("<character>", "<character xmlns=\"urn:foreign\">", StringComparison.Ordinal),
            "dtd" => "<!DOCTYPE character>" + xml,
            "missing-edition" => xml.Replace("<gameedition>SR6</gameedition>", "", StringComparison.Ordinal),
            "foreign-edition" => xml.Replace("SR6", "SR5", StringComparison.Ordinal),
            "conflicting-edition" => xml.Replace("</character>", "<edition>SR5</edition></character>", StringComparison.Ordinal),
            "duplicate-edition" => xml.Replace("</character>", "<gameedition>SR6</gameedition></character>", StringComparison.Ordinal),
            "nested-edition" => xml.Replace("SR6", "<edition>SR6</edition>", StringComparison.Ordinal),
            "missing-required-field" => xml.Replace("<metatype>Human</metatype>", "", StringComparison.Ordinal),
            "invalid-boolean" => xml.Replace("<created>True</created>", "<created>bad</created>", StringComparison.Ordinal),
            "duplicate-name" => xml.Replace("</character>", "<name>Duplicate</name></character>", StringComparison.Ordinal),
            "oversized-name" => xml.Replace("Round Trip", new string('x', 1025), StringComparison.Ordinal),
            "missing-progress-node" => xml.Replace("<nuyen>bad</nuyen>", "", StringComparison.Ordinal),
            "nested-progress-node" => xml.Replace("<nuyen>bad</nuyen>", "<nuyen><value>bad</value></nuyen>", StringComparison.Ordinal),
            "duplicate-progress-node" => xml.Replace("<nuyen>bad</nuyen>", "<nuyen>bad</nuyen><nuyen>2500</nuyen>", StringComparison.Ordinal),
            _ => xml
        };
        int schema = mutation == "zero-schema" ? 0 : mutation == "future-schema" ? 2 : 1;
        string kind = mutation == "legacy-kind" ? "workspace" : mutation == "foreign-kind" ? "sr5/chum5-xml" : "sr6/chum6-xml";
        WorkspaceDocumentFormat format = mutation == "unsupported-format" ? (WorkspaceDocumentFormat)99 : WorkspaceDocumentFormat.Json;
        WorkspaceDocument document = new(new WorkspacePayloadEnvelope("sr6", schema, kind, payload), format);
        ListWorkspaceStore store = new();
        CharacterWorkspaceId id = new("json-progress-repair");
        store.Seed(id, document);
        WorkspaceStoredDocument before = ReadPreservedWorkspace(store, OwnerScope.LocalSingleUser, id);
        WorkspaceService service = CreatePortableRoundTripService(store);

        AssertCorruptOutput(service.Download(id));
        AssertCorruptOutput(service.Export(id));
        AssertPreservedWorkspace(before, ReadPreservedWorkspace(store, OwnerScope.LocalSingleUser, id));
    }

    private static void AssertPendingSr5DraftPortableRoundTrip(bool disk, bool scoped, string method)
    {
        WithPreservationStore(disk, (store, reopen, directory) =>
        {
            OwnerScope owner = PreservationOwner(scoped);
            string xml = PortableRoundTripXml("sr5")
                .Replace("<metatype>Human</metatype>", "", StringComparison.Ordinal)
                .Replace("<created>True</created>", "<created>False</created>", StringComparison.Ordinal)
                .Replace("<buildmethod>Priority</buildmethod>", $"<buildmethod>{method}</buildmethod>", StringComparison.Ordinal);
            WorkspaceService service = CreatePortableRoundTripService(store);
            WorkspaceImportDocument source = new(xml, "sr5");
            WorkspaceImportResult imported = scoped ? service.Import(owner, source) : service.Import(source);
            WorkspaceStoredDocument original = ReadPreservedWorkspace(store, owner, imported.Id);
            string payload = xml.Replace("Round Trip", "Pending replacement Ω", StringComparison.Ordinal)
                .Replace("</character>", "<!-- unfinished: café & opaque source bytes -->\r\n</character>", StringComparison.Ordinal);
            byte[] expectedBytes = Encoding.UTF8.GetBytes(payload);
            WorkspaceDocument replacement = original.Document with
            { State = original.Document.State with { Payload = payload } };

            var replaced = scoped
                ? service.ReplaceWorkspaceDocument(owner, imported.Id, original.ContentRevision, replacement)
                : service.ReplaceWorkspaceDocument(imported.Id, original.ContentRevision, replacement);
            Assert.IsTrue(replaced.Success, replaced.Error);
            Assert.AreEqual(original.ContentRevision + 1, replaced.Value!.ContentRevision);
            var saved = scoped
                ? service.Save(owner, imported.Id, replaced.Value.ContentRevision)
                : service.Save(imported.Id, replaced.Value.ContentRevision);
            Assert.IsTrue(saved.Success, saved.Error);
            WorkspaceStoredDocument beforeExport = ReadPreservedWorkspace(store, owner, imported.Id);
            Assert.AreEqual(replaced.Value.ContentRevision, beforeExport.SavedRevision);
            byte[] beforeExportBytes = ReadPreservationBytes(store, owner, imported.Id, directory);

            void AssertPendingDraft(WorkspaceService current, CharacterWorkspaceId id)
            {
                var validation = scoped ? current.Validate(owner, id) : current.Validate(id);
                Assert.IsNotNull(validation);
                Assert.IsTrue(validation.IsValid, JsonSerializer.Serialize(validation));
                var snapshot = scoped ? current.GetWorkspace(owner, id) : current.GetWorkspace(id);
                Assert.IsTrue(snapshot.Success, snapshot.Error);
                WorkspaceDocument document = snapshot.Value!.Document;
                Assert.AreEqual(replacement.PayloadEnvelope, document.PayloadEnvelope);
                Assert.AreEqual("sr5", document.RulesetId);
                Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, document.Format);
                Assert.IsFalse(document.Content.Contains("<metatype", StringComparison.Ordinal));
                StringAssert.Contains(document.Content, "<created>False</created>");
                StringAssert.Contains(document.Content, $"<buildmethod>{method}</buildmethod>");
                CollectionAssert.AreEqual(expectedBytes, Encoding.UTF8.GetBytes(document.Content));
                var downloaded = scoped ? current.Download(owner, id) : current.Download(id);
                Assert.IsTrue(downloaded.Success, downloaded.Error);
                Assert.AreEqual("sr5", downloaded.Value!.RulesetId);
                Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, downloaded.Value.Format);
                CollectionAssert.AreEqual(expectedBytes, Convert.FromBase64String(downloaded.Value.ContentBase64));
            }

            IWorkspaceStore reopened = reopen();
            AssertPreservedWorkspace(beforeExport, ReadPreservedWorkspace(reopened, owner, imported.Id));
            WorkspaceService restarted = CreatePortableRoundTripService(reopened);
            AssertPendingDraft(restarted, imported.Id);
            var exported = scoped ? restarted.Export(owner, imported.Id) : restarted.Export(imported.Id);
            Assert.IsTrue(exported.Success, exported.Error);
            WorkspaceExportReceipt receipt = exported.Value!;
            Assert.AreEqual("sr5", receipt.RulesetId);
            Assert.AreEqual(WorkspaceDocumentFormat.Json, receipt.Format);
            byte[] portableBytes = Convert.FromBase64String(receipt.ContentBase64);
            DataExportBundle bundle = JsonSerializer.Deserialize<DataExportBundle>(portableBytes)!;
            Assert.IsNotNull(bundle.NativeWorkspace);
            Assert.AreEqual(replacement.PayloadEnvelope, bundle.NativeWorkspace);
            CollectionAssert.AreEqual(expectedBytes, Encoding.UTF8.GetBytes(bundle.NativeWorkspace.Payload));
            Assert.IsFalse(bundle.Summary.Created);
            Assert.AreEqual(string.Empty, bundle.Summary.Metatype);
            Assert.AreEqual(method, bundle.Summary.BuildMethod);

            WithPreservationStore(disk, (receiverStore, reopenReceiver, receiverDirectory) =>
            {
                WorkspaceService receiver = CreatePortableRoundTripService(receiverStore);
                // Detect SR5 from the portable envelope rather than supplying an outer edition hint.
                WorkspaceImportDocument portable = WorkspaceImportDocument.FromUtf8Bytes(portableBytes, string.Empty, receipt.Format);
                WorkspaceImportResult received = scoped ? receiver.Import(owner, portable) : receiver.Import(portable);
                Assert.AreNotEqual(imported.Id, received.Id);
                Assert.AreEqual("sr5", received.RulesetId);
                Assert.IsFalse(received.Summary.Created);
                Assert.AreEqual(string.Empty, received.Summary.Metatype);
                Assert.AreEqual(method, received.Summary.BuildMethod);
                Assert.AreEqual(1L, received.ContentRevision);
                Assert.AreEqual(0L, received.SavedRevision);
                AssertPendingDraft(receiver, received.Id);
                var receiverSaved = scoped
                    ? receiver.Save(owner, received.Id, received.ContentRevision)
                    : receiver.Save(received.Id, received.ContentRevision);
                Assert.IsTrue(receiverSaved.Success, receiverSaved.Error);
                WorkspaceStoredDocument receivedSaved = ReadPreservedWorkspace(receiverStore, owner, received.Id);
                Assert.AreEqual(received.ContentRevision, receivedSaved.SavedRevision);
                byte[] receivedBytes = ReadPreservationBytes(receiverStore, owner, received.Id, receiverDirectory);
                IWorkspaceStore receiverReopened = reopenReceiver();
                AssertPreservedWorkspace(receivedSaved, ReadPreservedWorkspace(receiverReopened, owner, received.Id));
                AssertPendingDraft(CreatePortableRoundTripService(receiverReopened), received.Id);
                CollectionAssert.AreEqual(receivedBytes, ReadPreservationBytes(receiverReopened, owner, received.Id, receiverDirectory));
            });

            AssertPreservedWorkspace(beforeExport, ReadPreservedWorkspace(reopen(), owner, imported.Id));
            CollectionAssert.AreEqual(beforeExportBytes, ReadPreservationBytes(reopened, owner, imported.Id, directory));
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
