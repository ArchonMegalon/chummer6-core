using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext : ICharacterComplexFormThreadingSourceContext
    {
        public bool TryResolveDefaultThreadingStream(out string sourceXml, out string sourceDigest)
        {
            using IDisposable scope = _sourceInputs.Enter();
            sourceXml = sourceDigest = "";
            const string id = "7a3ecfbe-616e-425d-b204-329de37ffdbb";
            if (_sourceInputs.HasSourceDrift
                || !TryResolveTarget("streams.xml", ["traditions"], "tradition", id, "", out var row, out bool ambiguous, inspectIdentity: true)
                || ambiguous || row is null || row.Element("id")?.Value != id || row.Element("name")?.Value != "Default"
                || row.HasAttributes || row.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
                || row.Elements().Any(e => e.Name.NamespaceName.Length != 0
                    || e.Name.LocalName is not ("id" or "name" or "drain" or "spirits" or "source" or "page" or "altpage" or "translate"))
                || row.Element("source") is { } book && !_enabledSourcebooks.Contains(book.Value)
                || !TryComputeEffectiveInputDigest(_catalog, "streams.xml", out var catalog)
                || !TryComputeSelectedCustomDataInputsDigestFor(_customDirectories, "streams.xml", out var custom)
                || _sourceInputs.HasSourceDrift) return false;
            sourceXml = row.ToString(SaveOptions.DisableFormatting);
            sourceDigest = CharacterCreationFinalizationDigest.Compute(string.Join('\0',
                "chummer.core.sr5-threading-default-stream/v1", catalog, custom, _rawProfileInputsDigest, sourceXml));
            return true;
        }
    }
}
