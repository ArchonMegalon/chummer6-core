using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Tx = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    [TestMethod]
    [DataRow(Sr5RecoveryAction.Reserve, Sr5RecoveryAction.Cancel)]
    [DataRow(Sr5RecoveryAction.Start, Sr5RecoveryAction.Cancel)]
    [DataRow(Sr5RecoveryAction.Roll, Sr5RecoveryAction.Cancel)]
    [DataRow(Sr5RecoveryAction.Roll, Sr5RecoveryAction.Complete)]
    public void Live_recovery_refuses_eligible_specialization_without_reserving_an_original_and_remains_resolvable(
        Sr5RecoveryAction action, Sr5RecoveryAction terminalAction)
    {
        using var fixture = new RecoverySpecializationCustodyFixture();
        var request = fixture.Prepare(action);
        Assert.IsTrue(Tx.Activities(fixture.Read().Document.AuxiliaryState.Sr5NaturalRecovery).Any(x => !Tx.Terminal(x)));
        Assert.IsNull(JsonNode.Parse(File.ReadAllBytes(fixture.RunnerPath))!["RetainedRuleSources"]?["CurrentEnvironment"],
            "Exercise the uncaptured writer so prospective capture admission cannot hide an early reservation.");

        AssertEligibleRecoverySpecializationRefused(fixture);

        int dice = fixture.Dice;
        fixture.Reopen();
        var resolved = fixture.Execute(request with { OperationId = Guid.NewGuid(), Action = terminalAction });
        Assert.IsTrue(Tx.Terminal(resolved.Activity));
        Assert.IsTrue(Tx.Activities(fixture.Read().Document.AuxiliaryState.Sr5NaturalRecovery).All(Tx.Terminal));
        Assert.AreEqual(dice, fixture.Dice, "Completing or canceling recovery must not replay its roll.");
        AssertRecoverySpecializationApplied(fixture);
    }

    [TestMethod]
    public void Interrupted_reserve_refuses_eligible_specialization_without_an_active_runner_entry_and_resolves_after_reopen()
    {
        using var fixture = new RecoverySpecializationCustodyFixture();
        var (play, canonical) = fixture.OpenSession();
        var review = play.ReviewNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, fixture.Request(), canonical);
        Assert.IsNull(review.Failure, review.Failure?.Code);
        fixture.Fault.Arm(fixture.RunnerPath, FileWorkspaceStoreFaultStage.AfterTempFileFlushed);
        var interrupted = play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, review.Payload!, true, canonical);
        Assert.IsNotNull(interrupted.Failure);
        Assert.IsTrue(fixture.Fault.Fired, "Interrupt the real runner publication after the plan and journal intent.");
        Assert.IsTrue(File.Exists(fixture.RecoveryArchivePath));
        Assert.IsFalse(fixture.Stored().Single().IsTerminal);

        fixture.OpenSession();
        Assert.IsFalse(Tx.Activities(fixture.Read().Document.AuxiliaryState.Sr5NaturalRecovery).Any(x => !Tx.Terminal(x)),
            "The uncommitted Reserve is held by its durable plan, not an active runner entry.");
        AssertEligibleRecoverySpecializationRefused(fixture);

        (play, canonical) = fixture.OpenSession();
        var resolved = play.ResolveInterruptedNaturalRecoveryReservation(OwnerScope.LocalSingleUser, fixture.Id,
            review.Payload!.Recovery.Command.Request.OperationId, review.Payload, canonical);
        Assert.IsNull(resolved.Failure, resolved.Failure?.Code);
        Assert.AreEqual(review.Payload.Recovery.Command.Request.OperationId, resolved.Payload!.OperationId);
        Assert.IsNotNull(fixture.Stored().Single().NoEffect);
        Assert.AreEqual(0, fixture.Dice);
        AssertRecoverySpecializationApplied(fixture);
    }

    [TestMethod]
    [DataRow(Sr5RecoveryAction.Cancel)]
    [DataRow(Sr5RecoveryAction.Complete)]
    public void Unacknowledged_terminal_recovery_refuses_specialization_until_the_original_receipt_is_recovered(
        Sr5RecoveryAction terminalAction)
    {
        using var fixture = new RecoverySpecializationCustodyFixture();
        var (play, canonical) = fixture.OpenSession();
        var request = fixture.Request();
        SessionNaturalRecoveryReceipt Execute(Sr5RecoveryRequest next)
        {
            var review = play.ReviewNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, next, canonical);
            Assert.IsNull(review.Failure, review.Failure?.Code);
            var result = play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, review.Payload!, true, canonical);
            Assert.IsNull(result.Failure, result.Failure?.Code);
            return result.Payload!;
        }
        Execute(request);
        request = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Start };
        var started = Execute(request);
        request = request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Roll,
            GameTimeUtc = started.Operation.Activity.Started!.EligibleCompletionUtc };
        Execute(request);
        int dice = fixture.Dice;
        request = request with { OperationId = Guid.NewGuid(), Action = terminalAction };
        (play, canonical) = fixture.OpenSession("lose-recovery-ack");
        var terminalReview = play.ReviewNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, request, canonical);
        Assert.IsNull(terminalReview.Failure, terminalReview.Failure?.Code);
        Assert.IsNotNull(play.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id,
            terminalReview.Payload!, true, canonical).Failure);
        Assert.IsNull(fixture.Stored()[^1].Receipt);
        Assert.IsTrue(Tx.Activities(fixture.Read().Document.AuxiliaryState.Sr5NaturalRecovery).All(Tx.Terminal));

        AssertEligibleRecoverySpecializationRefused(fixture);

        (play, canonical) = fixture.OpenSession();
        var recovered = play.RecoverNaturalRecovery(OwnerScope.LocalSingleUser, fixture.Id, request.OperationId, canonical);
        Assert.IsNull(recovered.Failure, recovered.Failure?.Code);
        Assert.AreEqual(request.OperationId, recovered.Payload!.Operation.Command.Request.OperationId);
        Assert.IsNotNull(fixture.Stored()[^1].Receipt);
        Assert.IsTrue(JsonNode.Parse(File.ReadAllBytes(fixture.RecoveryArchivePath))!["Entries"]!.AsArray()[^1]!
            ["JournalAcknowledged"]!.GetValue<bool>());
        Assert.AreEqual(dice, fixture.Dice, "Receipt recovery must not reroll the interval.");
        AssertRecoverySpecializationApplied(fixture);
    }

    [TestMethod]
    [DataRow(Sr5RecoveryAction.Reserve, Sr5RecoveryAction.Cancel)]
    [DataRow(Sr5RecoveryAction.Roll, Sr5RecoveryAction.Complete)]
    public void Well_formed_specialization_made_stale_by_recovery_is_refused_before_a_rejected_original_can_be_reserved(
        Sr5RecoveryAction action, Sr5RecoveryAction terminalAction)
    {
        using var fixture = new RecoverySpecializationCustodyFixture();
        var command = IssueRecoverySpecialization(fixture, out var originalCatalog);
        Assert.IsTrue(CharacterCareerSpecializationTransaction.TryBuild(fixture.Read(), originalCatalog, command, out _, out _));
        var request = fixture.Prepare(action);
        var evidence = new RecoverySpecializationCustodyEvidence(fixture);
        var current = new WorkspaceCharacterCareerSpecializationService(fixture.Workspace, fixture.Context.Resolver, fixture.Owners)
            .Read(fixture.Owners.Capture(), fixture.Context.WorkspaceId);
        Assert.AreEqual(CharacterCareerSpecializationOutcome.Available, current.Outcome, current.Error);
        Assert.IsTrue(CharacterCareerSpecializationTransaction.IsConfirmedCommand(command),
            "Keep the exact issued, confirmed command; only the saved recovery state has changed.");
        Assert.IsFalse(CharacterCareerSpecializationTransaction.TryBuild(fixture.Read(), current.Catalog!, command, out _, out _),
            "Without the recovery preflight this command follows the durable rejection path.");
        AssertRecoverySpecializationRefused(fixture, command, evidence);

        int dice = fixture.Dice;
        fixture.Reopen();
        Assert.IsTrue(Tx.Terminal(fixture.Execute(request with { OperationId = Guid.NewGuid(), Action = terminalAction }).Activity));
        Assert.AreEqual(dice, fixture.Dice);
        AssertRecoverySpecializationApplied(fixture);
    }

    private static void AssertEligibleRecoverySpecializationRefused(RecoverySpecializationCustodyFixture fixture)
    {
        var evidence = new RecoverySpecializationCustodyEvidence(fixture);
        var command = IssueRecoverySpecialization(fixture, out var catalog);
        Assert.IsTrue(CharacterCareerSpecializationTransaction.TryBuild(fixture.Read(), catalog, command, out _, out _),
            "The real specialization must be eligible independently of the recovery custody preflight.");
        AssertRecoverySpecializationRefused(fixture, command, evidence);
    }

    private static CharacterCareerSpecializationCommand IssueRecoverySpecialization(RecoverySpecializationCustodyFixture fixture,
        out CharacterCareerSpecializationCatalog catalog)
    {
        var service = new WorkspaceCharacterCareerSpecializationService(fixture.Workspace, fixture.Context.Resolver, fixture.Owners);
        var stamp = fixture.Owners.Capture();
        var read = service.Read(stamp, fixture.Context.WorkspaceId);
        Assert.AreEqual(CharacterCareerSpecializationOutcome.Available, read.Outcome, read.Error);
        catalog = read.Catalog!;
        var skill = catalog.Skills.Single(x => x.SkillName == "Pistols");
        var option = skill.AvailableOptions.First();
        var selection = new CharacterCareerSkillSpecializationSelection(option.Name, option.Kind, option.OptionIdentity);
        var request = new CharacterCareerSpecializationRequest(fixture.Context.WorkspaceId, Guid.NewGuid(), skill.Identity,
            selection, Guid.NewGuid(), Guid.NewGuid(), new DateTime(2078, 3, 21, 0, 0, 0, DateTimeKind.Unspecified));
        var preview = service.Preview(stamp, catalog.Binding, request);
        Assert.AreEqual(CharacterCareerSpecializationOutcome.Available, preview.Outcome, preview.Error);
        var command = service.Confirm(preview.Command!);
        Assert.IsTrue(CharacterCareerSpecializationTransaction.IsConfirmedCommand(command));
        Assert.IsTrue(command.Quote.CanAdd);
        Assert.AreEqual(CharacterCareerSkillSpecializationBlocker.None, command.Quote.Blocker);
        return command;
    }

    private static void AssertRecoverySpecializationRefused(RecoverySpecializationCustodyFixture fixture,
        CharacterCareerSpecializationCommand command, RecoverySpecializationCustodyEvidence evidence)
    {
        Assert.IsFalse(File.Exists(fixture.SpecializationArchivePath));
        evidence.AssertUnchanged(fixture);
        // Call the owner-bound store overload to observe the specific refusal before the
        // service maps an absent original to specialization_original_result_unknown.
        var result = fixture.Workspace.CommitCareerSpecialization(OwnerScope.LocalSingleUser, command,
            fixture.Context.Resolver, fixture.Owners, fixture.Lease, fixture.Owners.Capture());
        Assert.AreEqual(CharacterCareerSpecializationOutcome.Unavailable, result.Outcome, result.Error);
        Assert.AreEqual("natural_recovery_pending", result.Error);
        Assert.IsNull(result.Receipt);
        Assert.IsNull(result.Original);
        evidence.AssertUnchanged(fixture);
        var reopened = new FileWorkspaceStore(fixture.Context.Directory);
        var original = reopened.LookupCareerSpecialization(OwnerScope.LocalSingleUser, fixture.Context.WorkspaceId,
            command.Request.OperationId, CharacterCareerSpecializationTransaction.CommandDigest(command),
            command.Binding.IncarnationId, command.Binding.SlotGeneration);
        Assert.AreEqual(CharacterCareerSpecializationOutcome.NotFound, original.Outcome, original.Error);
        Assert.IsNull(original.Receipt);
        Assert.IsNull(original.Original);
        Assert.IsFalse(File.Exists(fixture.SpecializationArchivePath));
        evidence.AssertUnchanged(fixture);
    }

    private static void AssertRecoverySpecializationApplied(RecoverySpecializationCustodyFixture fixture)
    {
        int dice = fixture.Dice;
        var command = IssueRecoverySpecialization(fixture, out var catalog);
        Assert.IsTrue(CharacterCareerSpecializationTransaction.TryBuild(fixture.Read(), catalog, command,
            out var expected, out var expectedReceipt));
        var result = fixture.Workspace.CommitCareerSpecialization(OwnerScope.LocalSingleUser, command,
            fixture.Context.Resolver, fixture.Owners, fixture.Lease, fixture.Owners.Capture());
        Assert.AreEqual(CharacterCareerSpecializationOutcome.Applied, result.Outcome, result.Error);
        Assert.IsTrue(CharacterCareerSpecializationTransaction.Same(expectedReceipt, result.Receipt));
        Assert.IsTrue(CharacterCareerSpecializationTransaction.Same(expected, fixture.Read().Document));
        Assert.IsTrue(File.Exists(fixture.SpecializationArchivePath));
        Assert.AreEqual(dice, fixture.Dice);
    }

    private sealed class RecoverySpecializationCustodyFixture : IDisposable
    {
        internal readonly CharacterCreationFinalizationServiceTests.ReadyContext Context;
        internal readonly ReadbackOwners1414 Owners = new();
        internal readonly IOwnerContextLease Lease;
        internal readonly ReservationPublicationFault Fault = new();
        internal FileWorkspaceStore Workspace;
        internal int Dice;
        private bool retained;
        private static readonly DateTimeOffset GameTime = new(2078, 3, 21, 0, 0, 0, TimeSpan.Zero);

        internal RecoverySpecializationCustodyFixture()
        {
            // Real creation supplies a rated source-backed skill without synthetic quotes.
            Context = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true,
                includeSkillPurchase: true, beforeDrafts: root =>
                {
                    root.SetElementValue("physicalcmfilled", "3");
                    root.SetElementValue("stuncmfilled", "3");
                    root.Add(new XElement("calendar", new XElement("week",
                        new XElement("guid", "fea3c680-d3c0-4696-9aa4-68fedbdfad83"),
                        new XElement("year", 2078), new XElement("week", 12),
                        new XElement("notes", ""), new XElement("notesColor", CharacterCareerCalendarRules.DefaultNotesColor))));
                });
            InitialEdgeTests.Finalize(Context);
            Assert.IsTrue(Owners.TryAcquire(Owners.Capture(), out var lease));
            Lease = lease!;
            Workspace = new FileWorkspaceStore(Context.Directory, Fault, Roll);
            var saved = Read();
            var xml = XElement.Parse(saved.Document.Content);
            xml.SetElementValue("karma", "100");
            var funded = saved.Document with { State = saved.Document.State with { Payload = xml.ToString(SaveOptions.DisableFormatting) } };
            var checkpoint = Workspace.ReplaceWorkspaceDocumentAndCheckpoint(saved.Id, saved.ContentRevision, funded);
            Assert.IsTrue(checkpoint.Success, checkpoint.Error);
        }

        internal string Id => Context.WorkspaceId.Value;
        internal string RunnerPath => Directory.EnumerateFiles(Context.Directory, Id + ".json", SearchOption.AllDirectories).Single();
        internal string SpecializationArchivePath => RunnerPath + ".specialization-outcomes.v1.json";
        internal string RecoveryArchivePath => RunnerPath + ".recovery-continuations.v1.json";
        private int Roll() { Dice++; return 4; }
        internal void Reopen() => Workspace = retained
            ? FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(Context.Directory, Context.Queries, Fault, Roll)
            : new FileWorkspaceStore(Context.Directory, Fault, Roll);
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
        internal Sr5RecoveryRequest Prepare(Sr5RecoveryAction action)
        {
            var request = Request();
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
        internal (DurableSessionPlayService Play, WorkspaceSessionNaturalRecoveryStore Canonical) OpenSession(string? fault = null)
        {
            retained = true;
            Reopen();
            var stamp = Owners.Capture();
            var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(), new ReadbackProfiles1601(),
                Context.Resolver, new WorkspaceSessionPlaySource(Workspace, Context.Resolver));
            ISessionPlayStore journal = new FileSessionLedgerStore(Context.Directory);
            if (fault is not null) journal = new ReservationJournalFault(journal, fault);
            return (new DurableSessionPlayService(journal, resolver).WithOwnerLease(Owners, stamp, Lease),
                new WorkspaceSessionNaturalRecoveryStore(Workspace, resolver, Context.Resolver, Owners, stamp, Lease));
        }
        internal IReadOnlyList<SessionNaturalRecoveryStored> Stored() => new FileSessionLedgerStore(Context.Directory)
            .Inspect(OwnerScope.LocalSingleUser, Id, reader => reader!.ReadNaturalRecoveries());
        public void Dispose() { Lease.Dispose(); Context.Dispose(); }
    }

    private sealed class RecoverySpecializationCustodyEvidence
    {
        private readonly Dictionary<string, (byte[] Bytes, DateTime Written)> files;
        private readonly string[] directories;
        private readonly int dice;
        internal RecoverySpecializationCustodyEvidence(RecoverySpecializationCustodyFixture fixture)
        {
            files = Directory.EnumerateFiles(fixture.Context.Directory, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, path => (File.ReadAllBytes(path), File.GetLastWriteTimeUtc(path)), StringComparer.Ordinal);
            directories = Directory.GetDirectories(fixture.Context.Directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
            dice = fixture.Dice;
        }
        internal void AssertUnchanged(RecoverySpecializationCustodyFixture fixture)
        {
            CollectionAssert.AreEqual(files.Keys.Order(StringComparer.Ordinal).ToArray(),
                Directory.GetFiles(fixture.Context.Directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray(),
                "Refusal must not create specialization originals, receipts, retained captures or recovery publication files.");
            foreach (var (path, before) in files)
            {
                CollectionAssert.AreEqual(before.Bytes, File.ReadAllBytes(path), path);
                Assert.AreEqual(before.Written, File.GetLastWriteTimeUtc(path), path);
            }
            CollectionAssert.AreEqual(directories,
                Directory.GetDirectories(fixture.Context.Directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray());
            Assert.AreEqual(dice, fixture.Dice, "Refused specialization must not draw recovery dice.");
        }
    }
}
