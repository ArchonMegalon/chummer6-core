using System.Text.Json;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public static partial class CharacterCreationCompletionTransaction
{
    // Call with the underlying store and an authenticated owner lease, before
    // loading completion inputs. The result is private calculation, not Review
    // publication or an Apply capability. Noncampaign callers keep TryAdmit.
    internal static bool TryCalculateReview(
        IWorkspaceStore store, IOwnerContextLease lease, OwnerContextStamp expectedOwner,
        CharacterWorkspaceId workspaceId, ICharacterSourceDataResolver resolver, ICharacterFileQueries queries,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationStartingCashChoice startingCash,
        CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken,
        out ReviewCalculation? calculation, out IReadOnlyList<string> blockers,
        ICharacterCreationRuleSourceRecovery? recovery = null)
        => ReviewCalculation.TryCalculate(store, lease, expectedOwner, workspaceId, resolver, queries,
            proposal, startingCash, campaign, cancellationToken, out calculation, out blockers, recovery);

    // The service must reacquire its owner lease and supply a fresh live Review
    // campaign context. Every attempt consumes the opaque result, even on failure.
    internal static bool TryPublishReview(
        IWorkspaceStore store, IOwnerContextLease lease, OwnerContextStamp expectedOwner,
        CharacterWorkspaceId workspaceId, ICharacterSourceDataResolver resolver, ICharacterFileQueries queries,
        CharacterCreationCompletionReviewRequest proposal, CharacterCreationStartingCashChoice startingCash,
        ReviewCalculation calculation, CharacterCreationCampaignExecutionContext campaign,
        CancellationToken cancellationToken, out CharacterCreationCompletionAuthority? authority,
        out CharacterCreationCompletionFinalizationProjection? projection, out IReadOnlyList<string> blockers,
        Action<ReviewCalculation>? verifiedCalculation = null)
        => calculation.TryPublish(store, lease, expectedOwner, workspaceId, resolver, queries,
            proposal, startingCash, campaign, cancellationToken, out authority, out projection, out blockers,
            verifiedCalculation);

    /// <summary>
    /// Single-use, detached calculation. No public constructor, data accessor,
    /// serialization route, owner lease, source scope or campaign grant. Only a
    /// successful full calculation can construct it; DTOs cannot restore it.
    /// </summary>
    internal sealed partial class ReviewCalculation
    {
        private sealed record State(
            IWorkspaceStore Store, ICharacterFileQueries Queries, OwnerContextStamp Owner,
            CharacterWorkspaceId WorkspaceId, string OriginalDigest, string ProposalDigest,
            string StartingCashDigest, string BootstrapDigest, string PrivateInputsDigest,
            Guid? StartingLifestyleSourceId, string? ConsumerSchema, string AuthorityJson, string ProjectionJson,
            CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion Reviewed, bool ArchiveVerified);

        private State? state;
        private ReviewCalculation(State state) => this.state = state;
        public override string ToString() => nameof(ReviewCalculation);

        internal static bool TryCalculate(
            IWorkspaceStore store, IOwnerContextLease lease, OwnerContextStamp expectedOwner,
            CharacterWorkspaceId workspaceId, ICharacterSourceDataResolver resolver, ICharacterFileQueries queries,
            CharacterCreationCompletionReviewRequest proposal, CharacterCreationStartingCashChoice startingCash,
            CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken,
            out ReviewCalculation? calculation, out IReadOnlyList<string> blockers,
            ICharacterCreationRuleSourceRecovery? recovery)
        {
            calculation = null;
            blockers = [CharacterCreationCompletionReviewSchemas.SnapshotConflict];
            cancellationToken.ThrowIfCancellationRequested();
            using var validation = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
            try
            {
                if (!ValidOwner(lease, expectedOwner)
                    || store is OwnerBoundCreationWorkspaceStore or WorkspaceContinuationReadView) return false;
                proposal = Detach(proposal);
                startingCash = Detach(startingCash);
                if (proposal.Selections is null)
                { blockers = [CharacterCreationCompletionReviewSchemas.RequestInvalid]; return false; }
                var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, workspaceId,
                    reuseReadObservation: true);
                if (!view.SupportsWorkspaceAuxiliaryStateAtomicCommit)
                { blockers = [CharacterCreationAttributesBlockers.PersistenceAuthorityRequired]; return false; }
                var read = view.Get(workspaceId);
                if (!read.Success || read.Value is not { } original)
                { blockers = [CharacterCreationFinalizationBlockers.WorkspaceUnavailable]; return false; }

                // Capture immediately against the authenticated store original.
                // None of the expensive source/domain service reads precede this.
                var calculationCampaign = campaign?.CaptureReviewCalculation(expectedOwner.Owner.Value,
                    original, proposal.CampaignAuthority, cancellationToken);
                if (calculationCampaign is null || proposal.RuleSourceExecutionSchema is null
                    || proposal.CampaignAuthority?.RetainedIdentity.SourceDigest != proposal.RuleSourceCaptureDigest)
                { blockers = [CharacterCreationCampaignExecutionContext.Blocker]; return false; }

                string originalDigest = OriginalDigest(original);
                CharacterCreationCompletionFinalizationProjector.EvaluatedProjection? prepared = null;
                string? privateInputsDigest = null;
                CharacterCreationRuleSourceExecutionContext? archiveSources = null;
                if (!TryAdmitCurrent8568(view, expectedOwner.Owner, original, resolver, queries,
                        proposal, startingCash, cancellationToken, out var authority, out var projection,
                        out blockers, out var reviewed, capturedRuleSources: sources => archiveSources = sources,
                        recovery: recovery, campaign: calculationCampaign,
                        calculationOnly: true, capturedCalculation: (captured, digest) =>
                        { prepared = captured; privateInputsDigest = digest; })) return false;
                if (authority is null || projection is null || reviewed is null || prepared is null
                    || privateInputsDigest is null || !reviewed.MatchesRequest(proposal)
                    || OriginalDigest(original) != originalDigest || !ValidOwner(lease, expectedOwner)
                    || !view.SupportsWorkspaceAuxiliaryStateAtomicCommit)
                { blockers = [CharacterCreationCompletionReviewSchemas.SnapshotConflict]; return false; }

                // Exercise private historical replay while the calculation is detached
                // from the live grant. Only an exact replay can supply the projection
                // later. Live admission and receipt generation still happen in Apply.
                bool verifyArchive = prepared.Inputs.EffectivePolicy?.Consumers?.Schema
                        == CharacterCreationCompletionConsumerPolicy.SchemaV5
                    && proposal.PolicyRequirement == CharacterCreationPolicyRequirement.Complete
                    && proposal.CompleteAssessmentSchema == CharacterCreationCompleteAssessment.SchemaV4
                    && proposal.RuleSourceExecutionSchema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4;
                if (verifyArchive && (archiveSources is null
                    || !TryProveArchiveReplay(original, authority, projection, archiveSources,
                        calculationCampaign, cancellationToken, recovery)
                    || OriginalDigest(original) != originalDigest || !ValidOwner(lease, expectedOwner)))
                { blockers = [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid]; return false; }

                // No resolver or calculation campaign crosses this boundary.
                // Keep the full replay result private until fresh publication.
                var value = new State(store, queries, expectedOwner, workspaceId, originalDigest,
                    CharacterCreationFinalizationDigest.Compute(proposal),
                    CharacterCreationFinalizationDigest.Compute(startingCash), prepared.Bootstrap.SnapshotDigest,
                    privateInputsDigest, prepared.StartingLifestyleSourceId, prepared.Inputs.EffectivePolicy?.Consumers?.Schema,
                    JsonSerializer.Serialize(authority), JsonSerializer.Serialize(projection),
                    reviewed.DetachForContinuation(), verifyArchive);
                cancellationToken.ThrowIfCancellationRequested();
                calculation = new(value);
                blockers = [];
                return true;
            }
            catch (Exception error) when (IsAdmissionFailure(error))
            { blockers = [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid]; return false; }
        }

        internal bool TryPublish(
            IWorkspaceStore store, IOwnerContextLease lease, OwnerContextStamp expectedOwner,
            CharacterWorkspaceId workspaceId, ICharacterSourceDataResolver resolver, ICharacterFileQueries queries,
            CharacterCreationCompletionReviewRequest proposal, CharacterCreationStartingCashChoice startingCash,
            CharacterCreationCampaignExecutionContext campaign, CancellationToken cancellationToken,
            out CharacterCreationCompletionAuthority? authority,
            out CharacterCreationCompletionFinalizationProjection? projection, out IReadOnlyList<string> blockers,
            Action<ReviewCalculation>? verifiedCalculation = null)
        {
            var value = Interlocked.Exchange(ref state, null);
            authority = null;
            projection = null;
            blockers = [CharacterCreationCompletionReviewSchemas.SnapshotConflict];
            cancellationToken.ThrowIfCancellationRequested();
            using var validation = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
            try
            {
                if (value is null || !ReferenceEquals(value.Store, store) || !ReferenceEquals(value.Queries, queries)
                    || value.Owner != expectedOwner || value.WorkspaceId != workspaceId
                    || !ValidOwner(lease, expectedOwner)
                    || store is OwnerBoundCreationWorkspaceStore or WorkspaceContinuationReadView) return false;
                proposal = Detach(proposal);
                startingCash = Detach(startingCash);
                if (CharacterCreationFinalizationDigest.Compute(proposal) != value.ProposalDigest
                    || CharacterCreationFinalizationDigest.Compute(startingCash) != value.StartingCashDigest
                    || !value.Reviewed.MatchesRequest(proposal)) return false;
                if (campaign is null || campaign.IsCalculationOnly || campaign.IsCommittedReplay
                    || campaign.Phase != CharacterCreationCampaignPhase.Review)
                { blockers = [CharacterCreationCampaignExecutionContext.Blocker]; return false; }

                // Never reuse the calculation's cached owner-bound view. This Get
                // independently observes the real store and its validated history.
                var view = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, workspaceId,
                    reuseReadObservation: true);
                if (!view.SupportsWorkspaceAuxiliaryStateAtomicCommit)
                { blockers = [CharacterCreationAttributesBlockers.PersistenceAuthorityRequired]; return false; }
                var read = view.Get(workspaceId);
                if (!read.Success || read.Value is not { } original || OriginalDigest(original) != value.OriginalDigest)
                    return false;
                if (!campaign.AuthorizesOriginal(expectedOwner.Owner.Value, original, proposal.CampaignAuthority,
                        CharacterCreationCampaignPhase.Review, cancellationToken))
                { blockers = [CharacterCreationCampaignExecutionContext.Blocker]; return false; }

                var admitted = resolver.ForCreationSourceExecution(proposal.RuleSourceExecutionSchema);
                if (admitted is null) return false;
                using ICharacterSourceDataResolverOperationScope? scope =
                    (admitted as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
                ICharacterSourceDataResolver live = scope ?? admitted;
                var candidate = JsonSerializer.Deserialize<CharacterCreationCompletionAuthority>(value.AuthorityJson);
                var result = JsonSerializer.Deserialize<CharacterCreationCompletionFinalizationProjection>(value.ProjectionJson);
                if (candidate is null || result is null || candidate.AuthorityDigest != AuthorityDigest(candidate)
                    || candidate.RawCharacterXml != original.Document.Content || !Same(candidate.Proposal, proposal)
                    || result.InputsSnapshotDigest != proposal.InputsSnapshotDigest
                    || result.BootstrapSourceSnapshotDigest != value.BootstrapDigest
                    || result.ProjectionDigest != CharacterCreationCompletionFinalizationRules.ComputeProjectionDigest(result)
                    || !Same(candidate.StartingCash, startingCash)
                    || !Same(result.StartingCash.Choice, startingCash)
                    || !Same(candidate.StartingCashSource, result.StartingCash.Source)
                    || !MatchesCurrentInputs(value, live, original, proposal, candidate, cancellationToken)) return false;
                if (!value.Reviewed.MatchesCurrentCampaign(campaign, cancellationToken))
                { blockers = [CharacterCreationCampaignExecutionContext.Blocker]; return false; }

                // Recheck the exact workspace after source admission, then source
                // bytes/cash after that store read. No full graph or selected replay
                // is repeated: those exact private inputs already passed both.
                var finalView = new OwnerBoundCreationWorkspaceStore(store, lease, expectedOwner, workspaceId,
                    reuseReadObservation: true);
                if (!finalView.SupportsWorkspaceAuxiliaryStateAtomicCommit)
                { blockers = [CharacterCreationAttributesBlockers.PersistenceAuthorityRequired]; return false; }
                var final = finalView.Get(workspaceId);
                if (!final.Success || final.Value is not { } publicationOriginal
                    || OriginalDigest(publicationOriginal) != value.OriginalDigest
                    || !MatchesCurrentInputs(value, live, publicationOriginal, proposal, candidate, cancellationToken))
                    return false;
                cancellationToken.ThrowIfCancellationRequested();
                if (!ValidOwner(lease, expectedOwner) || !finalView.SupportsWorkspaceAuxiliaryStateAtomicCommit)
                    return false;
                if (!campaign.AuthorizesOriginal(expectedOwner.Owner.Value, publicationOriginal,
                        proposal.CampaignAuthority, CharacterCreationCampaignPhase.Review, cancellationToken))
                { blockers = [CharacterCreationCampaignExecutionContext.Blocker]; return false; }
                authority = candidate;
                projection = result;
                blockers = [];
                // Only successful live publication can retain a fresh opaque
                // calculation for the service's later explicit Complete Apply.
                // The public review/projection cannot reconstruct this value.
                if (value.ConsumerSchema == CharacterCreationCompletionConsumerPolicy.SchemaV5
                    && proposal.PolicyRequirement == CharacterCreationPolicyRequirement.Complete
                    && proposal.CompleteAssessmentSchema == CharacterCreationCompleteAssessment.SchemaV4)
                    verifiedCalculation?.Invoke(new ReviewCalculation(value));
                return true;
            }
            catch (Exception error) when (IsAdmissionFailure(error))
            { blockers = [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid]; return false; }
        }

        private static bool MatchesCurrentInputs(State value, ICharacterSourceDataResolver resolver,
            WorkspaceStoredDocument original, CharacterCreationCompletionReviewRequest proposal,
            CharacterCreationCompletionAuthority authority, CancellationToken cancellationToken)
            => MatchesCurrentInputs(value, resolver, original, proposal, authority, cancellationToken, out _);

        private static bool MatchesCurrentInputs(State value, ICharacterSourceDataResolver resolver,
            WorkspaceStoredDocument original, CharacterCreationCompletionReviewRequest proposal,
            CharacterCreationCompletionAuthority authority, CancellationToken cancellationToken,
            out CharacterCreationRuleSourceCapture? sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sources = CharacterCreationCompletionDraftReviewer.CaptureCurrentSources(
                resolver, original.Document.Content, proposal);
            // Coalesce only this pass's bootstrap/cash reads after the live capture.
            // The nested scope freshly admits the context and validates it on exit.
            using ICharacterSourceDataResolverOperationScope? reads =
                (resolver as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
            var context = (reads ?? resolver).TryCreateContext(original.Document.Content);
            return sources is not null && sources.IntegrityDigest == proposal.RuleSourceCaptureDigest
                && sources.ComputePrivateInputsDigest() == value.PrivateInputsDigest
                && context is not null && CharacterCreationCompletionBootstrapSnapshot.TryCapture(
                    context, original.Document.Content, out var bootstrap)
                && bootstrap.SnapshotDigest == value.BootstrapDigest
                && TryResolveStartingCash(context, value.StartingLifestyleSourceId, out var cash)
                && Same(cash, authority.StartingCashSource);
        }

        private static bool ValidOwner(IOwnerContextLease lease, OwnerContextStamp owner)
            => owner.IsValid && !(owner.Owner.UsesLocalSingleUserValue && !owner.Owner.IsLocalSingleUser)
                && lease.Stamp == owner;

        // Include envelope, exact XML/auxiliary bytes and store-local history, not
        // just the portable binding. Ignore only the object-bound validation proof.
        private static string OriginalDigest(WorkspaceStoredDocument original)
            => CharacterCreationFinalizationDigest.Compute(new
            {
                Original = original, original.CompletionReplaySkillOrigins, original.ObserveInitialCompletionSkillGrants
            });

        private static T Detach<T>(T value) where T : class
            => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))
                ?? throw new InvalidDataException("Completion calculation input could not be detached.");
    }
}
