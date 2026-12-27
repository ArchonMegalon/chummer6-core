using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Tx = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    [TestMethod]
    [DataRow(false, Sr5RecoveryAction.Reserve)]
    [DataRow(true, Sr5RecoveryAction.Reserve)]
    [DataRow(false, Sr5RecoveryAction.Start)]
    [DataRow(true, Sr5RecoveryAction.Start)]
    [DataRow(false, Sr5RecoveryAction.Roll)]
    [DataRow(true, Sr5RecoveryAction.Roll)]
    [DataRow(false, Sr5RecoveryAction.Complete)]
    [DataRow(true, Sr5RecoveryAction.Complete)]
    [DataRow(false, Sr5RecoveryAction.Cancel)]
    [DataRow(true, Sr5RecoveryAction.Cancel)]
    public void Ordinary_entry_paths_preserve_actual_flushed_recovery_records(bool retained, Sr5RecoveryAction action)
    {
        using var fixture = new PendingTempFixture(retained);
        var request = fixture.Request;
        Sr5RecoveryResult? previous = null;
        if (action != Sr5RecoveryAction.Reserve)
        {
            previous = fixture.Execute(request);
            Assert.AreEqual(Sr5RecoveryOutcome.Applied, previous.Outcome);
        }
        if (action is Sr5RecoveryAction.Roll or Sr5RecoveryAction.Complete)
        {
            request = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Start };
            previous = fixture.Execute(request);
            Assert.AreEqual(Sr5RecoveryOutcome.Applied, previous.Outcome);
            request = request with { GameTimeUtc = previous.Operation!.Activity.Started!.EligibleCompletionUtc };
        }
        if (action == Sr5RecoveryAction.Complete)
        {
            previous = fixture.Execute(request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Roll });
            Assert.AreEqual(Sr5RecoveryOutcome.Applied, previous.Outcome);
        }
        request = request with { OperationId = Guid.NewGuid(), Action = action };
        // Review before the interruption so confirmation exercises the mutation
        // preflight with the same revision, rather than a failed display read.
        var bridge = new WorkspaceRoamingRuleEnvironmentBridge(
            FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Context.Directory, fixture.Context.Queries),
            fixture.Owners, fixture.Context.Resolver, fixture.Context.Queries);
        using var exported = action == Sr5RecoveryAction.Reserve && !retained
            ? bridge.Export(fixture.Owners.Capture(), fixture.Context.WorkspaceId) : null;
        using var capture = exported is not null ? bridge.ReviewLocalCapture(fixture.Owners.Capture(), exported) : null;
        if (capture is not null)
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, capture.Result.Outcome,
                string.Join(",", capture.Result.Blockers ?? []));
        byte[] published = File.ReadAllBytes(fixture.Runner);
        DateTime publishedAt = File.GetLastWriteTimeUtc(fixture.Runner);
        fixture.Fault.Arm(fixture.Runner, FileWorkspaceStoreFaultStage.AfterTempFileFlushed);
        var interrupted = fixture.Execute(request);
        Assert.AreNotEqual(Sr5RecoveryOutcome.Applied, interrupted.Outcome);
        Assert.IsTrue(fixture.Fault.Fired);
        var command = fixture.LastConfirmedCommand;
        Assert.IsNotNull(command);
        Assert.IsTrue(command.ExplicitlyConfirmed);
        Assert.AreEqual(request, command.Request);
        string temporary = RestorePendingTemp(fixture.Fault);
        CollectionAssert.AreEqual(published, File.ReadAllBytes(fixture.Runner),
            "Restoring the flushed record must leave the published runner preimage unchanged.");
        Assert.AreEqual(publishedAt, File.GetLastWriteTimeUtc(fixture.Runner));
        CollectionAssert.AreEqual(fixture.Fault.TemporaryBytes!, File.ReadAllBytes(temporary));
        var staged = JsonNode.Parse(fixture.Fault.TemporaryBytes!)!;
        var operation = staged["AuxiliaryState"]!["Sr5NaturalRecovery"]!["Operations"]!.AsArray().Last()!;
        Assert.AreEqual(request.OperationId, operation["Command"]!["Request"]!["OperationId"]!.GetValue<Guid>());
        Assert.AreEqual(Tx.Digest(command), operation["CommandDigest"]!.GetValue<string>());
        if (action == Sr5RecoveryAction.Roll)
        {
            Assert.IsTrue(fixture.Dice > 0, "The retained temporary must contain the actual entropy-bearing publication.");
            int[] rolled = operation["Activity"]!["Roll"]!["Dice"]!.AsArray().Select(die => die!.GetValue<int>()).ToArray();
            CollectionAssert.AreEqual(Enumerable.Repeat(4, fixture.Dice).ToArray(), rolled);
        }
        Assert.IsFalse(File.Exists(fixture.Runner + ".recovery-continuations.v1.json"),
            "This covers active/unretained evidence independently of session plans.");
        File.WriteAllText(fixture.Runner + ".tmp.00000000000000000000000000000000", "earlier ordinary stale file");
        long revision = JsonNode.Parse(File.ReadAllBytes(fixture.Runner))!["ContentRevision"]!.GetValue<long>();
        int dice = fixture.Dice;
        int confirmations = fixture.Confirmations;
        var evidence = CapturePendingTempEvidence(fixture.Runner);
        // Include retained capture storage and every related sidecar, including
        // directories: rejection must preserve both evidence and its location.
        string persisted = fixture.PersistedBytes();
        var directories = Directory.GetDirectories(fixture.Context.Directory, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).ToArray();
        void AssertRecoveryEvidence()
        {
            Assert.AreEqual(dice, fixture.Dice, "Retrying a confirmed command cannot draw any more dice.");
            Assert.AreEqual(confirmations, fixture.Confirmations, "The original confirmation must be reused.");
            Assert.AreSame(command, fixture.LastConfirmedCommand);
            Assert.AreEqual(persisted, fixture.PersistedBytes());
            CollectionAssert.AreEqual(directories,
                Directory.GetDirectories(fixture.Context.Directory, "*", SearchOption.AllDirectories)
                    .Order(StringComparer.Ordinal).ToArray());
            AssertPendingTempEvidence(evidence);
        }

        // Execute before any ordinary entry path can attempt cleanup. Reuse the
        // command that produced the flushed record, without another read/review.
        var cold = fixture.Open();
        Sr5RecoveryResult retried;
        if (retained)
        {
            using var lease = fixture.AcquireOwner();
            retried = cold.ExecuteNaturalRecovery(fixture.Owners, lease, command,
                fixture.Context.Resolver, CancellationToken.None);
        }
        else
        {
            retried = cold.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, command,
                fixture.Context.Resolver, CancellationToken.None);
        }
        AssertRecoveryEvidence();
        // This is a complete, readable recovery record with conflicting pending
        // authority. Unavailable authority is covered separately below.
        Assert.AreEqual(Sr5RecoveryOutcome.Conflict, retried.Outcome);
        Assert.IsNull(retried.Operation, "The pending operation must not be applied or acknowledged.");

        if (action == Sr5RecoveryAction.Reserve)
        {
            using (var lease = fixture.AcquireOwner())
            {
                var result = EditPendingTempMetadata(fixture, lease, revision);
                Assert.IsFalse(result.Success);
                Assert.AreEqual(WorkspaceOperationOutcome.Conflict, result.Outcome, result.Error);
            }
            AssertRecoveryEvidence();
            if (capture is not null)
            {
                Assert.AreEqual(revision, exported!.Continuation.Snapshot.Workspace.ContentRevision);
                var result = bridge.ConfirmLocalCapture(capture);
                Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Unavailable, result.Outcome);
                Assert.IsTrue(result.Blockers!.Contains("restore-outcome-requires-recovery"));
                AssertRecoveryEvidence();
            }
        }
        foreach (string entry in PendingTempEntryPaths)
        {
            using var lease = fixture.AcquireOwner();
            ExercisePendingTempEntry(entry, fixture.Open(), fixture.Owners, lease,
                fixture.Context.WorkspaceId, revision);
            AssertRecoveryEvidence();
        }
        CollectionAssert.AreEqual(fixture.Fault.TemporaryBytes!, File.ReadAllBytes(temporary));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Unavailable_staged_recovery_authority_refuses_metadata_and_checkpoint_without_consuming_evidence(bool retained)
    {
        using var fixture = new PendingTempFixture(retained);
        fixture.Fault.Arm(fixture.Runner, FileWorkspaceStoreFaultStage.AfterTempFileFlushed);
        Assert.AreNotEqual(Sr5RecoveryOutcome.Applied, fixture.Execute(fixture.Request).Outcome);
        Assert.IsTrue(fixture.Fault.Fired);
        string temporary = RestorePendingTemp(fixture.Fault);
        var staged = JsonNode.Parse(fixture.Fault.TemporaryBytes!)!;
        // Valid JSON with unavailable recovery authority must not be classified
        // as an ordinary stale, non-record payload.
        staged["AuxiliaryState"]!["Sr5NaturalRecovery"]!["Operations"] = null;
        File.WriteAllText(temporary, staged.ToJsonString());
        long revision = JsonNode.Parse(File.ReadAllBytes(fixture.Runner))!["ContentRevision"]!.GetValue<long>();
        var evidence = CapturePendingTempEvidence(fixture.Runner);
        using (var lease = fixture.AcquireOwner())
        {
            var result = EditPendingTempMetadata(fixture, lease, revision);
            Assert.IsFalse(result.Success);
            Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, result.Outcome, result.Error);
        }
        AssertPendingTempEvidence(evidence);
        Assert.IsFalse(fixture.Open().SaveCheckpoint(fixture.Context.WorkspaceId, revision).Success);
        AssertPendingTempEvidence(evidence);
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow("runner")]
    [DataRow("slot")]
    [DataRow("archive")]
    [DataRow("archive-directory")]
    [DataRow("corrupt-archive")]
    public void Pending_reserve_plan_preserves_exact_temporary_and_conflicting_sidecars(string conflict)
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        var review = fixture.InterruptReserve();
        string temporary = RestorePendingTemp(fixture.Fault);
        using (var cold = fixture.Open())
        {
            var saved = cold.Workspace.ReadNaturalRecovery(cold.Owners, cold.Lease,
                fixture.Context.WorkspaceId, fixture.Context.Resolver, (value, _, _, _) => value);
            Assert.IsFalse(Tx.Activities(saved.Document.AuxiliaryState.Sr5NaturalRecovery).Any(x => !Tx.Terminal(x)),
                "Reserve has a durable plan but no active runner entry yet.");
        }
        string? conflictDirectory = null;
        if (conflict == "slot")
            File.WriteAllBytes(fixture.RunnerPath + ".slot.tmp.conflict", File.ReadAllBytes(fixture.RunnerPath + ".slot"));
        if (conflict == "archive")
            File.WriteAllBytes(fixture.ArchivePath + ".tmp.conflict", File.ReadAllBytes(fixture.ArchivePath));
        if (conflict == "archive-directory")
        {
            conflictDirectory = fixture.ArchivePath + ".tmp.conflict";
            Directory.CreateDirectory(conflictDirectory);
            File.WriteAllBytes(Path.Combine(conflictDirectory, "evidence"), fixture.Fault.TemporaryBytes!);
        }
        if (conflict == "corrupt-archive") File.AppendAllText(fixture.ArchivePath, "interrupted tail");
        long revision = JsonNode.Parse(File.ReadAllBytes(fixture.RunnerPath))!["ContentRevision"]!.GetValue<long>();
        string journal = fixture.JournalBytes();
        var evidence = CapturePendingTempEvidence(fixture.RunnerPath);
        foreach (string entry in PendingTempEntryPaths)
        {
            using var cold = fixture.Open();
            ExercisePendingTempEntry(entry, cold.Workspace, cold.Owners, cold.Lease,
                fixture.Context.WorkspaceId, revision);
            AssertPendingTempEvidence(evidence);
            Assert.AreEqual(journal, fixture.JournalBytes());
            if (conflictDirectory is not null)
                CollectionAssert.AreEqual(fixture.Fault.TemporaryBytes!, File.ReadAllBytes(Path.Combine(conflictDirectory, "evidence")));
        }
        using (var cold = fixture.Open())
            Assert.IsNotNull(cold.Resolve(review).Failure, "Ordinary cleanup cannot manufacture proof of no effect.");
        AssertPendingTempEvidence(evidence);
        Assert.AreEqual(journal, fixture.JournalBytes());
        Assert.AreEqual(0, fixture.Dice);
        CollectionAssert.AreEqual(fixture.Fault.TemporaryBytes!, File.ReadAllBytes(temporary));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Pending_reserve_plan_without_a_runner_temporary_still_fences_ordinary_cleanup(bool priorAcknowledgement)
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        if (priorAcknowledgement) AcknowledgePendingTempCancellation(fixture);
        fixture.InterruptReserve(priorTerminalCount: priorAcknowledgement ? 2 : 0);
        // The thrown fault has already removed its own temporary, unlike a crash.
        // A separate ordinary stale file must not cause the pending plan to be ignored.
        Assert.IsFalse(File.Exists(fixture.Fault.TemporaryPath));
        File.WriteAllText(fixture.RunnerPath + ".tmp.ordinary", "ordinary stale payload");
        var evidence = CapturePendingTempEvidence(fixture.RunnerPath);
        long revision = JsonNode.Parse(File.ReadAllBytes(fixture.RunnerPath))!["ContentRevision"]!.GetValue<long>();
        using var cold = fixture.Open();
        Assert.IsFalse(cold.Workspace.SaveCheckpoint(fixture.Context.WorkspaceId, revision).Success);
        AssertPendingTempEvidence(evidence);
    }

    [TestMethod]
    public void Ordinary_entry_paths_preserve_the_actual_interrupted_no_effect_acknowledgement()
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        var review = fixture.InterruptReserve();
        string acknowledgement = fixture.RetainAcknowledgementTemporary(review);
        File.WriteAllText(fixture.RunnerPath + ".tmp.ordinary", "ordinary stale payload");
        var evidence = CapturePendingTempEvidence(fixture.RunnerPath);
        string journal = fixture.JournalBytes();
        long revision = JsonNode.Parse(File.ReadAllBytes(fixture.RunnerPath))!["ContentRevision"]!.GetValue<long>();
        foreach (string entry in PendingTempEntryPaths)
        {
            using var cold = fixture.Open();
            ExercisePendingTempEntry(entry, cold.Workspace, cold.Owners, cold.Lease,
                fixture.Context.WorkspaceId, revision);
            AssertPendingTempEvidence(evidence);
            Assert.AreEqual(journal, fixture.JournalBytes());
        }
        Assert.IsTrue(File.Exists(acknowledgement));
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow("checkpoint")]
    [DataRow("display")]
    public void Ordinary_unretained_entry_paths_still_clean_stale_files(string entry)
    {
        using var fixture = new PendingTempFixture(retained: false);
        byte[] runner = File.ReadAllBytes(fixture.Runner);
        DateTime time = File.GetLastWriteTimeUtc(fixture.Runner);
        string temporary = fixture.Runner + ".tmp.ordinary";
        File.WriteAllText(temporary, "ordinary stale payload");
        var store = fixture.Open();
        using var lease = fixture.AcquireOwner();
        if (entry == "display")
            Assert.IsTrue(store.GetCurrentDisplayWorkspace(fixture.Owners, lease.Stamp, lease, fixture.Context.WorkspaceId).Success);
        else
            Assert.IsTrue(store.SaveCheckpoint(fixture.Context.WorkspaceId,
                JsonNode.Parse(runner)!["ContentRevision"]!.GetValue<long>()).Success);
        Assert.IsFalse(File.Exists(temporary));
        CollectionAssert.AreEqual(runner, File.ReadAllBytes(fixture.Runner));
        Assert.AreEqual(time, File.GetLastWriteTimeUtc(fixture.Runner));
    }

    [TestMethod]
    [DataRow("absent")]
    [DataRow("cancelled")]
    [DataRow("no-effect")]
    public void Ordinary_stale_files_are_cleaned_when_recovery_evidence_is_absent_or_acknowledged(string acknowledged)
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        if (acknowledged == "cancelled") AcknowledgePendingTempCancellation(fixture);
        if (acknowledged == "no-effect")
        {
            var review = fixture.InterruptReserve();
            using var session = fixture.Open();
            var resolved = session.Resolve(review);
            Assert.IsNull(resolved.Failure, resolved.Failure?.Code);
        }
        byte[] runner = File.ReadAllBytes(fixture.RunnerPath);
        DateTime time = File.GetLastWriteTimeUtc(fixture.RunnerPath);
        byte[]? archive = File.Exists(fixture.ArchivePath) ? File.ReadAllBytes(fixture.ArchivePath) : null;
        string earlier = fixture.RunnerPath + ".tmp.a", later = fixture.RunnerPath + ".tmp.z";
        File.WriteAllText(earlier, "ordinary interrupted payload");
        File.WriteAllBytes(later, runner); // An unchanged terminal ledger is not a new recovery publication.
        using var cold = fixture.Open();
        long revision = JsonNode.Parse(runner)!["ContentRevision"]!.GetValue<long>();
        Assert.IsTrue(cold.Workspace.SaveCheckpoint(fixture.Context.WorkspaceId, revision).Success);
        Assert.IsFalse(File.Exists(earlier));
        Assert.IsFalse(File.Exists(later));
        CollectionAssert.AreEqual(runner, File.ReadAllBytes(fixture.RunnerPath));
        Assert.AreEqual(time, File.GetLastWriteTimeUtc(fixture.RunnerPath));
        if (archive is not null) CollectionAssert.AreEqual(archive, File.ReadAllBytes(fixture.ArchivePath));
        Assert.AreEqual(0, fixture.Dice);
    }

    private static void AcknowledgePendingTempCancellation(ReservationResolutionFixture fixture)
    {
        using var session = fixture.Open();
        var request = fixture.Request();
        var reserved = session.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id,
            session.Review(request), true, session.Canonical);
        Assert.IsNull(reserved.Failure, reserved.Failure?.Code);
        var cancelled = session.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id,
            session.Review(request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Cancel }), true, session.Canonical);
        Assert.IsNull(cancelled.Failure, cancelled.Failure?.Code);
    }

    private static readonly string[] PendingTempEntryPaths = ["get", "checkpoint", "delete", "display"];

    private static CommandResult<WorkspaceMetadataResult> EditPendingTempMetadata(PendingTempFixture fixture,
        IOwnerContextLease lease, long revision)
    {
        var codecs = new RulesetWorkspaceCodecResolver([new Sr5WorkspaceCodec(fixture.Context.Queries,
            new XmlCharacterSectionQueries(new CharacterSectionService()), new XmlCharacterMetadataCommands(new CharacterFileService()))]);
        return fixture.Open().UpdateMetadataCurrent(fixture.Owners, fixture.Owners.Capture(), lease,
            fixture.Context.WorkspaceId, revision, new UpdateWorkspaceMetadata(null, "Pending Reserve metadata", null), codecs);
    }

    private static void ExercisePendingTempEntry(string entry, FileWorkspaceStore store, ReadbackOwners1414 owners,
        IOwnerContextLease lease, CharacterWorkspaceId id, long revision)
    {
        switch (entry)
        {
            case "get": _ = store.Get(id); break;
            case "checkpoint": Assert.IsFalse(store.SaveCheckpoint(id, revision).Success); break;
            case "delete": Assert.IsFalse(store.Delete(id, revision).Success); break;
            case "display": _ = store.GetCurrentDisplayWorkspace(owners, lease.Stamp, lease, id); break;
            default: Assert.Fail("Unknown public entry path."); break;
        }
    }

    private static string RestorePendingTemp(ReservationPublicationFault fault)
    {
        // The exception executes finally. Re-create the actual flushed bytes at
        // their exact name to model a process exit before finally, without a build
        // or a timing-dependent child process. No production recovery is invoked.
        string path = fault.TemporaryPath!;
        Assert.IsNotNull(fault.TemporaryBytes);
        Assert.IsFalse(File.Exists(path));
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(fault.TemporaryBytes); stream.Flush(flushToDisk: true);
        }
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.SetLastWriteTimeUtc(path, new DateTime(2041, 2, 3, 4, 5, 6, DateTimeKind.Utc));
        return path;
    }

    private sealed record PendingTempBytes(string Path, byte[] Bytes, DateTime LastWrite, UnixFileMode? Mode);
    private static PendingTempBytes[] CapturePendingTempEvidence(string runner) =>
        Directory.GetFiles(Path.GetDirectoryName(runner)!, Path.GetFileName(runner) + "*")
            .Order(StringComparer.Ordinal).Select(path => new PendingTempBytes(path, File.ReadAllBytes(path),
                File.GetLastWriteTimeUtc(path), OperatingSystem.IsWindows() ? null : File.GetUnixFileMode(path))).ToArray();

    private static void AssertPendingTempEvidence(IReadOnlyList<PendingTempBytes> evidence)
    {
        CollectionAssert.AreEqual(evidence.Select(x => x.Path).ToArray(), Directory.GetFiles(
            Path.GetDirectoryName(evidence[0].Path)!, Path.GetFileName(evidence[0].Path).Split(".json", StringSplitOptions.None)[0] + ".json*")
            .Order(StringComparer.Ordinal).ToArray(), "No evidence may be consumed, copied or renamed.");
        foreach (var item in evidence)
        {
            CollectionAssert.AreEqual(item.Bytes, File.ReadAllBytes(item.Path), item.Path);
            Assert.AreEqual(item.LastWrite, File.GetLastWriteTimeUtc(item.Path), item.Path);
            if (!OperatingSystem.IsWindows() && item.Mode is { } mode)
                Assert.AreEqual(mode, File.GetUnixFileMode(item.Path), item.Path);
        }
    }

    private sealed class PendingTempFixture : IDisposable
    {
        internal readonly CharacterCreationFinalizationServiceTests.ReadyContext Context;
        internal readonly ReservationPublicationFault Fault = new();
        internal readonly ReadbackOwners1414 Owners = new();
        internal int Dice;
        internal int Confirmations { get; private set; }
        internal Sr5RecoveryCommand? LastConfirmedCommand { get; private set; }
        private readonly bool retained;
        internal string Runner => Directory.GetFiles(Context.Directory, Context.WorkspaceId.Value + ".json", SearchOption.AllDirectories).Single();
        internal Sr5RecoveryRequest Request => new(Context.WorkspaceId, Guid.NewGuid(), Guid.NewGuid(), Sr5RecoveryAction.Reserve,
            CharacterSr5HealingTrack.Stun, new DateTimeOffset(2078, 3, 21, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2078, 3, 21, 0, 0, 0, TimeSpan.Zero));
        internal PendingTempFixture(bool retained)
        {
            this.retained = retained;
            Context = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true, beforeDrafts: xml =>
            {
                xml.SetElementValue(CharacterCreationLifestyleMechanicsRules.CapabilityElement, CharacterCreationLifestyleMechanicsRules.Capability);
                xml.SetElementValue("physicalcmfilled", 3);
                xml.SetElementValue("stuncmfilled", 3);
                xml.Add(new XElement("calendar", new XElement("week", new XElement("guid", "fea3c680-d3c0-4696-9aa4-68fedbdfad83"),
                    new XElement("year", 2078), new XElement("week", 12), new XElement("notes", ""),
                    new XElement("notesColor", CharacterCareerCalendarRules.DefaultNotesColor))));
            });
            InitialEdgeTests.Finalize(Context);
            if (retained)
            {
                var store = FileWorkspaceStore.CreateWithRetainedRuleSources(Context.Directory, Context.Queries);
                var bridge = new WorkspaceRoamingRuleEnvironmentBridge(store, Owners, Context.Resolver, Context.Queries);
                using var exported = bridge.Export(Owners.Capture(), Context.WorkspaceId);
                using var review = bridge.ReviewLocalCapture(Owners.Capture(), exported);
                Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome);
                Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, bridge.ConfirmLocalCapture(review).Outcome);
            }
            Assert.AreEqual(retained, JsonNode.Parse(File.ReadAllBytes(Runner))!["RetainedRuleSources"] is not null);
        }
        internal FileWorkspaceStore Open() => retained
            ? FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(Context.Directory, Context.Queries, Fault, () => { Dice++; return 4; })
            : new FileWorkspaceStore(Context.Directory, Fault, () => { Dice++; return 4; });
        internal IOwnerContextLease AcquireOwner()
        {
            Assert.IsTrue(Owners.TryAcquire(Owners.Capture(), out var lease)); return lease!;
        }
        internal string PersistedBytes() => string.Join("|", Directory.EnumerateFiles(Context.Directory, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(path => path + ":" + Convert.ToBase64String(File.ReadAllBytes(path))));
        private Sr5RecoveryCommand Confirm(Sr5RecoveryCommand command)
        {
            Confirmations++;
            return LastConfirmedCommand = command with { ExplicitlyConfirmed = true };
        }
        internal Sr5RecoveryResult Execute(Sr5RecoveryRequest request)
        {
            var store = Open();
            if (!retained)
            {
                var saved = store.Get(Context.WorkspaceId).Value!;
                var command = Confirm(Tx.Review(OwnerScope.LocalSingleUser, saved, request, Context.Resolver,
                    store.NaturalRecoveryRuntimeDigest).Command);
                return store.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, command, Context.Resolver, CancellationToken.None);
            }
            using var lease = AcquireOwner();
            var current = store.ReadNaturalRecovery(Owners, lease, Context.WorkspaceId, Context.Resolver,
                (saved, resolver, runtime, binding, imported) => Confirm(Tx.Review(OwnerScope.LocalSingleUser, saved, request,
                    resolver, runtime, binding, imported).Command));
            return store.ExecuteNaturalRecovery(Owners, lease, current, Context.Resolver, CancellationToken.None);
        }
        public void Dispose() => Context.Dispose();
    }
}
