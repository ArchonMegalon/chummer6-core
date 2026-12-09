using System.Text.Json;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public static partial class CharacterCreationLegacySourceProjector
{
    // Exactly the two native selectors whose saved RCC copies the retained owner graph consumes.
    // No XPath execution, editable free text, arbitrary bonus removal or new pricing engine.
    internal static bool TryCareerAutosoftSelector(CharacterCareerGearPurchaseSource item,
        out XElement? scalar, out CharacterCareerGearPurchaseAutosoftKind kind)
    {
        scalar = null; kind = default;
        bool weapon = item.SourceId == CharacterDroneAutosoftTransaction.TargetingSourceId;
        if (!weapon && item.SourceId != Guid.Parse("9d81218f-ee70-4304-9a09-ac865d84b8e0")) return false;
        var source = CharacterCurrentRuleEnvironmentConsumers.ParsePurchaseXml(item.SourceXml);
        string name = weapon ? "[Weapon] Targeting Autosoft" : "[Model] Maneuvering Autosoft";
        if (source is null || source.Name != "gear" || source.HasAttributes
            || source.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
            || (string?)source.Element("id") != item.SourceId.ToString("D")
            || (string?)source.Element("name") != name || item.Name != name
            || (string?)source.Element("source") != item.SourceBook
            || (string?)source.Element("category") != "Autosofts" || source.Element("gears") is not null
            || item.Included is not null || item.Ammunition is not null
            || source.Element("bonus") is not { HasAttributes: false } bonus
            || bonus.Nodes().Any(n => n is not XElement and not XComment && (n is not XText t || !string.IsNullOrWhiteSpace(t.Value)))
            || bonus.Elements().ToArray() is not [var selector] || selector.Name != "selecttext"
            || selector.HasElements || !string.IsNullOrWhiteSpace(selector.Value) || selector.Attributes().Count() != 3
            || (string?)selector.Attribute("xml") != (weapon ? "weapons.xml" : "vehicles.xml")
            || (string?)selector.Attribute("xpath") != (weapon ? "/chummer/weapons/weapon[type = 'Ranged']" : "/chummer/vehicles/vehicle")
            || (string?)selector.Attribute("allowedit") != "True") return false;
        scalar = new XElement(source);
        scalar.Element("bonus")!.Remove();
        kind = weapon ? CharacterCareerGearPurchaseAutosoftKind.Weapon : CharacterCareerGearPurchaseAutosoftKind.Model;
        return true;
    }

    internal static CharacterCareerGearPurchaseSource BindCareerAutosoftSource(
        CharacterCareerGearPurchaseSource item, ICharacterSourceDataContext context, string characterXml)
    {
        // Never promote an attachment supplied by a caller/resolver into current authority.
        item = item with { Autosoft = null };
        if (!TryCareerAutosoftSelector(item, out _, out var kind)
            || !context.TryResolveCareerAutosoftChoices(kind, out var choices) || choices is null
            || choices.Kind != kind || choices.ProfileDigest != item.ProfileDigest
            || !context.TryResolveDroneAutosoftCatalog(characterXml, out var catalog) || catalog is null) return item;
        var hosts = (catalog.Consoles ?? []).Where(c => c.Blocker is null && c.Copies.Count < 64)
            .OrderBy(c => c.Id).Select(c => new CharacterCareerGearPurchaseAutosoftHost(c.Id, c.SourceId, c.Name, c.Fingerprint)).ToArray();
        return item with { Autosoft = choices with { Hosts = Array.AsReadOnly(hosts) } };
    }

    private static bool AutosoftText(string value) => value is { Length: > 0 and <= 256 }
        && value == value.Trim() && !value.Any(char.IsControl);
    private static bool AutosoftSourceDigest(string value) => CharacterCreationFinalizationDigest.IsCanonical(value);

    private static bool TryCareerAutosoftChoices(CharacterCareerGearPurchaseSource item,
        out IReadOnlyList<CharacterCareerGearPurchaseAutosoftSelection>? choices)
    {
        choices = null;
        if (!TryCareerAutosoftSelector(item, out _, out var kind)
            || item.Autosoft is not { Choices.Count: > 0 and <= 4096, Hosts.Count: > 0 and <= 256 } evidence
            || evidence.Kind != kind || evidence.ProfileDigest != item.ProfileDigest
            || !new[] { evidence.CatalogDigest, evidence.ProfileDigest, evidence.CustomDataDigest, evidence.PolicyDigest }.All(AutosoftSourceDigest)
            || evidence.Choices.Any(c => c is null || c.SourceId == Guid.Empty || !AutosoftText(c.Name) || !AutosoftText(c.SourceBook)
                || !AutosoftSourceDigest(c.SourceDigest) || c.SourceType != (kind == CharacterCareerGearPurchaseAutosoftKind.Weapon ? "Ranged" : "Vehicle"))
            || evidence.Choices.Select(c => c.SourceId).Distinct().Count() != evidence.Choices.Count
            || evidence.Choices.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() != evidence.Choices.Count
            || evidence.Hosts.Any(h => h is null || h.GearId == Guid.Empty || h.SourceId == Guid.Empty || !AutosoftText(h.Name)
                || !CharacterCareerGearPurchaseTransaction.IsDigest(h.Fingerprint))
            || evidence.Hosts.Select(h => h.GearId).Distinct().Count() != evidence.Hosts.Count) return false;
        string digest = CharacterCareerGearPurchaseTransaction.Hash("chummer.core.career-autosoft-choice/v1\0" + JsonSerializer.Serialize(item));
        choices = Array.AsReadOnly(evidence.Choices.Select(c => new CharacterCareerGearPurchaseAutosoftSelection(kind, c.SourceId, c.Name, digest)).ToArray());
        return true;
    }

    private static bool TryPrepareCareerAutosoft(CharacterCareerGearPurchaseSource authority,
        CharacterCareerGearPurchaseRequest request, out CharacterCareerGearPurchaseSource scalar, out string error)
    {
        scalar = authority; error = "gear_autosoft_selection_required_or_stale";
        if (!TryCareerAutosoftChoices(authority, out var choices) || request.Autosoft is null
            || !choices!.Contains(request.Autosoft) || request.Ammunition is not null
            || request.Quantity != 1m || request.StackTargetId is not null || request.Rating is < 1 or > 6
            || request.ParentGearId is not { } host || authority.Autosoft!.Hosts.All(h => h.GearId != host)
            || !TryCareerAutosoftSelector(authority, out var source, out _)) return false;
        scalar = authority with { SourceXml = source!.ToString(SaveOptions.DisableFormatting), Autosoft = null };
        error = string.Empty;
        return true;
    }
}
