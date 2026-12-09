using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public static partial class CharacterCreationLegacySourceProjector
{
    // This switch is private to synchronous receipt verification. New capture,
    // purchase and projection calls use the current included maxrating rule.
    // The caller must compare the complete replay to the earned receipt; merely
    // producing a projectable historical graph does not confer authority.
    [ThreadStatic]
    private static bool replayHistoricalIncludedGear;

    internal static bool VerifyIncludedGearReceiptRules(bool historical, Func<bool> verifyReceipt)
    {
        bool previous = replayHistoricalIncludedGear;
        replayHistoricalIncludedGear = historical;
        try { return verifyReceipt(); }
        finally { replayHistoricalIncludedGear = previous; }
    }

    // Gear.CreateChildren/CreateChild in the selected native Gear.cs: resolve an
    // explicit usegear reference, create it at the declared rating, set cost to
    // zero and ParentID to the containing instance, then apply capacity override.
    // No category exception, choices, improvements or implicit replacement gear.
    public static bool TryResolveIncludedGearSources(string sourceXml, IEnumerable<XElement> rows,
        out IReadOnlyList<CharacterCreationGearIncludedSource>? sources)
    {
        return TryResolveIncludedGearSources(sourceXml, rows, null, out sources);
    }

    // Owned by one synchronous catalogue conversion. The detached rows belong to
    // that conversion; no source, workspace or authority survives it. Ambiguous
    // names remain ambiguous, and every bundle still runs the full tree checks.
    internal sealed class IncludedGearCatalog(XElement[] rows)
    {
        private Dictionary<(string? Name, string? Category), XElement?>? byName;
        private readonly Dictionary<XElement, CharacterCreationGearIncludedSource> captured = new();
        private readonly Dictionary<CharacterCreationGearIncludedSource, XElement?> parsed = new(ReferenceEqualityComparer.Instance);

        internal XElement? Find(XElement reference)
        {
            if (byName is null)
            {
                byName = new();
                foreach (XElement row in rows)
                {
                    var key = ((string?)row.Element("name"), (string?)row.Element("category"));
                    if (!byName.TryAdd(key, row)) byName[key] = null;
                }
            }
            return byName.GetValueOrDefault(((string?)reference.Element("name"),
                (string?)reference.Element("category")));
        }

        internal CharacterCreationGearIncludedSource Capture(XElement row, Guid id)
        {
            if (!captured.TryGetValue(row, out var source))
            {
                string xml = row.ToString(SaveOptions.DisableFormatting);
                source = new(id, xml, CharacterCreationGearRules.ComputeSourceNodeDigest(xml));
                captured.Add(row, source);
            }
            return source;
        }

        // The validator only reads these private trees and clones before changing
        // scalar fields. Neither a tree nor this catalogue escapes the conversion.
        internal XElement? ReadCaptured(CharacterCreationGearIncludedSource source)
        {
            if (!parsed.TryGetValue(source, out var row))
            {
                row = ReadIncludedSource(source.SourceNodeXml);
                parsed.Add(source, row);
            }
            return row;
        }

        internal bool TryResolve(string sourceXml,
            out IReadOnlyList<CharacterCreationGearIncludedSource>? sources)
            => TryResolveIncludedGearSources(sourceXml, rows, this, out sources);
    }

    private static bool TryResolveIncludedGearSources(string sourceXml, IEnumerable<XElement> rows,
        IncludedGearCatalog? indexed, out IReadOnlyList<CharacterCreationGearIncludedSource>? sources)
    {
        sources = null;
        XElement? root = ReadIncludedSource(sourceXml);
        if (root?.Element("gears") is null) return false;
        XElement[] catalog = indexed is null ? rows.ToArray() : [];
        var resolved = new Dictionary<Guid, CharacterCreationGearIncludedSource>();
        var visiting = new HashSet<Guid>();
        bool Visit(XElement source, int depth)
        {
            if (depth > 4 || !TryReadGuid(source, "id", out Guid id) || !visiting.Add(id)
                || !TryReadIncludedReferences(source, out XElement[] references)) return false;
            foreach (XElement reference in references)
            {
                XElement? child;
                if (indexed is not null) child = indexed.Find(reference);
                else
                {
                    XElement[] matches = catalog.Where(row => (string?)row.Element("name") == (string?)reference.Element("name")
                        && (string?)row.Element("category") == (string?)reference.Element("category")).Take(2).ToArray();
                    child = matches.Length == 1 ? matches[0] : null;
                }
                if (child is null || !TryReadGuid(child, "id", out Guid childId)) return false;
                CharacterCreationGearIncludedSource captured;
                if (indexed is not null) captured = indexed.Capture(child, childId);
                else
                {
                    string xml = child.ToString(SaveOptions.DisableFormatting);
                    captured = new(childId, xml, CharacterCreationGearRules.ComputeSourceNodeDigest(xml));
                }
                if (!resolved.TryAdd(childId, captured)
                    && resolved[childId].SourceNodeXml != captured.SourceNodeXml) return false;
                if (resolved.Count > 32 || !Visit(child, depth + 1)) return false;
            }
            visiting.Remove(id);
            return true;
        }
        if (!Visit(root, 0)) return false;
        CharacterCreationGearIncludedSource[] captured = resolved.Values.ToArray();
        if (!TryBuildIncludedTree(root, captured, "00000000-0000-0000-0000-000000000001", 1, out _, indexed)) return false;
        sources = captured;
        return true;
    }

    private static XElement? ReadIncludedSource(string xml)
    {
        if (xml is not { Length: > 0 and <= CharacterCreationGearRules.MaximumSourceNodeLength }) return null;
        var names = new HashSet<string>(s_GearSourceChildren, StringComparer.Ordinal)
            { "gears", "hide", "required", "addoncategory" };
        // addoncategory is repeatable native attachment-filter metadata. The
        // regular scalar parser rejects repeated children, so validate it first.
        try
        {
            XElement root = XElement.Parse(xml);
            XElement[] addons = root.Elements("addoncategory").ToArray();
            if (addons.Any(e => e.HasAttributes || e.HasElements || string.IsNullOrWhiteSpace(e.Value))) return null;
            foreach (XElement addon in addons) addon.Remove();
            if (root.Name != "gear" || root.HasAttributes
                || root.Nodes().Any(n => n is XText t && !string.IsNullOrWhiteSpace(t.Value))
                || root.Elements().Any(e => e.Name.NamespaceName.Length != 0 || !names.Contains(e.Name.LocalName))
                || root.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
                || root.Elements().Any(e => e.Name.LocalName is not ("gears" or "required") && (e.HasAttributes || e.HasElements))) return null;
            return root;
        }
        catch (System.Xml.XmlException) { return null; }
    }

    private static bool TryReadIncludedReferences(XElement source, out XElement[] references)
    {
        references = [];
        XElement? container = source.Element("gears");
        if (container is null) return true;
        if (container.Attributes().Any(a => a.Name != "startcollapsed" || !bool.TryParse(a.Value, out _))
            || container.Nodes().Any(n => n is XText t && !string.IsNullOrWhiteSpace(t.Value))
            || container.Elements().Any(e => e.Name != "usegear")) return false;
        references = container.Elements().ToArray();
        return references.Length is > 0 and <= 32 && references.All(reference => !reference.HasAttributes
            && reference.Elements().All(e => e.Name.LocalName is "name" or "category" or "rating" or "capacity" or "maxrating"
                && e.Name.NamespaceName.Length == 0 && !e.HasAttributes && !e.HasElements)
            && reference.Elements().GroupBy(e => e.Name).All(g => g.Count() == 1)
            && !string.IsNullOrWhiteSpace((string?)reference.Element("name"))
            && !string.IsNullOrWhiteSpace((string?)reference.Element("category"))
            && reference.Nodes().All(n => n is not XText t || string.IsNullOrWhiteSpace(t.Value)));
    }

    private static bool TryBuildIncludedGear(CharacterCreationGearLine line, string draftDigest, out XElement gear)
    {
        gear = new XElement("gear");
        XElement? source = ReadIncludedSource(line.SourceNodeXml);
        if (source?.Element("gears") is null) return false;
        XElement scalarSource = new(source);
        scalarSource.Element("gears")!.Remove();
        string scalarXml = scalarSource.ToString(SaveOptions.DisableFormatting);
        // Reuse every normal purchase-line/price/source identity check. Only the
        // decomposition passed to the scalar projector omits the separately
        // validated inclusion graph; the retained line keeps original XML.
        if (!TryBuildGear(line with { IncludedSources = null, SourceNodeXml = scalarXml,
                SourceNodeDigest = CharacterCreationGearRules.ComputeSourceNodeDigest(scalarXml) }, draftDigest, out _)) return false;
        string id = StableGuid($"gear:{line.OptionId}:{line.SourceNodeDigest}:{draftDigest}").ToString("D", CultureInfo.InvariantCulture);
        return TryBuildIncludedTree(source, line.IncludedSources!, id, line.Quantity, out gear);
    }

    private static bool TryBuildIncludedTree(XElement root, IReadOnlyList<CharacterCreationGearIncludedSource> sources,
        string rootId, int quantity, out XElement gear, IncludedGearCatalog? indexed = null)
    {
        gear = new XElement("gear");
        if (sources.Count is < 1 or > 32) return false;
        var catalog = new Dictionary<Guid, XElement>();
        foreach (CharacterCreationGearIncludedSource item in sources)
        {
            if (item is null || !CharacterCreationGearRules.DigestsEqual(item.SourceNodeDigest,
                    CharacterCreationGearRules.ComputeSourceNodeDigest(item.SourceNodeXml))) return false;
            XElement? source = indexed is null
                ? ReadIncludedSource(item.SourceNodeXml)
                : indexed.ReadCaptured(item);
            if (source is null || !TryReadGuid(source, "id", out Guid id) || id != item.SourceId || !catalog.TryAdd(id, source)) return false;
        }
        var used = new HashSet<Guid>();
        var visiting = new HashSet<Guid>();
        int count = 0;
        bool Build(XElement source, XElement? reference, string id, string parent, int depth, out XElement saved)
        {
            saved = new XElement("gear");
            if (++count > 64 || depth > 4 || !TryReadGuid(source, "id", out Guid sourceId) || !visiting.Add(sourceId)
                || !TryReadIncludedReferences(source, out XElement[] references)) return false;
            XElement scalar = new(source);
            scalar.Element("gears")?.Remove();
            int rating = 0;
            string maximum = (string?)scalar.Element("rating") ?? "";
            string minimum = (string?)scalar.Element("minrating") ?? "";
            if (reference is not null)
            {
                if (!int.TryParse(maximum, NumberStyles.None, CultureInfo.InvariantCulture, out int max) || max < 0
                    || !int.TryParse((string?)reference.Element("rating") ?? "0", NumberStyles.None, CultureInfo.InvariantCulture, out rating)
                    || rating < 0 || rating > max
                    || minimum.Length > 0 && (!int.TryParse(minimum, NumberStyles.None, CultureInfo.InvariantCulture, out int min) || rating < min)) return false;
                if (reference.Element("maxrating") is XElement declaredMax)
                {
                    if (replayHistoricalIncludedGear)
                    {
                        // The original included-gear.v1 projector accepted only
                        // this redundant declaration and retained the catalog cap.
                        if (declaredMax.Value != rating.ToString(CultureInfo.InvariantCulture)) return false;
                    }
                    else
                    {
                        if (!int.TryParse(declaredMax.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int includedMaximum)
                            || includedMaximum < rating || includedMaximum > max) return false;
                        maximum = declaredMax.Value;
                    }
                }
                if (scalar.Element("hide") is XElement hide && (hide.HasAttributes || hide.HasElements || hide.Value.Length != 0)) return false;
                // These are interactive selection filters, not Gear.Create effects.
                // A source-declared usegear is already the selected child, as in native CreateChild.
                if (scalar.Element("required") is XElement required && !IsIncludedSelectionFilter(required)) return false;
                scalar.Element("hide")?.Remove();
                scalar.Element("required")?.Remove();
                scalar.Element("minrating")?.Remove();
                if (!IsIncludedCost((string?)scalar.Element("cost") ?? "")) return false;
                scalar.SetElementValue("cost", "0");
                scalar.SetElementValue("rating", "0");
            }
            // Bundle support does not add expression evaluation for Matrix ratings.
            foreach (string field in new[] { "devicerating", "programs", "attack", "sleaze", "dataprocessing", "firewall" })
                if (scalar.Element(field) is XElement value && !int.TryParse(value.Value, NumberStyles.None, CultureInfo.InvariantCulture, out _)) return false;
            if (scalar.Element("attributearray") is XElement array && (array.Value.Split(',').Length != 4
                || array.Value.Split(',').Any(v => !int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out _)))) return false;
            XElement? validated = ParseBoundedSource(scalar.ToString(SaveOptions.DisableFormatting), "gear", s_GearSourceChildren);
            if (validated is null || !TryReadGearDefinition(validated, out GearDefinition definition)) return false;
            if (reference is null && definition.PackageQuantity != 1) return false;
            saved = BuildSavedGear(definition, id, reference is null ? quantity : 1);
            if (reference is not null)
            {
                saved.SetElementValue("rating", rating.ToString(CultureInfo.InvariantCulture));
                saved.SetElementValue("maxrating", maximum);
                saved.SetElementValue("minrating", minimum);
                saved.SetElementValue("parentid", parent);
                if (reference.Element("capacity") is XElement capacity)
                {
                    if (!System.Text.RegularExpressions.Regex.IsMatch(capacity.Value, @"^(?:[0-9]+|\[[0-9]+\])$")) return false;
                    saved.SetElementValue("capacity", capacity.Value);
                }
            }
            int index = 0;
            foreach (XElement childReference in references)
            {
                var matches = catalog.Where(p => (string?)p.Value.Element("name") == (string?)childReference.Element("name")
                    && (string?)p.Value.Element("category") == (string?)childReference.Element("category")).Take(2).ToArray();
                if (matches.Length != 1) return false;
                used.Add(matches[0].Key);
                string childId = StableGuid($"included-gear:{id}:{index++}:{matches[0].Key:D}").ToString("D", CultureInfo.InvariantCulture);
                if (!Build(matches[0].Value, childReference, childId, id, depth + 1, out XElement child)) return false;
                saved.Element("children")!.Add(child);
            }
            visiting.Remove(sourceId);
            return true;
        }
        return Build(root, null, rootId, "", 0, out gear) && used.Count == catalog.Count;
    }

    private static bool IsIncludedCost(string value) => decimal.TryParse(value, NumberStyles.Number,
        CultureInfo.InvariantCulture, out decimal number) && number >= 0m
        || System.Text.RegularExpressions.Regex.IsMatch(value, @"^Rating\s*\*\s*[0-9]+$");

    private static bool IsIncludedSelectionFilter(XElement required) => !required.HasAttributes
        && required.Elements().Count() == 1 && required.Element("geardetails") is XElement details
        && !details.HasAttributes && details.Elements().Count() == 1 && details.Element("OR") is XElement or
        && !or.HasAttributes && or.Elements().Any() && or.Elements().All(e => e.Name == "category"
            && !e.HasAttributes && !e.HasElements && !string.IsNullOrWhiteSpace(e.Value));
    // Ordinary Gear capacity for exact generated stock. The caller admits only
    // character/gears roots; ArmorCapacity applies to armor attachments, which
    // remain outside that proof. Saved zeroes never replace source replay.
    internal static bool IsZeroCapacityIncludedStock(string sourceXml, IEnumerable<XElement> sources, XElement actual)
    {
        var source = ReadIncludedSource(sourceXml);
        if (source is null || !Guid.TryParse((string?)actual.Element("guid"), out var id) || id == Guid.Empty
            || !int.TryParse((string?)actual.Element("qty"), NumberStyles.None, CultureInfo.InvariantCulture, out int quantity)
            || quantity < 1 || !TryResolveIncludedGearSources(sourceXml, sources, out var captured)
            || captured is null || !TryBuildIncludedTree(source, captured, id.ToString("D"), quantity, out var expected)
            || !CharacterCreationOwnedGearGraph1233.SameStructure1277(expected, actual)) return false;
        return expected.DescendantsAndSelf("gear").All(gear =>
            ((string?)gear.Element("capacity") ?? "") is "" or "0" or "[0]");
    }

}
