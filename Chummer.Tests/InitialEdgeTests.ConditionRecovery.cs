using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    [TestMethod]
    public void Pending_native_transfer_portable_export_refusal_preserves_original_custody_without_replay()
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(
            includeGearReview: true, includeNonEmptyPurchases: false);
        var (store, saved, _) = CreateManualPistol(fixture, buyAmmunition: true,
            buildMethod: CharacterCreationBuildMethods.Priority);
        var owners = new ReadbackOwners1414();
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var journal = new FileSessionLedgerStore(fixture.Directory);
            var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
                new ReadbackProfiles1601(), fixture.Resolver, new WorkspaceSessionPlaySource(store, fixture.Resolver));
            var play = new DurableSessionPlayService(journal, resolver).WithOwnerLease(owners, stamp, lease!);
            var initial = play.GetCharacterProjection(stamp.Owner, saved.Id.Value);
            Assert.IsNull(initial.Failure, initial.Failure?.Code);
            var frame = initial.Payload!.Overlay;
            var ammunition = frame.Play!.Ammunition!;
            var weapon = ammunition.Weapons.Single();
            var reload = new SessionPatchRequest(frame.OverlayId, frame.BaseCharacterVersion,
                [new("portable-pending-reload-event", frame.OverlayId, frame.BaseCharacterVersion,
                    "portable-pending-device", stamp.Owner.NormalizedValue, 1, SessionPlayEventTypes.WeaponReload,
                    new Dictionary<string, RulesetCapabilityValue>
                    {
                        ["weaponId"] = new("string", StringValue: weapon.WeaponId.ToString("D")),
                        ["gearId"] = new("string", StringValue: ammunition.Inventory.Single().GearId.ToString("D")),
                        ["feed"] = new("string", StringValue: weapon.Feeds.Single().Id),
                        ["rounds"] = new("integer", IntegerValue: 6),
                        ["kind"] = new("string", StringValue: nameof(SessionPlayAmmoTransferKind.Reload)),
                        ["revision"] = new("string", StringValue: frame.Play.Weapons.Single().Revision),
                        ["ammoRevision"] = new("string", StringValue: ammunition.Revision)
                    }, new DateTimeOffset(2080, 1, 1, 0, 0, 0, TimeSpan.Zero))]) { OperationId = "portable-pending-reload" };
            var preview = play.PreviewCharacterAmmunition5701(stamp.Owner, saved.Id.Value, reload);
            Assert.IsNull(preview.Failure, preview.Failure?.Code);
            var reloaded = play.ConfirmCharacterAmmunition5701(stamp.Owner, saved.Id.Value, preview.Payload!, true);
            Assert.IsNull(reloaded.Failure, reloaded.Failure?.Code);
            Assert.AreEqual(6, reloaded.Payload!.Play!.Ammunition!.Weapons.Single().LoadedRounds);
            Assert.AreEqual(reload.Events.Single().EventId, reloaded.Payload.Play.History.Single().EventId);

            var canonical = new WorkspaceSessionConditionTransferStore(store, resolver, owners, stamp, lease!);
            var reviewed = play.ReviewConditionTransfer(stamp.Owner, saved.Id.Value, "portable-pending-transfer", canonical);
            Assert.IsNull(reviewed.Failure, reviewed.Failure?.Code);
            var review = reviewed.Payload!;
            string recordPath = Directory.EnumerateFiles(fixture.Directory, saved.Id.Value + ".json",
                SearchOption.AllDirectories).Single();
            byte[] beforeCommit = File.ReadAllBytes(recordPath);
            // This existing probe commits to the real file store, then loses only the response.
            var interrupted = new CheckpointStoreProbe(canonical, allowFirstCommit: true);
            var transferred = play.TransferCondition(stamp.Owner, saved.Id.Value, review, true, interrupted);
            Assert.AreEqual("journal-io-recover-original-operation", transferred.Failure?.Code);
            Assert.IsNull(transferred.Payload);
            Assert.AreEqual(1, interrupted.CommitCount);
            Assert.IsFalse(beforeCommit.SequenceEqual(File.ReadAllBytes(recordPath)));
            var pending = journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadConditionTransfers().Single());
            Assert.IsNull(pending.Receipt);
            Assert.AreEqual(review.OperationId, pending.Intent.Review.OperationId);
            Assert.AreEqual(review.Digest, pending.Intent.Review.Digest);
            string journalPath = Path.GetDirectoryName(Directory.EnumerateFiles(fixture.Directory, "origin.json",
                SearchOption.AllDirectories).Single())!;
            string durableBefore = SourceBytes();
            var sourceBefore = store.WithCurrentRuleEnvironment(owners, stamp, saved.Id, (observed, _) => observed);
            Assert.IsNotNull(sourceBefore.LocalHistory);
            Assert.AreEqual(saved.ContentRevision + 1, sourceBefore.ContentRevision);
            Assert.AreEqual(sourceBefore.ContentRevision, sourceBefore.SavedRevision);
            var originalReceipt = sourceBefore.Document.AuxiliaryState.SessionConditionTransfers!.Single();
            Assert.AreEqual(review.Digest, originalReceipt.Intent.Review.Digest);
            string historyBefore = JsonSerializer.Serialize(journal.Inspect(stamp.Owner, saved.Id.Value,
                reader => reader!.ReadOperations()));

            // FileWorkspaceStore's ordinary-read guard refuses reference-bearing current environments.
            // WorkspaceService.Export propagates that refusal: no portable receipt exists to import,
            // and bypassing the guard with a fabricated document would not test persistence/custody.
            using (var record = JsonDocument.Parse(File.ReadAllBytes(recordPath)))
                Assert.AreEqual(JsonValueKind.Object, record.RootElement.GetProperty("RetainedRuleSources")
                    .GetProperty("CurrentEnvironment").ValueKind);
            AssertExportRefused(store);

            var reopenedSource = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
            var restartedJournal = new FileSessionLedgerStore(fixture.Directory);
            var restartedResolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
                new ReadbackProfiles1601(), fixture.Resolver, new WorkspaceSessionPlaySource(reopenedSource, fixture.Resolver));
            var restarted = new DurableSessionPlayService(restartedJournal, restartedResolver).WithOwnerLease(owners, stamp, lease!);
            AssertExportRefused(reopenedSource);
            var lookup = new CheckpointStoreProbe(new WorkspaceSessionConditionTransferStore(
                reopenedSource, restartedResolver, owners, stamp, lease!), allowFirstCommit: false);
            // Read the exact recoverable original without acknowledging the pending journal intent.
            Assert.AreEqual(JsonSerializer.Serialize(originalReceipt), JsonSerializer.Serialize(
                lookup.Lookup(stamp.Owner, saved.Id.Value, review.OperationId)));
            Assert.AreEqual(1, lookup.LookupCount);
            Assert.AreEqual(0, lookup.CommitCount);
            var inspected = restarted.InspectConditionTransfer(stamp.Owner, saved.Id.Value, review.OperationId);
            Assert.IsNull(inspected.Payload);
            Assert.AreEqual("condition-transfer-requires-original-recovery", inspected.Failure?.Code);
            Assert.AreEqual(review.OperationId, inspected.Failure?.OperationId);
            Assert.AreEqual("condition-transfer-requires-original-recovery",
                restarted.GetCharacterProjection(stamp.Owner, saved.Id.Value).Failure?.Code);
            Assert.AreEqual("condition-transfer-requires-original-recovery",
                restarted.ReviewConditionTransfer(stamp.Owner, saved.Id.Value, "portable-next-transfer", lookup).Failure?.Code);
            Assert.AreEqual(JsonSerializer.Serialize(pending), JsonSerializer.Serialize(restartedJournal.Inspect(
                stamp.Owner, saved.Id.Value, reader => reader!.ReadConditionTransfers().Single())));
            Assert.AreEqual(historyBefore, JsonSerializer.Serialize(restartedJournal.Inspect(
                stamp.Owner, saved.Id.Value, reader => reader!.ReadOperations())));
            Assert.AreEqual(JsonSerializer.Serialize(sourceBefore), JsonSerializer.Serialize(
                reopenedSource.WithCurrentRuleEnvironment(owners, stamp, saved.Id, (observed, _) => observed)));
            Assert.AreEqual(durableBefore, SourceBytes(), "Refused export must retain original record, receipt, slot, origin and journal bytes.");
            Assert.AreEqual(1, interrupted.CommitCount);
            Assert.AreEqual(0, interrupted.LookupCount);
            Assert.AreEqual(1, lookup.LookupCount);
            Assert.AreEqual(0, lookup.CommitCount);

            void AssertExportRefused(FileWorkspaceStore workspace)
            {
                var read = workspace.Get(stamp.Owner, saved.Id);
                Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, read.Outcome);
                Assert.IsFalse(read.Success);
                Assert.IsNull(read.Value);
                var exported = PortableService(workspace).Export(stamp.Owner, saved.Id);
                Assert.IsFalse(exported.Success);
                Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, exported.OperationOutcome);
                Assert.AreEqual("Workspace storage is unavailable.", exported.Error);
                Assert.IsNull(exported.Value, "Refusal must not issue portable bytes or recipient replay authority.");
                var service = PortableService(workspace);
                var downloaded = service.Download(stamp.Owner, saved.Id);
                Assert.IsFalse(downloaded.Success);
                Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, downloaded.OperationOutcome);
                Assert.AreEqual("Workspace storage is unavailable.", downloaded.Error);
                Assert.IsNull(downloaded.Value, "Refusal must not issue native bytes across retained source custody.");
                Assert.AreEqual(durableBefore, SourceBytes(), "Refused native download must preserve original custody bytes.");
                // Use the exact original document and matching revision, rather than a stale or fabricated candidate.
                var replaced = service.ReplaceWorkspaceDocument(stamp.Owner, saved.Id,
                    sourceBefore.ContentRevision, sourceBefore.Document);
                Assert.IsFalse(replaced.Success);
                Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, replaced.OperationOutcome);
                Assert.AreEqual("Workspace storage is unavailable.", replaced.Error);
                Assert.IsNull(replaced.Value, "Refusal must not issue a replacement revision receipt.");
                Assert.AreEqual(durableBefore, SourceBytes(), "Refused replacement must preserve original custody bytes.");
            }

            string SourceBytes() => string.Join("\n", Directory.EnumerateFiles(journalPath)
                .Concat([recordPath, recordPath + ".condition-originals.v1.json", recordPath + ".slot"])
                .Order(StringComparer.Ordinal).Select(path => path + ":" + Convert.ToBase64String(File.ReadAllBytes(path))));
        }

        WorkspaceService PortableService(IWorkspaceStore workspace) => new(workspace,
            new RulesetWorkspaceCodecResolver([new Sr5WorkspaceCodec(fixture.Queries,
                new XmlCharacterSectionQueries(new CharacterSectionService()),
                new XmlCharacterMetadataCommands(new CharacterFileService()))]), new WorkspaceImportRulesetDetector());
    }

    [TestMethod]
    public void Condition_failure_before_prepare_leaves_the_identity_unused()
    {
        using var fixture = new ConditionRecoveryFixture();
        var request = ConditionRequest(fixture.Dashboard(), "before-prepare", 2);
        var source = fixture.Source();
        source.FailRead = 1;
        var play = new DurableSessionPlayService(fixture.Store(), source);
        Assert.IsNotNull(DispatchCondition(play, fixture.Id, request, false));
        Assert.AreEqual(0, fixture.Stored().Count);
        Assert.AreEqual(SessionPlayLookupStatus.NotFound,
            play.InspectCharacterOperation(OwnerScope.LocalSingleUser, fixture.Id, request).Payload!.Status);
        Assert.AreEqual(3, fixture.Dashboard().Play!.Condition5412!.Current.Physical);
        Assert.IsNull(DispatchCondition(fixture.Play(), fixture.Id, request, false));
        Assert.AreEqual(2, fixture.Dashboard().Play!.Condition5412!.Current.Physical);
    }

    [TestMethod]
    [DataRow(false, false, 2)]
    [DataRow(false, true, 2)]
    [DataRow(true, false, 2)]
    [DataRow(true, true, 2)]
    [DataRow(false, false, 3)]
    [DataRow(false, true, 3)]
    [DataRow(true, false, 3)]
    [DataRow(true, true, 3)]
    public void Condition_source_IO_before_publication_is_durably_not_applied(bool sync, bool scoped, int read)
    {
        using var fixture = new ConditionRecoveryFixture();
        var before = fixture.Dashboard();
        var request = ConditionRequest(before, "interrupted", 2);
        var source = fixture.Source(scoped);
        source.FailRead = read; // 2: before reduction; 3: after pure reduction, before publication.
        var play = new DurableSessionPlayService(fixture.Store(), source);
        AssertConditionNotApplied(DispatchCondition(play, fixture.Id, request, sync));
        Assert.AreEqual(read, source.Reads);

        var stored = fixture.Stored().Single();
        AssertConditionNotApplied(stored.Result!.Failure);
        Assert.IsNull(stored.Result.Snapshot);
        Assert.AreEqual(request.OperationId, stored.Result.Failure!.OperationId);
        if (sync)
        {
            Assert.IsNotNull(stored.Result.Sync);
            Assert.AreEqual(0, stored.Result.Sync.Replay.AcceptedEventCount);
        }

        // New service, resolver and real store objects; no in-memory outcome survives restart.
        var restartedSource = fixture.Source();
        var restarted = new DurableSessionPlayService(fixture.Store(), restartedSource);
        AssertConditionNotApplied(DispatchCondition(restarted, fixture.Id, request, sync));
        Assert.AreEqual(0, restartedSource.Reads, "A completed identity must not dispatch again.");
        var recovered = restarted.RecoverCharacterOperation(OwnerScope.LocalSingleUser, fixture.Id, request.OperationId!);
        Assert.IsNull(recovered.Failure);
        AssertConditionNotApplied(recovered.Payload!.Failure);
        Assert.AreEqual(Digest(before), Digest(fixture.Dashboard(restarted)));
        var recoveryDashboard = restarted.GetCharacterRecoveryProjection(OwnerScope.LocalSingleUser, fixture.Id, out var canonical);
        Assert.IsNull(recoveryDashboard.Failure, recoveryDashboard.Failure?.Code);
        Assert.IsNotNull(canonical);
        Assert.AreEqual(3, recoveryDashboard.Payload!.Overlay.Play!.Condition5412!.Current.Physical);

        // The rejected identity remains occupied; a newly reviewed identity can use the same table fact.
        var next = request with { OperationId = "next", Events = [request.Events[0] with { EventId = "next-event" }] };
        Assert.IsNull(DispatchCondition(restarted, fixture.Id, next, sync));
        var after = fixture.Dashboard(restarted);
        Assert.AreEqual(2, after.Play!.Condition5412!.Current.Physical);
        Assert.AreEqual(1, after.Play.History.Count);
        Assert.IsNull(DispatchCondition(restarted, fixture.Id, next, sync));
        Assert.AreEqual(Digest(after), Digest(fixture.Dashboard()));
        Assert.AreEqual(2, fixture.Stored().Count);
    }

    [TestMethod]
    [DataRow("unavailable")]
    [DataRow("access")]
    [DataRow("json")]
    [DataRow("begin")]
    public void Condition_expected_source_failures_do_not_leave_a_prepared_only_operation(string fault)
    {
        using var fixture = new ConditionRecoveryFixture();
        var request = ConditionRequest(fixture.Dashboard(), "source-failure", 2);
        var source = fixture.Source();
        source.FailRead = 2;
        source.Fault = fault;
        var play = new DurableSessionPlayService(fixture.Store(), source);
        AssertConditionNotApplied(DispatchCondition(play, fixture.Id, request, false));
        Assert.AreEqual(SessionPlayLookupStatus.Completed,
            play.InspectCharacterOperation(OwnerScope.LocalSingleUser, fixture.Id, request).Payload!.Status);
        Assert.AreEqual(3, fixture.Dashboard().Play!.Condition5412!.Current.Physical);
        Assert.IsNull(DispatchCondition(fixture.Play(), fixture.Id, request with { OperationId = "next" }, false));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void Condition_lost_result_response_recovers_the_exact_published_outcome(bool sync, bool noEffect)
    {
        using var fixture = new ConditionRecoveryFixture();
        var request = ConditionRequest(fixture.Dashboard(), "lost-response", 2);
        var source = fixture.Source();
        if (noEffect) source.FailRead = 2;
        var play = new DurableSessionPlayService(new ConditionFaultStore(fixture.Store(), "after-complete"), source);
        Assert.IsNotNull(DispatchCondition(play, fixture.Id, request, sync));
        var published = fixture.Stored().Single().Result!;
        Assert.IsNotNull(published);
        if (noEffect) AssertConditionNotApplied(published.Failure);
        else Assert.AreEqual(2, published.Snapshot!.Play!.Condition5412!.Current.Physical);

        var restartedSource = fixture.Source();
        restartedSource.FailRead = 1; // Lookup/recovery of a result must not need today's source.
        var restarted = new DurableSessionPlayService(fixture.Store(), restartedSource);
        var result = restarted.RecoverCharacterOperation(OwnerScope.LocalSingleUser, fixture.Id, request.OperationId!);
        Assert.IsNull(result.Failure);
        Assert.AreEqual(Digest(published), Digest(result.Payload));
        Assert.AreEqual(noEffect, DispatchCondition(restarted, fixture.Id, request, sync) is not null);
        Assert.AreEqual(0, restartedSource.Reads);
        Assert.AreEqual(noEffect ? 3 : 2, fixture.Dashboard().Play!.Condition5412!.Current.Physical);
        Assert.AreEqual(1, fixture.Stored().Count);
        var next = ConditionRequest(fixture.Dashboard(), "subsequent", 1);
        Assert.IsNull(DispatchCondition(fixture.Play(), fixture.Id, next, sync));
        Assert.AreEqual(1, fixture.Dashboard().Play!.Condition5412!.Current.Physical);
    }

    [TestMethod]
    [DataRow("before-complete", false, false)]
    [DataRow("before-complete", true, false)]
    [DataRow("during-complete", false, false)]
    [DataRow("during-complete", true, false)]
    [DataRow("after-prepare", false, false)]
    [DataRow("legacy", false, false)]
    [DataRow("before-complete", false, true)]
    [DataRow("legacy", false, true)]
    public void Condition_unknown_publication_and_legacy_intents_stay_inspectable_without_replay(string fault, bool noEffect, bool sync)
    {
        using var fixture = new ConditionRecoveryFixture();
        var request = ConditionRequest(fixture.Dashboard(), "uncertain", 2);
        if (fault == "legacy")
        {
            string kind = sync ? "sync" : "apply";
            var intent = new SessionPlayOperation(request.OperationId!,
                OperationDigest(kind, request.OverlayId, request.BaseCharacterVersion, request.Events, null),
                kind, request.OverlayId, request.BaseCharacterVersion, request.Events, null, DateTimeOffset.UtcNow);
            fixture.Store().Execute(OwnerScope.LocalSingleUser, fixture.Id, tx => tx.Prepare(intent));
        }
        else
        {
            var source = fixture.Source();
            if (noEffect) source.FailRead = 2;
            var play = new DurableSessionPlayService(new ConditionFaultStore(fixture.Store(), fault, fixture.DirectoryPath), source);
            Assert.IsNotNull(DispatchCondition(play, fixture.Id, request, sync));
        }

        var before = fixture.JournalBytes();
        var restartedSource = fixture.Source();
        restartedSource.FailRead = 1;
        var restarted = new DurableSessionPlayService(fixture.Store(), restartedSource);
        if (!sync)
        {
            var inspected = restarted.InspectCharacterOperation(OwnerScope.LocalSingleUser, fixture.Id, request);
            Assert.IsNull(inspected.Failure);
            Assert.AreEqual(SessionPlayLookupStatus.PreparedOnly, inspected.Payload!.Status);
        }
        Assert.IsNull(fixture.Stored().Single().Result);
        var failure = restarted.RecoverCharacterOperation(OwnerScope.LocalSingleUser, fixture.Id, request.OperationId!).Failure;
        Assert.IsNotNull(failure);
        Assert.AreEqual("condition-prepared-outcome-uncertain", failure.Code);
        Assert.AreEqual(request.OperationId, failure.OperationId);
        Assert.AreEqual(SessionOperationRetryClasses.DoNotRetry, failure.Recovery.RetryClass);
        Assert.IsFalse(failure.Recovery.Retriable);
        Assert.IsFalse(failure.Recovery.CanContinue);
        Assert.AreEqual(SessionOperationSafeActionIds.OpenSupport, failure.Recovery.PrimaryAction!.ActionId);
        Assert.AreEqual(failure.Code, DispatchCondition(restarted, fixture.Id, request, sync)!.Code);
        Assert.AreEqual(0, restartedSource.Reads, "An unknown original must never be reduced on retry.");
        Assert.AreEqual(before, fixture.JournalBytes(), "Inspection/recovery must retain every original byte.");
        var next = request with { OperationId = "new-operation" };
        Assert.AreEqual("pending-operation-requires-recovery", DispatchCondition(fixture.Play(), fixture.Id, next, sync)!.Code);
        Assert.AreEqual("pending-operation-requires-recovery",
            fixture.Play().GetCharacterProjection(OwnerScope.LocalSingleUser, fixture.Id).Failure!.Code);
        Assert.IsNull(fixture.Stored().Single().Result);
    }

    [TestMethod]
    public void Condition_owner_source_revision_and_payload_guards_remain_effective()
    {
        using var fixture = new ConditionRecoveryFixture();
        var request = ConditionRequest(fixture.Dashboard(), "guarded", 2);
        var source = fixture.Source();
        source.FailRead = 2;
        source.Fault = "owner";
        var play = new DurableSessionPlayService(fixture.Store(), source);
        Assert.AreEqual("resolved-owner-character-edition-mismatch", DispatchCondition(play, fixture.Id, request, false)!.Code);
        Assert.AreEqual(3, fixture.Dashboard().Play!.Condition5412!.Current.Physical);
        Assert.IsNotNull(play.InspectCharacterOperation(new OwnerScope("another-owner"), fixture.Id, request).Failure);
        var changed = request with { Events = [request.Events[0] with { EventId = "changed-payload" }] };
        Assert.AreEqual("operation-payload-mismatch", DispatchCondition(fixture.Play(), fixture.Id, changed, false)!.Code);

        source = fixture.Source();
        source.FailRead = 3;
        source.Fault = "source";
        play = new DurableSessionPlayService(fixture.Store(), source);
        Assert.IsNotNull(DispatchCondition(play, fixture.Id, request with { OperationId = "source-changed" }, false));
        Assert.IsNull(fixture.Stored().Last().Result!.Snapshot);
        Assert.AreEqual(3, fixture.Dashboard().Play!.Condition5412!.Current.Physical);

        var staleVersion = request.BaseCharacterVersion with { VersionId = "999999" };
        var staleBase = request with { OperationId = "stale-base", BaseCharacterVersion = staleVersion,
            Events = [request.Events[0] with { BaseCharacterVersion = staleVersion }] };
        Assert.AreEqual("operation-base-runtime-edition-mismatch", DispatchCondition(fixture.Play(), fixture.Id, staleBase, false)!.Code);
        Assert.AreEqual(3, fixture.Dashboard().Play!.Condition5412!.Current.Physical);

        Assert.IsNull(DispatchCondition(fixture.Play(), fixture.Id, request with { OperationId = "valid" }, false));
        var after = fixture.Dashboard();
        var stale = request with { OperationId = "stale-review", Events = [request.Events[0] with {
            EventId = "stale-event", Sequence = 2, ParentEventId = request.Events[0].EventId }] };
        Assert.AreEqual("condition-review-changed", DispatchCondition(fixture.Play(), fixture.Id, stale, false)!.Code);
        Assert.AreEqual(Digest(after), Digest(fixture.Dashboard()));
    }

    private static void AssertConditionNotApplied(SessionPlayFailure? failure)
    {
        Assert.IsNotNull(failure);
        Assert.AreEqual("condition-operation-not-applied", failure.Code);
        Assert.AreEqual(SessionOperationRetryClasses.ContinueWithCurrentState, failure.Recovery.RetryClass);
        Assert.IsFalse(failure.Recovery.Retriable);
        Assert.IsTrue(failure.Recovery.CanContinue);
        Assert.AreEqual(SessionOperationSafeActionIds.Continue, failure.Recovery.PrimaryAction!.ActionId);
    }

    private static SessionPlayFailure? DispatchCondition(DurableSessionPlayService play, string id, SessionPatchRequest request, bool sync)
    {
        if (!sync) return play.ApplyCharacterPatches(OwnerScope.LocalSingleUser, id, request).Failure;
        var result = play.SyncCharacterLedger(OwnerScope.LocalSingleUser, id,
            new(request.OverlayId, request.BaseCharacterVersion, request.Events) { OperationId = request.OperationId });
        if (result.Failure is not null) return result.Failure;
        return play.RecoverCharacterOperation(OwnerScope.LocalSingleUser, id, request.OperationId!).Payload!.Failure;
    }

    private static SessionPatchRequest ConditionRequest(SessionOverlaySnapshot frame, string id, int physical)
    {
        var condition = frame.Play!.Condition5412!;
        var before = condition.Current;
        var treatment = new SessionPlayCrashRecoveryInput(SessionPlayCrashRecoveryKind.Healing,
            new(before.PhysicalMaximum, before.StunMaximum, physical, before.Stun), before.Overflow,
            before.Stabilized ?? false, "GM", "Reviewed table healing receipt", 0, true,
            before.Physical, before.Stun, before.Overflow);
        var command = new SessionPlayConditionCommand5412(condition.InitialDigest, condition.Revision,
            frame.Play.ReplicaCursor, id + "-table", treatment.Adjudicator, treatment.Evidence, true, null, treatment);
        return new(frame.OverlayId, frame.BaseCharacterVersion,
            [new(id + "-event", frame.OverlayId, frame.BaseCharacterVersion, "condition-test-device",
                OwnerScope.LocalSingleUser.NormalizedValue, frame.Play.History.Count + 1L, SessionPlayConditionCommand5412.EventType,
                new Dictionary<string, RulesetCapabilityValue> { ["condition"] = new("string", StringValue: JsonSerializer.Serialize(command, Json)) },
                DateTimeOffset.UnixEpoch, ParentEventId: frame.Play.History.LastOrDefault()?.EventId)]) { OperationId = id };
    }

    private sealed class ConditionRecoveryFixture : IDisposable
    {
        private readonly CharacterCreationFinalizationServiceTests.ReadyContext context;
        private readonly SessionPlayAuthority authority;
        public string Id => context.WorkspaceId.Value;
        public string DirectoryPath => context.Directory;
        public ConditionRecoveryFixture()
        {
            context = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true);
            InitialEdgeTests.Finalize(context);
            var owners = new ReadbackOwners1414();
            var stamp = owners.Capture();
            Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
            using (lease)
            {
                var workspace = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
                var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
                    new ReadbackProfiles1601(), context.Resolver, new WorkspaceSessionPlaySource(workspace, context.Resolver));
                var resolved = resolver.ResolveInitialWithOwnerLease(owners, stamp, lease!, Id);
                // Keep the real SR5 source/capabilities; seed controlled damage before journal enrollment.
                var initial = resolved.InitialCondition5412! with { PhysicalFilled = 3, StunFilled = 0, CanonicalCondition = null, Digest = "" };
                resolved = resolved with {
                    InitialCondition5412 = initial with { Digest = Digest(initial) },
                    Trackers = resolved.Trackers.Select(t => t.TrackerId == "physical" ? t with { DefaultValue = 3 }
                        : t.TrackerId == "stun" ? t with { DefaultValue = 0 } : t).ToArray(),
                    Binding = resolved.Binding with { AuthorityDigest = "" }
                };
                authority = resolved with { Binding = resolved.Binding with { AuthorityDigest = Digest(resolved) } };
            }
        }
        public FileSessionLedgerStore Store() => new(context.Directory);
        public ConditionFaultAuthority Source(bool scoped = false) => new(authority, scoped);
        public DurableSessionPlayService Play() => new(Store(), Source());
        public SessionOverlaySnapshot Dashboard(DurableSessionPlayService? play = null)
        {
            var result = (play ?? Play()).GetCharacterProjection(OwnerScope.LocalSingleUser, Id);
            Assert.IsNull(result.Failure, result.Failure?.Code);
            return result.Payload!.Overlay;
        }
        public IReadOnlyList<SessionPlayStoredOperation> Stored()
            => Store().Inspect(OwnerScope.LocalSingleUser, Id, reader => reader!.ReadOperations());
        public string JournalBytes()
        {
            string scope = Path.GetDirectoryName(Directory.EnumerateFiles(context.Directory,
                "000001.intent.json", SearchOption.AllDirectories).Single())!;
            return string.Join("|", Directory.EnumerateFileSystemEntries(scope).Order(StringComparer.Ordinal)
                .Select(path => path + ":" + (File.Exists(path) ? Convert.ToBase64String(File.ReadAllBytes(path)) : "directory")));
        }
        public void Dispose() => context.Dispose();
    }

    private sealed class ConditionFaultAuthority(SessionPlayAuthority value, bool scoped) : ISessionPlayAuthorityResolver
    {
        public int Reads;
        public int FailRead;
        public string Fault = "io";
        private int begins;
        public ISessionPlayOperationAuthority1139? BeginOperation1139(OwnerScope owner, string characterId)
        {
            if (++begins == 2 && Fault == "begin") throw new IOException("opening observation");
            return scoped ? new Observation(() => Resolve(owner, characterId)) : null;
        }
        public SessionPlayAuthority Resolve(OwnerScope owner, string characterId)
        {
            if (++Reads != FailRead) return value;
            if (Fault is "owner" or "source")
            {
                var changed = value with { Binding = value.Binding with { AuthorityDigest = "",
                    OwnerId = Fault == "owner" ? "another-owner" : value.Binding.OwnerId,
                    SourceDigest = Fault == "source" ? "changed-source" : value.Binding.SourceDigest } };
                return changed with { Binding = changed.Binding with { AuthorityDigest = Digest(changed) } };
            }
            Exception failure = Fault switch {
                "unavailable" => new SessionPlayException(SessionPlayFailures.Unavailable("source-unavailable")),
                "access" => new UnauthorizedAccessException("source access lost"),
                "json" => new JsonException("source unreadable"),
                _ => new IOException("source read interrupted")
            };
            throw failure;
        }
        public SessionConditionTransferBinding ResolveRecoveryCurrent(OwnerScope owner, string characterId)
        {
            var current = Resolve(owner, characterId);
            long revision = long.Parse(current.Binding.Version.VersionId, System.Globalization.CultureInfo.InvariantCulture);
            return new(current, revision, revision, "incarnation", "slot", "auxiliary", "owner-observation");
        }
        private sealed class Observation(Func<SessionPlayAuthority> resolve) : ISessionPlayOperationAuthority1139
        {
            public SessionPlayAuthority Resolve() => resolve();
            public void Dispose() { }
        }
    }

    // Faults surround real file writes; neither intent nor result is held in an in-memory fake store.
    private sealed class ConditionFaultStore(ISessionPlayStore inner, string fault, string? directory = null) : ISessionPlayStore
    {
        public T Execute<T>(OwnerScope owner, string id, Func<ISessionPlayTransaction, T> action)
            => inner.Execute(owner, id, tx => action(new Transaction(tx, fault, directory)));
        public T Inspect<T>(OwnerScope owner, string id, Func<ISessionPlayReader?, T> action) => inner.Inspect(owner, id, action);
        private sealed class Transaction(ISessionPlayTransaction inner, string fault, string? directory) : ISessionPlayTransaction
        {
            public SessionPlayOrigin? ReadOrigin() => inner.ReadOrigin();
            public IReadOnlyList<SessionPlayStoredOperation> ReadOperations() => inner.ReadOperations();
            public IReadOnlyList<SessionConditionTransferStored> ReadConditionTransfers() => inner.ReadConditionTransfers();
            public IReadOnlyList<SessionNaturalRecoveryStored> ReadNaturalRecoveries() => inner.ReadNaturalRecoveries();
            public IReadOnlyList<SessionCalendarContinuation> ReadCalendarContinuations() => inner.ReadCalendarContinuations();
            public IReadOnlyList<SessionFocusContinuationStored7490> ReadFocusContinuations7490() => inner.ReadFocusContinuations7490();
            public void CreateOrigin(SessionPlayOrigin origin) => inner.CreateOrigin(origin);
            public SessionPlayStoredOperation Prepare(SessionPlayOperation intent)
            {
                var prepared = inner.Prepare(intent);
                if (fault == "after-prepare") throw new IOException("lost prepare response");
                return prepared;
            }
            public void Complete(SessionPlayStoredOperation operation, SessionPlayOperationResult result)
            {
                if (fault == "before-complete") throw new IOException("publication interrupted");
                if (fault == "during-complete")
                {
                    // Fail inside the real store's structural preflight, after entering Complete.
                    // The caller cannot treat a store exception as proof of publication absence.
                    var intentPath = Directory.EnumerateFiles(directory!, operation.Ordinal.ToString("D6",
                        System.Globalization.CultureInfo.InvariantCulture) + ".intent.json", SearchOption.AllDirectories).Single();
                    Directory.CreateDirectory(intentPath.Replace(".intent.json", ".result.json", StringComparison.Ordinal));
                }
                inner.Complete(operation, result);
                if (fault == "after-complete") throw new IOException("lost result response");
            }
        }
    }
}
