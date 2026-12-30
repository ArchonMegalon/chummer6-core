using System.Globalization;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Rulesets.Sr6;

/// <summary>Explicit session start and bounded, confirmed edits of Core-owned SR6 play counters.</summary>
public static class Sr6PlayRules
{
    // Verified in .codex-studio/published/SR6_RULEFACT_REGISTRY.generated.json and
    // docs/rulesets/sr6-rule-authority/SR6_CORE_MECHANICS_SEED.yaml:
    // sr6.edge.start_session_points = Edge attribute; sr6.edge.max_edge_points = 7.
    private const string EdgeSource = "sr6_core_2019:p35-48";
    private static readonly string[] CounterNames = ["physicalcmfilled", "stuncmfilled", "physicalcmoverflow", "sr6availableedge"];

    internal sealed record Limits(int Physical, int Stun, int Overflow, int StartingEdge);

    public static Sr6PlayResult Review(WorkspaceStoredDocument saved, OwnerScope owner, string runtimeDigest)
    {
        if (saved.LocalHistory is not { } history || !history.IsValid(saved.ContentRevision))
            return Unavailable("sr6_play_incarnation_unavailable");
        if (!Sr6SavedRunnerAuthority.TryResolve(saved, owner, runtimeDigest, out var authority, out string error))
            return Unavailable(error);
        if (!TryGetLimits(authority!.Natural, authority.Passive, out var limits))
            return Unavailable("sr6_play_capacity_authority_unavailable");
        var sources = Sources(authority.Sources, authority.Passive);
        if (sources.Count is 0 or > 128) return Unavailable("sr6_play_source_capacity");
        var review = new Sr6PlayReview(Sr6PlaySchemas.ReviewV1, owner.NormalizedValue,
            saved.Id, history.IncarnationId, saved.ContentRevision, saved.SavedRevision,
            Sr6SavedRunnerAuthority.SourceDigest(saved), authority.RuleDigest, authority.Play,
            limits.Physical, limits.Stun, limits.Overflow, limits.StartingEdge, Sr6EdgeProvider.MaximumEdgePoints, sources, "");
        review = review with { BindingDigest = Sr6PlayIntegrity.BindingDigest(review) };
        return new(Sr6PlayOutcome.Available, review);
    }

    public static Sr6PlayResult Prepare(WorkspaceStoredDocument saved, OwnerScope owner, Sr6PlayCommand command,
        string runtimeDigest, out WorkspaceDocument? replacement)
    {
        replacement = null;
        if (!Sr6PlayIntegrity.TryFreezeCommand(command, out command)
            || command.Review.OwnerId != owner.NormalizedValue || command.Review.WorkspaceId != saved.Id)
            return new(Sr6PlayOutcome.Conflict, Error: "sr6_play_command_invalid");
        if (saved.LocalHistory is not { } history || !history.IsValid(saved.ContentRevision))
            return Unavailable("sr6_play_incarnation_unavailable");
        var state = saved.Document.AuxiliaryState;
        if (!Sr6PlayIntegrity.IsValidLedger(saved.Id, saved.ContentRevision, state)
            || !Sr6PlayIntegrity.MatchesCurrentState(saved.Document.Content, state)
            || !Sr6CareerAttributeIntegrity.IsValidLedger(saved.Id, saved.ContentRevision, state))
            return new(Sr6PlayOutcome.Corrupt, Error: "sr6_play_history_invalid");
        // A retry is historical lookup, even when later edits changed the revision or rule environment.
        var prior = Sr6PlayIntegrity.Lookup(saved, command);
        if (prior.Outcome != Sr6PlayOutcome.NotFound) return prior;
        if (command.Review.IncarnationId != history.IncarnationId)
            return new(Sr6PlayOutcome.Conflict, Error: "sr6_play_incarnation_conflict");
        if (Sr6SavedRunnerAuthority.OperationReserved(state, command.OperationId))
            return new(Sr6PlayOutcome.IdempotencyConflict, Error: "sr6_play_operation_reserved");
        if (saved.ContentRevision != command.Review.WorkspaceRevision || saved.SavedRevision != saved.ContentRevision)
            return new(Sr6PlayOutcome.Conflict, Error: "sr6_play_revision_conflict");
        var current = Review(saved, owner, runtimeDigest);
        if (current.Review is not { } review) return current;
        if (review.BindingDigest != command.Review.BindingDigest)
            return new(Sr6PlayOutcome.Conflict, Error: "sr6_play_review_changed");
        if ((state.Sr6PlayReceipts?.Count ?? 0) >= 4096) return Unavailable("sr6_play_history_capacity");
        var limits = new Limits(review.PhysicalCapacity, review.StunCapacity, review.OverflowCapacity, review.StartingEdge);
        if (!ValidTransition(review.Before, command.After, command.Action, limits))
            return new(Sr6PlayOutcome.Blocked, review, Error: "sr6_play_transition_invalid");

        var root = XDocument.Parse(saved.Document.Content).Root!;
        if (Sr6SavedRunnerAuthority.HasExpense(root, command.OperationId))
            return new(Sr6PlayOutcome.IdempotencyConflict, Error: "sr6_play_expense_identity_reserved");
        if (command.Action == Sr6PlayAction.RecordCondition)
        {
            if (command.After.Physical != review.Before.Physical) SetCounter(root, "physicalcmfilled", command.After.Physical);
            if (command.After.Stun != review.Before.Stun) SetCounter(root, "stuncmfilled", command.After.Stun);
            if (command.After.Overflow != review.Before.Overflow) SetCounter(root, "physicalcmoverflow", command.After.Overflow);
        }
        else SetCounter(root, "sr6availableedge", command.After.AvailableEdge!.Value);

        var receipt = new Sr6PlayReceipt(command, saved.ContentRevision + 1, "");
        receipt = receipt with { ReceiptDigest = Sr6PlayIntegrity.ReceiptDigest(receipt) };
        var next = saved.Document with
        {
            State = saved.Document.State with
            {
                Payload = root.ToString(SaveOptions.DisableFormatting),
                AuxiliaryState = state with { Sr6PlayReceipts = [.. state.Sr6PlayReceipts ?? [], receipt] }
            }
        };
        if (!Sr6PlayIntegrity.IsValidLedger(saved.Id, receipt.CommittedRevision, next.AuxiliaryState)
            || !Sr6PlayIntegrity.MatchesCurrentState(next.Content, next.AuxiliaryState))
            return new(Sr6PlayOutcome.Corrupt, Error: "sr6_play_transition_integrity_invalid");
        replacement = next;
        return new(Sr6PlayOutcome.Applied, review, receipt);
    }

    internal static IReadOnlyList<string> Sources(IReadOnlyList<string> sources, Sr6CreationPassiveValues passive)
        => sources.Concat(passive.SourceAnchorIds)
            .Concat(passive.Derived.Where(x => x.Id is "physical-monitor" or "stun-monitor" or "overflow").Select(x => x.SourceAnchorId))
            .Append(EdgeSource).Distinct(StringComparer.Ordinal).ToArray();

    internal static bool TryGetLimits(Sr6CreationNaturalValues natural, Sr6CreationPassiveValues passive, out Limits limits)
    {
        limits = null!;
        int? physical = passive.Derived.SingleOrDefault(x => x.Id == "physical-monitor")?.Value;
        int? stun = passive.Derived.SingleOrDefault(x => x.Id == "stun-monitor")?.Value;
        int? overflow = passive.Derived.SingleOrDefault(x => x.Id == "overflow")?.Value;
        int? edge = natural.Attributes?.SingleOrDefault(x => x.AttributeId == "Edge")?.Rating;
        if (physical is not > 0 || stun is not > 0 || overflow is not > 0
            || edge is not >= 1 or > Sr6EdgeProvider.MaximumEdgePoints) return false;
        limits = new(physical.Value, stun.Value, overflow.Value, edge.Value);
        return true;
    }

    internal static bool ValidTransition(Sr6PlayState before, Sr6PlayState after, Sr6PlayAction action, Limits limits)
    {
        if (before is null || after is null || before.Physical < 0 || before.Stun < 0 || before.Overflow < 0
            || after.Physical < 0 || after.Stun < 0 || after.Overflow < 0
            || before.AvailableEdge is < 0 or > Sr6EdgeProvider.MaximumEdgePoints
            || after.AvailableEdge is < 0 or > Sr6EdgeProvider.MaximumEdgePoints) return false;
        bool sameDamage = after.Physical == before.Physical && after.Stun == before.Stun && after.Overflow == before.Overflow;
        switch (action)
        {
            case Sr6PlayAction.StartSession:
                return sameDamage && after.AvailableEdge == limits.StartingEdge;
            case Sr6PlayAction.RecordEdge:
                return sameDamage && before.AvailableEdge is not null && after.AvailableEdge is not null
                    && after.AvailableEdge != before.AvailableEdge;
            case Sr6PlayAction.RecordCondition:
                return !sameDamage && after.AvailableEdge == before.AvailableEdge
                    && WithinCapacity(before.Physical, after.Physical, limits.Physical)
                    && WithinCapacity(before.Stun, after.Stun, limits.Stun)
                    && WithinCapacity(before.Overflow, after.Overflow, limits.Overflow)
                    // Overflow is accumulated separately. Raising Body may leave existing overflow
                    // with a partially filled monitor; only NEW overflow needs a full monitor on entry.
                    && (after.Overflow <= before.Overflow || before.Physical >= limits.Physical);
            default:
                return false;
        }
    }

    private static bool WithinCapacity(int before, int after, int capacity) => before == after || after <= capacity;

    internal static bool TryReadState(XElement root, out Sr6PlayState state)
    {
        state = null!;
        var values = new int?[CounterNames.Length];
        for (int i = 0; i < CounterNames.Length; i++)
        {
            var nodes = root.Elements(CounterNames[i]).ToArray();
            if (nodes.Length > 1) return false;
            if (nodes.Length == 0) { values[i] = i == 3 ? null : 0; continue; }
            var node = nodes[0];
            if (node.HasAttributes || node.Nodes().Any(x => x is not XText)
                || !int.TryParse(node.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value)) return false;
            values[i] = value;
        }
        if (values[3] is < 0 or > Sr6EdgeProvider.MaximumEdgePoints) return false;
        state = new(values[0]!.Value, values[1]!.Value, values[2]!.Value, values[3]);
        return true;
    }

    internal static void RemoveCounters(XElement root)
    {
        foreach (string field in CounterNames) root.Elements(field).Remove();
    }

    private static void SetCounter(XElement root, string name, int value)
    {
        var node = root.Element(name);
        if (node is null) root.Add(new XElement(name, value.ToString(CultureInfo.InvariantCulture)));
        else node.Value = value.ToString(CultureInfo.InvariantCulture);
    }

    private static Sr6PlayResult Unavailable(string error) => new(Sr6PlayOutcome.Unavailable, Error: error);
}
