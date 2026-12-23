using System.Text.Json;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

// This internal contract is implemented by the engine's sealed XML adapter.
// A public query provider cannot attest to its own statelessness.
internal interface ICompletionArchiveQueries
{
    bool IsStatelessParser { get; }
}

public static partial class CharacterCreationCompletionTransaction
{
    // A cold reader uses the store's configured query implementation. Check
    // this before publishing private inputs, and then reopen the actual new
    // capture after flushing the staged record. The original lease and request
    // are independently rechecked in TryBuild.
    internal static bool MatchesCompletionWriteSources(
        IWorkspaceStore store, CharacterCreationCampaignExecutionContext? campaign,
        ICharacterFileQueries? queries, CharacterCreationFinalizationReceipt receipt,
        string? digest, ICharacterCreationRuleSourceRecovery? publishedSources = null)
        => campaign?.VerifiedApply is not { } continuation
            || continuation.MatchesWriteSources(store, campaign, queries, receipt, digest, publishedSources);

    // Attach the live operation solely to the writer's newly opened history.
    // The delegate still recovers each source and committed observation from
    // private storage, never from the live grant or the proposed receipt.
    internal static ICharacterCreationRuleSourceRecovery? BindCompletionWriteRecovery(
        IWorkspaceStore store, CharacterCreationCampaignExecutionContext? campaign,
        ICharacterCreationRuleSourceRecovery? recovery)
        => recovery is not null && campaign?.VerifiedApply is { } continuation
            && continuation.MatchesWriter(store, campaign)
            ? new VerifiedWriteRecovery(continuation, recovery)
            : recovery;

    private sealed class VerifiedWriteRecovery(ReviewCalculation.ApplyContinuation continuation,
        ICharacterCreationRuleSourceRecovery recovery) : ICharacterCreationRuleSourceRecovery
    {
        internal ReviewCalculation.ApplyContinuation Continuation { get; } = continuation;
        public bool ValidateRetainedRuleSources() => recovery.ValidateRetainedRuleSources();
        public bool TryRecoverRuleSources(string digest, out CharacterCreationRuleSourceExecutionContext? execution)
            => recovery.TryRecoverRuleSources(digest, out execution);
        public bool TryRecoverCampaignAuthority(CharacterCreationCampaignBinding binding, string receiptDigest,
            out CharacterCreationCampaignExecutionContext? execution)
            => recovery.TryRecoverCampaignAuthority(binding, receiptDigest, out execution);
    }

    internal sealed partial class ReviewCalculation
    {
        internal sealed partial class ApplyContinuation
        {
            // Snapshot only data while the writer still owns its first verified
            // pass. The second TryBuild closes this continuation as before; the
            // store may hand off the snapshot only after successful replacement.
            internal CompletionReadbackObservation? ObserveReadback(IWorkspaceStore store,
                CharacterCreationCampaignExecutionContext live,
                ICharacterCreationRuleSourceRecovery recovery,
                CharacterCreationCompletionAuthority authority, CharacterCreationFinalizationReceipt receipt)
            {
                if (!MatchesWriter(store, live) || Volatile.Read(ref binding) is not { } bound
                    || bound.Calculation.Queries is not ICompletionArchiveQueries { IsStatelessParser: true }
                    || authority.Proposal.PolicyRequirement != CharacterCreationPolicyRequirement.Complete
                    || authority.Proposal.RuleSourceCaptureDigest is not { } digest
                    || authority.Proposal.CampaignAuthority is not { } campaignBinding
                    || !recovery.ValidateRetainedRuleSources()
                    || !recovery.TryRecoverRuleSources(digest, out var sources) || sources is null
                    || !recovery.TryRecoverCampaignAuthority(campaignBinding, receipt.ReceiptDigest, out var committed)
                    || committed is not { IsCommittedReplay: true }
                    || !TryReadArchiveProjection(authority, receipt, committed, sources, default, out var projection)
                    || projection is null) return null;
                var inputs = sources.ExportPrivateInputs();
                if ("sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(inputs))
                    != bound.Calculation.PrivateInputsDigest) return null;
                string campaignJson = JsonSerializer.Serialize(committed.Revalidate(campaignBinding));
                if (!MatchesWriter(store, live) || !ReferenceEquals(Volatile.Read(ref binding), bound)) return null;
                var value = bound.Calculation;
                return new(store, value.Queries, value.Owner.Owner, value.WorkspaceId, bound.Thread,
                    value.AuthorityJson, value.ProjectionJson, JsonSerializer.Serialize(receipt),
                    inputs, campaignJson);
            }

            internal void EndMaterialization()
            {
                if (Volatile.Read(ref reads) >= 2) Dispose();
            }

            internal bool MatchesWriter(IWorkspaceStore store, CharacterCreationCampaignExecutionContext campaign)
                => Volatile.Read(ref binding) is { } bound
                    && bound.Calculation.ArchiveVerified && ReferenceEquals(bound.Calculation.Store, store)
                    && bound.Thread == Environment.CurrentManagedThreadId
                    && ReferenceEquals(applyCampaign, campaign) && Volatile.Read(ref reads) == 1
                    && Volatile.Read(ref reading) == 0 && ValidOwner(bound.Lease, bound.Calculation.Owner);

            internal bool MatchesWriteSources(IWorkspaceStore store,
                CharacterCreationCampaignExecutionContext campaign, ICharacterFileQueries? queries,
                CharacterCreationFinalizationReceipt receipt, string? digest,
                ICharacterCreationRuleSourceRecovery? publishedSources)
            {
                if (!MatchesWriter(store, campaign) || !IsCurrentReceipt(receipt)
                    || Volatile.Read(ref binding) is not { } bound || digest is null
                    || !ReferenceEquals(queries, bound.Calculation.Queries)) return false;
                if (publishedSources is null) return true;
                var value = bound.Calculation;
                return publishedSources.ValidateRetainedRuleSources()
                    && publishedSources.TryRecoverRuleSources(digest, out var actual)
                    && actual is not null
                    && actual.MatchesArchiveInputs(value.Queries, value.Owner.Owner.Value, value.PrivateInputsDigest)
                    && MatchesWriter(store, campaign);
            }

            internal bool IsCurrentReceipt(CharacterCreationFinalizationReceipt receipt)
                => Volatile.Read(ref binding) is { } bound && bound.Calculation.ArchiveVerified
                    && receipt.WorkspaceId == bound.Calculation.WorkspaceId
                    && receipt.CommandDigest == bound.CommandDigest
                    && receipt.IdempotencyKeyDigest == bound.IdempotencyDigest;

            // Both the full projection and a separate, decoded private archive
            // replay matched before publication. Only substitute the pure graph
            // calculation. The archive validator checks the retained files,
            // original, witness, campaign and receipt on every pass.
            internal bool TryReadArchiveProjection(CharacterCreationCompletionAuthority authority,
                CharacterCreationFinalizationReceipt receipt, CharacterCreationCampaignExecutionContext? campaign,
                CharacterCreationRuleSourceExecutionContext? sources, CancellationToken cancellationToken,
                out CharacterCreationCompletionFinalizationProjection? projection)
            {
                projection = null;
                var bound = Volatile.Read(ref binding);
                var live = applyCampaign;
                if (bound is null || live is null || campaign is null || sources is null
                    || !IsCurrentReceipt(receipt) || bound.Thread != Environment.CurrentManagedThreadId
                    || Volatile.Read(ref reading) != 0 || Volatile.Read(ref reads) is not (1 or 2)
                    || !ReferenceEquals(live.VerifiedApply, this) || !ValidOwner(bound.Lease, bound.Calculation.Owner)
                    || !(ReferenceEquals(live, campaign) || campaign.IsCommittedReplay))
                    return false;
                var value = bound.Calculation;
                if (!sources.HasStatelessArchiveQueries
                    || !sources.MatchesArchiveInputs(value.Queries, value.Owner.Owner.Value, value.PrivateInputsDigest)
                    || JsonSerializer.Serialize(authority) != value.AuthorityJson
                    || receipt.ReceiptDigest != CharacterCreationFinalizationDigest.ComputeReceiptDigest(receipt))
                    return false;
                var resolved = JsonSerializer.Deserialize<CharacterCreationCompletionFinalizationProjection>(
                    value.ProjectionJson);
                if (resolved is null || resolved.ProjectionDigest !=
                        CharacterCreationCompletionFinalizationRules.ComputeProjectionDigest(resolved)
                    || resolved.BootstrapSourceSnapshotDigest != value.BootstrapDigest
                    || !live.AuthorizesApplyBinding(value.Owner.Owner.Value, resolved.Binding,
                        authority.Proposal.CampaignAuthority, cancellationToken))
                    return false;
                var actual = live.Revalidate(authority.Proposal.CampaignAuthority, cancellationToken);
                if (actual.Failure != CharacterCreationCampaignFailure.None
                    || campaign.IsCommittedReplay && campaign.Revalidate(authority.Proposal.CampaignAuthority,
                        cancellationToken) != actual
                    || !ReferenceEquals(Volatile.Read(ref binding), bound)
                    || !ValidOwner(bound.Lease, value.Owner)) return false;
                cancellationToken.ThrowIfCancellationRequested();
                projection = resolved;
                return true;
            }
        }
    }
}

public sealed partial class CharacterCreationRuleSourceExecutionContext
{
    internal bool HasStatelessArchiveQueries =>
        queries is ICompletionArchiveQueries { IsStatelessParser: true };

    internal bool MatchesArchiveInputs(ICharacterFileQueries expectedQueries, string expectedOwner,
        string expectedInputs)
        => ReferenceEquals(queries, expectedQueries) && admittedOwnerId8725 == expectedOwner
            && capture.ComputePrivateInputsDigest() == expectedInputs;

    internal bool MatchesArchiveInputBytes(ICharacterFileQueries expectedQueries, string expectedOwner,
        ReadOnlySpan<byte> expectedInputs)
        => HasStatelessArchiveQueries && ReferenceEquals(queries, expectedQueries)
            && admittedOwnerId8725 == expectedOwner
            && expectedInputs.SequenceEqual(capture.ExportPrivateInputs());
}
