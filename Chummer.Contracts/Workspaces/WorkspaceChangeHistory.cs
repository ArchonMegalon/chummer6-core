using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;

namespace Chummer.Contracts.Workspaces;

public enum WorkspaceChangeKind
{
    AfterRunSettlement, AfterRunReward, CareerReputation, CareerQuality,
    CareerInitiation, CareerPower, CareerGearPurchase, CareerSpellLearning,
    CareerComplexFormLearning, CareerLifestylePayment, CareerLifestyleMaintenance,
    CareerContacts, ConditionTransfer, NaturalRecovery, PlayOperation
}

public enum WorkspaceChangeValue
{
    Karma, Nuyen, Heat, StreetCred, Notoriety, PublicAwareness, Grade,
    PowerRating, RemainingPowerPoints, LifestyleCostPerInterval,
    PhysicalMonitorDamage, StunDamage, OverflowDamage, CumulativePhysicalDamage
}

public enum WorkspaceChangeSourceKind { Quality, Power, Gear, Spell, ComplexForm, Lifestyle }

/// <summary>Catalog identity only; never source XML, an owned instance, or permission to resolve a source.</summary>
public sealed record WorkspaceChangeSourceReference(WorkspaceChangeSourceKind Kind, Guid SourceId);

/// <summary>
/// Only recorded numeric observations. Null is unknown, not zero. Delta comes from recorded
/// endpoints or an explicit signed change/cost. Values are historical, not current balances. The list is
/// deliberately non-exhaustive: an empty list does not mean that nothing changed.
/// </summary>
public sealed record WorkspaceChangeValueDelta(
    WorkspaceChangeValue Value, decimal? Before, decimal? After, decimal? Delta);

public enum WorkspaceChangeObservation { Committed, Recorded, Pending, Failed }

/// <summary>
/// Read-only display data. OperationId is copied from the original operation/transaction, never
/// generated or interpolated into DisplayLabel. Revision is the receipt's canonical workspace
/// revision, or null when unavailable (Play). SegmentIndex and EntryIndex are zero-based source
/// positions, not event IDs. PlayOrdinal is the retained journal ordinal, not a workspace revision.
/// DisplayLabel is fixed English fallback text; native surfaces may localize using Kind.
/// Treat OperationId and source positions as opaque local correlation data, not display text.
/// </summary>
public sealed record WorkspaceChangeHistoryRow(
    WorkspaceChangeKind Kind, string OperationId, long? Revision,
    WorkspaceChangeObservation Observation, string DisplayLabel,
    IReadOnlyList<WorkspaceChangeValueDelta> Values,
    IReadOnlyList<WorkspaceChangeSourceReference> Sources,
    int SegmentIndex, int EntryIndex, long? PlayOrdinal = null)
{
    public CharacterAfterRunRewardKind? RewardKind { get; init; }
    public Sr5RecoveryAction? RecoveryAction { get; init; }
}

/// <summary>
/// SupportedEntryCount includes retained operations, including pending Play intents. LimitOmittedCount
/// counts only supported entries removed by the output limit. UnprojectedSources names present data
/// that was not projected; it does not count unknown transitions. No snapshot proves a complete
/// history: generic writes, old imports, external GM history, and missing receipts remain unknown.
/// An empty Rows list means no supported entries were returned, never that the runner never changed.
/// UnprojectedSources contains fixed source/group names only, never extension keys or payload text.
/// </summary>
public sealed record WorkspaceChangeHistoryCoverage(
    int EffectiveLimit, int SupportedEntryCount, int LimitOmittedCount,
    IReadOnlyList<string> UnprojectedSources)
{
    public bool IsComplete { get; }
    public long? UnknownTransitionCount { get; }
}

public sealed record WorkspaceChangeHistoryResult(
    IReadOnlyList<WorkspaceChangeHistoryRow> Rows, WorkspaceChangeHistoryCoverage Coverage);

/// <summary>
/// Shared, pure SR5 display projection for desktop and Android. Call Project(snapshot, limit: 30)
/// with a trusted, current, owner-bound local observation. This method neither admits imported
/// candidates nor validates ownership, receipt integrity, freshness, or replay authority.
/// It reads only typed auxiliary state, never character payloads, extension bodies, clocks,
/// stores, or services. Do not persist the result as another ledger or use it to execute anything.
/// </summary>
/// <remarks>
/// Limits range from zero (coverage only) to MaximumRows; larger requests are capped and negative
/// requests throw. Retained working rows and output are bounded; scanning is linear in the supplied
/// admitted ledgers, with at most MaximumRows comparisons per entry. Ordering is revision descending
/// (unknown last), then kind, ordinal operation ID, segment index and entry index ascending. Ties
/// express no causal order. Play segments are flat as defined by the continuation contract; only
/// operations are projected, never duplicated transfer/recovery acknowledgements or event payloads.
/// No timestamps or events are inferred from revision gaps, current condition, or character XML.
/// Numeric values cover selected recorded balances only. Condition transfers have after-observations
/// but no asserted before-values; recovery deltas occur only on a completed healing receipt.
/// Initiation costs and contact/recovery deltas do not assert unrecorded balance endpoints.
/// Creation, wizard, remaining Career lanes, sustained spells, and ancillary Play journals are
/// explicitly reported when present. GM history is outside WorkspaceDocumentSnapshot altogether.
/// Consumers should show the incomplete-coverage state even when LimitOmittedCount is zero.
/// The caller must keep the observation stable during this synchronous call; the result retains
/// no mutable receipt lists, executable commands, owner fields, or payloads.
/// </remarks>
public static class WorkspaceChangeHistory
{
    public const int MaximumRows = 100;
    private static readonly IReadOnlyList<string> UnsupportedRuleset =
        Array.AsReadOnly(new[] { "UnsupportedRuleset" });

    public static WorkspaceChangeHistoryResult Project(WorkspaceDocumentSnapshot snapshot, int limit = 30)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        int effectiveLimit = Math.Min(limit, MaximumRows);
        // A familiar receipt shape in a different edition does not establish
        // SR5 semantics. Expose the gap before reading any of its ledgers.
        if (!string.Equals(snapshot.Document.RulesetId, "sr5", StringComparison.OrdinalIgnoreCase))
            return new(Array.Empty<WorkspaceChangeHistoryRow>(),
                new(effectiveLimit, 0, 0, UnsupportedRuleset));

        WorkspaceDocumentAuxiliaryState state = snapshot.Document.AuxiliaryState;
        var rows = new List<WorkspaceChangeHistoryRow>(effectiveLimit);
        var unprojected = new SortedSet<string>(StringComparer.Ordinal);
        int count = 0;

        void Add(WorkspaceChangeHistoryRow row)
        {
            count++;
            if (effectiveLimit == 0)
                return;
            int position = rows.BinarySearch(row, RowComparer.Instance);
            if (position < 0)
                position = ~position;
            if (position >= effectiveLimit)
                return;
            rows.Insert(position, row);
            if (rows.Count > effectiveLimit)
                rows.RemoveAt(effectiveLimit);
        }

        void Read<T>(IReadOnlyList<T>? entries, Func<T, int, WorkspaceChangeHistoryRow> project)
        {
            if (entries is null)
                return;
            for (int i = 0; i < entries.Count; i++)
                Add(project(entries[i], i));
        }

        Read(state.CharacterAfterRunSettlementReceipts, (entry, i) =>
        {
            CharacterAfterRunSettlementReceipt r = entry.Receipt;
            return Row(WorkspaceChangeKind.AfterRunSettlement, entry.TransactionId, entry.CommittedWorkspaceRevision, i,
                [Value(WorkspaceChangeValue.Heat, r.HeatBefore, r.HeatAfter),
                 Value(WorkspaceChangeValue.StreetCred, r.StreetCredBefore, r.StreetCredAfter),
                 Value(WorkspaceChangeValue.Notoriety, r.NotorietyBefore, r.NotorietyAfter),
                 Value(WorkspaceChangeValue.PublicAwareness, r.PublicAwarenessBefore, r.PublicAwarenessAfter),
                 Value(WorkspaceChangeValue.Karma, r.KarmaBefore, r.KarmaAfter)]);
        });
        Read(state.CharacterAfterRunRewardReceipts, (r, i) =>
            Row(WorkspaceChangeKind.AfterRunReward, r.OperationId, r.CommittedWorkspaceRevision, i,
                [Value(WorkspaceChangeValue.Karma, r.KarmaBefore, r.KarmaAfter),
                 Value(WorkspaceChangeValue.Nuyen, r.NuyenBefore, r.NuyenAfter)])
                with { RewardKind = r.Kind });
        Read(state.CharacterCareerReputationReceipts, (r, i) =>
            Row(WorkspaceChangeKind.CareerReputation, r.Command.Request.OperationId, r.CommittedWorkspaceRevision, i,
                [Value(WorkspaceChangeValue.StreetCred, r.Quote.Before.TotalStreetCred, r.Quote.After.TotalStreetCred),
                 Value(WorkspaceChangeValue.Notoriety, r.Quote.Before.TotalNotoriety, r.Quote.After.TotalNotoriety),
                 Value(WorkspaceChangeValue.PublicAwareness, r.Quote.Before.TotalPublicAwareness, r.Quote.After.TotalPublicAwareness)]));
        Read(state.CharacterCareerQualityTransactions, (r, i) =>
            Row(WorkspaceChangeKind.CareerQuality, r.Receipt.TransactionId, r.Receipt.WorkspaceRevisionAfter, i,
                [Value(WorkspaceChangeValue.Karma, r.Receipt.CharacterKarmaBefore, r.Receipt.CharacterKarmaAfter)],
                Source(WorkspaceChangeSourceKind.Quality, r.Receipt.Identity.SourceId)));
        Read(state.CharacterCareerInitiationTransactions, (r, i) =>
            Row(WorkspaceChangeKind.CareerInitiation, r.Plan.TransactionId, r.Plan.TargetWorkspaceRevision, i,
                [new(WorkspaceChangeValue.Karma, r.Plan.Quote.KarmaBefore, null, -(decimal)r.Plan.Quote.KarmaCost),
                 new(WorkspaceChangeValue.Nuyen, r.Plan.Quote.NuyenBefore, null, -r.Plan.Quote.NuyenCost),
                 Value(WorkspaceChangeValue.Grade, r.Plan.Quote.CurrentGrade, r.Plan.Quote.NextGrade)]));
        Read(state.CharacterCareerPowerTransactions, (r, i) =>
            Row(WorkspaceChangeKind.CareerPower, r.Plan.Command.TransactionId, r.Plan.TargetWorkspaceRevision, i,
                [Value(WorkspaceChangeValue.PowerRating, r.Plan.Quote.Current.TotalRating, r.Plan.Quote.Proposed.TotalRating),
                 Value(WorkspaceChangeValue.RemainingPowerPoints, r.Plan.Quote.CurrentRemainingPoints, r.Plan.Quote.ProposedRemainingPoints)],
                Source(WorkspaceChangeSourceKind.Power, r.Plan.Command.Identity.SourceId)));
        Read(state.CharacterCareerGearPurchaseReceipts, (r, i) =>
            Row(WorkspaceChangeKind.CareerGearPurchase, r.Command.Request.OperationId, r.CommittedWorkspaceRevision, i,
                [Value(WorkspaceChangeValue.Nuyen, r.Quote.NuyenBefore, r.Quote.NuyenAfter)],
                Source(WorkspaceChangeSourceKind.Gear, r.Quote.Source.SourceId)));
        Read(state.CharacterCareerSpellLearningReceipts, (r, i) =>
            Row(WorkspaceChangeKind.CareerSpellLearning, r.Command.Request.OperationId, r.CommittedWorkspaceRevision, i,
                [Value(WorkspaceChangeValue.Karma, r.Quote.KarmaBefore, r.Quote.KarmaAfter)],
                Source(WorkspaceChangeSourceKind.Spell, r.Quote.SourceId)));
        Read(state.CharacterCareerComplexFormLearningReceipts, (r, i) =>
            Row(WorkspaceChangeKind.CareerComplexFormLearning, r.Command.Request.OperationId, r.CommittedWorkspaceRevision, i,
                [Value(WorkspaceChangeValue.Karma, r.Quote.KarmaBefore, r.Quote.KarmaAfter)],
                Source(WorkspaceChangeSourceKind.ComplexForm, r.Quote.SourceId)));
        Read(state.CharacterCareerLifestylePaymentReceipts, (r, i) =>
            Row(WorkspaceChangeKind.CareerLifestylePayment, r.Command.Request.OperationId, r.CommittedWorkspaceRevision, i,
                [Value(WorkspaceChangeValue.Nuyen, r.Quote.Inputs.Nuyen, r.Quote.NuyenAfter)]));
        Read(state.CharacterCareerLifestyleMaintenanceReceipts, (r, i) =>
            Row(WorkspaceChangeKind.CareerLifestyleMaintenance, r.Command.Request.OperationId, r.CommittedWorkspaceRevision, i,
                r.Command.Request.Kind == CharacterCareerLifestyleMaintenanceKind.Delete ? [] :
                [Value(WorkspaceChangeValue.LifestyleCostPerInterval, r.Quote.PreviousCostPerInterval, r.Quote.CostPerInterval)],
                Source(WorkspaceChangeSourceKind.Lifestyle, r.Quote.SourceId)));
        Read(state.CharacterCareerContactsReceipts, (r, i) =>
            Row(WorkspaceChangeKind.CareerContacts, r.Command.Request.OperationId, r.CommittedWorkspaceRevision, i,
                [new(WorkspaceChangeValue.Karma, null, null, r.Quote.KarmaDelta),
                 new(WorkspaceChangeValue.Nuyen, null, null, r.Quote.NuyenDelta)]));
        Read(state.SessionConditionTransfers, (r, i) =>
        {
            SessionPlayConditionState5412? condition = r.Intent.Review.Condition?.Current;
            return Row(WorkspaceChangeKind.ConditionTransfer, r.Intent.Review.OperationId, r.RecordedRevision, i,
                condition is null ? [] :
                [Value(WorkspaceChangeValue.PhysicalMonitorDamage, null, condition.Physical),
                 Value(WorkspaceChangeValue.StunDamage, null, condition.Stun),
                 Value(WorkspaceChangeValue.OverflowDamage, null, condition.Overflow)]);
        });
        Read(state.Sr5NaturalRecovery?.Operations, (r, i) =>
        {
            // Later operations may retain a Completed activity. Attribute the healing once,
            // only to its explicit Complete operation, never to the activity's present phase.
            CharacterSr5HealingCompletionReceipt? completion =
                r.Command.Request.Action == Sr5RecoveryAction.Complete ? r.Activity.Completed : null;
            return Row(WorkspaceChangeKind.NaturalRecovery, r.Command.Request.OperationId, r.RecordedRevision, i,
                completion is null ? [] :
                [Value(completion.Track == CharacterSr5HealingTrack.Stun ? WorkspaceChangeValue.StunDamage :
                    WorkspaceChangeValue.CumulativePhysicalDamage, completion.DamageBoxesBefore, completion.DamageBoxesAfter),
                 new(WorkspaceChangeValue.Nuyen, null, null, -(decimal)completion.NuyenCost)])
                with { Observation = WorkspaceChangeObservation.Recorded, RecoveryAction = r.Command.Request.Action };
        });

        void ReadPlay(SessionPlaySettlementContinuation5712 segmentState, int segment)
        {
            for (int i = 0; i < segmentState.Operations.Count; i++)
            {
                SessionPlayStoredOperation operation = segmentState.Operations[i];
                Add(Row(WorkspaceChangeKind.PlayOperation, operation.Intent.OperationId, null, i, []) with
                {
                    SegmentIndex = segment,
                    PlayOrdinal = operation.Ordinal,
                    Observation = operation.Result is null ? WorkspaceChangeObservation.Pending :
                        operation.Result.Failure is not null ? WorkspaceChangeObservation.Failed : WorkspaceChangeObservation.Recorded
                });
            }
            // These may acknowledge canonical receipts already projected above. Do not duplicate them.
            if (segmentState.Transfers.Count > 0) unprojected.Add("SessionPlaySettlement5712.Transfers");
            if (segmentState.Recoveries.Count > 0) unprojected.Add("SessionPlaySettlement5712.Recoveries");
            if (segmentState.Focuses7490 is { Count: > 0 }) unprojected.Add("SessionPlaySettlement5712.Focuses7490");
            if (segmentState.Calendars is { Count: > 0 }) unprojected.Add("SessionPlaySettlement5712.Calendars");
        }
        if (state.SessionPlaySettlement5712 is { } play)
        {
            ReadPlay(play, 0);
            if (play.ImportedHistory is { } history)
                for (int i = 0; i < history.Count; i++)
                {
                    ReadPlay(history[i], i + 1);
                    if (history[i].ImportedHistory is { Count: > 0 })
                        unprojected.Add("SessionPlaySettlement5712.ImportedHistory.ImportedHistory");
                }
        }

        void Omit(string name, bool present)
        {
            if (present) unprojected.Add(name);
        }
        Omit(nameof(state.CharacterCareerQualityCorrections), state.CharacterCareerQualityCorrections is { Count: > 0 });
        Omit(nameof(state.CharacterCareerCustomDrugPurchaseReceipts), state.CharacterCareerCustomDrugPurchaseReceipts is { Count: > 0 });
        Omit(nameof(state.CharacterCareerImplantCommerceReceipts), state.CharacterCareerImplantCommerceReceipts is { Count: > 0 });
        Omit(nameof(state.CharacterCareerFreeSpriteConversionReceipts), state.CharacterCareerFreeSpriteConversionReceipts is { Count: > 0 });
        Omit(nameof(state.CharacterCareerSpiritFetteringReceipts), state.CharacterCareerSpiritFetteringReceipts is { Count: > 0 });
        Omit(nameof(state.CharacterCareerFocusBondingReceipts), state.CharacterCareerFocusBondingReceipts is { Count: > 0 });
        Omit(nameof(state.CharacterCareerGearEquipmentReceipts), state.CharacterCareerGearEquipmentReceipts is { Count: > 0 });
        Omit(nameof(state.CharacterCareerLoadoutPresets), state.CharacterCareerLoadoutPresets is { Count: > 0 });
        Omit(nameof(state.RunContactPlan), state.RunContactPlan is not null);
        Omit(nameof(state.CharacterCareerGearSaleReceipts), state.CharacterCareerGearSaleReceipts is { Count: > 0 });
        Omit(nameof(state.CharacterCareerSpecializationReceipts), state.CharacterCareerSpecializationReceipts is { Count: > 0 });
        Omit(nameof(state.CharacterCareerMartialAcquisitionReceipts), state.CharacterCareerMartialAcquisitionReceipts is { Count: > 0 });
        Omit(nameof(state.Sr6CareerAttributeReceipts), state.Sr6CareerAttributeReceipts is { Count: > 0 });
        Omit(nameof(state.CharacterSustainedSpellReceipts), state.CharacterSustainedSpellReceipts is { Count: > 0 });
        Omit(nameof(state.WorkspaceWizardReceipts), state.WorkspaceWizardReceipts is { Count: > 0 });
        Omit(nameof(state.SessionCondition), state.SessionCondition is not null);
        Omit(nameof(state.ExtensionData), state.ExtensionData is { Count: > 0 });
        Omit("CreationHistory", HasCreationHistory(state));

        return new(rows.AsReadOnly(), new(effectiveLimit, count, count - rows.Count,
            Array.AsReadOnly(unprojected.ToArray())));
    }

    private static bool HasCreationHistory(WorkspaceDocumentAuxiliaryState s) =>
        s.CharacterCreationFoundationDraft is not null || s.CharacterCreationPrerequisiteDraft is not null ||
        s.CharacterCreationAttributesDraft is not null || s.CharacterCreationSkillsDraft is not null ||
        s.CharacterCreationSkillsReceipts is { Count: > 0 } || s.CharacterCreationMagicResonanceDraft is not null ||
        s.CharacterCreationMagicResonanceReceipts is { Count: > 0 } || s.CharacterCreationContactReceipts is { Count: > 0 } ||
        s.CharacterCreationBootstrapBinding is not null || s.CharacterCreationQualitiesDraft is not null ||
        s.CharacterCreationQualitiesReceipts is { Count: > 0 } || s.CharacterCreationLifestyleReceipts is { Count: > 0 } ||
        s.CharacterCreationResourcesDraft is not null || s.CharacterCreationResourcesReceipts is { Count: > 0 } ||
        s.CharacterCreationGearDraft is not null || s.CharacterCreationGearReceipts is { Count: > 0 } ||
        s.LifeModuleDecisionAcceptances is { Count: > 0 } || s.CharacterCreationFinalizationReceipts is { Count: > 0 } ||
        s.CharacterCreationFinalizationArchive is not null || s.CharacterCreationKarmaMetatypeDecisions is { Count: > 0 } ||
        s.CharacterCreationContactsDraft is not null || s.Sr6CreationFoundationDecisions is { Count: > 0 } ||
        s.Sr6CreationFinalizationArchive is not null || s.CharacterCreationLifestylesDraft is not null ||
        s.CharacterCreationLoadoutDraft is not null || s.CharacterCreationLoadoutReceipts is { Count: > 0 } ||
        s.Sr6LifePathReceipts is { Count: > 0 } || s.Sr6LifePathPlayerStoryReceipts is { Count: > 0 } ||
        s.Sr6LifePathProfileReceipts is { Count: > 0 } || s.CharacterCreationCompletionDrafts is { Count: > 0 } ||
        s.CharacterCreationAugmentationDraft is not null || s.CharacterCreationAugmentationReceipts is { Count: > 0 };

    private static WorkspaceChangeValueDelta Value(WorkspaceChangeValue value, decimal? before, decimal? after) =>
        new(value, before, after, before is { } b && after is { } a ? a - b : null);

    private static WorkspaceChangeSourceReference[] Source(WorkspaceChangeSourceKind kind, Guid id) =>
        id == Guid.Empty ? [] : [new(kind, id)];

    private static WorkspaceChangeHistoryRow Row(WorkspaceChangeKind kind, Guid operationId, long revision,
        int index, WorkspaceChangeValueDelta[] values, WorkspaceChangeSourceReference[]? sources = null) =>
        Row(kind, operationId.ToString("D"), revision, index, values, sources);

    private static WorkspaceChangeHistoryRow Row(WorkspaceChangeKind kind, string operationId, long? revision,
        int index, WorkspaceChangeValueDelta[] values, WorkspaceChangeSourceReference[]? sources = null) =>
        new(kind, operationId, revision, WorkspaceChangeObservation.Committed, Label(kind),
            Array.AsReadOnly(values), Array.AsReadOnly(sources ?? []), 0, index);

    private static string Label(WorkspaceChangeKind kind) => kind switch
    {
        WorkspaceChangeKind.AfterRunSettlement => "After Run settlement",
        WorkspaceChangeKind.AfterRunReward => "After Run reward",
        WorkspaceChangeKind.CareerReputation => "Career reputation",
        WorkspaceChangeKind.CareerQuality => "Career quality",
        WorkspaceChangeKind.CareerInitiation => "Career initiation or submersion",
        WorkspaceChangeKind.CareerPower => "Career power",
        WorkspaceChangeKind.CareerGearPurchase => "Career gear purchase",
        WorkspaceChangeKind.CareerSpellLearning => "Career spell learning",
        WorkspaceChangeKind.CareerComplexFormLearning => "Career complex form learning",
        WorkspaceChangeKind.CareerLifestylePayment => "Career lifestyle payment",
        WorkspaceChangeKind.CareerLifestyleMaintenance => "Career lifestyle change",
        WorkspaceChangeKind.CareerContacts => "Career contact change",
        WorkspaceChangeKind.ConditionTransfer => "Condition transfer",
        WorkspaceChangeKind.NaturalRecovery => "Natural recovery operation",
        WorkspaceChangeKind.PlayOperation => "Play operation",
        _ => "Recorded change"
    };

    private sealed class RowComparer : IComparer<WorkspaceChangeHistoryRow>
    {
        internal static readonly RowComparer Instance = new();

        public int Compare(WorkspaceChangeHistoryRow? x, WorkspaceChangeHistoryRow? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return 1;
            if (y is null) return -1;
            int result = Nullable.Compare(y.Revision, x.Revision);
            if (result != 0) return result;
            result = x.Kind.CompareTo(y.Kind);
            if (result != 0) return result;
            result = StringComparer.Ordinal.Compare(x.OperationId, y.OperationId);
            if (result != 0) return result;
            result = x.SegmentIndex.CompareTo(y.SegmentIndex);
            return result != 0 ? result : x.EntryIndex.CompareTo(y.EntryIndex);
        }
    }
}
