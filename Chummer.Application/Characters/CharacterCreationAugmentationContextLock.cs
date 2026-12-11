using Chummer.Application.Workspaces;

namespace Chummer.Application.Characters;

internal static class CharacterCreationAugmentationContextLock
{
    // Presence is sufficient for read-only admission, including malformed history.
    // Ledger validation and the durable context binding remain with their existing authorities.
    internal static bool IsLocked(WorkspaceStoredDocument workspace)
        => workspace.Document.AuxiliaryState.CharacterCreationAugmentationDraft is not null
           || workspace.Document.AuxiliaryState.CharacterCreationAugmentationReceipts is { Count: > 0 };
}
