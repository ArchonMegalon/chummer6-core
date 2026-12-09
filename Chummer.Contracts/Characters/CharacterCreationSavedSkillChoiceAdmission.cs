namespace Chummer.Contracts.Characters;

/// <summary>Read-only, process-local proof reader issued by Core. Neither a
/// serialized origin list nor a digest can construct one. It grants no write
/// authority, replacement permission or exemption from ordinary skill rules.</summary>
public sealed class CharacterCreationSavedSkillChoiceAdmission
{
    private readonly string ownerId;
    private readonly string authorityInstanceId;
    private readonly long transitionRevision;
    private readonly Func<CharacterCreationSkillsCompletionInputs, CancellationToken,
        IReadOnlyList<CharacterCreationSkillChoiceOrigin>?> read;

    // Chummer.Application is an existing friend of Contracts. Keep issuance
    // closed to Core, including when an origin DTO has internally valid hashes.
    internal CharacterCreationSavedSkillChoiceAdmission(
        string ownerId, string authorityInstanceId, long transitionRevision,
        Func<CharacterCreationSkillsCompletionInputs, CancellationToken,
            IReadOnlyList<CharacterCreationSkillChoiceOrigin>?> read)
    {
        this.ownerId = ownerId;
        this.authorityInstanceId = authorityInstanceId;
        this.transitionRevision = transitionRevision;
        this.read = read;
    }

    public IReadOnlyList<CharacterCreationSkillChoiceOrigin>? ReadAdmittedOrigins(
        string ownerId, string authorityInstanceId, long transitionRevision,
        CharacterCreationSkillsCompletionInputs inputs,
        CancellationToken cancellationToken = default)
        => ownerId == this.ownerId && authorityInstanceId == this.authorityInstanceId
            && transitionRevision == this.transitionRevision ? read(inputs, cancellationToken) : null;

    public override string ToString() => nameof(CharacterCreationSavedSkillChoiceAdmission);
}
