using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public static partial class CharacterCurrentRuleEnvironmentConsumers
{
    private sealed record RetainedDeviceAutosoft(Guid InstanceId, string Name, string Payload,
        decimal UnitCost, decimal TotalCost, int Availability, string Legality, string SourceDigest);

    private static bool IsRetainedTypedAutosoft(Guid id) => id == CharacterDroneAutosoftTransaction.TargetingSourceId
        || id == Guid.Parse("9d81218f-ee70-4304-9a09-ac865d84b8e0");

    // Capacity consumes the same paid-copy proof as replacement pricing. This
    // does not issue purchase authority or bypass the caller's owner graph.
    internal static bool IsCurrentPaidDeviceAutosoftForCapacity(ICharacterSheetOwnerSourceContext owners,
        XElement actual, Guid parentId, string settings)
        => TryCurrentRetainedDeviceAutosoft(owners, actual, parentId, settings, out _);

    // Replacement-value adoption of an ALREADY owned, device-installed copy. The caller must
    // first reconcile the complete native owner/effect graph. This is not a purchase command,
    // a stock grant, or permission to construct inventory from a catalog row.
    private static bool TryCurrentRetainedDeviceAutosoft(ICharacterSheetOwnerSourceContext owners,
        XElement actual, Guid parentId, string settings, out RetainedDeviceAutosoft? copy)
    {
        copy = null;
        if (parentId == Guid.Empty || actual.Name != "gear" || actual.HasAttributes
            || actual.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
            || !Guid.TryParseExact((string?)actual.Element("guid"), "D", out var instance) || instance == Guid.Empty
            || instance == parentId
            || !Guid.TryParseExact((string?)actual.Element("sourceid"), "D", out var id) || !IsRetainedTypedAutosoft(id)
            || !int.TryParse((string?)actual.Element("rating"), NumberStyles.None, CultureInfo.InvariantCulture, out int rating)
            || rating is < 1 or > 6
            || !decimal.TryParse((string?)actual.Element("qty"), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out decimal quantity) || quantity != 1
            || !owners.TryResolveSheetOwnerSource("Gear", id, out var item) || item is null
            || !ValidRetainedAutosoftReceipt(item, "Gear", id)) return false;
        var source = ParsePurchaseXml(item.SourceXml);
        bool weapon = id == CharacterDroneAutosoftTransaction.TargetingSourceId;
        string kind = weapon ? "Weapon" : "Vehicle";
        string name = weapon ? "[Weapon] Targeting Autosoft" : "[Model] Maneuvering Autosoft";
        string catalog = weapon ? "weapons.xml" : "vehicles.xml";
        string xpath = weapon ? "/chummer/weapons/weapon[type = 'Ranged']" : "/chummer/vehicles/vehicle";
        var bonus = source?.Element("bonus");
        if (source is null || item.Name != name || (string?)source.Element("category") != "Autosofts"
            || source.Elements("bonus").Count() != 1 || bonus is null || bonus.HasAttributes
            || bonus.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))
            || bonus.Elements().ToArray() is not [var selector] || selector.Name != "selecttext"
            || selector.HasElements || !string.IsNullOrWhiteSpace(selector.Value) || selector.Attributes().Count() != 3
            || (string?)selector.Attribute("xml") != catalog || (string?)selector.Attribute("xpath") != xpath
            || (string?)selector.Attribute("allowedit") != "True") return false;
        string choice = (string?)actual.Element("extra") ?? "";
        if (choice.Length is 0 or > 256 || choice != choice.Trim() || choice.Any(char.IsControl)
            || !owners.TryResolveSheetNamedSource(kind, choice, out var selected) || selected is null
            || selected.Name != choice || !ValidRetainedAutosoftReceipt(selected, kind, selected.SourceId)
            || !owners.TryResolveSheetOwnerSource(kind, selected.SourceId, out var keyed) || keyed != selected
            || weapon && (string?)ParsePurchaseXml(selected.SourceXml)?.Element("type") != "Ranged") return false;

        // Chummer5a Gear.Create consumes the closed selector and writes SelectedValue to Extra.
        // Only that selector is removed from this detached price input. All other fields still
        // pass the existing canonical scalar grammar, rating, availability and settings pricing.
        var scalar = new XElement(source);
        scalar.Element("bonus")!.Remove();
        var authority = new CharacterCareerGearPurchaseSource(id, item.Name, item.SourceBook,
            scalar.ToString(SaveOptions.DisableFormatting), item.CatalogDigest, item.ProfileDigest, item.CustomDataDigest);
        var request = new CharacterCareerGearPurchaseRequest(new CharacterWorkspaceId("retained-device-autosoft"),
            Guid.Empty, id, rating, 1, DateTime.UnixEpoch);
        if (!CharacterCreationLegacySourceProjector.TryBuildCareerPurchasedGear(authority, request, settings, instance,
            out string payload, out decimal unit, out decimal total, out int availability, out string legality, out _)
            || unit <= 0m || total <= 0m) return false;
        var expected = XElement.Parse(payload);
        // Gear.Save omits a selector-only bonus whose InnerText is empty. Source qualification
        // above remains mandatory for both native saved spellings; saved XML is not authority.
        if (actual.Element("bonus") is not { HasAttributes: false } savedBonus) return false;
        if (savedBonus.HasElements) expected.Element("bonus")!.ReplaceWith(new XElement(bonus));
        else if (!string.IsNullOrWhiteSpace(savedBonus.Value)) return false;
        else expected.Element("bonus")!.Value = savedBonus.Value;
        expected.Element("qty")!.Value = actual.Element("qty")!.Value;
        expected.Element("extra")!.Value = choice;
        string parent = (string?)actual.Element("parentid") ?? "";
        if (parent != "" && parent != parentId.ToString("D")) return false;
        expected.Element("parentid")!.Value = parent;
        string forced = (string?)actual.Element("forcedvalue") ?? "";
        if (forced != "" && forced != choice) return false;
        expected.Element("forcedvalue")!.Value = forced;
        // These persisted fields are annotations/device switches, not price, choice or effect
        // authority. Preserve them in the comparison and never rewrite the frozen character.
        foreach (string field in new[] { "equipped", "wirelesson" })
        {
            if (actual.Element(field) is not { HasAttributes: false, HasElements: false } value
                || !bool.TryParse(value.Value, out _)) return false;
            expected.Element(field)!.Value = value.Value;
        }
        foreach (string field in new[] { "notes", "notesColor" })
        {
            if (actual.Element(field) is not { HasAttributes: false, HasElements: false } value) return false;
            expected.Element(field)!.Value = value.Value;
        }
        // In particular, a zero-cost clone, changed source expression, extra effect/child or
        // unconsumed saved field cannot become a paid copy just by supplying a familiar label.
        if (!CharacterCreationOwnedGearGraph1233.SameStructure1277(expected, actual)
            || !owners.TryResolveSheetOwnerSource("Gear", id, out var finalItem) || finalItem != item
            || !owners.TryResolveSheetNamedSource(kind, choice, out var finalChoice) || finalChoice != selected
            || !owners.TryResolveSheetOwnerSource(kind, selected.SourceId, out var finalKeyed) || finalKeyed != selected) return false;
        copy = new(instance, item.Name, actual.ToString(SaveOptions.DisableFormatting), unit, total, availability, legality,
            CharacterCreationFinalizationDigest.Compute(new { Item = item, Selected = selected }));
        return true;
    }

    private static bool ValidRetainedAutosoftReceipt(CharacterSheetOwnerSource receipt, string kind, Guid id)
    {
        var xml = ParsePurchaseXml(receipt.SourceXml);
        return id != Guid.Empty && receipt.Kind == kind && receipt.SourceId == id
            && new[] { receipt.CatalogDigest, receipt.ProfileDigest, receipt.CustomDataDigest, receipt.PolicyDigest }
                .All(CharacterCreationFinalizationDigest.IsCanonical)
            && xml is not null && xml.Name == kind.ToLowerInvariant() && !xml.HasAttributes
            && xml.Elements().GroupBy(e => e.Name).All(g => g.Count() == 1)
            && Guid.TryParseExact((string?)xml.Element("id"), "D", out var sourceId) && sourceId == id
            && (string?)xml.Element("name") == receipt.Name && (string?)xml.Element("source") == receipt.SourceBook;
    }

    private static bool TryProjectRetainedRccWithAutosofts(ICharacterSheetOwnerSourceContext owners,
        CharacterCareerGearPurchaseSource item, IReadOnlyList<CharacterCreationGearIncludedSource> included,
        XElement actual, CharacterCareerGearPurchaseRequest request, string settings, Guid instance,
        out string payload, out decimal unit, out decimal total, out int availability, out string legality,
        out IReadOnlyList<RetainedDeviceAutosoft> copies)
    {
        payload = legality = ""; unit = total = 0; availability = 0; copies = [];
        if ((string?)ParsePurchaseXml(item.SourceXml)?.Element("category") != "Rigger Command Consoles"
            || request.Quantity != 1 || actual.Elements("children").ToArray() is not [var children]
            || children.HasAttributes || children.Elements().Any(e => e.Name != "gear")) return false;
        var candidates = children.Elements("gear").Where(c => Guid.TryParse((string?)c.Element("sourceid"), out var id)
            && IsRetainedTypedAutosoft(id)).ToArray();
        if (candidates.Length is 0 or > 64) return false;
        var verified = new List<RetainedDeviceAutosoft>();
        foreach (var candidate in candidates)
        {
            if (!TryCurrentRetainedDeviceAutosoft(owners, candidate, instance, settings, out var copy)
                || verified.Any(previous => previous.InstanceId == copy!.InstanceId)) return false;
            verified.Add(copy!);
        }
        var stock = new XElement(actual);
        var ids = verified.Select(c => c.InstanceId.ToString("D")).ToHashSet(StringComparer.Ordinal);
        stock.Element("children")!.Elements("gear").Where(c => ids.Contains((string?)c.Element("guid") ?? "")).Remove();
        if (!CharacterCreationLegacySourceProjector.TryProjectRetainedGearPackage(item, included, stock, request,
            settings, instance, out _, out unit, out total, out availability, out legality)) return false;
        // Stock grants are still checked by their original exact-tree rule. Purchased copies
        // have separate identities and prices, even when their labels and choices are equal.
        payload = actual.ToString(SaveOptions.DisableFormatting);
        copies = Array.AsReadOnly(verified.ToArray());
        return true;
    }
}
