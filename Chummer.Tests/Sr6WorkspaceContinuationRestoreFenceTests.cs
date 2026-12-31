using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Chummer.Application.LifeModules;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.LifeModules;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

// Reuses the real bootstrap/finalization fixture. Authority-fence tests use a fake
// validator; the recovered-predecessor journey uses the real SR6 validator and store.
public sealed partial class Sr6CareerAttributeAdvancementTests
{
    private const int ContinuationFenceMaximumBytes = 16 * 1024 * 1024;

    [TestMethod]
    public void Sr6_recovered_restore_matches_only_its_reviewed_existing_predecessor_after_slot_rotation()
    {
        using var fixture = new Fixture(3);
        string directory = Path.Combine(Path.GetTempPath(), "sr6-predecessor-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileWorkspaceStore(directory);
            var service = new WorkspaceContinuationRestoreService(store, fixture.Owner, new RejectSr5(),
                new XmlCharacterFileQueries(new CharacterFileService()), new ContinuationFenceCatalog(),
                ContinuationFenceMaximumBytes, sr6Validator: new Sr6WorkspaceContinuationValidator());
            OwnerContextStamp owner = fixture.Owner.Capture();
            using var initialReview = service.Review(owner, ContinuationFenceBytes(fixture));
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, initialReview.Result.Outcome,
                JsonSerializer.Serialize(initialReview.Result));
            var initial = service.Confirm(initialReview, explicitlyConfirmed: true);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, initial.Outcome, JsonSerializer.Serialize(initial));
            Assert.IsNotNull(initial.Receipt);
            Assert.IsFalse(WorkspaceContinuationRestoreService.MatchesReviewedPredecessor(
                owner, initialReview.Result.Target!, initial.Receipt), "Creation has no existing predecessor.");

            Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, fixture.Advance(fixture.Command(fixture.Quote())).Outcome);
            Assert.AreEqual(Sr6CareerAttributeOutcome.Applied, fixture.Advance(fixture.Command(fixture.Quote())).Outcome);
            byte[] sourceBefore = File.ReadAllBytes(fixture.RecordPath);
            using var review = service.Review(owner, ContinuationFenceBytes(fixture));
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome,
                JsonSerializer.Serialize(review.Result));
            var predecessor = review.Result.Target!;
            Assert.IsTrue(predecessor.Exists);
            Assert.IsNotNull(predecessor.SlotGeneration);
            Assert.AreEqual(initial.Receipt.IncarnationId, predecessor.IncarnationId);
            Assert.AreEqual(ContinuationProofDigest(owner, predecessor, review.OperationId,
                review.SnapshotDigest!, review.SourceDigest!), review.AdmissionDigest);

            var applied = service.Confirm(review, explicitlyConfirmed: true);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, applied.Outcome, JsonSerializer.Serialize(applied));
            Assert.IsNotNull(applied.Receipt);
            Assert.IsNotNull(applied.Target);
            Assert.IsTrue(applied.Receipt.ContentRevision > predecessor.ContentRevision);
            Assert.AreNotEqual(predecessor.IncarnationId, applied.Receipt.IncarnationId);
            Assert.AreNotEqual(predecessor.SlotGeneration, applied.Target.SlotGeneration);
            Assert.AreEqual(fixture.Read().ContentRevision, store.Get(fixture.Id).Value!.ContentRevision);
            Assert.AreEqual(fixture.Read().Document.Content, store.Get(fixture.Id).Value!.Document.Content);

            string path = Path.Combine(directory, "workspaces", fixture.Id.Value + ".json");
            byte[] restoredBytes = File.ReadAllBytes(path);
            byte[] restoredSlot = File.ReadAllBytes(path + ".slot");
            var recovered = service.Recover(owner, fixture.Id, review.OperationId, review.AdmissionDigest!);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Recovered, recovered.Outcome);
            Assert.AreEqual(applied.Receipt, recovered.Receipt);
            var receipt = recovered.Receipt!;
            Assert.IsTrue(WorkspaceContinuationRestoreService.MatchesReviewedPredecessor(owner, predecessor, receipt));
            Assert.IsFalse(WorkspaceContinuationRestoreService.MatchesReviewedPredecessor(owner, recovered.Target!, receipt));

            OwnerContextStamp[] otherOwners =
            [
                owner with { Owner = new OwnerScope("someone-else") },
                owner with { Owner = new OwnerScope(owner.Owner.Value) },
                owner with { AuthorityInstanceId = "another-authority" },
                owner with { TransitionRevision = owner.TransitionRevision + 1 }
            ];
            foreach (var other in otherOwners)
                Assert.IsFalse(WorkspaceContinuationRestoreService.MatchesReviewedPredecessor(other, predecessor, receipt));

            var changedTargets = new Dictionary<string, WorkspaceContinuationRestoreTarget>
            {
                ["owner"] = predecessor with { OwnerId = "someone-else" },
                ["workspace"] = predecessor with { WorkspaceId = new("another-runner") },
                ["existence"] = predecessor with { Exists = false },
                ["incarnation"] = predecessor with { IncarnationId = Guid.NewGuid().ToString("N") },
                ["content revision"] = predecessor with { ContentRevision = predecessor.ContentRevision + 1 },
                ["saved revision"] = predecessor with { SavedRevision = predecessor.SavedRevision - 1 },
                ["snapshot"] = predecessor with { SnapshotDigest = new string('d', 64) },
                ["rotated slot"] = predecessor with { SlotGeneration = applied.Target.SlotGeneration },
                ["missing slot"] = predecessor with { SlotGeneration = null }
            };
            foreach (var (field, changed) in changedTargets)
                Assert.IsFalse(WorkspaceContinuationRestoreService.MatchesReviewedPredecessor(owner, changed, receipt), field);

            WorkspaceContinuationRestoreReceipt[] changedReceipts =
            [
                receipt with { OperationId = Guid.NewGuid() },
                receipt with { AdmissionDigest = new string('d', 64) },
                receipt with { AdmissionDigest = "A" + receipt.AdmissionDigest[1..] },
                receipt with { AdmissionDigest = null! },
                receipt with { SnapshotDigest = new string('d', 64) },
                receipt with { SourceDigest = "sha256:" + new string('d', 64) }
            ];
            foreach (var changed in changedReceipts)
                Assert.IsFalse(WorkspaceContinuationRestoreService.MatchesReviewedPredecessor(owner, predecessor, changed));

            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.ReviewConsumed, service.Confirm(review, true).Outcome);
            CollectionAssert.AreEqual(restoredBytes, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(restoredSlot, File.ReadAllBytes(path + ".slot"));
            CollectionAssert.AreEqual(sourceBefore, File.ReadAllBytes(fixture.RecordPath));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void Continuation_reviewed_predecessor_keeps_the_known_v1_byte_contract()
    {
        // Literal UTF-8 bytes and SHA-256 calculated independently of the production builder.
        const string wire = """
            {"Contract":"chummer.local-continuation-restore-admission/v1","Operation":"12345678-1234-5678-90ab-1234567890ab","Owner":{"Owner":{"Value":"local-single-user","NormalizedValue":"local-single-user","UsesLocalSingleUserValue":true,"IsLocalSingleUser":true},"AuthorityInstanceId":"review-authority","TransitionRevision":7,"IsValid":true},"Target":{"OwnerId":"local-single-user","WorkspaceId":{"Value":"runner_6"},"Exists":true,"IncarnationId":"11111111111111111111111111111111","ContentRevision":12,"SavedRevision":11,"SnapshotDigest":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","SlotGeneration":"22222222222222222222222222222222"},"Candidate":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","Source":"sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc"}
            """;
        var (owner, predecessor, receipt) = ContinuationProofVector();
        Assert.AreEqual(receipt.AdmissionDigest, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(wire))));
        Assert.AreEqual(receipt.AdmissionDigest, ContinuationProofDigest(owner, predecessor, receipt.OperationId,
            receipt.SnapshotDigest, receipt.SourceDigest));
        Assert.IsTrue(WorkspaceContinuationRestoreService.MatchesReviewedPredecessor(owner, predecessor, receipt));
        Assert.IsFalse(WorkspaceContinuationRestoreService.MatchesReviewedPredecessor(owner, null!, receipt));
        Assert.IsFalse(WorkspaceContinuationRestoreService.MatchesReviewedPredecessor(owner, predecessor, null!));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Continuation_reviewed_predecessor_binds_an_originally_absent_slot_and_exact_owner_stamp(bool localOwner)
    {
        var (owner, predecessor, receipt) = ContinuationProofVector();
        if (!localOwner) owner = owner with { Owner = new OwnerScope("RunnerOwner") };
        predecessor = predecessor with { OwnerId = owner.Owner.NormalizedValue, SlotGeneration = null };
        receipt = receipt with { AdmissionDigest = ContinuationProofDigest(owner, predecessor, receipt.OperationId,
            receipt.SnapshotDigest, receipt.SourceDigest) };
        Assert.IsTrue(WorkspaceContinuationRestoreService.MatchesReviewedPredecessor(owner, predecessor, receipt));
        Assert.IsFalse(WorkspaceContinuationRestoreService.MatchesReviewedPredecessor(owner,
            predecessor with { SlotGeneration = new string('2', 32) }, receipt));
        if (!localOwner)
            Assert.IsFalse(WorkspaceContinuationRestoreService.MatchesReviewedPredecessor(
                owner with { Owner = new OwnerScope("runnerowner") }, predecessor, receipt),
                "A normalized owner value does not replace the original stamp in the V1 proof.");
    }

    [TestMethod]
    [DataRow("owner-empty")]
    [DataRow("owner-untrusted-local")]
    [DataRow("authority-empty")]
    [DataRow("transition-negative")]
    [DataRow("target-owner")]
    [DataRow("workspace-empty")]
    [DataRow("workspace-path")]
    [DataRow("target-missing")]
    [DataRow("target-incarnation-empty")]
    [DataRow("target-incarnation-format")]
    [DataRow("target-incarnation-case")]
    [DataRow("target-revision-zero")]
    [DataRow("target-saved-negative")]
    [DataRow("target-saved-ahead")]
    [DataRow("target-snapshot")]
    [DataRow("slot-empty")]
    [DataRow("slot-format")]
    [DataRow("slot-case")]
    [DataRow("operation-empty")]
    [DataRow("snapshot-format")]
    [DataRow("snapshot-unchanged")]
    [DataRow("source-unprefixed")]
    [DataRow("source-case")]
    [DataRow("source-null")]
    [DataRow("incarnation-empty")]
    [DataRow("incarnation-format")]
    [DataRow("incarnation-case")]
    [DataRow("incarnation-unchanged")]
    [DataRow("revision-equal")]
    [DataRow("revision-lower")]
    [DataRow("saved-negative")]
    [DataRow("saved-ahead")]
    [DataRow("timestamp-default")]
    [DataRow("timestamp-offset")]
    public void Continuation_reviewed_predecessor_rejects_invalid_structure_even_with_matching_v1_digest(string field)
    {
        var (owner, predecessor, receipt) = ContinuationProofVector();
        switch (field)
        {
            case "owner-empty": owner = owner with { Owner = new OwnerScope(" ") };
                predecessor = predecessor with { OwnerId = string.Empty }; break;
            case "owner-untrusted-local": owner = owner with { Owner = new OwnerScope("local-single-user") }; break;
            case "authority-empty": owner = owner with { AuthorityInstanceId = " " }; break;
            case "transition-negative": owner = owner with { TransitionRevision = -1 }; break;
            case "target-owner": predecessor = predecessor with { OwnerId = "another-owner" }; break;
            case "workspace-empty": predecessor = predecessor with { WorkspaceId = default }; break;
            case "workspace-path": predecessor = predecessor with { WorkspaceId = new("../runner") }; break;
            case "target-missing": predecessor = predecessor with { Exists = false }; break;
            case "target-incarnation-empty": predecessor = predecessor with { IncarnationId = Guid.Empty.ToString("N") }; break;
            case "target-incarnation-format": predecessor = predecessor with { IncarnationId = Guid.NewGuid().ToString("D") }; break;
            case "target-incarnation-case": predecessor = predecessor with { IncarnationId = new string('A', 32) }; break;
            case "target-revision-zero": predecessor = predecessor with { ContentRevision = 0, SavedRevision = 0 }; break;
            case "target-saved-negative": predecessor = predecessor with { SavedRevision = -1 }; break;
            case "target-saved-ahead": predecessor = predecessor with { SavedRevision = predecessor.ContentRevision + 1 }; break;
            case "target-snapshot": predecessor = predecessor with { SnapshotDigest = new string('A', 64) }; break;
            case "slot-empty": predecessor = predecessor with { SlotGeneration = Guid.Empty.ToString("N") }; break;
            case "slot-format": predecessor = predecessor with { SlotGeneration = " " }; break;
            case "slot-case": predecessor = predecessor with { SlotGeneration = new string('A', 32) }; break;
            case "operation-empty": receipt = receipt with { OperationId = Guid.Empty }; break;
            case "snapshot-format": receipt = receipt with { SnapshotDigest = new string('B', 64) }; break;
            case "snapshot-unchanged": receipt = receipt with { SnapshotDigest = predecessor.SnapshotDigest! }; break;
            case "source-unprefixed": receipt = receipt with { SourceDigest = new string('c', 64) }; break;
            case "source-case": receipt = receipt with { SourceDigest = receipt.SourceDigest.ToUpperInvariant() }; break;
            case "source-null": receipt = receipt with { SourceDigest = null! }; break;
            case "incarnation-empty": receipt = receipt with { IncarnationId = Guid.Empty.ToString("N") }; break;
            case "incarnation-format": receipt = receipt with { IncarnationId = Guid.NewGuid().ToString("D") }; break;
            case "incarnation-case": receipt = receipt with { IncarnationId = new string('A', 32) }; break;
            case "incarnation-unchanged": receipt = receipt with { IncarnationId = predecessor.IncarnationId! }; break;
            case "revision-equal": receipt = receipt with { ContentRevision = predecessor.ContentRevision,
                SavedRevision = predecessor.ContentRevision }; break;
            case "revision-lower": receipt = receipt with { ContentRevision = predecessor.ContentRevision - 1,
                SavedRevision = predecessor.ContentRevision - 1 }; break;
            case "saved-negative": receipt = receipt with { SavedRevision = -1 }; break;
            case "saved-ahead": receipt = receipt with { SavedRevision = receipt.ContentRevision + 1 }; break;
            case "timestamp-default": receipt = receipt with { RestoredAtUtc = default }; break;
            case "timestamp-offset": receipt = receipt with { RestoredAtUtc = receipt.RestoredAtUtc.ToOffset(TimeSpan.FromHours(1)) }; break;
            default: Assert.Fail("Unknown field: " + field); break;
        }

        receipt = receipt with { AdmissionDigest = ContinuationProofDigest(owner, predecessor, receipt.OperationId,
            receipt.SnapshotDigest, receipt.SourceDigest) };
        Assert.IsFalse(WorkspaceContinuationRestoreService.MatchesReviewedPredecessor(owner, predecessor, receipt), field);
    }

    private static (OwnerContextStamp Owner, WorkspaceContinuationRestoreTarget Target,
        WorkspaceContinuationRestoreReceipt Receipt) ContinuationProofVector()
        => (new(OwnerScope.LocalSingleUser, "review-authority", 7),
            new("local-single-user", new("runner_6"), true, new string('1', 32), 12, 11,
                new string('a', 64), new string('2', 32)),
            new(Guid.Parse("12345678-1234-5678-90ab-1234567890ab"),
                "6e4883e4476d6a13c789f32f2aee58689d22c987c26762c1b50c21b6ae0099ab",
                new string('b', 64), "sha256:" + new string('c', 64), new string('3', 32),
                13, 13, new DateTimeOffset(2026, 12, 27, 0, 0, 0, TimeSpan.Zero)));

    private static string ContinuationProofDigest(OwnerContextStamp owner, WorkspaceContinuationRestoreTarget target,
        Guid operation, string snapshot, string source)
    {
        using var bytes = new MemoryStream();
        using (var json = new Utf8JsonWriter(bytes))
        {
            json.WriteStartObject();
            json.WriteString("Contract", "chummer.local-continuation-restore-admission/v1");
            json.WriteString("Operation", operation);
            json.WritePropertyName("Owner");
            JsonSerializer.Serialize(json, owner);
            json.WritePropertyName("Target");
            JsonSerializer.Serialize(json, target);
            json.WriteString("Candidate", snapshot);
            json.WriteString("Source", source);
            json.WriteEndObject();
        }
        return Convert.ToHexStringLower(SHA256.HashData(bytes.ToArray()));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Sr6_continuation_changed_or_unavailable_authority_before_confirm_never_reaches_restore(bool unavailable)
    {
        using var fixture = new Fixture(3);
        byte[] before = File.ReadAllBytes(fixture.RecordPath);
        var validator = new ContinuationFenceValidator(fixture.Owner.Capture().Owner);
        var store = new ContinuationFenceStore();
        var service = ContinuationFenceService(fixture, store, validator);
        using var review = service.Review(fixture.Owner.Capture(), ContinuationFenceBytes(fixture));
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome);
        Assert.AreEqual(2, validator.Calls, "Review must freshly check authority under its own owner lease.");

        validator.Change(unavailable);
        var result = service.Confirm(review, explicitlyConfirmed: true);

        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Rejected, result.Outcome);
        CollectionAssert.Contains(result.Blockers!.ToArray(), "continuation-review-stale");
        Assert.AreEqual(3, validator.Calls);
        Assert.AreEqual(0, store.RestoreCalls);
        Assert.AreEqual(0, store.Published);
        Assert.IsNull(result.Receipt);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.ReviewConsumed,
            service.Confirm(review, explicitlyConfirmed: true).Outcome);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(fixture.RecordPath));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Sr6_continuation_changed_or_unavailable_authority_at_final_fence_prevents_publication(bool unavailable)
    {
        using var fixture = new Fixture(3);
        byte[] before = File.ReadAllBytes(fixture.RecordPath);
        var validator = new ContinuationFenceValidator(fixture.Owner.Capture().Owner);
        var store = new ContinuationFenceStore { BeforeFinalFence = () => validator.Change(unavailable) };
        var service = ContinuationFenceService(fixture, store, validator);
        using var review = service.Review(fixture.Owner.Capture(), ContinuationFenceBytes(fixture));
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome);

        var result = service.Confirm(review, explicitlyConfirmed: true);

        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Unavailable, result.Outcome);
        CollectionAssert.Contains(result.Blockers!.ToArray(), "restore-outcome-requires-recovery");
        Assert.AreEqual(4, validator.Calls, "The store fence must recheck after confirmation's evaluation.");
        Assert.AreEqual(1, store.RestoreCalls);
        Assert.AreEqual(0, store.Published);
        Assert.IsNull(result.Receipt);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.ReviewConsumed,
            service.Confirm(review, explicitlyConfirmed: true).Outcome);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(fixture.RecordPath));
    }

    [TestMethod]
    public void Sr6_continuation_restore_without_explicit_validator_opt_in_stays_rejected()
    {
        using var fixture = new Fixture(3);
        var store = new ContinuationFenceStore();
        var service = ContinuationFenceService(fixture, store, validator: null);
        using var review = service.Review(fixture.Owner.Capture(), ContinuationFenceBytes(fixture));

        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Rejected, review.Result.Outcome);
        Assert.AreEqual(0, store.InspectCalls);
        Assert.AreEqual(0, store.RestoreCalls);
        Assert.IsNull(review.AdmissionDigest);
    }

    [TestMethod]
    [DataRow("completion")]
    [DataRow("rule-source")]
    [DataRow("sourcebooks")]
    public void Sr6_continuation_validator_does_not_admit_completion_or_special_source_scopes(string scope)
    {
        using var fixture = new Fixture(3);
        var validator = new ContinuationFenceValidator(fixture.Owner.Capture().Owner);
        var evaluator = new WorkspaceContinuationCandidateEvaluator(fixture.Owner, new RejectSr5(),
            new XmlCharacterFileQueries(new CharacterFileService()), new ContinuationFenceCatalog(),
            ruleSourceExecutionSchema: scope == "rule-source" ? "special-scope" : null,
            sourcebookSelection: scope == "sourcebooks", sr6Validator: validator);

        var result = evaluator.Evaluate(fixture.Owner.Capture(), ContinuationFenceBytes(fixture),
            ContinuationFenceMaximumBytes, includeCompletionInputs: scope == "completion");

        Assert.IsFalse(result.CurrentDraftChecksPassed);
        CollectionAssert.Contains(result.BoundaryBlockers.ToArray(), "continuation-runtime-unsupported");
        Assert.AreEqual(0, validator.Calls);
        Assert.IsNull(result.CompletionInputs);
    }

    private static WorkspaceContinuationRestoreService ContinuationFenceService(Fixture fixture,
        ContinuationFenceStore store, ISr6WorkspaceContinuationValidator? validator)
        => new(store, fixture.Owner, new RejectSr5(), new XmlCharacterFileQueries(new CharacterFileService()),
            new ContinuationFenceCatalog(), ContinuationFenceMaximumBytes, sr6Validator: validator);

    private static byte[] ContinuationFenceBytes(Fixture fixture)
    {
        var saved = fixture.Read();
        var snapshot = new WorkspaceContinuationSnapshot(fixture.Owner.Capture().Owner.NormalizedValue,
            new(saved.Id, saved.Document, saved.LastUpdatedUtc, saved.ContentRevision, saved.SavedRevision), []);
        return WorkspaceContinuationCodec.Encode(new(snapshot, WorkspaceContinuationSnapshotDigest.Compute(snapshot)),
            ContinuationFenceMaximumBytes);
    }

    private sealed class ContinuationFenceValidator(OwnerScope expectedOwner) : ISr6WorkspaceContinuationValidator
    {
        private string _digest = "sha256:" + new string('a', 64);
        private bool _available = true;
        public int Calls { get; private set; }

        public void Change(bool unavailable)
        {
            _available = !unavailable;
            _digest = "sha256:" + new string('b', 64);
        }

        public bool TryValidate(WorkspaceStoredDocument candidate, OwnerScope owner, out string? authorityDigest)
        {
            Calls++;
            Assert.AreEqual(expectedOwner, owner);
            Assert.AreEqual("sr6", candidate.Document.RulesetId);
            Assert.IsNotNull(candidate.Document.AuxiliaryState.Sr6CreationFinalizationArchive);
            Assert.IsNull(candidate.LocalHistory, "Imported authority must never fabricate local replay provenance.");
            authorityDigest = _available ? _digest : null;
            return _available;
        }
    }

    private sealed class ContinuationFenceCatalog : ILifeModulesCatalogService
    {
        public LifeModuleCatalogAuthorityDto GetAuthority() => throw Unexpected();
        public IReadOnlyList<LifeModuleStageDto> GetStages() => throw Unexpected();
        public IReadOnlyList<LifeModuleSummaryDto> GetModules(string? stage = null) => throw Unexpected();
        public IReadOnlyList<LifeModuleLegalOptionDto> GetOptionProjections(string? stage = null,
            IReadOnlyCollection<string>? enabledSources = null) => throw Unexpected();
        private static AssertFailedException Unexpected() => new("An SR6 continuation must not consult SR5 Life Modules.");
    }

    private sealed class ContinuationFenceStore : IWorkspaceStore, IWorkspaceContinuationRestoreCapability
    {
        public int InspectCalls { get; private set; }
        public int RestoreCalls { get; private set; }
        public int Published { get; private set; }
        public Action? BeforeFinalFence { get; init; }
        public bool SupportsWorkspaceContinuationRestore => true;

        public WorkspaceContinuationRestoreResult InspectRestoreTarget(OwnerScope owner, CharacterWorkspaceId id)
        {
            InspectCalls++;
            return new(WorkspaceContinuationRestoreOutcome.Available,
                Target: new(owner.NormalizedValue, id, false, null, 0, 0, null));
        }

        public WorkspaceContinuationRestoreResult RestoreContinuation(WorkspaceContinuationRestoreAdmission admission)
        {
            RestoreCalls++;
            Assert.IsTrue(admission.TryOpenSnapshot(out var snapshot));
            Assert.IsNotNull(snapshot);
            BeforeFinalFence?.Invoke();
            admission.ValidateFinalFence();
            Published++;
            return new(WorkspaceContinuationRestoreOutcome.Applied, admission.Receipt);
        }

        public WorkspaceStoreMutationResult CreateWorkspaceDocument(WorkspaceDocument document) => throw Unexpected();
        public WorkspaceStoreMutationResult CreateWorkspaceDocument(OwnerScope owner, WorkspaceDocument document) => throw Unexpected();
        public IReadOnlyList<WorkspaceStoreEntry> List() => throw Unexpected();
        public IReadOnlyList<WorkspaceStoreEntry> List(OwnerScope owner) => throw Unexpected();
        public WorkspaceStoreReadResult Get(CharacterWorkspaceId id) => throw Unexpected();
        public WorkspaceStoreReadResult Get(OwnerScope owner, CharacterWorkspaceId id) => throw Unexpected();
        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(CharacterWorkspaceId id, long revision,
            WorkspaceDocument document) => throw Unexpected();
        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(OwnerScope owner, CharacterWorkspaceId id,
            long revision, WorkspaceDocument document) => throw Unexpected();
        public WorkspaceStoreMutationResult SaveCheckpoint(CharacterWorkspaceId id, long revision) => throw Unexpected();
        public WorkspaceStoreMutationResult SaveCheckpoint(OwnerScope owner, CharacterWorkspaceId id, long revision) => throw Unexpected();
        public WorkspaceStoreMutationResult Delete(CharacterWorkspaceId id, long revision) => throw Unexpected();
        public WorkspaceStoreMutationResult Delete(OwnerScope owner, CharacterWorkspaceId id, long revision) => throw Unexpected();
        private static AssertFailedException Unexpected() => new("Restore must use its explicit capability only.");
    }
}
