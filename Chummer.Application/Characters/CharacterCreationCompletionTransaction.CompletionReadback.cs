using System.Text.Json;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public static partial class CharacterCreationCompletionTransaction
{
    // Owned by one current-display observation or one synchronous local capture. This is a calculation slot,
    // independent of the writer's one-shot readback and of current-environment
    // evaluation. No validated history, recovery or execution survives a read.
    internal sealed class CompletionArchiveDisplayObservation : IDisposable
    {
        private sealed record Inputs(string AuthorityJson, string ReceiptJson, byte[] Sources, string? CampaignJson);
        private sealed record Data(Inputs Inputs, string ProjectionJson);
        private Data? data;
        private bool retired;
        private readonly ICharacterFileQueries queries;
        private readonly OwnerScope owner;
        private readonly CharacterWorkspaceId id;

        internal bool HasProjection => !retired && data is not null;

        // Only the detached comparison inputs and projection survive between
        // reads. Cancellation clears the borrower's private bytes independently.
        internal CompletionArchiveDisplayObservation CopyForPreview()
        {
            if (retired || data is not { } stored) throw Refuse();
            var inputs = stored.Inputs with { Sources = (byte[])stored.Inputs.Sources.Clone() };
            return new(queries, owner, id) { data = new(inputs, stored.ProjectionJson) };
        }

        internal CompletionArchiveDisplayObservation(ICharacterFileQueries queries, OwnerScope owner, CharacterWorkspaceId id)
            => (this.queries, this.owner, this.id) = (queries, owner, id);

        public void Dispose()
        {
            retired = true;
            if (data is { } stored) Array.Clear(stored.Inputs.Sources);
            data = null;
        }

        private InvalidDataException Refuse()
        {
            Dispose();
            return new("Completion display calculation changed.");
        }

        internal Recovery Bind(ICharacterCreationRuleSourceRecovery recovery,
            CharacterCreationCompletionAuthority authority, CharacterCreationFinalizationReceipt receipt,
            CancellationToken cancellationToken)
        {
            if (retired || queries is not ICompletionArchiveQueries { IsStatelessParser: true }
                || receipt.WorkspaceId != id
                || authority.Schema is not (CharacterCreationCompletionAuthority.SchemaV3
                    or CharacterCreationCompletionAuthority.SchemaV4)
                || authority.SelectedReplay is null || authority.Proposal.RuleSourceExecutionSchema is null)
                throw Refuse();
            return new(this, recovery, JsonSerializer.Serialize(authority), JsonSerializer.Serialize(receipt), cancellationToken);
        }

        private static bool SameInputs(Inputs left, Inputs right)
            => left.AuthorityJson == right.AuthorityJson && left.ReceiptJson == right.ReceiptJson
                && left.CampaignJson == right.CampaignJson && left.Sources.AsSpan().SequenceEqual(right.Sources);

        internal sealed class Recovery : ICharacterCreationRuleSourceRecovery, IDisposable
        {
            private CompletionArchiveDisplayObservation? observation;
            private ICharacterCreationRuleSourceRecovery? recovery;
            private Inputs? pending;
            private readonly string authorityJson;
            private readonly string receiptJson;
            private readonly CancellationToken readCancellation;

            internal Recovery(CompletionArchiveDisplayObservation observation, ICharacterCreationRuleSourceRecovery recovery,
                string authorityJson, string receiptJson, CancellationToken readCancellation)
                => (this.observation, this.recovery, this.authorityJson, this.receiptJson, this.readCancellation)
                    = (observation, recovery, authorityJson, receiptJson, readCancellation);

            // End this call's borrowing, without disposing its store-owned recovery.
            public void Dispose() { pending = null; recovery = null; observation = null; }

            private CompletionArchiveDisplayObservation RequireActive(CancellationToken cancellationToken = default)
            {
                var value = observation ?? throw new InvalidDataException("Completion display read ended.");
                try
                {
                    readCancellation.ThrowIfCancellationRequested();
                    cancellationToken.ThrowIfCancellationRequested();
                    if (value.retired || recovery is null) throw value.Refuse();
                    return value;
                }
                catch { value.Dispose(); pending = null; throw; }
            }

            public bool ValidateRetainedRuleSources()
            {
                var value = RequireActive();
                bool valid = recovery!.ValidateRetainedRuleSources();
                if (!valid) value.Dispose();
                return valid;
            }

            public bool TryRecoverRuleSources(string digest, out CharacterCreationRuleSourceExecutionContext? execution)
            {
                var value = RequireActive();
                bool valid = recovery!.TryRecoverRuleSources(digest, out execution);
                if (!valid) value.Dispose();
                return valid;
            }

            public bool TryRecoverCampaignAuthority(CharacterCreationCampaignBinding binding, string receiptDigest,
                out CharacterCreationCampaignExecutionContext? execution)
            {
                var value = RequireActive();
                bool valid = recovery!.TryRecoverCampaignAuthority(binding, receiptDigest, out execution);
                if (!valid) value.Dispose();
                return valid;
            }

            private Inputs Observe(CharacterCreationCompletionAuthority authority, CharacterCreationFinalizationReceipt receipt,
                CharacterCreationCampaignExecutionContext? campaign, CharacterCreationRuleSourceExecutionContext? sources,
                CancellationToken cancellationToken)
            {
                var value = RequireActive(cancellationToken);
                if (sources is null || receipt.WorkspaceId != value.id
                    || JsonSerializer.Serialize(authority) != authorityJson || JsonSerializer.Serialize(receipt) != receiptJson)
                    throw value.Refuse();
                byte[] inputs = (byte[])sources.ExportPrivateInputs().Clone();
                if (!sources.MatchesArchiveInputBytes(value.queries, value.owner.Value, inputs)) throw value.Refuse();
                string? campaignJson = null;
                if (authority.Proposal.CampaignAuthority is { } binding)
                {
                    if (campaign is not { IsCommittedReplay: true }) throw value.Refuse();
                    var committed = campaign.Revalidate(binding, cancellationToken);
                    if (committed.Failure != CharacterCreationCampaignFailure.None) throw value.Refuse();
                    campaignJson = JsonSerializer.Serialize(committed);
                }
                else if (campaign is not null) throw value.Refuse();
                RequireActive(cancellationToken);
                return new(authorityJson, receiptJson, inputs, campaignJson);
            }

            internal bool TryReadArchiveProjection(CharacterCreationCompletionAuthority authority,
                CharacterCreationFinalizationReceipt receipt, CharacterCreationCampaignExecutionContext? campaign,
                CharacterCreationRuleSourceExecutionContext? sources, CancellationToken cancellationToken,
                out CharacterCreationCompletionFinalizationProjection? projection)
            {
                projection = null;
                var value = RequireActive(cancellationToken);
                var actual = Observe(authority, receipt, campaign, sources, cancellationToken);
                if (value.data is not { } stored)
                {
                    pending = actual;
                    return false;
                }
                if (!SameInputs(stored.Inputs, actual)) throw value.Refuse();
                var resolved = JsonSerializer.Deserialize<CharacterCreationCompletionFinalizationProjection>(stored.ProjectionJson);
                if (resolved is null || resolved.ProjectionDigest !=
                    CharacterCreationCompletionFinalizationRules.ComputeProjectionDigest(resolved)) throw value.Refuse();
                RequireActive(cancellationToken);
                projection = resolved;
                return true;
            }

            internal void RememberArchiveProjection(CharacterCreationCompletionAuthority authority,
                CharacterCreationFinalizationReceipt receipt, CharacterCreationCampaignExecutionContext? campaign,
                CharacterCreationRuleSourceExecutionContext? sources, CharacterCreationCompletionFinalizationProjection projection,
                CancellationToken cancellationToken)
            {
                var value = RequireActive(cancellationToken);
                var actual = Observe(authority, receipt, campaign, sources, cancellationToken);
                if (pending is null || !SameInputs(pending, actual) || value.data is not null) throw value.Refuse();
                string json = JsonSerializer.Serialize(projection);
                var detached = JsonSerializer.Deserialize<CharacterCreationCompletionFinalizationProjection>(json);
                if (detached is null || detached.ProjectionDigest !=
                    CharacterCreationCompletionFinalizationRules.ComputeProjectionDigest(detached)) throw value.Refuse();
                RequireActive(cancellationToken);
                value.data = new(actual, json);
                pending = null;
            }
        }
    }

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
