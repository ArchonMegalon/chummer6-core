using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Content;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class FileWorkspaceStoreRetainedRuleSourceTests
{
    private static readonly OwnerScope Owner = new("retained-rule-source-test");
    private static readonly CharacterWorkspaceId WorkspaceId = new("11111111111111111111111111111111");
    private const string ProfileId = "22222222-2222-2222-2222-222222222222";
    private const string FixtureVariable = "CHUMMER_RETAINED_SOURCES_FIXTURE";
    private static ICharacterFileQueries Queries() => new XmlCharacterFileQueries(new CharacterFileService());

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Selected_current_recovery_reuses_both_portable_captures_but_rechecks_live_bytes(bool damageSelected)
    {
        using var fixture = new Fixture();
        var historical = fixture.Publish();
        File.AppendAllText(fixture.SettingsPath, "\n");
        Assert.IsTrue(fixture.Resolver.TryCaptureRuleSources(Fixture.Character, out var changed));
        Assert.AreNotEqual(historical.CaptureDigest, changed!.IntegrityDigest);
        var queries = Queries();
        var current = fixture.Store.WithRetainedRuleSources(Owner, WorkspaceId, queries, [historical],
            scope => scope.PrepareAndPublish(new(changed, queries)).Reference);
        FileWorkspaceStore.RetainedRuleSourceWorkspace Open() => new(fixture.Store, Owner,
            WorkspaceId, historical.IncarnationId, queries, [historical, current],
            observationOnly: true, displayCaptureDigest: current.CaptureDigest);
        using var recovery = Open();
        Assert.IsTrue(recovery.TryRecoverRuleSourceCapture(historical.CaptureDigest, out var before));
        Assert.IsTrue(recovery.TryRecoverRuleSourceCapture(current.CaptureDigest, out var selected));
        Assert.AreNotSame(before, selected);
        Assert.IsTrue(recovery.ValidateRetainedRuleSources());
        Assert.IsTrue(recovery.TryRecoverRuleSourceCapture(historical.CaptureDigest, out var beforeAgain));
        Assert.IsTrue(recovery.TryRecoverRuleSourceCapture(current.CaptureDigest, out var selectedAgain));
        Assert.AreSame(before, beforeAgain);
        Assert.AreSame(selected, selectedAgain);

        var damaged = damageSelected ? current : historical;
        string path = fixture.Artifact(damaged);
        byte[] original = File.ReadAllBytes(path);
        DateTime modified = File.GetLastWriteTimeUtc(path);
        byte[] different = original.ToArray();
        different[different.Length / 2] ^= 1;
        File.WriteAllBytes(path, different);
        File.SetLastWriteTimeUtc(path, modified);
        Assert.IsFalse(recovery.TryRecoverRuleSourceCapture(damaged.CaptureDigest, out _));
        Assert.IsFalse(recovery.ValidateRetainedRuleSources());
        File.WriteAllBytes(path, original);
        Assert.IsTrue(recovery.ValidateRetainedRuleSources());

        recovery.Dispose();
        Assert.IsFalse(recovery.TryRecoverRuleSourceCapture(historical.CaptureDigest, out _));
        Assert.IsFalse(recovery.ValidateRetainedRuleSources());
        using var reopened = Open();
        Assert.IsTrue(reopened.TryRecoverRuleSourceCapture(historical.CaptureDigest, out var freshBefore));
        Assert.IsTrue(reopened.TryRecoverRuleSourceCapture(current.CaptureDigest, out var freshSelected));
        Assert.AreNotSame(before, freshBefore);
        Assert.AreNotSame(selected, freshSelected);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Repeated_history_scans_reuse_three_portable_captures_only_in_one_recovery(bool selected)
    {
        using var fixture = new Fixture();
        var original = fixture.Publish();
        var queries = Queries();
        CharacterCreationRetainedRuleSourceReference Next()
        {
            File.AppendAllText(fixture.SettingsPath, "\n");
            Assert.IsTrue(fixture.Resolver.TryCaptureRuleSources(Fixture.Character, out var changed));
            return fixture.Store.WithRetainedRuleSources(Owner, WorkspaceId, queries, [original],
                scope => scope.PrepareAndPublish(new(changed!, queries)).Reference);
        }

        var first = Next();
        var second = Next();
        var extra = Next();
        CharacterCreationRetainedRuleSourceReference[] history = [original, first, second, extra];
        Assert.AreEqual(4, history.Select(x => x.CaptureDigest).Distinct().Count());
        FileWorkspaceStore.RetainedRuleSourceWorkspace Open() => new(fixture.Store, Owner,
            WorkspaceId, original.IncarnationId, queries, history,
            observationOnly: true, displayCaptureDigest: selected ? second.CaptureDigest : null);
        using var recovery = Open();
        CharacterCreationRuleSourceCapture Read(CharacterCreationRetainedRuleSourceReference reference)
        {
            Assert.IsTrue(recovery.TryRecoverRuleSourceCapture(reference.CaptureDigest, out var capture));
            return capture!;
        }

        var initial = history.Select(Read).ToArray();
        Assert.IsTrue(recovery.ValidateRetainedRuleSources());
        for (int i = 0; i < 3; i++)
            Assert.AreSame(initial[i], Read(history[i]));
        Assert.AreNotSame(initial[3], Read(extra), "Later history must not grow the retained set.");

        string path = fixture.Artifact(first);
        byte[] bytes = File.ReadAllBytes(path);
        DateTime modified = File.GetLastWriteTimeUtc(path);
        try
        {
            byte[] different = bytes.ToArray();
            different[different.Length / 2] ^= 1;
            File.WriteAllBytes(path, different);
            File.SetLastWriteTimeUtc(path, modified);
            Assert.IsFalse(recovery.TryRecoverRuleSourceCapture(first.CaptureDigest, out _));
            Assert.IsFalse(recovery.ValidateRetainedRuleSources());
        }
        finally
        {
            File.WriteAllBytes(path, bytes);
            File.SetLastWriteTimeUtc(path, modified);
        }
        recovery.Dispose();
        Assert.IsFalse(recovery.TryRecoverRuleSourceCapture(original.CaptureDigest, out _));
        using var reopened = Open();
        Assert.IsTrue(reopened.TryRecoverRuleSourceCapture(original.CaptureDigest, out var next));
        Assert.AreNotSame(initial[0], next);
    }

    [TestMethod]
    public void Nested_current_recovery_borrows_only_the_selected_capture_within_its_read_lifetime()
    {
        using var fixture = new Fixture();
        var historical = fixture.Publish();
        File.AppendAllText(fixture.SettingsPath, "\n");
        // Current environment admission requires the compatibility profile and required package digest.
        Assert.IsTrue(fixture.Resolver.TryCaptureChummer5aRuleSources(Fixture.Character, out var changed, out _));
        Assert.AreNotEqual(historical.CaptureDigest, changed!.IntegrityDigest);
        var queries = Queries();
        var current = fixture.RetainCurrentForObservation(queries, historical, changed);
        FileWorkspaceStore.RetainedRuleSourceWorkspace Open(
            PrivateCurrentRuleEnvironmentAdmission.CurrentReadEvaluation? read = null) => new(fixture.Store, Owner,
            WorkspaceId, historical.IncarnationId, queries, [historical, current],
            observationOnly: true, displayCaptureDigest: current.CaptureDigest, decodedRead8168: read);
        using var recovery = Open();
        Assert.IsTrue(recovery.TryRecoverRuleSourceCapture(historical.CaptureDigest, out var before));
        Assert.IsTrue(recovery.TryRecoverRuleSourceCapture(current.CaptureDigest, out var selected));
        Assert.AreNotSame(changed, selected, "The lender must use its recovered display slot.");
        using var read = fixture.CreateCurrentRead(queries, selected!);
        // This recovery does not opt into condition-history lending. Register only
        // its selected capture in the display read's independent, lifetime-bound cache.
        Assert.IsNull(recovery.LendCurrentCaptureTo(read));
        read.RememberDecodedCapture8168(Owner.NormalizedValue, WorkspaceId, queries, current,
            File.ReadAllBytes(fixture.Artifact(current)), selected!);

        using var borrower = Open(read);
        Assert.IsTrue(borrower.TryRecoverRuleSourceCapture(historical.CaptureDigest, out var borrowedBefore));
        Assert.IsTrue(borrower.TryRecoverRuleSourceCapture(current.CaptureDigest, out var borrowedSelected));
        Assert.AreNotSame(before, borrowedBefore, "Historical captures must stay local to each recovery.");
        Assert.AreSame(selected, borrowedSelected, "The nested recovery must reuse the actual current capture.");
        Assert.IsTrue(borrower.ValidateRetainedRuleSources());

        read.Dispose();
        Assert.IsFalse(borrower.TryRecoverRuleSourceCapture(current.CaptureDigest, out _));
        Assert.IsFalse(borrower.ValidateRetainedRuleSources());
        Assert.IsTrue(recovery.TryRecoverRuleSourceCapture(historical.CaptureDigest, out var independentBefore));
        Assert.IsTrue(recovery.TryRecoverRuleSourceCapture(current.CaptureDigest, out var independentSelected));
        Assert.AreSame(before, independentBefore);
        Assert.AreSame(selected, independentSelected);
        Assert.IsTrue(recovery.ValidateRetainedRuleSources());

        borrower.Dispose();
        recovery.Dispose();
        using var fresh = Open();
        Assert.IsTrue(fresh.TryRecoverRuleSourceCapture(historical.CaptureDigest, out var freshBefore));
        Assert.IsTrue(fresh.TryRecoverRuleSourceCapture(current.CaptureDigest, out var freshSelected));
        Assert.AreNotSame(before, freshBefore);
        Assert.AreNotSame(borrowedBefore, freshBefore);
        Assert.AreNotSame(selected, freshSelected, "A new operation must decode its own current capture.");
        using var freshRead = fixture.CreateCurrentRead(queries, freshSelected!);
        freshRead.RememberDecodedCapture8168(Owner.NormalizedValue, WorkspaceId, queries, current,
            File.ReadAllBytes(fixture.Artifact(current)), freshSelected!);
        using var freshBorrower = Open(freshRead);
        Assert.IsTrue(freshBorrower.TryRecoverRuleSourceCapture(current.CaptureDigest, out var freshBorrowed));
        Assert.AreSame(freshSelected, freshBorrowed);
        Assert.AreNotSame(selected, freshBorrowed);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Nested_current_recovery_stays_invalid_after_same_length_and_timestamp_tamper_is_restored(bool damageSelected)
    {
        using var fixture = new Fixture();
        var historical = fixture.Publish();
        File.AppendAllText(fixture.SettingsPath, "\n");
        // Current environment admission requires the compatibility profile and required package digest.
        Assert.IsTrue(fixture.Resolver.TryCaptureChummer5aRuleSources(Fixture.Character, out var changed, out _));
        Assert.AreNotEqual(historical.CaptureDigest, changed!.IntegrityDigest);
        var queries = Queries();
        var current = fixture.RetainCurrentForObservation(queries, historical, changed);
        FileWorkspaceStore.RetainedRuleSourceWorkspace Open(
            PrivateCurrentRuleEnvironmentAdmission.CurrentReadEvaluation? read = null) => new(fixture.Store, Owner,
            WorkspaceId, historical.IncarnationId, queries, [historical, current],
            observationOnly: true, displayCaptureDigest: current.CaptureDigest, decodedRead8168: read);
        using var recovery = Open();
        Assert.IsTrue(recovery.TryRecoverRuleSourceCapture(historical.CaptureDigest, out _));
        Assert.IsTrue(recovery.TryRecoverRuleSourceCapture(current.CaptureDigest, out var selected));
        using var read = fixture.CreateCurrentRead(queries, selected!);
        read.RememberDecodedCapture8168(Owner.NormalizedValue, WorkspaceId, queries, current,
            File.ReadAllBytes(fixture.Artifact(current)), selected!);
        using var borrower = Open(read);
        Assert.IsTrue(borrower.TryRecoverRuleSourceCapture(historical.CaptureDigest, out _));
        Assert.IsTrue(borrower.TryRecoverRuleSourceCapture(current.CaptureDigest, out var borrowedSelected));
        Assert.AreSame(selected, borrowedSelected);

        var damaged = damageSelected ? current : historical;
        string path = fixture.Artifact(damaged);
        byte[] original = File.ReadAllBytes(path);
        DateTime modified = File.GetLastWriteTimeUtc(path);
        byte[] different = original.ToArray();
        different[different.Length / 2] ^= 1;
        try
        {
            File.WriteAllBytes(path, different);
            File.SetLastWriteTimeUtc(path, modified);
            Assert.AreEqual(original.LongLength, new FileInfo(path).Length);
            Assert.AreEqual(modified, File.GetLastWriteTimeUtc(path));
            Assert.IsFalse(borrower.TryRecoverRuleSourceCapture(damaged.CaptureDigest, out _));
            Assert.IsFalse(borrower.ValidateRetainedRuleSources());
        }
        finally
        {
            File.WriteAllBytes(path, original);
            File.SetLastWriteTimeUtc(path, modified);
        }

        Assert.IsFalse(borrower.TryRecoverRuleSourceCapture(damaged.CaptureDigest, out _),
            "Restoring the original bytes must not revive the invalidated read.");
        Assert.IsFalse(borrower.TryRecoverRuleSourceCapture(current.CaptureDigest, out _));
        Assert.IsFalse(borrower.ValidateRetainedRuleSources());
        Assert.IsTrue(recovery.ValidateRetainedRuleSources(), "The independent recovery must remain usable.");
        Assert.IsTrue(recovery.TryRecoverRuleSourceCapture(current.CaptureDigest, out var independentSelected));
        Assert.AreSame(selected, independentSelected);
        using var fresh = Open();
        Assert.IsTrue(fresh.ValidateRetainedRuleSources());
        Assert.IsTrue(fresh.TryRecoverRuleSourceCapture(current.CaptureDigest, out var freshSelected));
        Assert.AreNotSame(selected, freshSelected);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Nested_condition_recovery_borrows_the_live_loan_and_retires_both_sides_on_tamper(bool damageSelected)
    {
        using var fixture = new Fixture();
        var historical = fixture.Publish();
        File.AppendAllText(fixture.SettingsPath, "\n");
        Assert.IsTrue(fixture.Resolver.TryCaptureChummer5aRuleSources(Fixture.Character, out var changed, out _));
        Assert.AreNotEqual(historical.CaptureDigest, changed!.IntegrityDigest);
        var queries = Queries();
        var current = fixture.RetainCurrentForObservation(queries, historical, changed);
        using var recovery = new FileWorkspaceStore.RetainedRuleSourceWorkspace(fixture.Store, Owner, WorkspaceId,
            historical.IncarnationId, queries, [historical, current], observationOnly: true,
            displayCaptureDigest: current.CaptureDigest, conditionHistoryReuse: true);
        Assert.IsTrue(recovery.TryRecoverRuleSourceCapture(historical.CaptureDigest, out var before));
        Assert.IsTrue(recovery.TryRecoverRuleSourceCapture(current.CaptureDigest, out var selected));
        using var read = fixture.CreateCurrentRead(queries, selected!);
        using var loan = recovery.LendCurrentCaptureTo(read);
        Assert.IsNotNull(loan);
        Assert.AreSame(loan, read.ConditionLoan);
        using var borrower = new FileWorkspaceStore.RetainedRuleSourceWorkspace(fixture.Store, Owner, WorkspaceId,
            historical.IncarnationId, queries, [historical, current], observationOnly: true,
            displayCaptureDigest: current.CaptureDigest, decodedRead8168: read, conditionReadLoan: read.ConditionLoan);
        Assert.IsTrue(borrower.TryRecoverRuleSourceCapture(historical.CaptureDigest, out var borrowedBefore));
        Assert.IsTrue(borrower.TryRecoverRuleSourceCapture(current.CaptureDigest, out var borrowedSelected));
        Assert.AreSame(before, borrowedBefore);
        Assert.AreSame(selected, borrowedSelected);

        var damaged = damageSelected ? current : historical;
        string path = fixture.Artifact(damaged);
        byte[] original = File.ReadAllBytes(path);
        DateTime modified = File.GetLastWriteTimeUtc(path);
        byte[] different = original.ToArray();
        different[different.Length / 2] ^= 1;
        try
        {
            File.WriteAllBytes(path, different);
            File.SetLastWriteTimeUtc(path, modified);
            Assert.AreEqual(original.LongLength, new FileInfo(path).Length);
            Assert.AreEqual(modified, File.GetLastWriteTimeUtc(path));
            Assert.IsFalse(borrower.TryRecoverRuleSourceCapture(damaged.CaptureDigest, out _));
            Assert.IsNull(read.ConditionLoan);
        }
        finally
        {
            File.WriteAllBytes(path, original);
            File.SetLastWriteTimeUtc(path, modified);
        }
        Assert.IsFalse(recovery.ValidateRetainedRuleSources());
        Assert.IsFalse(borrower.ValidateRetainedRuleSources());
        using var fresh = new FileWorkspaceStore.RetainedRuleSourceWorkspace(fixture.Store, Owner, WorkspaceId,
            historical.IncarnationId, queries, [historical, current], observationOnly: true,
            displayCaptureDigest: current.CaptureDigest, conditionHistoryReuse: true);
        Assert.IsTrue(fresh.ValidateRetainedRuleSources());
        Assert.IsTrue(fresh.TryRecoverRuleSourceCapture(current.CaptureDigest, out var freshSelected));
        Assert.AreNotSame(selected, freshSelected);
    }

    [TestMethod]
    public void Immutable_roundtrip_recovers_private_settings_and_custom_rules_without_original_sources()
    {
        using var fixture = new Fixture();
        byte[] expected = fixture.Execution.ExportPrivateInputs();
        Assert.IsTrue(expected.AsSpan().IndexOf(File.ReadAllBytes(fixture.SettingsPath)) >= 0);
        Assert.IsTrue(expected.AsSpan().IndexOf(File.ReadAllBytes(fixture.CustomPath)) >= 0);
        var reference = fixture.Publish();
        Directory.Delete(fixture.SourceRoot, recursive: true);
        Assert.IsNull(fixture.Resolver.TryCreateContext(Fixture.Character));
        // A new store object is useful coverage, but is NOT the fresh-process test below.
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.StateRoot);
        AssertRecovered(cold, reference, fixture.PolicyDigest, expected);
        if (!OperatingSystem.IsWindows())
        {
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(fixture.Artifact(reference)));
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(Path.GetDirectoryName(fixture.Artifact(reference))!));
        }
    }

    [TestMethod]
    public void Identical_existing_artifact_is_validated_and_never_overwritten()
    {
        using var fixture = new Fixture();
        var reference = fixture.Publish();
        string path = fixture.Artifact(reference);
        var timestamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, timestamp);
        timestamp = File.GetLastWriteTimeUtc(path);
        Assert.AreEqual(reference, fixture.Publish());
        Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(path));
        CollectionAssert.AreEqual(fixture.Execution.ExportPrivateInputs(), File.ReadAllBytes(path));
    }

    [TestMethod]
    public void Cached_read_and_recovery_revalidate_same_length_tampering()
    {
        using var fixture = new Fixture();
        var reference = fixture.Publish();
        fixture.Store.WithRetainedRuleSources(Owner, WorkspaceId, Queries(), [reference], scope =>
        {
            Assert.IsTrue(scope.TryRecoverRuleSources(reference.CaptureDigest, out _));
            string path = fixture.Artifact(reference);
            var timestamp = File.GetLastWriteTimeUtc(path);
            byte[] bytes = File.ReadAllBytes(path);
            bytes[^1] ^= 1;
            File.WriteAllBytes(path, bytes);
            File.SetLastWriteTimeUtc(path, timestamp);
            Assert.IsFalse(scope.ValidateRetainedRuleSources());
            Assert.IsFalse(scope.TryRecoverRuleSources(reference.CaptureDigest, out var rejected));
            Assert.IsNull(rejected);
            ExpectRejected(() => scope.PrepareAndPublish(fixture.Execution));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
            return true;
        });
    }

    [TestMethod]
    public void Matching_digest_and_length_do_not_authorize_a_non_capture_payload()
    {
        using var fixture = new Fixture();
        var reference = fixture.Publish();
        byte[] malformed = new byte[checked((int)reference.ByteLength)];
        var forged = reference with { CaptureDigest = RetainedCharacterRuleSourceInputs.Digest(malformed) };
        File.WriteAllBytes(fixture.Artifact(forged), malformed);
        ExpectRejected(() => fixture.Recover(forged));
        fixture.Recover(reference);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("truncated")]
    [DataRow("oversized")]
    public void Missing_truncated_and_oversized_artifacts_fail_closed(string damage)
    {
        using var fixture = new Fixture();
        var reference = fixture.Publish();
        string path = fixture.Artifact(reference);
        if (damage == "missing") File.Delete(path);
        else
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write);
            stream.SetLength(damage == "truncated" ? reference.ByteLength - 1
                : (long)RetainedCharacterRuleSourceInputs.MaximumArchiveBytes + 1);
        }
        ExpectRejected(() => fixture.Recover(reference));
    }

    [TestMethod]
    [DataRow("owner")]
    [DataRow("workspace")]
    [DataRow("incarnation")]
    [DataRow("schema")]
    [DataRow("length")]
    [DataRow("digest-path")]
    [DataRow("workspace-path")]
    public void Foreign_or_malformed_references_never_select_a_file(string mismatch)
    {
        using var fixture = new Fixture();
        var reference = fixture.Publish();
        var changed = mismatch switch
        {
            "owner" => reference with { OwnerBinding = OwnerScopedStatePath.BuildOwnerComponent(new("foreign")) },
            "workspace" => reference with { WorkspaceId = "other-workspace" },
            "incarnation" => reference with { IncarnationId = Guid.NewGuid().ToString("N") },
            "schema" => reference with { SchemaVersion = 2 },
            "length" => reference with { ByteLength = (long)RetainedCharacterRuleSourceInputs.MaximumArchiveBytes + 1 },
            "digest-path" => reference with { CaptureDigest = "sha256:../../outside" },
            _ => reference with { WorkspaceId = "../outside" }
        };
        ExpectRejected(() => fixture.Recover(changed));
        fixture.Recover(reference);
    }

    [TestMethod]
    public void Real_foreign_owner_and_recreated_workspace_cannot_recover_the_old_reference()
    {
        using var fixture = new Fixture();
        var reference = fixture.Publish();
        var foreign = new OwnerScope("foreign");
        Assert.IsTrue(fixture.Store.CreateWorkspaceDocument(foreign, WorkspaceId,
            new(Fixture.Character, RulesetDefaults.Sr5)).Success);
        ExpectRejected(() => fixture.Store.WithRetainedRuleSources(foreign, WorkspaceId, Queries(), [reference], _ => true));
        var prior = fixture.Store.Get(Owner, WorkspaceId).Value!;
        Assert.IsTrue(fixture.Store.Delete(Owner, WorkspaceId, prior.ContentRevision).Success);
        Assert.IsTrue(fixture.Store.CreateWorkspaceDocument(Owner, WorkspaceId,
            new(Fixture.Character, RulesetDefaults.Sr5)).Success);
        ExpectRejected(() => fixture.Recover(reference));
        Assert.IsTrue(File.Exists(fixture.Artifact(reference)), "Old-incarnation artifacts are retained, not collected by age.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Symlinked_artifact_or_directory_is_rejected(bool directory)
    {
        if (OperatingSystem.IsWindows()) { Assert.Inconclusive("Requires a symlink-capable test account."); return; }
        using var fixture = new Fixture();
        var reference = fixture.Publish();
        string path = directory ? Path.GetDirectoryName(fixture.Artifact(reference))! : fixture.Artifact(reference);
        string moved = Path.Combine(fixture.Root, "outside-owner-scope");
        if (directory)
        {
            Directory.Move(path, moved);
            Directory.CreateSymbolicLink(path, moved);
        }
        else
        {
            File.Move(path, moved);
            File.CreateSymbolicLink(path, moved);
        }
        try
        {
            ExpectRejected(() => fixture.Recover(reference));
            ExpectRejected(() => fixture.Publish());
        }
        finally
        {
            if (directory) { Directory.Delete(path); Directory.Move(moved, path); }
            else { File.Delete(path); File.Move(moved, path); }
        }
    }

    [TestMethod]
    public void Selected_sourcebooks_with_diagnostics_and_no_native_v4_execution_cannot_be_retained()
    {
        using var fixture = new Fixture();
        var historical = fixture.Publish();
        string shippedData = Path.Combine(CharacterCreationFinalizationServiceTests.ReadyContext.FindCoreRoot(),
            "Chummer", "data");
        // Complete export also captures the vehicle workshop, whose policy fields
        // are absent from the small retention fixture. Use the shipped full profile,
        // retaining the private identity/selection and its existing amendment.
        var settings = XDocument.Load(fixture.SettingsPath);
        var privateProfile = settings.Root!.Element("settings")!.Element("setting")!;
        var completeProfile = new XElement(XDocument.Load(Path.Combine(shippedData,
            CharacterCreationBootstrapProfiles.SettingsSourceFile(CharacterCreationBootstrapProfiles.PrioritySettingsProfileId)))
            .Root!.Element("settings")!.Elements("setting").Single(row =>
                row.Element("id")!.Value == CharacterCreationBootstrapProfiles.PrioritySettingsProfileId));
        completeProfile.Element("id")!.Value = ProfileId;
        completeProfile.Element("customdatadirectorynames")!.ReplaceWith(
            new XElement(privateProfile.Element("customdatadirectorynames")!));
        privateProfile.ReplaceWith(completeProfile);
        settings.Save(fixture.SettingsPath);
        foreach (string source in Directory.EnumerateFiles(shippedData, "*.xml"))
            if (!string.Equals(Path.GetFileName(source), Path.GetFileName(fixture.SettingsPath), StringComparison.OrdinalIgnoreCase))
                File.Copy(source, Path.Combine(Path.GetDirectoryName(fixture.SettingsPath)!, Path.GetFileName(source)));
        var exporter = (FileSystemCharacterSourceDataResolver)fixture.Resolver.ForCompleteSourceExport();
        Assert.IsTrue(exporter.TryCaptureChummer5aRuleSources(Fixture.Character,
            Chummer5aLegacyImportCompatibility.ProfileV3, out var imported, out var diagnostics),
            JsonSerializer.Serialize(diagnostics));
        var replay = (FileSystemCharacterSourceDataResolver)imported!.CreateReplayResolver();
        Assert.IsTrue(replay.TryCaptureSourcebookRuleSources(Fixture.Character, out var selected));
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(selected!.ExportPrivateInputs(),
            selected.IntegrityDigest, out var restored));
        Assert.IsNotNull(restored!.SourcebookSelection);
        Assert.IsTrue(restored.SourcebookSelection.IsValid());
        Assert.AreEqual(Chummer5aLegacyImportCompatibility.ProfileV3, restored.CompatibilityProfile);
        CollectionAssert.AreEquivalent(new[] { "chummer5a-import.selected-effects-unverified",
            "chummer5a-import.amend-semantics-unverified" },
            restored.CompatibilityDiagnostics.Select(row => row.MessageKey).ToArray());
        Assert.IsTrue(restored.CompatibilityDiagnostics.All(row => row.Severity == RulePackResolutionSeverityLevels.Warning),
            JsonSerializer.Serialize(restored.CompatibilityDiagnostics));
        Assert.IsNull(restored.CreateExecutionResolution());
        Assert.IsNull(restored.CreateExecutionResolution(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4));
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.CanRetainExecutionCapture(restored));

        var before = Directory.EnumerateFiles(fixture.StateRoot, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        var queries = Queries();
        fixture.Store.WithRetainedRuleSources(Owner, WorkspaceId, queries, [historical], scope =>
        {
            ExpectRejected(() => scope.RetainAdmittedCapture(new(restored, queries), restored.IntegrityDigest));
            CollectionAssert.AreEqual(new[] { historical }, scope.SnapshotReferences());
            Assert.IsTrue(scope.ValidateRetainedRuleSources());
            return true;
        });
        CollectionAssert.AreEquivalent(before.Keys.ToArray(),
            Directory.EnumerateFiles(fixture.StateRoot, "*", SearchOption.AllDirectories).ToArray());
        foreach (var file in before)
            CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(file.Key));
        fixture.Recover(historical);
    }

    [TestMethod]
    public void Selected_sourcebooks_with_diagnostics_and_only_generic_v4_execution_cannot_be_retained()
    {
        using var fixture = new Fixture();
        var historical = fixture.Publish();
        // The shipped Sum-to-Ten profile selects the native package, but only Priority has native Complete execution.
        string coreRoot = CharacterCreationFinalizationServiceTests.ReadyContext.FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(coreRoot, coreRoot, null));
        var queries = Queries();
        var sourceStore = new FileWorkspaceStore(Path.Combine(fixture.Root, "selected-source-workspace"));
        var codec = new Sr5WorkspaceCodec(queries,
            new XmlCharacterSectionQueries(new CharacterSectionService(resolver)),
            new XmlCharacterMetadataCommands(new CharacterFileService()));
        var created = new CharacterCreationBootstrapService(sourceStore,
            new RulesetWorkspaceCodecResolver([codec]), queries, resolver).Create(new(
                CharacterCreationBootstrapSchemas.RequestV1,
                CharacterCreationBootstrapStages.AwaitingFoundationSelection,
                RulesetDefaults.Sr5, "Selected Sum-to-Ten", "RetainedSources",
                CharacterCreationBuildMethods.SumToTen, NativeSr5CreationProfiles.SumToTen));
        Assert.AreEqual(CharacterCreationBootstrapOutcomes.Success, created.Outcome, string.Join(",", created.Blockers));
        string character = sourceStore.Get(created.Value!.WorkspaceId).Value!.Document.Content;
        var exporter = (FileSystemCharacterSourceDataResolver)resolver.ForCompleteSourceExport();
        Assert.IsTrue(exporter.TryCaptureChummer5aRuleSources(character,
            Chummer5aLegacyImportCompatibility.ProfileV3, out var imported, out var diagnostics),
            JsonSerializer.Serialize(diagnostics));
        var replay = (FileSystemCharacterSourceDataResolver)imported!.CreateReplayResolver();
        Assert.IsTrue(replay.TryCaptureSourcebookRuleSources(character, out var selected));
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(selected!.ExportPrivateInputs(),
            selected.IntegrityDigest, out var restored));
        Assert.IsNotNull(restored!.SourcebookSelection);
        Assert.IsTrue(restored.SourcebookSelection.IsValid());
        Assert.AreEqual(Chummer5aLegacyImportCompatibility.ProfileV3, restored.CompatibilityProfile);
        CollectionAssert.AreEquivalent(new[] { "chummer5a-import.selected-effects-unverified",
            "chummer5a-import.amend-semantics-unverified" },
            restored.CompatibilityDiagnostics.Select(row => row.MessageKey).ToArray());
        Assert.IsTrue(restored.CompatibilityDiagnostics.All(row => row.Severity == RulePackResolutionSeverityLevels.Warning),
            JsonSerializer.Serialize(restored.CompatibilityDiagnostics));
        Assert.IsNull(restored.CreateExecutionResolution());
        var resolution = restored.CreateExecutionResolution(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4);
        Assert.IsNotNull(resolution);
        Assert.IsTrue(resolution.EnableCandidateSourcebookSelection());
        Assert.IsFalse(resolution.EnableCompleteSkillCapSourceExecution());
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.CanRetainExecutionCapture(restored));

        var before = Directory.EnumerateFiles(fixture.StateRoot, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        fixture.Store.WithRetainedRuleSources(Owner, WorkspaceId, queries, [historical], scope =>
        {
            ExpectRejected(() => scope.RetainAdmittedCapture(new(restored, queries), restored.IntegrityDigest));
            CollectionAssert.AreEqual(new[] { historical }, scope.SnapshotReferences());
            Assert.IsTrue(scope.ValidateRetainedRuleSources());
            return true;
        });
        CollectionAssert.AreEquivalent(before.Keys.ToArray(),
            Directory.EnumerateFiles(fixture.StateRoot, "*", SearchOption.AllDirectories).ToArray());
        foreach (var file in before)
            CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(file.Key));
        fixture.Recover(historical);
    }

    [TestMethod]
    public void Failure_after_byte_flush_leaves_record_unchanged_and_no_published_reference()
    {
        var fault = new PublicationFault();
        using var fixture = new Fixture(fault: fault);
        byte[] before = File.ReadAllBytes(fixture.RecordPath);
        fault.Stage = FileWorkspaceStoreFaultStage.AfterTempFileFlushed;
        ExpectRejected(() => fixture.Publish());
        CollectionAssert.AreEqual(before, File.ReadAllBytes(fixture.RecordPath));
        Assert.IsFalse(Directory.EnumerateFiles(fixture.StateRoot, "*.bin", SearchOption.AllDirectories).Any());
        Assert.AreEqual(1, Directory.EnumerateFiles(fixture.StateRoot, ".pending-*", SearchOption.AllDirectories).Count());
        fault.Stage = null;
        var reference = fixture.Publish();
        fixture.Recover(reference);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(fixture.RecordPath));
    }

    [TestMethod]
    public void Post_rename_uncertainty_is_reconciled_by_identity_without_record_mutation()
    {
        var fault = new PublicationFault();
        using var fixture = new Fixture(fault: fault);
        byte[] before = File.ReadAllBytes(fixture.RecordPath);
        fault.Stage = FileWorkspaceStoreFaultStage.AfterTargetReplaced;
        var reference = fixture.Publish();
        Assert.AreEqual(1, fault.Failures);
        fixture.Recover(reference);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(fixture.RecordPath));
        Assert.AreEqual(1, Directory.EnumerateFiles(fixture.StateRoot, "*.bin", SearchOption.AllDirectories).Count());
    }

    [TestMethod]
    public void Recovery_port_expires_with_lease_and_unlisted_digests_are_not_admitted()
    {
        using var fixture = new Fixture();
        var reference = fixture.Publish();
        ICharacterCreationRuleSourceRecovery? escaped = null;
        fixture.Store.WithRetainedRuleSources(Owner, WorkspaceId, Queries(), [], scope =>
        {
            escaped = scope;
            Assert.IsFalse(scope.TryRecoverRuleSources(reference.CaptureDigest, out _));
            return true;
        });
        Assert.IsFalse(escaped!.ValidateRetainedRuleSources());
        Assert.IsFalse(escaped.TryRecoverRuleSources(reference.CaptureDigest, out _));
        var supplied = new List<CharacterCreationRetainedRuleSourceReference> { reference };
        fixture.Store.WithRetainedRuleSources(Owner, WorkspaceId, Queries(), supplied, scope =>
        {
            supplied.Clear();
            Assert.IsTrue(scope.TryRecoverRuleSources(reference.CaptureDigest, out var restored));
            byte[] mutated = restored!.ExportPrivateInputs();
            Array.Fill(mutated, (byte)0);
            Assert.IsTrue(scope.ValidateRetainedRuleSources());
            return true;
        });
    }

    [TestMethod]
    public void Old_store_constructors_and_implicit_roots_do_not_enable_retention()
    {
        using var fixture = new Fixture();
        var disabled = new FileWorkspaceStore(fixture.StateRoot);
        ExpectRejected(() => disabled.WithRetainedRuleSources(Owner, WorkspaceId, Queries(), [], _ => true));
        ExpectRejected(() => FileWorkspaceStore.CreateWithRetainedRuleSources(null!));
        ExpectRejected(() => FileWorkspaceStore.CreateWithRetainedRuleSources("relative-root"));
    }

    // Controller runs these in TWO separate test-host invocations with the same private unused
    // CHUMMER_RETAINED_SOURCES_FIXTURE absolute directory. No second in-memory instance counts.
    // This fixture manifest is test transport only, NOT the controller's future record manifest.
    [TestMethod]
    public void RetainedSource_Phase1_publish_private_fixture()
    {
        string? root = Environment.GetEnvironmentVariable(FixtureVariable);
        if (string.IsNullOrWhiteSpace(root)) { Assert.Inconclusive("Requires the controller's private subprocess fixture directory."); return; }
        Assert.IsTrue(Path.IsPathFullyQualified(root));
        Assert.IsFalse(Directory.Exists(root), "Never overwrite a subprocess fixture.");
        using var fixture = new Fixture(root, retain: true);
        var reference = fixture.Publish();
        Directory.Delete(fixture.SourceRoot, recursive: true);
        var receipt = new ProcessFixture(Environment.ProcessId, reference, fixture.PolicyDigest);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(Path.Combine(root, "process-fixture.json"), options);
        JsonSerializer.Serialize(stream, receipt);
        stream.Flush(flushToDisk: true);
        CharacterCreationEffectivePolicyTests.PublishPersistentDraftProcessFixture418(Path.Combine(root, "finish-draft"));
        CharacterCreationEffectivePolicyTests.PublishCommittedCampaignProcessFixture528(Path.Combine(root, "finish-campaign"));
    }

    [TestMethod]
    public void RetainedSource_Phase2_recover_private_fixture_in_fresh_process()
    {
        string? root = Environment.GetEnvironmentVariable(FixtureVariable);
        if (string.IsNullOrWhiteSpace(root)) { Assert.Inconclusive("Requires phase 1 in a different process."); return; }
        Assert.IsTrue(Path.IsPathFullyQualified(root));
        Assert.IsFalse(Directory.Exists(Path.Combine(root, "source")));
        using var stream = new FileStream(Path.Combine(root, "process-fixture.json"), FileMode.Open, FileAccess.Read);
        Assert.IsTrue(stream.Length <= 4096);
        var receipt = JsonSerializer.Deserialize<ProcessFixture>(stream)!;
        Assert.AreNotEqual(receipt.ProcessId, Environment.ProcessId, "A new object in the same process is insufficient.");
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(Path.Combine(root, "state"));
        AssertRecovered(store, receipt.Reference, receipt.PolicyDigest);
        CharacterCreationEffectivePolicyTests.RecoverPersistentDraftProcessFixture418(Path.Combine(root, "finish-draft"));
        CharacterCreationEffectivePolicyTests.RecoverCommittedCampaignProcessFixture528(Path.Combine(root, "finish-campaign"));
    }

    private static void AssertRecovered(FileWorkspaceStore store, CharacterCreationRetainedRuleSourceReference reference,
        string policyDigest, byte[]? expected = null)
        => store.WithRetainedRuleSources(Owner, WorkspaceId, Queries(), [reference], scope =>
        {
            Assert.IsTrue(scope.ValidateRetainedRuleSources());
            Assert.IsTrue(scope.TryRecoverRuleSources(reference.CaptureDigest, out var execution));
            byte[] bytes = execution!.ExportPrivateInputs();
            if (expected is not null) CollectionAssert.AreEqual(expected, bytes);
            Assert.AreEqual(reference.ByteLength, bytes.LongLength);
            Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(bytes, reference.CaptureDigest, out var capture));
            Assert.AreEqual(policyDigest, capture!.EffectivePolicyDigest);
            Assert.IsTrue(capture.MatchesOriginalCharacter(Fixture.Character));
            var context = capture.CreateReplayResolver().TryCreateContext(Fixture.Character);
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var policy));
            Assert.AreEqual(policyDigest, policy!.PolicyDigest);
            return true;
        });

    private static void ExpectRejected(Action action)
    {
        bool rejected = false;
        try { action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        { rejected = true; }
        Assert.IsTrue(rejected, "Invalid retained inputs must fail closed.");
    }

    public sealed record ProcessFixture(int ProcessId, CharacterCreationRetainedRuleSourceReference Reference, string PolicyDigest);

    private sealed class PublicationFault : IFileWorkspaceStoreFaultInjector
    {
        internal FileWorkspaceStoreFaultStage? Stage { get; set; }
        internal int Failures { get; private set; }
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            if (stage != Stage) return;
            Failures++;
            throw new IOException("Synthetic private publication failure.");
        }
    }

    private sealed class Fixture : IDisposable
    {
        internal const string Character = "<character><settings>" + ProfileId
            + "</settings><buildmethod>Priority</buildmethod><created>False</created>"
            + "<customdatadirectorynames><directoryname>Private</directoryname></customdatadirectorynames></character>";
        private readonly bool _retain;
        internal string Root { get; }
        internal string StateRoot => Path.Combine(Root, "state");
        internal string SourceRoot => Path.Combine(Root, "source");
        internal string SettingsPath => Path.Combine(SourceRoot, "data", "settings.xml");
        internal string CustomPath => Path.Combine(SourceRoot, "customdata", "Private", "amend_settings.xml");
        internal string RecordPath => Path.Combine(OwnerScopedStatePath.ResolveWorkspaceOwnerDirectory(StateRoot, Owner),
            "workspaces", WorkspaceId.Value + ".json");
        internal FileWorkspaceStore Store { get; }
        internal FileSystemCharacterSourceDataResolver Resolver { get; }
        internal CharacterCreationRuleSourceExecutionContext Execution { get; }
        internal string PolicyDigest { get; }

        internal Fixture(string? root = null, bool retain = false, PublicationFault? fault = null)
        {
            Root = root ?? Path.Combine(Path.GetTempPath(), "chummer-retained-sources-" + Guid.NewGuid().ToString("N"));
            _retain = retain;
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(Root);
            else Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            Directory.CreateDirectory(Path.GetDirectoryName(CustomPath)!);
            File.WriteAllText(SettingsPath, $"<chummer><settings><setting><id>{ProfileId}</id><buildmethod>Priority</buildmethod>"
                + "<buildpoints>25</buildpoints><priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable><sumtoten>10</sumtoten>"
                + "<books><book>SR5</book></books><nuyenformat>#,0.#</nuyenformat><availability>12</availability><nuyenperbpwftm>2000</nuyenperbpwftm>"
                + "<maxnumbermaxattributescreate>1</maxnumbermaxattributescreate><karmacost><karmaattribute>5</karmaattribute></karmacost>"
                + "<nuyenmaxbp>10</nuyenmaxbp><knowledgepointsexpression>({INTUnaug} + {LOGUnaug}) * 2</knowledgepointsexpression>"
                + "<customdatadirectorynames><customdatadirectoryname><directoryname>Private</directoryname><order>0</order>"
                + "<enabled>True</enabled></customdatadirectoryname></customdatadirectorynames></setting></settings></chummer>");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(CustomPath)!, "manifest.xml"),
                "<manifest><guid>33333333-3333-3333-3333-333333333333</guid><version>1.0</version></manifest>");
            File.WriteAllText(CustomPath, $"<chummer><settings><setting><id>{ProfileId}</id>"
                + "<nuyenformat amendoperation=\"append\">#</nuyenformat></setting></settings></chummer>");
            Resolver = new(new Catalog(new(Path.Combine(SourceRoot, "data"), string.Empty, [])));
            Assert.IsTrue(Resolver.TryCaptureRuleSources(Character, out var capture));
            PolicyDigest = capture!.EffectivePolicyDigest;
            Execution = new(capture, Queries());
            Store = FileWorkspaceStore.CreateWithRetainedRuleSources(StateRoot,
                (IFileWorkspaceStoreFaultInjector?)fault ?? FileWorkspaceStoreFaultInjector.None);
            Assert.IsTrue(Store.CreateWorkspaceDocument(Owner, WorkspaceId, new(Character, RulesetDefaults.Sr5)).Success);
        }

        internal CharacterCreationRetainedRuleSourceReference Publish()
            => Store.WithRetainedRuleSources(Owner, WorkspaceId, Queries(), [], scope =>
            {
                var publication = scope.PrepareAndPublish(Execution);
                Assert.IsTrue(publication.CanCommitReference, "Directory flush failed; reconcile before committing a reference.");
                Assert.AreEqual(OperatingSystem.IsLinux() ? FileWorkspaceStore.RetainedRuleSourceDurability.FileAndDirectoriesFlushed
                    : FileWorkspaceStore.RetainedRuleSourceDurability.ProcessRestartOnly, publication.Durability);
                return publication.Reference;
            });

        internal void Recover(CharacterCreationRetainedRuleSourceReference reference)
            => AssertRecovered(Store, reference, PolicyDigest);

        internal CharacterCreationRetainedRuleSourceReference RetainCurrentForObservation(
            ICharacterFileQueries queries, CharacterCreationRetainedRuleSourceReference historical,
            CharacterCreationRuleSourceCapture current)
            => Store.WithRetainedRuleSources(Owner, WorkspaceId, queries, [historical], _ =>
            {
                // Use the display-only retention path used by private closure restore.
                // Imported custom settings must never confer creation execution authority.
                using var restored = new FileWorkspaceStore.RetainedRuleSourceWorkspace(Store, Owner, WorkspaceId,
                    historical.IncarnationId, queries, [historical], observationOnly: true);
                restored.RetainAdmittedCapture(new(current, queries), current.IntegrityDigest);
                return restored.SnapshotReferences().Single(x => x.CaptureDigest == current.IntegrityDigest);
            });

        internal PrivateCurrentRuleEnvironmentAdmission.CurrentReadEvaluation CreateCurrentRead(
            ICharacterFileQueries queries, CharacterCreationRuleSourceCapture current)
        {
            var stored = Store.Get(Owner, WorkspaceId).Value!;
            var workspace = new WorkspaceDocumentSnapshot(stored.Id, stored.Document, stored.LastUpdatedUtc,
                stored.ContentRevision, stored.SavedRevision);
            var environment = WorkspacePrivateRuleSourceClosure.DescribeCurrentEnvironment(
                new(Owner.NormalizedValue, workspace, []), current);
            using var record = JsonDocument.Parse(File.ReadAllBytes(RecordPath));
            return new(Owner.NormalizedValue, workspace, environment, queries,
                CharacterCreationFinalizationDigest.Compute(record.RootElement));
        }

        internal string Artifact(CharacterCreationRetainedRuleSourceReference reference)
            => Path.Combine(Path.GetDirectoryName(RecordPath)!, ".retained-rule-sources", WorkspaceId.Value,
                reference.IncarnationId, reference.CaptureDigest[7..] + ".bin");

        public void Dispose() { if (!_retain && Directory.Exists(Root)) Directory.Delete(Root, recursive: true); }
    }

    private sealed class Catalog(ContentOverlayCatalog catalog) : IContentOverlayCatalogService
    {
        public ContentOverlayCatalog GetCatalog() => catalog;
        public IReadOnlyList<string> GetDataDirectories() => [catalog.BaseDataPath];
        public IReadOnlyList<string> GetLanguageDirectories() => [];
        public string ResolveDataFile(string fileName) => Path.Combine(catalog.BaseDataPath, fileName);
    }
}
