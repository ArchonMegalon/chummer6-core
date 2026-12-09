namespace Chummer.Contracts.Characters;

/// <summary>Source-executed retained implants and Essence on this exact candidate.
/// This is neither an augmentation recommendation nor admission of a new purchase.</summary>
public sealed record CharacterCreationAugmentationEvaluation(
    string Schema, string InputsSnapshotDigest, string RequestDigest,
    string RawCharacterXmlDigest, string SourceCaptureDigest, string CompilationDigest,
    string OriginalInventoryDigest, string EvaluatedInventoryDigest,
    string EssenceSourceDigest, string EssenceExecutionDigest,
    int RetainedCount, decimal Essence, decimal RemainingNuyen,
    IReadOnlyList<string> Blockers)
{
    public const string SchemaV1 = "chummer.creation-augmentation-evaluation.v1";
    public const string Unavailable = "creation-augmentation-completion-evaluation-unavailable";
    public bool IsPreserved => Blockers.Count == 0 && OriginalInventoryDigest == EvaluatedInventoryDigest;
}
