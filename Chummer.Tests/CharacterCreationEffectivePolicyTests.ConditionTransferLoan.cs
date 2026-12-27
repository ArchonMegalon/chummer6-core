using System.Text.Json;
using Chummer.Application.Session;
using Chummer.Contracts.Session;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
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
