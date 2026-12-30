using System.Globalization;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Rulesets.Sr6;

/// <summary>
/// Bounded authority: re-evaluate Core's finalization archive, then replay natural
/// purchases. Imported XML, new effects and special attributes need their own authority.
/// </summary>
public static class Sr6CareerAttributeAdvancementRules
{
    public static Sr6CareerAttributeResult Quote(WorkspaceStoredDocument saved, OwnerScope owner,
        string attributeId, string runtimeDigest)
    {
        if (attributeId is not ("Body" or "Agility" or "Reaction" or "Strength" or "Willpower" or "Logic" or "Intuition" or "Charisma"))
            return Unavailable("sr6_attribute_special_authority_unavailable");
        if (!Sr6SavedRunnerAuthority.TryResolve(saved, owner, runtimeDigest, out var authority, out string error)) return Unavailable(error);
        var row = authority!.Natural.Attributes!.Single(x => x.AttributeId == attributeId);
        var passive = authority.Passive.Attributes.Single(x => x.AttributeId == attributeId);
        int karma = int.Parse(authority.Root.Element("karma")!.Value, CultureInfo.InvariantCulture);
        int cost = new Sr6AdvancementProvider().AttributeCost(row.Rating + 1);
        string? blocker = row.Rating >= row.Maximum ? "sr6_attribute_natural_limit"
            : karma < cost ? "sr6_attribute_insufficient_karma" : null;
        var sources = Sr6SavedRunnerAuthority.AttributeSources(authority.Sources, authority.Foundation, attributeId);
        if (sources.Count is 0 or > 128) return Unavailable("sr6_attribute_source_capacity");
        var quote = new Sr6CareerAttributeQuote(Sr6CareerAttributeSchemas.QuoteV1, owner.NormalizedValue,
            saved.Id, saved.ContentRevision,
            Sr6SavedRunnerAuthority.SourceDigest(saved),
            authority.RuleDigest, attributeId, row.Rating, row.Rating + 1, passive.PermanentBonus!.Value,
            row.Maximum, karma, cost, blocker, sources, "");
        quote = quote with { BindingDigest = Sr6CareerAttributeIntegrity.BindingDigest(quote) };
        return new(Sr6CareerAttributeOutcome.Available, quote);
    }

    public static Sr6CareerAttributeResult Prepare(WorkspaceStoredDocument saved, OwnerScope owner,
        Sr6CareerAttributeCommand command, string runtimeDigest, out WorkspaceDocument? replacement)
    {
        replacement = null;
        if (!Sr6CareerAttributeIntegrity.TryFreezeCommand(command, out command) || command.Quote.OwnerId != owner.NormalizedValue
            || command.Quote.WorkspaceId != saved.Id)
            return new(Sr6CareerAttributeOutcome.Conflict, Error: "sr6_attribute_command_invalid");
        if (!Sr6PlayIntegrity.IsValidLedger(saved.Id, saved.ContentRevision, saved.Document.AuxiliaryState)
            || !Sr6PlayIntegrity.MatchesCurrentState(saved.Document.Content, saved.Document.AuxiliaryState))
            return new(Sr6CareerAttributeOutcome.Corrupt, Error: "sr6_play_history_invalid");
        var prior = Sr6CareerAttributeIntegrity.Lookup(saved, command);
        if (prior.Outcome != Sr6CareerAttributeOutcome.NotFound) return prior;
        if (Sr6SavedRunnerAuthority.OperationReserved(saved.Document.AuxiliaryState, command.OperationId))
            return new(Sr6CareerAttributeOutcome.IdempotencyConflict, Error: "sr6_attribute_operation_reserved");
        if (saved.ContentRevision != command.Quote.WorkspaceRevision || saved.SavedRevision != saved.ContentRevision)
            return new(Sr6CareerAttributeOutcome.Conflict, Error: "sr6_attribute_revision_conflict");
        var current = Quote(saved, owner, command.Quote.AttributeId, runtimeDigest);
        if (current.Quote is not { } quote) return current;
        if (quote.BindingDigest != command.Quote.BindingDigest)
            return new(Sr6CareerAttributeOutcome.Conflict, Error: "sr6_attribute_quote_changed");
        if (!quote.CanAdvance) return new(Sr6CareerAttributeOutcome.Blocked, quote, Error: quote.Blocker);
        if ((saved.Document.AuxiliaryState.Sr6CareerAttributeReceipts?.Count ?? 0) >= 4096)
            return Unavailable("sr6_attribute_history_capacity");
        if (!Sr6SavedRunnerAuthority.TryResolve(saved, owner, runtimeDigest, out var authority, out string error)) return Unavailable(error);
        var root = authority!.Root;
        if (Sr6SavedRunnerAuthority.HasExpense(root, command.OperationId))
            return new(Sr6CareerAttributeOutcome.IdempotencyConflict, Error: "sr6_attribute_expense_identity_reserved");
        var natural = Sr6SavedRunnerAuthority.Increment(authority.Natural, quote.AttributeId);
        Sr6SavedRunnerAuthority.Project(root, authority.Foundation, natural);
        root.Element("karma")!.Value = (quote.AvailableKarma - quote.KarmaCost).ToString(CultureInfo.InvariantCulture);
        if (root.Element("expenses") is null) root.Add(new XElement("expenses"));
        root.Element("expenses")!.Add(Sr6CareerAttributeIntegrity.Expense(command));
        var receipt = new Sr6CareerAttributeReceipt(command, saved.ContentRevision + 1,
            quote.AvailableKarma - quote.KarmaCost, command.OperationId, -quote.KarmaCost, "");
        receipt = receipt with { ReceiptDigest = Sr6CareerAttributeIntegrity.ReceiptDigest(receipt) };
        replacement = saved.Document with
        {
            State = saved.Document.State with
            {
                Payload = root.ToString(SaveOptions.DisableFormatting),
                AuxiliaryState = saved.Document.AuxiliaryState with
                { Sr6CareerAttributeReceipts = [.. saved.Document.AuxiliaryState.Sr6CareerAttributeReceipts ?? [], receipt] }
            }
        };
        return new(Sr6CareerAttributeOutcome.Applied, quote, receipt);
    }

    private static Sr6CareerAttributeResult Unavailable(string error) => new(Sr6CareerAttributeOutcome.Unavailable, Error: error);
}
