using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Rulesets.Sr6;

public static partial class Sr6LifePathRules
{
    public static CharacterCreationFoundationResult<Sr6LifePathProfileCommit>? LookupProfile(
        WorkspaceStoredDocument saved, Sr6LifePathProfileConfirmRequest request) => LookupProfile(saved, request, AdmittedContent);

    internal static CharacterCreationFoundationResult<Sr6LifePathProfileCommit>? LookupProfile(
        WorkspaceStoredDocument saved, Sr6LifePathProfileConfirmRequest request, Sr6LifePathContent? content)
    {
        if (!Sr6LifePathIntegrity.IsProfileConfirmed(request))
            return Blocked<Sr6LifePathProfileCommit>(Sr6CreationFoundationBlockers.ConfirmationRequired);
        var loaded = Load(saved, content);
        if (loaded.Value is null) return new(loaded.Outcome, null, loaded.Blockers);
        if (saved.Document.AuxiliaryState.Sr6LifePathReceipts?.Any(r => r.Command.OperationId == request.OperationId) == true
            || saved.Document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts?.Any(r => r.Command.OperationId == request.OperationId) == true)
            return Blocked<Sr6LifePathProfileCommit>(Sr6CreationFoundationBlockers.OperationConflict);
        var prior = saved.Document.AuxiliaryState.Sr6LifePathProfileReceipts?.SingleOrDefault(r => r.Command.OperationId == request.OperationId);
        if (prior is null) return null;
        return saved.CanReplayReceipt(prior.CommittedContentRevision) && Sr6LifePathIntegrity.Digest(prior.Command) == Sr6LifePathIntegrity.Digest(request)
            ? Success(new Sr6LifePathProfileCommit(prior, true))
            : Blocked<Sr6LifePathProfileCommit>(Sr6CreationFoundationBlockers.OperationConflict);
    }

    public static bool TryBuildProfile(WorkspaceStoredDocument saved, Sr6LifePathProfileConfirmRequest request,
        out WorkspaceDocument document, out Sr6LifePathProfileReceipt receipt)
        => TryBuildProfile(saved, request, AdmittedContent, out document, out receipt);

    internal static bool TryBuildProfile(WorkspaceStoredDocument saved, Sr6LifePathProfileConfirmRequest request,
        Sr6LifePathContent? content, out WorkspaceDocument document, out Sr6LifePathProfileReceipt receipt)
    {
        document = null!;
        receipt = null!;
        if (!Sr6LifePathIntegrity.IsProfileConfirmed(request) || LookupProfile(saved, request, content) is not null
            || Load(saved, content).Value is not { } current || request.Binding != current.Binding
            || saved.ContentRevision != saved.SavedRevision
            || Sr6LifePathIntegrity.ReceiptCount(saved.Document.AuxiliaryState) >= Sr6LifePathIntegrity.MaximumReceipts)
            return false;
        var before = saved.Document.AuxiliaryState.CharacterCreationBootstrapBinding!;
        if (!Sr6LifePathIntegrity.TryApplyProfile(saved.Document.Content, before, request.Profile, out var xml, out var bootstrap)) return false;
        var unsigned = new Sr6LifePathProfileReceipt(Sr6LifePathProfileReceipt.SchemaV1, request,
            saved.Document.Content, before, bootstrap, saved.ContentRevision + 1, "");
        receipt = unsigned with { ReceiptDigest = Sr6LifePathIntegrity.ProfileReceiptDigest(unsigned) };
        document = saved.Document with
        {
            State = saved.Document.State with
            {
                Payload = xml,
                AuxiliaryState = saved.Document.AuxiliaryState with
                {
                    CharacterCreationBootstrapBinding = bootstrap,
                    Sr6LifePathProfileReceipts = [.. saved.Document.AuxiliaryState.Sr6LifePathProfileReceipts ?? [], receipt]
                }
            }
        };
        return Load(saved with { Document = document, ContentRevision = receipt.CommittedContentRevision,
            SavedRevision = receipt.CommittedContentRevision }, content).Value is not null;
    }
}
