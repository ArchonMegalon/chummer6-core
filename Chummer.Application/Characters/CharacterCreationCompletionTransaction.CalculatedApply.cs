using System.Text.Json;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public static partial class CharacterCreationCompletionTransaction
{
    internal sealed partial class ReviewCalculation
    {
        // Consume a fresh calculation for one explicit final Apply. Publication
        // and Apply compete for the same state; neither can reuse the other's result.
        internal bool TryCreateApplyContinuation(
            IWorkspaceStore store, IOwnerContextLease lease, OwnerContextStamp expectedOwner,
            ICharacterFileQueries queries, CharacterCreationCompletionApplyRequest request,
            CancellationToken cancellationToken, out ApplyContinuation? continuation)
            => ApplyContinuation.TryCreate(this, store, lease, expectedOwner, queries, request,
                cancellationToken, out continuation);

        // The service confines this owner-lease-bound value to its synchronous
        // store call and disposes it when that call returns. Only the two existing
        // TryBuild admissions may read it; failure, disposal or a third read closes it.
        internal sealed partial class ApplyContinuation : IDisposable
        {
            private sealed record Binding(State Calculation, IOwnerContextLease Lease,
                string CommandDigest, string IdempotencyDigest, string RequestDigest, int Thread);

            private Binding? binding;
            private CharacterCreationCampaignExecutionContext? applyCampaign;
            private int reads;
            private int reading;

            private ApplyContinuation(Binding binding) => this.binding = binding;
            public override string ToString() => nameof(ApplyContinuation);
            public void Dispose()
            {
                Interlocked.Exchange(ref binding, null);
                Interlocked.Exchange(ref applyCampaign, null);
            }

            internal static bool TryCreate(ReviewCalculation calculation,
                IWorkspaceStore store, IOwnerContextLease lease, OwnerContextStamp expectedOwner,
                ICharacterFileQueries queries, CharacterCreationCompletionApplyRequest request,
                CancellationToken cancellationToken, out ApplyContinuation? continuation)
            {
                var value = Interlocked.Exchange(ref calculation.state, null);
                continuation = null;
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (value is null || !ReferenceEquals(value.Store, store)
                        || !ReferenceEquals(value.Queries, queries) || value.Owner != expectedOwner
                        || !ValidOwner(lease, expectedOwner)
                        || store is OwnerBoundCreationWorkspaceStore or WorkspaceContinuationReadView)
                        return false;
                    var command = Freeze(request);
                    if (!TryReadProjection(value, command, out _, out _)) return false;
                    string requestDigest = CharacterCreationFinalizationDigest.Compute(command);
                    if (requestDigest != CharacterCreationFinalizationDigest.Compute(request)
                        || !ValidOwner(lease, expectedOwner)) return false;
                    cancellationToken.ThrowIfCancellationRequested();
                    continuation = new(new(value, lease, CommandDigest(command),
                        CharacterCreationFinalizationDigest.ComputeIdempotencyKeyDigest(command.IdempotencyKey),
                        requestDigest, Environment.CurrentManagedThreadId));
                    return true;
                }
                catch (Exception error) when (IsAdmissionFailure(error)) { return false; }
            }

            // The caller supplies the actual already-admitted store observation.
            // No Get or workspace lease acquisition; archive validation is retained.
            internal bool TryReadForApply(
                IWorkspaceStore admittedStore, OwnerScope owner, WorkspaceStoredDocument original,
                ICharacterSourceDataResolver resolver, ICharacterFileQueries queries,
                CharacterCreationCompletionApplyRequest request, CharacterCreationCampaignExecutionContext campaign,
                CancellationToken cancellationToken, out CharacterCreationCompletionAuthority? authority,
                out CharacterCreationCompletionFinalizationProjection? projection,
                out CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion? reviewed,
                out CharacterCreationRuleSourceExecutionContext? capturedSources,
                ICharacterCreationRuleSourceRecovery? recovery = null)
            {
                authority = null;
                projection = null;
                reviewed = null;
                capturedSources = null;
                if (Interlocked.CompareExchange(ref reading, 1, 0) != 0)
                { Dispose(); return false; }
                bool accepted = false;
                int attempt = ++reads;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var bound = Volatile.Read(ref binding);
                    if (bound is null || attempt > 2) return false;
                    if (attempt == 1) applyCampaign = campaign;
                    if (!ReferenceEquals(applyCampaign, campaign)
                        || !MatchesCall(bound, admittedStore, owner, original, queries, request)
                        || !MatchesCampaign(campaign, owner, original, request.Proposal, cancellationToken))
                        return false;
                    var command = Freeze(request);
                    var value = bound.Calculation;
                    if (!MatchesCall(bound, admittedStore, owner, original, queries, command)
                        || !WorkspaceAuxiliaryStateIntegrity.IsValidShape(original.Id, original.ContentRevision,
                            original.Document.AuxiliaryState, recovery)
                        || !TryReadProjection(value, command, out var candidate, out var result)
                        || candidate is null || result is null
                        || candidate.RawCharacterXml != original.Document.Content) return false;

                    var admitted = resolver.ForCreationSourceExecution(command.Proposal.RuleSourceExecutionSchema);
                    if (admitted is null) return false;
                    using ICharacterSourceDataResolverOperationScope? scope =
                        (admitted as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
                    ICharacterSourceDataResolver live = scope ?? admitted;
                    if (!MatchesCurrentInputs(value, live, original, command.Proposal, candidate,
                            cancellationToken, out var capture) || capture is null) return false;
                    var sources = new CharacterCreationRuleSourceExecutionContext(capture, queries, owner.Value, original);
                    var rebound = value.Reviewed.RebindForApply(command.Proposal, sources, campaign, cancellationToken);
                    if (rebound is null
                        || !MatchesCurrentInputs(value, live, original, command.Proposal, candidate, cancellationToken)
                        || !MatchesCall(bound, admittedStore, owner, original, queries, request)
                        || !MatchesCampaign(campaign, owner, original, command.Proposal, cancellationToken))
                        return false;
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!MatchesCall(bound, admittedStore, owner, original, queries, request)) return false;
                    authority = candidate;
                    projection = result;
                    reviewed = rebound;
                    capturedSources = sources;
                    accepted = true;
                    return true;
                }
                catch (Exception error) when (IsAdmissionFailure(error)) { return false; }
                finally
                {
                    // The second materialization still needs the successfully
                    // checked binding. TryBuild closes that pass in its finally.
                    if (!accepted) Dispose();
                    Volatile.Write(ref reading, 0);
                }
            }

            private bool MatchesCall(Binding bound, IWorkspaceStore store, OwnerScope owner,
                WorkspaceStoredDocument original, ICharacterFileQueries queries,
                CharacterCreationCompletionApplyRequest request)
            {
                var value = bound.Calculation;
                return ReferenceEquals(Volatile.Read(ref binding), bound)
                    && Environment.CurrentManagedThreadId == bound.Thread
                    && ReferenceEquals(value.Store, store) && ReferenceEquals(value.Queries, queries)
                    && owner == value.Owner.Owner && ValidOwner(bound.Lease, value.Owner)
                    && original.Id == value.WorkspaceId && OriginalDigest(original) == value.OriginalDigest
                    && IsConfirmed(request) && CommandDigest(request) == bound.CommandDigest
                    && CharacterCreationFinalizationDigest.ComputeIdempotencyKeyDigest(request.IdempotencyKey)
                        == bound.IdempotencyDigest
                    && CharacterCreationFinalizationDigest.Compute(request) == bound.RequestDigest
                    && (owner.IsLocalSingleUser
                        ? store is IWorkspaceAuxiliaryStateAtomicCommitCapability
                            { SupportsWorkspaceAuxiliaryStateAtomicCommit: true }
                        : store is IOwnerScopedWorkspaceAuxiliaryStateAtomicCommitCapability
                            { SupportsOwnerScopedWorkspaceAuxiliaryStateAtomicCommit: true });
            }

            private static bool MatchesCampaign(CharacterCreationCampaignExecutionContext campaign, OwnerScope owner,
                WorkspaceStoredDocument original, CharacterCreationCompletionReviewRequest proposal,
                CancellationToken cancellationToken)
                => campaign is { IsCalculationOnly: false, IsCommittedReplay: false,
                        Phase: CharacterCreationCampaignPhase.Apply }
                    && campaign.AuthorizesOriginal(owner.Value, original, proposal.CampaignAuthority,
                        CharacterCreationCampaignPhase.Apply, cancellationToken);

            private static bool TryReadProjection(State value, CharacterCreationCompletionApplyRequest request,
                out CharacterCreationCompletionAuthority? authority,
                out CharacterCreationCompletionFinalizationProjection? projection)
            {
                authority = null;
                projection = null;
                if (!IsConfirmed(request) || request.Binding.WorkspaceId != value.WorkspaceId
                    || value.ConsumerSchema != CharacterCreationCompletionConsumerPolicy.SchemaV5
                    || request.Proposal.CompleteAssessmentSchema != CharacterCreationCompleteAssessment.SchemaV4
                    || request.Proposal.PolicyConsumptionSchema != CharacterCreationPolicyConsumption.SchemaV1
                    || request.Proposal.PolicyRequirement != CharacterCreationPolicyRequirement.Complete
                    || request.Proposal.RuleSourceExecutionSchema is null
                    || !CharacterCreationCompletionReviewRules.HasValidRuleSourceExecution(request.Proposal)
                    || request.Proposal.CampaignAuthority is not { RetainedIdentity: { } identity }
                    || identity.SourceDigest != request.Proposal.RuleSourceCaptureDigest
                    || CharacterCreationFinalizationDigest.Compute(request.Proposal) != value.ProposalDigest
                    || CharacterCreationFinalizationDigest.Compute(request.StartingCash) != value.StartingCashDigest
                    || !value.Reviewed.MatchesRequest(request.Proposal)) return false;

                var candidate = JsonSerializer.Deserialize<CharacterCreationCompletionAuthority>(value.AuthorityJson);
                var result = JsonSerializer.Deserialize<CharacterCreationCompletionFinalizationProjection>(value.ProjectionJson);
                var review = value.Reviewed.ReviewSnapshot;
                if (candidate is null || result is null
                    || candidate.Schema != (result.SkillGroupOrderAuthority is null
                        ? CharacterCreationCompletionAuthority.SchemaV3 : CharacterCreationCompletionAuthority.SchemaV4)
                    || candidate.Inputs is not null || candidate.BootstrapSourceSnapshot is not null
                    || candidate.SelectedReplay?.Schema != CharacterCreationCompletionReplayArchive.SchemaV1
                    || candidate.AuthorityDigest != AuthorityDigest(candidate)
                    || !Same(candidate.Proposal, request.Proposal) || !Same(candidate.StartingCash, request.StartingCash)
                    || result.Schema != (result.SkillGroupOrderAuthority is null
                        ? CharacterCreationCompletionFinalizationSchemas.ProjectionV2
                        : CharacterCreationCompletionFinalizationSchemas.ProjectionV3)
                    || result.Binding != request.Binding || result.ReviewDigest != request.CompletionReviewDigest
                    || result.ProjectionDigest != request.ProjectionDigest
                    || result.ProjectionDigest != CharacterCreationCompletionFinalizationRules.ComputeProjectionDigest(result)
                    || result.InputsSnapshotDigest != request.Proposal.InputsSnapshotDigest
                    || result.BootstrapSourceSnapshotDigest != value.BootstrapDigest
                    || !Same(result.StartingCash.Choice, request.StartingCash)
                    || !Same(candidate.StartingCashSource, result.StartingCash.Source)
                    || review.Schema is not (CharacterCreationCompletionReviewSchemas.ReviewV1
                        or CharacterCreationCompletionReviewSchemas.ReviewV2 or CharacterCreationCompletionReviewSchemas.ReviewV3)
                    || review.Blockers.Count != 0 || !Same(review.Request, request.Proposal)
                    || review.CompleteAssessment is not { Schema: CharacterCreationCompleteAssessment.SchemaV4,
                        SatisfiesComplete: true }
                    || review.InputsSnapshotDigest != request.Proposal.InputsSnapshotDigest
                    || review.ReviewDigest != result.ReviewDigest
                    || review.ReviewDigest != CharacterCreationCompletionReviewRules.ComputeReviewDigest(review))
                    return false;
                authority = candidate;
                projection = result;
                return true;
            }
        }
    }
}
