using System.Text.Json;
using Chummer.Contracts.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>
/// Single-use, in-process computation for one service, owner and workspace.
/// Contains no live grant or draft authority. Completion must acquire a new owner
/// lease and campaign admission and independently observe the original inputs.
/// Cannot be constructed from serialized review evidence.
/// </summary>
public sealed class CharacterCreationCompletionDraftComputation
{
    private readonly object service;
    private CharacterCreationCompletionDraftReviewer.Preparation? preparation;

    internal CharacterCreationCompletionDraftComputation(object service,
        CharacterCreationCompletionDraftReviewer.Preparation preparation)
    { this.service = service; this.preparation = preparation; }

    internal CharacterCreationCompletionDraftReviewer.Preparation? Take(
        object expectedService, OwnerContextStamp owner, CharacterWorkspaceId workspace)
    {
        var value = Interlocked.Exchange(ref preparation, null);
        return ReferenceEquals(service, expectedService) && value?.Owner == owner && value.WorkspaceId == workspace
            ? value : null;
    }

    private CharacterCreationCompletionDraftReview? publication;
    private CharacterCreationStartingNuyenSource? cash;

    internal void Published(CharacterCreationCompletionDraftReview review, CharacterCreationStartingNuyenSource? source)
    { publication = review; cash = source; }

    /// <summary>Display data from this exact successful publication; never Apply authority.</summary>
    public CharacterCreationStartingNuyenSource? StartingCashFor(CharacterCreationCompletionDraftReview review)
        => ReferenceEquals(publication, review) && cash is not null
            ? JsonSerializer.Deserialize<CharacterCreationStartingNuyenSource>(JsonSerializer.Serialize(cash)) : null;

    public override string ToString() => nameof(CharacterCreationCompletionDraftComputation);
}

/// <summary>
/// Single-use calculation for an exact explicitly confirmed command. It carries
/// no owner lease or live permission and has no serialized construction route.
/// Apply must acquire fresh signed authority and compare actual store/source bytes.
/// </summary>
public sealed class CharacterCreationCompletionDraftApplyComputation
{
    private readonly object service;
    private readonly OwnerContextStamp owner;
    private Calculation? calculation;
    internal CharacterCreationCompletionDraftApplyComputation(object service, OwnerContextStamp owner,
        CharacterCreationCompletionDraftApplyRequest request, WorkspaceStoredDocument original,
        WorkspaceDocument replacement, CharacterCreationCompletionDraftReceipt receipt, string sourceInputsDigest)
    {
        this.service = service;
        this.owner = owner;
        calculation = new(request, original, replacement, receipt, sourceInputsDigest);
    }
    internal Calculation? Take(object expectedService, OwnerContextStamp expectedOwner,
        CharacterCreationCompletionDraftApplyRequest request)
    {
        var value = Interlocked.Exchange(ref calculation, null);
        return ReferenceEquals(service, expectedService) && owner == expectedOwner && value?.Matches(request) == true
            ? value : null;
    }
    public override string ToString() => nameof(CharacterCreationCompletionDraftApplyComputation);

    internal sealed class Calculation
    {
        private readonly string commandDigest, originalDigest, sourceInputsDigest, auxiliaryJson, receiptJson;
        private readonly WorkspaceDocument template;
        private readonly CharacterWorkspaceId workspace;
        private readonly long contentRevision, savedRevision;
        internal Calculation(CharacterCreationCompletionDraftApplyRequest request, WorkspaceStoredDocument original,
            WorkspaceDocument replacement, CharacterCreationCompletionDraftReceipt receipt, string sourceInputsDigest)
        {
            commandDigest = CharacterCreationFinalizationDigest.Compute(request);
            originalDigest = CharacterCreationFinalizationDigest.Compute(original.Document);
            workspace = original.Id; contentRevision = original.ContentRevision; savedRevision = original.SavedRevision;
            this.sourceInputsDigest = sourceInputsDigest;
            template = replacement;
            auxiliaryJson = JsonSerializer.Serialize(replacement.AuxiliaryState);
            receiptJson = JsonSerializer.Serialize(receipt);
        }
        internal bool Matches(CharacterCreationCompletionDraftApplyRequest request)
            => commandDigest == CharacterCreationFinalizationDigest.Compute(request);
        internal bool TryBuild(Chummer.Contracts.Owners.OwnerScope owner, WorkspaceStoredDocument original,
            ICharacterSourceDataResolver resolver, ICharacterFileQueries queries,
            CharacterCreationCompletionDraftApplyRequest request, CharacterCreationCampaignExecutionContext campaign,
            CancellationToken ct, out WorkspaceDocument? replacement, out CharacterCreationCompletionDraftReceipt? receipt,
            Action<CharacterCreationRuleSourceExecutionContext>? captured)
        {
            replacement = null; receipt = null;
            var proposal = request.Review.Review.Request;
            if (!Matches(request) || workspace != original.Id || contentRevision != original.ContentRevision
                || savedRevision != original.SavedRevision
                || originalDigest != CharacterCreationFinalizationDigest.Compute(original.Document)
                || campaign.IsCalculationOnly || campaign.IsCommittedReplay
                || !campaign.AuthorizesOriginal(owner.Value, original, proposal.CampaignAuthority,
                    CharacterCreationCampaignPhase.Apply, ct)) return false;
            // Hash actual current private source inputs, not portable review pins.
            var sources = CharacterCreationCompletionDraftReviewer.CaptureCurrentSources(resolver, original.Document.Content, proposal);
            if (sources is null || sources.IntegrityDigest != proposal.RuleSourceCaptureDigest
                || sources.ComputePrivateInputsDigest() != sourceInputsDigest) return false;
            // WorkspaceDocument/State have multiple constructors. Rebuild their
            // immutable envelope directly and detach only the serializable ledger.
            var candidate = template with { State = template.State with
                { AuxiliaryState = JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>(auxiliaryJson)! } };
            var result = JsonSerializer.Deserialize<CharacterCreationCompletionDraftReceipt>(receiptJson)!;
            ct.ThrowIfCancellationRequested();
            if (!campaign.AuthorizesOriginal(owner.Value, original, proposal.CampaignAuthority,
                    CharacterCreationCampaignPhase.Apply, ct)) return false;
            // These exact bytes passed full ledger replay during the read-only
            // calculation. Restore only that deterministic result to this call's
            // memo, after current inputs and fresh live authority have matched.
            CharacterCreationCompletionDraftTransaction.RememberCalculatedDraft(workspace, result.ContentRevision, candidate);
            captured?.Invoke(new(sources, queries, owner.Value, original));
            replacement = candidate; receipt = result;
            return true;
        }
    }
}
