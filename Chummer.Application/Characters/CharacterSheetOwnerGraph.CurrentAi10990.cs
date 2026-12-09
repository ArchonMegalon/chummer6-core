namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    // Only the fully reconciled graph is exposed to the bounded V11 consumer.
    internal IReadOnlyList<(string Kind, Guid SourceId, string SourceXml)> AiSelectedSources10990()
        => owners.Select(o => (o.Kind, o.SourceId,
            o.Source.ToString(System.Xml.Linq.SaveOptions.DisableFormatting))).ToArray();
}
