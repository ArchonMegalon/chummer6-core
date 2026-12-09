namespace Chummer.Contracts.Characters;

/// <summary>Mutation admission is separate from validation of retained creation drafts.</summary>
public static class CharacterCreationDraftEditBlockers
{
    public const string AugmentationContextLocked = "creation-augmentation-context-locked";
}
