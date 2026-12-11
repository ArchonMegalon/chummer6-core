using Chummer.Application.Workspaces;

namespace Chummer.Application.Characters;

public static partial class CharacterSheetDerivedQuery
{
    private sealed class ComplexFormThreadingCapture
    {
        internal CharacterComplexFormThreadingCatalog? Catalog { get; set; }
    }

    public static CharacterComplexFormThreadingCatalog ParseComplexFormThreading(
        WorkspaceStoredDocument observation, ICharacterSourceDataResolver resolver)
    {
        var capture = new ComplexFormThreadingCapture();
        var sheet = ParseCore2912(observation.Document.Content, resolver, false, out _,
            CharacterCreationPriorityGrantAuthority3563.Capture(observation, resolver),
            observation: observation, threadingCapture: capture);
        return sheet.UnavailableReason is null && capture.Catalog is { } catalog
            ? catalog : new([], [sheet.UnavailableReason ?? "Source-bound threading setup is unavailable."]);
    }
}
