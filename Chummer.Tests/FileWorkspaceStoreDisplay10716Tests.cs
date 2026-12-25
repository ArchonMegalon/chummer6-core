using System.Diagnostics;
using System.Text.Json;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Display10716_ordinary_additive_data_and_byte_fences(bool account, bool mutate)
    {
        string root = Path.Combine(Path.GetTempPath(), "chummer-display10716-" + Guid.NewGuid().ToString("N"));
        try
        {
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            if (account) owners.Set(new Chummer.Contracts.Owners.OwnerScope("display10716-account"));
            var store = new FileWorkspaceStore(root);
            var document = new WorkspaceDocument(new WorkspacePayloadEnvelope("sr5", 1, "sr5/chum5-xml",
                "<character><name>Ordinary10716</name><metatype>Human</metatype><buildmethod>Priority</buildmethod><createdversion>5.225.0</createdversion><appversion>5.225.0</appversion><karma>0</karma><nuyen>0</nuyen><created>False</created></character>"));
            var created = account ? store.CreateWorkspaceDocument(owners.Current, document) : store.CreateWorkspaceDocument(document);
            Assert.IsTrue(created.Success);
            var id = created.Entry!.Value.Id;
            string path = Directory.EnumerateFiles(root, id.Value + ".json", SearchOption.AllDirectories).Single();
            var record = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            record["Additive10716"] = new string('a', 100_000);
            record["AuxiliaryState"] = new System.Text.Json.Nodes.JsonObject { ["DisplayExtension10716"] = "keep" };
            File.WriteAllText(path, record.ToJsonString());
            byte[] before = File.ReadAllBytes(path);
            DateTime timestamp = File.GetLastWriteTimeUtc(path);
            bool hit = false;
            using var observer = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity =>
                {
                    if (!mutate || activity.OperationName != "display-projection") return;
                    hit = true;
                    record["Additive10716"] = new string('b', 100_000);
                    File.WriteAllText(path, record.ToJsonString());
                    File.SetLastWriteTimeUtc(path, timestamp);
                }
            };
            ActivitySource.AddActivityListener(observer);
            Assert.IsTrue(owners.TryAcquire(owners.Capture(), out var lease));
            using (lease)
            using (var counts = new DisplayCounts10716())
            {
                var rows = store.ListCurrentDisplayWorkspaces(owners, owners.Capture(), lease!, DisplayCodecs10716());
                Assert.IsTrue(rows.Success);
                Assert.AreEqual(mutate ? 0 : 1, rows.Value!.Count);
                Assert.AreEqual(mutate, hit);
                Console.WriteLine($"DISPLAY10716 ordinary account={account} mutate={mutate} {counts.Describe()} reads={store.RosterRecordReads} decodes={store.RosterRecordDecodes} materializations={store.RosterRecordMaterializations}");
                Assert.AreEqual(1, counts.Count("workspace-open"));
                Assert.AreEqual(1, counts.Count("record-rule-sources"));
                Assert.AreEqual(5L, store.RosterRecordReads);
                Assert.AreEqual(1L, store.RosterRecordDecodes);
                Assert.AreEqual(1L, store.RosterRecordMaterializations);
            }
            if (!mutate) CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    public void LocalRoster10754_retained_labels_are_not_open_authority()
    {
        using var f = new SavedRunner(false, createImport: DisplayImport10716, nativeDisplayEnvelope: true);
        byte[] privateBefore = f.Export().ExportPrivateBytes();
        string path = Directory.EnumerateFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(path);
        DateTime timestampBefore = File.GetLastWriteTimeUtc(path);
        string source = Directory.EnumerateFiles(f.State, "*.bin", SearchOption.AllDirectories).First();
        byte[] sourceBefore = File.ReadAllBytes(source);
        DateTime sourceTimestampBefore = File.GetLastWriteTimeUtc(source);
        foreach (string mutation in new[] { "none", "source", "record", "owner", "epoch", "cancel", "symlink" })
        {
            var stamp = f.Owners.Capture();
            using var cancellation = new CancellationTokenSource();
            var fault = new StageFault9981(FileWorkspaceStoreFaultStage.BeforeLocalRosterPublication, (recordPath, _) =>
            {
                if (mutation == "cancel") cancellation.Cancel();
                if (mutation != "record") return;
                var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(recordPath))!;
                node["Additive10754"] = "changed";
                DateTime timestamp = File.GetLastWriteTimeUtc(recordPath);
                File.WriteAllText(recordPath, node.ToJsonString());
                File.SetLastWriteTimeUtc(recordPath, timestamp);
            }, throwAfter: false);
            var store = f.CreateFaultingStore(fault);
            if (mutation == "owner")
            {
                var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
                node["RetainedRuleSources"]!["OwnerId"] = "another-owner";
                File.WriteAllText(path, node.ToJsonString());
            }
            if (mutation == "epoch")
            {
                f.Owners.Set(new Chummer.Contracts.Owners.OwnerScope("different10754"));
                f.Owners.Set(stamp.Owner);
            }
            if (mutation == "symlink")
            {
                File.Move(path, path + ".original");
                File.CreateSymbolicLink(path, path + ".original");
            }
            if (mutation == "source")
            {
                byte[] bytes = sourceBefore.ToArray(); bytes[^1] ^= 1; File.WriteAllBytes(source, bytes);
            }
            byte[] recordObserved = File.ReadAllBytes(path);
            byte[] sourceObserved = File.ReadAllBytes(source);
            DateTime recordTimestampObserved = File.GetLastWriteTimeUtc(path);
            DateTime sourceTimestampObserved = File.GetLastWriteTimeUtc(source);
            try
            {
                Assert.IsTrue(f.Owners.TryAcquire(f.Owners.Capture(), out var lease));
                using (lease)
                using (var counts = new DisplayCounts10716())
                {
                    var watch = Stopwatch.StartNew();
                    CommandResult<IReadOnlyList<WorkspaceListItem>>? rows = null;
                    bool canceled = false;
                    try { rows = store.ListLocalRosterMetadata(f.Owners, stamp, lease!, cancellationToken: cancellation.Token); }
                    catch (OperationCanceledException) { canceled = true; }
                    if (mutation != "record") CollectionAssert.AreEqual(recordObserved, File.ReadAllBytes(path));
                    CollectionAssert.AreEqual(sourceObserved, File.ReadAllBytes(source));
                    Assert.AreEqual(recordTimestampObserved, File.GetLastWriteTimeUtc(path));
                    Assert.AreEqual(sourceTimestampObserved, File.GetLastWriteTimeUtc(source));
                    Console.WriteLine($"ROSTER10754 retained mode={mutation} elapsedMs={watch.Elapsed.TotalMilliseconds:F3} opens={counts.Count("workspace-open")} sources={counts.Count("record-rule-sources")}");
                    Assert.AreEqual(0, counts.Count("workspace-open"));
                    Assert.AreEqual(0, counts.Count("record-rule-sources"));
                    Assert.AreEqual(0, counts.Count("admission-evaluate"));
                    if (mutation == "cancel") { Assert.IsTrue(canceled); continue; }
                    Assert.IsFalse(canceled);
                    Assert.IsNotNull(rows);
                    if (mutation is "record" or "owner" or "epoch" or "symlink")
                    {
                        Assert.IsFalse(rows.Success);
                        Assert.IsNull(rows.Value);
                        continue;
                    }
                    Assert.IsTrue(rows.Success, rows.Error);
                    Assert.AreEqual(1, rows.Value!.Count);
                    Assert.AreEqual(f.Id, rows.Value[0].Id);
                    Assert.IsFalse(string.IsNullOrWhiteSpace(rows.Value[0].Summary.Name));
                    Assert.AreEqual(0L, rows.Value[0].ContentRevision);
                    Assert.AreEqual(0L, rows.Value[0].SavedRevision);
                    Assert.IsFalse(rows.Value[0].Summary.Created);
                    CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
                    watch.Restart();
                    var opened = store.GetCurrentDisplayOverview(f.Owners, stamp, lease!, f.Id, DisplayCodecs10716());
                    Console.WriteLine($"ROSTER10754 strict mode={mutation} elapsedMs={watch.Elapsed.TotalMilliseconds:F3} accepted={opened.Success}");
                    Assert.AreEqual(mutation == "none", opened.Success);
                    if (mutation != "none") Assert.IsNull(opened.Value);
                    CollectionAssert.AreEqual(recordObserved, File.ReadAllBytes(path));
                    CollectionAssert.AreEqual(sourceObserved, File.ReadAllBytes(source));
                    Assert.AreEqual(recordTimestampObserved, File.GetLastWriteTimeUtc(path));
                    Assert.AreEqual(sourceTimestampObserved, File.GetLastWriteTimeUtc(source));
                }
            }
            finally
            {
                if (mutation == "symlink") { File.Delete(path); File.Move(path + ".original", path); }
                File.WriteAllBytes(path, before);
                File.WriteAllBytes(source, sourceBefore);
                // Private export includes the record's last-write time as Workspace.LastUpdatedUtc.
                File.SetLastWriteTimeUtc(path, timestampBefore);
                File.SetLastWriteTimeUtc(source, sourceTimestampBefore);
            }
        }
        CollectionAssert.AreEqual(privateBefore, f.Export().ExportPrivateBytes());
    }

    [TestMethod]
    public void LocalRoster10754_legacy_labels_are_read_without_migration()
    {
        string root = Path.Combine(Path.GetTempPath(), "chummer-roster-legacy10754-" + Guid.NewGuid().ToString("N"));
        try
        {
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var store = new FileWorkspaceStore(root);
            string path = Path.Combine(root, "workspaces", Guid.NewGuid().ToString("N") + ".json");
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new { Format = "Chum5Xml", Xml = "<character><name>Legacy saved label</name><gameedition>SR5</gameedition></character>" });
            File.WriteAllBytes(path, bytes);
            Assert.IsTrue(owners.TryAcquire(owners.Capture(), out var lease));
            using (lease)
            {
                var rows = store.ListLocalRosterMetadata(owners, owners.Capture(), lease!);
                Assert.IsTrue(rows.Success, rows.Error);
                Assert.AreEqual("Legacy saved label", rows.Value!.Single().Summary.Name);
                Assert.AreEqual(0L, rows.Value.Single().ContentRevision);
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    [DataRow(null, "NativeXml", null, "<character><name>SR5</name><gameedition>SR6</gameedition></character>", "sr6")]
    [DataRow(null, "NativeXml", "sr5", "<character><name>SR5</name><gameedition>SR6</gameedition></character>", null)]
    [DataRow("sr5/chum5-xml", "NativeXml", "sr5", "<character><name>SR5</name><gameedition>SR6</gameedition></character>", null)]
    [DataRow(null, "NativeXml", null, "<character><name>SR5</name></character>", null)]
    [DataRow(null, "NativeXml", null, "<character><notes>SR6</notes></character>", null)]
    [DataRow(null, "NativeXml", "sr5", "<character><name>SR6</name><notes>SR4</notes></character>", "sr5")]
    [DataRow("sr5/chum5-xml", "NativeXml", "sr5", "<character><name>SR6</name><notes>SR4</notes></character>", "sr5")]
    [DataRow(null, "Chum5Xml", null, "<character><name>Legacy saved label</name><gameedition>Shadowrun 5th Edition</gameedition></character>", "sr5")]
    [DataRow(null, "NativeXml", null, "<character><name>Legacy saved label</name><gameedition>SR4A</gameedition></character>", "sr4")]
    [DataRow(null, "NativeXml", null, "<character><name>Legacy saved label</name><edition>Shadowrun 6th Edition</edition></character>", "sr6")]
    [DataRow(null, "NativeXml", "sr5", "<character><gameedition>5</gameedition></character>", "sr5")]
    [DataRow("workspace", "NativeXml", "sr5", "<character><gameedition>5</gameedition></character>", "sr5")]
    [DataRow("sr5/chum5-xml", "NativeXml", "sr5", "<character><gameedition>5</gameedition></character>", "sr5")]
    [DataRow("sr6/chum6-xml", "NativeXml", "sr6", "<character><name>SR5</name><gameedition>SR6</gameedition></character>", "sr6")]
    [DataRow("sr6/chum6-xml", "NativeXml", "sr6", "<character><gameedition>5</gameedition></character>", null)]
    public void LocalRoster10754_ruleset_metadata_requires_consistent_structural_edition(
        string? envelopeKind, string format, string? ruleset, string payload, string? expected)
    {
        string root = Path.Combine(Path.GetTempPath(), "chummer-roster-ruleset10754-" + Guid.NewGuid().ToString("N"));
        try
        {
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var store = new FileWorkspaceStore(root);
            var id = new CharacterWorkspaceId(Guid.NewGuid().ToString("N"));
            string path = Path.Combine(root, "workspaces", id.Value + ".json");
            var record = new System.Text.Json.Nodes.JsonObject
            {
                ["Format"] = format,
                ["AuxiliaryState"] = new System.Text.Json.Nodes.JsonObject { ["DisplayExtension10716"] = "keep private bytes" }
            };
            if (envelopeKind is not null)
                record["Envelope"] = JsonSerializer.SerializeToNode(new WorkspacePayloadEnvelope(ruleset!, 1, envelopeKind, payload));
            else
            {
                record["Xml"] = payload;
                if (ruleset is not null) record["RulesetId"] = ruleset;
            }
            byte[] before = JsonSerializer.SerializeToUtf8Bytes(record);
            File.WriteAllBytes(path, before);
            Assert.IsTrue(owners.TryAcquire(owners.Capture(), out var lease));
            using (lease)
            using (var counts = new DisplayCounts10716())
            {
                var rows = store.ListLocalRosterMetadata(owners, owners.Capture(), lease!);
                Assert.AreEqual(expected is not null, rows.Success, rows.Error);
                if (expected is null) Assert.IsNull(rows.Value);
                else
                {
                    var row = rows.Value!.Single();
                    Assert.AreEqual(id, row.Id);
                    Assert.AreEqual(expected, row.RulesetId);
                    Assert.AreEqual(0L, row.ContentRevision);
                    Assert.AreEqual(0L, row.SavedRevision);
                    Assert.IsFalse(row.Summary.Created);
                }
                Assert.AreEqual(0, counts.Count("workspace-open"));
                Assert.AreEqual(0, counts.Count("record-rule-sources"));
                Assert.AreEqual(0, counts.Count("admission-evaluate"));
                CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static readonly object ImportGate10716 = new();
    private static string? importXml10716;
    private static string DisplayImport10716(string sources)
    {
        // Only the canonical synthetic import bytes are reused. Each case gets
        // fresh owner, workspace, trust, persisted record and retained archives.
        lock (ImportGate10716) return importXml10716 ??= CreatePriorityImport10101(sources);
    }

    private static RulesetWorkspaceCodecResolver DisplayCodecs10716()
    {
        var files = new CharacterFileService();
        return new([new Sr5WorkspaceCodec(new XmlCharacterFileQueries(files),
            new XmlCharacterSectionQueries(new CharacterSectionService()),
            new XmlCharacterMetadataCommands(files))]);
    }

    [TestMethod]
    [DataRow("unknown")]
    [DataRow("retained")]
    [DataRow("ordinary")]
    public void Display10716_startup_selected_and_unselected_rows_open_once(string selection)
    {
        using var f = new SavedRunner(false, createImport: DisplayImport10716, nativeDisplayEnvelope: true);
        var before = f.Export().ExportPrivateBytes();
        var ordinary = f.Store.CreateWorkspaceDocument(new WorkspaceDocument(new WorkspacePayloadEnvelope("sr5", 1, "sr5/chum5-xml",
            "<character><name>Ordinary10716</name><metatype>Human</metatype><buildmethod>Priority</buildmethod><createdversion>5.225.0</createdversion><appversion>5.225.0</appversion><karma>0</karma><nuyen>0</nuyen><created>False</created></character>")));
        Assert.IsTrue(ordinary.Success);
        var ordinaryId = ordinary.Entry!.Value.Id;
        string ordinaryPath = Directory.EnumerateFiles(f.State, ordinaryId.Value + ".json", SearchOption.AllDirectories).Single();
        var ordinaryRecord = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ordinaryPath))!;
        ordinaryRecord["AuxiliaryState"] = new System.Text.Json.Nodes.JsonObject { ["DisplayExtension10716"] = "keep" };
        File.WriteAllText(ordinaryPath, ordinaryRecord.ToJsonString());
        var codecs = DisplayCodecs10716();
        CharacterWorkspaceId? preferred = selection == "unknown" ? null : selection == "retained" ? f.Id : ordinaryId;
        using var startup = f.Store.BeginStartupDisplayObservation(f.Owners, f.Owners.Capture(), codecs, preferred);
        Assert.IsNotNull(startup);
        Assert.IsTrue(f.Owners.TryAcquire(f.Owners.Capture(), out var ownerLease));
        using (ownerLease)
        {
            using var counts = new DisplayCounts10716();
            long reads = f.Store.RosterRecordReads, decodes = f.Store.RosterRecordDecodes, materializations = f.Store.RosterRecordMaterializations;
            var rows = startup.ListWorkspaces(ownerLease!);
            Assert.IsTrue(rows.Success, rows.Error);
            Console.WriteLine($"rows={rows.Value!.Count} retained={rows.Value.Any(row => row.Id == f.Id)} ordinary={rows.Value.Any(row => row.Id == ordinaryId)} {counts.Describe()}");
            Assert.AreEqual(2, rows.Value!.Count);
            Assert.AreEqual("Ordinary10716", rows.Value.Single(row => row.Id == ordinaryId).Summary.Name);
            Assert.IsTrue(rows.Value.Single(row => row.Id == f.Id).HasSavedWorkspace);
            int opens = counts.Count("workspace-open"), sources = counts.Count("record-rule-sources");
            Console.WriteLine($"DISPLAY10716 selection={selection} rows=2 opens={opens} sourceOpens={sources} displayReads={f.Store.RosterRecordReads-reads} displayDecodes={f.Store.RosterRecordDecodes-decodes} displayMaterializations={f.Store.RosterRecordMaterializations-materializations}");
            Assert.AreEqual(2, opens);
            Assert.AreEqual(2, sources);
            Assert.AreEqual(8L, f.Store.RosterRecordReads - reads);
            Assert.AreEqual(2L, f.Store.RosterRecordDecodes - decodes);
            Assert.AreEqual(2L, f.Store.RosterRecordMaterializations - materializations);
            using var borrowed = preferred is { } selectedId ? startup.BorrowWorkspace(selectedId)
                : startup.BorrowWorkspace(f.Id) ?? startup.BorrowWorkspace(ordinaryId);
            Assert.IsNotNull(borrowed);
            var workspace = borrowed.GetWorkspace(ownerLease!);
            Assert.IsTrue(workspace.Success, workspace.Error);
            var overview = borrowed.GetOverview(ownerLease!);
            Assert.IsTrue(overview.Success, overview.Error);
            Assert.AreEqual(workspace.Value!.Document.Content, overview.Value!.Workspace.Document.Content);
            Assert.IsTrue(startup.ListWorkspaces(ownerLease!).Success);
        }
        CollectionAssert.AreEqual(before, f.Export().ExportPrivateBytes(), "Display must preserve the complete retained continuation and sources.");
    }

    [TestMethod]
    [DataRow("record")]
    [DataRow("source")]
    public void Display10716_mutation_during_projection_is_refused(string kind)
    {
        using var f = new SavedRunner(false, createImport: DisplayImport10716, nativeDisplayEnvelope: true);
        var fault = new StageFault9981(FileWorkspaceStoreFaultStage.BeforeBoundDisplayProjection, (recordPath, _) =>
        {
            string path = kind == "record" ? recordPath : Directory.EnumerateFiles(f.State, "*.bin", SearchOption.AllDirectories).First();
            var timestamp = File.GetLastWriteTimeUtc(path);
            var bytes = File.ReadAllBytes(path);
            if (kind == "record")
            {
                string json = System.Text.Encoding.UTF8.GetString(bytes);
                Assert.IsTrue(json.Contains("unchanged", StringComparison.Ordinal));
                bytes = System.Text.Encoding.UTF8.GetBytes(json.Replace("unchanged", "changed!!", StringComparison.Ordinal));
            }
            else bytes[^1] ^= 1;
            File.WriteAllBytes(path, bytes);
            File.SetLastWriteTimeUtc(path, timestamp);
        }, throwAfter: false);
        var store = f.CreateFaultingStore(fault);
        Assert.IsTrue(f.Owners.TryAcquire(f.Owners.Capture(), out var lease));
        using (lease)
        {
            var result = store.GetCurrentDisplayOverview(f.Owners, f.Owners.Capture(), lease!, f.Id, DisplayCodecs10716());
            Assert.IsTrue(fault.Hit);
            Assert.IsFalse(result.Success);
            Assert.IsNull(result.Value);
        }
    }

    [TestMethod]
    [DataRow("unknown")]
    [DataRow("duplicate")]
    public void Display10716_retained_records_keep_strict_continuation_decoding(string kind)
    {
        using var f = new SavedRunner(false, createImport: DisplayImport10716, nativeDisplayEnvelope: true);
        string path = Directory.EnumerateFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        string json = File.ReadAllText(path);
        string field = kind == "unknown" ? "\"UnexpectedDisplay10716\":1," : "\"Format\":\"NativeXml\",";
        int start = json.IndexOf('{');
        File.WriteAllText(path, json.Insert(start + 1, field));
        Assert.IsTrue(f.Owners.TryAcquire(f.Owners.Capture(), out var lease));
        using (lease)
        {
            var result = f.Store.GetCurrentDisplayWorkspace(f.Owners, f.Owners.Capture(), lease!, f.Id);
            Assert.IsFalse(result.Success);
            Assert.IsNull(result.Value);
        }
    }

    [TestMethod]
    public void Display10716_observation_retires_after_record_or_owner_epoch_change()
    {
        using var f = new SavedRunner(false, createImport: DisplayImport10716, nativeDisplayEnvelope: true);
        var expected = f.Owners.Capture();
        using var observation = f.Store.BeginCurrentDisplayObservation(f.Owners, expected, f.Id, DisplayCodecs10716());
        Assert.IsNotNull(observation);
        Assert.IsTrue(f.Owners.TryAcquire(expected, out var first));
        using (first) Assert.IsTrue(observation.GetWorkspace(first!).Success);
        string path = Directory.EnumerateFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        var original = File.ReadAllBytes(path);
        var timestamp = File.GetLastWriteTimeUtc(path);
        string json = File.ReadAllText(path).Replace("unchanged", "changed!!", StringComparison.Ordinal);
        File.WriteAllText(path, json); File.SetLastWriteTimeUtc(path, timestamp);
        Assert.IsTrue(f.Owners.TryAcquire(expected, out var second));
        using (second) Assert.IsFalse(observation.GetWorkspace(second!).Success);
        File.WriteAllBytes(path, original); File.SetLastWriteTimeUtc(path, timestamp);
        Assert.IsTrue(f.Owners.TryAcquire(expected, out var third));
        using (third) Assert.IsFalse(observation.GetWorkspace(third!).Success, "A refused observation must not revive.");
        using var next = f.Store.BeginCurrentDisplayObservation(f.Owners, expected, f.Id, DisplayCodecs10716());
        f.Owners.Set(expected.Owner); // Same owner, new epoch.
        Assert.IsTrue(f.Owners.TryAcquire(f.Owners.Capture(), out var changedOwner));
        using (changedOwner) Assert.IsFalse(next!.GetWorkspace(changedOwner!).Success);
        Assert.IsTrue(f.Owners.TryAcquire(f.Owners.Capture(), out var fresh));
        using (fresh) Assert.IsTrue(f.Store.GetCurrentDisplayWorkspace(f.Owners, f.Owners.Capture(), fresh!, f.Id).Success);
    }

    private sealed class DisplayCounts10716 : IDisposable
    {
        private readonly List<string> stages = [];
        private readonly ActivityListener listener;
        internal DisplayCounts10716()
        {
            listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity => stages.Add(activity.OperationName)
            };
            ActivitySource.AddActivityListener(listener);
        }
        internal int Count(string stage) => stages.Count(value => value == stage);
        internal string Describe() => $"opens={Count("workspace-open")} sources={Count("record-rule-sources")} evaluations={Count("admission-evaluate")}";
        public void Dispose() => listener.Dispose();
    }
}
