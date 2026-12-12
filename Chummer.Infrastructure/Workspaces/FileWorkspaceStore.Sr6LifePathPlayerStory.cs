using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Rulesets.Sr6;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    public CharacterCreationFoundationResult<Sr6LifePathPlayerStoryCommit> CommitSr6LifePathPlayerStory(
        OwnerScope owner, Sr6LifePathPlayerStoryConfirmRequest request)
    {
        if (!owner.IsLocalSingleUser && IsInvalidScopedOwner(owner))
            return Sr6CreationFoundationRules.Blocked<Sr6LifePathPlayerStoryCommit>(Sr6CreationFoundationBlockers.WorkspaceUnavailable);
        if (!Sr6LifePathIntegrity.IsPlayerStoryConfirmed(request))
            return Sr6CreationFoundationRules.Blocked<Sr6LifePathPlayerStoryCommit>(Sr6CreationFoundationBlockers.ConfirmationRequired);
        var id = request.Binding.WorkspaceId;
        string? path = TryGetPath(owner, id);
        if (path is null) return Sr6CreationFoundationRules.Blocked<Sr6LifePathPlayerStoryCommit>(Sr6CreationFoundationBlockers.WorkspaceUnavailable);
        bool committed = false;
        try
        {
            if (!TrySecureExistingWorkspaceDirectory(owner, allowLegacyMigration: false))
                return Sr6CreationFoundationRules.Blocked<Sr6LifePathPlayerStoryCommit>(Sr6CreationFoundationBlockers.WorkspaceUnavailable);
            using WorkspaceOperationLease operation = AcquireWorkspaceOperation(owner, path);
            var read = ReadWorkspaceUnderLease(owner, id, path, out var delegatedLedger);
            if (!read.Success || read.Value is not { } saved)
                return Sr6CreationFoundationRules.Blocked<Sr6LifePathPlayerStoryCommit>(Sr6CreationFoundationBlockers.WorkspaceUnavailable);
            var prior = Sr6LifePathRules.LookupPlayerStory(saved, request);
            if (prior is not null) return prior;
            if (!Sr6LifePathRules.TryBuildPlayerStory(saved, request, out var replacement, out var decision)
                || !IsValidAuxiliaryState(id, decision.CommittedContentRevision, replacement.AuxiliaryState))
                return Sr6CreationFoundationRules.Blocked<Sr6LifePathPlayerStoryCommit>(Sr6CreationFoundationBlockers.StaleBinding);
            var record = BuildPersistedRecord(replacement, decision.CommittedContentRevision,
                decision.CommittedContentRevision, saved.LocalHistory!, delegatedLedger,
                saved.DelegatedGmHistorySegmentStarts);
            WriteRecordAtomically(path, record, WorkspaceWriteDisposition.ReplaceExisting,
                beforeTargetReplace: () =>
                {
                    if (!Sr6LifePathRules.TryBuildPlayerStory(saved, request, out _, out var current)
                        || current.ReceiptDigest != decision.ReceiptDigest)
                        throw new IOException("SR6 Life Path player story changed before commit.");
                });
            committed = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Inspect the durable operation once; never repeat an ambiguous write.
        }
        var observed = owner.IsLocalSingleUser ? Get(id) : Get(owner, id);
        if (observed.Success && observed.Value is { } workspace
            && Sr6LifePathRules.LookupPlayerStory(workspace, request) is { } recovered)
            return committed && recovered.Value is { } value
                ? recovered with { Value = value with { Replayed = false } } : recovered;
        return Sr6CreationFoundationRules.Blocked<Sr6LifePathPlayerStoryCommit>(Sr6CreationFoundationBlockers.PersistenceUnavailable);
    }
}
