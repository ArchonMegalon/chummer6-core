using System.Xml.Linq;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterCyberwarePurchaseAuthority
{
    private const string AdapsinSourceId = "3f8b9030-662e-4212-8f30-5aa394a41568";

    // Adapsin is a grade entitlement, not an Essence multiplier. Native
    // AddImprovementCollection.adapsin writes one Bioware-owned marker; it does
    // not refresh existing implant grades on acquisition in Create or Career.
    // Grade and extraess* snapshots on older implants must remain untouched.
    private static string? AdapsinStateBlocker(XElement root, out bool enabled)
    {
        enabled = false;
        if (root.Elements("cyberwares").Count() > 1 || root.Elements("improvements").Count() > 1)
            return "Adapsin ownership requires unique augmentation and improvement containers.";
        var wares = root.Element("cyberwares")?.Descendants("cyberware").ToArray() ?? [];
        var owners = wares.Where(w => ReadOptionalScalar(w, "sourceid").Equals(AdapsinSourceId, StringComparison.OrdinalIgnoreCase)
            || ReadOptionalScalar(w, "name") == "Adapsin" || w.Elements("bonus").Descendants("adapsin").Any()).ToArray();
        var markers = root.Element("improvements")?.Elements("improvement")
            .Where(i => ReadOptionalScalar(i, "improvementttype") == "Adapsin"
                || ReadOptionalScalar(i, "unique") == "adapsin").ToArray() ?? [];
        if (owners.Length == 0 && markers.Length == 0)
            return wares.Any(w => ReadOptionalScalar(w, "grade").Contains("(Adapsin)", StringComparison.Ordinal))
                ? "An installed Adapsin grade has no canonical owned treatment effect." : null;
        if (owners.Length != 1 || markers.Length != 1)
            return "Adapsin requires exactly one installed treatment and one owned effect; duplicates or orphan effects are unsupported.";
        var owner = owners[0];
        var marker = markers[0];
        if (owner.Parent != root.Element("cyberwares") || owner.Descendants("cyberware").Any()
            || owner.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
            || !Guid.TryParseExact(ReadOptionalScalar(owner, "guid"), "D", out Guid ownerId) || ownerId == Guid.Empty
            || root.Descendants("guid").Count(g => Guid.TryParse(g.Value, out var id) && id == ownerId) != 1
            || ReadOptionalScalar(owner, "sourceid").ToLowerInvariant() != AdapsinSourceId
            || ReadOptionalScalar(owner, "name") != "Adapsin"
            || ReadOptionalScalar(owner, "improvementsource") != "Bioware"
            || ReadOptionalScalar(owner, "grade") != "None" || ReadOptionalScalar(owner, "forcegrade") != "None"
            || !TryReadBoolean(owner, "isgeneware", out bool gene) || !gene
            || !TryReadInteger(owner, "rating", out int rating) || rating != 0
            || !TryReadDecimal(owner, "ess", out decimal essence) || essence != 0.2m
            || !TryReadDecimal(owner, "extraessadditivemultiplier", out decimal additive) || additive != 0m
            || !TryReadDecimal(owner, "extraessmultiplicativemultiplier", out decimal multiplier) || multiplier != 1m
            || !TryReadInteger(owner, "essdiscount", out int discount) || discount is < 0 or > 100
            || !TryReadBoolean(owner, "suite", out bool suite) || suite
            || !TryReadBoolean(owner, "prototypetranshuman", out bool prototype) || prototype
            || new[] { "parentid", "hasmodularmount", "plugsintomodularmount" }.Any(f => ReadOptionalScalar(owner, f).Length != 0)
            || !XNode.DeepEquals(owner.Element("bonus"), new XElement("bonus", new XElement("adapsin"))))
            return "The saved Adapsin owner is not the canonical standalone gene treatment.";
        // Compare semantic fields, permitting native enabled=True and cosmetic notes.
        // A copied or renamed marker, conditional effect or numeric multiplier does not grant grades.
        var expected = SaveAugmentationImprovement(new("Adapsin", string.Empty, 0m, UniqueName: "adapsin"), ownerId.ToString("D"));
        if (marker.HasAttributes || marker.Elements().Any(e => e.HasAttributes || e.HasElements)
            || marker.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
            || ReadOptionalScalar(marker, "enabled") is not ("1" or "True")
            || !Guid.TryParseExact(ReadOptionalScalar(marker, "sourcename"), "D", out var sourceName) || sourceName != ownerId
            || expected.Elements().Where(e => e.Name.LocalName is not ("enabled" or "sourcename" or "notes" or "notesColor"))
                .Any(e => !TryReadScalar(marker, e.Name.LocalName, out string value) || value != e.Value))
            return "The Adapsin effect does not match its canonical enabled Bioware owner.";
        enabled = true;
        return null;
    }

    private static bool IsSupportedAdapsinGrade(XElement grade, XElement grades, bool enabled)
    {
        const string suffix = " (Adapsin)";
        string name = ReadOptionalScalar(grade, "name");
        if (!enabled || !name.EndsWith(suffix, StringComparison.Ordinal)) return false;
        string basis = name[..^suffix.Length];
        // Burnout's Way includes adept PP consequences not supported by this
        // operation. Never grant the combined grade from Adapsin alone. Omega/
        // Greyware retain their base grade's prompts/effects even if a variant
        // happens to omit that bonus from its XML.
        if (basis is not ("Standard" or "Used" or "Alphaware" or "Betaware" or "Deltaware" or "Gammaware")) return false;
        var original = grades.Elements("grade").SingleOrDefault(g => ReadOptionalScalar(g, "name") == basis);
        string[] fields = ["id", "name", "translate", "ess", "cost", "devicerating", "avail", "source", "page", "altpage"];
        return original is not null && new[] { original, grade }.All(g => !g.HasAttributes
            && g.Elements().All(e => e.Name.NamespaceName.Length == 0 && fields.Contains(e.Name.LocalName, StringComparer.Ordinal)
                && !e.HasElements && !e.HasAttributes)
            && !g.Elements().GroupBy(e => e.Name).Any(group => group.Count() != 1));
    }
}
