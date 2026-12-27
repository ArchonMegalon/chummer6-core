using System.Diagnostics;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Content;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class FileWorkspaceStoreDisplayCaptureLoanTests
{
    [TestMethod]
    [DataRow(0, 7)]
    // The binary archive writes raw catalog bytes. Five 6 MiB archives fit, six do not.
    [DataRow(6 * 1024 * 1024, 4)]
    public void Prewarmed_display_loan_shares_one_count_and_byte_budget(int historyPadding, int retainedHistories)
    {
        using var fixture = new Fixture(10, historyPadding);
        using var read = fixture.CreateRead();
        var prewarmed = new CharacterCreationRuleSourceCapture[2];
        using (var prewarm = fixture.Open(read))
            for (int i = 0; i < prewarmed.Length; i++)
            {
                Assert.IsTrue(prewarm.TryRecoverRuleSourceCapture(fixture.References[i].CaptureDigest, out var capture));
                prewarmed[i] = capture!;
            }

        using var first = fixture.Open(read);
        var initial = fixture.ReadAll(first);
        Assert.AreSame(prewarmed[0], initial[0]);
        Assert.AreSame(prewarmed[1], initial[1]);
        Assert.IsNotNull(first.LendDisplayCapturesTo(read));
        first.Dispose();

        using var second = fixture.Open(read);
        var warmed = fixture.ReadAll(second);
        Assert.AreSame(prewarmed[0], warmed[0]);
        Assert.AreSame(prewarmed[1], warmed[1]);
        Assert.IsTrue(fixture.References.All(reference => reference.ByteLength <= 8 * 1024 * 1024));
        long retainedBytes = fixture.References.Take(retainedHistories).Sum(reference => reference.ByteLength)
            + fixture.References[^1].ByteLength;
        Assert.IsTrue(retainedHistories + 1 <= 8 && retainedBytes <= 32 * 1024 * 1024);
        Assert.IsTrue(retainedHistories + 1 == 8
            || retainedBytes + fixture.References[retainedHistories].ByteLength > 32 * 1024 * 1024);

        using var third = fixture.Open(read);
        using var imports = new ImportCounts();
        var repeated = fixture.ReadAll(third);
        Assert.AreEqual(fixture.References.Length - retainedHistories - 1, imports.Count);
        for (int i = 0; i < repeated.Length; i++)
        {
            if (i < retainedHistories || i == repeated.Length - 1)
                Assert.AreSame(warmed[i], repeated[i]);
            else
                Assert.AreNotSame(warmed[i], repeated[i], "Overflow must decode on every recovery.");
            var reference = fixture.References[i];
            Assert.IsNull(read.BorrowDecodedCapture8168(Fixture.Owner.NormalizedValue, Fixture.Id,
                fixture.Queries, reference, File.ReadAllBytes(fixture.Artifact(reference))),
                "A display loan must not leave or refill a second evaluation cache.");
        }
    }

    [TestMethod]
    [DataRow(0, 8)]
    [DataRow(6 * 1024 * 1024, 5)]
    public void Oversized_selected_capture_does_not_reserve_display_history_capacity(int historyPadding, int retainedHistories)
    {
        using var fixture = new Fixture(9, historyPadding, selectedPadding: 9 * 1024 * 1024);
        Assert.IsTrue(fixture.References[^1].ByteLength > 8 * 1024 * 1024);
        Assert.IsTrue(fixture.References.Take(8).All(reference => reference.ByteLength <= 8 * 1024 * 1024));
        long retainedBytes = fixture.References.Take(retainedHistories).Sum(reference => reference.ByteLength);
        Assert.IsTrue(retainedBytes <= 32 * 1024 * 1024);
        Assert.IsTrue(retainedHistories == 8
            || retainedBytes + fixture.References[retainedHistories].ByteLength > 32 * 1024 * 1024);

        using var read = fixture.CreateRead();
        using var first = fixture.Open(read);
        fixture.ReadAll(first);
        Assert.IsNotNull(first.LendDisplayCapturesTo(read));
        first.Dispose();
        using var second = fixture.Open(read);
        var warmed = fixture.ReadAll(second);
        using var third = fixture.Open(read);
        using var imports = new ImportCounts();
        var repeated = fixture.ReadAll(third);
        Assert.AreEqual(fixture.References.Length - retainedHistories, imports.Count);
        for (int i = 0; i < repeated.Length; i++)
            if (i < retainedHistories)
                Assert.AreSame(warmed[i], repeated[i]);
            else
                Assert.AreNotSame(warmed[i], repeated[i], "Oversized selected inputs and overflow must keep decoding.");
    }

    [TestMethod]
    [DataRow(3)]
    [DataRow(8)]
    [DataRow(9)]
    public void Display_loan_reuses_bounded_history_only_within_one_evaluation(int count)
    {
        using var fixture = new Fixture(count);
        using var read = fixture.CreateRead();
        using var first = fixture.Open(read);
        var initial = fixture.ReadAll(first);
        Assert.IsNotNull(first.LendDisplayCapturesTo(read));
        first.Dispose(); // The display owns detached inputs, not the original recovery.

        using var second = fixture.Open(read);
        var warmed = fixture.ReadAll(second);
        Assert.AreSame(initial[0], warmed[0]);
        Assert.AreSame(initial[1], warmed[1]);
        Assert.AreSame(initial[^1], warmed[^1]);
        using var third = fixture.Open(read);
        using (var imports = new ImportCounts())
        {
            var repeated = fixture.ReadAll(third);
            Assert.AreEqual(Math.Max(0, count - 8), imports.Count);
            for (int i = 0; i < count; i++)
                if (i < 7 || i == count - 1) Assert.AreSame(warmed[i], repeated[i]);
                else Assert.AreNotSame(warmed[i], repeated[i], "Overflow must keep decoding independently.");
        }

        read.Dispose();
        Assert.IsNull(read.ConditionLoan);
        Assert.IsFalse(third.ValidateRetainedRuleSources());
        using var freshRead = fixture.CreateRead();
        using var fresh = fixture.Open(freshRead);
        using (var imports = new ImportCounts())
        {
            var independent = fixture.ReadAll(fresh);
            Assert.AreEqual(count, imports.Count, "A new observation must import every archive.");
            for (int i = 0; i < count; i++) Assert.AreNotSame(warmed[i], independent[i]);
        }
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(3)]
    [DataRow(4)]
    public void Display_loan_rejects_exact_byte_changes_even_after_length_and_timestamp_are_restored(int damaged)
    {
        using var fixture = new Fixture(5);
        using var read = fixture.CreateRead();
        using var first = fixture.Open(read);
        fixture.ReadAll(first);
        Assert.IsNotNull(first.LendDisplayCapturesTo(read));
        using var second = fixture.Open(read);
        fixture.ReadAll(second); // Includes history learned after the first recovery.
        string path = fixture.Artifact(fixture.References[damaged]);
        byte[] bytes = File.ReadAllBytes(path), changed = bytes.ToArray();
        DateTime timestamp = File.GetLastWriteTimeUtc(path);
        changed[^1] ^= 1;
        File.WriteAllBytes(path, changed);
        File.SetLastWriteTimeUtc(path, timestamp);
        using var borrower = fixture.Open(read);
        try
        {
            Assert.IsFalse(borrower.TryRecoverRuleSourceCapture(fixture.References[damaged].CaptureDigest, out _));
            Assert.IsNull(read.ConditionLoan, "A witnessed mismatch must retire the evaluation's loan.");
        }
        finally
        {
            File.WriteAllBytes(path, bytes);
            File.SetLastWriteTimeUtc(path, timestamp);
        }
        Assert.IsFalse(borrower.ValidateRetainedRuleSources(), "Restoring bytes must not revive the borrower.");
        using var refused = fixture.Open(read);
        Assert.IsFalse(refused.ValidateRetainedRuleSources());
        using var freshRead = fixture.CreateRead();
        using var fresh = fixture.Open(freshRead);
        Assert.IsTrue(fresh.ValidateRetainedRuleSources());
    }

    [TestMethod]
    [DataRow("record")]
    [DataRow("queries")]
    [DataRow("store")]
    [DataRow("reference")]
    [DataRow("cancel")]
    [DataRow("missing")]
    public void Display_loan_preserves_record_query_store_cancellation_and_live_file_fences(string change)
    {
        using var fixture = new Fixture(3);
        using var read = fixture.CreateRead();
        using var first = fixture.Open(read);
        fixture.ReadAll(first);
        var loan = first.LendDisplayCapturesTo(read);
        Assert.IsNotNull(loan);
        using var cancellation = new CancellationTokenSource();
        using var borrower = fixture.Open(read, cancellation.Token);
        var reference = fixture.References[^1];
        byte[] bytes = File.ReadAllBytes(fixture.Artifact(reference));
        if (change == "record")
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => read.ValidateRecord(
                Fixture.Owner.NormalizedValue, Fixture.Id, "changed-record"));
            Assert.IsFalse(borrower.ValidateRetainedRuleSources());
        }
        else if (change is "queries" or "store")
        {
            using var other = fixture.Open(read,
                queries: change == "queries" ? new XmlCharacterFileQueries(new CharacterFileService()) : null,
                store: change == "store" ? FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.State) : null);
            Assert.ThrowsExactly<IOException>(() => loan.Borrow(other, reference, bytes));
            Assert.IsFalse(borrower.ValidateRetainedRuleSources());
        }
        else if (change == "reference")
        {
            Assert.ThrowsExactly<IOException>(() => loan.Borrow(borrower,
                reference with { ByteLength = reference.ByteLength + 1 }, bytes));
            Assert.IsFalse(borrower.ValidateRetainedRuleSources());
        }
        else if (change == "cancel")
        {
            cancellation.Cancel();
            Assert.ThrowsExactly<OperationCanceledException>(() => borrower.TryRecoverRuleSourceCapture(reference.CaptureDigest, out _));
        }
        else
        {
            File.Delete(fixture.Artifact(reference));
            Assert.IsFalse(borrower.ValidateRetainedRuleSources(), "A capture cannot replace an independent archive read.");
            File.WriteAllBytes(fixture.Artifact(reference), bytes);
            Assert.IsFalse(borrower.ValidateRetainedRuleSources());
        }
    }

    [TestMethod]
    public void Display_loan_keeps_mutable_queries_and_native_preparation_on_the_existing_path()
    {
        using var fixture = new Fixture(3);
        var mutable = new XmlCharacterFileQueries(new InjectedFiles());
        using var mutableRead = fixture.CreateRead(mutable);
        using var mutableRecovery = fixture.Open(mutableRead, queries: mutable);
        fixture.ReadAll(mutableRecovery);
        Assert.IsNull(mutableRecovery.LendDisplayCapturesTo(mutableRead));

        using var read = fixture.CreateRead();
        using var first = fixture.Open(read);
        fixture.ReadAll(first);
        using (RetainedCharacterRuleSourceInputs.BeginNativePlayInputPreparation(() => true))
            Assert.IsNull(first.LendDisplayCapturesTo(read));
        var loan = first.LendDisplayCapturesTo(read);
        Assert.IsNotNull(loan);
        using var borrower = fixture.Open(read);
        var reference = fixture.References[^1];
        using (RetainedCharacterRuleSourceInputs.BeginNativePlayInputPreparation(() => false))
            Assert.IsNull(loan.Borrow(borrower, reference, File.ReadAllBytes(fixture.Artifact(reference))),
                "An active native preparation must retain its independent restore and callback checks.");
    }

    private sealed class ImportCounts : IDisposable
    {
        internal int Count { get; private set; }
        private readonly ActivityListener listener;
        internal ImportCounts()
        {
            listener = new()
            {
                ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity => { if (activity.OperationName == "record-capture-import") Count++; }
            };
            ActivitySource.AddActivityListener(listener);
        }
        public void Dispose() => listener.Dispose();
    }

    private sealed class InjectedFiles : ICharacterFileService
    {
        private readonly CharacterFileService files = new();
        public CharacterFileSummary ParseSummaryFromXml(string xml) => files.ParseSummaryFromXml(xml);
        public CharacterValidationResult ValidateXml(string xml) => files.ValidateXml(xml);
        public string ApplyMetadataUpdate(string xml, CharacterMetadataUpdate update) => files.ApplyMetadataUpdate(xml, update);
    }

    // Synthetic settings archives exercise lending without building or finalizing
    // a runner. The synthetic environment below is only a read identity; no current
    // environment admission or execution authority is claimed by this fixture.
    private sealed class Fixture : IDisposable
    {
        internal static readonly OwnerScope Owner = new("display-capture-loan-test");
        internal static readonly CharacterWorkspaceId Id = new("11111111111111111111111111111111");
        private const string Profile = "22222222-2222-2222-2222-222222222222";
        private const string Character = "<character><settings>" + Profile
            + "</settings><buildmethod>Priority</buildmethod><created>False</created></character>";
        private readonly string root = Path.Combine(Path.GetTempPath(), "chummer-display-loan-" + Guid.NewGuid().ToString("N"));
        internal string State => Path.Combine(root, "state");
        private string Record => Path.Combine(OwnerScopedStatePath.ResolveWorkspaceOwnerDirectory(State, Owner),
            "workspaces", Id.Value + ".json");
        internal readonly XmlCharacterFileQueries Queries = new(new CharacterFileService());
        internal FileWorkspaceStore Store { get; }
        internal CharacterCreationRetainedRuleSourceReference[] References { get; }

        internal Fixture(int count, int historyPadding = 0, int? selectedPadding = null)
        {
            Directory.CreateDirectory(root);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            string data = Path.Combine(root, "source", "data");
            Directory.CreateDirectory(data);
            string settings = Path.Combine(data, "settings.xml");
            string settingsXml = $"<chummer><settings><setting><id>{Profile}</id><buildmethod>Priority</buildmethod>"
                + "<buildpoints>25</buildpoints><priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable><sumtoten>10</sumtoten>"
                + "<books><book>SR5</book></books><nuyenformat>#,0.#</nuyenformat><availability>12</availability><nuyenperbpwftm>2000</nuyenperbpwftm>"
                + "<maxnumbermaxattributescreate>1</maxnumbermaxattributescreate><karmacost><karmaattribute>5</karmaattribute></karmacost>"
                + "<nuyenmaxbp>10</nuyenmaxbp><knowledgepointsexpression>({INTUnaug} + {LOGUnaug}) * 2</knowledgepointsexpression>"
                + "</setting></settings></chummer>";
            File.WriteAllText(settings, settingsXml);
            var resolver = new FileSystemCharacterSourceDataResolver(new Catalog(new(data, string.Empty, [])));
            Store = FileWorkspaceStore.CreateWithRetainedRuleSources(State);
            Assert.IsTrue(Store.CreateWorkspaceDocument(Owner, Id, new(Character, "sr5")).Success);
            References = Store.WithRetainedRuleSources(Owner, Id, Queries, [], recovery =>
            {
                var references = new List<CharacterCreationRetainedRuleSourceReference>();
                for (int i = 0; i < count; i++)
                {
                    int padding = i == count - 1 ? selectedPadding ?? historyPadding : historyPadding;
                    File.WriteAllText(settings, settingsXml + new string(' ', padding) + new string('\n', i + 1));
                    Assert.IsTrue(resolver.TryCaptureRuleSources(Character, out var capture));
                    var publication = recovery.PrepareAndPublish(new(capture!, Queries));
                    Assert.IsTrue(publication.CanCommitReference);
                    references.Add(publication.Reference);
                }
                return references.ToArray();
            });
            Assert.AreEqual(count, References.Select(value => value.CaptureDigest).Distinct().Count());
        }

        internal PrivateCurrentRuleEnvironmentAdmission.CurrentReadEvaluation CreateRead(ICharacterFileQueries? queries = null)
        {
            var stored = Store.Get(Owner, Id).Value!;
            var snapshot = new WorkspaceDocumentSnapshot(Id, stored.Document, stored.LastUpdatedUtc,
                stored.ContentRevision, stored.SavedRevision);
            var environment = new WorkspaceCurrentRuleEnvironmentBinding(WorkspaceCurrentRuleEnvironmentBinding.SchemaV1,
                Owner.NormalizedValue, Id, stored.ContentRevision, stored.SavedRevision, "fixture-character",
                References[^1].CaptureDigest, "fixture-policy", Profile, "fixture-compatibility", "fixture-resolver",
                "fixture-order", "fixture-packages", [], [], []);
            using var record = JsonDocument.Parse(File.ReadAllBytes(Record));
            return new(Owner.NormalizedValue, snapshot, environment, queries ?? Queries,
                CharacterCreationFinalizationDigest.Compute(record.RootElement));
        }

        internal FileWorkspaceStore.RetainedRuleSourceWorkspace Open(
            PrivateCurrentRuleEnvironmentAdmission.CurrentReadEvaluation read, CancellationToken cancellation = default,
            ICharacterFileQueries? queries = null, FileWorkspaceStore? store = null)
            => new(store ?? Store, Owner, Id, References[0].IncarnationId, queries ?? Queries, References,
                observationOnly: true, displayCaptureDigest: References[^1].CaptureDigest,
                decodedRead8168: read, conditionReadLoan: read.ConditionLoan, cancellation: cancellation);

        internal CharacterCreationRuleSourceCapture[] ReadAll(FileWorkspaceStore.RetainedRuleSourceWorkspace recovery)
            => References.Select(reference =>
            {
                Assert.IsTrue(recovery.TryRecoverRuleSourceCapture(reference.CaptureDigest, out var capture));
                return capture!;
            }).ToArray();

        internal string Artifact(CharacterCreationRetainedRuleSourceReference reference)
            => Path.Combine(Path.GetDirectoryName(Record)!, ".retained-rule-sources", Id.Value,
                reference.IncarnationId, reference.CaptureDigest[7..] + ".bin");
        public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private sealed class Catalog(ContentOverlayCatalog catalog) : IContentOverlayCatalogService
    {
        public ContentOverlayCatalog GetCatalog() => catalog;
        public IReadOnlyList<string> GetDataDirectories() => [catalog.BaseDataPath];
        public IReadOnlyList<string> GetLanguageDirectories() => [];
        public string ResolveDataFile(string fileName) => Path.Combine(catalog.BaseDataPath, fileName);
    }
}
