using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Owners;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Workspaces;

/// <summary>
/// Once-only consumption and timed-state persistence for an already admitted
/// plan. This is not a pharmacology compiler. The retained-source rule owner
/// admits the ordinary table-ruling route through BuildAdmitted.
/// </summary>
public static class WorkspaceDrugDoseLifecycle
{
    public const string StateKey = "Chummer.WorkspaceDrugDoseLifecycle.v1";
    public const string MissingAuthority = "Drug application requires complete retained lifecycle authority (timing, effects, stacking and aftermath). No dose was consumed.";
    private static string Hash<T>(T value) => WorkspaceWizardTransaction.Hash(value);
    private static bool Hex(string? value) => value is { Length: 64 }
        && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool Time(WorkspaceDrugDoseTime? value) => value is { Seconds: >= 0 }
        && !string.IsNullOrWhiteSpace(value.ClockId) && value.ClockId.Length <= 128;
    public static bool IsAction(WorkspaceWizardAction? action) => action is WorkspaceDrugDoseApply or WorkspaceDrugDoseAdvanceTime;
    public static bool ValidAction(WorkspaceWizardAction? action) => action switch
    {
        WorkspaceDrugDoseApply a => a.TargetDrugId != Guid.Empty && Hex(a.PlanDigest) && Time(a.Time)
            && (a.TableRuling is null || WorkspaceDrugDoseTableRules.ValidRuling(a.TableRuling)),
        WorkspaceDrugDoseAdvanceTime a => Time(a.ExpectedTime) && Time(a.Time)
            && a.ExpectedTime.ClockId == a.Time.ClockId && a.Time.Seconds > a.ExpectedTime.Seconds,
        _ => false
    };

    // Explicit, versioned action identity also works before wire polymorphism
    // is registered. No caller-supplied plan/effect object is in this digest.
    public static string RequestDigest(WorkspaceWizardRequest r) => r.Action switch
    {
        WorkspaceDrugDoseApply { TableRuling: not null } a => Hash(new { r.WorkspaceId, r.ExpectedContentRevision, r.OperationId,
            Operation = "drug-dose-table-apply-v1", a.TargetDrugId, a.PlanDigest, a.Time, a.TableRuling }),
        WorkspaceDrugDoseApply a => Hash(new { r.WorkspaceId, r.ExpectedContentRevision, r.OperationId,
            Operation = "drug-dose-apply-v1", a.TargetDrugId, a.PlanDigest, a.Time }),
        WorkspaceDrugDoseAdvanceTime a => Hash(new { r.WorkspaceId, r.ExpectedContentRevision, r.OperationId,
            Operation = "drug-dose-time-v1", a.ExpectedTime, a.Time }),
        _ => throw new InvalidOperationException("Unsupported dose lifecycle action.")
    };
    public static string PlanDigest(WorkspaceDrugDosePlan plan) => Hash(plan);

    public static WorkspaceWizardRequest CreateTimeRequest(WorkspaceStoredDocument saved, OwnerScope owner,
        WorkspaceDrugDoseTime time)
    {
        var state = Read(saved, owner) ?? throw new InvalidOperationException("No saved dose clock exists.");
        var action = new WorkspaceDrugDoseAdvanceTime(state.Time, time);
        Require(ValidAction(action));
        return new(saved.Id, saved.ContentRevision,
            WorkspaceDrugDoseTableRules.OperationIdentity(owner, saved.Id, saved.ContentRevision, action), action);
    }

    // A server-side admission bound to the exact owner lease and complete saved
    // image. It is intentionally not serializable or accepted by workspace APIs.
    public sealed class Admission
    {
        internal Admission(OwnerContextStamp stamp, WorkspaceStoredDocument saved, WorkspaceDrugDosePlan plan)
        { Stamp = stamp; WorkspaceId = saved.Id; Revision = saved.ContentRevision;
          PayloadDigest = Hash(saved.Document.Content); AuxiliaryDigest = saved.Document.AuxiliaryStateDigest; Plan = plan; }
        internal OwnerContextStamp Stamp { get; }
        internal CharacterWorkspaceId WorkspaceId { get; }
        internal long Revision { get; }
        internal string PayloadDigest { get; }
        internal string AuxiliaryDigest { get; }
        internal WorkspaceDrugDosePlan Plan { get; }
    }

    /// <summary>Called only by a Core rule owner after full rule admission.
    /// Structural checks here cannot establish product-supported rule coverage.</summary>
    public static Admission AdmitResolvedPlan(IOwnerContextLeaseAccessor owners, OwnerContextStamp stamp,
        IOwnerContextLease lease, WorkspaceStoredDocument saved, WorkspaceDrugDosePlan resolvedPlan)
    {
        Owner(owners, stamp, lease);
        Require(saved.Document.RulesetId == "sr5" && saved.Document.Format == WorkspaceDocumentFormat.NativeXml
            && saved.ContentRevision > 0 && saved.ContentRevision < long.MaxValue && saved.SavedRevision == saved.ContentRevision);
        // Detach the authority's mutable lists before issuing the admission.
        var plan = JsonSerializer.Deserialize<WorkspaceDrugDosePlan>(JsonSerializer.SerializeToUtf8Bytes(resolvedPlan));
        Require(ValidPlan(plan));
        return new(stamp, saved, plan!);
    }

    public static WorkspaceDocument BuildAdmitted(IOwnerContextLeaseAccessor owners, OwnerContextStamp stamp,
        IOwnerContextLease lease, WorkspaceStoredDocument saved, WorkspaceWizardRequest request,
        Admission admission, out WorkspaceWizardReceipt receipt)
    {
        Owner(owners, stamp, lease);
        Require(admission.Stamp == stamp && admission.WorkspaceId == saved.Id
            && admission.Revision == saved.ContentRevision && admission.PayloadDigest == Hash(saved.Document.Content)
            && admission.AuxiliaryDigest == saved.Document.AuxiliaryStateDigest);
        return Build(saved, request, stamp.Owner, admission.Plan, out receipt);
    }

    // Normal workspace commands can advance an existing admitted lifecycle;
    // they cannot manufacture the admission required to consume a new dose.
    public static WorkspaceDocument Build(WorkspaceStoredDocument saved, WorkspaceWizardRequest request,
        OwnerScope owner, out WorkspaceWizardReceipt receipt)
        => Build(saved, request, owner, null, out receipt);

    private static WorkspaceDocument Build(WorkspaceStoredDocument saved, WorkspaceWizardRequest request,
        OwnerScope owner, WorkspaceDrugDosePlan? admitted, out WorkspaceWizardReceipt receipt)
    {
        Require(!string.IsNullOrWhiteSpace(owner.Value) && ValidAction(request.Action)
            && request.WorkspaceId == saved.Id && request.OperationId != Guid.Empty
            && request.ExpectedContentRevision == saved.ContentRevision && saved.ContentRevision > 0
            && saved.ContentRevision < long.MaxValue && saved.SavedRevision == saved.ContentRevision
            && saved.Document.RulesetId == "sr5" && saved.Document.Format == WorkspaceDocumentFormat.NativeXml);
        var old = Read(saved, owner);
        var rows = saved.Document.AuxiliaryState.WorkspaceWizardReceipts ?? [];
        Require(WorkspaceWizardTransaction.ValidLedger(saved.Id, saved.ContentRevision, rows)
            && rows.All(r => r.OperationId != request.OperationId));
        string xml = saved.Document.Content;
        WorkspaceDrugDoseInstance? instance = null;
        WorkspaceDrugDoseTime next;
        if (request.Action is WorkspaceDrugDoseApply apply)
        {
            if (admitted is null) throw new InvalidOperationException(MissingAuthority);
            Require(ValidPlan(admitted) && admitted.TableEvidence?.Ruling == apply.TableRuling && admitted.TargetDrugId == apply.TargetDrugId
                && PlanDigest(admitted) == apply.PlanDigest && admitted.ConsumedAt == apply.Time);
            next = apply.Time;
            // This primitive supports only an empty/fully expired effect set.
            // Re-dose/stacking and outstanding aftermath require another owner.
            Require(old is null || old.Time == next
                && old.Instances.All(i => i.Plan.ExpiresAtSeconds <= next.Seconds
                    && i.Plan.Aftermath != WorkspaceDrugDoseAftermath.PendingTableResolution));
            var document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
            var root = document.Root;
            Require(root?.Name == "character");
            var matches = root!.Descendants("guid").Where(e => Guid.TryParse(e.Value, out var id)
                && id == apply.TargetDrugId).ToArray();
            Require(matches.Length == 1 && matches[0].Parent?.Name == "drug"
                && matches[0].Parent?.Parent?.Name == "drugs" && matches[0].Parent?.Parent?.Parent == root);
            var drug = matches[0].Parent!;
            var quantities = drug.Elements("quantity").ToArray();
            Require(quantities.Length == 1 && !quantities[0].HasAttributes && !quantities[0].HasElements);
            Require(decimal.TryParse(quantities[0].Value, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var quantity) && quantity >= admitted.Doses);
            string before = Hash(drug.ToString(SaveOptions.DisableFormatting));
            quantities[0].Value = (quantity - admitted.Doses).ToString(CultureInfo.InvariantCulture);
            instance = new(request.OperationId, admitted, apply.PlanDigest, quantity, quantity - admitted.Doses,
                before, Hash(drug.ToString(SaveOptions.DisableFormatting)), "");
            xml = document.ToString(SaveOptions.DisableFormatting);
        }
        else
        {
            var advance = (WorkspaceDrugDoseAdvanceTime)request.Action;
            Require(old is not null && old.Time == advance.ExpectedTime);
            if (old!.Instances.Any(i => i.Plan.TableEvidence is not null))
                Require(request.OperationId == WorkspaceDrugDoseTableRules.OperationIdentity(owner, saved.Id, saved.ContentRevision, advance));
            next = advance.Time;
        }
        receipt = new(saved.Id, owner.NormalizedValue, request.OperationId, RequestDigest(request),
            saved.ContentRevision, saved.ContentRevision + 1, Hash(xml), null, "");
        receipt = receipt with { ReceiptDigest = Hash(receipt) };
        var instances = old?.Instances.ToList() ?? [];
        if (instance is not null) instances.Add(instance with { ApplicationReceiptDigest = receipt.ReceiptDigest });
        var changes = old?.ClockChanges.ToList() ?? [];
        changes.Add(new(request.OperationId, old?.Time, next, receipt.ReceiptDigest));
        var state = new WorkspaceDrugDoseLifecycleState(1, owner.NormalizedValue, saved.Id, next, instances, changes, "");
        state = state with { Digest = Hash(state) };
        var extension = new Dictionary<string, JsonElement>(saved.Document.AuxiliaryState.ExtensionData
            ?? new Dictionary<string, JsonElement>(), StringComparer.Ordinal) { [StateKey] = JsonSerializer.SerializeToElement(state) };
        return saved.Document with { State = saved.Document.State with { Payload = xml,
            AuxiliaryState = saved.Document.AuxiliaryState with { ExtensionData = extension, WorkspaceWizardReceipts = [..rows, receipt] } } };
    }

    // Versioned auxiliary extension uses the store's existing canonical digest,
    // atomic checkpoint and preservation contract. It is never character XML.
    // Every lifecycle reader validates it against the ordinary wizard receipts.
    public static bool SameState(WorkspaceDocumentAuxiliaryState before, WorkspaceDocumentAuxiliaryState after)
    {
        static string? Value(WorkspaceDocumentAuxiliaryState state) => state.ExtensionData is { } data
            && data.TryGetValue(StateKey, out var value) ? value.GetRawText() : null;
        return (after.ExtensionData is null || after.ExtensionData.Keys.All(k => k == StateKey
            || !string.Equals(k, StateKey, StringComparison.OrdinalIgnoreCase))) && Value(before) == Value(after);
    }

    public static bool IsValidState(WorkspaceStoredDocument saved, OwnerScope owner)
    {
        try { _ = Read(saved, owner); return true; }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or ArgumentException) { return false; }
    }

    public static WorkspaceDrugDoseLifecycleState? Read(WorkspaceStoredDocument saved, OwnerScope owner)
    {
        var extension = saved.Document.AuxiliaryState.ExtensionData;
        if (extension is null) return null;
        Require(extension.Keys.All(k => k == StateKey || !string.Equals(k, StateKey, StringComparison.OrdinalIgnoreCase)));
        if (!extension.TryGetValue(StateKey, out var value)) return null;
        var state = value.Deserialize<WorkspaceDrugDoseLifecycleState>();
        Require(saved.Document.RulesetId == "sr5" && saved.Document.Format == WorkspaceDocumentFormat.NativeXml
            && state is { Version: 1 } && state.OwnerId == owner.NormalizedValue && state.WorkspaceId == saved.Id
            && Time(state.Time) && state.Instances is { Count: > 0 } && state.ClockChanges is { Count: > 0 }
            && state.Instances.All(i => i is not null) && state.ClockChanges.All(c => c is not null)
            && state.Digest == Hash(state with { Digest = "" }));
        var rows = saved.Document.AuxiliaryState.WorkspaceWizardReceipts ?? [];
        Require(WorkspaceWizardTransaction.ValidLedger(saved.Id, saved.ContentRevision, rows));
        Require(state!.Instances.Select(i => i.ApplicationId).Distinct().Count() == state.Instances.Count
            && state.ClockChanges.Select(c => c.OperationId).Distinct().Count() == state.ClockChanges.Count);
        WorkspaceDrugDoseTime? prior = null;
        long revision = 0;
        long previousExpiry = -1;
        bool pendingAftermath = false;
        var instances = state.Instances.ToDictionary(i => i.ApplicationId);
        foreach (var change in state.ClockChanges)
        {
            Require(change is not null && change.Before == prior && Time(change.After)
                && (prior is null || prior.ClockId == change.After.ClockId && change.After.Seconds >= prior.Seconds));
            var row = rows.SingleOrDefault(r => r.OperationId == change!.OperationId);
            Require(row is not null && row.OwnerId == state.OwnerId && row.ReceiptDigest == change!.ReceiptDigest
                && row.CommittedRevision > revision && row.AttributeReceipt is null && row.AttributeCorrection is null && row.RunContacts is null);
            instances.TryGetValue(change!.OperationId, out var item);
            WorkspaceWizardAction action;
            if (item is not null)
            {
                Require(ValidPlan(item.Plan) && item.PlanDigest == PlanDigest(item.Plan)
                    && item.ApplicationReceiptDigest == row!.ReceiptDigest && item.Plan.ConsumedAt == change!.After
                    && item.QuantityBefore >= item.Plan.Doses && item.QuantityAfter == item.QuantityBefore - item.Plan.Doses
                    && Hex(item.TargetBeforeDigest) && Hex(item.TargetAfterDigest)
                    && (prior is null || prior == change.After));
                Require(!pendingAftermath && previousExpiry <= item.Plan.ConsumedAt.Seconds);
                pendingAftermath = item.Plan.Aftermath == WorkspaceDrugDoseAftermath.PendingTableResolution;
                previousExpiry = item.Plan.ExpiresAtSeconds;
                action = new WorkspaceDrugDoseApply(item.Plan.TargetDrugId, item.PlanDigest, item.Plan.ConsumedAt)
                { TableRuling = item.Plan.TableEvidence?.Ruling };
                if (item.Plan.TableEvidence is not null)
                    Require(row!.OperationId == WorkspaceDrugDoseTableRules.OperationIdentity(owner, saved.Id,
                        row.PreviousRevision, (WorkspaceDrugDoseApply)action));
            }
            else
            {
                Require(prior is not null && change!.After.Seconds > prior.Seconds);
                action = new WorkspaceDrugDoseAdvanceTime(prior!, change!.After);
                if (pendingAftermath)
                    Require(row!.OperationId == WorkspaceDrugDoseTableRules.OperationIdentity(owner, saved.Id, row.PreviousRevision, action));
            }
            Require(row!.CommandDigest == RequestDigest(new(saved.Id, row.PreviousRevision, row.OperationId, action)));
            revision = row.CommittedRevision;
            prior = change!.After;
        }
        Require(prior == state.Time && state.Instances.All(i => state.ClockChanges.Any(c => c.OperationId == i.ApplicationId)));
        // Return a detached value: callers cannot mutate the persisted JsonElement.
        return state;
    }

    public static IReadOnlyList<WorkspaceDrugDoseProjection> Project(WorkspaceStoredDocument saved, OwnerScope owner)
    {
        var state = Read(saved, owner);
        return state?.Instances.Select(i => new WorkspaceDrugDoseProjection(i.ApplicationId,
            state.Time.Seconds < i.Plan.StartsAtSeconds ? WorkspaceDrugDosePhase.Pending
                : state.Time.Seconds < i.Plan.ExpiresAtSeconds ? WorkspaceDrugDosePhase.Active : WorkspaceDrugDosePhase.Expired,
            state.Time.Seconds >= i.Plan.StartsAtSeconds && state.Time.Seconds < i.Plan.ExpiresAtSeconds
                ? i.Plan.Contributions : []) { TableEvidence = i.Plan.TableEvidence }).ToArray() ?? [];
    }

    public const string ReviewNotice = "Dose status uses the saved game clock. This review does not apply contributions to sheet totals. Retained, owner-bound Play reads can calculate source-resolved Charisma-linked Con and Negotiation pools with current wounds and source-admitted High Pain Tolerance, with their Social limit for an admitted active Standard/Tank campaign dose. Other pools, other limits and condition capacities are not included. Unproved quality grants or variants withhold the dose social projection. Table rulings and outstanding aftermath remain part of the saved review after expiry. Automatic published-rule dose resolution remains unavailable.";
    public const string PlayPoolsNotice = "The admitted active Standard/Tank campaign dose is included in source-resolved Charisma-linked Con and Negotiation pools and the Social limit, using effective attributes and the saved game clock. Current Physical/Stun wounds use source-admitted High Pain Tolerance for these two pools; an unresolved quality limit, conflict or variant withholds these two pools and the Social limit. Other pools, sheet attribute totals, other limits and condition capacities remain unchanged and require table resolution. Crash/addiction remain outstanding; stacking and re-dose are unsupported.";

    // Called at owner-bound sheet/Play read boundaries after their normal source
    // projection. Do not turn target labels into modifiers: that requires the
    // conditional-effect owner. Even an unavailable sheet can display these
    // independently validated saved facts. Invalid lifecycle data fails closed.
    public static CharacterSheetDerivedSection ProjectSheetReview(WorkspaceStoredDocument saved,
        OwnerScope owner, CharacterSheetDerivedSection sheet)
    {
        var doses = Project(saved, owner);
        return sheet with { DrugDoseReview = doses.Count == 0 ? null : doses };
    }

    public static WorkspaceWizardResult Lookup(WorkspaceStoredDocument saved, OwnerScope owner, WorkspaceWizardRequest request)
    {
        Require(ValidAction(request.Action) && request.WorkspaceId == saved.Id && request.OperationId != Guid.Empty);
        var state = Read(saved, owner);
        var rows = saved.Document.AuxiliaryState.WorkspaceWizardReceipts ?? [];
        Require(WorkspaceWizardTransaction.ValidLedger(saved.Id, saved.ContentRevision, rows));
        var row = rows.SingleOrDefault(r => r.OperationId == request.OperationId);
        if (row is null) return new(WorkspaceWizardOutcome.NotFound);
        return row.OwnerId == owner.NormalizedValue && row.CommandDigest == RequestDigest(request)
            && saved.CanReplayReceipt(row.CommittedRevision)
            && state?.ClockChanges.Any(c => c.OperationId == row.OperationId && c.ReceiptDigest == row.ReceiptDigest) == true
            ? new(WorkspaceWizardOutcome.Replayed, Receipt: row)
            : new(WorkspaceWizardOutcome.Rejected, Error: "Dose operation identity conflicts or belongs to imported history.");
    }

    private static bool ValidPlan(WorkspaceDrugDosePlan? plan) => plan is not null
        && plan.TargetDrugId != Guid.Empty && plan.Doses > 0 && plan.Doses <= 1000000
        && Hex(plan.SourceAuthorityDigest) && !string.IsNullOrWhiteSpace(plan.RuleProfileId) && plan.RuleProfileId.Length <= 256
        && !string.IsNullOrWhiteSpace(plan.Delivery) && plan.Delivery.Length <= 128 && Time(plan.ConsumedAt)
        && plan.StartsAtSeconds >= plan.ConsumedAt.Seconds && plan.ExpiresAtSeconds > plan.StartsAtSeconds
        && (plan.Aftermath == WorkspaceDrugDoseAftermath.ResolvedNone && plan.TableEvidence is null
            || plan.Aftermath == WorkspaceDrugDoseAftermath.PendingTableResolution && WorkspaceDrugDoseTableRules.ValidEvidence(plan))
        && plan.Contributions is { Count: > 0 and <= 64 }
        && plan.Contributions.All(c => c is not null && !string.IsNullOrWhiteSpace(c.Target)
            && c.Target.Length <= 128 && c.Delta != 0)
        && plan.Contributions.Select(c => c.Target).Distinct(StringComparer.Ordinal).Count() == plan.Contributions.Count;

    private static void Owner(IOwnerContextLeaseAccessor owners, OwnerContextStamp stamp, IOwnerContextLease lease)
        => Require(stamp.IsValid && lease.Stamp == stamp && owners.Capture() == stamp);
    private static void Require(bool valid)
    { if (!valid) throw new InvalidOperationException("The admitted dose plan, owner, saved revision or lifecycle state is invalid or changed."); }
}
