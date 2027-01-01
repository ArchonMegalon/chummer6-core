using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public static partial class CharacterCreationLegacySourceProjector
{
    // Capture only effective, enabled source rows through the same owner resolver
    // used for retained Creation packages. The ordinary request has no attachment input.
    internal static CharacterCareerGearPurchaseSource BindCareerIncludedSource(
        CharacterCareerGearPurchaseSource item, ICharacterSourceDataContext context)
    {
        item = item with { Included = null };
        // DTDs are prohibited, so an unqualified gears child needs this literal prefix.
        // A match is only a reason to parse, never evidence of a valid package.
        if (context is not ICharacterSheetOwnerSourceContext owners
            || item.SourceXml is not { Length: > 0 and <= CharacterCreationGearRules.MaximumSourceNodeLength }
            || !item.SourceXml.Contains("<gears", StringComparison.Ordinal)) return item;
        var xml = ReadCareerIncludedXml(item.SourceXml);
        if (xml?.Element("gears") is null
            || !owners.TryResolveSheetOwnerSource("Gear", item.SourceId, out var root) || root is null
            || root.Name != item.Name || root.SourceBook != item.SourceBook
            || root.CatalogDigest != item.CatalogDigest || root.ProfileDigest != item.ProfileDigest
            || root.CustomDataDigest != item.CustomDataDigest) return item;
        var rootXml = root.SourceXml == item.SourceXml ? xml : ReadCareerIncludedXml(root.SourceXml);
        if (!XNode.DeepEquals(rootXml, xml)) return item;

        var receipts = new Dictionary<Guid, CharacterSheetOwnerSource>();
        var rows = new List<XElement>();
        var visiting = new HashSet<Guid>();
        bool Visit(CharacterSheetOwnerSource receipt, int depth)
        {
            if (depth > 4 || receipt.Kind != "Gear" || receipt.SourceId == Guid.Empty
                || !new[] { receipt.CatalogDigest, receipt.ProfileDigest, receipt.CustomDataDigest, receipt.PolicyDigest }
                    .All(CharacterCreationFinalizationDigest.IsCanonical)
                || receipt.CatalogDigest != root.CatalogDigest || receipt.ProfileDigest != root.ProfileDigest
                || receipt.CustomDataDigest != root.CustomDataDigest || !visiting.Add(receipt.SourceId)) return false;
            var row = depth == 0 ? rootXml : ReadCareerIncludedXml(receipt.SourceXml);
            if (row is null || row.Name != "gear"
                || !Guid.TryParse((string?)row.Element("id"), out var id) || id != receipt.SourceId
                || (string?)row.Element("name") != receipt.Name || (string?)row.Element("source") != receipt.SourceBook)
                return false;
            if (receipts.TryGetValue(id, out var prior))
            { visiting.Remove(id); return prior == receipt; }
            if (receipts.Count >= 33) return false;
            receipts.Add(id, receipt); rows.Add(row);
            foreach (var reference in row.Elements("gears").Elements())
            {
                string? name = (string?)reference.Element("name");
                if (string.IsNullOrWhiteSpace(name)
                    || !owners.TryResolveSheetNamedSource("Gear", name, out var child) || child is null
                    || !owners.TryResolveSheetOwnerSource("Gear", child.SourceId, out var keyed) || keyed != child
                    || !Visit(child, depth + 1)) return false;
            }
            visiting.Remove(id); return true;
        }

        if (!Visit(root, 0) || !TryResolveIncludedGearSources(item.SourceXml, rows, out var included)
            || included is null
            || receipts.Values.Any(receipt => !owners.TryResolveSheetOwnerSource("Gear", receipt.SourceId, out var final)
                || final != receipt)) return item;
        return item with { Included = new(Array.AsReadOnly(included.OrderBy(child => child.SourceId).ToArray()),
            CharacterCreationFinalizationDigest.Compute(receipts.Values.OrderBy(receipt => receipt.SourceId).ToArray())) };
    }

    private static XElement? ReadCareerIncludedXml(string xml)
    {
        if (xml is not { Length: > 0 and <= CharacterCreationGearRules.MaximumSourceNodeLength }) return null;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
            { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = CharacterCreationGearRules.MaximumSourceNodeLength });
            return XElement.Load(reader);
        }
        catch (XmlException) { return null; }
    }

    // Replay the same bounded resolver on retained evidence. Missing/extra/ambiguous
    // children, cycles, choices and unsupported modifiers never become scalar gear.
    private static bool TryReadCareerIncludedSources(CharacterCareerGearPurchaseSource item,
        out IReadOnlyList<CharacterCreationGearIncludedSource>? sources)
    {
        sources = null;
        if (item.Included is not { Sources.Count: > 0 and <= 32 } authority
            || !CharacterCreationFinalizationDigest.IsCanonical(authority.AuthorityDigest)) return false;
        var rows = new List<XElement>();
        foreach (var child in authority.Sources)
        {
            if (child is null || !CharacterCreationGearRules.DigestsEqual(child.SourceNodeDigest,
                    CharacterCreationGearRules.ComputeSourceNodeDigest(child.SourceNodeXml))) return false;
            var row = ReadCareerIncludedXml(child.SourceNodeXml);
            if (row is null || !Guid.TryParse((string?)row.Element("id"), out var id) || id != child.SourceId) return false;
            rows.Add(row);
        }
        if (!TryResolveIncludedGearSources(item.SourceXml, rows, out sources) || sources is null
            || !sources.OrderBy(child => child.SourceId).SequenceEqual(authority.Sources.OrderBy(child => child.SourceId)))
            return false;
        return true;
    }

    private static bool TryAppendCareerIncludedGear(CharacterCareerGearPurchaseSource item,
        CharacterCareerGearPurchaseRequest request, Guid gearId, ref string payload, out string error)
    {
        error = "gear_included_sources_unresolved";
        if (!TryReadCareerIncludedSources(item, out var included)) return false;
        error = "gear_included_quantity_unsupported";
        if (request.Quantity < 1 || request.Quantity > int.MaxValue || decimal.Truncate(request.Quantity) != request.Quantity)
            return false;
        error = "gear_included_tree_unsupported";
        var source = ReadIncludedSource(item.SourceXml);
        if (source is null || !TryBuildIncludedTree(source, included!, gearId.ToString("D"),
                (int)request.Quantity, out var tree)) return false;
        var purchased = XElement.Parse(payload);
        purchased.Element("children")!.ReplaceWith(new XElement(tree.Element("children")!));
        payload = purchased.ToString(SaveOptions.DisableFormatting);
        error = string.Empty;
        return true;
    }
}
