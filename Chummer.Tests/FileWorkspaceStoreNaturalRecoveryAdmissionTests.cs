using System.Text.Json;
using System.Text.Json.Nodes;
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
using Rules = Chummer.Contracts.Characters.CharacterSr5DowntimeHealingRules;
using Tx = Chummer.Application.Characters.CharacterSr5NaturalRecoveryTransaction;

namespace Chummer.Tests;

[TestClass]
public sealed class FileWorkspaceStoreNaturalRecoveryAdmissionTests
{
    private static readonly DateTimeOffset Start = new(2081, 3, 20, 0, 0, 0, TimeSpan.Zero);

    [TestMethod]
    [DataRow("reserved")]
    [DataRow("started")]
    [DataRow("rolled")]
    public void Metadata_edit_preserves_active_envelope_and_reopened_recovery_can_terminate(string phase)
    {
        using var fixture = ReadyRecovery(retained: true);
        var store = FileWorkspaceStore.CreateWithRetainedNaturalRecoverySources(fixture.Directory,
            fixture.Queries, FileWorkspaceStoreFaultInjector.None, () => 6);
        var owners = new RecoveryOwners();
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var request = new Sr5RecoveryRequest(fixture.WorkspaceId, Guid.NewGuid(), Guid.NewGuid(),
                Sr5RecoveryAction.Reserve, CharacterSr5HealingTrack.Stun, Start, Start);
            Sr5RecoveryResult Execute(FileWorkspaceStore target, Sr5RecoveryRequest next)
            {
                var command = target.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver,
                    (saved, resolver, runtime, binding, current) =>
                        Tx.Review(owners.Current, saved, next, resolver, runtime, binding, current).Command with { ExplicitlyConfirmed = true });
                return target.ExecuteNaturalRecovery(owners, lease!, command, fixture.Resolver, CancellationToken.None);
            }
            var recovery = Execute(store, request);
            Assert.AreEqual(Sr5RecoveryOutcome.Applied, recovery.Outcome);
            if (phase != "reserved")
            {
                recovery = Execute(store, request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Start });
                Assert.AreEqual(Sr5RecoveryOutcome.Applied, recovery.Outcome);
            }
            if (phase == "rolled")
            {
                request = request with { GameTimeUtc = recovery.Operation!.Activity.Started!.EligibleCompletionUtc };
                recovery = Execute(store, request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Roll });
                Assert.AreEqual(Sr5RecoveryOutcome.Applied, recovery.Outcome);
            }

            var before = store.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver, (saved, _, _, _) => saved);
            string path = WorkspacePath(fixture.Directory, fixture.WorkspaceId);
            byte[] original = File.ReadAllBytes(path);
            var codecs = Codecs(fixture.Queries);
            var edit = new UpdateWorkspaceMetadata(null, "Cannot strand this interval", null);
            var refused = store.UpdateMetadataCurrent(owners, stamp, lease!, before.Id, before.ContentRevision, edit, codecs);
            Assert.IsFalse(refused.Success);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));

            var reopened = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
            var afterRefusal = reopened.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver, (saved, _, _, _) => saved);
            Assert.AreEqual(JsonSerializer.Serialize(before), JsonSerializer.Serialize(afterRefusal));
            var terminated = Execute(reopened, request with { OperationId = Guid.NewGuid(),
                Action = phase == "rolled" ? Sr5RecoveryAction.Complete : Sr5RecoveryAction.Cancel });
            Assert.AreEqual(Sr5RecoveryOutcome.Applied, terminated.Outcome);
            Assert.AreEqual(phase == "rolled" ? Sr5RecoveryPhase.Completed : Sr5RecoveryPhase.Cancelled,
                terminated.Operation!.Activity.Phase);
            var terminal = reopened.ReadNaturalRecovery(owners, lease!, fixture.WorkspaceId, fixture.Resolver, (saved, _, _, _) => saved);
            if (phase == "rolled") Assert.AreNotEqual(before.Document.Content, terminal.Document.Content);
            else Assert.AreEqual(before.Document.Content, terminal.Document.Content);
            Assert.AreEqual(Sr5RecoveryOutcome.Recovered, Tx.Lookup(owners.Current, terminal,
                terminated.Operation.Command.Request.OperationId, terminated.Operation.CommandDigest).Outcome);

            var edited = reopened.UpdateMetadataCurrent(owners, stamp, lease!, terminal.Id, terminal.ContentRevision, edit, codecs);
            Assert.IsTrue(edited.Success, edited.Error);
            Assert.AreEqual(terminal.ContentRevision + 1, edited.Value!.ContentRevision);
        }
    }

    [TestMethod]
    public void Legacy_generic_replacement_is_blocked_until_recovery_cancels_after_restart()
    {
        using var fixture = ReadyRecovery(retained: false);
        var store = new FileWorkspaceStore(fixture.Directory);
        var request = new Sr5RecoveryRequest(fixture.WorkspaceId, Guid.NewGuid(), Guid.NewGuid(),
            Sr5RecoveryAction.Reserve, CharacterSr5HealingTrack.Stun, Start, Start);
        Sr5RecoveryResult Execute(FileWorkspaceStore target, Sr5RecoveryRequest next)
        {
            var saved = target.Get(fixture.WorkspaceId).Value!;
            var command = Tx.Review(OwnerScope.LocalSingleUser, saved, next, fixture.Resolver,
                target.NaturalRecoveryRuntimeDigest).Command with { ExplicitlyConfirmed = true };
            return target.ExecuteNaturalRecovery(OwnerScope.LocalSingleUser, command, fixture.Resolver, CancellationToken.None);
        }
        Assert.AreEqual(Sr5RecoveryOutcome.Applied, Execute(store, request).Outcome);
        Assert.AreEqual(Sr5RecoveryOutcome.Applied,
            Execute(store, request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Start }).Outcome);
        var before = store.Get(fixture.WorkspaceId).Value!;
        string path = WorkspacePath(fixture.Directory, fixture.WorkspaceId);
        byte[] original = File.ReadAllBytes(path);
        var replacement = WithAlias(before.Document, "After cancellation");
        Assert.IsFalse(store.ReplaceWorkspaceDocument(before.Id, before.ContentRevision, replacement).Success);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(path));

        var reopened = new FileWorkspaceStore(fixture.Directory);
        Assert.AreEqual(JsonSerializer.Serialize(before), JsonSerializer.Serialize(reopened.Get(before.Id).Value));
        var cancelled = Execute(reopened, request with { OperationId = Guid.NewGuid(), Action = Sr5RecoveryAction.Cancel });
        Assert.AreEqual(Sr5RecoveryOutcome.Applied, cancelled.Outcome);
        var terminal = reopened.Get(before.Id).Value!;
        var edited = reopened.ReplaceWorkspaceDocumentAndCheckpoint(terminal.Id, terminal.ContentRevision,
            WithAlias(terminal.Document, "After cancellation"));
        Assert.IsTrue(edited.Success);
        var after = new FileWorkspaceStore(fixture.Directory).Get(before.Id).Value!;
        Assert.AreEqual("After cancellation", XElement.Parse(after.Document.Content).Element("alias")!.Value);
        Assert.AreEqual(Sr5RecoveryOutcome.Recovered, Tx.Lookup(OwnerScope.LocalSingleUser, after,
            cancelled.Operation!.Command.Request.OperationId, cancelled.Operation.CommandDigest).Outcome);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Committed_unresolved_or_rolled_legacy_history_remains_readable_but_refuses_edits(bool rolled)
    {
        string directory = Path.Combine(Path.GetTempPath(), "chummer-recovery-admission-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileWorkspaceStore(directory);
            var id = store.Create(new WorkspaceDocument("<character><created>True</created><gameedition>SR5</gameedition>"
                + "<physicalcmfilled>5</physicalcmfilled><stuncmfilled>4</stuncmfilled></character>", "sr5"));
            Assert.IsTrue(store.SaveCheckpoint(id, 1).Success);
            var saved = store.Get(id).Value!;
            var (document, operation) = PendingRoll(saved);
            if (rolled)
                (document, operation) = Tx.FinishRoll(document, operation, Enumerable.Repeat(5, operation.Activity.Quote.DicePool).ToArray());

            // Seed an existing committed envelope, including the old unresolved
            // phase which current production writers deliberately never emit.
            string path = WorkspacePath(directory, id);
            var envelope = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            envelope["AuxiliaryState"] = JsonSerializer.SerializeToNode(document.AuxiliaryState);
            // A saved-revision-only checkpoint is safe even for this legacy state.
            envelope["SavedRevision"] = 0;
            File.WriteAllText(path, envelope.ToJsonString());
            var reopened = new FileWorkspaceStore(directory);
            var read = reopened.Get(id);
            Assert.IsTrue(read.Success, read.Error);
            Assert.IsTrue(Tx.IsValidHistory(read.Value!));
            byte[] original = File.ReadAllBytes(path);
            Assert.IsFalse(reopened.ReplaceWorkspaceDocument(id, saved.ContentRevision, WithAlias(document, "Blocked")).Success);
            Assert.IsFalse(reopened.ReplaceWorkspaceDocumentAndCheckpoint(id, saved.ContentRevision, document).Success,
                "An unchanged payload must not advance the revision of an active recovery.");
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));

            Assert.IsTrue(reopened.SaveCheckpoint(id, saved.ContentRevision).Success);
            var checkpoint = new FileWorkspaceStore(directory).Get(id).Value!;
            Assert.AreEqual(saved.ContentRevision, checkpoint.ContentRevision);
            Assert.AreEqual(checkpoint.ContentRevision, checkpoint.SavedRevision);
            Assert.AreEqual(JsonSerializer.Serialize(document), JsonSerializer.Serialize(checkpoint.Document));
            Assert.AreEqual(rolled ? Sr5RecoveryOutcome.Recovered : Sr5RecoveryOutcome.Unknown,
                Tx.Lookup(OwnerScope.LocalSingleUser, checkpoint, operation.Command.Request.OperationId, operation.CommandDigest).Outcome);
            Assert.AreEqual(operation.Digest, checkpoint.Document.AuxiliaryState.Sr5NaturalRecovery!.Operations[^1].Digest);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static (WorkspaceDocument Document, Sr5RecoveryOperation Operation) PendingRoll(WorkspaceStoredDocument saved)
    {
        var request = new Sr5RecoveryRequest(saved.Id, Guid.NewGuid(), Guid.NewGuid(), Sr5RecoveryAction.Reserve,
            CharacterSr5HealingTrack.Physical, Start, Start);
        Assert.IsTrue(Rules.TryCreateQuote(new(saved.Id, saved.ContentRevision, 1, request.ActivityId, true, "sr5", request.Track,
            5, 3, 4, [], Start, Tx.Hash("runtime"), Tx.Hash("sources"), Tx.Hash(saved.Document.Content), Tx.Hash("calendar")), out var quote));
        Assert.IsTrue(Rules.TryCreatePlan(quote, request.OperationId, Start, out var plan));
        Assert.IsTrue(Rules.TryReserve(quote, plan, quote.QuoteDigest, plan.PlanDigest,
            saved.ContentRevision, quote.CalendarRevision, Start, true, out var reservation));
        var activity = new Sr5RecoveryActivity(quote, reservation, Sr5RecoveryPhase.Reserved, Tx.OtherAuxiliaryDigest(saved.Document));
        var command = new Sr5RecoveryCommand(request, OwnerScope.LocalSingleUser.NormalizedValue, saved.ContentRevision,
            saved.Document.AuxiliaryStateDigest, Tx.LedgerDigest(null), quote.QuoteDigest, Tx.Digest<Sr5RecoveryActivity?>(null), false)
            { LocalIncarnationId = saved.LocalHistory!.IncarnationId };
        command = command with { ReviewDigest = Tx.ReviewDigest(command) };
        var next = Tx.Apply(saved, new(command, activity, null, null), command with { ExplicitlyConfirmed = true });
        foreach (var action in new[] { Sr5RecoveryAction.Start, Sr5RecoveryAction.Roll })
        {
            saved = saved with { Document = next.Document };
            request = request with { OperationId = Guid.NewGuid(), Action = action,
                GameTimeUtc = action == Sr5RecoveryAction.Start ? Start : next.Operation.Activity.Started!.EligibleCompletionUtc };
            command = command with { Request = request, AuxiliaryDigest = saved.Document.AuxiliaryStateDigest,
                LedgerDigest = Tx.LedgerDigest(saved.Document.AuxiliaryState.Sr5NaturalRecovery),
                ActivityDigest = Tx.Digest(next.Operation.Activity), ReviewDigest = "" };
            command = command with { ReviewDigest = Tx.ReviewDigest(command) };
            next = Tx.Apply(saved, new(command, next.Operation.Activity, null, null), command with { ExplicitlyConfirmed = true });
        }
        return next;
    }

    private static string WorkspacePath(string directory, CharacterWorkspaceId id)
        => Directory.EnumerateFiles(directory, id.Value + ".json", SearchOption.AllDirectories).Single();

    private static WorkspaceDocument WithAlias(WorkspaceDocument document, string alias)
    {
        var xml = XElement.Parse(document.Content);
        xml.SetElementValue("alias", alias);
        return document with { State = document.State with { Payload = xml.ToString(SaveOptions.DisableFormatting) } };
    }

    private static IRulesetWorkspaceCodecResolver Codecs(ICharacterFileQueries queries)
        => new RulesetWorkspaceCodecResolver([new Sr5WorkspaceCodec(queries,
            new XmlCharacterSectionQueries(new CharacterSectionService()), new XmlCharacterMetadataCommands(new CharacterFileService()))]);

    private static CharacterCreationFinalizationServiceTests.ReadyContext ReadyRecovery(bool retained)
    {
        var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true, beforeDrafts: xml =>
        {
            xml.SetElementValue(CharacterCreationLifestyleMechanicsRules.CapabilityElement, CharacterCreationLifestyleMechanicsRules.Capability);
            xml.SetElementValue("physicalcmfilled", "3");
            xml.SetElementValue("stuncmfilled", "2");
            xml.Add(new XElement("calendar", new XElement("week",
                new XElement("guid", "346890ce-c71a-4b74-a27f-50a749faf396"), new XElement("year", 2081),
                new XElement("week", 12), new XElement("notes", ""),
                new XElement("notesColor", CharacterCareerCalendarRules.DefaultNotesColor))));
        });
        var state = fixture.Finalizer.Load(new(fixture.WorkspaceId)).Value!;
        var cash = state.StartingCashSource is { } source ? new CharacterCreationStartingCashChoice(source.AuthorityDigest, source.Dice) : null;
        var review = fixture.Finalizer.Review(new(state.Binding) { StartingCash = cash }).Value!;
        Assert.IsTrue(review.CanConfirm);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, fixture.Finalizer.Confirm(new(state.Binding,
            review.PreviewDigest, review.Plan!.PlanDigest, "recovery-store-admission", true) { StartingCash = cash }).Outcome);
        if (retained)
        {
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
            var bridge = new WorkspaceRoamingRuleEnvironmentBridge(store, owners, fixture.Resolver, fixture.Queries);
            using var exported = bridge.Export(owners.Capture(), fixture.WorkspaceId);
            using var capture = bridge.ReviewLocalCapture(owners.Capture(), exported);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, capture.Result.Outcome);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, bridge.ConfirmLocalCapture(capture).Outcome);
        }
        return fixture;
    }

    private sealed class RecoveryOwners : IOwnerContextLeaseAccessor
    {
        public OwnerScope Current => OwnerScope.LocalSingleUser;
        public OwnerContextStamp Capture() => new(Current, "recovery-store-admission-test", 1);
        public bool IsCurrent(OwnerContextStamp expected) => expected == Capture();
        public bool TryAcquire(OwnerContextStamp expected,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IOwnerContextLease? lease)
        {
            lease = IsCurrent(expected) ? new RecoveryLease(expected) : null;
            return lease is not null;
        }
        private sealed class RecoveryLease(OwnerContextStamp stamp) : IOwnerContextLease
        {
            public OwnerContextStamp Stamp => stamp;
            public void Dispose() { }
        }
    }
}
