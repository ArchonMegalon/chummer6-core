using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void ConditionTransferLoan_claim_skips_only_preparation_pairs_and_cannot_authorize_reentrant_writes()
    {
        using var context = ReviewedApplyContext4637();
        var prepared = CompleteLeasedProjection(context, context.Queries);
        string path = Record418(context);
        using var publication = new ReviewedRecoveryPublication(path);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, publication);
        var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ConditionReadReuseRuntime(),
            new ConditionReadReuseProfiles(), context.Resolver);
        var owners = prepared.Owners;
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            ConditionReadReuseHistory(context, store, owners, stamp, lease!);
            int archiveCount = ConditionReadReuseArchiveCount(context);
            var canonical = new WorkspaceSessionConditionTransferStore(store, resolver, owners, stamp, lease!);
            int replays = 0;
            using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => { });
            var binding = canonical.Read(stamp.Owner, context.WorkspaceId.Value);
            Assert.AreEqual(1, replays, "A fresh condition read must derive its own completion projection once.");
            var intent = ConditionTransferLoanIntent(binding, stamp.Owner.NormalizedValue,
                context.WorkspaceId.Value, "condition-transfer-claimed-preparation");
            byte[] original = File.ReadAllBytes(path);
            int published = 0, atIntent = -1, atFlush = -1;
            int flushed = publication.Flushed, replaced = publication.Replaced;
            using var evaluations = new ConditionTransferLoanEvaluations();
            using var imports = new ConditionReadReuseImports();
            var admission = new SessionConditionTransferCommit(intent, value =>
            {
                Assert.AreEqual(SessionPlayEncoding.Digest(intent), SessionPlayEncoding.Digest(value));
                ++published;
                atIntent = evaluations.Count;
                AssertConditionTransferLoanClaimBindings(store, path,
                    FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries));
            });
            publication.AfterFlush = () =>
            {
                atFlush = evaluations.Count;
                Assert.AreEqual(1, atFlush - atIntent,
                    "Preparation must retain generic AFTER admission without repeating either typed pair.");
                CollectionAssert.AreEqual(original, File.ReadAllBytes(path), "The original remains visible through staging.");
                AssertConditionTransferLoanReentrantWritesRejected(store, path);
            };
            SessionConditionTransferCanonicalReceipt receipt;
            try { receipt = canonical.Commit(stamp.Owner, context.WorkspaceId.Value, admission); }
            finally { publication.AfterFlush = null; }
            Assert.AreEqual(2, replays, "Confirm must recompute once and revalidate all sources through publication.");
            Assert.AreEqual(1, published);
            Assert.AreEqual(flushed + 1, publication.Flushed);
            Assert.AreEqual(replaced + 1, publication.Replaced);
            Assert.AreEqual(3, evaluations.Count - atFlush,
                "After callbacks, generic AFTER admission and both fresh typed environments must still execute.");
            Assert.IsTrue(imports.Imports.Count >= 3);
            Assert.AreEqual(archiveCount, imports.Imports[0]);
            Assert.AreEqual(0, imports.Imports[1]);
            Assert.AreEqual(archiveCount, imports.Imports[2],
                "The writer must independently import AFTER and all older history; only selected BEFORE may be borrowed.");
            Assert.AreEqual(binding.ContentRevision + 1, receipt.RecordedRevision);
            Assert.AreEqual(SessionPlayEncoding.Digest(receipt), SessionPlayEncoding.Digest(
                canonical.Lookup(stamp.Owner, context.WorkspaceId.Value, intent.Review.OperationId)));
            Assert.AreEqual(flushed + 1, publication.Flushed, "Original lookup must not replay publication.");
            Assert.AreEqual(2, replays, "Original lookup must not replay completion.");
            var reopened = new WorkspaceSessionConditionTransferStore(
                FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries),
                resolver, owners, stamp, lease!).Read(stamp.Owner, context.WorkspaceId.Value);
            Assert.AreEqual(3, replays, "A new store must calculate independently, even under the same owner lease.");
            Assert.AreEqual(receipt.RecordedRevision, reopened.ContentRevision);
            Assert.AreEqual(receipt.RecordedRevision, reopened.SavedRevision);
            Assert.IsTrue(reopened.Authority.InitialCondition5412 is { PhysicalFilled: 3, StunFilled: 3 },
                "The saved transfer must preserve the Physical corrections and add exactly one Stun.");
        }
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(3)]
    public void ConditionTransferLoan_claim_keeps_both_fresh_final_evaluations_after_callbacks(int refusedEvaluation)
    {
        using var context = ReviewedApplyContext4637();
        var prepared = CompleteLeasedProjection(context, context.Queries);
        using var publication = new ReviewedRecoveryPublication(Record418(context));
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, publication);
        var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ConditionReadReuseRuntime(),
            new ConditionReadReuseProfiles(), context.Resolver);
        var owners = prepared.Owners;
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            ConditionReadReuseHistory(context, store, owners, stamp, lease!);
            var canonical = new WorkspaceSessionConditionTransferStore(store, resolver, owners, stamp, lease!);
            var binding = canonical.Read(stamp.Owner, context.WorkspaceId.Value);
            var intent = ConditionTransferLoanIntent(binding, stamp.Owner.NormalizedValue,
                context.WorkspaceId.Value, "condition-transfer-final-pair");
            var committed = PersistedBytes925(context);
            int published = 0, evaluationsAfterFlush = 0, refusals = 0;
            int flushed = publication.Flushed, replaced = publication.Replaced;
            bool afterFlush = false;
            publication.AfterFlush = () => afterFlush = true;
            using var evaluations = new ConditionTransferLoanEvaluations(() =>
            {
                // #1 is the independent generic AFTER gate. #2/#3 are the
                // mandatory typed BEFORE/AFTER pair following ConditionBinding.
                if (afterFlush && ++evaluationsAfterFlush == refusedEvaluation)
                {
                    ++refusals;
                    throw new IOException("condition_transfer_final_evaluation_refused");
                }
            });
            var admission = new SessionConditionTransferCommit(intent, _ => ++published);
            try { Assert.Throws<IOException>(() => canonical.Commit(stamp.Owner, context.WorkspaceId.Value, admission)); }
            finally { publication.AfterFlush = null; }
            Assert.AreEqual(1, published);
            Assert.AreEqual(1, refusals, "The selected final environment must be freshly evaluated.");
            Assert.AreEqual(refusedEvaluation, evaluationsAfterFlush);
            Assert.AreEqual(flushed + 1, publication.Flushed);
            Assert.AreEqual(replaced, publication.Replaced);
            var after = PersistedBytes925(context);
            foreach (var pair in committed) CollectionAssert.AreEqual(pair.Value, after[pair.Key], pair.Key);
            Assert.IsFalse(after.Keys.Any(key => Path.GetFileName(key).Contains(".tmp.", StringComparison.Ordinal)));
            Assert.AreEqual("condition_original_requires_reconciliation",
                Assert.Throws<IOException>(() => canonical.Lookup(stamp.Owner, context.WorkspaceId.Value,
                    intent.Review.OperationId)).Message);
            AssertPersistedBytes925(context, after);
        }
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    [TestMethod]
    [DataRow("owner")]
    [DataRow("record")]
    [DataRow("proposed-record")]
    [DataRow("current-source")]
    [DataRow("historical-source")]
    public void ConditionTransferLoan_returning_final_after_callback_cannot_publish_changed_authority(string fault)
    {
        using var context = ReviewedApplyContext4637();
        var prepared = CompleteLeasedProjection(context, context.Queries);
        string path = Record418(context);
        using var publication = new ReviewedRecoveryPublication(path);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, publication);
        var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ConditionReadReuseRuntime(),
            new ConditionReadReuseProfiles(), context.Resolver);
        var owners = new ConditionTransferLoanOwners(prepared.Owners);
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            ConditionReadReuseHistory(context, store, owners, stamp, lease!);
            var canonical = new WorkspaceSessionConditionTransferStore(store, resolver, owners, stamp, lease!);
            var binding = canonical.Read(stamp.Owner, context.WorkspaceId.Value);
            var priorIntent = ConditionTransferLoanIntent(binding, stamp.Owner.NormalizedValue,
                context.WorkspaceId.Value, "condition-transfer-before-returning-callback");
            var priorReceipt = canonical.Commit(stamp.Owner, context.WorkspaceId.Value,
                new SessionConditionTransferCommit(priorIntent, _ => { }));
            binding = canonical.Read(stamp.Owner, context.WorkspaceId.Value);
            var intent = ConditionTransferLoanIntent(binding, stamp.Owner.NormalizedValue,
                context.WorkspaceId.Value, "condition-transfer-returning-final-after");
            var committed = PersistedBytes925(context);
            string workspaceRoot = Path.Combine(context.Directory, "workspaces");
            string originalsPath = path + ".condition-originals.v1.json";
            string originalsKey = Path.GetRelativePath(workspaceRoot, originalsPath);
            string activeSources = Path.GetDirectoryName(LeasedProjectionSource(context, prepared, current: true))!;
            CharacterCurrentRuleEnvironmentReadmissionResult? reservedAdmission = null;
            byte[]? reservedOriginals = null;
            SessionConditionTransferCanonicalReceipt? reservedReceipt = null;
            string? reservedRecordDigest = null;
            bool changesFile = fault is not ("owner" or "proposed-record");
            string changedPath = fault.EndsWith("-source", StringComparison.Ordinal)
                ? LeasedProjectionSource(context, prepared, current: fault == "current-source") : path;
            byte[] original = committed[Path.GetRelativePath(workspaceRoot, changedPath)];
            // Whitespace leaves the parsed record (and authenticated history) identical:
            // a metadata or reserialized-record comparison cannot catch this change.
            byte[] changed = fault == "record" ? [.. original, (byte)' '] : original.ToArray();
            if (fault.EndsWith("-source", StringComparison.Ordinal)) changed[^1] ^= 1;
            DateTime originalTime = File.GetLastWriteTimeUtc(changedPath);
            int published = 0, evaluationsAfterFlush = 0, mutations = 0;
            int flushed = publication.Flushed, replaced = publication.Replaced;
            bool afterFlush = false;
            publication.AfterFlush = () =>
            {
                Assert.IsNotNull(reservedOriginals);
                AssertConditionTransferLoanBytes(reservedOriginals, File.ReadAllBytes(originalsPath), originalsKey);
                afterFlush = true;
            };
            using var evaluations = new ConditionTransferLoanEvaluations(afterEvaluation: () =>
            {
                // Return normally from the last typed AFTER evaluation, after the
                // generic AFTER and typed BEFORE gates have already succeeded.
                if (!afterFlush || ++evaluationsAfterFlush != 3) return;
                if (fault == "owner") owners.Changed = true;
                else if (fault == "proposed-record")
                {
                    var active = typeof(FileWorkspaceStore).GetField("_conditionTransferAdmission", BindingFlags.Static | BindingFlags.NonPublic)!
                        .GetValue(null)!;
                    var proposed = (WorkspaceStoredDocument)active.GetType().GetField("_after", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .GetValue(active)!;
                    var transfers = proposed.Document.AuxiliaryState.SessionConditionTransfers as SessionConditionTransferCanonicalReceipt[];
                    Assert.IsNotNull(transfers);
                    transfers[^1] = transfers[^1] with { Digest = "changed-after-evaluation" };
                }
                else
                {
                    File.WriteAllBytes(changedPath, changed);
                    File.SetLastWriteTimeUtc(changedPath, originalTime);
                }
                ++mutations;
            });
            var admission = new SessionConditionTransferCommit(intent, value =>
            {
                ++published;
                AssertConditionTransferLoanBytes(JsonSerializer.SerializeToUtf8Bytes(intent, SessionPlayEncoding.Json),
                    JsonSerializer.SerializeToUtf8Bytes(value, SessionPlayEncoding.Json), "The journal must receive the exact pending intent once.");
                reservedOriginals = File.ReadAllBytes(originalsPath);
                var active = typeof(FileWorkspaceStore).GetField("_conditionTransferAdmission", BindingFlags.Static | BindingFlags.NonPublic)!
                    .GetValue(null)!;
                var receipt = (SessionConditionTransferCanonicalReceipt)active.GetType()
                    .GetProperty("Receipt", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(active)!;
                string recordDigest = (string)active.GetType().GetField("_recordDigest", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(active)!;
                reservedReceipt = receipt;
                reservedRecordDigest = recordDigest;
                reservedAdmission = (CharacterCurrentRuleEnvironmentReadmissionResult)active.GetType()
                    .GetField("_readmission", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(active)!;
            });
            try
            {
                if (fault == "owner")
                    Assert.Throws<SessionPlayException>(() => canonical.Commit(stamp.Owner, context.WorkspaceId.Value, admission));
                else
                {
                    var failure = Assert.Throws<IOException>(() => canonical.Commit(stamp.Owner, context.WorkspaceId.Value, admission));
                    Assert.AreEqual(fault switch {
                        "record" => "condition_transfer_stored_record_changed",
                        "proposed-record" => "condition_transfer_record_changed",
                        _ => "condition_transfer_retained_source_changed"
                    }, failure.Message);
                }
                Assert.AreEqual(1, mutations);
                Assert.AreEqual(3, evaluationsAfterFlush, "The terminal fence must not evaluate either environment again.");
                Assert.AreEqual(1, published);
                Assert.AreEqual(flushed + 1, publication.Flushed);
                Assert.AreEqual(replaced, publication.Replaced);
                if (changesFile) AssertConditionTransferLoanBytes(changed, File.ReadAllBytes(changedPath), fault);
                if (changedPath != path || !changesFile)
                    AssertConditionTransferLoanBytes(committed[Path.GetRelativePath(workspaceRoot, path)],
                        File.ReadAllBytes(path), "A returned callback cannot replace canonical content or the transfer ledger.");
            }
            finally
            {
                publication.AfterFlush = null;
                afterFlush = false;
                owners.Changed = false;
                if (changesFile)
                {
                    File.WriteAllBytes(changedPath, original);
                    File.SetLastWriteTimeUtc(changedPath, originalTime);
                }
            }
            // Reservation appends history before staging; a refused replacement must
            // retain that exact pending original alongside the unchanged prior original.
            Assert.IsNotNull(reservedOriginals);
            Assert.IsNotNull(reservedReceipt);
            Assert.IsNotNull(reservedRecordDigest);
            AssertConditionTransferLoanPendingOriginal(committed[originalsKey], reservedOriginals,
                priorReceipt, intent, reservedReceipt, reservedRecordDigest);
            var expected = committed.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            expected[originalsKey] = reservedOriginals;
            // RetainEditCapture publishes the immutable proposed input before
            // reserving the original. Derive its only valid path and bytes from
            // the admission, never from files left behind by the failed write.
            Assert.IsNotNull(reservedAdmission);
            var capture = reservedAdmission.AfterCapture;
            var execution = reservedAdmission.AfterExecution;
            Assert.IsNotNull(capture);
            Assert.IsNotNull(execution);
            byte[] proposedBytes = capture.ExportPrivateInputs();
            string digest = "sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(proposedBytes)).ToLowerInvariant();
            Assert.AreEqual(digest, capture.IntegrityDigest);
            Assert.AreEqual(reservedReceipt.EnvironmentDigest, SessionPlayEncoding.Digest(new {
                capture.IntegrityDigest, capture.EffectivePolicyDigest, execution.ExecutionProfile, execution.ExecutionProfileFingerprint }));
            string proposedKey = Path.GetRelativePath(workspaceRoot, Path.Combine(activeSources, digest["sha256:".Length..] + ".bin"));
            if (expected.TryGetValue(proposedKey, out byte[]? existing))
                AssertConditionTransferLoanBytes(existing, proposedBytes, proposedKey);
            else
                expected.Add(proposedKey, proposedBytes);
            AssertConditionTransferLoanPersistedBytes(workspaceRoot, expected);
            Assert.IsFalse(expected.Keys.Any(key => Path.GetFileName(key).Contains(".tmp.", StringComparison.Ordinal)));
            int evaluated = evaluations.Count;
            var writeTimes = expected.Keys.ToDictionary(key => key,
                key => File.GetLastWriteTimeUtc(Path.Combine(workspaceRoot, key)), StringComparer.Ordinal);
            void AssertNoReplayEffects()
            {
                AssertConditionTransferLoanPersistedBytes(workspaceRoot, expected);
                foreach (var pair in writeTimes)
                    Assert.AreEqual(pair.Value, File.GetLastWriteTimeUtc(Path.Combine(workspaceRoot, pair.Key)), pair.Key);
                Assert.AreEqual(evaluated, evaluations.Count, "Lookup and refused replay must not evaluate current environments.");
                Assert.AreEqual(1, published, "Lookup and refused replay must not invoke another journal callback.");
                Assert.AreEqual(1, mutations);
                Assert.AreEqual(3, evaluationsAfterFlush);
                Assert.AreEqual(flushed + 1, publication.Flushed, "Lookup and refused replay must not stage another write.");
                Assert.AreEqual(replaced, publication.Replaced);
            }
            AssertConditionTransferLoanBytes(JsonSerializer.SerializeToUtf8Bytes(priorReceipt, SessionPlayEncoding.Json),
                JsonSerializer.SerializeToUtf8Bytes(canonical.Lookup(stamp.Owner, context.WorkspaceId.Value,
                    priorIntent.Review.OperationId), SessionPlayEncoding.Json), "The prior receipt must retain its exact bytes.");
            AssertNoReplayEffects();
            Assert.AreEqual("condition_original_requires_reconciliation",
                Assert.Throws<IOException>(() => canonical.Lookup(stamp.Owner, context.WorkspaceId.Value,
                    intent.Review.OperationId)).Message);
            AssertNoReplayEffects();
            var priorReplay = new SessionConditionTransferCommit(priorIntent, _ => ++published);
            Assert.AreEqual("condition-transfer-original-needs-recovery",
                Assert.Throws<SessionPlayException>(() => canonical.Commit(stamp.Owner, context.WorkspaceId.Value, priorReplay)).Message);
            AssertNoReplayEffects();
            var replay = new SessionConditionTransferCommit(intent, _ => ++published);
            Assert.AreEqual("condition_original_requires_reconciliation",
                Assert.Throws<IOException>(() => canonical.Commit(stamp.Owner, context.WorkspaceId.Value, replay)).Message);
            AssertNoReplayEffects();
        }
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
    }

    [TestMethod]
    [DataRow("capture", "record")]
    [DataRow("stamp", "record")]
    [DataRow("capture", "current-source")]
    [DataRow("stamp", "current-source")]
    [DataRow("capture", "historical-source")]
    [DataRow("stamp", "historical-source")]
    [DataRow("flush", "staged-bytes")]
    [DataRow("evaluation", "staged-bytes")]
    [DataRow("capture", "staged-bytes")]
    [DataRow("stamp", "staged-bytes")]
    [DataRow("stamp", "staged-length")]
    [DataRow("stamp", "staged-time")]
    [DataRow("stamp", "staged-mode")]
    [DataRow("stamp", "staged-link")]
    public void ConditionTransferLoan_late_callbacks_cannot_publish_mutated_storage(string callback, string fault)
    {
        if (OperatingSystem.IsWindows() && (fault is "staged-mode" or "staged-link"))
            Assert.Inconclusive("Unix mode and unprivileged symbolic-link cases require a Unix filesystem.");
        using var context = ReviewedApplyContext4637();
        var prepared = CompleteLeasedProjection(context, context.Queries);
        string path = Record418(context);
        using var publication = new ReviewedRecoveryPublication(path);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, publication);
        var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ConditionReadReuseRuntime(),
            new ConditionReadReuseProfiles(), context.Resolver);
        var owners = new ConditionTransferLoanOwners(prepared.Owners);
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            ConditionReadReuseHistory(context, store, owners, stamp, lease!);
            var canonical = new WorkspaceSessionConditionTransferStore(store, resolver, owners, stamp, lease!);
            var binding = canonical.Read(stamp.Owner, context.WorkspaceId.Value);
            var intent = ConditionTransferLoanIntent(binding, stamp.Owner.NormalizedValue,
                context.WorkspaceId.Value, "condition-transfer-late-storage-callback");
            var committed = PersistedBytes925(context);
            bool staged = fault.StartsWith("staged-", StringComparison.Ordinal);
            string originalPath = fault.EndsWith("-source", StringComparison.Ordinal)
                ? LeasedProjectionSource(context, prepared, current: fault == "current-source") : path;
            byte[] original = File.ReadAllBytes(originalPath);
            DateTime originalTime = File.GetLastWriteTimeUtc(originalPath);
            string? stagedPath = null;
            string linkTarget = Path.Combine(context.Directory, "condition-transfer-stage-link.json");
            int mutations = 0, published = 0, evaluationsAfterFlush = 0;
            int flushed = publication.Flushed, replaced = publication.Replaced;
            bool afterFlush = false;
            void Mutate()
            {
                Assert.AreEqual(0, mutations, "The attack must run once, without replaying a write.");
                string changedPath = staged ? stagedPath! : originalPath;
                byte[] bytes = File.ReadAllBytes(changedPath);
                DateTime time = File.GetLastWriteTimeUtc(changedPath);
                if (fault == "staged-time") File.SetLastWriteTimeUtc(changedPath, time.AddSeconds(5));
                else if (fault == "staged-mode")
                    File.SetUnixFileMode(changedPath, File.GetUnixFileMode(changedPath) | UnixFileMode.OtherRead);
                else if (fault == "staged-link")
                {
                    // Even identical bytes/time cannot authorize a substituted link.
                    File.WriteAllBytes(linkTarget, bytes);
                    File.SetLastWriteTimeUtc(linkTarget, time);
                    File.SetUnixFileMode(linkTarget, File.GetUnixFileMode(changedPath));
                    File.Delete(changedPath);
                    File.CreateSymbolicLink(changedPath, linkTarget);
                }
                else
                {
                    if (fault is "record" or "staged-length") bytes = [.. bytes, (byte)' '];
                    else bytes[^1] ^= 1;
                    File.WriteAllBytes(changedPath, bytes);
                    File.SetLastWriteTimeUtc(changedPath, time);
                    Assert.AreEqual(time, File.GetLastWriteTimeUtc(changedPath));
                }
                ++mutations;
            }
            void MutateFromTerminalOwnerCallback()
            {
                var active = typeof(FileWorkspaceStore).GetField("_conditionTransferAdmission", BindingFlags.Static | BindingFlags.NonPublic)!
                    .GetValue(null);
                if (active is not null && (bool)active.GetType().GetField("_publicationFenced", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(active)!) Mutate();
            }
            // Both callbacks return the expected stamp after mutating storage.
            // Earlier owner checks must not consume this terminal attack.
            owners.AfterCapture = callback == "capture" ? MutateFromTerminalOwnerCallback : null;
            owners.AfterStamp = callback == "stamp" ? MutateFromTerminalOwnerCallback : null;
            publication.AfterFlush = () =>
            {
                stagedPath = Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".tmp.*").Single();
                afterFlush = true;
                if (callback == "flush") Mutate();
            };
            using var evaluations = new ConditionTransferLoanEvaluations(afterEvaluation: () =>
            {
                if (afterFlush && ++evaluationsAfterFlush == 3 && callback == "evaluation") Mutate();
            });
            var admission = new SessionConditionTransferCommit(intent, _ => ++published);
            try
            {
                var failure = Assert.Throws<IOException>(() => canonical.Commit(stamp.Owner, context.WorkspaceId.Value, admission));
                if (fault == "staged-link") StringAssert.Contains(failure.Message, "symbolic link or reparse point");
                else Assert.AreEqual(staged ? "condition_transfer_staged_record_changed"
                    : fault == "record" ? "condition_transfer_stored_record_changed"
                    : "condition_transfer_retained_source_changed", failure.Message);
                Assert.AreEqual(1, mutations);
                Assert.AreEqual(1, published);
                Assert.AreEqual(3, evaluationsAfterFlush, "No environment evaluation may follow the terminal callback.");
                Assert.AreEqual(flushed + 1, publication.Flushed);
                Assert.AreEqual(replaced, publication.Replaced);
                if (fault != "record")
                    CollectionAssert.AreEqual(committed[Path.GetRelativePath(Path.Combine(context.Directory, "workspaces"), path)],
                        File.ReadAllBytes(path), "The failed publication must preserve canonical content and its transfer ledger.");
            }
            finally
            {
                publication.AfterFlush = null;
                owners.AfterCapture = owners.AfterStamp = null;
                afterFlush = false;
                if (!staged)
                {
                    File.WriteAllBytes(originalPath, original);
                    File.SetLastWriteTimeUtc(originalPath, originalTime);
                }
                if (fault == "staged-link")
                {
                    // Production cleanup refuses links instead of following them.
                    if (stagedPath is not null) File.Delete(stagedPath);
                    File.Delete(linkTarget);
                }
            }
            var after = PersistedBytes925(context);
            foreach (var pair in committed) CollectionAssert.AreEqual(pair.Value, after[pair.Key], pair.Key);
            Assert.IsFalse(after.Keys.Any(key => Path.GetFileName(key).Contains(".tmp.", StringComparison.Ordinal)));
            Assert.AreEqual("condition_original_requires_reconciliation",
                Assert.Throws<IOException>(() => canonical.Lookup(stamp.Owner, context.WorkspaceId.Value,
                    intent.Review.OperationId)).Message);
            Assert.AreEqual(flushed + 1, publication.Flushed, "Lookup must not replay the failed publication.");
            Assert.AreEqual(replaced, publication.Replaced);
            AssertPersistedBytes925(context, after);
        }
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
    }

    private sealed class ConditionTransferLoanOwners(IOwnerContextLeaseAccessor inner) : IOwnerContextLeaseAccessor
    {
        internal bool Changed;
        internal Action? AfterCapture, AfterStamp;
        public OwnerScope Current => Capture().Owner;
        public OwnerContextStamp Capture()
        {
            var stamp = inner.Capture();
            AfterCapture?.Invoke();
            return Changed ? stamp with { TransitionRevision = checked(stamp.TransitionRevision + 1) } : stamp;
        }
        public bool TryAcquire(OwnerContextStamp expected,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IOwnerContextLease? lease)
        {
            if (!inner.TryAcquire(expected, out var acquired)) { lease = null; return false; }
            lease = new Lease(this, acquired);
            return true;
        }
        private sealed class Lease(ConditionTransferLoanOwners owners, IOwnerContextLease innerLease) : IOwnerContextLease
        {
            public OwnerContextStamp Stamp
            {
                get
                {
                    var stamp = innerLease.Stamp;
                    owners.AfterStamp?.Invoke();
                    return stamp;
                }
            }
            public void Dispose() => innerLease.Dispose();
        }
    }

    [TestMethod]
    public void ConditionTransferLoan_mutable_queries_keep_fallback_refusal_before_claim_or_intent()
    {
        using var context = ReviewedApplyContext4637();
        var prepared = CompleteLeasedProjection(context, context.Queries);
        var setup = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ConditionReadReuseRuntime(),
            new ConditionReadReuseProfiles(), context.Resolver);
        var owners = prepared.Owners;
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            ConditionReadReuseHistory(context, setup, owners, stamp, lease!);
            var canonical = new WorkspaceSessionConditionTransferStore(setup, resolver, owners, stamp, lease!);
            var binding = canonical.Read(stamp.Owner, context.WorkspaceId.Value);
            var intent = ConditionTransferLoanIntent(binding, stamp.Owner.NormalizedValue,
                context.WorkspaceId.Value, "condition-transfer-mutable-fallback");
            var committed = PersistedBytes925(context);
            var queries = new XmlCharacterFileQueries(new MutableCharacterFileService4846());
            AssertArchiveQueryGate4846(queries, expectedStateless: false);
            using var publication = new ReviewedRecoveryPublication(Record418(context));
            var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries, publication);
            var mutable = new WorkspaceSessionConditionTransferStore(store, resolver, owners, stamp, lease!);
            int published = 0;
            var admission = new SessionConditionTransferCommit(intent, _ => ++published);
            using var imports = new ConditionReadReuseImports();
            var refused = Assert.ThrowsExactly<WorkspaceCurrentRuleEnvironmentUnavailableException>(
                () => mutable.Commit(stamp.Owner, context.WorkspaceId.Value, admission));
            CollectionAssert.AreEqual(new[] { "current-rule-environment-canonical-consumption-unavailable" },
                refused.Blockers.ToArray());
            Assert.AreEqual(1, imports.Imports.Count, "Mutable fallback must stop in the ordinary outer admission.");
            Assert.IsTrue(imports.Imports[0] >= ConditionReadReuseArchiveCount(context));
            Assert.AreEqual(0, published);
            Assert.AreEqual(0, publication.Flushed);
            Assert.AreEqual(0, publication.Replaced);
            AssertPersistedBytes925(context, committed);
        }
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    private static void AssertConditionTransferLoanPendingOriginal(byte[] priorBytes, byte[] reservedBytes,
        SessionConditionTransferCanonicalReceipt priorReceipt, SessionConditionTransferIntent intent,
        SessionConditionTransferCanonicalReceipt receipt, string recordDigest)
    {
        using var prior = JsonDocument.Parse(priorBytes);
        using var reserved = JsonDocument.Parse(reservedBytes);
        var priorEntries = prior.RootElement.GetProperty("Entries");
        var reservedEntries = reserved.RootElement.GetProperty("Entries");
        Assert.AreEqual(1, priorEntries.GetArrayLength());
        Assert.AreEqual(2, reservedEntries.GetArrayLength(), "Exactly one pending original must be appended.");
        Assert.AreEqual(JsonSerializer.Serialize(priorReceipt, SessionPlayEncoding.Json),
            priorEntries[0].GetProperty("Receipt").GetRawText());
        Assert.AreEqual(priorEntries[0].GetRawText(), reservedEntries[0].GetRawText(),
            "The prior original, including its authority and reservation state, must retain its exact JSON bytes.");
        SessionConditionTransferRules.ValidateReceipt(receipt, intent);
        Assert.AreEqual(priorReceipt.Digest, receipt.PreviousReceiptDigest);
        Assert.AreEqual(intent.Review.Canonical.ContentRevision + 1, receipt.RecordedRevision);
        var authority = reservedEntries[1].GetProperty("Authority").Deserialize<SessionPlayAuthority>(SessionPlayEncoding.Json);
        Assert.IsNotNull(authority);
        var acknowledgement = new SessionConditionTransferReceipt(receipt, authority, "");
        SessionConditionTransferRules.ValidateAcknowledgement(
            acknowledgement with { Digest = SessionPlayEncoding.Digest(acknowledgement) }, intent);

        // A JSON DOM rewrites the UTC offset's literal '+' as an escape. The sidecar
        // is sealed over typed JSON, so reconstruct both entries with typed timestamps.
        var root = prior.RootElement;
        Assert.AreEqual(0, root.GetProperty("Retired").GetArrayLength());
        var first = new
        {
            Receipt = priorReceipt,
            Authority = priorEntries[0].GetProperty("Authority").Deserialize<SessionPlayAuthority>(SessionPlayEncoding.Json),
            RecordDigest = priorEntries[0].GetProperty("RecordDigest").GetString(),
            Committed = priorEntries[0].GetProperty("Committed").GetBoolean()
        };
        var pending = first with { Receipt = receipt, Authority = authority, RecordDigest = recordDigest, Committed = false };
        var expected = new
        {
            Schema = root.GetProperty("Schema").GetInt32(),
            OwnerId = root.GetProperty("OwnerId").GetString(),
            CharacterId = root.GetProperty("CharacterId").GetString(),
            Entries = new[] { first, pending },
            Retired = Array.Empty<object>(),
            Digest = ""
        };
        expected = expected with { Digest = SessionPlayEncoding.Digest(expected) };
        AssertConditionTransferLoanBytes(JsonSerializer.SerializeToUtf8Bytes(expected, SessionPlayEncoding.Json), reservedBytes,
            "Preserve all prior history and metadata, plus the exact pending original; do not waive sidecar bytes.");
    }

    private static void AssertConditionTransferLoanBytes(byte[] expected, byte[] actual, string name)
        => Assert.IsTrue(expected.AsSpan().SequenceEqual(actual), name + " exact bytes");

    private static void AssertConditionTransferLoanPersistedBytes(string root, IReadOnlyDictionary<string, byte[]> expected)
    {
        // Keep the full file-set and byte checks at every replay fence. The generic
        // snapshot helper allocates another complete archive set and compares each
        // byte through CollectionAssert; compare spans one file at a time instead.
        var actualPaths = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path)).OrderBy(path => path, StringComparer.Ordinal).ToArray();
        CollectionAssert.AreEqual(expected.Keys.OrderBy(path => path, StringComparer.Ordinal).ToArray(), actualPaths,
            $"Missing {expected.Keys.Except(actualPaths, StringComparer.Ordinal).Count()}, unexpected {actualPaths.Except(expected.Keys, StringComparer.Ordinal).Count()}.");
        foreach (var pair in expected)
            AssertConditionTransferLoanBytes(pair.Value, File.ReadAllBytes(Path.Combine(root, pair.Key)), pair.Key);
    }

    [TestMethod]
    [DataRow("same-length")]
    [DataRow("truncated")]
    [DataRow("extended")]
    [DataRow("missing")]
    [DataRow("unexpected")]
    [DataRow("renamed")]
    [DataRow("swapped")]
    public void ConditionTransferLoan_byte_snapshot_checks_each_file_and_exact_bytes(string fault)
    {
        string root = Path.Combine(Path.GetTempPath(), "chummer-condition-loan-bytes-" + Guid.NewGuid().ToString("N"));
        string history = Path.Combine("history", "source.bin");
        var expected = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["workspace.json"] = [1, 2, 3],
            [history] = [4, 5, 6],
            ["empty.bin"] = []
        };
        Directory.CreateDirectory(Path.Combine(root, "history"));
        try
        {
            foreach (var pair in expected) File.WriteAllBytes(Path.Combine(root, pair.Key), pair.Value);
            AssertConditionTransferLoanPersistedBytes(root, expected);
            string path = Path.Combine(root, history);
            DateTime originalTime = File.GetLastWriteTimeUtc(path);
            switch (fault)
            {
                case "same-length":
                    File.WriteAllBytes(path, [4, 5, 7]);
                    File.SetLastWriteTimeUtc(path, originalTime);
                    Assert.AreEqual(originalTime, File.GetLastWriteTimeUtc(path));
                    Assert.AreEqual((long)expected[history].Length, new FileInfo(path).Length);
                    break;
                case "truncated": File.WriteAllBytes(path, [4, 5]); break;
                case "extended": File.WriteAllBytes(path, [4, 5, 6, 0]); break;
                case "missing": File.Delete(path); break;
                case "unexpected": File.WriteAllBytes(path + ".tmp.extra", []); break;
                case "renamed": File.Move(path, path + ".renamed"); break;
                case "swapped":
                    File.WriteAllBytes(path, expected["workspace.json"]);
                    File.WriteAllBytes(Path.Combine(root, "workspace.json"), expected[history]);
                    break;
                default: Assert.Fail("Unknown byte-snapshot fault."); break;
            }
            Assert.ThrowsExactly<AssertFailedException>(() => AssertConditionTransferLoanPersistedBytes(root, expected));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static SessionConditionTransferIntent ConditionTransferLoanIntent(SessionConditionTransferBinding binding,
        string owner, string workspaceId, string operationId)
    {
        var initial = binding.Authority.InitialCondition5412;
        Assert.IsNotNull(initial);
        Assert.IsTrue(initial.StunFilled < initial.StunMaximum);
        var condition = SessionPlayElementalFollowups.ConditionState5412(initial.PhysicalMaximum, initial.StunMaximum,
            Math.Min(initial.PhysicalFilled, initial.PhysicalMaximum), initial.StunFilled + 1,
            Math.Max(0, initial.PhysicalFilled - initial.PhysicalMaximum), initial.Body,
            initial.Body + initial.OverflowModifier, initial.CanonicalCondition?.Stabilized,
            initial.CanonicalCondition?.ExcessStunRemainder ?? 0);
        var review = new SessionConditionTransferReview(operationId, owner, workspaceId, "synthetic-overlay",
            SessionPlayEncoding.Digest("synthetic-origin"), "local:condition-transfer-loan",
            new(initial.Digest, condition, SessionPlayEncoding.Digest(condition)), binding, "");
        review = review with { Digest = SessionPlayEncoding.Digest(review) };
        return new(review, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }

    private static void AssertConditionTransferLoanClaimBindings(FileWorkspaceStore store, string path, FileWorkspaceStore other)
    {
        // The real publication has completed full admission but has not claimed
        // the writer yet. Invalid bindings cannot consume or borrow that claim.
        var active = typeof(FileWorkspaceStore).GetField("_conditionTransferAdmission", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null);
        Assert.IsNotNull(active);
        var claim = active.GetType().GetMethod("Claim", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var disposition = claim.GetParameters()[3].ParameterType;
        var original = typeof(FileWorkspaceStore).GetMethod("ReadPrivateRecord", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(store, [path, null]);
        object replace = Enum.Parse(disposition, "ReplaceExisting");
        foreach (object?[] arguments in new object?[][]
        {
            [other, path, original, replace, true],
            [store, path + ".different", original, replace, true],
            [store, path, original, Enum.Parse(disposition, "CreateNew"), true],
            [store, path, original, replace, false]
        })
        {
            var failure = Assert.ThrowsExactly<TargetInvocationException>(() => claim.Invoke(active, arguments));
            Assert.IsInstanceOfType<IOException>(failure.InnerException);
            Assert.AreEqual("condition_transfer_write_admission_not_owned", failure.InnerException!.Message);
        }
        var changed = Assert.ThrowsExactly<TargetInvocationException>(() => claim.Invoke(active, [store, path, original, replace, true]));
        Assert.IsInstanceOfType<IOException>(changed.InnerException);
        Assert.AreEqual("condition_transfer_record_changed", changed.InnerException!.Message,
            "Matching store/path/identity cannot authorize a different record, including the original.");
    }

    private static void AssertConditionTransferLoanReentrantWritesRejected(FileWorkspaceStore store, string path)
    {
        // Exercise the common writer directly while a real typed publication is
        // staged: ambient admission alone and a replayed explicit claim both fail.
        var writer = typeof(FileWorkspaceStore).GetMethod("WriteRecordAtomically", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var parameters = writer.GetParameters();
        var arguments = parameters.Select(parameter => parameter.HasDefaultValue ? parameter.DefaultValue : null).ToArray();
        arguments[0] = path;
        arguments[1] = typeof(FileWorkspaceStore).GetMethod("ReadPrivateRecord", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(store, [path, null]);
        arguments[2] = Enum.Parse(parameters[2].ParameterType, "ReplaceExisting");
        arguments[Array.FindIndex(parameters, parameter => parameter.Name == "beforeTargetReplace")] = (Action)(() => { });
        var active = typeof(FileWorkspaceStore).GetField("_conditionTransferAdmission", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null);
        Assert.IsNotNull(active);
        foreach (object? claim in new[] { null, active })
        {
            arguments[Array.FindIndex(parameters, parameter => parameter.Name == "conditionTransferAdmission")] = claim;
            var failure = Assert.ThrowsExactly<TargetInvocationException>(() => writer.Invoke(store, arguments));
            Assert.IsInstanceOfType<IOException>(failure.InnerException);
            Assert.AreEqual("condition_transfer_write_admission_not_owned", failure.InnerException!.Message);
        }
    }

    internal sealed class ConditionTransferLoanEvaluations : IDisposable
    {
        private readonly ActivityListener listener;
        internal int Count { get; private set; }
        internal int ReadmissionCount { get; private set; }
        internal ConditionTransferLoanEvaluations(Action? beforeEvaluation = null, Action? afterEvaluation = null,
            bool countReadmission = false)
        {
            int thread = Environment.CurrentManagedThreadId;
            listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity =>
                {
                    if (Environment.CurrentManagedThreadId != thread || activity.OperationName != "admission-evaluate") return;
                    ++Count;
                    // Count only evaluations inside proposed-record readmission,
                    // independently of the outer reads and publication fences.
                    if (countReadmission && new StackTrace().GetFrames().Any(frame => frame.GetMethod() is { } method
                        && method.DeclaringType == typeof(CharacterCurrentRuleEnvironmentExecution)
                        && method.Name == "ReadmitProposedCurrentEnvironmentCore"))
                        ++ReadmissionCount;
                    try { beforeEvaluation?.Invoke(); }
                    catch
                    {
                        // StartActivity has not returned a disposable to its
                        // caller when a listener injects a refusal.
                        activity.Stop();
                        throw;
                    }
                },
                ActivityStopped = activity =>
                {
                    if (Environment.CurrentManagedThreadId == thread && activity.OperationName == "admission-evaluate")
                        afterEvaluation?.Invoke();
                }
            };
            ActivitySource.AddActivityListener(listener);
        }
        public void Dispose() => listener.Dispose();
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ConditionTransferLoan_commit_rejects_equal_metadata_archive_drift_after_flush(bool currentSource)
    {
        using var context = ReviewedApplyContext4637();
        var prepared = CompleteLeasedProjection(context, context.Queries);
        using var publication = new ReviewedRecoveryPublication(Record418(context));
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, publication);
        var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ConditionReadReuseRuntime(),
            new ConditionReadReuseProfiles(), context.Resolver);
        var owners = prepared.Owners;
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            ConditionReadReuseHistory(context, store, owners, stamp, lease!);
            int archiveCount = ConditionReadReuseArchiveCount(context);
            var canonical = new WorkspaceSessionConditionTransferStore(store, resolver, owners, stamp, lease!);
            var binding = canonical.Read(stamp.Owner, context.WorkspaceId.Value);
            var initial = binding.Authority.InitialCondition5412;
            Assert.IsNotNull(initial);
            Assert.IsTrue(initial.StunFilled < initial.StunMaximum);
            var condition = SessionPlayElementalFollowups.ConditionState5412(initial.PhysicalMaximum, initial.StunMaximum,
                Math.Min(initial.PhysicalFilled, initial.PhysicalMaximum), initial.StunFilled + 1,
                Math.Max(0, initial.PhysicalFilled - initial.PhysicalMaximum), initial.Body,
                initial.Body + initial.OverflowModifier, initial.CanonicalCondition?.Stabilized,
                initial.CanonicalCondition?.ExcessStunRemainder ?? 0);
            var review = new SessionConditionTransferReview("condition-transfer-loan", stamp.Owner.NormalizedValue,
                context.WorkspaceId.Value, "synthetic-overlay", SessionPlayEncoding.Digest("synthetic-origin"),
                "local:condition-transfer-loan", new(initial.Digest, condition, SessionPlayEncoding.Digest(condition)),
                binding, "");
            review = review with { Digest = SessionPlayEncoding.Digest(review) };
            var intent = new SessionConditionTransferIntent(review, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            int published = 0;
            var admission = new SessionConditionTransferCommit(intent, value =>
            {
                Assert.AreEqual(SessionPlayEncoding.Digest(intent), SessionPlayEncoding.Digest(value));
                ++published;
            });
            var committed = PersistedBytes925(context);
            string recordPath = Record418(context);
            string recordKey = Path.GetRelativePath(Path.Combine(context.Directory, "workspaces"), recordPath);
            // Select the active incarnation's manifest reference, not an older file with the same digest.
            string sourcePath = LeasedProjectionSource(context, prepared, current: currentSource);
            byte[] source = File.ReadAllBytes(sourcePath), changed = source.ToArray();
            changed[^1] ^= 1;
            DateTime sourceTime = File.GetLastWriteTimeUtc(sourcePath);
            int flushed = publication.Flushed, replaced = publication.Replaced, mutations = 0;
            publication.AfterFlush = () =>
            {
                File.WriteAllBytes(sourcePath, changed);
                File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                ++mutations;
            };
            try
            {
                using var counts = new ConditionReadReuseImports();
                // This adapter invokes CommitConditionTransfer5460 with a one-use publication token.
                var failure = Assert.Throws<IOException>(() => canonical.Commit(stamp.Owner, context.WorkspaceId.Value, admission));
                Assert.AreEqual("Private retained rule sources are unavailable or invalid.", failure.Message);
                Assert.AreEqual(1, published);
                Assert.AreEqual(1, mutations, "Archive drift must occur after the actual workspace temp-file flush.");
                Assert.AreEqual(flushed + 1, publication.Flushed);
                Assert.AreEqual(replaced, publication.Replaced);
                Assert.IsTrue(counts.Imports.Count >= 3, "Outer, nested and claimed writer admissions must run.");
                Assert.AreEqual(archiveCount, counts.Imports[0]);
                Assert.AreEqual(0, counts.Imports[1], "The commit's nested read must borrow its outer capture history.");
                Assert.AreEqual(source.LongLength, new FileInfo(sourcePath).Length);
                Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
                CollectionAssert.AreEqual(changed, File.ReadAllBytes(sourcePath));
                CollectionAssert.AreEqual(committed[recordKey], File.ReadAllBytes(recordPath),
                    "Canonical content and the transfer ledger must remain byte-for-byte unchanged.");
                using var record = JsonDocument.Parse(File.ReadAllBytes(recordPath));
                Assert.AreEqual(binding.ContentRevision, record.RootElement.GetProperty("ContentRevision").GetInt64());
                Assert.AreEqual(binding.SavedRevision, record.RootElement.GetProperty("SavedRevision").GetInt64());
            }
            finally
            {
                publication.AfterFlush = null;
                File.WriteAllBytes(sourcePath, source);
                File.SetLastWriteTimeUtc(sourcePath, sourceTime);
            }
            var after = PersistedBytes925(context);
            foreach (var pair in committed) CollectionAssert.AreEqual(pair.Value, after[pair.Key], pair.Key);
            Assert.IsFalse(after.Keys.Any(path => Path.GetFileName(path).Contains(".tmp.", StringComparison.Ordinal)));
            // The pre-flush original reservation is not a committed receipt. Never retry this token.
            Assert.AreEqual("condition_original_requires_reconciliation",
                Assert.Throws<IOException>(() => canonical.Lookup(stamp.Owner, context.WorkspaceId.Value, review.OperationId)).Message);
            using (var counts = new ConditionReadReuseImports())
            {
                var restored = canonical.Read(stamp.Owner, context.WorkspaceId.Value);
                Assert.AreEqual(SessionPlayEncoding.Digest(binding), SessionPlayEncoding.Digest(restored));
                Assert.AreEqual(archiveCount, counts.Imports[0], "Restoration must admit a fresh capture history.");
                Assert.AreEqual(0, counts.Imports[1]);
            }
            Assert.AreEqual(flushed + 1, publication.Flushed, "Readback must not retry the refused transfer.");
            Assert.AreEqual(replaced, publication.Replaced);
            AssertPersistedBytes925(context, after);
        }
        Assert.AreEqual(0, owners.ActiveLeases);
    }
}
