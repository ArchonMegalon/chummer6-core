using System.Text.Json;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public static partial class CharacterCreationCompletionTransaction
{
    internal static CompletionReadbackObservation? ObserveCompletionWrite(IWorkspaceStore store,
        CharacterCreationCampaignExecutionContext? campaign, ICharacterCreationRuleSourceRecovery? recovery,
        WorkspaceDocument document)
    {
        if (campaign is null || recovery is not VerifiedWriteRecovery verified
            || document.State.RulesetId != "sr5"
            || document.AuxiliaryState.CharacterCreationFinalizationArchive?.CompletionAuthority is not { } authority
            || document.AuxiliaryState.CharacterCreationFinalizationReceipts is not { Count: 1 } receipts)
            return null;
        try { return verified.Continuation.ObserveReadback(store, campaign, recovery, authority, receipts[0].Receipt); }
        catch (Exception error) when (IsAdmissionFailure(error)) { return null; }
    }

    // Private data identities, never a live campaign, lease, calculation or its
    // mutable execution accounting. Only the atomic store hands this to one
    // freshly opened, byte-matched read; it cannot admit another command.
    internal sealed class CompletionReadbackObservation : IDisposable
    {
        private sealed record Data(IWorkspaceStore Store, ICharacterFileQueries Queries, OwnerScope Owner,
            CharacterWorkspaceId Id, int Thread, string AuthorityJson, string ProjectionJson,
            string ReceiptJson, byte[] Inputs, string CampaignJson);
        private Data? data;

        private CompletionReadbackObservation(Data value) => data = value;

        internal CompletionReadbackObservation(IWorkspaceStore store, ICharacterFileQueries queries,
            OwnerScope owner, CharacterWorkspaceId id, int thread, string authorityJson, string projectionJson,
            string receiptJson, byte[] inputs, string campaignJson)
            => data = new(store, queries, owner, id, thread, authorityJson, projectionJson,
                receiptJson, (byte[])inputs.Clone(), campaignJson);

        public void Dispose() => Interlocked.Exchange(ref data, null);

        internal CompletionReadbackObservation? Detach()
            => Interlocked.Exchange(ref data, null) is { } value ? new(value) : null;

        internal Recovery? Bind(IWorkspaceStore store, ICharacterFileQueries? queries,
            OwnerScope owner, CharacterWorkspaceId id, ICharacterCreationRuleSourceRecovery recovery)
            => Recovery.Take(this, store, queries, owner, id, recovery);

        internal sealed class Recovery : ICharacterCreationRuleSourceRecovery, IDisposable
        {
            private Data? data;
            private readonly ICharacterCreationRuleSourceRecovery recovery;
            private bool used;
            private bool mismatched;
            private Recovery(Data value, ICharacterCreationRuleSourceRecovery recovery)
                => (data, this.recovery) = (value, recovery);
            internal bool CanAcknowledge => used && !mismatched && data is { } value
                && value.Thread == Environment.CurrentManagedThreadId;
            public void Dispose() => Interlocked.Exchange(ref data, null);
            public bool ValidateRetainedRuleSources() => recovery.ValidateRetainedRuleSources();
            public bool TryRecoverRuleSources(string digest, out CharacterCreationRuleSourceExecutionContext? execution)
                => recovery.TryRecoverRuleSources(digest, out execution);
            public bool TryRecoverCampaignAuthority(CharacterCreationCampaignBinding binding, string receiptDigest,
                out CharacterCreationCampaignExecutionContext? execution)
                => recovery.TryRecoverCampaignAuthority(binding, receiptDigest, out execution);

            internal static Recovery? Take(CompletionReadbackObservation observation, IWorkspaceStore store,
                ICharacterFileQueries? queries, OwnerScope owner, CharacterWorkspaceId id,
                ICharacterCreationRuleSourceRecovery recovery)
            {
                var value = Interlocked.Exchange(ref observation.data, null);
                return value is not null && ReferenceEquals(value.Store, store)
                    && ReferenceEquals(value.Queries, queries) && value.Owner == owner && value.Id == id
                    && value.Thread == Environment.CurrentManagedThreadId
                    && queries is ICompletionArchiveQueries { IsStatelessParser: true }
                        ? new(value, recovery) : null;
            }

            internal bool TryReadArchiveProjection(CharacterCreationCompletionAuthority authority,
                CharacterCreationFinalizationReceipt receipt, CharacterCreationCampaignExecutionContext? campaign,
                CharacterCreationRuleSourceExecutionContext? sources, CancellationToken cancellationToken,
                out CharacterCreationCompletionFinalizationProjection? projection)
            {
                projection = null;
                var value = data;
                if (value is null || value.Thread != Environment.CurrentManagedThreadId
                    || receipt.WorkspaceId != value.Id || sources is null
                    || campaign is not { IsCommittedReplay: true }
                    || JsonSerializer.Serialize(authority) != value.AuthorityJson
                    || JsonSerializer.Serialize(receipt) != value.ReceiptJson
                    || !sources.MatchesArchiveInputBytes(value.Queries, value.Owner.Value, value.Inputs)
                    || JsonSerializer.Serialize(campaign.Revalidate(authority.Proposal.CampaignAuthority, cancellationToken))
                        != value.CampaignJson)
                { mismatched = true; return false; }
                var resolved = JsonSerializer.Deserialize<CharacterCreationCompletionFinalizationProjection>(value.ProjectionJson);
                if (resolved is null || resolved.ProjectionDigest !=
                        CharacterCreationCompletionFinalizationRules.ComputeProjectionDigest(resolved))
                { mismatched = true; return false; }
                cancellationToken.ThrowIfCancellationRequested();
                projection = resolved;
                used = true;
                return true;
            }
        }
    }
}
