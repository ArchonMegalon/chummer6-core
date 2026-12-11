using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public static partial class CharacterCurrentRuleEnvironmentConsumers
{
    private sealed record RetainedGearPackage(string Payload, decimal UnitCost, decimal TotalCost,
        int Availability, string Legality, string SourceDigest, IReadOnlyList<RetainedDeviceAutosoft> OwnedAutosofts);

    // Called only after the current native owner graph has been reconciled.
    // Catalog availability here admits an owned package for current reads; the
    // Career purchase menu and mutation projector retain their separate grammar.
    private static bool TryCurrentRetainedGearPackage(ICharacterSourceDataContext source,
        CharacterCareerGearPurchaseSource item, XElement actual, string settings,
        CharacterCareerGearPurchaseRequest request, Guid instance, out RetainedGearPackage? package)
    {
        package = null;
        if (source is not ICharacterSheetOwnerSourceContext owners
            || !owners.TryResolveSheetOwnerSource("Gear", item.SourceId, out var root) || root is null
            || root.Name != item.Name || root.SourceBook != item.SourceBook
            || root.CatalogDigest != item.CatalogDigest || root.ProfileDigest != item.ProfileDigest
            || root.CustomDataDigest != item.CustomDataDigest || !SamePurchaseXml(root.SourceXml, item.SourceXml)) return false;
        var receipts = new Dictionary<Guid, CharacterSheetOwnerSource>();
        var rows = new List<XElement>();
        var visiting = new HashSet<Guid>();
        bool Visit(CharacterSheetOwnerSource receipt, int depth)
        {
            if (depth > 4 || receipt.Kind != "Gear" || receipt.SourceId == Guid.Empty
                || !new[] { receipt.CatalogDigest, receipt.ProfileDigest, receipt.CustomDataDigest, receipt.PolicyDigest }
                    .All(CharacterCreationFinalizationDigest.IsCanonical)
                || !visiting.Add(receipt.SourceId)) return false;
            var xml = ParsePurchaseXml(receipt.SourceXml);
            if (xml is null || xml.Name != "gear"
                || !Guid.TryParse((string?)xml.Element("id"), out var id) || id != receipt.SourceId
                || (string?)xml.Element("name") != receipt.Name || (string?)xml.Element("source") != receipt.SourceBook) return false;
            if (receipts.TryGetValue(id, out var prior))
            {
                visiting.Remove(id);
                return prior == receipt;
            }
            if (receipts.Count >= 33) return false;
            receipts.Add(id, receipt);
            rows.Add(xml);
            foreach (var reference in xml.Elements("gears").Elements())
            {
                string? name = (string?)reference.Element("name");
                if (string.IsNullOrWhiteSpace(name)
                    || !owners.TryResolveSheetNamedSource("Gear", name, out var child) || child is null
                    || !owners.TryResolveSheetOwnerSource("Gear", child.SourceId, out var keyed) || keyed != child
                    || !Visit(child, depth + 1)) return false;
            }
            visiting.Remove(id);
            return true;
        }
        IReadOnlyList<RetainedDeviceAutosoft> autosofts = [];
        if (!Visit(root, 0)
            || !CharacterCreationLegacySourceProjector.TryResolveIncludedGearSources(item.SourceXml, rows, out var included)
            || included is null
            || !(CharacterCreationLegacySourceProjector.TryProjectRetainedGearPackage(item, included, actual, request,
                settings, instance, out string payload, out decimal unit, out decimal total, out int availability, out string legality)
                || TryProjectRetainedRccWithAutosofts(owners, item, included, actual, request, settings, instance,
                    out payload, out unit, out total, out availability, out legality, out autosofts))
            || receipts.Values.Any(receipt => !owners.TryResolveSheetOwnerSource("Gear", receipt.SourceId, out var final)
                || final != receipt)) return false;
        package = new(payload, unit, total, availability, legality,
            autosofts.Count == 0
                ? CharacterCreationFinalizationDigest.Compute(receipts.Values.OrderBy(receipt => receipt.SourceId).ToArray())
                : CharacterCreationFinalizationDigest.Compute(new
                {
                    Stock = receipts.Values.OrderBy(receipt => receipt.SourceId).ToArray(),
                    OwnedAutosofts = autosofts
                }), autosofts);
        return true;
    }

    private static bool HasCurrentRetainedGearPackage(CharacterCurrentRuleEnvironmentContext current,
        ICharacterSourceDataContext source, CurrentCareerEffects1960 native, CharacterCareerGearPurchaseSource item,
        string settings)
    {
        var matches = native.Graph.Elements("gears").Elements("gear")
            .Where(node => (string?)node.Element("sourceid") == item.SourceId.ToString("D")).ToArray();
        return matches.Length > 0 && matches.All(node =>
            Guid.TryParse((string?)node.Element("guid"), out var instance)
            && int.TryParse((string?)node.Element("rating"), NumberStyles.None, CultureInfo.InvariantCulture, out int rating)
            && decimal.TryParse((string?)node.Element("qty"), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal quantity)
            && TryCurrentRetainedGearPackage(source, item, node, settings,
                new(current.Current.Id, Guid.Empty, item.SourceId, rating, quantity, DateTime.UnixEpoch), instance, out _));
    }
}
