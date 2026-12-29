using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void ReceiptHistory4975_retained_display_normalizes_account_storage_but_keeps_exact_owner_generation()
    {
        var paddedOwner = new OwnerScope(" AlIcE ");
        var storageOwner = new OwnerScope("alice");
        Assert.AreEqual(storageOwner.Value, paddedOwner.NormalizedValue);
        Assert.AreNotEqual(storageOwner, paddedOwner);
        using var context = ReadyContext.Create(includeGearReview: true, includeNonEmptyPurchases: true,
            qualityName: "Ambidextrous", amendSettings: _ => { }, sourcebooksOwner800: storageOwner);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        owners.Set(storageOwner);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var prepared = PrepareDraft550(context, store, owners, sourcebookSelection: true);
        var receipt = Success425(DraftService550(context, store, owners).ApplyDraftWithCampaign(
            owners.Capture(), prepared.Command, CharacterCreationCampaignExecutionContext.Capture(
                prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        var stored = store.Get(storageOwner, context.WorkspaceId);
        Assert.IsTrue(stored.Success, stored.Error);
        Assert.IsFalse(store.Get(context.WorkspaceId).Success, "The retained workspace belongs only to the account store.");
        Assert.AreEqual(receipt, stored.Value!.Document.AuxiliaryState.CharacterCreationCompletionDrafts!.Single().Receipt);
        string expectedDocument = JsonSerializer.Serialize(stored.Value.Document);
        string recordPath = Directory.EnumerateFiles(context.Directory, context.WorkspaceId.Value + ".json",
            SearchOption.AllDirectories).Single();
        byte[] committed = File.ReadAllBytes(recordPath);
        Assert.IsNotNull(JsonNode.Parse(committed)!["RetainedRuleSources"]);

        // Go through the real display caller: it normalizes storage identity while
        // the observation and each live lease retain the exact padded account stamp.
        owners.Set(paddedOwner);
        var stamp = owners.Capture();
        Assert.AreEqual(paddedOwner, stamp.Owner);
        using var observation = BeginDisplayReceiptHistory4975(context, store, owners);
        var overview = DisplayLease4975(owners, lease => observation.GetOverview(lease));
        Assert.IsTrue(overview.Success, overview.Error);
        Assert.AreEqual(context.WorkspaceId, overview.Value!.Workspace.Id);
        Assert.AreEqual(expectedDocument, JsonSerializer.Serialize(overview.Value.Workspace.Document));
        var workspace = DisplayLease4975(owners, lease => observation.GetWorkspace(lease));
        Assert.IsTrue(workspace.Success, workspace.Error);
        Assert.AreEqual(expectedDocument, JsonSerializer.Serialize(workspace.Value!.Document));
        Assert.AreEqual(stamp, owners.Capture());

        owners.Set(paddedOwner);
        Assert.AreEqual(stamp.Owner, owners.Capture().Owner);
        Assert.AreEqual(stamp.TransitionRevision + 1, owners.Capture().TransitionRevision);
        var rejected = DisplayLease4975(owners, lease => observation.GetWorkspace(lease));
        Assert.IsFalse(rejected.Success, "A generation-only change must retire the original observation.");
        Assert.IsNull(rejected.Value);
        Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, rejected.Outcome);

        owners.Set(storageOwner);
        using var normalized = BeginDisplayReceiptHistory4975(context, store, owners);
        var sameStore = DisplayLease4975(owners, lease => normalized.GetWorkspace(lease));
        Assert.IsTrue(sameStore.Success, sameStore.Error);
        Assert.AreEqual(context.WorkspaceId, sameStore.Value!.Id);
        Assert.AreEqual(expectedDocument, JsonSerializer.Serialize(sameStore.Value.Document));
        Assert.IsFalse(DisplayLease4975(owners, lease => observation.GetWorkspace(lease)).Success);
        Assert.AreEqual(0, owners.ActiveLeases);
        CollectionAssert.AreEqual(committed, File.ReadAllBytes(recordPath));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ReceiptHistory4975_completed_display_replays_once_across_leases_and_detaches_returned_graphs(bool orderedHistory)
    {
        using var context = DisplayReceiptHistoryContext4975(orderedHistory);
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = CompleteDisplayReceiptHistory4975(context, store, writes, orderedHistory);
        var committed = PersistedBytes925(context);
        var reader = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        int replays = 0, validations = 0;
        using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => validations++);
        using var observation = BeginDisplayReceiptHistory4975(context, reader, prepared.Owners);

        var overview = DisplayLease4975(prepared.Owners, lease => observation.GetOverview(lease));
        Assert.IsTrue(overview.Success, overview.Error);
        var first = overview.Value!.Workspace;
        Assert.AreEqual("sr5", first.Document.RulesetId);
        Assert.AreEqual(prepared.Review.Projection.CharacterXml, first.Document.Content);
        Assert.AreEqual(prepared.Original.ContentRevision + 1, first.ContentRevision);
        Assert.AreEqual(first.ContentRevision, first.SavedRevision);
        string expectedDocument = JsonSerializer.Serialize(first.Document);
        Assert.AreEqual(1, replays, "The first display read must replay the actual selected archive.");
        Assert.AreEqual(1, validations);
        first.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.State.ExtensionData =
            new Dictionary<string, JsonElement> { ["display4975"] = JsonSerializer.SerializeToElement("changed") };

        var workspace = DisplayLease4975(prepared.Owners, lease => observation.GetWorkspace(lease));
        Assert.IsTrue(workspace.Success, workspace.Error);
        Assert.AreEqual(1, replays, "A second owner lease may reuse only the detached archive calculation.");
        Assert.AreEqual(2, validations, "Both display reads must execute full auxiliary validation.");
        var second = workspace.Value!;
        Assert.AreEqual(expectedDocument, JsonSerializer.Serialize(second.Document));
        Assert.AreEqual(first.Id, second.Id);
        Assert.AreEqual(first.ContentRevision, second.ContentRevision);
        Assert.AreEqual(first.SavedRevision, second.SavedRevision);
        Assert.AreEqual(first.LastUpdatedUtc, second.LastUpdatedUtc);
        Assert.AreNotSame(first.Document, second.Document);
        Assert.AreNotSame(first.Document.AuxiliaryState.CharacterCreationFinalizationArchive,
            second.Document.AuxiliaryState.CharacterCreationFinalizationArchive);
        Assert.AreNotSame(first.Document.AuxiliaryState.CharacterCreationFinalizationReceipts!.Single().Receipt,
            second.Document.AuxiliaryState.CharacterCreationFinalizationReceipts!.Single().Receipt);

        // A second observation on the same store/parser/owner must start cold.
        using var independent = BeginDisplayReceiptHistory4975(context, reader, prepared.Owners);
        var isolated = DisplayLease4975(prepared.Owners, lease => independent.GetOverview(lease));
        Assert.IsTrue(isolated.Success, isolated.Error);
        Assert.AreEqual(expectedDocument, JsonSerializer.Serialize(isolated.Value!.Workspace.Document));
        Assert.AreEqual(2, replays);
        Assert.AreEqual(3, validations);
        var again = DisplayLease4975(prepared.Owners, lease => observation.GetWorkspace(lease));
        Assert.IsTrue(again.Success, again.Error);
        Assert.AreEqual(expectedDocument, JsonSerializer.Serialize(again.Value!.Document));
        Assert.AreEqual(2, replays, "Another observation must not replace this observation's calculation.");
        Assert.AreEqual(4, validations);

        var ordinary = reader.Get(context.WorkspaceId);
        Assert.IsTrue(ordinary.Success, ordinary.Error);
        Assert.AreEqual(3, replays, "Ordinary reads cannot borrow a display calculation.");
        Assert.AreEqual(5, validations);
        Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(
            ordinary.Value!, out _, out _));
        Assert.AreEqual(3, replays);
        writes.AssertSingleSaveAttempt(prepared);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, true)]
    public void ReceiptHistory4975_retained_current_display_replays_once_and_retires_on_late_source_tamper(
        bool orderedHistory, bool currentSource)
    {
        using var context = DisplayReceiptHistoryContext4975(orderedHistory);
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = CompleteDisplayReceiptHistory4975(context, store, writes, orderedHistory);
        RetainLeasedProjection(context, prepared.Owners, context.Queries);
        var committed = PersistedBytes925(context);
        // Local capture changed the incarnation: tamper its live historical/current
        // source, not the obsolete artifact addressed by DisplaySource4975.
        string sourcePath = LeasedProjectionSource(context, prepared, current: currentSource);
        byte[] source = File.ReadAllBytes(sourcePath), changed = source.ToArray();
        changed[^1] ^= 1;
        DateTime sourceTime = File.GetLastWriteTimeUtc(sourcePath);
        int replays = 0, validations = 0, completedValidations = 0, tamperWrites = 0;
        bool tamperAfterValidation = false;
        using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => validations++, _ =>
        {
            completedValidations++;
            if (!tamperAfterValidation) return;
            tamperAfterValidation = false;
            tamperWrites++;
            File.WriteAllBytes(sourcePath, changed);
            File.SetLastWriteTimeUtc(sourcePath, sourceTime);
        });
        using var observation = BeginDisplayReceiptHistory4975(context, store, prepared.Owners);
        var weapons = observation as IWorkspaceCurrentWeaponsObservation;
        Assert.IsNotNull(weapons, "Use the real display observation's weapons projection.");
        Assert.IsTrue(weapons.SupportsWeapons);
        var leases = new List<IOwnerContextLease>();
        string? expectedSnapshot = null;

        var first = ReadWorkspace(observation);
        Assert.AreEqual("sr5", first.Document.RulesetId);
        Assert.AreEqual(prepared.Review.Projection.CharacterXml, first.Document.Content);
        Assert.AreEqual(prepared.Original.ContentRevision + 1, first.ContentRevision);
        Assert.AreEqual(first.ContentRevision, first.SavedRevision);
        Assert.IsFalse(XDocument.Parse(first.Document.Content).Root!.Element("weapons")?.Elements("weapon").Any() == true);
        AssertCounts(1, 1);
        ReadWorkspace(observation);
        var armament = Read(lease => weapons.GetWeapons(lease));
        Assert.IsTrue(armament.Success, armament.Error);
        Assert.IsNotNull(armament.Value);
        Assert.AreEqual(0, armament.Value.Count);
        Assert.AreEqual(0, armament.Value.Weapons.Count);
        ReadWorkspace(observation);
        ReadWorkspace(observation);
        Assert.AreEqual(5, leases.Count);
        AssertCounts(1, 5);
        AssertPersistedBytes925(context, committed);

        try
        {
            tamperAfterValidation = true;
            var rejected = Read(lease => observation.GetWorkspace(lease));
            Assert.AreEqual(1, tamperWrites, "Drift must occur after the warm read's full auxiliary validation.");
            Assert.IsFalse(rejected.Success, "A retained calculation must not hide late live-source drift.");
            Assert.IsNull(rejected.Value);
            AssertCounts(1, 6);
            Assert.AreEqual(source.LongLength, new FileInfo(sourcePath).Length);
            Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
            var tampered = committed.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            tampered[Path.GetRelativePath(Path.Combine(context.Directory, "workspaces"), sourcePath)] = changed;
            AssertPersistedBytes925(context, tampered);
        }
        finally
        {
            tamperAfterValidation = false;
            File.WriteAllBytes(sourcePath, source);
            File.SetLastWriteTimeUtc(sourcePath, sourceTime);
        }

        var retired = Read(lease => observation.GetWorkspace(lease));
        Assert.IsFalse(retired.Success, "Restored bytes must not revive the refused observation.");
        Assert.IsNull(retired.Value);
        Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, retired.Outcome);
        var retiredWeapons = Read(lease => weapons.GetWeapons(lease));
        Assert.IsFalse(retiredWeapons.Success);
        Assert.IsNull(retiredWeapons.Value);
        Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, retiredWeapons.Outcome);
        AssertCounts(1, 6);
        using var independent = BeginDisplayReceiptHistory4975(context, store, prepared.Owners);
        ReadWorkspace(independent);
        AssertCounts(2, 7);
        Assert.IsFalse(Read(lease => observation.GetWorkspace(lease)).Success);
        AssertCounts(2, 7);
        writes.AssertSingleSaveAttempt(prepared);
        AssertPersistedBytes925(context, committed);

        T Read<T>(Func<IOwnerContextLease, T> read)
            => DisplayLease4975(prepared.Owners, lease =>
            {
                Assert.IsFalse(leases.Any(previous => ReferenceEquals(previous, lease)), "Every read needs a distinct lease.");
                leases.Add(lease);
                Assert.AreEqual(1, prepared.Owners.ActiveLeases);
                return read(lease);
            });

        WorkspaceDocumentSnapshot ReadWorkspace(IWorkspaceCurrentDisplayObservation selected)
        {
            var result = Read(lease => selected.GetWorkspace(lease));
            Assert.IsTrue(result.Success, result.Error);
            Assert.IsNotNull(result.Value);
            Assert.AreEqual(context.WorkspaceId, result.Value.Id);
            expectedSnapshot ??= JsonSerializer.Serialize(result.Value);
            Assert.AreEqual(expectedSnapshot, JsonSerializer.Serialize(result.Value));
            return result.Value;
        }

        void AssertCounts(int expectedReplays, int expectedValidations)
        {
            Assert.AreEqual(expectedReplays, replays, "Count genuine SelectedReplay entries, including current-environment admission.");
            Assert.AreEqual(expectedValidations, validations, "Every admitted read must run full auxiliary validation.");
            Assert.AreEqual(expectedValidations, completedValidations);
            Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        }
    }

    [TestMethod]
    [DataRow("owner")]
    [DataRow("owner-epoch")]
    [DataRow("record")]
    [DataRow("slot")]
    [DataRow("timestamp")]
    [DataRow("source")]
    [DataRow("campaign")]
    [DataRow("receipt")]
    [DataRow("archive")]
    public void ReceiptHistory4975_completed_display_mutation_retires_observation_after_restoration(string change)
    {
        using var context = ReviewedApplyContext4637();
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = CompleteDisplayReceiptHistory4975(context, store, writes);
        var committed = PersistedBytes925(context);
        var owners = prepared.Owners;
        var originalOwner = owners.Current;
        string recordPath = Record418(context), sourcePath = DisplaySource4975(context, prepared);
        string slotPath = recordPath + ".slot";
        string replacementPath = Path.Combine(context.Directory, "display4975-source-replacement.bin");
        string originalSourcePath = Path.Combine(context.Directory, "display4975-source-original.bin");
        byte[] record = File.ReadAllBytes(recordPath), source = File.ReadAllBytes(sourcePath);
        byte[]? slot = File.Exists(slotPath) ? File.ReadAllBytes(slotPath) : null;
        DateTime recordTime = File.GetLastWriteTimeUtc(recordPath), sourceTime = File.GetLastWriteTimeUtc(sourcePath);
        DateTime slotTime = slot is null ? default : File.GetLastWriteTimeUtc(slotPath);
        int replays = 0, validations = 0;
        using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => validations++);
        using var observation = BeginDisplayReceiptHistory4975(context, store, owners);
        var first = DisplayLease4975(owners, lease => observation.GetOverview(lease));
        Assert.IsTrue(first.Success, first.Error);
        Assert.AreEqual(1, replays);
        Assert.AreEqual(1, validations);

        try
        {
            if (change is "owner" or "owner-epoch")
            {
                owners.Set(new OwnerScope("display4975-other-owner"));
                if (change == "owner-epoch") owners.Set(originalOwner);
            }
            else if (change == "timestamp")
            {
                File.SetLastWriteTimeUtc(recordPath, recordTime.AddMinutes(1));
                Assert.AreEqual(recordTime.AddMinutes(1), File.GetLastWriteTimeUtc(recordPath));
            }
            else if (change == "slot")
                File.WriteAllText(slotPath, Guid.NewGuid().ToString("N"));
            else if (change == "source")
            {
                byte[] replacement = source.ToArray();
                replacement[^1] ^= 1;
                // Replace the file at the same path, length and timestamp.
                File.Copy(sourcePath, replacementPath);
                File.WriteAllBytes(replacementPath, replacement);
                File.Move(sourcePath, originalSourcePath);
                File.Move(replacementPath, sourcePath);
                File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                Assert.AreEqual(source.LongLength, new FileInfo(sourcePath).Length);
                Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
            }
            else
            {
                var changed = JsonNode.Parse(record)!;
                if (change == "record") changed["Display4975"] = "changed";
                else if (change == "campaign")
                    changed["RetainedRuleSources"]!["CommittedCampaign"]!["State"] = (int)CharacterCreationCampaignState.Denied;
                else if (change == "receipt")
                    changed["AuxiliaryState"]!["CharacterCreationFinalizationReceipts"]![0]!["Receipt"]!["CharacterCreated"] = false;
                else
                {
                    Assert.AreEqual("archive", change);
                    changed["AuxiliaryState"]!["CharacterCreationFinalizationArchive"]!["State"]!["display4975"] = "changed";
                }
                File.WriteAllText(recordPath, changed.ToJsonString());
                File.SetLastWriteTimeUtc(recordPath, recordTime);
            }
            var rejected = DisplayLease4975(owners, lease => observation.GetWorkspace(lease));
            Assert.IsFalse(rejected.Success, $"Changed {change} must not inherit a previous completed display.");
            Assert.IsNull(rejected.Value, "An unvalidated document and receipt must remain hidden.");
            Assert.AreEqual(1, replays, "A refused binding or recovery must not replay completion.");
        }
        finally
        {
            if (owners.Current != originalOwner) owners.Set(originalOwner);
            File.WriteAllBytes(recordPath, record);
            File.SetLastWriteTimeUtc(recordPath, recordTime);
            // Restore the original file itself after replacement, including its access metadata.
            if (File.Exists(originalSourcePath))
                File.Move(originalSourcePath, sourcePath, overwrite: true);
            else File.WriteAllBytes(sourcePath, source);
            File.SetLastWriteTimeUtc(sourcePath, sourceTime);
            if (File.Exists(replacementPath)) File.Delete(replacementPath);
            if (slot is null) File.Delete(slotPath);
            else
            {
                File.WriteAllBytes(slotPath, slot);
                File.SetLastWriteTimeUtc(slotPath, slotTime);
            }
        }
        int validationsAfterRefusal = validations;
        var stillRejected = DisplayLease4975(owners, lease => observation.GetOverview(lease));
        Assert.IsFalse(stillRejected.Success, "Restored bytes and owner must not revive a refused observation.");
        Assert.IsNull(stillRejected.Value);
        Assert.AreEqual(1, replays);
        Assert.AreEqual(validationsAfterRefusal, validations);
        using var fresh = BeginDisplayReceiptHistory4975(context, store, owners);
        var restored = DisplayLease4975(owners, lease => fresh.GetWorkspace(lease));
        Assert.IsTrue(restored.Success, restored.Error);
        Assert.AreEqual(JsonSerializer.Serialize(first.Value!.Workspace.Document), JsonSerializer.Serialize(restored.Value!.Document));
        Assert.AreEqual(2, replays, "A new observation must validate restored completion through selected replay.");
        Assert.AreEqual(validationsAfterRefusal + 1, validations);
        writes.AssertSingleSaveAttempt(prepared);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    [DataRow("cancel-before-read")]
    [DataRow("cancel-after-validation")]
    [DataRow("dispose")]
    public void ReceiptHistory4975_completed_display_cancellation_or_disposal_cannot_revive_calculation(string end)
    {
        using var context = ReviewedApplyContext4637();
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = CompleteDisplayReceiptHistory4975(context, store, writes);
        var committed = PersistedBytes925(context);
        int replays = 0, validations = 0;
        using var cancellation = new CancellationTokenSource();
        using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => validations++, _ =>
        {
            if (end == "cancel-after-validation" && validations == 2) cancellation.Cancel();
        });
        using var observation = BeginDisplayReceiptHistory4975(context, store, prepared.Owners);
        var first = DisplayLease4975(prepared.Owners, lease => observation.GetOverview(lease));
        Assert.IsTrue(first.Success, first.Error);
        Assert.AreEqual(1, replays);
        Assert.AreEqual(1, validations);
        if (end == "dispose") observation.Dispose();
        else
        {
            if (end == "cancel-before-read") cancellation.Cancel();
            Assert.ThrowsExactly<OperationCanceledException>(() =>
            {
                _ = DisplayLease4975(prepared.Owners, lease => observation.GetWorkspace(lease, cancellation.Token));
            });
        }
        int expectedValidations = end == "cancel-after-validation" ? 2 : 1;
        Assert.AreEqual(expectedValidations, validations);
        var rejected = DisplayLease4975(prepared.Owners, lease => observation.GetWorkspace(lease));
        Assert.IsFalse(rejected.Success);
        Assert.IsNull(rejected.Value);
        Assert.AreEqual(1, replays);
        Assert.AreEqual(expectedValidations, validations);
        using var fresh = BeginDisplayReceiptHistory4975(context, store, prepared.Owners);
        var restored = DisplayLease4975(prepared.Owners, lease => fresh.GetOverview(lease));
        Assert.IsTrue(restored.Success, restored.Error);
        Assert.AreEqual(2, replays);
        Assert.AreEqual(expectedValidations + 1, validations);
        writes.AssertSingleSaveAttempt(prepared);
        AssertPersistedBytes925(context, committed);
    }

    private static ReadyContext DisplayReceiptHistoryContext4975(bool orderedHistory)
        // Use the same source setting as ReputationContext414's genuine ordered V4
        // variant, before bootstrap/review. Keep the Complete review/apply builder.
        => orderedHistory
            ? ReadyContext.Create(includeGearReview: true, wrapResolver: V4Sources905,
                amendSettings: settings => settings.SetElementValue("compensateskillgroupkarmadifference", "True"))
            : ReviewedApplyContext4637();

    private static ReviewedApplyPrepared4637 CompleteDisplayReceiptHistory4975(ReadyContext context,
        FileWorkspaceStore store, ArchiveWrites4807 writes, bool orderedHistory = false)
    {
        // V4 source execution does not imply archive V4: only ordered skill
        // compensation produces V4 authority. The ordinary builder emits V3.
        // Setup uses public review/apply operations, without inspecting calculation internals.
        Assert.AreEqual(typeof(XmlCharacterFileQueries), context.Queries.GetType());
        AssertArchiveQueryGate4846(context.Queries, expectedStateless: true);
        var prepared = PrepareReviewedApply4637(context, store, writes.Workspace);
        if (orderedHistory)
        {
            Assert.IsNotNull(prepared.Review.Projection.SkillGroupOrderAuthority);
            Assert.IsTrue(prepared.Review.Projection.SkillGroupOrderAuthority.ActiveSkillSourceOrder.Count > 0);
        }
        else Assert.IsNull(prepared.Review.Projection.SkillGroupOrderAuthority);
        var receipt = Success425(prepared.Service.ApplyReviewedWithCampaign(prepared.Owners.Capture(),
            prepared.Review, prepared.Command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        Assert.IsTrue(receipt.CharacterCreated);
        Assert.AreEqual(prepared.Original.ContentRevision + 1, receipt.ContentRevision);
        using var persisted = JsonDocument.Parse(File.ReadAllBytes(Record418(context)));
        Assert.AreEqual(5, persisted.RootElement.GetProperty("RecordSchemaVersion").GetInt32(),
            "Display calculation reuse requires the retained record format without legacy migration.");
        var auxiliary = persisted.RootElement.GetProperty("AuxiliaryState");
        var receipts = auxiliary.GetProperty("CharacterCreationFinalizationReceipts");
        Assert.AreEqual(1, receipts.GetArrayLength());
        Assert.AreEqual(JsonSerializer.Serialize(receipt), JsonSerializer.Serialize(
            receipts[0].GetProperty("Receipt").Deserialize<CharacterCreationFinalizationReceipt>()));
        var authority = auxiliary.GetProperty("CharacterCreationFinalizationArchive").GetProperty("CompletionAuthority")
            .Deserialize<CharacterCreationCompletionAuthority>();
        Assert.IsNotNull(authority);
        Assert.AreEqual(orderedHistory ? CharacterCreationCompletionAuthority.SchemaV4
            : CharacterCreationCompletionAuthority.SchemaV3, authority.Schema);
        Assert.IsNull(authority.Inputs);
        Assert.IsNull(authority.BootstrapSourceSnapshot);
        Assert.IsNotNull(authority.SelectedReplay);
        Assert.AreEqual(CharacterCreationCompletionReplayArchive.SchemaV1, authority.SelectedReplay.Schema);
        Assert.IsTrue(CharacterCreationCompletionReplayCodec.TryDecode(authority.SelectedReplay, out _, out var witness));
        if (orderedHistory)
        {
            Assert.IsNotNull(witness.Skills.KarmaCompensationSourceOrder);
            CollectionAssert.AreEqual(prepared.Review.Projection.SkillGroupOrderAuthority!.ActiveSkillSourceOrder.ToArray(),
                witness.Skills.KarmaCompensationSourceOrder.ToArray());
        }
        else Assert.IsNull(witness.Skills.KarmaCompensationSourceOrder);
        Assert.AreEqual(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4, authority.Proposal.RuleSourceExecutionSchema);
        Assert.AreEqual(JsonSerializer.Serialize(prepared.Command.Proposal), JsonSerializer.Serialize(authority.Proposal));
        Assert.IsNotNull(authority.Proposal.CampaignAuthority);
        Assert.AreEqual(prepared.Owners.Current.Value, authority.Proposal.CampaignAuthority.RetainedIdentity.OwnerId);
        Assert.IsFalse(auxiliary.EnumerateObject().Any(property =>
            (property.Name.EndsWith("Draft", StringComparison.Ordinal) || property.Name == "CharacterCreationCompletionDrafts")
            && property.Value.ValueKind != JsonValueKind.Null), "Completed display eligibility excludes active drafts.");
        var retained = persisted.RootElement.GetProperty("RetainedRuleSources");
        Assert.AreEqual(prepared.Owners.Current.NormalizedValue, retained.GetProperty("OwnerId").GetString());
        Assert.AreEqual(context.WorkspaceId.Value, retained.GetProperty("WorkspaceId").GetString());
        Assert.AreEqual(prepared.Original.LocalHistory!.IncarnationId, retained.GetProperty("IncarnationId").GetString());
        var campaign = retained.GetProperty("CommittedCampaign").Deserialize<CharacterCreationCommittedCampaign>();
        Assert.IsNotNull(campaign);
        Assert.AreEqual(CharacterCreationCommittedCampaign.SchemaV1, campaign.Schema);
        Assert.AreEqual(CharacterCreationCampaignState.AdmittedUnchangedPolicy, campaign.State);
        Assert.AreEqual(authority.Proposal.CampaignAuthority, campaign.Binding);
        Assert.AreEqual(receipt.ReceiptDigest, campaign.ReceiptDigest);
        Assert.IsTrue(File.Exists(DisplaySource4975(context, prepared)));
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        writes.AssertSingleSaveAttempt(prepared);
        return prepared;
    }

    private static string DisplaySource4975(ReadyContext context, ReviewedApplyPrepared4637 prepared)
        => Path.Combine(context.Directory, "workspaces", ".retained-rule-sources", context.WorkspaceId.Value,
            prepared.Original.LocalHistory!.IncarnationId, prepared.Command.Proposal.RuleSourceCaptureDigest![7..] + ".bin");

    private static IWorkspaceCurrentDisplayObservation BeginDisplayReceiptHistory4975(ReadyContext context,
        FileWorkspaceStore store, CharacterCreationAttributesServiceTests.AllocationOwners owners)
    {
        var files = new CharacterFileService();
        var codecs = new RulesetWorkspaceCodecResolver([new Sr5WorkspaceCodec(new XmlCharacterFileQueries(files),
            new XmlCharacterSectionQueries(new CharacterSectionService()), new XmlCharacterMetadataCommands(files))]);
        var observation = store.BeginCurrentDisplayObservation(owners, owners.Capture(), context.WorkspaceId, codecs);
        Assert.IsNotNull(observation);
        return observation;
    }

    private static T DisplayLease4975<T>(CharacterCreationAttributesServiceTests.AllocationOwners owners,
        Func<IOwnerContextLease, T> read)
    {
        Assert.AreEqual(0, owners.ActiveLeases, "Every display call must acquire a new owner lease.");
        Assert.IsTrue(owners.TryAcquire(owners.Capture(), out var lease));
        try { using (lease) return read(lease!); }
        finally { Assert.AreEqual(0, owners.ActiveLeases, "No display observation may retain an owner lease."); }
    }

    [TestMethod]
    public void ReceiptHistory4975_completed_stateless_SR5_cold_reads_each_validate_archive_once()
    {
        using var context = ReviewedApplyContext4637();
        AssertArchiveQueryGate4846(context.Queries, expectedStateless: true);
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var receipt = CompleteReceiptHistory4975(context, store, writes, context.Queries);
        var committed = PersistedBytes925(context);
        int thread = Environment.CurrentManagedThreadId;
        int replays = 0, validations = 0;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910"
                || source.Name == CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (Environment.CurrentManagedThreadId != thread) return;
                if (activity.OperationName == "SelectedReplay") replays++;
                if (activity.OperationName == "auxiliary-validation") validations++;
            }
        };
        ActivitySource.AddActivityListener(listener);

        WorkspaceStoredDocument? previous = null;
        for (int readNumber = 1; readNumber <= 2; readNumber++)
        {
            // Each store starts cold against the same committed bytes and parser.
            var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
            var read = cold.Get(context.WorkspaceId);
            Assert.IsTrue(read.Success, read.Error);
            var observed = read.Value!;
            Assert.AreEqual("sr5", observed.Document.RulesetId);
            Assert.IsTrue(bool.Parse(XDocument.Parse(observed.Document.Content).Root!.Element("created")!.Value));
            Assert.AreEqual(receipt.ContentRevision, observed.ContentRevision);
            Assert.AreEqual(JsonSerializer.Serialize(receipt), JsonSerializer.Serialize(observed.Document.AuxiliaryState
                .CharacterCreationFinalizationReceipts!.Single().Receipt));
            Assert.AreEqual(readNumber, validations, "Each cold read must perform its ordinary auxiliary validation.");
            Assert.AreEqual(readNumber, replays, "Receipt attachment must reuse only this read's completed archive validation.");

            var proof = observed.CreationReceiptHistory3659;
            Assert.IsNotNull(proof);
            Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(
                observed, out var history, out long revision));
            var archived = observed.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.State;
            Assert.AreEqual(receipt.PreviousContentRevision, revision);
            Assert.AreEqual(JsonSerializer.Serialize(archived), JsonSerializer.Serialize(history));
            Assert.AreNotSame(archived, history);
            Assert.IsTrue(proof.TryRead(observed, out var second, out long secondRevision));
            Assert.AreEqual(revision, secondRevision);
            Assert.AreEqual(JsonSerializer.Serialize(history), JsonSerializer.Serialize(second));
            Assert.AreNotSame(history, second);
            Assert.AreEqual(readNumber, replays, "Reading attached history must not replay the archive again.");
            if (previous is not null)
            {
                Assert.AreNotSame(previous, observed);
                Assert.AreNotSame(previous.CreationReceiptHistory3659, proof);
            }
            previous = observed;
        }
        Assert.AreEqual(1, writes.Workspace.Flushed);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ReceiptHistory4975_later_V4_writer_replays_candidate_once_and_rejects_mismatched_current_identities(
        bool replaceAllIdentities)
    {
        using var context = DisplayReceiptHistoryContext4975(orderedHistory: true);
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = CompleteDisplayReceiptHistory4975(context, store, writes, orderedHistory: true);
        // The ReadyContext fixture created a local runner. Scoped entry points
        // reject that sentinel. Use the local overloads for the whole round trip.
        Assert.IsTrue(prepared.Owners.Current.UsesLocalSingleUserValue);
        Assert.IsFalse(store.Get(prepared.Owners.Current, context.WorkspaceId).Success);
        var read = store.Get(context.WorkspaceId);
        Assert.IsTrue(read.Success, read.Error);
        var original = read.Value!;
        var receipt = original.Document.AuxiliaryState.CharacterCreationFinalizationReceipts!.Single().Receipt;
        Assert.AreEqual(receipt.ContentRevision, original.ContentRevision);
        var committed = PersistedBytes925(context);

        var xml = XDocument.Parse(original.Document.Content);
        xml.Root!.SetElementValue("name", "ReceiptHistory4975 later writer");
        if (replaceAllIdentities)
        {
            var skills = xml.Root.Element("newskills")!;
            var identities = skills.Elements("skills").Elements("skill").Elements("guid")
                .Concat(skills.Elements("knoskills").Elements("skill").Elements("guid"))
                .Concat(skills.Elements("groups").Elements("group").Elements("id")).ToArray();
            Assert.IsTrue(identities.Length > 0, "The genuine V4 completion must have native identity anchors.");
            foreach (var identity in identities) identity.Value = Guid.NewGuid().ToString("D");
        }
        var replacement = original.Document with
        {
            State = original.Document.State with { Payload = xml.ToString(SaveOptions.DisableFormatting) }
        };
        int replays = 0, validations = 0;
        // A fresh public writer performs its own leased current read, then
        // validates the actual later candidate before atomic publication.
        var writer = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        using (CompletionReadbackListener5035(() => true, () => replays++, () => validations++))
        {
            var result = writer.ReplaceWorkspaceDocument(context.WorkspaceId,
                original.ContentRevision, replacement);
            Assert.AreEqual(!replaceAllIdentities, result.Success, result.Error);
        }
        Assert.AreEqual(1, validations, "The writer must independently validate its leased current read.");
        Assert.AreEqual(2, replays, "One replay belongs to the current read and one to the later candidate.");
        Assert.AreEqual(replaceAllIdentities ? 1 : 2, writes.Workspace.Flushed,
            "A mismatched current identity must be refused before writing a publication candidate.");
        if (replaceAllIdentities)
        {
            AssertPersistedBytes925(context, committed);
            return;
        }

        var later = writer.Get(context.WorkspaceId);
        Assert.IsTrue(later.Success, later.Error);
        Assert.AreEqual(original.ContentRevision + 1, later.Value!.ContentRevision);
        Assert.AreEqual(original.SavedRevision, later.Value.SavedRevision);
        Assert.AreEqual(replacement.Content, later.Value.Document.Content);
        Assert.AreEqual(original.Document.AuxiliaryStateDigest, later.Value.Document.AuxiliaryStateDigest);
        Assert.AreEqual(JsonSerializer.Serialize(receipt), JsonSerializer.Serialize(
            later.Value.Document.AuxiliaryState.CharacterCreationFinalizationReceipts!.Single().Receipt));
    }

    [TestMethod]
    public void ReceiptHistory4975_retained_source_changed_after_auxiliary_validation_hides_completed_read()
    {
        using var context = ReviewedApplyContext4637();
        AssertArchiveQueryGate4846(context.Queries, expectedStateless: true);
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var receipt = CompleteReceiptHistory4975(context, store, writes, context.Queries);
        var committed = PersistedBytes925(context);
        string recordPath = Record418(context);
        byte[] savedRunner = File.ReadAllBytes(recordPath);
        string artifactPath = Artifact418(context);
        byte[] original = File.ReadAllBytes(artifactPath);
        byte[] changed = original.ToArray();
        changed[^1] ^= 1;
        DateTime modified = File.GetLastWriteTimeUtc(artifactPath);
        int thread = Environment.CurrentManagedThreadId;
        int validations = 0, callbacks = 0, replays = 0, replaysAtTamper = -1;
        try
        {
            using var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910"
                    || source.Name == CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion.ActivitySourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity =>
                {
                    if (Environment.CurrentManagedThreadId == thread && activity.OperationName == "auxiliary-validation")
                        validations++;
                },
                ActivityStopped = activity =>
                {
                    if (Environment.CurrentManagedThreadId != thread) return;
                    if (activity.OperationName == "SelectedReplay") replays++;
                    if (activity.OperationName != "auxiliary-validation") return;
                    callbacks++;
                    replaysAtTamper = replays;
                    // Change live retained bytes only after ordinary archive validation has finished.
                    File.WriteAllBytes(artifactPath, changed);
                    File.SetLastWriteTimeUtc(artifactPath, modified);
                }
            };
            ActivitySource.AddActivityListener(listener);
            var fresh = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
            var rejected = fresh.Get(context.WorkspaceId);
            Assert.AreEqual(1, validations);
            Assert.AreEqual(1, callbacks, "Exactly one auxiliary-validation stop must change the retained artifact.");
            Assert.AreEqual(1, replaysAtTamper, "The callback must run after the completed archive replay.");
            Assert.AreEqual(1, replays, "The rejected read must not replay completion again.");
            Assert.IsFalse(rejected.Success, "A completed history proof must not authorize changed retained bytes.");
            Assert.IsNull(rejected.Value, "The completed document and its receipts must remain hidden.");
            Assert.AreEqual(original.LongLength, new FileInfo(artifactPath).Length);
            Assert.AreEqual(modified, File.GetLastWriteTimeUtc(artifactPath));
            CollectionAssert.AreEqual(changed, File.ReadAllBytes(artifactPath));
            CollectionAssert.AreEqual(savedRunner, File.ReadAllBytes(recordPath));
        }
        finally
        {
            File.WriteAllBytes(artifactPath, original);
            File.SetLastWriteTimeUtc(artifactPath, modified);
        }

        var restored = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries)
            .Get(context.WorkspaceId);
        Assert.IsTrue(restored.Success, restored.Error);
        Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(
            restored.Value!, out _, out long revision));
        Assert.AreEqual(receipt.PreviousContentRevision, revision);
        Assert.AreEqual(1, writes.Workspace.Flushed);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    public void ReceiptHistory4975_equal_copy_sharing_mutated_archive_data_cannot_reuse_history()
    {
        using var context = ReviewedApplyContext4637();
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        CompleteReceiptHistory4975(context, store, writes, context.Queries);
        var committed = PersistedBytes925(context);
        var read = store.Get(context.WorkspaceId);
        Assert.IsTrue(read.Success, read.Error);
        var observed = read.Value!;
        var proof = observed.CreationReceiptHistory3659;
        Assert.IsNotNull(proof);
        var equal = observed with { };
        Assert.AreNotSame(observed, equal);
        Assert.AreEqual(observed, equal);
        Assert.IsNull(equal.CreationReceiptHistory3659);
        Assert.IsFalse(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(equal, out _, out _));
        Assert.ThrowsExactly<InvalidDataException>(() => equal.WithValidatedCreationReceiptHistory(null));

        // Both records still compare equal after a shared, mutable history graph
        // changes. Record equality cannot stand in for the validated content.
        const string marker = "receipt_history4975";
        observed.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.State.ExtensionData =
            new Dictionary<string, JsonElement> { [marker] = JsonSerializer.SerializeToElement("changed") };
        Assert.AreEqual(observed, equal);
        Assert.IsFalse(proof.TryRead(observed, out _, out _));
        Assert.IsFalse(proof.TryRead(equal, out _, out _));
        Assert.IsFalse(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(observed, out _, out _));
        Assert.ThrowsExactly<InvalidDataException>(() => observed.WithValidatedCreationReceiptHistory(null));

        var fresh = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries)
            .Get(context.WorkspaceId);
        Assert.IsTrue(fresh.Success, fresh.Error);
        Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(
            fresh.Value!, out var history, out _));
        Assert.IsFalse(history.ExtensionData?.ContainsKey(marker) == true);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    [DataRow("content")]
    [DataRow("campaign-owner")]
    [DataRow("local-history")]
    public void ReceiptHistory4975_replaced_content_owner_or_history_cannot_inherit_receipt_proof(string change)
    {
        using var context = ReviewedApplyContext4637();
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        CompleteReceiptHistory4975(context, store, writes, context.Queries);
        var read = store.Get(context.WorkspaceId);
        Assert.IsTrue(read.Success, read.Error);
        var observed = read.Value!;
        var proof = observed.CreationReceiptHistory3659;
        Assert.IsNotNull(proof);
        var replacement = observed with { };
        Assert.AreEqual(observed, replacement);

        if (change == "content")
        {
            var xml = XDocument.Parse(observed.Document.Content);
            var name = xml.Root!.Element("name");
            Assert.IsNotNull(name);
            name.Value += " receipt-history4975";
            replacement = replacement with { Document = observed.Document with
                { State = observed.Document.State with { Payload = xml.ToString(SaveOptions.DisableFormatting) } } };
        }
        else if (change == "campaign-owner")
        {
            var auxiliary = observed.Document.AuxiliaryState;
            var archive = auxiliary.CharacterCreationFinalizationArchive!;
            var authority = archive.CompletionAuthority!;
            var campaign = authority.Proposal.CampaignAuthority;
            Assert.IsNotNull(campaign);
            var changedCampaign = campaign with
            {
                RetainedIdentity = campaign.RetainedIdentity with { OwnerId = "receipt-history4975-other-owner" }
            };
            replacement = replacement with { Document = observed.Document with
            {
                State = observed.Document.State with { AuxiliaryState = auxiliary with
                {
                    CharacterCreationFinalizationArchive = archive with { CompletionAuthority = authority with
                        { Proposal = authority.Proposal with { CampaignAuthority = changedCampaign } } }
                } }
            } };
        }
        else
        {
            Assert.AreEqual("local-history", change);
            Assert.IsNotNull(observed.LocalHistory);
            replacement = replacement with
                { LocalHistory = observed.LocalHistory with { IncarnationId = Guid.NewGuid().ToString("N") } };
        }

        Assert.AreNotEqual(JsonSerializer.Serialize(observed), JsonSerializer.Serialize(replacement));
        Assert.IsNull(replacement.CreationReceiptHistory3659);
        Assert.IsFalse(proof.TryRead(replacement, out _, out _));
        Assert.IsFalse(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(replacement, out _, out _));
        Assert.ThrowsExactly<InvalidDataException>(() => replacement.WithValidatedCreationReceiptHistory(null));
        Assert.IsTrue(proof.TryRead(observed, out _, out _), "A detached replacement must leave the original proof usable.");
    }

    [TestMethod]
    public void ReceiptHistory4975_mutable_parser_changed_answers_do_not_reuse_prior_read_history()
    {
        using var context = ReviewedApplyContext4637();
        var files = new MutableCharacterFileService4846();
        var queries = new XmlCharacterFileQueries(files);
        AssertArchiveQueryGate4846(queries, expectedStateless: false);
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries, writes);
        CompleteReceiptHistory4975(context, store, writes, queries);
        var committed = PersistedBytes925(context);
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries);
        var original = cold.Get(context.WorkspaceId);
        Assert.IsTrue(original.Success, original.Error);
        Assert.IsNotNull(original.Value!.CreationReceiptHistory3659);

        files.ReportCreated = true;
        try
        {
            foreach (var reader in new[] { cold, FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries) })
            {
                var rejected = reader.Get(context.WorkspaceId);
                Assert.IsFalse(rejected.Success, "An unchanged query wrapper must observe changed archived-original answers.");
                Assert.IsNull(rejected.Value, "An unvalidated archive and its receipts must remain hidden.");
            }
            Assert.IsTrue(files.ChangedSummaryReads > 0);
        }
        finally { files.ReportCreated = false; }
        var restored = cold.Get(context.WorkspaceId);
        Assert.IsTrue(restored.Success, restored.Error);
        Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(restored.Value!, out _, out _));
        Assert.AreEqual(1, writes.Workspace.Flushed);
        AssertPersistedBytes925(context, committed);
    }

    private static CharacterCreationFinalizationReceipt CompleteReceiptHistory4975(ReadyContext context,
        FileWorkspaceStore store, ArchiveWrites4807 writes, ICharacterFileQueries queries)
    {
        var prepared = PrepareMutableQueries4846(context, store, writes.Workspace, queries);
        _ = VerifiedArchive4807_Calculation(prepared);
        var receipt = Success425(prepared.Service.ApplyReviewedWithCampaign(prepared.Owners.Capture(),
            prepared.Review, prepared.Command,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority, CharacterCreationCampaignPhase.Apply)));
        Assert.IsTrue(receipt.CharacterCreated);
        Assert.AreEqual(prepared.Original.ContentRevision + 1, receipt.ContentRevision);
        writes.AssertSingleSaveAttempt(prepared);
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        return receipt;
    }
}
