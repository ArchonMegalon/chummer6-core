using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Owners;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    [TestMethod]
    public async Task First_account_wizard_edit_observes_unsigned_amended_current_state()
    {
        // The host supplies an already authorized account. This Core authority
        // does not authenticate it; the managed Android integration also invokes
        // this body with its actual credential writer and owner adapter.
        var owner = new OwnerScope("install-account-v1:" + new string('a', 64));
        using var owners = new RequestOwnerContextAccessor(owner);
        using var restarted = new RequestOwnerContextAccessor(owner);
        using var wrong = new RequestOwnerContextAccessor(new("install-account-v1:" + new string('b', 64)));
        await AssertFirstAccountHistory(owners, restarted, wrong);
    }

    internal async Task AssertFirstAccountHistory(IOwnerContextLeaseAccessor owners,
        IOwnerContextLeaseAccessor restarted, IOwnerContextLeaseAccessor wrong)
    {
        using var f = new SavedRunner(false);
        var stamp = owners.Capture();
        Assert.IsFalse(stamp.Owner.IsLocalSingleUser);
        Assert.IsTrue(stamp.Owner.NormalizedValue.StartsWith("install-account-v1:", StringComparison.Ordinal));
        using var issuer = new FirstHistoryIssuer(stamp.Owner.NormalizedValue);
        string state = Path.Combine(f.State, "account-first");
        var trust = issuer.Trust(Path.Combine(f.Trust, "account-first"));
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(state, f.Queries, trust);
        await WorkspaceOriginEnrollmentClient.EnrollAsync(trust, owners, stamp, "first-install", Guid.NewGuid(), issuer);
        var created = store.CreateWorkspaceDocument(stamp.Owner,
            new WorkspaceDocument(CreatePriorityImport10101(f.Sources), "sr5"));
        Assert.IsTrue(created.Success, created.Error);
        var id = created.Entry!.Value.Id;
        Assert.IsTrue(store.SaveCheckpoint(stamp.Owner, id, created.Entry.Value.ContentRevision).Success);
        var bridge = new WorkspaceRoamingRuleEnvironmentBridge(store, owners, f.Resolver(), f.Queries);
        using (var export = bridge.Export(stamp, id))
        using (var review = bridge.ReviewLocalCapture(stamp, export))
        {
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, bridge.ConfirmLocalCapture(review).Outcome);
        }
        var initial = Export(store);
        f.StageAmend();
        var service = new WorkspacePrivateRuleSourceClosureRestoreService(store, owners, f.Queries);
        using (var review = service.ReviewAuthoredUpdate(stamp, initial.Binding, f.Resolver()))
        {
            Assert.IsNotNull(review.UpdatePreview);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, service.Confirm(review, true).Outcome);
        }
        var baseline = Export(store);
        byte[] baselineBytes = baseline.ExportPrivateBytes();
        var before = Decode(baseline);
        Assert.IsNull(before.AuthenticatedHistory, "Capturing/amending an unsigned import must not invent history.");
        Assert.AreEqual(2, before.Captures.Count);
        Assert.AreEqual(2L, before.Snapshot.Workspace.ContentRevision);
        Assert.AreEqual(80m, Quote(store));
        Console.WriteLine("CHECK unsigned amended baseline: two retained captures, revision 2, price 80");
        var savedBefore = store.WithCurrentRuleEnvironment(owners, stamp, id, (saved, _) => saved);

        var request = new WorkspaceWizardRequest(id, 2, Guid.NewGuid(), new WorkspaceAliasEdit("First observed account edit"));
        WorkspaceWizardCommand command;
        WorkspaceWizardReceipt receipt;
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var preview = store.PreviewWizardMutation(owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            command = preview.Command!;
            var result = store.CommitWizardMutation(owners, stamp, lease!, command);
            Assert.AreEqual(WorkspaceWizardOutcome.Applied, result.Outcome, result.Error);
            receipt = result.Receipt!;
        }
        var returned = Export(store);
        var after = Decode(returned);
        var savedAfter = store.WithCurrentRuleEnvironment(owners, stamp, id, (saved, _) => saved);
        AssertAliasChange10141(savedBefore, savedAfter, "First observed account edit", receipt);
        Assert.AreEqual(stamp.Owner.NormalizedValue, receipt.OwnerId);
        Assert.AreEqual(request.OperationId, receipt.OperationId);
        Assert.AreEqual(3L, receipt.CommittedRevision);
        var transition = after.AuthenticatedHistory!.Transitions.Single();
        var observation = transition.Observation;
        Assert.IsTrue(trust.Verify(stamp.Owner, transition));
        Assert.AreEqual("", observation.PreviousDigest);
        Assert.AreEqual(2L, observation.BeforeRevision);
        Assert.AreEqual(3L, observation.AfterRevision);
        Assert.AreEqual(2L, observation.BeforeSavedRevision);
        Assert.AreEqual(3L, observation.AfterSavedRevision);
        Assert.AreEqual(before.CurrentEnvironment!.CaptureDigest, observation.BeforeCaptureDigest);
        Assert.AreEqual(after.CurrentEnvironment!.CaptureDigest, observation.AfterCaptureDigest);
        Assert.AreEqual(CharacterCareerMartialAcquisitionTransaction.SourceDigest(before.Snapshot.Workspace.Document), observation.Before.SourceDigest);
        Assert.AreEqual(CharacterCareerMartialAcquisitionTransaction.SourceDigest(after.Snapshot.Workspace.Document), observation.After.SourceDigest);
        Assert.AreEqual(JsonSerializer.Serialize(before.Snapshot.Workspace.Document.AuxiliaryState), observation.Before.AuxiliaryJson);
        Assert.AreEqual(JsonSerializer.Serialize(after.Snapshot.Workspace.Document.AuxiliaryState), observation.After.AuxiliaryJson);
        Assert.AreEqual(3, after.Captures.Count);
        foreach (var (digest, capture) in before.Captures)
            CollectionAssert.AreEqual(capture.ExportPrivateInputs(), after.Captures[digest].ExportPrivateInputs());
        CollectionAssert.AreEqual(baselineBytes, baseline.ExportPrivateBytes());
        Assert.AreEqual(80m, Quote(store));
        Console.WriteLine("CHECK first signed observation and byte-exact capture preservation");

        // Fresh account adapter/store objects recover the original receipt; even a
        // duplicate commit cannot mint another signature or revise the checkpoint.
        var reopened = FileWorkspaceStore.CreateWithRetainedRuleSources(state, f.Queries,
            issuer.Trust(Path.Combine(f.Trust, "account-first")));
        var restartedStamp = restarted.Capture();
        Assert.AreEqual(stamp.Owner, restartedStamp.Owner);
        Assert.AreNotEqual(stamp, restartedStamp);
        Assert.IsTrue(restarted.TryAcquire(restartedStamp, out var reopenedLease));
        using (reopenedLease)
        {
            Assert.AreEqual(receipt, reopened.LookupWizardMutation(restarted, restartedStamp, reopenedLease!, request).Receipt);
            Assert.AreEqual(receipt, reopened.CommitWizardMutation(restarted, restartedStamp, reopenedLease!, command).Receipt);
        }
        CollectionAssert.AreEqual(returned.ExportPrivateBytes(), Export(reopened).ExportPrivateBytes());

        var wrongStamp = wrong.Capture();
        Assert.IsTrue(wrong.TryAcquire(wrongStamp, out var wrongLease));
        using (wrongLease)
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected,
                store.CommitWizardMutation(wrong, wrongStamp, wrongLease!, command).Outcome);
        Assert.IsFalse(trust.Verify(wrongStamp.Owner, transition));
        CollectionAssert.AreEqual(returned.ExportPrivateBytes(), Export(store).ExportPrivateBytes());
        Console.WriteLine("CHECK fresh owner/store reopen, duplicate operation and wrong owner");
        string? evidence = Environment.GetEnvironmentVariable("CHUMMER_FIRST_HISTORY_EVIDENCE_DIRECTORY");
        if (evidence is not null)
        {
            Directory.CreateDirectory(evidence);
            File.WriteAllBytes(Path.Combine(evidence, "unsigned-baseline.closure"), baselineBytes);
            File.WriteAllBytes(Path.Combine(evidence, "first-return.closure"), returned.ExportPrivateBytes());
            File.WriteAllText(Path.Combine(evidence, "observation.json"), JsonSerializer.Serialize(new {
                observation, transition.Signature, receipt, request,
                publicOrigin = trust.ExportOwnerOrigin(owners, stamp),
                baselineHistoryAbsent = before.AuthenticatedHistory is null,
                beforeCaptures = before.Captures.Keys, afterCaptures = after.Captures.Keys
            }));
        }
        // Full closed-source evaluations leave large short-lived graphs. This
        // fixture deliberately changes installation here; collect those graphs
        // before evaluating another installation under the bounded test heap.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);

        // A separate installation has neither a verifier nor incoming authority
        // until the existing issuer/possession and exact-history refresh succeed.
        var remoteTrust = issuer.Trust(Path.Combine(f.Trust, "fresh-verifier"));
        var remote = FileWorkspaceStore.CreateWithRetainedRuleSources(Path.Combine(f.State, "fresh-verifier"), f.Queries, remoteTrust);
        var remoteService = new WorkspacePrivateRuleSourceClosureRestoreService(remote, owners, f.Queries);
        using (var rejected = remoteService.Review(stamp, returned.ExportPrivateBytes(), returned.Binding))
            Assert.AreNotEqual(WorkspaceContinuationRestoreOutcome.Applied, remoteService.Confirm(rejected, true).Outcome);
        await WorkspaceOriginEnrollmentClient.EnrollAsync(remoteTrust, owners, stamp, "fresh-verifier", Guid.NewGuid(), issuer);
        await WorkspaceOriginEnrollmentClient.RefreshAsync(remoteTrust, owners, stamp, "fresh-verifier", Guid.NewGuid(),
            WorkspaceOriginProtocol.HistoryDigest(after.AuthenticatedHistory), issuer);
        using (var review = remoteService.Review(stamp, returned.ExportPrivateBytes(), returned.Binding))
        {
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome, string.Join(",", review.Result.Blockers ?? []));
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, remoteService.Confirm(review, true).Outcome);
        }
        Assert.IsTrue(remoteTrust.Verify(stamp.Owner, transition));
        CollectionAssert.AreEqual(returned.ExportPrivateBytes(), Export(remote).ExportPrivateBytes());
        Console.WriteLine("CHECK fresh foreign import after verified issuer admission");

        // Recompute the carrier binding after tampering: rejection must depend on
        // authenticated observation, not merely the archive's transport digest.
        var alterations = new[] {
            transition with { Signature = Convert.ToBase64String(new byte[64]) },
            transition with { Observation = observation with { OwnerId = wrongStamp.Owner.NormalizedValue } },
            transition with { Observation = observation with { BeforeCaptureDigest = observation.AfterCaptureDigest } },
            transition with { Observation = observation with { AfterCaptureDigest = observation.BeforeCaptureDigest } },
            transition with { Observation = observation with { Before = observation.After } },
            transition with { Observation = observation with { After = observation.Before } } };
        foreach (var altered in alterations)
            Assert.IsFalse(remoteTrust.Verify(stamp.Owner, altered));
        // One full public restore proves that the signature verifier is an
        // enforced admission gate; the other witness mutations above exercise
        // that same authority directly without six repeated rule evaluations.
        {
            var altered = alterations[0];
            var corrupted = WorkspacePrivateRuleSourceClosure.Create(after.Snapshot,
                after.Captures.Values.Select(c => c.ExportPrivateInputs()).ToArray(), after.Campaigns,
                WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, default, after.CurrentEnvironment, new([altered]));
            var isolated = FileWorkspaceStore.CreateWithRetainedRuleSources(Path.Combine(f.State, "tamper-" + Guid.NewGuid().ToString("N")), f.Queries, remoteTrust);
            var restore = new WorkspacePrivateRuleSourceClosureRestoreService(isolated, owners, f.Queries);
            using var refused = restore.Review(stamp, corrupted.ExportPrivateBytes(), corrupted.Binding);
            Assert.AreNotEqual(WorkspaceContinuationRestoreOutcome.Applied, restore.Confirm(refused, true).Outcome);
            Assert.IsFalse(isolated.Get(stamp.Owner, id).Success);
        }
        Console.WriteLine("CHECK signature/owner/source/result tampering rejected");
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);

        // Start from the exact unsigned baseline in fresh private custody and
        // simulate a lost response after atomic replacement on its first edit.
        string lostState = Path.Combine(f.State, "lost-first-response");
        var lost = FileWorkspaceStore.CreateWithRetainedRuleSources(lostState, f.Queries, trust);
        var restoreLost = new WorkspacePrivateRuleSourceClosureRestoreService(lost, owners, f.Queries);
        using (var review = restoreLost.Review(stamp, baselineBytes, baseline.Binding))
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, restoreLost.Confirm(review, true).Outcome);
        Assert.IsNull(Decode(Export(lost)).AuthenticatedHistory);
        var fault = new FirstHistoryLostResponse();
        var constructor = typeof(FileWorkspaceStore).GetConstructor(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            null, [typeof(string), typeof(IFileWorkspaceStoreFaultInjector), typeof(Chummer.Application.Characters.ICharacterFileQueries), typeof(FileWorkspaceStore.OriginTrustDomain)], null)!;
        lost = (FileWorkspaceStore)constructor.Invoke([lostState, fault, f.Queries, trust]);
        var lostRequest = request with { OperationId = Guid.NewGuid(), Action = new WorkspaceAliasEdit("Lost first response") };
        Assert.IsTrue(owners.TryAcquire(stamp, out var lostLease));
        using (lostLease)
        {
            var preview = lost.PreviewWizardMutation(owners, stamp, lostLease!, lostRequest);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            var result = lost.CommitWizardMutation(owners, stamp, lostLease!, preview.Command!);
            Assert.IsTrue(result.Applied, result.Error);
            Assert.IsTrue(fault.Fired);
            Assert.AreEqual(result.Receipt, lost.LookupWizardMutation(owners, stamp, lostLease!, lostRequest).Receipt);
            Assert.AreEqual(result.Receipt, lost.CommitWizardMutation(owners, stamp, lostLease!, preview.Command!).Receipt);
        }
        var lostReturn = Decode(Export(lost));
        Assert.AreEqual(3L, lostReturn.Snapshot.Workspace.ContentRevision);
        Assert.AreEqual(1, lostReturn.AuthenticatedHistory!.Transitions.Length);
        Assert.IsTrue(trust.Verify(stamp.Owner, lostReturn.AuthenticatedHistory.Transitions.Single()));
        CollectionAssert.AreEqual(baselineBytes, baseline.ExportPrivateBytes());
        if (evidence is not null)
            File.WriteAllText(Path.Combine(evidence, "verified.json"), JsonSerializer.Serialize(new {
                firstTransition = true, foreignImport = true, tamperingRejected = true,
                wrongOwnerRejected = true, duplicateRecovered = true, lostResponseRecovered = true,
                alteredWitnesses = alterations.Length, fullTamperedImports = 1,
                price = 80, baselineRevision = 2, returnedRevision = 3
            }));
        Console.WriteLine("PASS first account 2->3 observation, issuer possession, fresh foreign import, source/result/owner/signature negatives, reopen, duplicate and lost response");

        WorkspacePrivateRuleSourceClosure Export(FileWorkspaceStore s) => s.ExportCurrentRuleEnvironmentClosure(owners, owners.Capture(), id,
            WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, f.Resolver(), Chummer5aLegacyImportCompatibility.ProfileV2);
        WorkspacePrivateRuleSourceClosure.Decoded Decode(WorkspacePrivateRuleSourceClosure c)
            => WorkspacePrivateRuleSourceClosure.DecodeForRestore(c.ExportPrivateBytes(), c.Binding, f.Queries, default);
        decimal Quote(FileWorkspaceStore s) => s.WithCurrentRuleEnvironment(owners, owners.Capture(), id, (saved, resolver) =>
        {
            var gear = Guid.Parse("22222222-2222-2222-2222-222222222222");
            Assert.IsTrue(CharacterCareerGearPurchaseTransaction.TryRead(stamp.Owner, saved, gear, resolver,
                CharacterCareerGearPurchaseTransaction.Hash("amend9976-store-fixture"), out var snapshot, out var error), error);
            var r = new Chummer.Contracts.Characters.CharacterCareerGearPurchaseRequest(id, Guid.NewGuid(), gear, 0, 1m,
                new DateTime(2026, 11, 23, 12, 0, 0, DateTimeKind.Unspecified));
            Assert.IsTrue(CharacterCareerGearPurchaseTransaction.TryPreview(snapshot!, r, out var preview, out error), error);
            return preview!.Quote.TotalCost;
        });
    }

    private sealed class FirstHistoryLostResponse : IFileWorkspaceStoreFaultInjector
    {
        internal bool Fired;
        public void OnStage(FileWorkspaceStoreFaultStage stage, string target, string? temporary)
        {
            if (!Fired && stage == FileWorkspaceStoreFaultStage.AfterTargetReplaced)
            { Fired = true; throw new IOException("Synthetic lost first response"); }
        }
    }

    // Synthetic issuer implements the existing challenge/possession/snapshot
    // protocol. Keys are generated only for this fixture; no enrollment files are
    // fabricated and no test no-op substitutes for directory durability.
    private sealed class FirstHistoryIssuer(string owner) : IWorkspaceOriginEnrollmentTransport, IDisposable
    {
        private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly Guid epoch = Guid.NewGuid();
        private readonly Dictionary<Guid, WorkspaceOriginOperation> operations = [];
        private readonly Dictionary<string, WorkspaceOriginBinding> origins = [];
        private long revision = 1;
        internal FileWorkspaceStore.OriginTrustDomain Trust(string path) => new(path, "first-history-synthetic-issuer",
            Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), SyncDirectory);
        public Task<T> SendAsync<T>(string action, WorkspaceOriginRequest request, WorkspaceOriginProof? proof, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.IsTrue(WorkspaceOriginProtocol.Valid(request));
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            object result;
            switch (action)
            {
                case "begin":
                    var challenge = new WorkspaceOriginChallenge(request, owner, epoch, new string('1', 64), now,
                        now + WorkspaceOriginProtocol.LifetimeSeconds, WorkspaceOriginProtocol.NewNonce());
                    result = operations[request.OperationId] = new(Sign("challenge", challenge), false);
                    break;
                case "prove":
                    Assert.IsNotNull(proof);
                    Assert.AreEqual(operations[request.OperationId].Challenge.Payload, proof.Challenge);
                    Assert.IsTrue(WorkspaceOriginProtocol.Verify(request.PublicKey, "possession", proof.Challenge, proof.Signature));
                    origins[request.OriginId] = new(request.OriginId, request.PublicKey, request.InstallationId, new string('1', 64), true);
                    revision++;
                    result = operations[request.OperationId] = operations[request.OperationId] with { Completed = true };
                    break;
                case "recover": result = operations[request.OperationId]; break;
                case "snapshot":
                    Assert.IsTrue(origins.ContainsKey(request.OriginId));
                    result = Sign("snapshot", new WorkspaceOriginSnapshot(request, owner, epoch, revision, now,
                        now + WorkspaceOriginProtocol.LifetimeSeconds, false, origins.Values.ToArray()));
                    break;
                default: throw new InvalidOperationException("Unsupported synthetic protocol action");
            }
            return Task.FromResult((T)result);
        }
        private WorkspaceOriginSigned<T> Sign<T>(string purpose, T value) => new("first-history-synthetic-issuer", value,
            Convert.ToBase64String(key.SignData(WorkspaceOriginProtocol.Bytes(purpose, value), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
        public void Dispose() => key.Dispose();
        private static void SyncDirectory(string path)
        {
            if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Managed fixture requires Linux directory fsync.");
            int fd = open(path, 0x10000);
            if (fd < 0) throw new IOException("Fixture directory open failed");
            try { if (fsync(fd) != 0) throw new IOException("Fixture directory fsync failed"); }
            finally { close(fd); }
        }
        [DllImport("libc", SetLastError = true)] private static extern int open(string path, int flags);
        [DllImport("libc", SetLastError = true)] private static extern int fsync(int fd);
        [DllImport("libc", SetLastError = true)] private static extern int close(int fd);
    }
}
