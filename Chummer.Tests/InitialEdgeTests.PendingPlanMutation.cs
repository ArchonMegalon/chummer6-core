using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Chummer.Application.Characters;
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
    [DataRow(false, 0)]
    [DataRow(true, 0)]
    [DataRow(false, 2)]
    public void Pending_reserve_plan_refuses_metadata_without_an_active_runner_entry(bool missingJournal, int priorTerminalCount)
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        if (priorTerminalCount != 0)
        {
            var terminal = PreparePendingPlanTerminal(fixture, Sr5RecoveryAction.Cancel);
            ExecutePendingPlanRecovery(fixture, terminal);
            Assert.AreEqual(priorTerminalCount, fixture.Stored().Count);
        }
        var review = fixture.InterruptReserve(priorTerminalCount);
        using (var cold = fixture.Open())
        {
            var saved = cold.Workspace.ReadNaturalRecovery(cold.Owners, cold.Lease, fixture.Context.WorkspaceId,
                fixture.Context.Resolver, (value, _, _, _) => value);
            Assert.IsFalse(Tx.Activities(saved.Document.AuxiliaryState.Sr5NaturalRecovery).Any(x => !Tx.Terminal(x)));
        }
        string scope = fixture.JournalScope;
        string retained = Path.Combine(fixture.Context.Directory, "retained-journal");
        // Model missing journal publication without discarding the retained evidence.
        // The guard must use the canonical plan, never infer an acknowledgement.
        if (missingJournal) Directory.Move(scope, retained);
        string before = fixture.PersistedBytes();
        AssertPendingPlanEditRefused(fixture);
        Assert.AreEqual(before, fixture.PersistedBytes());
        if (missingJournal) Directory.Move(retained, scope);

        using (var cold = fixture.Open())
        {
            var resolved = cold.Resolve(review);
            Assert.IsNull(resolved.Failure, resolved.Failure?.Code);
            Assert.AreEqual(review.Recovery.Command.Request.OperationId, resolved.Payload!.OperationId);
        }
        Assert.IsNotNull(fixture.Stored()[^1].NoEffect);
        AssertPendingPlanEditAllowed(fixture);
        Assert.AreEqual(0, fixture.Dice, "Refusal and no-effect resolution cannot draw recovery dice.");
    }

    [TestMethod]
    [DataRow(Sr5RecoveryAction.Complete, false)]
    [DataRow(Sr5RecoveryAction.Cancel, false)]
    [DataRow(Sr5RecoveryAction.Complete, true)]
    [DataRow(Sr5RecoveryAction.Cancel, true)]
    public void Terminal_postimage_refuses_metadata_until_journal_and_archive_acknowledge(
        Sr5RecoveryAction action, bool interruptArchiveAcknowledgement)
    {
        using var fixture = new ReservationResolutionFixture(stun: true, native: true);
        var request = PreparePendingPlanTerminal(fixture, action);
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
            Assert.AreEqual(action == Sr5RecoveryAction.Complete ? Sr5RecoveryPhase.Completed : Sr5RecoveryPhase.Cancelled,
                saved.Document.AuxiliaryState.Sr5NaturalRecovery!.Operations[^1].Activity.Phase);
        }
        if (interruptArchiveAcknowledgement)
        {
            fixture.Fault.Arm(fixture.ArchivePath, FileWorkspaceStoreFaultStage.AfterTempFileFlushed);
            using var interrupted = fixture.Open();
            Assert.IsNotNull(interrupted.Play.RecoverNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id,
                request.OperationId, interrupted.Canonical).Failure);
            Assert.IsTrue(fixture.Fault.Fired);
            Assert.IsNotNull(fixture.Stored()[^1].Receipt);
        }
        int dice = fixture.Dice;
        string before = fixture.PersistedBytes();
        AssertPendingPlanEditRefused(fixture);
        Assert.AreEqual(before, fixture.PersistedBytes(), "Pending acknowledgement must retain the exact recoverable postimage.");
        using (var cold = fixture.Open())
        {
            // An unchanged checkpoint stays usable and must not rewrite the postimage.
            Assert.IsTrue(cold.Workspace.SaveCheckpoint(fixture.Context.WorkspaceId, PendingPlanRevision(fixture)).Success);
            Assert.AreEqual(before, fixture.PersistedBytes());
            var recovered = cold.Play.RecoverNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id,
                request.OperationId, cold.Canonical);
            Assert.IsNull(recovered.Failure, recovered.Failure?.Code);
            Assert.AreEqual(request.OperationId, recovered.Payload!.Operation.Command.Request.OperationId);
        }
        var plans = JsonNode.Parse(File.ReadAllText(fixture.ArchivePath))!["Entries"]!.AsArray();
        Assert.IsTrue(plans[^1]!["JournalAcknowledged"]!.GetValue<bool>());
        Assert.IsTrue(plans.Take(plans.Count - 1).All(x => x!["JournalAcknowledged"] is null),
            "Historical Reserve/Start/Roll rows do not receive individual archive acknowledgement flags.");
        AssertPendingPlanEditAllowed(fixture);
        Assert.AreEqual(dice, fixture.Dice, "Recovery observes the original result without replaying entropy.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void No_effect_journal_requires_archive_acknowledgement_before_metadata(bool retainTemporary)
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        var review = fixture.InterruptReserve();
        string? temporary = null;
        if (retainTemporary) temporary = fixture.RetainAcknowledgementTemporary(review);
        else
        {
            using var interrupted = fixture.Open("after-journal");
            Assert.IsNotNull(interrupted.Resolve(review).Failure);
        }
        Assert.IsNotNull(fixture.Stored().Single().NoEffect);
        Assert.IsNull(JsonNode.Parse(File.ReadAllText(fixture.ArchivePath))!["Entries"]![0]!["NoEffect"]);
        string before = fixture.PersistedBytes();
        AssertPendingPlanEditRefused(fixture);
        Assert.AreEqual(before, fixture.PersistedBytes(), "Refused edits must preserve retained acknowledgement bytes.");
        using (var cold = fixture.Open())
        {
            var resolved = cold.Resolve(review);
            Assert.IsNull(resolved.Failure, resolved.Failure?.Code);
        }
        if (temporary is not null) Assert.IsFalse(File.Exists(temporary));
        AssertPendingPlanEditAllowed(fixture);
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow("json")]
    [DataRow("digest")]
    [DataRow("null-receipt")]
    [DataRow("directory")]
    [DataRow("locked")]
    [DataRow("missing-with-temporary")]
    [DataRow("unproven-ack")]
    public void Unreadable_or_unproven_continuation_archive_refuses_metadata_and_preserves_evidence(string fault)
    {
        using var fixture = new ReservationResolutionFixture(native: true);
        fixture.InterruptReserve();
        string retained = fixture.ArchivePath + ".tmp." + Guid.NewGuid().ToString("N");
        switch (fault)
        {
            case "json": File.WriteAllText(fixture.ArchivePath, "{"); break;
            case "digest":
                var invalid = JsonNode.Parse(File.ReadAllText(fixture.ArchivePath))!;
                invalid["Digest"] = "invalid";
                File.WriteAllText(fixture.ArchivePath, invalid.ToJsonString());
                break;
            case "null-receipt": fixture.AlterPlan(x => x with { Receipt = null! }); break;
            case "unproven-ack": fixture.AlterPlan(x => x with { JournalAcknowledged = true }); break;
            case "directory":
                File.Move(fixture.ArchivePath, fixture.ArchivePath + ".retained");
                Directory.CreateDirectory(fixture.ArchivePath);
                break;
            case "missing-with-temporary": File.Move(fixture.ArchivePath, retained); break;
        }
        string before = fixture.PersistedBytes();
        using (var locked = fault == "locked"
            ? new FileStream(fixture.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.None) : null)
            AssertPendingPlanEditRefused(fixture);
        Assert.AreEqual(before, fixture.PersistedBytes());
        if (fault == "directory") Assert.IsTrue(Directory.Exists(fixture.ArchivePath));
        if (fault == "missing-with-temporary") Assert.IsTrue(File.Exists(retained));
        Assert.AreEqual(0, fixture.Dice);
    }

    private static Sr5RecoveryRequest PreparePendingPlanTerminal(ReservationResolutionFixture fixture, Sr5RecoveryAction action)
    {
        var request = fixture.Request(CharacterSr5HealingTrack.Stun);
        // Physical fixtures are used for old Cancel rows; Cancel needs no roll.
        if (action == Sr5RecoveryAction.Cancel) request = fixture.Request();
        ExecutePendingPlanRecovery(fixture, request);
        if (action == Sr5RecoveryAction.Complete)
        {
            request = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Start };
            var started = ExecutePendingPlanRecovery(fixture, request);
            request = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Roll,
                GameTimeUtc = started.Operation.Activity.Started!.EligibleCompletionUtc };
            ExecutePendingPlanRecovery(fixture, request);
        }
        return request with { OperationId = Guid.NewGuid(), Action = action };
    }

    private static SessionNaturalRecoveryReceipt ExecutePendingPlanRecovery(ReservationResolutionFixture fixture, Sr5RecoveryRequest request)
    {
        using var live = fixture.Open();
        var result = live.Play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id,
            live.Review(request), true, live.Canonical);
        Assert.IsNull(result.Failure, result.Failure?.Code);
        return result.Payload!;
    }

    private static long PendingPlanRevision(ReservationResolutionFixture fixture)
        => JsonNode.Parse(File.ReadAllText(fixture.RunnerPath))!["ContentRevision"]!.GetValue<long>();

    private static CommandResult<WorkspaceMetadataResult> EditPendingPlanMetadata(ReservationResolutionFixture fixture, ReservationSession live)
    {
        var codecs = new RulesetWorkspaceCodecResolver([new Sr5WorkspaceCodec(fixture.Context.Queries,
            new XmlCharacterSectionQueries(new CharacterSectionService()), new XmlCharacterMetadataCommands(new CharacterFileService()))]);
        return live.Workspace.UpdateMetadataCurrent(live.Owners, live.Owners.Capture(), live.Lease, fixture.Context.WorkspaceId,
            PendingPlanRevision(fixture), new UpdateWorkspaceMetadata(null, "Edited after acknowledgement", null), codecs);
    }

    private static void AssertPendingPlanEditRefused(ReservationResolutionFixture fixture)
    {
        byte[] before = File.ReadAllBytes(fixture.RunnerPath);
        var timestamp = File.GetLastWriteTimeUtc(fixture.RunnerPath);
        using var cold = fixture.Open();
        Assert.IsFalse(EditPendingPlanMetadata(fixture, cold).Success);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(fixture.RunnerPath));
        Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(fixture.RunnerPath), "The Reserve preimage binds its original timestamp too.");
    }

    private static void AssertPendingPlanEditAllowed(ReservationResolutionFixture fixture)
    {
        long revision = PendingPlanRevision(fixture);
        using var cold = fixture.Open();
        var edited = EditPendingPlanMetadata(fixture, cold);
        Assert.IsTrue(edited.Success, edited.Error);
        Assert.AreEqual(revision + 1, edited.Value!.ContentRevision);
    }
}
