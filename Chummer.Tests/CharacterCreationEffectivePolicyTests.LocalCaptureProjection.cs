using System.Diagnostics;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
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
    [DataRow("preview")]
    [DataRow("continued-preview")]
    [DataRow("source-drift")]
    [DataRow("display-cancel")]
    [DataRow("display-drift")]
    [DataRow("display-retire")]
    [DataRow("other-store")]
    [DataRow("disposed")]
    public void Play_equipment_lends_only_one_calculation_to_a_fresh_preview_read(string scenario)
    {
        using var context = DisplayReceiptHistoryContext4975(false);
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = CompleteDisplayReceiptHistory4975(context, store, writes, false);
        var owners = prepared.Owners;
        RetainLeasedProjection(context, owners, context.Queries);
        var committed = PersistedBytes925(context);
        var source = new WorkspaceSessionPlaySource(store, context.Resolver);
        var marker = new SessionPlayAuthority(
            new(owners.Current.NormalizedValue,
                new(context.WorkspaceId.Value, "completed", "sr5", "test-runtime"), "source", "authority"),
            [], null!, false, [], []);
        int replays = 0, validations = 0, projections = 0;
        using var stop = new CancellationTokenSource();
        using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => validations++, _ =>
        {
            if (scenario == "display-cancel" && validations == 3) stop.Cancel();
        });
        WorkspaceAmmunitionPreviewRead? next = null;
        using (var observation = BeginDisplayReceiptHistory4975(context, store, owners))
        {
            var display = observation as IWorkspacePlayEquipmentObservation;
            Assert.IsNotNull(display);
            Assert.IsTrue(DisplayLease4975(owners, lease =>
                display.ObservePlayOpening(owners, owners.Capture(), lease, context.WorkspaceId, () =>
                    ReferenceEquals(marker, source.ReadInitial(owners, owners.Capture(), lease, context.WorkspaceId.Value,
                        (_, _, _, _) => marker)), CancellationToken.None)));
            var result = DisplayLease4975(owners, lease => display.GetWeaponsForPreview(lease, out next));
            Assert.IsTrue(result.Success, result.Error);
            Assert.AreEqual(context.WorkspaceId, result.Value!.Snapshot.Id);
            Assert.IsFalse(DisplayLease4975(owners, lease => display.GetWeaponsSnapshot(lease)).Success);
        }
        Assert.IsNotNull(next);
        using var offer = next;
        using var issuer = scenario.StartsWith("display-", StringComparison.Ordinal) ? offer.OpenDisplay() : null;
        using var preview = issuer?.BeginRead() ?? offer;
        Assert.AreEqual(0, owners.ActiveLeases);
        Assert.AreEqual(1, replays);
        Assert.AreEqual(2, validations);
        SessionPlayAuthority Read(IAmmunitionPreviewSource reader, bool continued = false,
            WorkspaceAmmunitionPreviewRead? attempt = null, CancellationToken token = default) => DisplayLease4975(owners, lease =>
        {
            SessionPlayAuthority Project(WorkspaceStoredDocument saved, ICharacterSourceDataResolver sources,
                string? environment, CharacterCurrentRuleEnvironmentContext? current)
            {
                projections++;
                if (scenario == "display-retire") issuer!.Dispose();
                Assert.AreEqual(context.WorkspaceId, saved.Id);
                Assert.IsFalse(string.IsNullOrEmpty(environment));
                return marker;
            }

            if (!continued)
                return reader.ReadAmmunitionPreview(owners, owners.Capture(), lease, context.WorkspaceId.Value,
                    attempt ?? preview, Project, token);

            var binding = reader.ReadContinuedAmmunitionPreview(owners, owners.Capture(), lease, context.WorkspaceId.Value,
                attempt ?? preview, Project, token);
            Assert.AreEqual(binding.ContentRevision, binding.SavedRevision);
            Assert.IsFalse(string.IsNullOrEmpty(binding.IncarnationId));
            Assert.IsFalse(string.IsNullOrEmpty(binding.SlotGeneration));
            Assert.IsFalse(string.IsNullOrEmpty(binding.OwnerAuthorityDigest));
            Assert.IsNull(binding.PlayCheckpoint5712);
            return binding.Authority;
        });

        if (issuer is not null)
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => offer.OpenDisplay());
            Assert.ThrowsExactly<InvalidOperationException>(() => preview.OpenDisplay());
            Assert.ThrowsExactly<InvalidOperationException>(() => issuer.BeginRead());
            if (scenario == "display-cancel")
            {
                var error = Assert.ThrowsExactly<OperationCanceledException>(() => Read(source, token: stop.Token));
                Assert.AreEqual(stop.Token, error.CancellationToken);
                Assert.AreEqual(0, projections);
                Assert.AreEqual(0, owners.ActiveLeases);
            }
            else if (scenario == "display-retire")
            {
                var error = Assert.ThrowsExactly<SessionPlayException>(() => Read(source, continued: true));
                Assert.AreEqual("session-equipment-changed", error.Failure.Code);
                Assert.ThrowsExactly<InvalidOperationException>(() => issuer.BeginRead());
            }
            else Assert.AreSame(marker, Read(source));
            preview.Dispose();
        }
        var valid = scenario is "preview" or "continued-preview" or "display-cancel";
        if (valid)
        {
            using var fresh = issuer?.BeginRead();
            Assert.AreSame(marker, Read(source, continued: scenario != "preview", attempt: fresh));
            Assert.AreEqual(issuer is null ? 3 : 4, validations, "The preview must independently validate current state.");
            if (fresh is not null) Assert.ThrowsExactly<InvalidOperationException>(() => Read(source, attempt: fresh));
        }
        else if (scenario is "source-drift" or "display-drift")
        {
            var path = LeasedProjectionSource(context, prepared, current: false);
            var original = File.ReadAllBytes(path);
            var stamp = File.GetLastWriteTimeUtc(path);
            try
            {
                var altered = original.ToArray();
                altered[^1] ^= 1;
                File.WriteAllBytes(path, altered);
                File.SetLastWriteTimeUtc(path, stamp);
                using var fresh = issuer?.BeginRead();
                var rejected = Assert.ThrowsExactly<SessionPlayException>(() => Read(source, attempt: fresh));
                Assert.AreEqual("session-current-source-admission-unavailable", rejected.Failure.Code);
            }
            finally
            {
                File.WriteAllBytes(path, original);
                File.SetLastWriteTimeUtc(path, stamp);
            }
        }
        else if (scenario == "other-store")
        {
            var other = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
            Assert.ThrowsExactly<InvalidOperationException>(() => Read(new WorkspaceSessionPlaySource(other, context.Resolver)));
        }
        else preview.Dispose();

        Assert.ThrowsExactly<InvalidOperationException>(() => Read(source));
        Assert.ThrowsExactly<InvalidOperationException>(() => Read(source, continued: true));
        if (issuer is not null && scenario != "display-retire")
        {
            using var pending = issuer.BeginRead();
            issuer.Dispose();
            Assert.ThrowsExactly<InvalidOperationException>(() => issuer.BeginRead());
            Assert.ThrowsExactly<InvalidOperationException>(() => Read(source, attempt: pending));
        }
        Assert.AreEqual(valid || scenario is "display-drift" or "display-retire" ? 1 : 0, projections);
        Assert.AreEqual(1, replays);
        Assert.AreEqual(0, owners.ActiveLeases);
        AssertPersistedBytes925(context, committed);
        writes.AssertSingleSaveAttempt(prepared);
    }

    [TestMethod]
    [DataRow("equipment")]
    [DataRow("source")]
    [DataRow("refused")]
    [DataRow("cancel")]
    public void Play_equipment_opening_revalidates_current_sources_and_ends_after_one_request(string scenario)
    {
        using var context = DisplayReceiptHistoryContext4975(false);
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = CompleteDisplayReceiptHistory4975(context, store, writes, false);
        var owners = prepared.Owners;
        RetainLeasedProjection(context, owners, context.Queries);
        var committed = PersistedBytes925(context);
        var source = new WorkspaceSessionPlaySource(store, context.Resolver);
        var marker = new SessionPlayAuthority(
            new(owners.Current.NormalizedValue,
                new(context.WorkspaceId.Value, "completed", "sr5", "test-runtime"), "source", "authority"),
            [], null!, false, [], []);
        int replays = 0, validations = 0, calls = 0;
        using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => validations++, _ => { });
        using var observation = BeginDisplayReceiptHistory4975(context, store, owners);
        var display = observation as IWorkspacePlayEquipmentObservation;
        Assert.IsNotNull(display);
        using var cancellation = new CancellationTokenSource();
        bool Open() => DisplayLease4975(owners, lease =>
            display.ObservePlayOpening(owners, owners.Capture(), lease, context.WorkspaceId, () =>
            {
                calls++;
                Assert.AreSame(marker, source.ReadInitial(owners, owners.Capture(), lease, context.WorkspaceId.Value,
                    (saved, _, environment, _) =>
                    {
                        Assert.AreEqual(context.WorkspaceId, saved.Id);
                        Assert.IsFalse(string.IsNullOrEmpty(environment));
                        return marker;
                    }));
                if (scenario == "cancel") cancellation.Cancel();
                return scenario != "refused";
            }, cancellation.Token));

        if (scenario == "cancel") Assert.ThrowsExactly<OperationCanceledException>(() => Open());
        else Assert.AreEqual(scenario != "refused", Open());
        Assert.AreEqual(1, calls);
        Assert.AreEqual(1, replays);
        Assert.AreEqual(1, validations);
        Assert.AreEqual(0, owners.ActiveLeases);
        var path = LeasedProjectionSource(context, prepared, current: false);
        byte[] sourceBytes = File.ReadAllBytes(path);
        var writeTime = File.GetLastWriteTimeUtc(path);
        try
        {
            if (scenario == "source")
            {
                var altered = sourceBytes.ToArray();
                altered[^1] ^= 1;
                File.WriteAllBytes(path, altered);
                File.SetLastWriteTimeUtc(path, writeTime);
            }
            var result = DisplayLease4975(owners, lease => display.GetWeaponsSnapshot(lease));
            if (scenario == "equipment")
            {
                Assert.IsTrue(result.Success, result.Error);
                Assert.AreEqual(context.WorkspaceId, result.Value!.Snapshot.Id);
                Assert.AreEqual(prepared.Original.ContentRevision + 1, result.Value.Snapshot.ContentRevision);
                Assert.AreEqual(0, result.Value.Weapons.Count);
                Assert.AreEqual(2, validations, "The equipment read must independently validate the runner.");
            }
            else
            {
                Assert.IsFalse(result.Success);
                Assert.IsNull(result.Value);
            }
        }
        finally
        {
            if (scenario == "source")
            {
                File.WriteAllBytes(path, sourceBytes);
                File.SetLastWriteTimeUtc(path, writeTime);
            }
        }
        // Even restored bytes cannot revive a retired observation.
        Assert.IsFalse(DisplayLease4975(owners, lease => display.GetWeaponsSnapshot(lease)).Success);
        Assert.AreEqual(1, replays);
        Assert.AreEqual(0, owners.ActiveLeases);
        AssertPersistedBytes925(context, committed);
        writes.AssertSingleSaveAttempt(prepared);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void LocalCaptureProjection_initial_Play_read_reuses_completion_replays_independently_and_refuses_source_tamper(bool orderedHistory)
    {
        using var context = DisplayReceiptHistoryContext4975(orderedHistory);
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = CompleteDisplayReceiptHistory4975(context, store, writes, orderedHistory);
        RetainLeasedProjection(context, prepared.Owners, context.Queries);
        var committed = PersistedBytes925(context);
        using (var record = JsonDocument.Parse(File.ReadAllBytes(Record418(context))))
        {
            var retained = record.RootElement.GetProperty("RetainedRuleSources");
            Assert.AreEqual(JsonValueKind.Object, retained.GetProperty("CurrentEnvironment").ValueKind);
            Assert.IsTrue(!retained.TryGetProperty("PrivateClosureBinding", out var binding)
                || binding.ValueKind == JsonValueKind.Null, "Exercise the retained native read, without portable closure admission.");
        }
        string sourcePath = LeasedProjectionSource(context, prepared, current: false);
        byte[] originalSource = File.ReadAllBytes(sourcePath), changedSource = originalSource.ToArray();
        changedSource[^1] ^= 1;
        DateTime sourceTime = File.GetLastWriteTimeUtc(sourcePath);
        var replayPhases = new List<string>();
        int validations = 0, projections = 0, tamperWrites = 0;
        bool tamperAfterValidation = false;
        string? projectedDocument = null, projectedEnvironment = null;
        // Isolate the real initial Play store read from the session projector's
        // other legitimate replay phases by returning an opaque projection marker.
        var marker = new SessionPlayAuthority(
            new(prepared.Owners.Current.NormalizedValue,
                new(context.WorkspaceId.Value, "completed", "sr5", "test-runtime"), "source", "authority"),
            [], null!, false, [], []);
        using var listener = CompletionReadbackListener5035(() => true, () =>
        {
            Activity? phase = Activity.Current;
            while (phase is not null && phase.OperationName is not ("record-current-environment" or "auxiliary-validation"))
                phase = phase.Parent;
            replayPhases.Add(phase?.OperationName ?? "outside-store-validation");
        }, () => validations++, _ =>
        {
            if (!tamperAfterValidation) return;
            tamperAfterValidation = false;
            tamperWrites++;
            File.WriteAllBytes(sourcePath, changedSource);
            File.SetLastWriteTimeUtc(sourcePath, sourceTime);
        });
        var source = new WorkspaceSessionPlaySource(store, context.Resolver);

        Assert.AreSame(marker, ReadInitial(source));
        AssertReadCounts(1, 1);
        AssertPersistedBytes925(context, committed);
        Assert.AreSame(marker, ReadInitial(source));
        AssertReadCounts(2, 2);
        AssertPersistedBytes925(context, committed);

        try
        {
            tamperAfterValidation = true;
            var rejected = Assert.ThrowsExactly<SessionPlayException>(() => ReadInitial(source));
            Assert.AreEqual("session-current-source-admission-unavailable", rejected.Failure.Code);
            Assert.AreEqual(1, tamperWrites, "Tamper must occur after the cached completion validation.");
            AssertReadCounts(3, 2);
            Assert.AreEqual(originalSource.LongLength, new FileInfo(sourcePath).Length);
            Assert.AreEqual(sourceTime, File.GetLastWriteTimeUtc(sourcePath));
            var tampered = committed.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            tampered[Path.GetRelativePath(Path.Combine(context.Directory, "workspaces"), sourcePath)] = changedSource;
            AssertPersistedBytes925(context, tampered);
        }
        finally
        {
            File.WriteAllBytes(sourcePath, originalSource);
            File.SetLastWriteTimeUtc(sourcePath, sourceTime);
        }

        var reopened = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        Assert.AreSame(marker, ReadInitial(new WorkspaceSessionPlaySource(reopened, context.Resolver)));
        AssertReadCounts(4, 3);
        AssertPersistedBytes925(context, committed);
        writes.AssertSingleSaveAttempt(prepared);

        SessionPlayAuthority ReadInitial(WorkspaceSessionPlaySource reader)
            => DisplayLease4975(prepared.Owners, lease => reader.ReadInitial(prepared.Owners,
                prepared.Owners.Capture(), lease, context.WorkspaceId.Value, (saved, _, environment, _) =>
                {
                    projections++;
                    Assert.AreEqual(context.WorkspaceId, saved.Id);
                    Assert.AreEqual(prepared.Original.ContentRevision + 1, saved.ContentRevision);
                    Assert.IsFalse(string.IsNullOrEmpty(environment));
                    string document = JsonSerializer.Serialize(saved.Document);
                    projectedDocument ??= document;
                    projectedEnvironment ??= environment;
                    Assert.AreEqual(projectedDocument, document);
                    Assert.AreEqual(projectedEnvironment, environment);
                    return marker;
                }));

        void AssertReadCounts(int reads, int expectedProjections)
        {
            CollectionAssert.AreEqual(Enumerable.Repeat("record-current-environment", reads).ToArray(),
                replayPhases.ToArray(), "Each read must replay admission once; completion must borrow that calculation.");
            Assert.AreEqual(reads, validations, "Every read must still run completion validation.");
            Assert.AreEqual(expectedProjections, projections, "Changed sources must be refused before projection.");
            Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void LocalCaptureProjection_completed_decode_and_admission_replay_once_with_the_same_results(bool orderedHistory)
    {
        using var context = DisplayReceiptHistoryContext4975(orderedHistory);
        var fixture = PrepareLocalCaptureProjection(context, orderedHistory);
        var committed = PersistedBytes925(context);
        byte[] bytes = fixture.Closure.ExportPrivateBytes();
        int replays = 0;
        // This listener counts the evaluator's SelectedReplay entry, not a test-side cache hit.
        using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => { });
        using var incoming = new WorkspacePrivateRuleSourceClosure.IncomingCompletion(
            new OwnerScope(fixture.Closure.Binding.OwnerId), context.Queries);

        var paired = WorkspacePrivateRuleSourceClosure.DecodeForRestore(bytes, fixture.Closure.Binding,
            context.Queries, default, incoming);
        Assert.AreEqual(1, replays, "Decode must perform one genuine selected archive replay.");
        var pairedAdmission = AssertLocalCaptureProjectionAdmission(paired, context.Queries, incoming);
        Assert.AreEqual(1, replays, "Admission may reuse only this decoded candidate's detached calculation.");

        int beforeOrdinary = replays;
        var ordinary = WorkspacePrivateRuleSourceClosure.DecodeForRestore(bytes, fixture.Closure.Binding,
            context.Queries, default);
        Assert.AreEqual(beforeOrdinary + 1, replays);
        var ordinaryAdmission = AssertLocalCaptureProjectionAdmission(ordinary, context.Queries);
        Assert.AreEqual(beforeOrdinary + 2, replays,
            "Without the incoming observation, decode and admission must each replay the selected archive.");
        Assert.AreNotSame(paired, ordinary);
        Assert.AreEqual(JsonSerializer.Serialize(ordinary.Snapshot), JsonSerializer.Serialize(paired.Snapshot));
        Assert.AreEqual(JsonSerializer.Serialize(ordinary.CurrentEnvironment), JsonSerializer.Serialize(paired.CurrentEnvironment));
        CollectionAssert.AreEqual(ordinaryAdmission.Diagnostics.ToArray(), pairedAdmission.Diagnostics.ToArray());
        Assert.AreEqual(0, pairedAdmission.DescribeUpdateFrom(ordinaryAdmission).Count);
        Assert.AreEqual(0, ordinaryAdmission.DescribeUpdateFrom(pairedAdmission).Count);
        CollectionAssert.AreEqual(bytes, fixture.Closure.ExportPrivateBytes());
        fixture.Writes.AssertSingleSaveAttempt(fixture.Prepared);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    public void LocalCaptureProjection_changed_retained_inputs_cannot_borrow_or_revive_the_projection()
    {
        using var context = DisplayReceiptHistoryContext4975(false);
        var fixture = PrepareLocalCaptureProjection(context);
        var committed = PersistedBytes925(context);
        byte[] bytes = fixture.Closure.ExportPrivateBytes();
        int replays = 0;
        using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => { });
        using var incoming = new WorkspacePrivateRuleSourceClosure.IncomingCompletion(
            new OwnerScope(fixture.Closure.Binding.OwnerId), context.Queries);
        var candidate = WorkspacePrivateRuleSourceClosure.DecodeForRestore(bytes, fixture.Closure.Binding,
            context.Queries, default, incoming);
        Assert.AreEqual(1, replays);
        string historicalDigest = candidate.Snapshot.Workspace.Document.AuxiliaryState
            .CharacterCreationFinalizationArchive!.CompletionAuthority!.Proposal.RuleSourceCaptureDigest!;
        var original = candidate.Captures[historicalDigest];
        var changed = candidate.Captures[candidate.CurrentEnvironment!.CaptureDigest];
        Assert.AreNotEqual(original.IntegrityDigest, changed.IntegrityDigest,
            "The completed current capture and the archived creation capture must have different private inputs.");
        // Keep the decoded reference, query instance and public binding unchanged while
        // substituting a different genuine capture in the historical recovery slot.
        candidate.Captures[historicalDigest] = changed;
        try
        {
            Assert.ThrowsExactly<InvalidDataException>(() => PrivateCurrentRuleEnvironmentAdmission.TryAdmit(
                candidate, context.Queries, default, out _, out _, incoming: incoming));
            Assert.AreEqual(1, replays, "Changed inputs must be refused before another selected replay.");
        }
        finally { candidate.Captures[historicalDigest] = original; }

        Assert.ThrowsExactly<InvalidDataException>(() => PrivateCurrentRuleEnvironmentAdmission.TryAdmit(
            candidate, context.Queries, default, out _, out _, incoming: incoming));
        Assert.AreEqual(1, replays, "Restoring inputs must not revive the refused calculation.");
        _ = AssertLocalCaptureProjectionAdmission(candidate, context.Queries);
        Assert.AreEqual(2, replays, "The restored genuine candidate must still pass ordinary admission.");
        CollectionAssert.AreEqual(bytes, fixture.Closure.ExportPrivateBytes());
        fixture.Writes.AssertSingleSaveAttempt(fixture.Prepared);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    public void LocalCaptureProjection_reference_disposal_and_cancellation_fences_do_not_replay()
    {
        using var context = DisplayReceiptHistoryContext4975(false);
        var fixture = PrepareLocalCaptureProjection(context);
        var committed = PersistedBytes925(context);
        byte[] bytes = fixture.Closure.ExportPrivateBytes();
        var owner = new OwnerScope(fixture.Closure.Binding.OwnerId);
        int replays = 0;
        using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => { });
        using var incoming = new WorkspacePrivateRuleSourceClosure.IncomingCompletion(owner, context.Queries);
        var candidate = WorkspacePrivateRuleSourceClosure.DecodeForRestore(bytes, fixture.Closure.Binding,
            context.Queries, default, incoming);
        var other = WorkspacePrivateRuleSourceClosure.DecodeForRestore(bytes, fixture.Closure.Binding,
            context.Queries, default);
        Assert.AreEqual(2, replays);
        Assert.AreNotSame(candidate, other);
        Assert.AreEqual(JsonSerializer.Serialize(candidate.Snapshot), JsonSerializer.Serialize(other.Snapshot));
        Assert.ThrowsExactly<InvalidOperationException>(() => PrivateCurrentRuleEnvironmentAdmission.TryAdmit(
            other, context.Queries, default, out _, out _, incoming: incoming));
        Assert.AreEqual(2, replays, "Equal decoded bytes cannot transfer a reference-bound calculation.");
        _ = AssertLocalCaptureProjectionAdmission(candidate, context.Queries, incoming);
        Assert.AreEqual(2, replays, "The original exact observation must still use its own calculation.");

        incoming.Dispose();
        Assert.ThrowsExactly<InvalidOperationException>(() => PrivateCurrentRuleEnvironmentAdmission.TryAdmit(
            candidate, context.Queries, default, out _, out _, incoming: incoming));
        Assert.AreEqual(2, replays, "Disposal must refuse borrowing before replay.");

        using var cancelled = new WorkspacePrivateRuleSourceClosure.IncomingCompletion(owner, context.Queries);
        _ = AssertLocalCaptureProjectionAdmission(candidate, context.Queries, cancelled);
        Assert.AreEqual(3, replays, "A new incoming observation must calculate independently.");
        using var cancellation = new CancellationTokenSource();
        using var recovery = new WorkspacePrivateRuleSourceClosure.ObservationRecovery(candidate, context.Queries);
        using var borrowing = cancelled.Bind(candidate, recovery, cancellation.Token);
        Assert.IsNotNull(borrowing);
        cancellation.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => PrivateCurrentRuleEnvironmentAdmission.TryAdmit(
            candidate, context.Queries, cancellation.Token, out _, out _, incoming: cancelled));
        // An already bound recovery must also honor cancellation and retire the
        // calculation, even when a later caller supplies an uncancelled token.
        Assert.ThrowsExactly<OperationCanceledException>(() => borrowing.ValidateRetainedRuleSources());
        Assert.ThrowsExactly<InvalidDataException>(() => PrivateCurrentRuleEnvironmentAdmission.TryAdmit(
            candidate, context.Queries, default, out _, out _, incoming: cancelled));
        Assert.AreEqual(3, replays, "Neither cancelled call may replay or revive the calculation.");
        _ = AssertLocalCaptureProjectionAdmission(candidate, context.Queries);
        Assert.AreEqual(4, replays, "Cancellation must leave the genuine candidate usable by an ordinary fresh admission.");
        fixture.Writes.AssertSingleSaveAttempt(fixture.Prepared);
        AssertPersistedBytes925(context, committed);
    }

    [TestMethod]
    public void LocalCaptureProjection_mutable_parser_falls_back_to_replay_and_observes_changed_answers()
    {
        using var context = DisplayReceiptHistoryContext4975(false);
        var fixture = PrepareLocalCaptureProjection(context);
        var committed = PersistedBytes925(context);
        byte[] bytes = fixture.Closure.ExportPrivateBytes();
        var files = new MutableCharacterFileService4846();
        var queries = new XmlCharacterFileQueries(files);
        AssertArchiveQueryGate4846(queries, expectedStateless: false);
        int replays = 0;
        using var listener = CompletionReadbackListener5035(() => true, () => replays++, () => { });
        using var incoming = new WorkspacePrivateRuleSourceClosure.IncomingCompletion(
            new OwnerScope(fixture.Closure.Binding.OwnerId), queries);
        var candidate = WorkspacePrivateRuleSourceClosure.DecodeForRestore(bytes, fixture.Closure.Binding,
            queries, default, incoming);
        Assert.AreEqual(1, replays);
        RequireMutableRefusal(incoming);
        Assert.AreEqual(2, replays, "An injected mutable parser must replay both validations despite the incoming slot.");

        int readsBeforeChange = files.ChangedSummaryReads;
        files.ReportCreated = true;
        try
        {
            Assert.ThrowsExactly<InvalidDataException>(() => PrivateCurrentRuleEnvironmentAdmission.TryAdmit(
                candidate, queries, default, out _, out _, incoming: incoming));
            Assert.IsTrue(files.ChangedSummaryReads > readsBeforeChange,
                "Admission must reobserve changed archived-original answers on the same query instance.");
        }
        finally { files.ReportCreated = false; }

        int beforeRestored = replays;
        RequireMutableRefusal(incoming);
        Assert.AreEqual(beforeRestored + 1, replays, "Restored mutable answers require another ordinary replay.");
        RequireMutableRefusal(null);
        Assert.AreEqual(beforeRestored + 2, replays, "Omitting the slot must replay and yield the same refusal.");
        CollectionAssert.AreEqual(bytes, fixture.Closure.ExportPrivateBytes());
        fixture.Writes.AssertSingleSaveAttempt(fixture.Prepared);
        AssertPersistedBytes925(context, committed);

        void RequireMutableRefusal(WorkspacePrivateRuleSourceClosure.IncomingCompletion? slot)
        {
            // The archive must be replayed for mutable queries. A matching answer
            // cannot give the injected parser custody of the retained reports.
            Assert.IsFalse(PrivateCurrentRuleEnvironmentAdmission.TryAdmit(candidate, queries, default,
                out var admission, out var blockers, incoming: slot));
            Assert.IsNull(admission);
            CollectionAssert.AreEqual(new[] { "current-rule-environment-canonical-consumption-unavailable" },
                blockers.ToArray());
        }
    }

    private static (WorkspacePrivateRuleSourceClosure Closure, ReviewedApplyPrepared4637 Prepared, ArchiveWrites4807 Writes)
        PrepareLocalCaptureProjection(ReadyContext context, bool orderedHistory = false)
    {
        var writes = new ArchiveWrites4807(context, () => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = CompleteDisplayReceiptHistory4975(context, store, writes, orderedHistory);
        var closure = store.ExportCurrentRuleEnvironmentClosure(prepared.Owners, prepared.Owners.Capture(),
            context.WorkspaceId, WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, context.Resolver);
        Assert.AreEqual(WorkspacePrivateRuleSourceClosureBinding.SchemaV2, closure.Binding.Schema);
        Assert.IsNotNull(closure.InspectCurrentEnvironment());
        Assert.AreEqual(0, prepared.Owners.ActiveLeases);
        return (closure, prepared, writes);
    }

    private static PrivateCurrentRuleEnvironmentAdmission AssertLocalCaptureProjectionAdmission(
        WorkspacePrivateRuleSourceClosure.Decoded candidate, ICharacterFileQueries queries,
        WorkspacePrivateRuleSourceClosure.IncomingCompletion? incoming = null)
    {
        Assert.IsTrue(PrivateCurrentRuleEnvironmentAdmission.TryAdmit(candidate, queries, default,
            out var admission, out var blockers, incoming: incoming), string.Join(",", blockers));
        Assert.IsNotNull(admission, "A genuine completed candidate must have an admitted current environment.");
        CollectionAssert.AreEqual(candidate.CurrentEnvironment!.AdmissionDiagnostics.ToArray(), blockers.ToArray());
        return admission;
    }
}
