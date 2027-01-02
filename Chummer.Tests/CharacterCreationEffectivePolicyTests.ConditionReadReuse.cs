using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Content;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Application.Workspaces.TypedWizard;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void ConditionReadReuse_lifestyles_lend_only_a_deeply_read_only_graph_within_one_retained_evaluation()
    {
        using var context = ReviewedApplyContext4637();
        var prepared = CompleteLeasedProjection(context, context.Queries);
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        string path = LeasedProjectionSource(context, prepared, current: true);
        using var record = JsonDocument.Parse(File.ReadAllBytes(Record418(context)));
        string digest = record.RootElement.GetProperty("RetainedRuleSources")
            .GetProperty("CurrentEnvironment").GetProperty("CaptureDigest").GetString()!;
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
            File.ReadAllBytes(path), digest, out var capture));
        Assert.IsNotNull(capture);
        // A confirmed local capture requires a current-environment read.
        var saved = store.WithCurrentRuleEnvironment(prepared.Owners, prepared.Owners.Capture(),
            context.WorkspaceId, (observed, _) => observed);
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        Assert.AreEqual(prepared.Original.ContentRevision + 1, saved.ContentRevision);
        Assert.AreEqual(saved.ContentRevision, saved.SavedRevision);
        var current = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(saved, capture, context.Queries);
        Assert.IsNotNull(current);
        var resolution = capture.CreateCurrentEnvironmentResolution(current.SemanticsProfile, current.SemanticsFingerprint);
        Assert.IsNotNull(resolution);
        // Invoke the concrete issuer, never install a fabricated evaluation
        // or replace the production query/source implementations.
        var issuer = resolution.GetType().GetInterfaces().Single(type =>
            type.Name == "IRetainedCurrentRuleEvaluationIssuer2764");
        var begin = issuer.GetMethod("BeginRetainedEvaluation2764")!;
        CharacterCreationLifestylesAuthority ReadEvaluation()
        {
            using var evaluation = (IDisposable?)begin.Invoke(resolution, [current]);
            Assert.IsNotNull(evaluation);
            using var operation = ((ICharacterSourceDataResolverOperationScopeFactory)resolution.Resolver)
                .CreateOperationScope();
            var source = operation.TryCreateContext(current.CharacterXml);
            Assert.IsNotNull(source);
            Assert.IsTrue(source.TryResolveCreationLifestylesAuthority(out var first));
            Assert.IsTrue(first.IsAuthoritative, string.Join(',', first.Blockers));
            string expected = JsonSerializer.Serialize(first);
            Assert.IsTrue(source.TryResolveCreationLifestylesAuthority(out var second));
            Assert.IsTrue(source.TryResolveCreationLifestylesAuthority(out var third));
            Assert.AreSame(second, third, "Each query must reuse the same immutable deserialization.");
            Assert.AreEqual(expected, JsonSerializer.Serialize(second));
            AssertConditionReadReuseCollectionsImmutable(second);
            AssertConditionReadReuseOptionalLifestyleCollections(source, first);
            Assert.AreEqual(expected, JsonSerializer.Serialize(third));
            operation.Dispose();
            Assert.ThrowsExactly<ObjectDisposedException>(() => operation.TryCreateContext(current.CharacterXml));
            evaluation.Dispose();
            Assert.IsTrue(source.TryResolveCreationLifestylesAuthority(out var retired));
            Assert.AreNotSame(second, retired, "A retained context outside its evaluation must detach again.");
            Assert.AreEqual(expected, JsonSerializer.Serialize(retired));
            return second;
        }

        var firstEvaluation = ReadEvaluation();
        var secondEvaluation = ReadEvaluation();
        Assert.AreNotSame(firstEvaluation, secondEvaluation,
            "Retiring one evaluation must not lend its projection to the next evaluation.");
        Assert.AreEqual(JsonSerializer.Serialize(firstEvaluation), JsonSerializer.Serialize(secondEvaluation));
    }

    [TestMethod]
    public void ConditionReadReuse_live_lifestyles_keep_detached_collections_and_reject_source_drift()
    {
        using var context = ReadyContext.Create(includeGearReview: true, prepareSource: _ => { });
        var resolver = (FileSystemCharacterSourceDataResolver)context.Resolver;
        string xml = context.Store.Get(context.WorkspaceId).Value!.Document.Content;
        using var reads = resolver.CreateValidatedReadScope();
        var source = reads.TryCreateContext(xml);
        Assert.IsNotNull(source);
        Assert.IsTrue(source.TryResolveCreationLifestylesAuthority(out var first));
        Assert.IsTrue(first.IsAuthoritative, string.Join(',', first.Blockers));
        string expected = JsonSerializer.Serialize(first);
        Assert.IsTrue(first.LifestyleOptions.Count > 0);
        Assert.IsTrue(source.TryResolveCreationLifestylesAuthority(out var detached));
        Assert.AreNotSame(first, detached);
        Assert.AreEqual(expected, JsonSerializer.Serialize(detached));
        // The authoritative cold graph can contain compiler-generated read-only
        // collections. Prove rejection there, and isolation wherever it is mutable.
        void ProbeColdAnchors(IReadOnlyList<string> anchors, string poison)
        {
            var list = (IList)anchors;
            Assert.IsTrue(list.Count > 0);
            string originalAnchor = anchors[0];
            if (list.IsReadOnly)
            {
                Assert.ThrowsExactly<NotSupportedException>(() => list[0] = poison);
                Assert.AreEqual(originalAnchor, anchors[0]);
            }
            else
            {
                list[0] = poison;
                Assert.AreEqual(poison, anchors[0]);
            }
        }
        ProbeColdAnchors(first.SourceAnchorIds, "caller-poison");
        ProbeColdAnchors(first.LifestyleOptions[0].SourceAnchorIds, "nested-caller-poison");
        Assert.AreEqual(expected, JsonSerializer.Serialize(detached),
            "Cold-result collections cannot alter an already detached query result.");

        Assert.IsTrue(source.TryResolveCreationLifestylesAuthority(out var cached));
        Assert.AreNotSame(first, cached);
        Assert.AreNotSame(detached, cached);
        Assert.AreEqual(expected, JsonSerializer.Serialize(cached),
            "Cold-result collections cannot poison the private serialized snapshot.");
        // A live cache hit is deserialized into mutable collections. Require and
        // read back both mutations, so the nested poisoning proof cannot be skipped.
        var cachedAnchors = (IList)cached.SourceAnchorIds;
        var nestedCachedAnchors = (IList)cached.LifestyleOptions[0].SourceAnchorIds;
        Assert.IsTrue(cachedAnchors.Count > 0);
        Assert.IsTrue(nestedCachedAnchors.Count > 0);
        Assert.IsFalse(cachedAnchors.IsReadOnly);
        Assert.IsFalse(nestedCachedAnchors.IsReadOnly);
        cachedAnchors[0] = "cache-caller-poison";
        nestedCachedAnchors[0] = "nested-cache-caller-poison";
        Assert.AreEqual("cache-caller-poison", cached.SourceAnchorIds[0]);
        Assert.AreEqual("nested-cache-caller-poison", cached.LifestyleOptions[0].SourceAnchorIds[0]);
        Assert.AreEqual(expected, JsonSerializer.Serialize(detached),
            "Cache-hit collections cannot alter a previous query result.");
        Assert.IsTrue(source.TryResolveCreationLifestylesAuthority(out var restored));
        Assert.AreNotSame(cached, restored);
        Assert.AreEqual(expected, JsonSerializer.Serialize(restored));

        string path = Path.Combine(context.Directory, "source", "data", "lifestyles.xml");
        byte[] original = File.ReadAllBytes(path);
        byte[] changed = original.ToArray();
        int whitespace = Array.IndexOf(changed, (byte)'\n');
        Assert.IsTrue(whitespace >= 0);
        changed[whitespace] = (byte)'\t';
        DateTime time = File.GetLastWriteTimeUtc(path);
        try
        {
            File.WriteAllBytes(path, changed);
            File.SetLastWriteTimeUtc(path, time);
            Assert.IsFalse(source.TryResolveCreationLifestylesAuthority(out var drifted) && drifted.IsAuthoritative);
        }
        finally
        {
            File.WriteAllBytes(path, original);
            File.SetLastWriteTimeUtc(path, time);
        }
        Assert.IsFalse(source.TryResolveCreationLifestylesAuthority(out var aba) && aba.IsAuthoritative,
            "Restoring source bytes cannot revive a poisoned read scope.");
        using var fresh = resolver.CreateValidatedReadScope();
        var freshSource = fresh.TryCreateContext(xml);
        Assert.IsNotNull(freshSource);
        Assert.IsTrue(freshSource.TryResolveCreationLifestylesAuthority(out var freshAuthority));
        Assert.AreEqual(expected, JsonSerializer.Serialize(freshAuthority));
    }

    private static void AssertConditionReadReuseCollectionsImmutable(object root)
    {
        foreach (var list in ConditionReadReuseCollections(root))
        {
            Assert.IsTrue(list.IsReadOnly, list.GetType().FullName);
            Assert.ThrowsExactly<NotSupportedException>(() => list.Clear());
        }
    }

    private static IReadOnlyList<IList> ConditionReadReuseCollections(object root)
    {
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var collections = new List<IList>();
        void Visit(object? value)
        {
            if (value is null || value is string || value.GetType().IsValueType || !visited.Add(value)) return;
            if (value is IList list)
            {
                collections.Add(list);
                foreach (var item in list) Visit(item);
                return;
            }
            foreach (var property in value.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
                Visit(property.GetValue(value));
        }
        Visit(root);
        return collections;
    }

    private static void AssertConditionReadReuseOptionalLifestyleCollections(
        ICharacterSourceDataContext source, CharacterCreationLifestylesAuthority authority)
    {
        // Exercise collection-bearing optional records even when the real saved
        // character has no ware, quality discount, location or text prompt.
        // This graph is used only to test copying, never as admitted authority.
        Guid id = Guid.Parse("e3b8f3d9-061c-4407-af53-d40a3c201122");
        var input = authority with
        {
            LifestyleOptions = new List<CharacterCreationLifestyleCatalogOption>
            {
                authority.LifestyleOptions[0] with
                {
                    BuiltInQualities = new List<CharacterCreationLifestyleBuiltInQuality>
                    {
                        new("quality", "", new List<string> { "built-in-anchor" })
                    }
                }
            },
            QualityOptions = new List<CharacterCreationLifestyleQualityCatalogOption>
            {
                authority.QualityOptions[0] with
                {
                    AllowedFreeLifestyleNames = new List<string> { "Low" },
                    Mechanics = new(
                        new List<CharacterCreationLifestylePredicate>
                        {
                            new("allof", "", null, new List<CharacterCreationLifestylePredicate>
                            {
                                new("characterquality", "Quality", null, new List<CharacterCreationLifestylePredicate>())
                            })
                        },
                        new List<CharacterCreationLifestylePredicate>
                        {
                            new("lifestyle", "Street", null, new List<CharacterCreationLifestylePredicate>())
                        },
                        new("skills.xml", "/chummer/skills/skill", "digest", false,
                            new List<CharacterCreationLifestyleTextChoice> { new("choice", "Skill") }))
                }
            },
            PurchasedQualityCosts = new(
                new List<CharacterCreationQualitySelection>
                {
                    new("quality", id, "", "Quality", CharacterCreationQualityType.Positive, 1, 1,
                        false, true, true, false, null, null, new List<string> { "quality-anchor" },
                        "<quality/>", "digest", "digest")
                },
                new List<CharacterCreationLifestyleQualityCostOccurrence>
                {
                    new("quality", id, "digest", 1, "bonus", 0, 10m, new List<string> { "cost-anchor" })
                }),
            WareCosts = new("digest", new List<CharacterLifestyleWareCostOccurrence>
            {
                new(id, id, "Bioware", "digest", 0, 10m)
            }),
            RetainedQualityCosts = new("digest", new List<CharacterLifestyleRetainedQualityCostOccurrence>
            {
                new(id, id, "digest", 0, 10m, CharacterCreationLifestyleCostEffectType.LifestyleCost)
            }),
            LocationCatalog = new(new List<CharacterCreationLifestyleLocationNode>
            {
                new(null, "City", "city", null, "digest", new List<CharacterCreationLifestyleLocationNode>
                {
                    new(null, "District", "district", null, "digest", new List<CharacterCreationLifestyleLocationNode>
                    {
                        new(null, "Borough", "borough", "A", "digest", new List<CharacterCreationLifestyleLocationNode>())
                    })
                })
            }),
            Categories = new List<CharacterCreationLifestyleCategory> { new("Positive", "positive") },
            Mechanics = new("capability", true,
                new List<CharacterCreationLifestyleCharacterFact> { new(id, "Quality", "") })
        };
        // Check the non-generic interface used by the mutation proof. Collection
        // expressions targeting IReadOnlyList<T> can otherwise hide read-only inputs.
        var inheritedCollections = new HashSet<IList>(
            ConditionReadReuseCollections(authority), ReferenceEqualityComparer.Instance);
        foreach (var list in ConditionReadReuseCollections(input))
        {
            if (!inheritedCollections.Contains(list))
                Assert.IsFalse(list.IsReadOnly, "Fixture-owned collections must allow IList element replacement.");
        }
        var freeze = source.GetType().GetMethod("FreezeLifestylesAuthority", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.IsNotNull(freeze);
        var frozen = (CharacterCreationLifestylesAuthority)freeze.Invoke(null, [input])!;
        string expected = JsonSerializer.Serialize(input);
        Assert.AreEqual(expected, JsonSerializer.Serialize(frozen));
        AssertConditionReadReuseCollectionsImmutable(frozen);
        var mutable = ConditionReadReuseCollections(input).Where(list => !list.IsReadOnly && list.Count > 0).ToArray();
        Assert.IsTrue(mutable.Length > 10, "The fixture must exercise nested optional collections.");
        foreach (var list in mutable) list[0] = null;
        Assert.AreEqual(expected, JsonSerializer.Serialize(frozen),
            "Read-only wrappers must own copied storage, including every nested collection.");
    }

    [TestMethod]
    [DataRow(false, true)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(true, false)]
    public void ConditionReadReuse_lends_bounded_history_only_within_one_read_and_rejects_exact_byte_drift(
        bool mutableQueries, bool currentSource)
    {
        var timer = Stopwatch.StartNew();
        void Phase(string name, ConditionReadReuseImports? imports = null)
        {
            TestContext.WriteLine($"mutable={mutableQueries} current={currentSource} {name} " +
                $"elapsedMs={timer.ElapsedMilliseconds} imports={imports?.TotalImports} " +
                $"importMs={imports?.ImportTime.TotalMilliseconds:F1}");
            timer.Restart();
        }

        using var context = ReviewedApplyContext4637();
        Phase("fixture");
        // Local capture and saved condition history require canonical custody.
        // Introduce mutable queries only after production queries save that history.
        var prepared = CompleteLeasedProjection(context, context.Queries);
        Phase("complete and retain");
        var setup = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ConditionReadReuseRuntime(),
            new ConditionReadReuseProfiles(), context.Resolver);
        var owners = prepared.Owners;
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            ConditionReadReuseHistory(context, setup, owners, stamp, lease!);
            Phase("condition history");
            using var publication = new ReviewedRecoveryPublication(Record418(context));
            var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, publication);
            var persisted = PersistedBytes925(context);
            int archiveCount = ConditionReadReuseArchiveCount(context);
            string sourcePath = LeasedProjectionSource(context, prepared, current: currentSource);
            byte[] source = File.ReadAllBytes(sourcePath), changed = source.ToArray();
            changed[^1] ^= 1;
            DateTime sourceTime = File.GetLastWriteTimeUtc(sourcePath);
            var canonical = new WorkspaceSessionConditionTransferStore(store, resolver, owners, stamp, lease!);

            if (mutableQueries)
            {
                var files = new MutableCharacterFileService4846();
                var queries = new XmlCharacterFileQueries(files);
                AssertArchiveQueryGate4846(queries, expectedStateless: false);
                var mutableStore = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, queries, publication);
                var mutable = new WorkspaceSessionConditionTransferStore(mutableStore, resolver, owners, stamp, lease!);
                int replays = 0;
                using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => { });
                var firstRefusal = RefuseMutable();
                var secondRefusal = RefuseMutable();
                CollectionAssert.AreEqual(firstRefusal.Imports, secondRefusal.Imports);
                Assert.AreEqual(firstRefusal.TotalImports, secondRefusal.TotalImports,
                    "A second operation on the same store and lease must import independently.");

                int beforeChange = replays, readsBeforeChange = files.ChangedSummaryReads;
                files.ReportCreated = true;
                try
                {
                    using var counts = new ConditionReadReuseImports();
                    Assert.ThrowsExactly<InvalidDataException>(() => mutable.Read(stamp.Owner, context.WorkspaceId.Value));
                    Assert.AreEqual(1, counts.Imports.Count, "Changed archive answers must fail in outer admission.");
                    Assert.IsTrue(counts.Imports[0] >= archiveCount);
                    Assert.IsTrue(replays > beforeChange, "Changed answers must be observed by a real fallback replay.");
                    Assert.IsTrue(files.ChangedSummaryReads > readsBeforeChange);
                    Phase("changed query", counts);
                    AssertPersistedBytes925(context, persisted);
                }
                finally { files.ReportCreated = false; }
                var restoredAnswers = RefuseMutable();
                CollectionAssert.AreEqual(firstRefusal.Imports, restoredAnswers.Imports);
                Assert.AreEqual(firstRefusal.TotalImports, restoredAnswers.TotalImports);

                // Mutable queries cannot reach the nested admission hook below.
                // Invalidate the selected/current or historical file before their
                // outer admission, and prove that fresh bytes precede even replay.
                int beforeInvalidation = replays;
                try
                {
                    File.WriteAllBytes(sourcePath, changed);
                    File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                    using var counts = new ConditionReadReuseImports();
                    Assert.ThrowsExactly<IOException>(() => mutable.Read(stamp.Owner, context.WorkspaceId.Value));
                    Assert.AreEqual(1, counts.Imports.Count);
                    Assert.AreEqual(beforeInvalidation, replays, "Invalid archive bytes must fail before selected replay.");
                    Phase("changed source", counts);
                    Assert.AreEqual(source.LongLength, new FileInfo(sourcePath).Length);
                    Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
                    CollectionAssert.AreEqual(changed, File.ReadAllBytes(sourcePath));
                }
                finally
                {
                    File.WriteAllBytes(sourcePath, source);
                    File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                }
                var restoredBytes = RefuseMutable();
                CollectionAssert.AreEqual(firstRefusal.Imports, restoredBytes.Imports);
                Assert.AreEqual(firstRefusal.TotalImports, restoredBytes.TotalImports);
                AssertPersistedBytes925(context, persisted);

                (int[] Imports, int TotalImports) RefuseMutable()
                {
                    int before = replays;
                    using var counts = new ConditionReadReuseImports();
                    var refused = Assert.ThrowsExactly<WorkspaceCurrentRuleEnvironmentUnavailableException>(
                        () => mutable.Read(stamp.Owner, context.WorkspaceId.Value));
                    CollectionAssert.AreEqual(new[] { "current-rule-environment-canonical-consumption-unavailable" },
                        refused.Blockers.ToArray());
                    Assert.AreEqual(1, counts.Imports.Count,
                        "Mutable queries cannot hold canonical custody or reach the nested loan admission.");
                    Assert.IsTrue(counts.Imports[0] >= archiveCount, "Every operation must import its own retained history.");
                    Assert.IsTrue(replays > before, "Matching or restored mutable answers still require fallback replay.");
                    Phase("fallback replay", counts);
                    return (counts.Imports.ToArray(), counts.TotalImports);
                }
            }

            // The immutable positive control retains the actual late-drift seam:
            // the nested admission must reread every lent capture's exact bytes.
            AssertArchiveQueryGate4846(context.Queries, expectedStateless: true);
            (SessionConditionTransferBinding Binding, int[] Imports, int TotalImports) Read()
            {
                int selected = 0;
                using var observation = CompletionReadbackListener5035(() => true, () => selected++, () => { });
                using var counts = new ConditionReadReuseImports();
                var binding = canonical.Read(stamp.Owner, context.WorkspaceId.Value);
                Assert.AreEqual(1, selected, "Each independent read must calculate once, including after restoration.");
                Assert.AreEqual(2, counts.Imports.Count,
                    "Both outer recovery and immediate nested store admission must still run.");
                Assert.IsTrue(counts.Imports[0] > 0, "Every operation must import its own current capture.");
                Assert.AreEqual(archiveCount, counts.Imports[0], "Each retained archive is decoded once by its owning read.");
                Assert.AreEqual(archiveCount, counts.TotalImports,
                    "Later projection and observation fences must reread bytes without decoding the same history again.");
                Assert.AreEqual(0, counts.Imports[1],
                    "Immutable queries lend selected and historical captures only after fresh reads.");
                Assert.IsNotNull(binding.Authority.InitialCondition5412);
                Assert.AreEqual(3, binding.Authority.InitialCondition5412.PhysicalFilled);
                Assert.AreEqual(2, binding.Authority.InitialCondition5412.StunFilled);
                Phase("canonical read", counts);
                return (binding, counts.Imports.ToArray(), counts.TotalImports);
            }

            var first = Read();
            var second = Read();
            Assert.AreEqual(SessionPlayEncoding.Digest(first.Binding), SessionPlayEncoding.Digest(second.Binding));
            CollectionAssert.AreEqual(first.Imports, second.Imports,
                "A second call on the same store and owner lease must start with an independent import.");
            Assert.AreEqual(first.TotalImports, second.TotalImports);
            AssertPersistedBytes925(context, persisted);

            int mutations = 0;
            try
            {
                using var counts = new ConditionReadReuseImports(() =>
                {
                    // This runs after the outer captures have been admitted and lent,
                    // immediately before the nested admission reopens its archive.
                    File.WriteAllBytes(sourcePath, changed);
                    File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                    mutations++;
                });
                Assert.Throws<SessionPlayException>(() => canonical.Read(stamp.Owner, context.WorkspaceId.Value));
                Assert.AreEqual(1, mutations);
                Phase("late source drift", counts);
                Assert.AreEqual(2, counts.Imports.Count);
                Assert.IsTrue(counts.Imports[0] > 0);
                Assert.AreEqual(source.LongLength, new FileInfo(sourcePath).Length);
                Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
                CollectionAssert.AreEqual(changed, File.ReadAllBytes(sourcePath));
            }
            finally
            {
                File.WriteAllBytes(sourcePath, source);
                File.SetLastWriteTimeUtc(sourcePath, sourceTime);
            }

            // Retirement on both success and failure must not survive into the next
            // operation. Restoring bytes permits a newly admitted read, not revival.
            var restored = Read();
            Assert.AreEqual(SessionPlayEncoding.Digest(first.Binding), SessionPlayEncoding.Digest(restored.Binding));
            CollectionAssert.AreEqual(first.Imports, restored.Imports);
            Assert.AreEqual(first.TotalImports, restored.TotalImports);
            Assert.AreEqual(0, publication.Flushed);
            Assert.AreEqual(0, publication.Replaced);
            AssertPersistedBytes925(context, persisted);
        }
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    [TestMethod]
    [DataRow("none")]
    [DataRow("current")]
    [DataRow("history")]
    [DataRow("cancellation")]
    public void ConditionReadReuse_claimed_write_lends_history_but_rechecks_sources_after_flush(string fault)
    {
        using var context = ReviewedApplyContext4637();
        var prepared = CompleteLeasedProjection(context, context.Queries);
        using var publication = new ReviewedRecoveryPublication(Record418(context));
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, publication);
        var owners = prepared.Owners;
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            ConditionReadReuseHistory(context, store, owners, stamp, lease!);
            int archiveCount = ConditionReadReuseArchiveCount(context);
            var request = ConditionReadReuseCorrection(context, store, owners, lease!, physical: false, boxes: 4);
            var preview = store.PreviewWizardMutation(owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome);
            Assert.IsNotNull(preview.Command);
            var committed = PersistedBytes925(context);
            string sourcePath = LeasedProjectionSource(context, prepared, current: fault == "current");
            byte[] source = File.ReadAllBytes(sourcePath), changed = source.ToArray();
            changed[^1] ^= 1;
            DateTime sourceTime = File.GetLastWriteTimeUtc(sourcePath);
            int flushed = publication.Flushed, replaced = publication.Replaced, mutations = 0;
            using var cancellation = new CancellationTokenSource();
            publication.AfterFlush = () =>
            {
                mutations++;
                if (fault == "cancellation") cancellation.Cancel();
                else if (fault != "none")
                {
                    File.WriteAllBytes(sourcePath, changed);
                    File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                }
            };
            try
            {
                using var counts = new ConditionReadReuseImports();
                var result = store.CommitWizardMutation(owners, stamp, lease!, preview.Command!, cancellation.Token);
                Assert.AreEqual(fault == "none" ? WorkspaceWizardOutcome.Applied : WorkspaceWizardOutcome.Unknown, result.Outcome);
                if (fault != "none") Assert.IsNull(result.Receipt);
                Assert.AreEqual(1, mutations, "The fault must follow the actual workspace temp-file flush.");
                Assert.AreEqual(flushed + 1, publication.Flushed);
                Assert.AreEqual(replaced + (fault == "none" ? 1 : 0), publication.Replaced);
                Assert.AreEqual(fault == "cancellation", cancellation.IsCancellationRequested);
                Assert.IsTrue(counts.Imports.Count >= 3, "Outer, nested and claimed writer admissions must all run.");
                Assert.AreEqual(archiveCount, counts.Imports[0]);
                Assert.AreEqual(0, counts.Imports[1], "The nested observation may borrow the verified read set.");
                Assert.AreEqual(archiveCount + 1, counts.TotalsBeforeAdmission[2],
                    "Publication must independently reopen the new capture before writer admission.");
                Assert.AreEqual(archiveCount, counts.Imports[2],
                    "Only selected BEFORE may be borrowed. The writer must import AFTER and all older history.");
                // A failed publication performs a new read to resolve the original.
                // Its imports are independent of the three admissions above.
                if (fault is "current" or "history")
                {
                    Assert.AreEqual(source.LongLength, new FileInfo(sourcePath).Length);
                    Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
                    CollectionAssert.AreEqual(changed, File.ReadAllBytes(sourcePath));
                }
            }
            finally
            {
                publication.AfterFlush = null;
                if (fault is "current" or "history")
                {
                    File.WriteAllBytes(sourcePath, source);
                    File.SetLastWriteTimeUtc(sourcePath, sourceTime);
                }
            }
            if (fault != "none")
            {
                var after = PersistedBytes925(context);
                foreach (var pair in committed) CollectionAssert.AreEqual(pair.Value, after[pair.Key]);
                Assert.IsFalse(after.Keys.Any(path => Path.GetFileName(path).Contains(".tmp.", StringComparison.Ordinal)));
                // A new read must admit its own inputs after the failed writer retires.
                using var counts = new ConditionReadReuseImports();
                var fresh = store.PreviewWizardMutation(owners, stamp, lease!, request);
                Assert.AreEqual(WorkspaceWizardOutcome.Available, fresh.Outcome);
                Assert.AreEqual(archiveCount, counts.Imports[0]);
                Assert.AreEqual(0, counts.Imports[1]);
                Assert.AreEqual(flushed + 1, publication.Flushed, "Readback must not retry the refused commit.");
            }
        }
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    private static int ConditionReadReuseArchiveCount(ReadyContext context)
    {
        using var record = JsonDocument.Parse(File.ReadAllBytes(Record418(context)));
        var references = record.RootElement.GetProperty("RetainedRuleSources").GetProperty("References").EnumerateArray().ToArray();
        Assert.IsTrue(references.Length > 3 && references.Length <= 8,
            "Physical and Stun history must exceed the old three-capture limit and fit the bounded loan.");
        Assert.IsTrue(references.All(reference => reference.GetProperty("ByteLength").GetInt64() <= 8 * 1024 * 1024));
        Assert.IsTrue(references.Sum(reference => reference.GetProperty("ByteLength").GetInt64()) <= 32 * 1024 * 1024);
        return references.Length;
    }

    private static void ConditionReadReuseHistory(ReadyContext context, FileWorkspaceStore store,
        IOwnerContextLeaseAccessor owners, OwnerContextStamp stamp, IOwnerContextLease lease)
    {
        AssertArchiveQueryGate4846(context.Queries, expectedStateless: true);
        (int Physical, int Stun) expected = (0, 0);
        foreach (var (physical, boxes) in new[] { (true, 1), (false, 2), (true, 3) })
        {
            var request = ConditionReadReuseCorrection(context, store, owners, lease, physical, boxes, expected);
            var preview = store.PreviewWizardMutation(owners, stamp, lease, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome);
            Assert.IsNotNull(preview.Command);
            Assert.AreEqual(WorkspaceWizardOutcome.Applied,
                store.CommitWizardMutation(owners, stamp, lease, preview.Command!).Outcome);
            expected = physical ? (boxes, expected.Stun) : (expected.Physical, boxes);
        }
    }

    private static WorkspaceWizardRequest ConditionReadReuseCorrection(ReadyContext context, FileWorkspaceStore store,
        IOwnerContextLeaseAccessor owners, IOwnerContextLease lease, bool physical, int boxes,
        (int Physical, int Stun)? expected = null)
    {
        var observed = store.ReadNaturalRecovery(owners, lease, context.WorkspaceId, context.Resolver,
            (saved, sources, _, _) =>
            {
                try
                {
                    return (Saved: saved, Monitor: CharacterCurrentConditionMonitorQuery.Project(saved, sources));
                }
                catch (InvalidDataException error)
                {
                    // Keep the canonical query as the positive control. Only a failed
                    // read repeats its exact display projection to expose the reason
                    // hidden by the monitor's generic exception; never substitute it.
                    var sheet = CharacterSheetDerivedQuery.ParseConditionDisplay9590(saved, sources, recovery: null);
                    var root = XDocument.Parse(saved.Document.Content.TrimStart('\uFEFF')).Root!;
                    throw new InvalidDataException(
                        $"Canonical condition history setup failed before {(physical ? "Physical" : "Stun")}={boxes}; "
                        + $"revision={saved.ContentRevision}; ruleset={saved.Document.State.RulesetId}; "
                        + $"settings={root.Element("settings")?.Value}; "
                        + $"physicalFilled={root.Element("physicalcmfilled")?.Value}; "
                        + $"stunFilled={root.Element("stuncmfilled")?.Value}; "
                        + $"overflow={root.Element("physicalcmoverflow")?.Value}; "
                        + $"sheet={sheet.UnavailableReason ?? "available"}; authority={sheet.AuthorityDigest is not null}; "
                        + $"physicalMaximum={sheet.Condition?.PhysicalMaximum}; stunMaximum={sheet.Condition?.StunMaximum}.",
                        error);
                }
            });
        Assert.IsTrue(observed.Monitor.SourceDerivedEditAvailable);
        if (expected is { } damage)
        {
            Assert.AreEqual(damage.Physical, observed.Monitor.PhysicalFilled,
                "The next canonical read must retain the preceding Physical correction.");
            Assert.AreEqual(damage.Stun, observed.Monitor.StunFilled,
                "The next canonical read must retain the preceding Stun correction.");
        }
        var action = new WorkspaceConditionCorrection(
            physical, physical ? observed.Monitor.PhysicalFilled : observed.Monitor.StunFilled,
            physical ? checked(observed.Monitor.PhysicalTrack + observed.Monitor.PhysicalOverflow)
                : observed.Monitor.StunTrack, boxes, observed.Monitor.SourceAuthorityDigest!, Confirmed: true);
        return new(context.WorkspaceId, observed.Saved.ContentRevision,
            WorkspaceWizardTransaction.OperationIdentity(context.WorkspaceId, observed.Saved.ContentRevision, action), action);
    }

    private sealed class ConditionReadReuseImports : IDisposable
    {
        private readonly ActivityListener _listener;
        internal List<int> Imports { get; } = [];
        internal List<int> TotalsBeforeAdmission { get; } = [];
        internal int TotalImports { get; private set; }
        internal TimeSpan ImportTime { get; private set; }

        internal ConditionReadReuseImports(Action? beforeNestedAdmission = null, Action? afterFirstImport = null)
        {
            int thread = Environment.CurrentManagedThreadId;
            Activity? admission = null;
            int index = -1;
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity =>
                {
                    if (Environment.CurrentManagedThreadId != thread) return;
                    if (activity.OperationName == "record-rule-sources")
                    {
                        admission = activity;
                        index = Imports.Count;
                        TotalsBeforeAdmission.Add(TotalImports);
                        Imports.Add(0);
                        if (Imports.Count == 2) beforeNestedAdmission?.Invoke();
                    }
                    if (activity.OperationName == "record-capture-import")
                    {
                        TotalImports++;
                        if (admission is not null) Imports[index]++;
                    }
                },
                ActivityStopped = activity =>
                {
                    if (Environment.CurrentManagedThreadId != thread) return;
                    if (activity.OperationName == "record-capture-import") ImportTime += activity.Duration;
                    if (admission is not null && activity.OperationName == "record-capture-import" && TotalImports == 1)
                        afterFirstImport?.Invoke();
                    if (ReferenceEquals(admission, activity))
                        admission = null;
                }
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public void Dispose() => _listener.Dispose();
    }

    private sealed class ConditionReadReuseRuntime : IActiveRuntimeStatusService
    {
        public ActiveRuntimeStatusProjection? GetActiveProfileStatus(OwnerScope owner, string? rulesetId = null)
            => new("profile", "Profile", "sr5", "runtime-1", "installed");
    }

    private sealed class ConditionReadReuseProfiles : ISessionProfileSelectionStore
    {
        public SessionProfileBinding? Get(OwnerScope owner, string characterId) => null;
        public IReadOnlyList<SessionProfileBinding> List(OwnerScope owner) => [];
        public SessionProfileBinding Upsert(OwnerScope owner, SessionProfileBinding binding)
            => throw new NotSupportedException();
    }
}
