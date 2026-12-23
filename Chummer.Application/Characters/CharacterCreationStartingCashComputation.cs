using System.Text.Json;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>
/// Single-use, in-process starting-cash calculation for one service, owner and
/// selection. Contains no owner lease or live campaign authority. No public
/// constructor or data accessor can restore it from serialized review evidence.
/// </summary>
public sealed class CharacterCreationStartingCashComputation
{
    private readonly object service;
    private Calculation? calculation;

    internal CharacterCreationStartingCashComputation(object service, Calculation calculation)
    { this.service = service; this.calculation = calculation; }

    internal Calculation? Take(object expectedService, OwnerContextStamp owner, CharacterWorkspaceId workspace)
    {
        // Consume even a mismatched or subsequently cancelled attempt.
        var value = Interlocked.Exchange(ref calculation, null);
        return ReferenceEquals(service, expectedService) && value?.Owner == owner && value.WorkspaceId == workspace
            ? value : null;
    }

    public override string ToString() => nameof(CharacterCreationStartingCashComputation);

    internal sealed record Calculation(
        OwnerContextStamp Owner, CharacterWorkspaceId WorkspaceId, string OriginalDigest,
        string RequestJson, string RequestDigest, string InputsDigest,
        string BootstrapDigest, string PrivateInputsDigest, Guid? StartingLifestyleSourceId,
        string StartingCashJson, string StartingCashDigest,
        CharacterCreationSelectedCompletionEvaluator.ReviewedCompletion Reviewed)
    {
        internal bool MatchesOriginal(WorkspaceStoredDocument original)
            => original.Id == WorkspaceId && ComputeOriginalDigest(original) == OriginalDigest;

        internal CharacterCreationCompletionReviewRequest ReadRequest()
            => JsonSerializer.Deserialize<CharacterCreationCompletionReviewRequest>(RequestJson)
                ?? throw new InvalidDataException("Starting-cash request could not be detached.");

        internal CharacterCreationStartingNuyenSource ReadStartingCash()
            => JsonSerializer.Deserialize<CharacterCreationStartingNuyenSource>(StartingCashJson)
                ?? throw new InvalidDataException("Starting-cash source could not be detached.");

        internal bool MatchesRequest(CharacterCreationCompletionReviewRequest request)
            => request.InputsSnapshotDigest == InputsDigest
                && CharacterCreationFinalizationDigest.Compute(request) == RequestDigest
                && Reviewed.MatchesRequest(request);

        // Include exact XML, auxiliary state, revisions, envelope and store-local
        // history. The store's object-bound validation proof is not portable data.
        internal static string ComputeOriginalDigest(WorkspaceStoredDocument original)
            => CharacterCreationFinalizationDigest.Compute(new
            {
                Original = original, original.CompletionReplaySkillOrigins, original.ObserveInitialCompletionSkillGrants
            });
    }
}
