using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>Bounded historical shape and replay checks. Current rule authority belongs to SR6.</summary>
public static class Sr6PlayIntegrity
{
    private const int MaximumReceipts = 4096;
    private const int MaximumSourceAnchors = 128;
    private const int MaximumXmlCharacters = 16 * 1024 * 1024;
    private static readonly Sr6PlayState InitialState = new(0, 0, 0, null);
    private static readonly string[] ProtectedFields =
        ["gameedition", "created", "physicalcmfilled", "stuncmfilled", "physicalcmoverflow", "sr6availableedge"];

    public static string Digest<T>(T value) => Sr6CreationFoundationIntegrity.Digest(value);
    public static string BindingDigest(Sr6PlayReview review) => Digest(review with { BindingDigest = "" });
    public static string ReceiptDigest(Sr6PlayReceipt receipt) => Digest(receipt with { ReceiptDigest = "" });

    public static bool IsConfirmed(Sr6PlayCommand? command) => TryFreezeCommand(command, out _);

    public static bool TryFreezeCommand(Sr6PlayCommand? input, out Sr6PlayCommand command)
    {
        command = null!;
        if (input is not { ExplicitlyConfirmed: true, Review: { } review, After: { } after }
            || input.OperationId == Guid.Empty || review.Schema != Sr6PlaySchemas.ReviewV1
            || !Text(review.OwnerId, 256) || !WorkspaceId(review.WorkspaceId)
            || !Guid.TryParseExact(review.IncarnationId, "N", out var incarnation)
            || incarnation == Guid.Empty || incarnation.ToString("N") != review.IncarnationId
            || review.WorkspaceRevision is <= 0 or >= long.MaxValue
            || review.SavedRevision < 0 || review.SavedRevision > review.WorkspaceRevision
            || !Hash(review.SourceDigest) || !Hash(review.RuleDigest) || !Hash(review.BindingDigest)
            || review.PhysicalCapacity <= 0 || review.StunCapacity <= 0 || review.OverflowCapacity <= 0
            || review.StartingEdge is < 1 or > 7 || review.EdgeCapacity != 7
            || !ValidState(review.Before) || !ValidState(after)
            || !TryCopyAnchors(review.SourceAnchorIds, out var anchors)) return false;

        // Copy by bounded index before hashing: a caller's list must not remain in the command.
        var frozen = input with { Review = review with { SourceAnchorIds = anchors } };
        if (!LegalEdit(frozen) || BindingDigest(frozen.Review) != review.BindingDigest) return false;
        command = frozen;
        return true;
    }

    public static bool IsValidLedger(CharacterWorkspaceId id, long revision, WorkspaceDocumentAuxiliaryState state)
        => ValidateLedger(id, revision, state, null);

    private static bool ValidateLedger(CharacterWorkspaceId id, long revision, WorkspaceDocumentAuxiliaryState state,
        Dictionary<Guid, Sr6CareerAttributeCommand>? purchases)
    {
        try { return IsValidLedgerCore(id, revision, state, purchases); }
        catch (ArgumentException) { return false; }
        catch (IndexOutOfRangeException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static bool IsValidLedgerCore(CharacterWorkspaceId id, long revision, WorkspaceDocumentAuxiliaryState state,
        Dictionary<Guid, Sr6CareerAttributeCommand>? purchases)
    {
        if (state is null) return false;
        var entries = state.Sr6PlayReceipts;
        if (entries is null && state.Sr6CreationFinalizationArchive is null) return state.Sr6CareerAttributeReceipts is null;
        if (!WorkspaceId(id) || revision <= 0 || entries is { Count: < 1 or > MaximumReceipts }
            || !TryGetOrigin(id, revision, state, out long previous, out var operations)) return false;

        string? owner = null;
        var revisions = new HashSet<long> { previous };
        if (!AddCareerHistory(id, revision, state, operations, revisions, ref owner, purchases)) return false;
        if (entries is null) return true;
        var expected = InitialState;
        int count = entries.Count;
        if (count is < 1 or > MaximumReceipts) return false;
        for (int i = 0; i < count; i++)
        {
            var entry = entries[i];
            if (entry is null || !TryFreezeCommand(entry.Command, out var command)) return false;
            var review = command.Review;
            owner ??= review.OwnerId;
            if (review.WorkspaceId != id || review.OwnerId != owner || review.Before != expected
                || review.WorkspaceRevision < previous || review.SavedRevision < previous
                || entry.CommittedRevision != review.WorkspaceRevision + 1
                || entry.CommittedRevision > revision || !revisions.Add(entry.CommittedRevision)
                || !operations.Add(command.OperationId) || !Hash(entry.ReceiptDigest)
                || ReceiptDigest(entry with { Command = command }) != entry.ReceiptDigest) return false;
            // Incarnations may change at a legitimate import. Only a NEW command is compared
            // with the current store incarnation by the transaction, never historical entries.
            previous = entry.CommittedRevision;
            expected = command.After;
        }
        return entries.Count == count;
    }

    // Historical reads need the saved document contract even when the current
    // rules are unavailable. They never need to price the purchase again.
    public static bool HasNativeEnvelope(WorkspaceDocument? document)
        => document is { Format: WorkspaceDocumentFormat.NativeXml, State: not null,
            RulesetId: RulesetDefaults.Sr6, SchemaVersion: 1, PayloadKind: "workspace" or "sr6/chum6-xml" };

    public static Sr6PlayResult Lookup(WorkspaceStoredDocument saved, Sr6PlayCommand command)
    {
        if (saved?.Document is null || !HasNativeEnvelope(saved.Document) || saved.Document.AuxiliaryState is not { } state
            || saved.SavedRevision < 0 || saved.SavedRevision > saved.ContentRevision
            || !IsValidLedger(saved.Id, saved.ContentRevision, state)
            || !MatchesCurrentState(saved.Document.Content, state)
            || state.Sr6CreationFinalizationArchive is { } archive && archive.Receipt.ContentRevision > saved.SavedRevision
            || state.Sr6PlayReceipts is { Count: > 0 } entries && entries[entries.Count - 1].CommittedRevision > saved.SavedRevision
            || state.Sr6CareerAttributeReceipts is { Count: > 0 } purchases && purchases[purchases.Count - 1].CommittedRevision > saved.SavedRevision)
            return new(Sr6PlayOutcome.Corrupt, Error: "sr6_play_history_invalid");
        if (command is null || command.OperationId == Guid.Empty)
            return new(Sr6PlayOutcome.Blocked, Error: "sr6_play_command_invalid");

        Sr6PlayReceipt? receipt = null;
        var history = state.Sr6PlayReceipts;
        int count = history?.Count ?? 0;
        if (count > MaximumReceipts) return new(Sr6PlayOutcome.Corrupt, Error: "sr6_play_history_invalid");
        for (int i = 0; i < count; i++)
            if (history![i].Command.OperationId == command.OperationId) receipt = history[i];
        if (receipt is null)
        {
            if (ReservedOutsidePlay(state, command.OperationId))
                return new(Sr6PlayOutcome.IdempotencyConflict, Error: "sr6_play_operation_reserved");
            return new(Sr6PlayOutcome.NotFound);
        }
        // Play always issues a review against a concrete store incarnation.
        // Earlier imported receipts reserve the operation, but cannot prove local application.
        if (saved.LocalHistory is not { } origin || !origin.IsValid(saved.ContentRevision)
            || receipt.Command.Review.IncarnationId != origin.IncarnationId
            || !TryFreezeCommand(command, out var frozen) || Digest(receipt.Command) != Digest(frozen)
            || !saved.CanReplayReceipt(receipt.CommittedRevision))
            return new(Sr6PlayOutcome.IdempotencyConflict, Error: "sr6_play_operation_reserved");
        return new(Sr6PlayOutcome.Replayed, receipt.Command.Review, receipt);
    }

    public static bool MatchesCurrentState(string xml, WorkspaceDocumentAuxiliaryState state)
    {
        if (state is null) return false;
        if (state.Sr6CreationFinalizationArchive is not { } archive)
            return state.Sr6PlayReceipts is null && state.Sr6CareerAttributeReceipts is null;
        if (archive.Receipt?.Command?.Binding is not { } binding) return false;
        var entries = state.Sr6PlayReceipts;
        if (entries is { Count: < 1 or > MaximumReceipts }) return false;
        // Validate the entire ledger, not just its tail. No archive/general shape validator
        // is called here: those validators can themselves delegate play checks to this class.
        // Match only the bounded, frozen commands whose receipts passed validation.
        var purchases = new Dictionary<Guid, Sr6CareerAttributeCommand>();
        if (!ValidateLedger(binding.WorkspaceId, long.MaxValue, state, purchases)) return false;
        if (!TryReadState(xml, out var current, purchases)) return false;
        return current == (entries is null ? InitialState : entries[entries.Count - 1].Command.After);
    }

    private static bool LegalEdit(Sr6PlayCommand command)
    {
        var review = command.Review;
        var before = review.Before;
        var after = command.After;
        bool sameDamage = before.Physical == after.Physical && before.Stun == after.Stun
            && before.Overflow == after.Overflow;
        return command.Action switch
        {
            Sr6PlayAction.StartSession => sameDamage && after.AvailableEdge == review.StartingEdge,
            Sr6PlayAction.RecordEdge => sameDamage && before.AvailableEdge.HasValue
                && after.AvailableEdge.HasValue && before.AvailableEdge != after.AvailableEdge,
            Sr6PlayAction.RecordCondition => before.AvailableEdge == after.AvailableEdge && !sameDamage
                && WithinCapacity(before.Physical, after.Physical, review.PhysicalCapacity)
                && WithinCapacity(before.Stun, after.Stun, review.StunCapacity)
                && WithinCapacity(before.Overflow, after.Overflow, review.OverflowCapacity)
                && (after.Overflow <= before.Overflow || before.Physical >= review.PhysicalCapacity),
            _ => false
        };
    }

    // Lowered maxima must not erase previously recorded injuries. An explicitly changed
    // counter must fit its capacity; an unchanged counter is retained verbatim.
    private static bool WithinCapacity(int before, int after, int capacity) => after == before || after <= capacity;

    private static bool ValidState(Sr6PlayState? state) => state is { Physical: >= 0, Stun: >= 0, Overflow: >= 0 }
        && (state.AvailableEdge is null or >= 0 and <= 7);

    private static bool TryGetOrigin(CharacterWorkspaceId id, long revision, WorkspaceDocumentAuxiliaryState state,
        out long committedRevision, out HashSet<Guid> operations)
    {
        committedRevision = 0;
        operations = [];
        if (state.Sr6CreationFinalizationArchive is not { Receipt: { Command: { } command } receipt, Review: { } review } archive
            || !Sr6CreationFinalizationIntegrity.IsConfirmed(command) || command.Binding.WorkspaceId != id
            || review.Binding != command.Binding || receipt.ContentRevision != command.Binding.ContentRevision + 1
            || receipt.ContentRevision > revision || receipt.SavedRevision != receipt.ContentRevision
            || !Hash(receipt.ReceiptDigest) || !Hash(receipt.DocumentDigest)
            || Sr6CreationFinalizationIntegrity.ReceiptDigest(receipt) != receipt.ReceiptDigest
            || command.ReviewDigest != review.ReviewDigest || receipt.DocumentDigest != review.DocumentDigest
            || review.Document is not { Content: { } content } || !Hash(review.DocumentDigest)
            || content.Length > MaximumXmlCharacters
            || Sr6CreationFinalizationIntegrity.DocumentDigest(content) != review.DocumentDigest
            || !ValidFinalizationReview(review, command.AcceptUnspentLoss)
            || !TryReadState(content, out var initial) || initial != InitialState
            || archive.OriginalState is not { CharacterCreationBootstrapBinding: { RulesetId: RulesetDefaults.Sr6 } bootstrap,
                Sr6CreationFoundationDecisions: { Count: > 0 and <= Sr6CreationFoundationIntegrity.MaximumDecisions } decisions } before
            || !Equals(before, new WorkspaceDocumentAuxiliaryState(CharacterCreationBootstrapBinding: bootstrap,
                Sr6CreationFoundationDecisions: decisions))) return false;

        // Finalization validates its full archive separately. Inspect only the bounded origin
        // and reserved operation IDs here, without hashing or recursively walking OriginalState.
        if (!operations.Add(command.OperationId)) return false;
        int count = decisions.Count;
        if (count is < 1 or > Sr6CreationFoundationIntegrity.MaximumDecisions) return false;
        for (int i = 0; i < count; i++)
        {
            if (decisions[i]?.Command is not { } decision || decision.OperationId == Guid.Empty
                || decision.Binding is null || decision.Binding.WorkspaceId != id
                || !operations.Add(decision.OperationId)) return false;
        }
        committedRevision = receipt.ContentRevision;
        return decisions.Count == count;
    }

    private static bool ValidFinalizationReview(Sr6CreationFinalizationReview review, bool acceptLoss)
    {
        if (review.Balances is null || review.Blockers is not { Count: 0 }
            || review.Losses is not { Count: >= 0 and <= 128 } losses
            || !TryCopyAnchors(review.SourceAnchorIds, out var anchors)) return false;
        int count = losses.Count;
        if (count is < 0 or > 128 || count > 0 && !acceptLoss) return false;
        var copy = new Sr6CreationFinalizationLoss[count];
        for (int i = 0; i < count; i++)
        {
            var loss = losses[i];
            if (loss is null || loss.Amount <= 0 || !Text(loss.DomainId, 256) || !Text(loss.PoolId, 256)) return false;
            copy[i] = loss;
        }
        return losses.Count == count && Sr6CreationFinalizationIntegrity.ReviewDigest(review with
            { Losses = copy, Blockers = [], SourceAnchorIds = anchors }) == review.ReviewDigest;
    }

    private static bool AddCareerHistory(CharacterWorkspaceId id, long revision, WorkspaceDocumentAuxiliaryState state,
        HashSet<Guid> operations, HashSet<long> revisions, ref string? owner,
        Dictionary<Guid, Sr6CareerAttributeCommand>? purchases)
    {
        if (state.Sr6CareerAttributeReceipts is not { } entries) return true;
        int count = entries.Count;
        if (count is < 1 or > MaximumReceipts) return false;
        long previous = state.Sr6CreationFinalizationArchive!.Receipt.ContentRevision;
        for (int i = 0; i < count; i++)
        {
            var entry = entries[i];
            if (entry?.Command?.Quote is not { } quote || !Text(quote.OwnerId, 256)
                || !TryCopyAnchors(quote.SourceAnchorIds, out var anchors)) return false;
            var command = entry.Command with { Quote = quote with { SourceAnchorIds = anchors } };
            if (!Sr6CareerAttributeIntegrity.IsConfirmed(command)) return false;
            owner ??= quote.OwnerId;
            if (quote.WorkspaceId != id || quote.OwnerId != owner || !quote.CanAdvance
                || quote.TargetNaturalRating > quote.NaturalMaximum || quote.AvailableKarma < quote.KarmaCost
                || quote.WorkspaceRevision < previous || entry.CommittedRevision != quote.WorkspaceRevision + 1
                || entry.CommittedRevision > revision || !revisions.Add(entry.CommittedRevision)
                || !operations.Add(command.OperationId) || entry.ExpenseId != command.OperationId
                || entry.ExpenseAmount != -quote.KarmaCost || entry.KarmaAfter != quote.AvailableKarma - quote.KarmaCost
                || !Hash(entry.ReceiptDigest)
                || Sr6CareerAttributeIntegrity.ReceiptDigest(entry with { Command = command }) != entry.ReceiptDigest) return false;
            purchases?.Add(entry.ExpenseId, command);
            previous = entry.CommittedRevision;
        }
        return entries.Count == count;
    }

    private static bool ReservedOutsidePlay(WorkspaceDocumentAuxiliaryState state, Guid operationId)
    {
        if (state.Sr6CreationFinalizationArchive is { } archive)
        {
            if (archive.Receipt?.Command?.OperationId == operationId) return true;
            var decisions = archive.OriginalState?.Sr6CreationFoundationDecisions;
            int count = decisions?.Count ?? 0;
            if (count > Sr6CreationFoundationIntegrity.MaximumDecisions) return true;
            if (decisions is not null)
                for (int i = 0; i < count; i++)
                    if (decisions[i]?.Command?.OperationId == operationId) return true;
        }
        var career = state.Sr6CareerAttributeReceipts;
        int careerCount = career?.Count ?? 0;
        if (careerCount > MaximumReceipts) return true;
        if (career is not null)
            for (int i = 0; i < careerCount; i++)
                if (career[i]?.Command?.OperationId == operationId) return true;
        return false;
    }

    // The ledger has already checked each receipt, amount and operation ID.
    // Index only the expenses it owns, in one pass over the bounded XML tree.
    // Notes, unrelated expenses and changes to present-day rules are immaterial.
    private static bool MatchesCareerExpenses(XElement root, IReadOnlyDictionary<Guid, Sr6CareerAttributeCommand>? expected)
    {
        if (expected is null or { Count: 0 }) return true;
        if (root.Elements("expenses").Take(2).Count() != 1) return false;
        var matched = new HashSet<Guid>();
        foreach (var row in root.Element("expenses")!.Elements())
        foreach (var guid in row.Elements("guid"))
        {
            if (!Guid.TryParse(guid.Value, out var id) || !expected.TryGetValue(id, out var command)) continue;
            if (!matched.Add(id)) return false;
            var expense = Sr6CareerAttributeIntegrity.Expense(command);
            // Counters retain whitespace for strict scalar parsing. The Career
            // reader uses ordinary XML whitespace handling for expense elements.
            if (!XNode.DeepEquals(row, expense)
                && !XNode.DeepEquals(XElement.Parse(row.ToString(SaveOptions.DisableFormatting)), expense))
                return false;
        }
        return matched.Count == expected.Count;
    }

    private static bool TryReadState(string? xml, out Sr6PlayState state,
        IReadOnlyDictionary<Guid, Sr6CareerAttributeCommand>? purchases = null)
    {
        state = null!;
        if (string.IsNullOrEmpty(xml) || xml.Length > MaximumXmlCharacters) return false;
        try
        {
            using var input = new StringReader(xml);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaximumXmlCharacters
            });
            // Reject deep/oversized structure before constructing a tree. Scalar fields are
            // checked below; unrelated character sections remain opaque to play integrity.
            int nodes = 0;
            while (reader.Read())
                if (reader.Depth > 128 || ++nodes > 262144) return false;
            using var parsedInput = new StringReader(xml);
            using var parsedReader = XmlReader.Create(parsedInput, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaximumXmlCharacters
            });
            var root = XDocument.Load(parsedReader, LoadOptions.PreserveWhitespace).Root;
            if (root is null || root.Name != "character" || root.HasAttributes) return false;
            var fields = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var element in root.DescendantsAndSelf())
            {
                if (element.Attributes().Any(a => ProtectedFields.Contains(a.Name.LocalName, StringComparer.OrdinalIgnoreCase))) return false;
                var name = ProtectedFields.FirstOrDefault(x => string.Equals(x, element.Name.LocalName, StringComparison.OrdinalIgnoreCase));
                if (name is null) continue;
                if (element.Parent != root || element.Name != XName.Get(name) || element.HasAttributes
                    || element.Nodes().Any(n => n.GetType() != typeof(XText)) || !fields.TryAdd(name, element)) return false;
            }
            if (!fields.TryGetValue("gameedition", out var edition) || edition.Value != "SR6"
                || !fields.TryGetValue("created", out var created) || !bool.TryParse(created.Value, out bool isCreated) || !isCreated
                || root.Elements(CharacterCreationBootstrapXml.MarkerElement).Any()
                || !Counter("physicalcmfilled", out int? physical) || !Counter("stuncmfilled", out int? stun)
                || !Counter("physicalcmoverflow", out int? overflow) || !Counter("sr6availableedge", out int? edge)) return false;
            state = new(physical ?? 0, stun ?? 0, overflow ?? 0, edge);
            return ValidState(state) && MatchesCareerExpenses(root, purchases);

            bool Counter(string name, out int? value)
            {
                value = null;
                if (!fields.TryGetValue(name, out var element)) return true;
                if (!int.TryParse(element.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                    || number < 0 || number.ToString(CultureInfo.InvariantCulture) != element.Value) return false;
                value = number;
                return true;
            }
        }
        catch (XmlException) { return false; }
        catch (ArgumentException) { return false; }
    }

    private static bool TryCopyAnchors(IReadOnlyList<string>? input, out string[] anchors)
    {
        anchors = [];
        try { return TryCopyAnchorsCore(input, out anchors); }
        catch (ArgumentException) { return false; }
        catch (IndexOutOfRangeException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static bool TryCopyAnchorsCore(IReadOnlyList<string>? input, out string[] anchors)
    {
        anchors = [];
        int count = input?.Count ?? 0;
        if (count is < 1 or > MaximumSourceAnchors) return false;
        var copy = new string[count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < copy.Length; i++)
        {
            var anchor = input![i];
            if (!Text(anchor, 1024) || !seen.Add(anchor)) return false;
            copy[i] = anchor;
        }
        if (input!.Count != copy.Length) return false;
        anchors = copy;
        return true;
    }

    private static bool Text(string? value, int maximum) => !string.IsNullOrWhiteSpace(value)
        && value.Length <= maximum && value == value.Trim() && !value.Any(char.IsControl);
    private static bool WorkspaceId(CharacterWorkspaceId id) => Text(id.Value, 128)
        && CharacterAfterRunSettlementServiceIntegrity.IsValidWorkspaceId(id);
    private static bool Hash(string? digest) => CharacterCreationBootstrapBindingDigest.IsCanonical(digest);
}
