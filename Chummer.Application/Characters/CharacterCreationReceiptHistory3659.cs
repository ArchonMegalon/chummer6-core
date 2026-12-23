using System.Runtime.CompilerServices;
using System.Text.Json;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>Validated historical data only; no source, owner, activation or write authority.</summary>
internal sealed class CharacterCreationReceiptHistory3659
{
    // Object identity only, never a digest-keyed cache. Ordinary record copies
    // and JSON round trips cannot copy this proof; record equality stays unchanged.
    private static readonly ConditionalWeakTable<WorkspaceStoredDocument, CharacterCreationReceiptHistory3659> Proofs = new();
    private readonly string binding;
    private readonly string historyJson;
    private readonly long revision;
    private readonly bool composite;
    private readonly string? observationOwner;

    private CharacterCreationReceiptHistory3659(string binding, string historyJson, long revision,
        bool composite = false, string? observationOwner = null)
        => (this.binding, this.historyJson, this.revision, this.composite, this.observationOwner)
            = (binding, historyJson, revision, composite, observationOwner);

    internal static CharacterCreationReceiptHistory3659? Find(WorkspaceStoredDocument observation)
        => Proofs.TryGetValue(observation, out var proof) ? proof : null;

    internal static bool CanValidateCompletedRead(WorkspaceDocument document, ICharacterFileQueries? queries)
        => queries is ICompletionArchiveQueries { IsStatelessParser: true }
            && document.State.RulesetId == "sr5"
            && document.AuxiliaryState.CharacterCreationFinalizationArchive is { State: not null }
            && document.AuxiliaryState.CharacterCreationFinalizationReceipts is { Count: 1 } receipts
            && receipts[0]?.Receipt is not null
            && document.AuxiliaryState.CharacterCreationCompletionDrafts is null or { Count: 0 };

    // This performs the store's full validation itself; callers cannot assert
    // that an archive was validated elsewhere. Only the detached graph supplies
    // the historical data, and the proof stays bound to this exact observation.
    internal static WorkspaceStoredDocument? ValidateCompletedRead(WorkspaceStoredDocument observation,
        ICharacterCreationRuleSourceRecovery? recovery)
    {
        string binding = Binding(observation);
        var auxiliary = JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>(
            JsonSerializer.Serialize(observation.Document.AuxiliaryState))!;
        var unproven = observation with
        {
            Document = observation.Document with
            { State = observation.Document.State with { AuxiliaryState = auxiliary } }
        };
        if (Binding(unproven) != binding || Binding(observation) != binding)
            throw new InvalidDataException("Creation observation changed.");
        if (auxiliary.CharacterCreationFinalizationArchive is not { State: not null } archive
            || auxiliary.CharacterCreationFinalizationReceipts is not { Count: 1 } receipts
            || receipts[0]?.Receipt is not { } receipt
            || auxiliary.CharacterCreationCompletionDrafts is { Count: > 0 }
            || !WorkspaceAuxiliaryStateIntegrity.IsValidShapeAndCurrentCompletion(
                unproven.Id, unproven.ContentRevision, unproven.Document, recovery))
            return null;
        string historyJson = JsonSerializer.Serialize(archive.State);
        if (Binding(unproven) != binding || Binding(observation) != binding)
            throw new InvalidDataException("Creation observation changed.");
        var proven = observation with { };
        Proofs.Add(proven, new(binding, historyJson, receipt.PreviousContentRevision));
        return proven;
    }

    internal bool IsBoundTo(WorkspaceStoredDocument observation)
        => ReferenceEquals(Find(observation), this) && binding == Binding(observation);

    internal static WorkspaceStoredDocument Attach(WorkspaceStoredDocument observation,
        ICharacterCreationRuleSourceRecovery? recovery)
    {
        bool composite = observation.Document.AuxiliaryState.CharacterCreationCompletionDrafts is { Count: > 0 } drafts
            && drafts[^1] is { Baseline.Review.Review.Request.RuleSourceCaptureDigest: not null };
        if (observation.Document.AuxiliaryState.CharacterCreationFinalizationArchive is null && !composite)
            return observation;
        // Validate a detached historical graph, fenced against the original
        // observation before and after recovery. A caller cannot race a mutable
        // auxiliary collection between validation and proof issuance.
        string binding = Binding(observation);
        var auxiliary = JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>(
            JsonSerializer.Serialize(observation.Document.AuxiliaryState))!;
        var unproven = observation with
        {
            Document = observation.Document with
            { State = observation.Document.State with { AuxiliaryState = auxiliary } }
        };
        if (Binding(unproven) != binding) throw new InvalidDataException("Creation observation changed.");
        WorkspaceDocumentAuxiliaryState history;
        long revision;
        string? observationOwner = null;
        if (composite)
        {
            using var validation = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
            if (recovery is null || !WorkspaceAuxiliaryStateIntegrity.IsValidShape(
                    unproven.Id, unproven.ContentRevision, auxiliary, recovery)
                || !CharacterCreationCompletionDraftTransaction.IsValidCurrentDocument(
                    unproven.Document, unproven.ContentRevision)
                || auxiliary.CharacterCreationCompletionDrafts![^1].Baseline.Review.Review.Request.RuleSourceCaptureDigest is not { } digest
                || !recovery.TryRecoverRuleSources(digest, out var execution)
                || execution?.HistoricalObservationOwner is not { Length: > 0 } recoveredOwner
                || !recovery.ValidateRetainedRuleSources())
                throw new InvalidDataException("Creation draft history is unavailable.");
            observationOwner = recoveredOwner;
            history = auxiliary;
            revision = unproven.ContentRevision;
        }
        else if (!CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(
                unproven, out history, out revision, recovery))
            throw new InvalidDataException("Creation receipt history is unavailable.");
        string historyJson = JsonSerializer.Serialize(history);
        if (Binding(unproven) != binding || Binding(observation) != binding)
            throw new InvalidDataException("Creation observation changed.");
        var proven = observation with { };
        Proofs.Add(proven, new(binding, historyJson, revision, composite, observationOwner));
        return proven;
    }

    internal bool TryRead(WorkspaceStoredDocument observation,
        out WorkspaceDocumentAuxiliaryState history, out long historyRevision)
    {
        history = null!;
        historyRevision = 0;
        // Active composite drafts also contain ordinary Creation receipts. This
        // read exposes only detached historical data; the composite-only prefix
        // proof and observation owner still require TryReadComposite below.
        if (binding != Binding(observation)) return false;
        // Readers cannot mutate the private, validated historical graph.
        history = JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>(historyJson)!;
        historyRevision = revision;
        return history is not null;
    }

    // Restores only an already source-replayed draft prefix to a synchronous
    // validation operation. Full observation binding is checked on every use;
    // copied/modified records and deserialized DTOs cannot carry this proof.
    internal bool TryReadComposite(WorkspaceStoredDocument observation,
        out WorkspaceDocumentAuxiliaryState history, out long historyRevision, out string? owner)
    {
        history = null!; historyRevision = 0; owner = null;
        if (!composite || binding != Binding(observation)) return false;
        history = JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>(historyJson)!;
        historyRevision = revision; owner = observationOwner;
        return history is not null;
    }

    internal string? CompositeObservationOwner(WorkspaceStoredDocument observation)
        => composite && binding == Binding(observation) ? observationOwner : null;

    private static string Binding(WorkspaceStoredDocument observation) =>
        CharacterCreationFinalizationDigest.Compute(new
        {
            observation.Id, observation.ContentRevision, observation.SavedRevision,
            observation.LastUpdatedUtc, observation.Document, observation.LocalHistory,
            observation.HasDelegatedGmHistory, observation.DelegatedGmHistorySegmentStarts
        });
}
