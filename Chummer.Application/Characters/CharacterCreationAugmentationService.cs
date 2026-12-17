using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>Owner-bound Create quotes and atomic, receipt-backed reservations. No raw XML write grant.</summary>
public sealed class CharacterCreationAugmentationService(IWorkspaceStore store, IOwnerContextAccessor owners,
    ICharacterSourceDataResolver sources, ICharacterCreationAugmentationAuthority authority)
{
    public CharacterCreationFoundationResult<CharacterCreationAugmentationState> Load(OwnerContextStamp owner,
        CharacterWorkspaceId id, CharacterAugmentationKind kind, CancellationToken ct = default)
        => Read(owner, id, saved =>
        {
            var prepared = Prepare(saved, owner.Owner.NormalizedValue, sources, authority, kind);
            return prepared.Value is { } value && store is ICharacterCreationAugmentationCommitCapability commit
                ? prepared with { Value = value with { PendingOperationId = commit.FindPendingCreationAugmentation(owner.Owner, id) } }
                : prepared;
        }, ct);

    public CharacterCreationFoundationResult<CharacterCreationAugmentationPreview> Preview(OwnerContextStamp owner,
        CharacterCreationAugmentationRequest request, CancellationToken ct = default)
        => Read(owner, request.Binding.WorkspaceId, saved => Quote(saved, owner.Owner.NormalizedValue,
            sources, authority, Freeze(request)), ct);

    public CharacterCreationFoundationResult<CharacterCreationAugmentationReceipt> Confirm(OwnerContextStamp owner,
        CharacterCreationAugmentationConfirmation confirmation, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!OwnerContextAdmission.TryAcquire(owners, owner, out var lease))
            return Reject<CharacterCreationAugmentationReceipt>("The Create owner changed. Reopen this runner.");
        using (lease)
            return store is ICharacterCreationAugmentationCommitCapability commit
                ? commit.CommitCreationAugmentation(owner.Owner, Freeze(confirmation), sources, authority, ct)
                : Reject<CharacterCreationAugmentationReceipt>("Atomic Create augmentation storage is unavailable.");
    }

    public CharacterCreationFoundationResult<CharacterCreationAugmentationReceipt> Recover(OwnerContextStamp owner,
        CharacterWorkspaceId id, Guid operationId, CancellationToken ct = default)
        => Read(owner, id, saved => Lookup(saved, owner.Owner.NormalizedValue, operationId)
            ?? Unknown("No saved receipt is known. Do not repeat an uncertain purchase."), ct);

    private CharacterCreationFoundationResult<T> Read<T>(OwnerContextStamp owner, CharacterWorkspaceId id,
        Func<WorkspaceStoredDocument, CharacterCreationFoundationResult<T>> action, CancellationToken ct) where T : class
    {
        ct.ThrowIfCancellationRequested();
        if (!OwnerContextAdmission.TryAcquire(owners, owner, out var lease))
            return Reject<T>("The Create owner changed. Reopen this runner.");
        using (lease)
        {
            var read = owner.Owner.IsLocalSingleUser ? store.Get(id) : store.Get(owner.Owner, id);
            if (!read.Success || read.Value is not { } saved) return Reject<T>("The saved runner is unavailable.");
            var result = action(saved);
            ct.ThrowIfCancellationRequested();
            return result;
        }
    }

    internal static CharacterCreationFoundationResult<CharacterCreationAugmentationState> Prepare(
        WorkspaceStoredDocument saved, string owner, ICharacterSourceDataResolver sources,
        ICharacterCreationAugmentationAuthority authority, CharacterAugmentationKind kind)
    {
        try
        {
            var state = saved.Document.AuxiliaryState;
            if (saved.Document.RulesetId != "sr5" || saved.ContentRevision <= 0 || saved.ContentRevision == long.MaxValue
                || saved.ContentRevision != saved.SavedRevision || state.CharacterCreationFinalizationArchive is not null
                || state.CharacterCreationCompletionDrafts is not null || state.CharacterCreationBootstrapBinding is null
                || state.CharacterCreationPrerequisiteDraft?.BuildMethod is not
                    (CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen))
                return Reject<CharacterCreationAugmentationState>("This purchase route requires a saved manual SR5 Priority or Sum-to-Ten Create runner.");
            if (!CharacterCreationAugmentationRules.IsValidLedger(saved.Id, saved.ContentRevision,
                    state.CharacterCreationAugmentationDraft, state.CharacterCreationAugmentationReceipts)
                || state.CharacterCreationAugmentationDraft is { } retained
                    && retained.ContextDigest != CharacterCreationAugmentationRules.ContextDigest(saved)
                || state.CharacterCreationAugmentationReceipts?.Any(r => r.OwnerId != owner || !saved.CanReplayReceipt(r.ContentRevision)) == true)
                return Reject<CharacterCreationAugmentationState>("The saved augmentation context or receipt history changed.");
            var raw = XElement.Parse(saved.Document.Content);
            if (raw.Element("cyberwares")?.HasElements == true
                || raw.Element("improvements")?.Elements("improvement").Any(e =>
                    e.Element("improvementsource")?.Value == "EssenceLossChargen") == true)
                return Reject<CharacterCreationAugmentationState>("Imported or existing implants require a separate creation reconciliation; they are preserved.");
            var context = sources.TryCreateContext(saved.Document.Content);
            if (context is null || !context.TryResolveCreationCarryoverPolicy(out var policy) || policy is null
                || !CharacterCreationFinalizationProjector.TryProjectAugmentationInputs(saved, policy, out string xml, out var blockers))
                return Reject<CharacterCreationAugmentationState>("Save the preceding manual choices and Resources before reviewing augmentations; any retained purchases must remain valid.");
            var gear = new CharacterCreationGearService(new WorkspaceContinuationReadView(saved), sources)
                .LoadCompletionInputsFromObservation(saved);
            if (gear.Value is not { Resources: { PendingDraft: not null } resources })
                return new(CharacterCreationFoundationOutcomes.Blocked, null, gear.Blockers);
            var budget = CharacterCreationResourcesService.ReadSavedPurchaseBudget(resources);
            decimal reserved = state.CharacterCreationAugmentationDraft?.PurchaseCost ?? 0;
            if (budget is not { IsExact: true, Overspend: 0 } || budget.KnownPurchaseCost < reserved)
                return Reject<CharacterCreationAugmentationState>("The shared Create funds cannot be established.");
            if (!CharacterCreationAugmentationRules.TryApply(saved, xml, out xml))
                return Reject<CharacterCreationAugmentationState>("The retained augmentation installation cannot be verified.");
            var preparation = authority.PrepareCreationAugmentation(xml, saved.ContentRevision, kind, budget.RemainingNuyen);
            var binding = new CharacterCreationAugmentationBinding(owner, saved.Id, saved.ContentRevision,
                saved.SavedRevision, CharacterCreationFinalizationDigest.ComputeUtf8(saved.Document.Content), saved.Document.AuxiliaryStateDigest);
            return new(CharacterCreationFoundationOutcomes.Success,
                new(binding, preparation, budget.TotalStartingNuyen, budget.KnownPurchaseCost - reserved,
                    reserved, budget.RemainingNuyen, state.CharacterCreationAugmentationDraft), []);
        }
        catch (Exception error) when (error is System.Xml.XmlException or InvalidOperationException or ArgumentException
            or OverflowException or InvalidDataException)
        { return Reject<CharacterCreationAugmentationState>("The saved Create inputs cannot be established exactly."); }
    }

    internal static CharacterCreationFoundationResult<CharacterCreationAugmentationPreview> Quote(
        WorkspaceStoredDocument saved, string owner, ICharacterSourceDataResolver sources,
        ICharacterCreationAugmentationAuthority authority, CharacterCreationAugmentationRequest request)
    {
        if (request.OperationId == Guid.Empty || request.InstanceId == Guid.Empty
            || request.OperationId == request.InstanceId || request.Binding.OwnerId != owner)
            return Reject<CharacterCreationAugmentationPreview>("The operation or owner identity is invalid.");
        var loaded = Prepare(saved, owner, sources, authority, request.Selection.Kind);
        if (loaded.Value is not { } state) return new(loaded.Outcome, null, loaded.Blockers);
        if (request.Binding != state.Binding) return Reject<CharacterCreationAugmentationPreview>("The saved runner changed. Review again.");
        if ((saved.Document.AuxiliaryState.CharacterCreationAugmentationReceipts?.Count ?? 0) >= 128
            || Lookup(saved, owner, request.OperationId) is not null)
            return Reject<CharacterCreationAugmentationPreview>("This operation is already recorded or the bounded purchase history is full.");
        var materialized = authority.QuoteCreationAugmentation(state.Catalog, request.Selection, request.InstanceId);
        if (!materialized.Allowed) return Reject<CharacterCreationAugmentationPreview>(materialized.Blocker ?? "This configuration is unavailable.");
        var line = new CharacterCreationAugmentationLine(request.Selection, request.InstanceId,
            state.Catalog.Entries.Single(e => e.SourceId == request.Selection.SourceId).Name,
            state.Catalog.CatalogDigest, materialized.Quote, materialized.InstalledXml);
        var lines = (state.Draft?.Lines ?? []).Append(line).ToArray();
        var draft = new CharacterCreationAugmentationDraft(CharacterCreationAugmentationRules.ContextDigest(saved), lines,
            checked(state.ReservedAugmentations + materialized.Quote.ChargedCost),
            materialized.Quote.Effects.Where(e => e.ImprovementSource == "EssenceLossChargen").ToArray(), string.Empty);
        draft = draft with { DraftDigest = CharacterCreationAugmentationRules.DraftDigest(draft) };
        decimal remaining = state.RemainingNuyen - materialized.Quote.ChargedCost;
        if (remaining < 0) return Reject<CharacterCreationAugmentationPreview>("The purchase exceeds shared Create funds.");
        var preview = new CharacterCreationAugmentationPreview(request, draft, materialized.Quote,
            state.TotalStartingNuyen, state.OtherPurchases, remaining, string.Empty);
        preview = preview with { PreviewDigest = CharacterCreationAugmentationRules.PreviewDigest(preview) };
        return new(CharacterCreationFoundationOutcomes.Success, Freeze(preview), []);
    }

    internal static bool TryBuild(WorkspaceStoredDocument saved, string owner,
        ICharacterSourceDataResolver sources, ICharacterCreationAugmentationAuthority authority,
        CharacterCreationAugmentationConfirmation confirmation, out WorkspaceDocument? replacement,
        out CharacterCreationAugmentationReceipt? receipt)
    {
        replacement = null; receipt = null;
        if (!confirmation.ExplicitlyConfirmed) return false;
        var result = Quote(saved, owner, sources, authority, confirmation.Preview.Request);
        if (result.Value is not { } preview || preview.PreviewDigest != confirmation.Preview.PreviewDigest
            || CharacterCreationAugmentationRules.PreviewDigest(confirmation.Preview) != preview.PreviewDigest) return false;
        var history = saved.Document.AuxiliaryState.CharacterCreationAugmentationReceipts ?? [];
        receipt = new(owner, saved.Id, preview.Request.OperationId, saved.ContentRevision, saved.ContentRevision + 1,
            CharacterCreationFinalizationDigest.Compute(confirmation), history.LastOrDefault()?.ReceiptDigest ?? string.Empty,
            preview.Draft, string.Empty);
        receipt = receipt with { ReceiptDigest = CharacterCreationAugmentationRules.ReceiptDigest(receipt) };
        var auxiliary = saved.Document.AuxiliaryState with { CharacterCreationAugmentationDraft = preview.Draft,
            CharacterCreationAugmentationReceipts = history.Append(receipt).ToArray() };
        if (!CharacterCreationAugmentationRules.IsValidLedger(saved.Id, receipt.ContentRevision,
                preview.Draft, auxiliary.CharacterCreationAugmentationReceipts)) return false;
        replacement = saved.Document with { State = saved.Document.State with { AuxiliaryState = auxiliary } };
        return true;
    }

    internal static CharacterCreationFoundationResult<CharacterCreationAugmentationReceipt>? Lookup(
        WorkspaceStoredDocument saved, string owner, Guid operation, string? commandDigest = null)
    {
        if (!CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(saved, out var state, out long historyRevision)
            || !CharacterCreationAugmentationRules.IsValidLedger(saved.Id, historyRevision,
                state.CharacterCreationAugmentationDraft, state.CharacterCreationAugmentationReceipts))
            return Reject<CharacterCreationAugmentationReceipt>("The durable Create receipt history is invalid.");
        var receipt = state.CharacterCreationAugmentationReceipts?.SingleOrDefault(r => r.OperationId == operation);
        if (receipt is null) return null;
        return receipt.OwnerId == owner && saved.CanReplayReceipt(receipt.ContentRevision)
            && (commandDigest is null || receipt.CommandDigest == commandDigest)
                ? new(CharacterCreationFoundationOutcomes.Success, Freeze(receipt), [])
                : Reject<CharacterCreationAugmentationReceipt>("The operation belongs to different inputs or an imported history.");
    }

    internal static T Freeze<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
    internal static CharacterCreationFoundationResult<CharacterCreationAugmentationReceipt> Unknown(string blocker)
        => new(CharacterCreationAugmentationOutcomes.Unknown, null, [blocker]);
    internal static CharacterCreationFoundationResult<T> Reject<T>(string blocker) where T : class
        => new(CharacterCreationFoundationOutcomes.Blocked, null, [blocker]);
}
