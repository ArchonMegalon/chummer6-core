using System.Globalization;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;

namespace Chummer.Rulesets.Sr6;

/// <summary>Re-evaluates the finalized creation and every subsequent Core-owned transition.</summary>
internal sealed record Sr6SavedRunnerAuthority(XElement Root, Sr6CreationFoundationState Foundation,
    Sr6CreationNaturalValues Natural, Sr6CreationPassiveValues Passive, Sr6PlayState Play,
    string RuleDigest, IReadOnlyList<string> Sources)
{
    internal static string SourceDigest(WorkspaceStoredDocument saved) => Sr6PlayIntegrity.Digest(new
    {
        saved.Document.Format, saved.Document.SchemaVersion, saved.Document.State.PayloadKind,
        saved.Document.RulesetId, saved.Document.Content, saved.Document.AuxiliaryStateDigest,
        saved.ContentRevision, saved.SavedRevision, saved.LocalHistory
    });

    internal static IReadOnlyList<string> AttributeSources(IReadOnlyList<string> sources,
        Sr6CreationFoundationState foundation, string attributeId) => sources
        .Concat(foundation.Selection?.Qualities?.Values.Where(x => x.AttributeId == attributeId)
            .Select(x => x.SourceAnchorId) ?? [])
        .Concat(foundation.Selection?.AdeptPowers?.Powers.Select(x => x.Option.SourceAnchorId) ?? [])
        .Distinct(StringComparer.Ordinal).ToArray();

    internal static bool OperationReserved(WorkspaceDocumentAuxiliaryState state, Guid operation)
        => state.Sr6CreationFinalizationArchive is { } archive
            && (archive.Receipt.Command.OperationId == operation
                || archive.OriginalState.Sr6CreationFoundationDecisions?.Any(x => x.Command.OperationId == operation) == true)
            || state.Sr6CareerAttributeReceipts?.Any(x => x.Command.OperationId == operation) == true
            || state.Sr6PlayReceipts?.Any(x => x.Command.OperationId == operation) == true;

    internal static bool TryResolve(WorkspaceStoredDocument saved, OwnerScope owner, string runtimeDigest,
        out Sr6SavedRunnerAuthority? authority, out string error)
        => TryResolveCore(saved, owner, runtimeDigest, importedCandidate: false, out authority, out error);

    // A portable observation has no store incarnation. This entry only validates
    // historical data; it cannot issue a play review, apply commands, or grant replay.
    internal static bool TryResolveImportedCandidate(WorkspaceStoredDocument saved, OwnerScope owner,
        string runtimeDigest, out Sr6SavedRunnerAuthority? authority)
    {
        authority = null;
        return saved.LocalHistory is null && !saved.HasDelegatedGmHistory
            && saved.DelegatedGmHistorySegmentStarts is { Count: 0 }
            && TryResolveCore(saved, owner, runtimeDigest, importedCandidate: true, out authority, out _);
    }

    private static bool TryResolveCore(WorkspaceStoredDocument saved, OwnerScope owner, string runtimeDigest,
        bool importedCandidate, out Sr6SavedRunnerAuthority? authority, out string error)
    {
        authority = null;
        error = "sr6_attribute_natural_authority_unavailable";
        var state = saved.Document.AuxiliaryState;
        if (!Sr6PlayIntegrity.HasNativeEnvelope(saved.Document)
            || saved.ContentRevision <= 0 || saved.ContentRevision == long.MaxValue
            || saved.ContentRevision != saved.SavedRevision
            || saved.LocalHistory is { } history && !history.IsValid(saved.ContentRevision)
            || state.Sr6CreationFinalizationArchive is not { } archive
            || !Sr6CreationFinalizationIntegrity.IsValidArchive(saved.Id, saved.ContentRevision, state)
            || !Sr6CareerAttributeIntegrity.IsValidLedger(saved.Id, saved.ContentRevision, state)
            || !Sr6PlayIntegrity.IsValidLedger(saved.Id, saved.ContentRevision, state)
            || !Sr6PlayIntegrity.MatchesCurrentState(saved.Document.Content, state)) return false;

        try
        {
            var original = new WorkspaceStoredDocument(saved.Id,
                new WorkspaceDocument(new WorkspaceDocumentState(RulesetDefaults.Sr6, 1, "workspace", archive.OriginalDocument.Content)
                    { AuxiliaryState = archive.OriginalState }),
                archive.Review.Binding.ContentRevision, archive.Review.Binding.SavedRevision, saved.LastUpdatedUtc);
            var foundation = Sr6CreationFoundationRules.Load(original).Value;
            var reviewed = Sr6CreationFinalizationRules.Review(original).Value;
            if (foundation?.DraftSummary?.NaturalValues is not { Attributes: not null } natural
                || reviewed is not { CanFinalize: true } || reviewed.ReviewDigest != archive.Review.ReviewDigest)
                return false;

            var root = XDocument.Parse(saved.Document.Content).Root;
            var expected = XDocument.Parse(reviewed.Document.Content).Root;
            if (!HasRequiredContainers(root) || !HasRequiredContainers(expected))
            { error = "sr6_attribute_required_xml_unavailable"; return false; }
            if (root.Elements("expenses").Count() > 1 || root.Element("karma")!.HasElements
                || !int.TryParse(root.Element("karma")!.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int karma)
                || karma < 0 || !Sr6PlayRules.TryReadState(expected, out var play)
                || play != new Sr6PlayState(0, 0, 0, null)) return false;

            var operations = new HashSet<Guid> { archive.Receipt.Command.OperationId };
            foreach (var decision in archive.OriginalState.Sr6CreationFoundationDecisions ?? [])
                if (!operations.Add(decision.Command.OperationId)) return false;
            // Each ledger has its own monotonicity check; their union must also be a single history.
            var transitions = (state.Sr6CareerAttributeReceipts ?? [])
                .Select(x => (Revision: x.CommittedRevision, Career: (Sr6CareerAttributeReceipt?)x, Play: (Sr6PlayReceipt?)null))
                .Concat((state.Sr6PlayReceipts ?? [])
                    .Select(x => (Revision: x.CommittedRevision, Career: (Sr6CareerAttributeReceipt?)null, Play: (Sr6PlayReceipt?)x)))
                .OrderBy(x => x.Revision);
            long previous = archive.Receipt.ContentRevision;
            foreach (var transition in transitions)
            {
                var passiveBefore = Sr6CreationPassiveValuesRules.Project(foundation, natural);
                if (passiveBefore is null) return false;
                if (transition.Career is { } purchase)
                {
                    var q = purchase.Command.Quote;
                    var row = natural.Attributes!.SingleOrDefault(x => x.AttributeId == q.AttributeId);
                    var effect = passiveBefore.Attributes.SingleOrDefault(x => x.AttributeId == q.AttributeId);
                    if (q.OwnerId != owner.NormalizedValue || q.WorkspaceId != saved.Id || q.WorkspaceRevision < previous
                        || !operations.Add(purchase.Command.OperationId) || row is null
                        || row.Rating != q.NaturalRating || row.Maximum != q.NaturalMaximum
                        || q.TargetNaturalRating != row.Rating + 1 || q.TargetNaturalRating > row.Maximum
                        || effect?.PermanentBonus != q.AugmentationBonus
                        || new Sr6AdvancementProvider().AttributeCost(q.TargetNaturalRating) != q.KarmaCost
                        || !q.SourceAnchorIds.SequenceEqual(AttributeSources(reviewed.SourceAnchorIds, foundation, q.AttributeId)))
                        return false;
                    var expenses = root.Element("expenses")?.Elements().Where(x =>
                        Guid.TryParse(x.Element("guid")?.Value, out var id) && id == purchase.ExpenseId).ToArray() ?? [];
                    if (expenses.Length != 1 || !XNode.DeepEquals(expenses[0], Sr6CareerAttributeIntegrity.Expense(purchase.Command)))
                        return false;
                    natural = Increment(natural, q.AttributeId);
                    Project(expected, foundation, natural);
                }
                else if (transition.Play is { } entry)
                {
                    var q = entry.Command.Review;
                    if (q.OwnerId != owner.NormalizedValue || q.WorkspaceId != saved.Id
                        || !importedCandidate && q.IncarnationId != saved.LocalHistory?.IncarnationId
                            && saved.LocalHistory?.IsImportedRevision(entry.CommittedRevision) != true
                        || q.WorkspaceRevision < previous || q.SavedRevision != q.WorkspaceRevision
                        || !operations.Add(entry.Command.OperationId) || q.Before != play
                        || !Sr6PlayRules.TryGetLimits(natural, passiveBefore, out var limits)
                        || q.PhysicalCapacity != limits.Physical || q.StunCapacity != limits.Stun
                        || q.OverflowCapacity != limits.Overflow || q.StartingEdge != limits.StartingEdge
                        || q.EdgeCapacity != Sr6EdgeProvider.MaximumEdgePoints
                        || !q.SourceAnchorIds.SequenceEqual(Sr6PlayRules.Sources(reviewed.SourceAnchorIds, passiveBefore))
                        || !Sr6PlayRules.ValidTransition(play, entry.Command.After, entry.Command.Action, limits)
                        || HasExpense(root, entry.Command.OperationId)) return false;
                    play = entry.Command.After;
                }
                if (transition.Revision <= previous) return false;
                previous = transition.Revision;
            }

            if (!Sr6PlayRules.TryReadState(root, out var currentPlay) || currentPlay != play) return false;
            var passive = Sr6CreationPassiveValuesRules.Project(foundation, natural);
            if (passive is null) return false;
            var comparison = new XElement(root);
            comparison.Element("karma")!.Value = expected.Element("karma")!.Value;
            comparison.Element("expenses")?.Remove();
            expected.Element("expenses")?.Remove();
            if (!RemoveMetadata(comparison) || !RemoveMetadata(expected)) return false;
            // Exact counters have already been checked against the complete replay above.
            Sr6PlayRules.RemoveCounters(comparison);
            Sr6PlayRules.RemoveCounters(expected);
            foreach (var attribute in comparison.Element("attributes")!.Elements("attribute"))
            {
                string id = attribute.Element("sr6id")?.Value ?? "";
                var row = natural.Attributes!.SingleOrDefault(x => x.AttributeId == id);
                var effect = passive.Attributes.SingleOrDefault(x => x.AttributeId == id);
                if (row is null || effect?.PermanentBonus is not >= 0 or > 4 || effect.Rating is null) return false;
                if (!int.TryParse(attribute.Element("totalvalue")?.Value, out int total)
                    || (total != row.Rating && total != effect.Rating)) return false;
                attribute.Element("totalvalue")!.Value = row.Rating.ToString(CultureInfo.InvariantCulture);
                attribute.Element("metatypeaugmax")?.Remove();
            }
            if (!XNode.DeepEquals(comparison, expected)) return false;
            authority = new(root, foundation, natural, passive, play,
                Sr6PlayIntegrity.Digest(new { runtimeDigest, foundation.Binding.AuthorityDigest, reviewed.ReviewDigest }),
                reviewed.SourceAnchorIds);
            return true;
        }
        catch (Exception exception) when (exception is System.Xml.XmlException or InvalidOperationException or FormatException or OverflowException or ArgumentException)
        { return false; }
    }

    internal static bool HasExpense(XElement root, Guid operation) => root.Elements("expenses").Elements().Any(x =>
        x.Elements("guid").Any(guid => Guid.TryParse(guid.Value, out var id) && id == operation));

    private static bool RemoveMetadata(XElement root)
    {
        // These are the scalar root fields owned by UpdateWorkspaceMetadata, not arbitrary XML exceptions.
        foreach (string field in new[] { "name", "alias", "notes", "gamenotes", "groupnotes" })
        {
            var nodes = root.Elements(field).ToArray();
            if (nodes.Length > 1 || nodes.Any(x => x.HasAttributes || x.Nodes().Any(node => node is not XText))) return false;
            foreach (var node in nodes) node.Remove();
        }
        return true;
    }

    private static bool HasRequiredContainers([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] XElement? root)
    {
        if (root is null || root.Name != "character"
            || new[] { "attributes", "sr6creation", "karma", "physicalcm", "stuncm" }
                .Any(name => root.Elements(name).Count() != 1)) return false;
        var projection = root.Element("sr6creation")!;
        return projection.Elements("passiveattributes").Count() == 1
            && projection.Elements("derived").Count() == 1;
    }

    internal static Sr6CreationNaturalValues Increment(Sr6CreationNaturalValues natural, string id) => natural with
    {
        Attributes = natural.Attributes!.Select(x => x.AttributeId == id
            ? x with { Rating = x.Rating + 1, KarmaIncrease = x.KarmaIncrease + 1 } : x).ToArray()
    };

    internal static void Project(XElement root, Sr6CreationFoundationState foundation, Sr6CreationNaturalValues natural)
    {
        foreach (var row in natural.Attributes!)
        {
            var attribute = root.Element("attributes")!.Elements("attribute").Single(x => x.Element("sr6id")?.Value == row.AttributeId);
            attribute.Element("karma")!.Value = row.KarmaIncrease.ToString(CultureInfo.InvariantCulture);
            // Keep native SR6 XML convention: totalvalue is natural; passiveattributes carries effects.
            attribute.Element("totalvalue")!.Value = row.Rating.ToString(CultureInfo.InvariantCulture);
        }
        var passive = Sr6CreationPassiveValuesRules.Project(foundation, natural)!;
        var projection = root.Element("sr6creation")!;
        projection.Element("passiveattributes")!.ReplaceWith(new XElement("passiveattributes", passive.Attributes.Select(row =>
            new XElement("attribute", new XAttribute("id", row.AttributeId), new XElement("natural", row.NaturalRating),
                new XElement("bonus", row.PermanentBonus), new XElement("effective", row.Rating)))));
        projection.Element("derived")!.ReplaceWith(new XElement("derived", passive.Derived.Select(row =>
            new XElement("stat", new XAttribute("id", row.Id), row.Value is null ? null : new XElement("value", row.Value),
                new XElement("calculation", row.Calculation), new XElement("source", row.SourceAnchorId)))));
        root.Element("physicalcm")!.Value = passive.Derived.Single(x => x.Id == "physical-monitor").Value!.Value.ToString(CultureInfo.InvariantCulture);
        root.Element("stuncm")!.Value = passive.Derived.Single(x => x.Id == "stun-monitor").Value!.Value.ToString(CultureInfo.InvariantCulture);
    }

}
