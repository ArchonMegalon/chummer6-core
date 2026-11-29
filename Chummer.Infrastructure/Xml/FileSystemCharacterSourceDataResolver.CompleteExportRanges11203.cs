using System.Xml.Linq;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext
    {
        private bool TryReadDroneAttackRanges11100(out XElement[] ranges, out XElement modifiers)
        {
            ranges = [];
            modifiers = new XElement("modifiers");
            if (!TryLoadCurrentCatalogBaseDocument("ranges.xml", out var document)
                || document?.Root is not { } root || root.Name != "chummer"
                || root.Elements("modifiers").ToArray() is not [var values]) return false;
            // Named range rows use the ordinary catalog resolver below. Modifiers
            // have no catalog identity: merge their admitted scalar amendments on
            // this detached document with the same Core engine and frozen ordering.
            // Never read a live/global override outside the retained input scope.
            foreach (var directory in _customDirectories)
            {
                var paths = EnumerateSourceFiles(directory.Path, "*_ranges.xml", SearchOption.AllDirectories)
                    .Where(path => IsLegacyCustomDataInputFor(path, "ranges.xml"))
                    .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                    .ThenBy(path => path, StringComparer.Ordinal).ToArray();
                foreach (string phase in new[] { "override_", "custom_", "amend_" })
                foreach (string path in paths.Where(path => Path.GetFileName(path).StartsWith(phase, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!TryLoadXml(path, out var fragment) || fragment?.Root is not { } custom
                        || !AdmitDroneRangeFragment11120(custom, phase)) return false;
                    if (custom.Element("modifiers") is { } amendment
                        && !TryMergeAmendment(values, amendment,
                            currentSemantics: _sourceInputs.Accounting?.CurrentSourceSemantics == true))
                        return false;
                }
            }
            if (values.HasAttributes || HasDirectScopeText(values)
                || values.Elements().Any(value => value.Name.Namespace != XNamespace.None
                    || value.Name.LocalName is not ("short" or "medium" or "long" or "extreme"))) return false;
            foreach (string band in new[] { "short", "medium", "long", "extreme" })
            {
                if (values.Elements(band).ToArray() is not [var value] || value.HasAttributes || value.HasElements
                    || !int.TryParse(value.Value.Trim(), System.Globalization.NumberStyles.AllowLeadingSign,
                        System.Globalization.CultureInfo.InvariantCulture, out int penalty) || penalty is < -100 or > 0) return false;
                modifiers.Add(new XElement(value));
            }
            return TryEnumerateTargets("ranges.xml", ["ranges"], "range", out ranges) && !_sourceInputs.HasSourceDrift;
        }

        private bool AdmitDroneRangeFragment11120(XElement root, string phase)
        {
            if (root.Name != "chummer" || root.HasAttributes || HasDirectScopeText(root)
                || root.DescendantNodes().Any(node => node is XProcessingInstruction)
                || root.Elements().Any(node => node.Name != "ranges" && node.Name != "modifiers")
                || root.Elements().GroupBy(node => node.Name).Any(group => group.Count() != 1)) return false;
            if (root.Element("ranges") is { } ranges
                && (!AdmitCurrentFragment(new XElement("chummer", new XElement(ranges)), phase,
                    [("ranges", "range")], spriteCatalog5751: false)
                    || ranges.Elements().SelectMany(row => row.Elements()).Any(field => field.HasElements
                        || field.Name.LocalName is not ("name" or "min" or "short" or "medium" or "long" or "extreme")))) return false;
            // Whole-container override/custom scalar semantics are not catalog-row
            // semantics. Only explicit, finite leaf amendments are admitted here.
            if (root.Element("modifiers") is { } modifiers
                && (phase != "amend_" || modifiers.HasAttributes || HasDirectScopeText(modifiers)
                    || modifiers.Elements().Any(value => value.Name.Namespace != XNamespace.None || value.HasElements
                        || value.Name.LocalName is not ("short" or "medium" or "long" or "extreme")
                        || value.Attributes().Any(attribute => attribute.Name != "amendoperation")
                        || value.Attribute("amendoperation") is { } operation && operation.Value != operation.Value.Trim()
                        || ReadOperation(value) is not ("" or "RECURSE" or "REPLACE" or "REMOVE" or "APPEND" or "ADDNODE")))) return false;
            return true;
        }
    }
}
