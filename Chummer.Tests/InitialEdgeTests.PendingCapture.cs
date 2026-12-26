using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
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
    [DataRow(Sr5RecoveryAction.Reserve)]
    [DataRow(Sr5RecoveryAction.Start)]
    [DataRow(Sr5RecoveryAction.Roll)]
    public void Unretained_active_recovery_refuses_same_revision_local_capture(Sr5RecoveryAction action)
    {
        using var fixture = new ReservationResolutionFixture(stun: true);
        // Session review enrolls current sources before Reserve. Use the supported
        // direct recovery API to exercise a genuinely new local capture instead.
        var request = PreparePendingCaptureActivity(fixture, action, retained: false);
        var saved = new FileWorkspaceStore(fixture.Context.Directory).Get(fixture.Context.WorkspaceId);
        Assert.IsTrue(saved.Success, saved.Error);
        Assert.IsTrue(Tx.Activities(saved.Value!.Document.AuxiliaryState.Sr5NaturalRecovery).Any(x => !Tx.Terminal(x)));
        Assert.IsFalse(File.Exists(fixture.ArchivePath), "This case exercises the active ledger without a session publication plan.");

        AssertPendingCaptureRefused(fixture);

        // The rejected capture must leave the original incarnation usable by
        // the next admitted recovery operation, without replaying a roll.
        int dice = fixture.Dice;
        ExecuteUncapturedRecovery(fixture, request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Cancel });
        Assert.AreEqual(dice, fixture.Dice);
        AssertCompletedPendingCaptureAllowed(fixture);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Active_recovery_accepts_unchanged_checkpoint_without_rewriting_evidence(bool retained)
    {
        using var fixture = new ReservationResolutionFixture(stun: true, native: retained);
        var request = PreparePendingCaptureActivity(fixture, Sr5RecoveryAction.Reserve, retained);
        using (var cold = fixture.Open())
        {
            var evidence = new PendingCaptureEvidence(fixture);
            long revision = JsonNode.Parse(File.ReadAllBytes(fixture.RunnerPath))!["ContentRevision"]!.GetValue<long>();
            var result = cold.Workspace.SaveCheckpoint(fixture.Context.WorkspaceId, revision);
            Assert.IsTrue(result.Success, result.Error);
            evidence.AssertUnchanged(fixture);
        }
        request = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Start };
        if (retained) ExecutePendingCaptureRecovery(fixture, request);
        else ExecuteUncapturedRecovery(fixture, request);
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    public void Uncommitted_reserve_plan_keeps_capture_custody_and_refuses_mutation_without_an_active_runner_entry()
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        var review = fixture.InterruptReserve();
        using (var cold = fixture.Open())
        {
            var saved = cold.Workspace.ReadNaturalRecovery(cold.Owners, cold.Lease, fixture.Context.WorkspaceId,
                fixture.Context.Resolver, (value, _, _, _) => value);
            Assert.IsFalse(Tx.Activities(saved.Document.AuxiliaryState.Sr5NaturalRecovery).Any(x => !Tx.Terminal(x)));
        }

        AssertPendingCapturedMutationRefused(fixture);

        using (var cold = fixture.Open())
        {
            var resolved = cold.Resolve(review);
            Assert.IsNull(resolved.Failure, resolved.Failure?.Code);
            Assert.AreEqual(review.Recovery.Command.Request.OperationId, resolved.Payload!.OperationId);
        }
        Assert.IsNotNull(fixture.Stored().Single().NoEffect);
        AssertTerminalCapturedMutationAllowed(fixture);
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow(Sr5RecoveryAction.Cancel)]
    [DataRow(Sr5RecoveryAction.Complete)]
    public void Unacknowledged_terminal_recovery_keeps_capture_custody_and_refuses_mutation_until_original_receipt_is_recovered(Sr5RecoveryAction action)
    {
        using var fixture = new ReservationResolutionFixture(stun: true, native: true);
        var request = PreparePendingCaptureActivity(fixture,
            action == Sr5RecoveryAction.Complete ? Sr5RecoveryAction.Roll : Sr5RecoveryAction.Reserve)
            with { OperationId = Guid.NewGuid(), Action = action };
        using (var interrupted = fixture.Open("lose-recovery-ack"))
        {
            var result = interrupted.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id,
                interrupted.Review(request), true, interrupted.Canonical);
            Assert.IsNotNull(result.Failure);
        }
        Assert.IsNull(fixture.Stored()[^1].Receipt);
        using (var cold = fixture.Open())
        {
            var saved = cold.Workspace.ReadNaturalRecovery(cold.Owners, cold.Lease, fixture.Context.WorkspaceId,
                fixture.Context.Resolver, (value, _, _, _) => value);
            Assert.IsTrue(Tx.Activities(saved.Document.AuxiliaryState.Sr5NaturalRecovery).All(Tx.Terminal));
        }

        AssertPendingCapturedMutationRefused(fixture);

        int dice = fixture.Dice;
        using (var cold = fixture.Open())
        {
            var recovered = cold.Play.RecoverNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id,
                request.OperationId, cold.Canonical);
            Assert.IsNull(recovered.Failure, recovered.Failure?.Code);
            Assert.AreEqual(request.OperationId, recovered.Payload!.Operation.Command.Request.OperationId);
        }
        Assert.IsTrue(JsonNode.Parse(File.ReadAllBytes(fixture.ArchivePath))!["Entries"]!.AsArray()[^1]!
            ["JournalAcknowledged"]!.GetValue<bool>());
        AssertTerminalCapturedMutationAllowed(fixture);
        Assert.AreEqual(dice, fixture.Dice);
    }

    [TestMethod]
    public void Local_capture_preserves_staged_recovery_evidence_after_acknowledged_cancel()
    {
        using var fixture = new ReservationResolutionFixture(stun: true, native: true);
        var request = PreparePendingCaptureActivity(fixture, Sr5RecoveryAction.Reserve);
        ExecutePendingCaptureRecovery(fixture, request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Cancel });
        // Retain a real archive postimage under its publication name. An
        // acknowledged ledger cannot authorize deleting this unresolved proof.
        string temporary = fixture.ArchivePath + ".tmp." + Guid.NewGuid().ToString("N");
        File.Copy(fixture.ArchivePath, temporary);
        byte[] before = File.ReadAllBytes(temporary);
        DateTime timestamp = File.GetLastWriteTimeUtc(temporary);

        AssertPendingCapturedMutationRefused(fixture, WorkspaceOperationOutcome.Unavailable);

        Assert.IsTrue(File.Exists(temporary));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(temporary));
        Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(temporary));
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    public void Local_capture_without_recovery_remains_available()
    {
        using var fixture = new ReservationResolutionFixture();
        AssertCompletedPendingCaptureAllowed(fixture);
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow(Sr5RecoveryAction.Cancel)]
    [DataRow(Sr5RecoveryAction.Complete)]
    public void Terminal_uncaptured_recovery_allows_confirmed_local_capture(Sr5RecoveryAction action)
    {
        using var fixture = new ReservationResolutionFixture(stun: true);
        var request = PreparePendingCaptureActivity(fixture,
            action == Sr5RecoveryAction.Complete ? Sr5RecoveryAction.Roll : Sr5RecoveryAction.Reserve,
            retained: false);
        var terminal = ExecuteUncapturedRecovery(fixture, request with { OperationId = Guid.NewGuid(), Action = action });
        Assert.IsTrue(Tx.Terminal(terminal.Activity));
        int dice = fixture.Dice;
        AssertCompletedPendingCaptureAllowed(fixture);
        Assert.AreEqual(dice, fixture.Dice);
    }

    [TestMethod]
    [DataRow(Sr5RecoveryAction.Reserve)]
    [DataRow(Sr5RecoveryAction.Start)]
    [DataRow(Sr5RecoveryAction.Roll)]
    public void Session_recovery_already_has_current_capture_and_refuses_metadata_without_retained_side_effects(Sr5RecoveryAction action)
    {
        using var fixture = new ReservationResolutionFixture(stun: true);
        Assert.IsNull(JsonNode.Parse(File.ReadAllBytes(fixture.RunnerPath))!["RetainedRuleSources"]?["CurrentEnvironment"]);
        var request = PreparePendingCaptureActivity(fixture, action);
        AssertPendingCapturedMutationRefused(fixture);
        int dice = fixture.Dice;
        using (var cold = fixture.Open())
        {
            var evidence = new PendingCaptureEvidence(fixture);
            var cancel = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Cancel };
            var command = cold.Workspace.ReadNaturalRecovery(cold.Owners, cold.Lease, fixture.Context.WorkspaceId,
                fixture.Context.Resolver, (saved, resolver, runtime, binding, current) =>
                    Tx.Review(OwnerScope.LocalSingleUser, saved, cancel, resolver, runtime, binding, current)
                        .Command with { ExplicitlyConfirmed = true });
            var refused = cold.Workspace.ExecuteNaturalRecovery(cold.Owners, cold.Lease, command,
                fixture.Context.Resolver, CancellationToken.None);
            Assert.AreEqual(Sr5RecoveryOutcome.Conflict, refused.Outcome,
                "Only the session can publish and acknowledge the terminal receipt for this interval.");
            evidence.AssertUnchanged(fixture);
        }
        ExecutePendingCaptureRecovery(fixture, request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Cancel });
        AssertTerminalCapturedMutationAllowed(fixture);
        Assert.AreEqual(dice, fixture.Dice);
    }

    private static Sr5RecoveryRequest PreparePendingCaptureActivity(ReservationResolutionFixture fixture, Sr5RecoveryAction action,
        bool retained = true)
    {
        Sr5RecoveryOperation Execute(Sr5RecoveryRequest next) => retained
            ? ExecutePendingCaptureRecovery(fixture, next).Operation : ExecuteUncapturedRecovery(fixture, next);
        var request = fixture.Request(CharacterSr5HealingTrack.Stun);
        Execute(request);
        if (action == Sr5RecoveryAction.Reserve) return request;
        request = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Start };
        var started = Execute(request);
        if (action == Sr5RecoveryAction.Start) return request;
        request = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Roll,
            GameTimeUtc = started.Activity.Started!.EligibleCompletionUtc };
        Execute(request);
        return request;
    }

    private static Sr5RecoveryOperation ExecuteUncapturedRecovery(ReservationResolutionFixture fixture, Sr5RecoveryRequest request)
    {
        var store = new FileWorkspaceStore(fixture.Context.Directory, fixture.Fault, () => { fixture.Dice++; return 4; });
        var saved = store.Get(fixture.Context.WorkspaceId);
        Assert.IsTrue(saved.Success, saved.Error);
        var command = Tx.Review(OwnerScope.LocalSingleUser, saved.Value!, request, fixture.Context.Resolver,
            store.NaturalRecoveryRuntimeDigest).Command with { ExplicitlyConfirmed = true };
        var result = store.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, command, fixture.Context.Resolver, CancellationToken.None);
        Assert.AreEqual(Sr5RecoveryOutcome.Applied, result.Outcome);
        Assert.IsNotNull(result.Operation);
        return result.Operation;
    }

    private static SessionNaturalRecoveryReceipt ExecutePendingCaptureRecovery(ReservationResolutionFixture fixture, Sr5RecoveryRequest request)
    {
        using var live = fixture.Open();
        var result = live.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id,
            live.Review(request), true, live.Canonical);
        Assert.IsNull(result.Failure, result.Failure?.Code);
        return result.Payload!;
    }

    private static void AssertPendingCaptureRefused(ReservationResolutionFixture fixture)
    {
        var before = JsonNode.Parse(File.ReadAllBytes(fixture.RunnerPath))!;
        Assert.IsNull(before["RetainedRuleSources"]?["CurrentEnvironment"],
            "Historical retained sources alone do not mean this runner has a current capture.");
        using var cold = fixture.Open();
        var evidence = new PendingCaptureEvidence(fixture);
        var bridge = new WorkspaceRoamingRuleEnvironmentBridge(cold.Workspace, cold.Owners, fixture.Context.Resolver, fixture.Context.Queries);
        using var exported = bridge.Export(cold.Owners.Capture(), fixture.Context.WorkspaceId);
        using var review = bridge.ReviewLocalCapture(cold.Owners.Capture(), exported);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome,
            string.Join(",", review.Result.Blockers ?? []));
        Assert.AreEqual(before["ContentRevision"]!.GetValue<long>(), exported.Continuation.Snapshot.Workspace.ContentRevision);
        Assert.AreEqual(before["LocalHistory"]!["IncarnationId"]!.GetValue<string>(), review.Result.Target!.IncarnationId);
        evidence.AssertUnchanged(fixture);
        var result = bridge.ConfirmLocalCapture(review);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Unavailable, result.Outcome);
        Assert.IsTrue(result.Blockers!.Contains("restore-outcome-requires-recovery"));
        // A late writer refusal is insufficient if RestorePrivateClosure already
        // published captures into the proposed replacement incarnation.
        evidence.AssertUnchanged(fixture);
    }

    private static void AssertPendingCapturedMutationRefused(ReservationResolutionFixture fixture,
        WorkspaceOperationOutcome expected = WorkspaceOperationOutcome.Conflict)
    {
        using var cold = fixture.Open();
        var evidence = new PendingCaptureEvidence(fixture);
        AssertCaptureAlreadyCurrent(fixture, cold);
        evidence.AssertUnchanged(fixture);
        var result = EditPendingCaptureMetadata(fixture, cold);
        Assert.IsFalse(result.Success);
        Assert.AreEqual(expected, result.Outcome, result.Error);
        evidence.AssertUnchanged(fixture);
    }

    private static void AssertCaptureAlreadyCurrent(ReservationResolutionFixture fixture, ReservationSession cold)
    {
        Assert.IsNotNull(JsonNode.Parse(File.ReadAllBytes(fixture.RunnerPath))!["RetainedRuleSources"]?["CurrentEnvironment"],
            "An admitted current capture must remain in custody without a replacement incarnation.");
        var bridge = new WorkspaceRoamingRuleEnvironmentBridge(cold.Workspace, cold.Owners, fixture.Context.Resolver, fixture.Context.Queries);
        using var exported = bridge.Export(cold.Owners.Capture(), fixture.Context.WorkspaceId);
        using var review = bridge.ReviewLocalCapture(cold.Owners.Capture(), exported);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.AlreadyCurrent, review.Result.Outcome,
            string.Join(",", review.Result.Blockers ?? []));
        CollectionAssert.AreEqual(new[] { "private-closure-already-current" }, review.Result.Blockers!.ToArray());
        // A denied review carries no confirmation bytes. It cannot reach the
        // writer or grant a replacement incarnation, even with explicit confirm.
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.ReviewConsumed, bridge.ConfirmLocalCapture(review).Outcome);
    }

    private const string PendingCaptureAlias = "After recovery custody check";

    private static CommandResult<WorkspaceMetadataResult> EditPendingCaptureMetadata(ReservationResolutionFixture fixture,
        ReservationSession cold)
    {
        var codecs = new RulesetWorkspaceCodecResolver([new Sr5WorkspaceCodec(fixture.Context.Queries,
            new XmlCharacterSectionQueries(new CharacterSectionService()), new XmlCharacterMetadataCommands(new CharacterFileService()))]);
        long revision = JsonNode.Parse(File.ReadAllBytes(fixture.RunnerPath))!["ContentRevision"]!.GetValue<long>();
        return cold.Workspace.UpdateMetadataCurrent(cold.Owners, cold.Owners.Capture(), cold.Lease, fixture.Context.WorkspaceId,
            revision, new UpdateWorkspaceMetadata(null, PendingCaptureAlias, null), codecs);
    }

    private static void AssertTerminalCapturedMutationAllowed(ReservationResolutionFixture fixture)
    {
        using var cold = fixture.Open();
        var evidence = new PendingCaptureEvidence(fixture);
        AssertCaptureAlreadyCurrent(fixture, cold);
        var before = JsonNode.Parse(File.ReadAllBytes(fixture.RunnerPath))!;
        long revision = before["ContentRevision"]!.GetValue<long>();
        var checkpoint = cold.Workspace.SaveCheckpoint(fixture.Context.WorkspaceId, revision);
        Assert.IsTrue(checkpoint.Success, checkpoint.Error);
        evidence.AssertUnchanged(fixture);

        byte[] archive = File.ReadAllBytes(fixture.ArchivePath);
        string journal = fixture.JournalBytes();
        var result = EditPendingCaptureMetadata(fixture, cold);
        Assert.IsTrue(result.Success, result.Error);
        Assert.AreEqual(PendingCaptureAlias, result.Value!.Profile.Alias);
        Assert.AreEqual(revision + 1, result.Value.ContentRevision);
        var after = JsonNode.Parse(File.ReadAllBytes(fixture.RunnerPath))!;
        Assert.IsTrue(JsonNode.DeepEquals(before["LocalHistory"], after["LocalHistory"]));
        Assert.IsTrue(JsonNode.DeepEquals(before["RetainedRuleSources"]!["RestoreReceipts"],
            after["RetainedRuleSources"]!["RestoreReceipts"]));
        CollectionAssert.AreEqual(archive, File.ReadAllBytes(fixture.ArchivePath));
        Assert.AreEqual(journal, fixture.JournalBytes());
    }

    private static void AssertCompletedPendingCaptureAllowed(ReservationResolutionFixture fixture)
    {
        var before = JsonNode.Parse(File.ReadAllBytes(fixture.RunnerPath))!;
        Assert.IsNull(before["RetainedRuleSources"]?["CurrentEnvironment"]);
        byte[]? archive = File.Exists(fixture.ArchivePath) ? File.ReadAllBytes(fixture.ArchivePath) : null;
        string? journal = archive is null ? null : fixture.JournalBytes();
        using var cold = fixture.Open();
        var bridge = new WorkspaceRoamingRuleEnvironmentBridge(cold.Workspace, cold.Owners, fixture.Context.Resolver, fixture.Context.Queries);
        using var exported = bridge.Export(cold.Owners.Capture(), fixture.Context.WorkspaceId);
        using var review = bridge.ReviewLocalCapture(cold.Owners.Capture(), exported);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome,
            string.Join(",", review.Result.Blockers ?? []));
        var result = bridge.ConfirmLocalCapture(review);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, result.Outcome,
            string.Join(",", result.Blockers ?? []));

        var after = JsonNode.Parse(File.ReadAllBytes(fixture.RunnerPath))!;
        Assert.AreEqual(before["ContentRevision"]!.GetValue<long>(), after["ContentRevision"]!.GetValue<long>());
        Assert.AreEqual(before["SavedRevision"]!.GetValue<long>(), after["SavedRevision"]!.GetValue<long>());
        Assert.IsTrue(JsonNode.DeepEquals(before["Envelope"], after["Envelope"]));
        Assert.IsTrue(JsonNode.DeepEquals(before["AuxiliaryState"], after["AuxiliaryState"]));
        Assert.AreNotEqual(before["LocalHistory"]!["IncarnationId"]!.GetValue<string>(),
            after["LocalHistory"]!["IncarnationId"]!.GetValue<string>());
        Assert.IsNotNull(after["RetainedRuleSources"]?["CurrentEnvironment"]);
        var captured = new PendingCaptureEvidence(fixture);
        AssertCaptureAlreadyCurrent(fixture, cold);
        captured.AssertUnchanged(fixture);
        if (archive is not null)
        {
            CollectionAssert.AreEqual(archive, File.ReadAllBytes(fixture.ArchivePath));
            Assert.AreEqual(journal, fixture.JournalBytes());
        }
        else Assert.IsFalse(File.Exists(fixture.ArchivePath), "Local capture cannot manufacture a recovery publication plan.");
    }

    private sealed class PendingCaptureEvidence
    {
        private readonly byte[] runner;
        private readonly DateTime timestamp;
        private readonly byte[] slot;
        private readonly string persisted;
        private readonly string[] directories;
        private readonly int dice;

        internal PendingCaptureEvidence(ReservationResolutionFixture fixture)
        {
            runner = File.ReadAllBytes(fixture.RunnerPath);
            timestamp = File.GetLastWriteTimeUtc(fixture.RunnerPath);
            slot = File.ReadAllBytes(fixture.RunnerPath + ".slot");
            persisted = fixture.PersistedBytes();
            directories = Directory.GetDirectories(fixture.Context.Directory, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal).ToArray();
            dice = fixture.Dice;
        }

        internal void AssertUnchanged(ReservationResolutionFixture fixture)
        {
            CollectionAssert.AreEqual(runner, File.ReadAllBytes(fixture.RunnerPath));
            Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(fixture.RunnerPath));
            CollectionAssert.AreEqual(slot, File.ReadAllBytes(fixture.RunnerPath + ".slot"));
            Assert.IsTrue(persisted == fixture.PersistedBytes(),
                "A refusal must not publish retained captures or alter runner, slot, archive, journal or staged evidence.");
            CollectionAssert.AreEqual(directories, Directory.GetDirectories(fixture.Context.Directory, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal).ToArray(), "A refusal must not create retained-capture incarnation directories.");
            Assert.AreEqual(dice, fixture.Dice, "Capture and refused edits cannot draw recovery dice.");
        }
    }
}
