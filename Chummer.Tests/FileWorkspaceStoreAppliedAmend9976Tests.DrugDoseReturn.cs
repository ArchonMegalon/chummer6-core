using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    [TestMethod]
    public void DrugDose_active_return_archive_preserves_frozen_rules_condition_and_ruling()
        => AssertDrugDoseReturn(acknowledgeBaseline: true);

    [TestMethod]
    public void DrugDose_active_return_rejects_an_unlinked_baseline()
        => AssertDrugDoseReturn(acknowledgeBaseline: false);

    private void AssertDrugDoseReturn(bool acknowledgeBaseline)
    {
        // This is the shared Core archive/consumer crossing, with a synthetic
        // account and one test-owned origin. It does not enroll installations,
        // authenticate HTTP, or stand in for native Windows/Android acceptance.
        var owner = new OwnerScope("install-account-v1:" + new string('a', 64));
        using var f = new SavedRunner(false, authenticatedHistory: true, owner: owner,
            createImport: sources => {
                var root = XElement.Parse(SocialDoseImport(sources));
                root.SetElementValue("physicalcmfilled", 6);
                root.SetElementValue("stuncmfilled", 1);
                return root.ToString(SaveOptions.DisableFormatting);
            });
        var stamp = f.Owners.Capture();
        var original = f.Export();
        f.StageAmend();
        using (var amend = f.Service.ReviewAuthoredUpdate(stamp, original.Binding, f.Resolver()))
        {
            Assert.IsNotNull(amend.UpdatePreview);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, f.Service.Confirm(amend, true).Outcome);
        }
        Assert.AreEqual(80m, f.Quote(), "Use the authored amended environment, not the stock catalog.");
        var baseline = f.Export();
        byte[] baselineBytes = baseline.ExportPrivateBytes();
        var baselineDecoded = WorkspacePrivateRuleSourceClosure.DecodeForRestore(
            baselineBytes, baseline.Binding, f.Queries, default);

        // The synthetic transport selects the actual baseline closure. Its token
        // identifies test bytes; this does not assert an online server acknowledgement.
        var baselinePointer = WorkspaceRoamingRuleEnvironmentSnapshot.From(baseline.ExportContinuation(),
            new(WorkspaceRuleEnvironmentTransfer.SchemaV1, baseline.Binding, baselineBytes.Length));
        var baselineSelection = new WorkspaceRoamingRuleEnvironmentSelection(baselinePointer, 1,
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(baselineBytes)));
        // Keep the consumer at the common baseline while the other store plays.
        // Adoption and its acknowledgement use ordinary durable store APIs.
        string consumerState = Path.Combine(f.State, "dose-return-consumer");
        FileWorkspaceStore OpenConsumer() => FileWorkspaceStore.CreateWithRetainedRuleSources(
            consumerState, f.Queries, new FileWorkspaceStore.OriginTrustDomain(f.Trust));
        var consumer = OpenConsumer();
        var receiver = new WorkspaceRoamingRuleEnvironmentBridge(consumer, f.Owners, f.Resolver(), f.Queries);
        using (var initial = receiver.Review(stamp, baselineSelection, baselineBytes))
        {
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, initial.Result.Outcome,
                string.Join(",", initial.Result.Blockers ?? []));
            Assert.IsNull(consumer.ReadRoamingConnection(f.Owners, stamp, f.Id));
            if (acknowledgeBaseline)
            {
                Assert.IsNotNull(initial.AdmissionDigest);
                Assert.IsTrue(consumer.SaveRoamingConnection(f.Owners, stamp, f.Id, 0,
                    new(1, stamp, Adoption: new(initial.OperationId, initial.AdmissionDigest, baselineSelection))));
            }
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied,
                receiver.Confirm(stamp, initial, baselineSelection, true).Outcome);
            if (acknowledgeBaseline)
            {
                // A fresh durable export must equal the selected baseline before
                // retiring the actual adoption operation and recording a common base.
                using var adopted = receiver.Export(stamp, f.Id);
                Assert.AreEqual(baselinePointer, adopted.Snapshot);
                CollectionAssert.AreEqual(baselineBytes, adopted.Bytes);
                var pending = consumer.ReadRoamingConnection(f.Owners, stamp, f.Id)!;
                Assert.AreEqual(initial.OperationId, pending.Adoption!.OperationId);
                Assert.AreEqual(initial.AdmissionDigest, pending.Adoption.AdmissionDigest);
                Assert.AreEqual(baselineSelection, pending.Adoption.Selection);
                Assert.IsTrue(consumer.SaveRoamingConnection(f.Owners, stamp, f.Id, pending.Version,
                    new(pending.Version + 1, stamp, baselineSelection, adopted.Continuation.SnapshotDigest)));
            }
        }
        consumer = OpenConsumer();
        receiver = new WorkspaceRoamingRuleEnvironmentBridge(consumer, f.Owners, f.Resolver(), f.Queries);
        var linked = consumer.ReadRoamingConnection(f.Owners, stamp, f.Id);
        if (acknowledgeBaseline)
        {
            Assert.IsNotNull(linked);
            Assert.AreEqual(baselineSelection, linked.CommonBase);
            Assert.AreEqual(baselinePointer.WorkspaceContinuationDigest, linked.LocalBaseDigest);
            Assert.IsNull(linked.Publication);
            Assert.IsNull(linked.Adoption);
            Assert.IsNull(linked.Capture);
        }
        else Assert.IsNull(linked);
        var second = consumer.CreateWorkspaceDocument(owner, new WorkspaceDocument(CreatePriorityImport10101(f.Sources), "sr5"));
        Assert.IsTrue(second.Success, second.Error);
        var secondId = second.Entry!.Value.Id;
        Assert.AreNotEqual(f.Id, secondId);
        Assert.IsTrue(consumer.SaveCheckpoint(owner, secondId, second.Entry.Value.ContentRevision).Success);
        using (var captured = receiver.Export(stamp, secondId))
        using (var pinned = receiver.ReviewLocalCapture(stamp, captured))
        {
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, pinned.Result.Outcome);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, receiver.ConfirmLocalCapture(pinned).Outcome);
        }
        using var secondBefore = receiver.Export(stamp, secondId);

        ActivateSocialDose(f); // Real recipe, confirmed campaign ruling and saved time 109.
        var active = f.ReadCurrent();
        Assert.AreEqual(baselineDecoded.Snapshot.Workspace.ContentRevision + 2, active.ContentRevision);
        Assert.AreEqual(active.ContentRevision, active.SavedRevision);
        Assert.AreEqual(0m, TableDoseStock(active));
        var expectedState = WorkspaceDrugDoseLifecycle.Read(active, owner)!;
        Assert.AreEqual(owner.NormalizedValue, expectedState.OwnerId);
        Assert.AreEqual(f.Id, expectedState.WorkspaceId);
        Assert.AreEqual(new WorkspaceDrugDoseTime("dose-table-test-campaign", 109), expectedState.Time);
        Assert.AreEqual(new WorkspaceDrugDoseTableRuling(60, "Injection", "TEST GM duration only", true, true),
            expectedState.Instances.Single().Plan.TableEvidence!.Ruling);
        Assert.AreEqual(WorkspaceDrugDoseAftermath.PendingTableResolution, expectedState.Instances.Single().Plan.Aftermath);

        // The phone's producer and the shared consumer use the real frozen-rule
        // bridge. JSON below exercises the roaming pointer wire, not a substitute
        // character DTO. The private archive carries all character/auxiliary data.
        var producer = new WorkspaceRoamingRuleEnvironmentBridge(f.Store, f.Owners, f.Resolver(), f.Queries);
        using var returned = producer.Export(stamp, f.Id);
        var wireOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var pointer = JsonSerializer.Deserialize<WorkspaceRoamingRuleEnvironmentSnapshot>(
            JsonSerializer.SerializeToUtf8Bytes(returned.Snapshot, wireOptions), wireOptions)!;
        Assert.AreEqual("", pointer.Payload);
        Assert.IsTrue(pointer.Matches(owner.NormalizedValue, returned.Continuation));
        var selection = new WorkspaceRoamingRuleEnvironmentSelection(pointer, 2, new string('a', 64));
        var closure = WorkspacePrivateRuleSourceClosure.Import(returned.Bytes, pointer.RuleEnvironment.Binding,
            WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, f.Queries);
        CheckTransport(closure); // Incremental transport verifier and its persisted JSON checkpoint.
        var decoded = WorkspacePrivateRuleSourceClosure.DecodeForRestore(
            returned.Bytes, pointer.RuleEnvironment.Binding, f.Queries, default);
        // Current character/revision/capture identities legitimately change on
        // play. The ordered rules, settings and original captures must not.
        static string FrozenRules(WorkspaceCurrentRuleEnvironmentBinding environment) => JsonSerializer.Serialize(new {
            environment.EffectivePolicyDigest, environment.ChosenRuleProfileId,
            environment.CompatibilityProfile, environment.CompatibilityDefinitionFingerprint,
            environment.ResolverSemantics, environment.ExecutionProfile, environment.ExecutionProfileFingerprint,
            environment.SourceOrder, environment.RequiredPackageSetDigest, environment.RequiredRulePacks,
            environment.RequiredAssets, environment.OrderedCustomSources, environment.RetainedSettingsFile
        });
        Assert.AreEqual(FrozenRules(baselineDecoded.CurrentEnvironment!), FrozenRules(decoded.CurrentEnvironment!));
        foreach (var (digest, capture) in baselineDecoded.Captures)
            CollectionAssert.AreEqual(capture.ExportPrivateInputs(), decoded.Captures[digest].ExportPrivateInputs());
        var history = decoded.AuthenticatedHistory!;
        var lastTransition = history.Transitions[^1];
        var after = lastTransition.Observation.After;
        Assert.AreEqual(after.AuxiliaryJson, JsonSerializer.Serialize(decoded.Snapshot.Workspace.Document.AuxiliaryState));
        const string ruling = "TEST GM duration only";
        StringAssert.Contains(after.AuxiliaryJson, ruling);
        var changedAfter = after with { AuxiliaryJson = after.AuxiliaryJson.Replace(ruling, "another ruling", StringComparison.Ordinal) };
        var changedTransition = lastTransition with { Observation = lastTransition.Observation with { After = changedAfter } };
        var changedHistory = new WorkspaceAuthenticatedHistory([.. history.Transitions[..^1], changedTransition]);
        Assert.ThrowsExactly<InvalidOperationException>(() => WorkspacePrivateRuleSourceClosure.Create(
            decoded.Snapshot, decoded.Captures.Values.Select(c => c.ExportPrivateInputs()).ToArray(), decoded.Campaigns,
            WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, default, decoded.CurrentEnvironment, changedHistory));
        var oldHistory = baselineDecoded.AuthenticatedHistory!.Transitions;
        CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(oldHistory),
            JsonSerializer.SerializeToUtf8Bytes(decoded.AuthenticatedHistory!.Transitions[..oldHistory.Length]));
        Assert.IsTrue(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(active.Document),
            JsonSerializer.SerializeToElement(decoded.Snapshot.Workspace.Document)), "Character document fields changed in the return.");

        using var wrong = new RequestOwnerContextAccessor(new OwnerScope("install-account-v1:" + new string('b', 64)));
        Assert.ThrowsExactly<InvalidDataException>(() => receiver.Review(wrong.Capture(), selection, returned.Bytes));
        if (!acknowledgeBaseline)
        {
            using var unlinked = receiver.Review(stamp, selection, returned.Bytes);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Conflict, unlinked.Result.Outcome);
            CollectionAssert.Contains((unlinked.Result.Blockers ?? []).ToArray(), "private-closure-common-base-unproven");
            using var unchanged = receiver.Export(stamp, f.Id);
            CollectionAssert.AreEqual(baselineBytes, unchanged.Bytes);
            return;
        }
        using (var stale = receiver.Review(stamp, selection, returned.Bytes))
        {
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, stale.Result.Outcome,
                string.Join(",", stale.Result.Blockers ?? []));
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Conflict,
                receiver.Confirm(stamp, stale, selection with { ServerToken = new string('b', 64) }, true).Outcome);
        }
        using (var unchanged = receiver.Export(stamp, f.Id))
            CollectionAssert.AreEqual(baselineBytes, unchanged.Bytes);
        using (var reviewed = receiver.Review(stamp, selection, returned.Bytes))
        {
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, reviewed.Result.Outcome,
                string.Join(",", reviewed.Result.Blockers ?? []));
            var applied = receiver.Confirm(stamp, reviewed, selection, true);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, applied.Outcome,
                string.Join(",", applied.Blockers ?? []));
        }

        // New owner accessor, store and resolver objects reopen only persisted
        // consumer state. This is object restart, not an operating-system restart.
        using var reopenedOwners = new RequestOwnerContextAccessor(owner);
        var reopenedStamp = reopenedOwners.Capture();
        var reopened = OpenConsumer();
        var saved = reopened.WithCurrentRuleEnvironment(reopenedOwners, reopenedStamp, f.Id, (current, _) => current);
        Assert.AreEqual(active.ContentRevision, saved.ContentRevision);
        Assert.AreEqual(active.SavedRevision, saved.SavedRevision);
        Assert.IsTrue(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(active.Document),
            JsonSerializer.SerializeToElement(saved.Document)), "Character document fields changed in the return.");
        Assert.AreEqual(JsonSerializer.Serialize(expectedState), JsonSerializer.Serialize(WorkspaceDrugDoseLifecycle.Read(saved, owner)));
        Assert.AreEqual(WorkspaceDrugDosePhase.Active, WorkspaceDrugDoseLifecycle.Project(saved, owner).Single().Phase);
        Assert.AreEqual(0m, TableDoseStock(saved));
        var sources = f.Resolver();
        var playResolver = new WorkspaceSessionPlayAuthorityResolver(null!, new DosePlayRuntime(), new DosePlayProfiles(),
            sources, new WorkspaceSessionPlaySource(reopened, sources));
        Assert.IsTrue(reopenedOwners.TryAcquire(reopenedStamp, out var lease));
        SessionPlayAuthority play;
        using (lease) play = playResolver.ResolveWithOwnerLease(reopenedOwners, reopenedStamp, lease!, f.Id.Value);
        Assert.IsNull(play.Derived.UnavailableReason, play.Derived.UnavailableReason);
        var replay = SessionPlayReducer.Replay(new SessionPlayOrigin("dose-return", play, DateTimeOffset.UnixEpoch), [], "reopen");
        Assert.AreEqual(6, replay.Trackers.Single(t => t.Definition.TrackerId == "physical").CurrentValue);
        Assert.AreEqual(1, replay.Trackers.Single(t => t.Definition.TrackerId == "stun").CurrentValue);
        Assert.AreEqual(-2, replay.Play!.Derived.Condition!.WoundModifier);
        Assert.AreEqual(2, replay.Play.Derived.Skills.Single(s => s.Name == "Con").DicePool);
        Assert.AreEqual(4, replay.Play.Derived.Skills.Single(s => s.Name == "Negotiation").DicePool);
        Assert.AreEqual(4, replay.Play.Derived.SocialLimit);
        var reopenedBridge = new WorkspaceRoamingRuleEnvironmentBridge(reopened, reopenedOwners, sources, f.Queries);
        using var reexport = reopenedBridge.Export(reopenedStamp, f.Id);
        CollectionAssert.AreEqual(returned.Bytes, reexport.Bytes);
        using var secondAfter = reopenedBridge.Export(reopenedStamp, secondId);
        CollectionAssert.AreEqual(secondBefore.Bytes, secondAfter.Bytes);
    }
}
