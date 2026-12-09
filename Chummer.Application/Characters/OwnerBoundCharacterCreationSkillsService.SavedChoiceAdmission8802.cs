using Chummer.Application.Owners;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public sealed partial class OwnerBoundCharacterCreationSkillsService
{
    // Called only after Core loads the original observation. The callback uses a
    // NEW owner lease and source operation on every consumption; it retains no
    // disposed view, source scope or inferred authority from the portable DTO.
    internal CharacterCreationSkillsCompletionInputs AttachSavedChoiceAdmission(
        OwnerContextStamp expectedOwner, CharacterCreationSkillsCompletionInputs inputs,
        Func<CancellationToken, CharacterCreationFoundationResult<CharacterCreationSkillsCompletionInputs>>? reload = null)
    {
        if (inputs.CompositeBaseline is not null || inputs.SavedSkillsState is null
            || inputs.AdmittedChoiceOrigins is null) return inputs;
        string originalDigest = inputs.SnapshotDigest;
        var request = new CharacterCreationSkillsLoadRequest(inputs.Binding.WorkspaceId)
        { IncludeKarmaPurchasePolicy = inputs.KarmaPurchasePolicy is not null };
        return inputs with { SavedChoiceAdmission = new(expectedOwner.Owner.Value,
            expectedOwner.AuthorityInstanceId, expectedOwner.TransitionRevision, (observed, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (observed.CompositeBaseline is not null
                || observed.SavedSkillsState is null || observed.SnapshotDigest != originalDigest
                || !CharacterCreationSkillsDigest.EqualsFixedTime(observed.SnapshotDigest,
                    CharacterCreationSkillsDigest.Compute(observed with { SnapshotDigest = string.Empty })))
                return null;
            // Load replays Core's bootstrap/source/receipt binding, including
            // explicit tombstones and the local-history/import boundary (8770/8785).
            // Its newly issued callback is never invoked here: no recursive read.
            CharacterCreationFoundationResult<CharacterCreationSkillsCompletionInputs> current;
            // Completion readers must repeat their own read recipe: an effective-
            // policy continuation has different write-capability fields/digests
            // from standalone Skills. Never normalize those fields for equality.
            try { current = reload is null ? LoadCompletionInputs(expectedOwner, request) : reload(cancellationToken); }
            catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException or OverflowException)
            { return null; }
            cancellationToken.ThrowIfCancellationRequested();
            if (current.Outcome != CharacterCreationFoundationOutcomes.Success
                || current.Value is not { CompositeBaseline: null, SavedSkillsState: not null,
                    AdmittedChoiceOrigins: { } origins } fresh
                || fresh.SnapshotDigest != originalDigest
                || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(fresh, observed))
                return null;
            return Array.AsReadOnly(origins.ToArray());
        }) };
    }
}
