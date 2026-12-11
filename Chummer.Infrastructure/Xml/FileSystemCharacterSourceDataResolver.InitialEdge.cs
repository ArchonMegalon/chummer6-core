using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    // Display-only native read. No portable archive, domain execution report or
    // mutation authority is issued. Retained environments use ordinary Play.
    internal CharacterInitialEdgeState? ReadInitialEdgeSource(WorkspaceStoredDocument saved)
    {
        if (_retainedInputs is not null) return null;
        using var reads = CreateValidatedReadScope();
        CharacterInitialEdgeState? result;
        using (var operation = new SynchronousOperationScope(reads))
        {
            if (operation.TryCreateContext(saved.Document.Content, captureBounded: true) is not SourceDataContext context
                || !context.ValidateInitialEdgeSources()) return null;
            reads.ValidateOperationBoundary([context]);
            result = CharacterSheetDerivedQuery.ParseInitialEdge(saved, operation);
            reads.ValidateOperationBoundary([context]);
        } // Fresh catalog, membership and byte observations at the ordinary exit fence.
        return result;
    }

    private sealed partial class SourceDataContext
    {
        internal bool ValidateInitialEdgeSources()
        {
            using var entered = _sourceInputs.Enter();
            // Validate every selected XML, including domains Edge does not consume.
            // Membership, bytes and XML parsing use the ordinary bounded source scope.
            var directories = new[] { _catalog.BaseDataPath }
                .Concat(_catalog.Overlays.Where(pack => pack.Enabled).Select(pack => pack.DataPath))
                .Concat(_customDirectories.Select(directory => directory.Path))
                .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.Ordinal);
            foreach (string directory in directories)
            foreach (string path in EnumerateSourceFiles(directory, "*.xml", SearchOption.AllDirectories))
                if (!TryLoadXml(path, out var document) || document?.Root is null) return false;
            // Existing complete sourcebook inventory checks source-bearing shapes,
            // identities, filters and availability without building every catalog's
            // derived rules graph or creating a portable export.
            _ = ReadSourcebookInventory800();
            return !_sourceInputs.HasSourceDrift && _sourceInputs.TryAdmitReuse(_catalog);
        }
    }
}
