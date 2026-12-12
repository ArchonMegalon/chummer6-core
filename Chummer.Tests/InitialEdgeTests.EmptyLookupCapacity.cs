using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Chummer.Application.Session;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Infrastructure.Files;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    [TestMethod]
    public async Task Empty_recovery_and_inspection_leave_capacity_for_another_owners_first_condition_operation()
    {
        using var fixture = new ConditionRecoveryFixture();
        var source = fixture.Source();
        var store = fixture.Store();
        var play = new DurableSessionPlayService(store, source);
        var lookupOwner = new OwnerScope("empty-lookup-owner");
        string root = Path.Combine(fixture.DirectoryPath, "session-play-v1");

        // Pure readers must also work before the shared lock file has ever been created.
        Assert.IsNull(await store.ForOwner(lookupOwner, "missing").GetAsync("missing-overlay"));
        Assert.IsNull(await store.ReplicaForOwner(lookupOwner, "missing").GetAsync("missing-overlay"));
        var firstLookup = play.InspectCharacterOperation(lookupOwner, "missing", EmptyLookupRequest("missing"));
        Assert.IsNull(firstLookup.Failure);
        Assert.AreEqual(SessionPlayLookupStatus.NotFound, firstLookup.Payload!.Status);
        Assert.IsFalse(Directory.Exists(root));

        for (int i = 0; i < SessionPlayLimits.MaxCharacters * 2 + 1; i++)
        {
            string id = "missing-" + i;
            var request = EmptyLookupRequest(id);
            var recovered = play.RecoverCharacterOperation(lookupOwner, id, request.OperationId!);
            Assert.AreEqual("operation-not-prepared", recovered.Failure?.Code, id);
            Assert.IsNull(recovered.Payload);
            var inspected = play.InspectCharacterOperation(lookupOwner, id, request);
            Assert.IsNull(inspected.Failure, inspected.Failure?.Code);
            Assert.AreEqual(SessionPlayLookupStatus.NotFound, inspected.Payload!.Status);
            Assert.IsNull(await store.ForOwner(lookupOwner, id).GetAsync(request.OverlayId));
            Assert.IsNull(await store.ReplicaForOwner(lookupOwner, id).GetAsync(request.OverlayId));
        }
        Assert.AreEqual(0, source.Reads, "A missing operation must not resolve current character authority.");
        Assert.AreEqual(0, Directory.EnumerateDirectories(root).Count());
        CollectionAssert.AreEqual(new[] { "writer.lock" }, Directory.GetFiles(root).Select(Path.GetFileName).ToArray());

        // Exercise the real SR5 source and #194 condition dispatch after the shared-quota misses.
        var requestAfterMisses = ConditionRequest(fixture.Dashboard(play), "first-after-misses", 2);
        Assert.IsNull(DispatchCondition(play, fixture.Id, requestAfterMisses, false));
        Assert.AreEqual(1, Directory.EnumerateDirectories(root).Count());
        var saved = fixture.Stored().Single().Result!;
        Assert.IsNull(saved.Failure);
        Assert.AreEqual(2, saved.Snapshot!.Play!.Condition5412!.Current.Physical);
        string journal = fixture.JournalBytes();

        var restarted = fixture.Play();
        var recoveredResult = restarted.RecoverCharacterOperation(OwnerScope.LocalSingleUser, fixture.Id, requestAfterMisses.OperationId!);
        Assert.IsNull(recoveredResult.Failure);
        Assert.AreEqual(Digest(saved), Digest(recoveredResult.Payload));
        Assert.IsNull(DispatchCondition(restarted, fixture.Id, requestAfterMisses, false));
        Assert.AreEqual(journal, fixture.JournalBytes(), "A completed operation must remain exact-once across restart.");
        Assert.AreEqual("operation-not-prepared",
            restarted.RecoverCharacterOperation(lookupOwner, fixture.Id, requestAfterMisses.OperationId!).Failure?.Code);
        Assert.AreEqual(1, Directory.EnumerateDirectories(root).Count(), "Another owner's lookup must not allocate a scope.");
    }

    [TestMethod]
    public void Empty_transaction_reads_all_histories_without_allocating_and_can_then_write()
    {
        using var journal = new EmptyLookupJournal();
        var origin = EmptyLookupOrigin();
        journal.Store().Execute(OwnerScope.LocalSingleUser, "runner", tx =>
        {
            Assert.IsNull(tx.ReadOrigin());
            Assert.AreEqual(0, tx.ReadOperations().Count);
            Assert.AreEqual(0, tx.ReadConditionTransfers().Count);
            Assert.AreEqual(0, tx.ReadNaturalRecoveries().Count);
            Assert.AreEqual(0, tx.ReadCalendarContinuations().Count);
            Assert.AreEqual(0, tx.ReadFocusContinuations7490().Count);
            Assert.IsFalse(tx.TryReplaceUnusedOrigin(origin, origin));
            Assert.AreEqual(0, Directory.EnumerateDirectories(journal.Root).Count());
            tx.CreateOrigin(origin);
            Assert.AreEqual(Digest(origin), Digest(tx.ReadOrigin()));
            return true;
        });
        Assert.AreEqual(1, Directory.EnumerateDirectories(journal.Root).Count());
        Assert.AreEqual(Digest(origin), journal.Store().Inspect(OwnerScope.LocalSingleUser, "runner", reader => Digest(reader!.ReadOrigin())));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void Empty_read_and_first_write_keep_competing_lookups_and_writers_exclusive(bool writeFirst, bool legacyCapacity)
    {
        using var journal = new EmptyLookupJournal();
        var owner = OwnerScope.LocalSingleUser;
        if (legacyCapacity) journal.FillLegacyScopes();
        var origin = EmptyLookupOrigin();
        var source = new ConditionFaultAuthority(origin.Authority, false);
        var competing = new DurableSessionPlayService(journal.Store(), source);
        journal.Store().Execute(owner, "runner", tx =>
        {
            Assert.IsNull(tx.ReadOrigin());
            if (writeFirst) tx.CreateOrigin(origin);
            // Separate store instances must contend even while the locked scope is still absent.
            Task.Run(() =>
            {
                Assert.AreEqual("journal-io-recover-original-operation",
                    competing.RecoverCharacterOperation(owner, "runner", "missing-operation").Failure?.Code);
                Assert.AreEqual("journal-io-recover-original-operation",
                    competing.InspectCharacterOperation(owner, "runner", EmptyLookupRequest("runner")).Failure?.Code);
                Assert.ThrowsExactly<IOException>(() => journal.Store().Execute(owner, "runner", other =>
                {
                    other.CreateOrigin(origin);
                    return true;
                }));
            }).WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            if (writeFirst) Assert.AreEqual(Digest(origin), Digest(tx.ReadOrigin()));
            else Assert.IsNull(tx.ReadOrigin());
            Assert.AreEqual(legacyCapacity ? SessionPlayLimits.MaxCharacters : writeFirst ? 1 : 0,
                Directory.EnumerateDirectories(journal.Root).Count());
            return true;
        });

        if (!writeFirst)
            journal.Store().Execute(owner, "runner", tx => { tx.CreateOrigin(origin); return true; });
        Assert.AreEqual(Digest(origin), journal.Store().Inspect(owner, "runner", reader => Digest(reader!.ReadOrigin())));
        Assert.AreEqual("operation-not-prepared", competing.RecoverCharacterOperation(owner, "runner", "missing-operation").Failure?.Code);
        var inspected = competing.InspectCharacterOperation(owner, "runner", EmptyLookupRequest("runner"));
        Assert.IsNull(inspected.Failure);
        Assert.AreEqual(SessionPlayLookupStatus.NotFound, inspected.Payload!.Status);
        Assert.AreEqual(0, source.Reads);
        Assert.AreEqual(legacyCapacity ? SessionPlayLimits.MaxCharacters : 1, Directory.EnumerateDirectories(journal.Root).Count());
    }

    [TestMethod]
    [DataRow("scope-file", "journal-io-recover-original-operation")]
    [DataRow("corrupt-origin", "journal-record-corrupt")]
    [DataRow("orphan-result", "journal-orphan-result")]
    public void Empty_lookup_does_not_hide_existing_storage_failures(string fault, string failure)
    {
        using var journal = new EmptyLookupJournal();
        var owner = OwnerScope.LocalSingleUser;
        journal.Store().Execute(owner, "runner", _ => true);
        string scope = journal.Scope(owner, "runner");
        string path = scope;
        if (fault != "scope-file")
        {
            Directory.CreateDirectory(scope);
            path = Path.Combine(scope, fault == "corrupt-origin" ? "origin.json" : "000001.result.json");
        }
        File.WriteAllText(path, "retained-invalid-record");
        var play = new DurableSessionPlayService(journal.Store(), new ConditionFaultAuthority(EmptyLookupOrigin().Authority, false));
        Assert.AreEqual(failure, play.RecoverCharacterOperation(owner, "runner", "missing-operation").Failure?.Code);
        Assert.AreEqual(failure, play.InspectCharacterOperation(owner, "runner", EmptyLookupRequest("runner")).Failure?.Code);
        Assert.AreEqual("retained-invalid-record", File.ReadAllText(path));
    }

    [TestMethod]
    public void Empty_lookup_refuses_a_dangling_scope_link()
    {
        if (OperatingSystem.IsWindows()) Assert.Inconclusive("Creating a symlink requires platform-specific privileges.");
        using var journal = new EmptyLookupJournal();
        var owner = OwnerScope.LocalSingleUser;
        journal.Store().Execute(owner, "runner", _ => true);
        string target = Path.Combine(journal.DirectoryPath, "absent-target");
        string scope = journal.Scope(owner, "runner");
        Directory.CreateSymbolicLink(scope, target);
        var play = new DurableSessionPlayService(journal.Store(), new ConditionFaultAuthority(EmptyLookupOrigin().Authority, false));
        Assert.AreEqual("journal-path-link-refused", play.RecoverCharacterOperation(owner, "runner", "missing-operation").Failure?.Code);
        Assert.AreEqual("journal-path-link-refused", play.InspectCharacterOperation(owner, "runner", EmptyLookupRequest("runner")).Failure?.Code);
        Assert.AreEqual(target, new DirectoryInfo(scope).LinkTarget);
        Assert.IsFalse(Directory.Exists(target));
    }

    [TestMethod]
    public void First_write_reclaims_one_legacy_empty_scope_and_reopens_a_saved_condition_operation_once()
    {
        using var fixture = new ConditionRecoveryFixture();
        var owner = OwnerScope.LocalSingleUser;
        string root = Path.Combine(fixture.DirectoryPath, "session-play-v1");
        string[] abandoned = Enumerable.Range(0, SessionPlayLimits.MaxCharacters)
            .Select(i => Path.Combine(root, Hash(JsonSerializer.Serialize(new[] { owner.NormalizedValue, "old-" + i }, Json)))).ToArray();
        foreach (string scope in abandoned) Directory.CreateDirectory(scope);
        var play = fixture.Play();
        Assert.AreEqual("operation-not-prepared", play.RecoverCharacterOperation(owner, fixture.Id, "missing-operation").Failure?.Code);
        Assert.IsTrue(abandoned.All(Directory.Exists), "An empty recovery must not reclaim a slot.");

        var request = ConditionRequest(fixture.Dashboard(play), "first-after-legacy-capacity", 2);
        Assert.IsNull(DispatchCondition(play, fixture.Id, request, false));
        Assert.AreEqual(SessionPlayLimits.MaxCharacters, Directory.EnumerateDirectories(root).Count());
        Assert.AreEqual(SessionPlayLimits.MaxCharacters - 1, abandoned.Count(Directory.Exists), "Only the required slot may be reclaimed.");
        var saved = fixture.Stored().Single().Result!;
        Assert.IsNull(saved.Failure);
        Assert.AreEqual(2, saved.Snapshot!.Play!.Condition5412!.Current.Physical);
        string bytes = fixture.JournalBytes();
        var reopened = fixture.Play();
        var recovered = reopened.RecoverCharacterOperation(owner, fixture.Id, request.OperationId!);
        Assert.IsNull(recovered.Failure);
        Assert.AreEqual(Digest(saved), Digest(recovered.Payload));
        Assert.IsNull(DispatchCondition(reopened, fixture.Id, request, false));
        Assert.AreEqual(bytes, fixture.JournalBytes(), "Reopening and replaying must retain the exact saved operation.");
        Assert.AreEqual(SessionPlayLimits.MaxCharacters - 1, abandoned.Count(Directory.Exists));
    }

    [TestMethod]
    public void First_write_still_enforces_character_capacity_for_saved_characters()
    {
        using var journal = new EmptyLookupJournal();
        var owner = OwnerScope.LocalSingleUser;
        for (int i = 0; i < SessionPlayLimits.MaxCharacters; i++)
        {
            string character = "old-" + i;
            string scope = journal.Scope(owner, character);
            Directory.CreateDirectory(scope);
            var origin = EmptyLookupOrigin(character);
            // Seed valid v1 records directly to keep the capacity fixture linear in size.
            File.WriteAllBytes(Path.Combine(scope, "origin.json"), JsonSerializer.SerializeToUtf8Bytes(
                new { Schema = "chummer.session.local-journal/v1", Digest = Digest(origin), Payload = origin }, Json));
        }
        var store = journal.Store();
        Assert.IsNull(store.Execute(owner, "runner", tx => tx.ReadOrigin()));
        var failure = Assert.ThrowsExactly<SessionPlayException>(() => store.Execute(owner, "runner", tx =>
        {
            tx.CreateOrigin(EmptyLookupOrigin());
            return true;
        }));
        Assert.AreEqual("character-storage-capacity-reached", failure.Failure.Code);
        Assert.IsFalse(Directory.Exists(journal.Scope(owner, "runner")));
        Assert.AreEqual(SessionPlayLimits.MaxCharacters, Directory.EnumerateDirectories(journal.Root).Count());
        for (int i = 0; i < SessionPlayLimits.MaxCharacters; i++)
        {
            string character = "old-" + i;
            Assert.AreEqual(Digest(EmptyLookupOrigin(character)), store.Inspect(owner, character, reader => Digest(reader!.ReadOrigin())));
        }
    }

    [TestMethod]
    public void First_write_reclaims_only_a_known_empty_scope_and_preserves_interrupted_bytes()
    {
        using var fixture = new ConditionRecoveryFixture();
        var owner = OwnerScope.LocalSingleUser;
        var request = ConditionRequest(fixture.Dashboard(), "interrupted-before-capacity", 2);
        var intent = new SessionPlayOperation(request.OperationId!,
            OperationDigest("apply", request.OverlayId, request.BaseCharacterVersion, request.Events, null),
            "apply", request.OverlayId, request.BaseCharacterVersion, request.Events, null, DateTimeOffset.UnixEpoch);
        fixture.Store().Execute(owner, fixture.Id, tx => tx.Prepare(intent));
        string root = Path.Combine(fixture.DirectoryPath, "session-play-v1");
        string interrupted = Directory.EnumerateDirectories(root).Single();
        File.WriteAllText(Path.Combine(interrupted, ".pending-retained.tmp"), "interrupted-publication");
        File.WriteAllText(Path.Combine(interrupted, "future-record"), "unknown-record");
        string before = fixture.JournalBytes();
        string[] unknown = Enumerable.Range(0, SessionPlayLimits.MaxCharacters - 2)
            .Select(i => Path.Combine(root, "unknown-scope-" + i)).ToArray();
        foreach (string directory in unknown) Directory.CreateDirectory(directory);
        string abandoned = Path.Combine(root, Hash("abandoned-legacy-scope"));
        Directory.CreateDirectory(abandoned);

        fixture.Store().Execute(owner, "runner", tx => { tx.CreateOrigin(EmptyLookupOrigin()); return true; });
        Assert.IsFalse(Directory.Exists(abandoned));
        Assert.IsTrue(unknown.All(Directory.Exists));
        Assert.AreEqual(SessionPlayLimits.MaxCharacters, Directory.EnumerateDirectories(root).Count());
        Assert.AreEqual(before, fixture.JournalBytes());
        Assert.IsNull(fixture.Stored().Single().Result);
        Assert.IsFalse(fixture.Store().Execute(owner, fixture.Id, tx => tx.CanProveNoWriteAttempted));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void First_write_does_not_reclaim_unknown_names_or_zero_byte_records(bool zeroByteRecords)
    {
        using var journal = new EmptyLookupJournal();
        for (int i = 0; i < SessionPlayLimits.MaxCharacters; i++)
        {
            string directory = zeroByteRecords ? journal.Scope(OwnerScope.LocalSingleUser, "old-" + i)
                : Path.Combine(journal.Root, "unknown-scope-" + i);
            Directory.CreateDirectory(directory);
            if (zeroByteRecords) File.WriteAllBytes(Path.Combine(directory, ".pending-empty.tmp"), []);
        }
        var failure = Assert.ThrowsExactly<SessionPlayException>(() => journal.Store().Execute(OwnerScope.LocalSingleUser, "runner", tx =>
        {
            tx.CreateOrigin(EmptyLookupOrigin());
            return true;
        }));
        Assert.AreEqual("character-storage-capacity-reached", failure.Failure.Code);
        Assert.AreEqual(SessionPlayLimits.MaxCharacters, Directory.EnumerateDirectories(journal.Root).Count());
        Assert.IsFalse(Directory.Exists(journal.Scope(OwnerScope.LocalSingleUser, "runner")));
        Assert.AreEqual(zeroByteRecords ? SessionPlayLimits.MaxCharacters : 0,
            Directory.EnumerateFiles(journal.Root, ".pending-empty.tmp", SearchOption.AllDirectories).Count());
    }

    [TestMethod]
    public void First_write_does_not_expand_recovery_beyond_the_exact_legacy_capacity()
    {
        using var journal = new EmptyLookupJournal();
        journal.FillLegacyScopes();
        Directory.CreateDirectory(journal.Scope(OwnerScope.LocalSingleUser, "over-capacity"));
        var failure = Assert.ThrowsExactly<SessionPlayException>(() => journal.Store().Execute(OwnerScope.LocalSingleUser, "runner", tx =>
        {
            tx.CreateOrigin(EmptyLookupOrigin());
            return true;
        }));
        Assert.AreEqual("character-storage-capacity-reached", failure.Failure.Code);
        Assert.AreEqual(SessionPlayLimits.MaxCharacters + 1, Directory.EnumerateDirectories(journal.Root).Count());
        Assert.IsFalse(Directory.Exists(journal.Scope(OwnerScope.LocalSingleUser, "runner")));
    }

    [TestMethod]
    [DataRow("nested")]
    [DataRow("scope-link")]
    [DataRow("dangling-link")]
    [DataRow("entry-link")]
    public void First_write_preserves_ambiguous_capacity_entries(string kind)
    {
        if (kind != "nested" && OperatingSystem.IsWindows()) Assert.Inconclusive("Creating a symlink requires platform-specific privileges.");
        using var journal = new EmptyLookupJournal();
        journal.FillLegacyScopes();
        string scope = journal.Scope(OwnerScope.LocalSingleUser, "old-0");
        string target = Path.Combine(journal.DirectoryPath, "link-target");
        string retained = Path.Combine(scope, "retained");
        if (kind == "nested") Directory.CreateDirectory(retained);
        else if (kind == "entry-link") File.CreateSymbolicLink(retained, target);
        else
        {
            Directory.Delete(scope);
            if (kind == "scope-link") Directory.CreateDirectory(target);
            Directory.CreateSymbolicLink(scope, target);
        }
        var failure = Assert.ThrowsExactly<SessionPlayException>(() => journal.Store().Execute(OwnerScope.LocalSingleUser, "runner", tx =>
        {
            tx.CreateOrigin(EmptyLookupOrigin());
            return true;
        }));
        Assert.AreEqual(kind == "nested" ? "unexpected-journal-subdirectory" : "journal-path-link-refused", failure.Failure.Code);
        for (int i = 1; i < SessionPlayLimits.MaxCharacters; i++)
            Assert.IsTrue(Directory.Exists(journal.Scope(OwnerScope.LocalSingleUser, "old-" + i)));
        if (kind == "nested") Assert.IsTrue(Directory.Exists(retained));
        else Assert.AreEqual(target, new FileInfo(kind == "entry-link" ? retained : scope).LinkTarget);
        Assert.IsFalse(Directory.Exists(journal.Scope(OwnerScope.LocalSingleUser, "runner")));
    }

    [TestMethod]
    public void First_write_preserves_inaccessible_capacity_without_changing_permissions()
    {
        if (OperatingSystem.IsWindows()) Assert.Inconclusive("Unix permission fixture.");
        using var journal = new EmptyLookupJournal();
        journal.FillLegacyScopes();
        string scope = journal.Scope(OwnerScope.LocalSingleUser, "old-0");
        var permissions = File.GetUnixFileMode(scope);
        try
        {
            File.SetUnixFileMode(scope, UnixFileMode.None);
            bool inaccessible = false;
            try { _ = Directory.EnumerateFileSystemEntries(scope).Any(); }
            catch (UnauthorizedAccessException) { inaccessible = true; }
            if (!inaccessible) Assert.Inconclusive("The executing identity can still inspect the restricted synthetic scope.");
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => journal.Store().Execute(OwnerScope.LocalSingleUser, "runner", tx =>
            {
                tx.CreateOrigin(EmptyLookupOrigin());
                return true;
            }));
            Assert.AreEqual(UnixFileMode.None, File.GetUnixFileMode(scope));
            Assert.AreEqual(SessionPlayLimits.MaxCharacters, Directory.EnumerateDirectories(journal.Root).Count());
            Assert.IsFalse(Directory.Exists(journal.Scope(OwnerScope.LocalSingleUser, "runner")));
        }
        finally { File.SetUnixFileMode(scope, permissions); }
    }

    private static SessionPatchRequest EmptyLookupRequest(string character)
        => new("missing-overlay", new(character, "1", "sr5", "runtime-1"), []) { OperationId = "missing-operation" };

    private static SessionPlayOrigin EmptyLookupOrigin(string character = "runner")
    {
        var authority = ReadbackAuthority1414();
        authority = authority with { Binding = authority.Binding with { Version = authority.Binding.Version with { CharacterId = character } } };
        return new(OverlayId(authority.Binding), authority, DateTimeOffset.UnixEpoch);
    }

    private sealed class EmptyLookupJournal : IDisposable
    {
        public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "chummer-empty-lookup-" + Guid.NewGuid().ToString("N"));
        public string Root => Path.Combine(DirectoryPath, "session-play-v1");
        public FileSessionLedgerStore Store() => new(DirectoryPath);
        public string Scope(OwnerScope owner, string character)
            => Path.Combine(Root, Hash(JsonSerializer.Serialize(new[] { owner.NormalizedValue, character }, Json)));
        public void FillLegacyScopes()
        {
            for (int i = 0; i < SessionPlayLimits.MaxCharacters; i++)
                Directory.CreateDirectory(Scope(OwnerScope.LocalSingleUser, "old-" + i));
        }
        public void Dispose()
        {
            if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, recursive: true);
        }
    }
}
