using System.Xml.Linq;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceInputSnapshot
    {
        // A selected custom directory usually changes very few gear rows. Prove
        // that this row is unchanged before copying an entire catalog to amend it.
        // Matching runs against the complete private tree, so arbitrary XPath can
        // still see parents and siblings. Any match or inexact input falls back to
        // the original merger, with its complete mutable document and input order.
        public bool TryGetUnchangedGearTarget(string key, IReadOnlyList<string> containers,
            string entryName, TargetLocator locator, IEnumerable<(string Path, string Prefix)> files,
            bool currentSemantics, bool inspectIdentity, out XElement? target, out bool ambiguous)
        {
            lock (_sync)
            {
                target = null;
                ambiguous = false;
                if (!_effectiveDocuments.TryGetValue(key, out var document)
                    || document.Root is not { } root) return false;
                CatalogTargetLookup lookup = TargetLookup(root, containers, entryName);
                XElement? selected = lookup.Find(locator);
                // Missing rows can be created by custom_/addifnotfound. Leave
                // their ordered behavior entirely with the original resolver.
                if (selected is null) return false;
                bool duplicate = inspectIdentity && lookup.Count(locator) > 1;
                try
                {
                    foreach (var file in files)
                    {
                        if (!TryLoadXmlSnapshot(System.IO.Path.GetFullPath(file.Path), out var custom)
                            || custom?.Root is not { } customRoot) return false;
                        if (inspectIdentity && TargetLookup(customRoot, containers, entryName).Count(locator) > 1)
                            duplicate = true;
                        // custom_ only inserts a missing target. Here it exists
                        // and no earlier file has changed or removed it.
                        if (file.Prefix == "custom_") continue;
                        if (file.Prefix is not ("override_" or "amend_")) return false;
                        foreach (var entry in containers.SelectMany(container =>
                                     customRoot.Element(container)?.Elements(entryName) ?? []))
                        {
                            if (AmendmentMatchesTarget(entry, selected, locator, out bool exact, currentSemantics)
                                || !exact) return false;
                        }
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return false;
                }
                // No mutation is possible. Only this detached copy may escape;
                // the cached tree and every custom input remain private/immutable.
                target = CopySourceRowWithAncestorScope(selected);
                ambiguous = duplicate;
                _cacheHits++;
                return true;
            }
        }
    }

    private static IEnumerable<(string Path, string Prefix)> EnumerateTargetCustomFiles(
        IReadOnlyList<CustomDirectory> directories, string fileName)
    {
        foreach (var directory in directories)
        {
            var files = EnumerateSourceFiles(directory.Path, $"*_{fileName}", SearchOption.AllDirectories)
                .Where(path => Path.GetFileName(path).StartsWith("override_", StringComparison.OrdinalIgnoreCase)
                    || Path.GetFileName(path).StartsWith("custom_", StringComparison.OrdinalIgnoreCase)
                    || Path.GetFileName(path).StartsWith("amend_", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                .ThenBy(path => path, StringComparer.Ordinal).ToArray();
            foreach (string prefix in new[] { "override_", "custom_", "amend_" })
                foreach (string path in files.Where(path =>
                             Path.GetFileName(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    yield return (path, prefix);
        }
    }
}
