using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>Validated history and optional current-document binding; no source, owner, activation or write authority.</summary>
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
    private readonly string? completionXml;
    private readonly bool currentDocumentValidated;

    private CharacterCreationReceiptHistory3659(string binding, string historyJson, long revision,
        bool composite = false, string? observationOwner = null, string? completionXml = null,
        bool currentDocumentValidated = false)
        => (this.binding, this.historyJson, this.revision, this.composite, this.observationOwner, this.completionXml,
            this.currentDocumentValidated)
            = (binding, historyJson, revision, composite, observationOwner, completionXml, currentDocumentValidated);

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
        ICharacterCreationRuleSourceRecovery? recovery, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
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
            || !WorkspaceAuxiliaryStateIntegrity.TryReadCurrentCompletion(
                unproven.Id, unproven.ContentRevision, unproven.Document, recovery, out var completionXml, cancellationToken))
            return null;
        string historyJson = JsonSerializer.Serialize(archive.State);
        if (Binding(unproven) != binding || Binding(observation) != binding)
            throw new InvalidDataException("Creation observation changed.");
        cancellationToken.ThrowIfCancellationRequested();
        var proven = observation with { };
        Proofs.Add(proven, new(binding, historyJson, receipt.PreviousContentRevision, completionXml: completionXml,
            currentDocumentValidated: true));
        return proven;
    }

    internal bool IsBoundTo(WorkspaceStoredDocument observation)
        => ReferenceEquals(Find(observation), this) && binding == Binding(observation);

    // Attach validates history only. Only ValidateCompletedRead can issue this
    // additional capability, and neither a record copy nor a changed graph retains it.
    internal bool IsCurrentDocumentBoundTo(WorkspaceStoredDocument observation)
        => currentDocumentValidated && IsBoundTo(observation);

    internal static WorkspaceStoredDocument Attach(WorkspaceStoredDocument observation,
        ICharacterCreationRuleSourceRecovery? recovery, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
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
        string? completionXml = null;
        if (composite)
        {
            using var validation = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
            if (recovery is null || !WorkspaceAuxiliaryStateIntegrity.IsValidShape(
                    unproven.Id, unproven.ContentRevision, auxiliary, recovery, cancellationToken)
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
                unproven, out history, out revision, out completionXml, recovery, cancellationToken))
            throw new InvalidDataException("Creation receipt history is unavailable.");
        string historyJson = JsonSerializer.Serialize(history);
        if (Binding(unproven) != binding || Binding(observation) != binding)
            throw new InvalidDataException("Creation observation changed.");
        cancellationToken.ThrowIfCancellationRequested();
        var proven = observation with { };
        Proofs.Add(proven, new(binding, historyJson, revision, composite, observationOwner, completionXml));
        return proven;
    }

    // Empty Extra is admitted only for the canonical inventory reconstructed by
    // a source-replayed native completion with an explicit load review. XML flags,
    // copied observations and receipt DTOs cannot issue this proof. Current source
    // category, price and effect checks remain the retained consumer's responsibility.
    internal bool TryReadReviewedAmmunitionCategories(WorkspaceStoredDocument observation, XElement saved,
        CharacterCareerGearPurchaseRequest request, Guid instance, out IReadOnlyList<string> categories)
    {
        categories = [];
        if (composite || completionXml is null || !IsBoundTo(observation)
            || observation.Document.RulesetId != "sr5" || request.WorkspaceId != observation.Id
            || instance == Guid.Empty || request.SourceId == Guid.Empty
            || observation.Document.AuxiliaryState.CharacterCreationFinalizationReceipts is not { Count: 1 } receipts
            || receipts[0]?.Receipt is not { } receipt || receipt.WorkspaceId != observation.Id
            || observation.ContentRevision < receipt.ContentRevision
            || observation.ContentRevision == receipt.ContentRevision
                && CharacterCreationFinalizationDigest.ComputeUtf8(observation.Document.Content) != receipt.RawCharacterXmlDigest
            || saved.Elements("extra").ToArray() is not [var extra]
            || extra.HasAttributes || extra.Nodes().Any()
            || observation.Document.AuxiliaryState.CharacterCreationFinalizationArchive?.CompletionAuthority?.Proposal
                is not { RuleSourceExecutionSchema: CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4,
                    EquipmentReviewSchema: CharacterCreationAmmunitionEvaluation.ChoicesV1,
                    Selections.InitialAmmunitionLoads3847: { Count: > 0 } loads }
            || loads.Count > 16
            || CharacterCurrentRuleEnvironmentConsumers.ParsePurchaseXml(completionXml) is not { } original
            || CharacterCurrentRuleEnvironmentConsumers.ParsePurchaseXml(observation.Document.Content) is not { } current
            || !bool.TryParse(Scalar(current, "created"), out bool created) || !created
            || Scalar(current, "buildmethod") != receipt.BuildMethod
            || InventoryOwner(original, "gears", "gear", instance, request.SourceId) is not { } originalAmmo
            || InventoryOwner(current, "gears", "gear", instance, request.SourceId) is not { } currentAmmo
            || !XNode.DeepEquals(saved, currentAmmo)
            || !int.TryParse(Scalar(saved, "rating"), NumberStyles.None, CultureInfo.InvariantCulture, out int rating)
            || rating != request.Rating
            || !decimal.TryParse(Scalar(originalAmmo, "qty"), NumberStyles.Number, CultureInfo.InvariantCulture, out var originalQuantity)
            || !decimal.TryParse(Scalar(saved, "qty"), NumberStyles.Number, CultureInfo.InvariantCulture, out var quantity)
            || originalQuantity < 0 || originalQuantity != decimal.Truncate(originalQuantity)
            || quantity != request.Quantity || quantity < 0 || quantity > originalQuantity
            || quantity != decimal.Truncate(quantity)) return false;

        // Depletion changes only quantity. Retain the exact source, instance,
        // empty scalar, historical effects and all other canonical writer fields.
        var retained = new XElement(saved);
        retained.Element("qty")!.Value = originalAmmo.Element("qty")!.Value;
        if (!XNode.DeepEquals(retained, originalAmmo)) return false;
        var weaponIds = new HashSet<Guid>();
        var reviewedCategories = new HashSet<string>(StringComparer.Ordinal);
        decimal loadedRounds = 0;
        foreach (var load in loads)
        {
            // Resolve every authenticated choice exactly, including optional instance
            // ids. A missing/ambiguous reference must not disappear during filtering.
            if (load is null
                || ReviewedInventoryOwner(original, "gears", "gear", load.AmmunitionSourceId, load.AmmunitionId) is not { } ammunition
                || ReviewedInventoryOwner(original, "weapons", "weapon", load.WeaponSourceId, load.WeaponId) is not { } originalWeapon
                || !Guid.TryParse(Scalar(originalWeapon, "guid"), out var weaponId)
                || !weaponIds.Add(weaponId)) return false;
            if (!ReferenceEquals(ammunition, originalAmmo)) continue;
            if (weaponId == instance
                || InventoryOwner(current, "weapons", "weapon", weaponId, load.WeaponSourceId) is not { } currentWeapon
                || !TryReadReviewedClip(originalWeapon, instance, load.Rounds, out int rounds)
                || Scalar(originalWeapon, "category") is not { Length: > 0 } weaponCategory
                || Scalar(currentWeapon, "category") != weaponCategory) return false;
            // Gear quantity is total owned cartridges, not the available remainder.
            // Shared allocations must fit that total, even across weapon categories.
            loadedRounds += rounds;
            if (loadedRounds > originalQuantity) return false;
            reviewedCategories.Add(weaponCategory);
        }
        // The live clip can be depleted or unloaded; its current custody remains
        // subject to the ordinary weapon/session validation, never this history.
        if (reviewedCategories.Count == 0 || !IsBoundTo(observation)) return false;
        categories = reviewedCategories.ToArray();
        return true;
    }

    private static XElement? ReviewedInventoryOwner(XElement root, string container, string row, Guid source, Guid? instance)
    {
        var matches = root.Elements(container).Elements(row).Where(node =>
            Guid.TryParse(Scalar(node, "sourceid"), out var sourceId) && sourceId == source
            && (instance is null || Guid.TryParse(Scalar(node, "guid"), out var id) && id == instance)).ToArray();
        return matches is [var match] && Guid.TryParse(Scalar(match, "guid"), out var owner)
            && ReferenceEquals(InventoryOwner(root, container, row, owner, source), match) ? match : null;
    }

    private static bool TryReadReviewedClip(XElement weapon, Guid ammunition, int? reviewedRounds, out int rounds)
    {
        rounds = 0;
        // Weapon.Save omits clips when unloaded. Only explicit Keep authenticates
        // that shape; an absent round choice continues to require a positive load.
        var containers = weapon.Elements("clips").ToArray();
        if (containers.Length == 0) return reviewedRounds == 0;
        if (containers is not [var clips] || clips.HasAttributes
            || clips.Elements().ToArray() is not [var clip] || clip.Name != "clip" || clip.HasAttributes
            || clips.Nodes().Any(node => node is not XElement && (node is not XText text || !string.IsNullOrWhiteSpace(text.Value)))
            || clip.Elements().Count() != 2
            || clip.Nodes().Any(node => node is not XElement && (node is not XText text || !string.IsNullOrWhiteSpace(text.Value)))
            || !Guid.TryParse(Scalar(clip, "id"), out var loadedId)
            || !int.TryParse(Scalar(clip, "count"), NumberStyles.None, CultureInfo.InvariantCulture, out rounds)) return false;
        // A zero allocation may have no gear id or retain this exact stack's id;
        // malformed and unrelated references are never an unloaded allocation.
        return (rounds == 0 ? loadedId == Guid.Empty || loadedId == ammunition : loadedId == ammunition)
            && (reviewedRounds is { } expected ? expected == rounds : rounds > 0);
    }

    private static XElement? InventoryOwner(XElement root, string container, string row, Guid instance, Guid source)
    {
        if (instance == Guid.Empty || source == Guid.Empty
            || root.Elements(container).ToArray() is not [var inventory]
            || root.Descendants("guid").Count(node => Guid.TryParse(node.Value, out var id) && id == instance) != 1)
            return null;
        var matches = inventory.Elements(row).Where(node => Guid.TryParse(Scalar(node, "guid"), out var id) && id == instance).ToArray();
        return matches is [var match] && Guid.TryParse(Scalar(match, "sourceid"), out var sourceId) && sourceId == source
            ? match : null;
    }

    private static string? Scalar(XElement node, string name)
        => node.Elements(name).ToArray() is [var scalar] && !scalar.HasAttributes && !scalar.HasElements
            && scalar.Nodes().All(child => child is XText) ? scalar.Value : null;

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
