using System.Xml.Linq;
using Chummer.Application.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext
    {
        // Character.Create resolves racial powers before book filtering, in the
        // effective XML's document order. Generic named lookup deliberately remains
        // unchanged. This ordered reader is used only by the Centaur source seam.
        private bool TryResolveCentaurPowers10686(XElement metatype,
            out IReadOnlyList<CharacterCreationCentaurPowerSource10686> powers, int expectedCount = 2)
        {
            powers = [];
            if (_sourceInputs.HasSourceDrift
                || !TryLoadCurrentCatalogBaseDocument("critterpowers.xml", out var document)
                || document?.Root is not { } root || root.Name != "chummer"
                || !root.Attributes().All(CurrentStockXmlMetadata.IsSupported)
                || root.Elements("powers").ToArray() is not [var container]
                || container.HasAttributes || container.Elements().Any(e => e.Name != "power")) return false;
            var ordered = container.Elements().Select(e => new XElement(e)).ToList();
            bool Identity(XElement row, out Guid id)
            {
                id = Guid.Empty;
                return row.Elements("id").ToArray() is [var field] && !field.HasAttributes && !field.HasElements
                    && Guid.TryParse(field.Value, out id) && id != Guid.Empty;
            }
            if (ordered.Any(e => !Identity(e, out _))
                || ordered.Select(e => Guid.Parse(e.Element("id")!.Value)).Distinct().Count() != ordered.Count) return false;

            // Match the current Core directory/phase/file order. Legacy override
            // replaces in place, custom appends absent IDs, REMOVE removes in place.
            // Reuse Core's actual amendment engine; refuse ambiguous name locators
            // and unsupported whole-container/reordering operations.
            foreach (var directory in _customDirectories)
            {
                var paths = EnumerateSourceFiles(directory.Path, "*_critterpowers.xml", SearchOption.AllDirectories)
                    .Where(path => IsLegacyCustomDataInputFor(path, "critterpowers.xml"))
                    .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                    .ThenBy(path => path, StringComparer.Ordinal).ToArray();
                foreach (string phase in new[] { "override_", "custom_", "amend_" })
                foreach (string path in paths.Where(p => Path.GetFileName(p).StartsWith(phase, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!TryLoadXml(path, out var fragment) || fragment?.Root is not { } custom
                        || !AdmitCurrentFragment(custom, phase, [("powers", "power")], spriteCatalog5751: false)) return false;
                    // Legacy custom merge can append duplicate new IDs within one
                    // fragment. The single-target reader cannot prove that order.
                    if (phase == "custom_" && custom.Elements("powers").Elements("power")
                        .GroupBy(e => Identity(e, out var key) ? key.ToString("D") : "name:" + e.Element("name")?.Value)
                        .Any(group => group.Count() != 1)) return false;
                    foreach (var operation in custom.Elements("powers").Elements("power"))
                    {
                        Guid id;
                        if (!Identity(operation, out id))
                        {
                            // A unique name-only replacement/removal can be proven;
                            // a colliding name must never choose an arbitrary row.
                            if (operation.Element("id") is not null) return false;
                            var named = ordered.Where(e => e.Element("name")?.Value == operation.Element("name")?.Value).ToArray();
                            if (named is not [var unique] || !Identity(unique, out id)) return false;
                        }
                        int position = ordered.FindIndex(e => Guid.Parse(e.Element("id")!.Value) == id);
                        XElement? target = position < 0 ? null : new XElement(ordered[position]);
                        var locator = TargetLocator.Create(id.ToString("D"), operation.Element("name")?.Value ?? "");
                        if (!TryApplyCustomFile(new XElement("chummer", new XElement("powers", new XElement(operation))),
                                phase, ["powers"], "power", locator, ref target, currentSemantics: _sourceInputs.Accounting?.CurrentSourceSemantics == true)
                            || target is not null && (!Identity(target, out var finalId) || finalId != id)) return false;
                        if (target is null) { if (position >= 0) ordered.RemoveAt(position); }
                        else if (position >= 0) ordered[position] = target;
                        else ordered.Add(target);
                    }
                }
            }
            // Independent reconciliation with the ordinary Core reader prevents
            // this order restoration from admitting different effective contents.
            bool inventory = _readingSourcebooks800;
            try
            {
                _readingSourcebooks800 = true;
                if (!TryEnumerateTargets("critterpowers.xml", ["powers"], "power", out var actual)
                    || !ordered.Select(e => e.ToString(SaveOptions.DisableFormatting)).Order(StringComparer.Ordinal)
                        .SequenceEqual(actual.Select(e => e.ToString(SaveOptions.DisableFormatting)).Order(StringComparer.Ordinal))) return false;
            }
            finally { _readingSourcebooks800 = inventory; }

            if (metatype.Elements("powers").ToArray() is not [var declarations] || declarations.HasAttributes) return false;
            var result = new List<CharacterCreationCentaurPowerSource10686>();
            foreach (var declaration in declarations.Elements())
            {
                if (declaration.Name != "power" || declaration.HasElements
                    || declaration.Attributes().Any(a => a.Name != "select")) return false;
                bool byId = Guid.TryParse(declaration.Value, out var requested);
                var candidates = ordered.Where(e => byId ? Guid.Parse(e.Element("id")!.Value) == requested
                    : e.Element("name")?.Value == declaration.Value).ToArray();
                if (candidates.Length == 0 || !Identity(candidates[0], out var first)
                    // Do not skip a disabled first candidate to find an enabled one.
                    || !TryResolveSheetOwnerSource("CritterPower", first, out var receipt) || receipt is null
                    || candidates[0].ToString(SaveOptions.DisableFormatting) != receipt.SourceXml) return false;
                result.Add(new(declaration.ToString(SaveOptions.DisableFormatting), receipt,
                    Array.AsReadOnly(candidates.Select(e => Guid.Parse(e.Element("id")!.Value)).ToArray())));
            }
            if (_sourceInputs.HasSourceDrift || result.Count != expectedCount || result.Select(p => p.Source.SourceId).Distinct().Count() != expectedCount) return false;
            powers = result.AsReadOnly();
            return true;
        }
    }
}
