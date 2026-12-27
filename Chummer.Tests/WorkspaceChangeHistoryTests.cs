using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

[TestClass]
public sealed class WorkspaceChangeHistoryTests
{
    private static readonly CharacterWorkspaceId WorkspaceId = new("history-fixture-runner");
    private static readonly Guid FirstId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid SecondId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid SourceId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly DateTimeOffset Time = new(2078, 9, 7, 18, 0, 0, TimeSpan.Zero);
    private const string PrivateText = "private-fixture-content-must-not-be-displayed";
    private const string Evidence = "fixture-evidence-not-admission-authority";

    [TestMethod]
    public void Real_career_receipts_roundtrip_without_changing_the_continuation_or_projection()
    {
        // Same production-backed finalization/reward/reputation fixture as
        // WorkspaceContinuationHistoryReviewTests. Projection never executes these commands.
        using ReadyContext context = ReadyContext.Create(includeGearReview: true);
        Finalize(context);
        var rewards = new WorkspaceCharacterAfterRunRewardService(context.Store);
        var rewardPreview = rewards.Preview(new(context.WorkspaceId, FirstId, SecondId,
            8, 12500, Time.DateTime, PrivateText));
        Assert.AreEqual(CharacterAfterRunRewardOutcome.Available, rewardPreview.Outcome, rewardPreview.Error);
        var reward = rewards.Commit(rewardPreview.Preview!.Command with { ExplicitlyConfirmed = true });
        Assert.AreEqual(CharacterAfterRunRewardOutcome.Applied, reward.Outcome, reward.Error);

        var reputation = new WorkspaceCharacterCareerReputationService(context.Store, context.Resolver);
        var reputationPreview = reputation.Preview(new(context.WorkspaceId, SecondId,
            CharacterCareerReputationOperation.AdjustManualAwards, new(1, null, null), PrivateText));
        Assert.AreEqual(CharacterCareerReputationOutcome.Available, reputationPreview.Outcome, reputationPreview.Error);
        var changed = reputation.Commit(reputationPreview.Preview!.Command with { ExplicitlyConfirmed = true });
        Assert.AreEqual(CharacterCareerReputationOutcome.Applied, changed.Outcome, changed.Error);

        var read = new FileWorkspaceStore(context.Directory).ReadContinuation(context.WorkspaceId);
        Assert.IsTrue(read.Success, read.Error);
        Assert.IsNotNull(read.Value);
        WorkspaceContinuationSnapshot snapshot = read.Value;
        var export = new WorkspaceContinuationExport(snapshot, WorkspaceContinuationSnapshotDigest.Compute(snapshot));
        const int maximumBytes = 16 * 1024 * 1024;
        byte[] before = WorkspaceContinuationCodec.Encode(export, maximumBytes);
        var projected = WorkspaceChangeHistory.Project(snapshot.Workspace);
        Assert.IsTrue(WorkspaceContinuationCodec.TryDecodeCandidate(before, maximumBytes, out var decoded));
        Assert.IsNotNull(decoded);
        // This is transport equivalence, not an assertion that decoding admits imported history.
        Assert.AreEqual(JsonSerializer.Serialize(projected),
            JsonSerializer.Serialize(WorkspaceChangeHistory.Project(decoded.Snapshot.Workspace)));
        CollectionAssert.AreEqual(before, WorkspaceContinuationCodec.Encode(export, maximumBytes));

        Assert.HasCount(2, projected.Rows);
        Assert.AreEqual(WorkspaceChangeKind.CareerReputation, projected.Rows[0].Kind);
        Assert.AreEqual(changed.Receipt!.CommittedWorkspaceRevision, projected.Rows[0].Revision);
        Assert.AreEqual(SecondId.ToString("D"), projected.Rows[0].OperationId);
        Assert.AreEqual(1m, Delta(projected.Rows[0], WorkspaceChangeValue.StreetCred).Delta);
        Assert.AreEqual(reward.Receipt!.CommittedWorkspaceRevision, projected.Rows[1].Revision);
        Assert.AreEqual(8m, Delta(projected.Rows[1], WorkspaceChangeValue.Karma).Delta);
        Assert.AreEqual(12500m, Delta(projected.Rows[1], WorkspaceChangeValue.Nuyen).Delta);
        CollectionAssert.Contains(projected.Coverage.UnprojectedSources.ToArray(), "CreationHistory");
        Assert.IsFalse(projected.Coverage.IsComplete);
        Assert.IsFalse(JsonSerializer.Serialize(projected).Contains(PrivateText, StringComparison.Ordinal));
    }

    [TestMethod]
    public void Rows_sort_by_revision_then_kind_then_ordinal_identity_with_unknown_revisions_last()
    {
        var state = new WorkspaceDocumentAuxiliaryState(
            CharacterAfterRunSettlementReceipts: [Settlement(20)],
            CharacterAfterRunRewardReceipts: [Reward(SecondId, 20), Reward(FirstId, 20), Reward(SourceId, 9)])
        {
            SessionPlaySettlement5712 = Play([PlayOperation("play-a", 1), PlayOperation("play-Z", 2)])
        };
        var snapshot = Snapshot(state);
        var result = WorkspaceChangeHistory.Project(snapshot);
        CollectionAssert.AreEqual(new[] { WorkspaceChangeKind.AfterRunSettlement,
            WorkspaceChangeKind.AfterRunReward, WorkspaceChangeKind.AfterRunReward,
            WorkspaceChangeKind.AfterRunReward, WorkspaceChangeKind.PlayOperation, WorkspaceChangeKind.PlayOperation },
            result.Rows.Select(row => row.Kind).ToArray());
        CollectionAssert.AreEqual(new[] { FirstId.ToString("D"), FirstId.ToString("D"),
            SecondId.ToString("D"), SourceId.ToString("D"), "play-Z", "play-a" },
            result.Rows.Select(row => row.OperationId).ToArray());
        CollectionAssert.AreEqual(new long?[] { 20, 20, 20, 9, null, null },
            result.Rows.Select(row => row.Revision).ToArray());
        Assert.AreEqual(JsonSerializer.Serialize(result), JsonSerializer.Serialize(WorkspaceChangeHistory.Project(snapshot)));
        CollectionAssert.AreEqual(result.Rows.Take(2).Select(row => row.Kind).ToArray(),
            WorkspaceChangeHistory.Project(snapshot, 2).Rows.Select(row => row.Kind).ToArray());
    }

    [TestMethod]
    public void Play_segment_ties_are_stable_and_status_never_asserts_a_canonical_commit()
    {
        var root = Play([PlayOperation("same-operation", 7), PlayOperation("z-failed", 8, failed: true)]) with
        {
            ImportedHistory = [Play([PlayOperation("same-operation", 3, completed: true)])]
        };
        var rows = WorkspaceChangeHistory.Project(Snapshot(new() { SessionPlaySettlement5712 = root })).Rows;
        CollectionAssert.AreEqual(new[] { 0, 1, 0 }, rows.Select(row => row.SegmentIndex).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 0, 1 }, rows.Select(row => row.EntryIndex).ToArray());
        CollectionAssert.AreEqual(new long?[] { 7, 3, 8 }, rows.Select(row => row.PlayOrdinal).ToArray());
        CollectionAssert.AreEqual(new[] { WorkspaceChangeObservation.Pending, WorkspaceChangeObservation.Recorded,
            WorkspaceChangeObservation.Failed }, rows.Select(row => row.Observation).ToArray());
        Assert.IsTrue(rows.All(row => row.Revision is null && row.Values.Count == 0));
    }

    [TestMethod]
    [DataRow(0, 0)]
    [DataRow(1, 1)]
    [DataRow(7, 7)]
    [DataRow(30, 30)]
    [DataRow(100, 100)]
    [DataRow(int.MaxValue, 100)]
    public void Limits_bound_returned_rows_and_report_exact_supported_omissions(int limit, int expected)
    {
        // Deliberately oldest-first: selection must scan beyond its retained output buffer.
        var receipts = Enumerable.Range(1, 137).Select(i => Reward(new Guid(i, 0, 0, new byte[8]), i + 1)).ToArray();
        var snapshot = Snapshot(new(CharacterAfterRunRewardReceipts: receipts));
        var result = WorkspaceChangeHistory.Project(snapshot, limit);
        Assert.HasCount(expected, result.Rows);
        Assert.AreEqual(expected, result.Coverage.EffectiveLimit);
        Assert.AreEqual(137, result.Coverage.SupportedEntryCount);
        Assert.AreEqual(137 - expected, result.Coverage.LimitOmittedCount);
        CollectionAssert.AreEqual(Enumerable.Range(1, 137).Reverse().Take(expected).Select(i => (long?)(i + 1)).ToArray(),
            result.Rows.Select(row => row.Revision).ToArray());
        Assert.HasCount(30, WorkspaceChangeHistory.Project(snapshot).Rows);
        Assert.HasCount(137, receipts);
    }

    [TestMethod]
    public void Invalid_arguments_are_rejected()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => WorkspaceChangeHistory.Project(null!));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => WorkspaceChangeHistory.Project(Snapshot(new()), -1));
    }

    [TestMethod]
    [DataRow("sr6")]
    [DataRow("unrecognized")]
    public void Other_editions_never_project_SR5_receipts(string ruleset)
    {
        var state = new WorkspaceDocumentAuxiliaryState(CharacterAfterRunRewardReceipts: [Reward(FirstId, 2)]);
        var current = Snapshot(state);
        var other = current with
        {
            Document = new WorkspaceDocument(new WorkspaceDocumentState(ruleset, 1, "workspace", PrivateText)
                { AuxiliaryState = state })
        };
        var result = WorkspaceChangeHistory.Project(other);
        Assert.HasCount(0, result.Rows);
        Assert.AreEqual(0, result.Coverage.SupportedEntryCount);
        Assert.IsFalse(result.Coverage.IsComplete);
        Assert.AreEqual("UnsupportedRuleset", result.Coverage.UnprojectedSources.Single());
        Assert.HasCount(1, WorkspaceChangeHistory.Project(current).Rows);
    }

    [TestMethod]
    public void Missing_history_and_revision_gaps_never_become_synthetic_events()
    {
        var empty = WorkspaceChangeHistory.Project(Snapshot(new()));
        Assert.HasCount(0, empty.Rows);
        Assert.AreEqual(0, empty.Coverage.SupportedEntryCount);
        Assert.AreEqual(0, empty.Coverage.LimitOmittedCount);
        Assert.IsNull(empty.Coverage.UnknownTransitionCount);
        Assert.IsFalse(empty.Coverage.IsComplete);
        var one = WorkspaceChangeHistory.Project(Snapshot(new(CharacterAfterRunRewardReceipts: [Reward(FirstId, 2)])));
        Assert.HasCount(1, one.Rows);
        Assert.IsNull(one.Coverage.UnknownTransitionCount);
        Assert.AreEqual(0, one.Coverage.LimitOmittedCount);
        Assert.IsFalse(one.Coverage.IsComplete);
    }

    [TestMethod]
    public void Current_condition_wizard_and_extension_data_report_coverage_without_inventing_rows()
    {
        var state = new WorkspaceDocumentAuxiliaryState
        {
            SessionCondition = new(PrivateText, 99, Condition()),
            WorkspaceWizardReceipts = [new(WorkspaceId, PrivateText, FirstId, Evidence, 98, 99, Evidence, null, Evidence)],
            ExtensionData = new Dictionary<string, JsonElement> { [PrivateText] = JsonSerializer.SerializeToElement(PrivateText) }
        };
        var result = WorkspaceChangeHistory.Project(Snapshot(state));
        Assert.HasCount(0, result.Rows);
        CollectionAssert.AreEqual(new[] { "ExtensionData", "SessionCondition", "WorkspaceWizardReceipts" },
            result.Coverage.UnprojectedSources.ToArray());
        Assert.IsFalse(result.Coverage.IsComplete);
        Assert.IsNull(result.Coverage.UnknownTransitionCount);
        Assert.IsFalse(JsonSerializer.Serialize(result).Contains(PrivateText, StringComparison.Ordinal));
    }

    [TestMethod]
    public void Settlement_and_explicit_no_award_preserve_recorded_balances_including_zero()
    {
        var result = WorkspaceChangeHistory.Project(Snapshot(new(
            CharacterAfterRunSettlementReceipts: [Settlement(10)],
            CharacterAfterRunRewardReceipts: [Reward(SecondId, 11, CharacterAfterRunRewardKind.NoAward)])));
        Assert.AreEqual(CharacterAfterRunRewardKind.NoAward, result.Rows[0].RewardKind);
        Assert.AreEqual(0m, Delta(result.Rows[0], WorkspaceChangeValue.Karma).Delta);
        Assert.AreEqual(0m, Delta(result.Rows[0], WorkspaceChangeValue.Nuyen).Delta);
        var settlement = result.Rows[1];
        Assert.AreEqual(new WorkspaceChangeValueDelta(WorkspaceChangeValue.Heat, 2, 5, 3), Delta(settlement, WorkspaceChangeValue.Heat));
        Assert.AreEqual(-1m, Delta(settlement, WorkspaceChangeValue.Notoriety).Delta);
        Assert.AreEqual(-6m, Delta(settlement, WorkspaceChangeValue.Karma).Delta);
        Assert.AreEqual(WorkspaceChangeObservation.Committed, settlement.Observation);
        Assert.AreEqual(FirstId.ToString("D"), settlement.OperationId);
        Assert.IsFalse(JsonSerializer.Serialize(result).Contains(PrivateText, StringComparison.Ordinal));
    }

    [TestMethod]
    public void Career_spend_exposes_catalog_identity_but_not_raw_source_owned_instance_or_authority()
    {
        var receipt = GearPurchase(SourceId);
        var snapshot = Snapshot(new() { CharacterCareerGearPurchaseReceipts = [receipt] });
        string before = JsonSerializer.Serialize(snapshot);
        var result = WorkspaceChangeHistory.Project(snapshot);
        var row = result.Rows.Single();
        Assert.AreEqual(WorkspaceChangeKind.CareerGearPurchase, row.Kind);
        Assert.AreEqual(new WorkspaceChangeValueDelta(WorkspaceChangeValue.Nuyen, 1000, 750, -250),
            Delta(row, WorkspaceChangeValue.Nuyen));
        Assert.AreEqual(new WorkspaceChangeSourceReference(WorkspaceChangeSourceKind.Gear, SourceId), row.Sources.Single());
        Assert.IsFalse(JsonSerializer.Serialize(result).Contains(PrivateText, StringComparison.Ordinal));
        Assert.IsFalse(JsonSerializer.Serialize(result).Contains(SecondId.ToString("D"), StringComparison.Ordinal));
        Assert.IsFalse(row.DisplayLabel.Contains(row.OperationId, StringComparison.Ordinal));
        Assert.AreEqual(before, JsonSerializer.Serialize(snapshot));
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<WorkspaceChangeHistoryRow>)result.Rows).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<WorkspaceChangeValueDelta>)row.Values).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<WorkspaceChangeSourceReference>)row.Sources).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<string>)result.Coverage.UnprojectedSources).Clear());
        Assert.HasCount(0, WorkspaceChangeHistory.Project(Snapshot(new()
            { CharacterCareerGearPurchaseReceipts = [GearPurchase(Guid.Empty)] })).Rows.Single().Sources);
    }

    [TestMethod]
    public void Initiation_costs_leave_unrecorded_balance_endpoints_unknown()
    {
        var quote = new CharacterCareerInitiationQuote(
            new(PrivateText, WorkspaceId.Value, PrivateText, 1, 9, 9, Evidence, Evidence, Evidence),
            new(SourceId), 0, 1, 6, null, false, 40, 1000, 13, 0, Evidence, [], [], [], []);
        var entry = new CharacterCareerInitiationEntry(new(FirstId, quote, Time.DateTime),
            SecondId, SourceId, SecondId, null, Evidence, Evidence, Evidence);
        var row = WorkspaceChangeHistory.Project(Snapshot(new() { CharacterCareerInitiationTransactions = [entry] })).Rows.Single();
        Assert.AreEqual(10L, row.Revision);
        Assert.AreEqual(new WorkspaceChangeValueDelta(WorkspaceChangeValue.Karma, 40, null, -13), Delta(row, WorkspaceChangeValue.Karma));
        Assert.AreEqual(new WorkspaceChangeValueDelta(WorkspaceChangeValue.Nuyen, 1000, null, 0), Delta(row, WorkspaceChangeValue.Nuyen));
        Assert.AreEqual(new WorkspaceChangeValueDelta(WorkspaceChangeValue.Grade, 0, 1, 1), Delta(row, WorkspaceChangeValue.Grade));
    }

    [TestMethod]
    public void Condition_transfer_has_only_after_observations_and_absent_condition_has_no_values()
    {
        var receipt = new SessionConditionTransferCanonicalReceipt(Transfer(), 42, Evidence, Evidence, Evidence);
        var result = WorkspaceChangeHistory.Project(Snapshot(new() { SessionConditionTransfers = [receipt] }));
        var row = result.Rows.Single();
        Assert.AreEqual(42L, row.Revision);
        Assert.AreEqual(new WorkspaceChangeValueDelta(WorkspaceChangeValue.PhysicalMonitorDamage, null, 10, null),
            Delta(row, WorkspaceChangeValue.PhysicalMonitorDamage));
        Assert.AreEqual(2m, Delta(row, WorkspaceChangeValue.OverflowDamage).After);
        Assert.IsTrue(row.Values.All(value => value.Before is null && value.Delta is null));
        var withoutCondition = receipt with { Intent = receipt.Intent with { Review = receipt.Intent.Review with { Condition = null } } };
        Assert.HasCount(0, WorkspaceChangeHistory.Project(Snapshot(new()
            { SessionConditionTransfers = [withoutCondition] })).Rows.Single().Values);
    }

    [TestMethod]
    [DataRow(CharacterSr5HealingTrack.Stun, WorkspaceChangeValue.StunDamage)]
    [DataRow(CharacterSr5HealingTrack.Physical, WorkspaceChangeValue.CumulativePhysicalDamage)]
    public void Recovery_healing_is_attributed_only_to_its_complete_operation(CharacterSr5HealingTrack track, WorkspaceChangeValue value)
    {
        var complete = Recovery(track);
        var retained = complete with { Command = complete.Command with
            { Request = complete.Command.Request with { OperationId = SecondId, Action = Sr5RecoveryAction.Cancel } } };
        var noCompletion = complete with { Command = complete.Command with
            { Request = complete.Command.Request with { OperationId = SourceId, Action = Sr5RecoveryAction.Roll } },
            Activity = complete.Activity with { Phase = Sr5RecoveryPhase.RollUnresolved, Completed = null } };
        var rows = WorkspaceChangeHistory.Project(Snapshot(new() { Sr5NaturalRecovery = new([retained, noCompletion, complete]) })).Rows;
        var healed = rows.Single(row => row.OperationId == FirstId.ToString("D"));
        Assert.AreEqual(new WorkspaceChangeValueDelta(value, 6, 4, -2), Delta(healed, value));
        Assert.AreEqual(new WorkspaceChangeValueDelta(WorkspaceChangeValue.Nuyen, null, null, -25), Delta(healed, WorkspaceChangeValue.Nuyen));
        Assert.AreEqual(Sr5RecoveryAction.Complete, healed.RecoveryAction);
        Assert.IsTrue(rows.Where(row => row.OperationId != healed.OperationId).All(row => row.Values.Count == 0));
        Assert.IsTrue(rows.All(row => row.Observation == WorkspaceChangeObservation.Recorded));
    }

    [TestMethod]
    public void Auxiliary_play_acknowledgements_and_nested_segments_are_reported_without_duplicate_events()
    {
        var play = Play([PlayOperation("retained-operation", 1)]) with
        {
            Transfers = [new(1, Transfer(), null)],
            ImportedHistory = [Play([]) with { ImportedHistory = [Play([PlayOperation("unread-nested-operation", 1)])] }]
        };
        var result = WorkspaceChangeHistory.Project(Snapshot(new() { SessionPlaySettlement5712 = play }));
        Assert.HasCount(1, result.Rows);
        Assert.AreEqual("retained-operation", result.Rows[0].OperationId);
        Assert.AreEqual(1, result.Coverage.SupportedEntryCount);
        Assert.AreEqual(0, result.Coverage.LimitOmittedCount);
        CollectionAssert.AreEqual(new[] { "SessionPlaySettlement5712.ImportedHistory.ImportedHistory",
            "SessionPlaySettlement5712.Transfers" }, result.Coverage.UnprojectedSources.ToArray());
    }

    // Small projection-only observations: these fixtures deliberately do not manufacture
    // coherent admission hashes. Only the production-backed roundtrip above is an admitted ledger.
    private static WorkspaceDocumentSnapshot Snapshot(WorkspaceDocumentAuxiliaryState auxiliary) =>
        new(WorkspaceId, new WorkspaceDocument(new WorkspaceDocumentState("sr5", 1, "workspace", PrivateText)
            { AuxiliaryState = auxiliary }), Time, 1000, 999);

    private static WorkspaceChangeValueDelta Delta(WorkspaceChangeHistoryRow row, WorkspaceChangeValue value) =>
        row.Values.Single(delta => delta.Value == value);

    private static CharacterAfterRunRewardReceipt Reward(Guid operationId, long revision,
        CharacterAfterRunRewardKind kind = CharacterAfterRunRewardKind.Award)
    {
        int karma = kind == CharacterAfterRunRewardKind.NoAward ? 0 : 8;
        int nuyen = kind == CharacterAfterRunRewardKind.NoAward ? 0 : 12500;
        var command = new CharacterAfterRunRewardCommand(WorkspaceId, operationId, SecondId,
            revision - 1, Evidence, Evidence, karma, nuyen, Time.DateTime, PrivateText,
            ExplicitlyConfirmed: true, Kind: kind);
        var before = new CharacterAfterRunRewardBeforeEvidence(WorkspaceId, revision - 1, revision - 1,
            Evidence, Evidence, 10, 1000, []);
        return new(operationId, SecondId, Evidence, revision - 1, revision, 10, 10 + karma, 1000, 1000 + nuyen,
            null, null, command, before, Evidence, Evidence);
    }

    private static CharacterAfterRunSettlementReceiptLedgerEntry Settlement(long revision)
    {
        var identity = new CharacterAfterRunSettlementIdentity(FirstId, SecondId, SourceId);
        var quote = new CharacterAfterRunSettlementQuote(identity, 2, 3, 5, 10, 2, 12, 6, -1, 5,
            7, 0, 7, 25, 6, 19, [], Evidence, Evidence, [], true, CharacterAfterRunSettlementBlocker.None,
            Evidence, Evidence, Evidence, Evidence, Evidence);
        var receipt = new CharacterAfterRunSettlementReceipt(FirstId, identity, 2, 5, 10, 12, 6, 5, 7, 7,
            25, 19, 6, [], SecondId, -6, PrivateText, Evidence, Evidence, Evidence, Evidence,
            Evidence, Evidence, Evidence, Evidence, Evidence);
        return new(CharacterAfterRunSettlementReceiptLedgerIntegrity.EntryV1, FirstId, revision - 1,
            revision, Evidence, Evidence, Evidence, Evidence, Evidence, quote, receipt, Evidence);
    }

    private static CharacterCareerGearPurchaseReceipt GearPurchase(Guid sourceId)
    {
        var request = new CharacterCareerGearPurchaseRequest(WorkspaceId, FirstId, sourceId, 1, 1, Time.DateTime);
        var command = new CharacterCareerGearPurchaseCommand(request,
            new(PrivateText, WorkspaceId, 9, Evidence, Evidence, Evidence, Evidence), true);
        var source = new CharacterCareerGearPurchaseSource(sourceId, PrivateText, PrivateText, PrivateText, Evidence, Evidence, Evidence);
        var quote = new CharacterCareerGearPurchaseQuote(source, PrivateText, PrivateText, 1000, 250, 250, 750,
            0, "", SecondId, SecondId, PrivateText);
        return new(command, quote, Evidence, 10, Evidence, Evidence, Evidence);
    }

    private static SessionPlayConditionState5412 Condition() => new(10, 10, 10, 3, 2, 4, 4, null, null);

    private static SessionPlayAuthority Authority() => new(
        new(PrivateText, new(WorkspaceId.Value, "revision-9", "sr5", Evidence), Evidence, Evidence), [],
        new([], [], null, null, null, null, null, null, PrivateText), true, [], []);

    private static SessionConditionTransferIntent Transfer() => new(
        new("condition-operation", PrivateText, WorkspaceId.Value, PrivateText, Evidence, PrivateText,
            new(Evidence, Condition(), Evidence),
            new(Authority(), 9, 9, PrivateText, PrivateText, Evidence, Evidence), Evidence), Time);

    private static SessionPlaySettlementContinuation5712 Play(IReadOnlyList<SessionPlayStoredOperation> operations) =>
        new(new(PrivateText, Authority(), Time), operations, [], [], Transfer(), Evidence);

    private static SessionPlayStoredOperation PlayOperation(string operationId, long ordinal, bool completed = false, bool failed = false)
    {
        var intent = new SessionPlayOperation(operationId, Evidence, PrivateText, PrivateText,
            Authority().Binding.Version, [], PrivateText, Time);
        SessionPlayOperationResult? result = completed || failed
            ? new(operationId, Evidence, null, null, failed ? SessionPlayFailures.Invalid(PrivateText) : null, Time) : null;
        return new(ordinal, intent, result);
    }

    private static Sr5RecoveryOperation Recovery(CharacterSr5HealingTrack track)
    {
        var request = new Sr5RecoveryRequest(WorkspaceId, FirstId, SecondId, Sr5RecoveryAction.Complete, track, Time, Time);
        var command = new Sr5RecoveryCommand(request, PrivateText, 9, Evidence, Evidence, Evidence, Evidence, true);
        var quote = new CharacterSr5HealingQuote(WorkspaceId, 9, 1, SecondId, track, 6, 4, 4, 8, [], 8, 25,
            TimeSpan.FromHours(1), Time, Evidence, Evidence, Evidence, Evidence,
            new(PrivateText, PrivateText, Evidence), [], true, CharacterSr5HealingBlocker.None, Evidence);
        var reservation = new CharacterSr5HealingReservation(1,
            new(FirstId, SecondId, WorkspaceId, 9, 1, Time, Time.AddHours(1), Evidence, Evidence), Time, PrivateText, Evidence);
        var completion = new CharacterSr5HealingCompletionReceipt(FirstId, SecondId, WorkspaceId,
            9, 10, 1, 2, track, 6, 4, 2, 25, Evidence, Evidence, Evidence, Evidence, Evidence);
        return new(command, Evidence, new(quote, reservation, Sr5RecoveryPhase.Completed, Evidence, Completed: completion),
            10, Evidence, Evidence, Evidence);
    }

    private static void Finalize(ReadyContext context)
    {
        var loaded = context.Finalizer.Load(new(context.WorkspaceId));
        Assert.IsNotNull(loaded.Value, string.Join(",", loaded.Blockers));
        Assert.IsNotNull(loaded.Value.StartingCashSource);
        var cash = new CharacterCreationStartingCashChoice(loaded.Value.StartingCashSource.AuthorityDigest,
            loaded.Value.StartingCashSource.Dice);
        var review = context.Finalizer.Review(new(loaded.Value.Binding) { StartingCash = cash });
        Assert.IsNotNull(review.Value, string.Join(",", review.Blockers));
        Assert.IsNotNull(review.Value.Plan, string.Join(",", review.Value.Blockers));
        var applied = context.Finalizer.Confirm(new(loaded.Value.Binding, review.Value.PreviewDigest,
            review.Value.Plan.PlanDigest, "history-projection-finalization", ExplicitlyConfirmed: true) { StartingCash = cash });
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, applied.Outcome, string.Join(",", applied.Blockers));
    }
}
