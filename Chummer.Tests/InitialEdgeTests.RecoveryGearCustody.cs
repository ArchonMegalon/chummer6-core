using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Tx = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    [TestMethod]
    [DataRow(false, Sr5RecoveryAction.Reserve)]
    [DataRow(true, Sr5RecoveryAction.Reserve)]
    [DataRow(false, Sr5RecoveryAction.Roll)]
    [DataRow(true, Sr5RecoveryAction.Roll)]
    public void Live_recovery_refuses_eligible_gear_before_original_reservation_and_remains_resolvable(
        bool sale, Sr5RecoveryAction action)
    {
        using var fixture = new RecoveryGearCustodyFixture();
        var request = fixture.Request();
        fixture.Execute(request);
        if (action == Sr5RecoveryAction.Roll)
        {
            request = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Start };
            var started = fixture.Execute(request);
            request = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Roll,
                GameTimeUtc = started.Activity.Started!.EligibleCompletionUtc };
            fixture.Execute(request);
        }
        Assert.IsTrue(Tx.Activities(fixture.Read().Document.AuxiliaryState.Sr5NaturalRecovery).Any(x => !Tx.Terminal(x)));
        Assert.IsNull(JsonNode.Parse(File.ReadAllBytes(fixture.RunnerPath))!["RetainedRuleSources"]?["CurrentEnvironment"],
            "Exercise the fresh runner path without prospective retained-capture admission hiding the reservation bug.");

        AssertRecoveryGearCommit(fixture, sale, recoveryPending: true);

        int dice = fixture.Dice;
        fixture.Reopen();
        var terminal = fixture.Execute(request with { OperationId = Guid.NewGuid(),
            Action = action == Sr5RecoveryAction.Roll ? Sr5RecoveryAction.Complete : Sr5RecoveryAction.Cancel });
        Assert.IsTrue(Tx.Terminal(terminal.Activity));
        Assert.IsTrue(Tx.Activities(fixture.Read().Document.AuxiliaryState.Sr5NaturalRecovery).All(Tx.Terminal));
        Assert.AreEqual(dice, fixture.Dice, "Resolving recovery must not replay its dice.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Interrupted_recovery_refuses_eligible_gear_before_original_reservation_and_resolves_after_reopen(bool sale)
    {
        using var fixture = new RecoveryGearCustodyFixture();
        var (play, canonical) = fixture.OpenSession();
        var review = play.ReviewNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, fixture.Request(), canonical);
        Assert.IsNull(review.Failure, review.Failure?.Code);
        fixture.Writes.Interruption.Arm(fixture.RunnerPath, FileWorkspaceStoreFaultStage.AfterTempFileFlushed);
        var interrupted = play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, review.Payload!, true, canonical);
        Assert.IsNotNull(interrupted.Failure);
        Assert.IsTrue(fixture.Writes.Interruption.Fired, "Interrupt the real runner publication after the plan and journal intent.");
        Assert.IsTrue(File.Exists(fixture.RunnerPath + ".recovery-continuations.v1.json"));
        Assert.IsFalse(fixture.Stored().Single().IsTerminal);

        fixture.OpenSession();
        Assert.IsTrue(Tx.Activities(fixture.Read().Document.AuxiliaryState.Sr5NaturalRecovery).All(Tx.Terminal),
            "The interrupted Reserve has no active runner entry; the durable publication plan owns custody.");
        AssertRecoveryGearCommit(fixture, sale, recoveryPending: true);

        (play, canonical) = fixture.OpenSession();
        var resolved = play.ResolveInterruptedNaturalRecoveryReservation(OwnerScope.LocalSingleUser, fixture.Id,
            review.Payload!.Recovery.Command.Request.OperationId, review.Payload, canonical);
        Assert.IsNull(resolved.Failure, resolved.Failure?.Code);
        Assert.AreEqual(review.Payload.Recovery.Command.Request.OperationId, resolved.Payload!.OperationId);
        Assert.IsNotNull(fixture.Stored().Single().NoEffect);
        Assert.AreEqual(0, fixture.Dice);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void Eligible_gear_without_pending_recovery_reaches_original_reservation(bool sale, bool retained)
    {
        using var fixture = new RecoveryGearCustodyFixture();
        if (retained)
        {
            var (play, canonical) = fixture.OpenSession();
            var review = play.ReviewNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, fixture.Request(), canonical);
            Assert.IsNull(review.Failure, review.Failure?.Code);
            Assert.IsFalse(File.Exists(fixture.RunnerPath + ".recovery-continuations.v1.json"));
        }
        Assert.IsTrue(Tx.Activities(fixture.Read().Document.AuxiliaryState.Sr5NaturalRecovery).All(Tx.Terminal));
        AssertRecoveryGearCommit(fixture, sale, recoveryPending: false);
        Assert.AreEqual(0, fixture.Dice);
    }

    private static void AssertRecoveryGearCommit(RecoveryGearCustodyFixture fixture, bool sale, bool recoveryPending)
    {
        var saved = fixture.Read();
        string archivePath = fixture.RunnerPath + (sale ? ".gear-sale-outcomes.v1.json" : ".gear-equipped-outcomes.v1.json");
        Assert.IsFalse(File.Exists(archivePath), "The runner must have no prior Gear original.");
        var evidence = new RecoveryGearCustodyEvidence(fixture);
        fixture.Writes.FirstFlushes.Clear();
        var stamp = fixture.Owners.Capture();
        WorkspaceDocument? expected;

        if (sale)
        {
            var read = fixture.Workspace.ReadCareerGearSale(OwnerScope.LocalSingleUser, saved.Id, fixture.Context.Resolver,
                fixture.Owners, fixture.Lease, stamp);
            Assert.AreEqual(CharacterCareerGearSaleOutcome.Available, read.Outcome, read.Error);
            var node = read.Catalog!.Nodes.Single();
            Assert.IsNotNull(node.InstanceId);
            Assert.HasCount(0, node.Blockers, string.Join(",", node.Blockers));
            var request = new CharacterCareerGearSaleRequest(saved.Id, Guid.NewGuid(), node.InstanceId.Value,
                node.NodeRevision, 50m, Guid.NewGuid(), RecoveryGearCustodyFixture.GameTime);
            // Preview issues store-local admission; a hand-built command would stop at an unrelated fence.
            var preview = fixture.Workspace.PreviewCareerGearSale(OwnerScope.LocalSingleUser, read.Catalog.Binding,
                request, fixture.Context.Resolver, fixture.Owners, fixture.Lease, stamp);
            Assert.AreEqual(CharacterCareerGearSaleOutcome.Available, preview.Outcome, preview.Error);
            var command = preview.Command! with { ExplicitlyConfirmed = true };
            Assert.IsTrue(CharacterCareerGearSaleTransaction.IsConfirmedCommand(command));
            Assert.IsTrue(CharacterCareerGearSaleTransaction.TryBuild(saved, read.Catalog, command, out expected, out _),
                "The actual sale must be eligible independently of the recovery custody preflight.");
            evidence.AssertUnchanged(fixture);
            var result = fixture.Workspace.CommitCareerGearSale(OwnerScope.LocalSingleUser, command,
                fixture.Context.Resolver, fixture.Owners, fixture.Lease, stamp);
            if (recoveryPending)
            {
                evidence.AssertUnchanged(fixture);
                Assert.AreEqual(CharacterCareerGearSaleOutcome.Unavailable, result.Outcome, result.Error);
                Assert.AreEqual("natural_recovery_pending", result.Error);
                Assert.IsNull(result.Receipt);
            }
            else
            {
                Assert.AreEqual(CharacterCareerGearSaleOutcome.Applied, result.Outcome, result.Error);
                Assert.IsNotNull(result.Receipt);
                Assert.AreEqual(request.OperationId, result.Receipt.Command.Request.OperationId);
                Assert.IsTrue(fixture.Writes.FirstFlushes.ContainsKey(archivePath));
                var reserved = JsonNode.Parse(fixture.Writes.FirstFlushes[archivePath])!["Entries"]!.AsArray().Single()!
                    .Deserialize<CharacterCareerGearSaleOriginalOutcome>()!;
                Assert.AreEqual(CharacterCareerGearSaleOutcome.Pending, reserved.Outcome);
                Assert.AreEqual(request.OperationId, reserved.OperationId);
            }
        }
        else
        {
            var read = fixture.Workspace.ReadCareerGearEquipment(OwnerScope.LocalSingleUser, saved.Id, fixture.Context.Resolver,
                fixture.Owners, fixture.Lease, stamp);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Available, read.Outcome, read.Error);
            var node = read.Catalog!.Nodes.Single();
            Assert.IsTrue(node.CanChangeEquip);
            var request = new CharacterCareerGearEquipmentRequest(saved.Id, Guid.NewGuid(), node.Identity, node.Revision, !node.Equipped);
            var preview = fixture.Workspace.PreviewCareerGearEquipment(OwnerScope.LocalSingleUser, read.Catalog.Binding,
                request, fixture.Context.Resolver, fixture.Owners, fixture.Lease, stamp);
            Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Available, preview.Outcome, preview.Error);
            var command = preview.Command! with { ExplicitlyConfirmed = true };
            Assert.IsTrue(CharacterCareerGearEquipmentTransaction.IsConfirmedCommand(command));
            Assert.IsTrue(CharacterCareerGearEquipmentTransaction.TryBuild(saved, read.Catalog, command, out expected, out _),
                "The actual equipment change must be eligible independently of the recovery custody preflight.");
            evidence.AssertUnchanged(fixture);
            var result = fixture.Workspace.CommitCareerGearEquipment(OwnerScope.LocalSingleUser, command,
                fixture.Context.Resolver, fixture.Owners, fixture.Lease, stamp);
            if (recoveryPending)
            {
                evidence.AssertUnchanged(fixture);
                Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Unavailable, result.Outcome, result.Error);
                Assert.AreEqual("natural_recovery_pending", result.Error);
                Assert.IsNull(result.Receipt);
            }
            else
            {
                Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Applied, result.Outcome, result.Error);
                Assert.IsNotNull(result.Receipt);
                Assert.AreEqual(request.OperationId, result.Receipt.Command.Request.OperationId);
                Assert.IsTrue(fixture.Writes.FirstFlushes.ContainsKey(archivePath));
                var reserved = JsonNode.Parse(fixture.Writes.FirstFlushes[archivePath])!["Entries"]!.AsArray().Single()!
                    .Deserialize<CharacterCareerGearEquipmentOriginalOutcome>()!;
                Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Pending, reserved.Outcome);
                Assert.AreEqual(request.OperationId, reserved.OperationId);
            }
        }
        if (recoveryPending)
        {
            Assert.HasCount(0, fixture.Writes.FirstFlushes, "Recovery refusal must precede every Gear reservation or runner write.");
            Assert.IsFalse(File.Exists(archivePath), "No pending Gear original may outlive recovery refusal.");
        }
        else
        {
            var after = fixture.Read();
            Assert.AreEqual(saved.ContentRevision + 1, after.ContentRevision);
            Assert.AreEqual(after.ContentRevision, after.SavedRevision);
            Assert.IsTrue(CharacterCareerGearEquipmentTransaction.Same(expected, after.Document));
            Assert.IsFalse((after.Document.AuxiliaryState.CharacterCareerGearEquipmentReceipts ?? [])
                .Any(r => r.Outcome == CharacterCareerGearEquipmentOutcome.Pending));
            Assert.IsFalse((after.Document.AuxiliaryState.CharacterCareerGearSaleReceipts ?? [])
                .Any(r => r.Outcome == CharacterCareerGearSaleOutcome.Pending));
        }
    }

    private sealed class RecoveryGearCustodyFixture : IDisposable
    {
        internal static readonly DateTimeOffset GameTime = new(2078, 3, 21, 0, 0, 0, TimeSpan.Zero);
        internal readonly CharacterCreationFinalizationServiceTests.ReadyContext Context;
        internal readonly ReadbackOwners1414 Owners = new();
        internal readonly IOwnerContextLease Lease;
        internal readonly RecoveryGearCustodyWrites Writes = new();
        internal FileWorkspaceStore Workspace;
        internal int Dice;
        private bool retained;

        internal RecoveryGearCustodyFixture()
        {
            // Choose an SR5 product that supports both sale and equipment changes.
            Context = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true,
                includeNonEmptyPurchases: true, beforeDrafts: xml =>
                {
                    xml.SetElementValue("physicalcmfilled", "3");
                    xml.SetElementValue("stuncmfilled", "3");
                    xml.Add(new XElement("calendar", new XElement("week",
                        new XElement("guid", "fea3c680-d3c0-4696-9aa4-68fedbdfad83"),
                        new XElement("year", 2078), new XElement("week", 12),
                        new XElement("notes", ""), new XElement("notesColor", CharacterCareerCalendarRules.DefaultNotesColor))));
                }, prepareSource: root =>
                {
                    string path = Path.Combine(root, "data", "gear.xml");
                    var source = XDocument.Load(path);
                    var gears = source.Root!.Element("gears")!;
                    var flashlight = gears.Elements("gear").Single(gear =>
                        gear.Element("name")?.Value == "Flashlight" && gear.Element("source")?.Value == "SR5");
                    gears.ReplaceNodes(new XElement(flashlight));
                    source.Save(path);
                });
            InitialEdgeTests.Finalize(Context);
            Assert.IsTrue(Owners.TryAcquire(Owners.Capture(), out var lease));
            Lease = lease!;
            Workspace = new FileWorkspaceStore(Context.Directory, Writes, Roll);
        }
        internal string Id => Context.WorkspaceId.Value;
        internal string RunnerPath => Directory.EnumerateFiles(Context.Directory, Id + ".json", SearchOption.AllDirectories).Single();
        private int Roll() { Dice++; return 4; }
        internal void Reopen() => Workspace = retained
            ? FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(Context.Directory, Context.Queries, Writes, Roll)
            : new FileWorkspaceStore(Context.Directory, Writes, Roll);
        internal WorkspaceStoredDocument Read()
        {
            if (retained) return Workspace.ReadNaturalRecovery(Owners, Lease, Context.WorkspaceId, Context.Resolver, (saved, _, _, _) => saved);
            var result = Workspace.Get(Context.WorkspaceId);
            Assert.IsTrue(result.Success, result.Error);
            return result.Value!;
        }
        internal Sr5RecoveryRequest Request() => new(Context.WorkspaceId, Guid.NewGuid(), Guid.NewGuid(),
            Sr5RecoveryAction.Reserve, CharacterSr5HealingTrack.Stun, GameTime, GameTime);
        internal Sr5RecoveryOperation Execute(Sr5RecoveryRequest request)
        {
            var command = Tx.Review(OwnerScope.LocalSingleUser, Read(), request, Context.Resolver,
                Workspace.NaturalRecoveryRuntimeDigest).Command with { ExplicitlyConfirmed = true };
            var result = Workspace.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, command, Context.Resolver, CancellationToken.None);
            Assert.AreEqual(Sr5RecoveryOutcome.Applied, result.Outcome);
            Assert.IsNotNull(result.Operation);
            return result.Operation;
        }
        internal (DurableSessionPlayService Play, WorkspaceSessionNaturalRecoveryStore Canonical) OpenSession()
        {
            retained = true;
            Reopen();
            var stamp = Owners.Capture();
            var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(), new ReadbackProfiles1601(),
                Context.Resolver, new WorkspaceSessionPlaySource(Workspace, Context.Resolver));
            return (new DurableSessionPlayService(new FileSessionLedgerStore(Context.Directory), resolver).WithOwnerLease(Owners, stamp, Lease),
                new WorkspaceSessionNaturalRecoveryStore(Workspace, resolver, Context.Resolver, Owners, stamp, Lease));
        }
        internal IReadOnlyList<SessionNaturalRecoveryStored> Stored() => new FileSessionLedgerStore(Context.Directory)
            .Inspect(OwnerScope.LocalSingleUser, Id, reader => reader!.ReadNaturalRecoveries());
        public void Dispose() { Lease.Dispose(); Context.Dispose(); }
    }

    private sealed class RecoveryGearCustodyWrites : IFileWorkspaceStoreFaultInjector
    {
        internal readonly ReservationPublicationFault Interruption = new();
        internal readonly Dictionary<string, byte[]> FirstFlushes = new(StringComparer.Ordinal);
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            if (stage == FileWorkspaceStoreFaultStage.AfterTempFileFlushed && !FirstFlushes.ContainsKey(targetPath))
                FirstFlushes.Add(targetPath, File.ReadAllBytes(tempPath));
            Interruption.OnStage(stage, targetPath, tempPath);
        }
    }

    private sealed class RecoveryGearCustodyEvidence
    {
        private readonly Dictionary<string, (byte[] Bytes, DateTime Written)> files;
        private readonly string[] directories;
        private readonly int dice;
        internal RecoveryGearCustodyEvidence(RecoveryGearCustodyFixture fixture)
        {
            files = Directory.EnumerateFiles(fixture.Context.Directory, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, path => (File.ReadAllBytes(path), File.GetLastWriteTimeUtc(path)), StringComparer.Ordinal);
            directories = Directory.GetDirectories(fixture.Context.Directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
            dice = fixture.Dice;
        }
        internal void AssertUnchanged(RecoveryGearCustodyFixture fixture)
        {
            CollectionAssert.AreEqual(files.Keys.Order(StringComparer.Ordinal).ToArray(),
                Directory.GetFiles(fixture.Context.Directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray(),
                "Refusal must not create Gear originals, receipts, retained captures, or recovery publication files.");
            foreach (var (path, before) in files)
            {
                CollectionAssert.AreEqual(before.Bytes, File.ReadAllBytes(path), path);
                Assert.AreEqual(before.Written, File.GetLastWriteTimeUtc(path), path);
            }
            CollectionAssert.AreEqual(directories,
                Directory.GetDirectories(fixture.Context.Directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray());
            Assert.AreEqual(dice, fixture.Dice);
        }
    }
}
