using System.Globalization;
using System.Xml.Linq;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    // Existing-owner read only. This does not authorize purchase, installation,
    // capacity allocation, or a replacement for a legacy saved bonus.
    private void ReadArmorMods10792(Owner parent, int depth)
    {
        string path = parent.Path + "/armormods";
        Need(Empty3474(parent.Source, "mods"), "armor-mod-generated-owner-unconsumed", path);
        var container = Node(parent.Saved, "armormods");
        if (container is null) return;
        Need(depth < 16 && !container.HasAttributes && container.Nodes().All(n =>
            n is XElement || n is XText text && string.IsNullOrWhiteSpace(text.Value)),
            "owner-container-invalid", path);
        int index = 0;
        foreach (var saved in container.Elements())
        {
            string at = path + "/" + (index++).ToString(CultureInfo.InvariantCulture);
            Need(saved.Name == "armormod" && !saved.HasAttributes && owners.Count < 4096,
                "owner-shape", at);
            Guid id = Id(saved, "guid");
            Need(instances.Add(id), "duplicate-owner-instance", at);
            Guid sourceId = ReadSavedSourceIdentity10790("ArmorMod", saved, at);
            var source = ResolveSource("ArmorMod", sourceId, saved, at);
            var owner = new Owner("ArmorMod", id, sourceId, saved, source, Int(saved, "rating", 0),
                Text(saved, "extra", ""), parent.Enabled && Flag(saved, "equipped", true), at);

            // Run the ordinary effect comparison first. In particular, the old
            // YNT Softweave <softweave/> bonus and its retained improvement are
            // not present in today's source. A capacity formula is no authority
            // to discard that effect, even when the marker carries no number.
            ValidateSavedMechanics(owner);
            ValidateArmorMod10792(owner, parent);
            owners.Add(owner);
        }
    }

    private static void ValidateArmorMod10792(Owner owner, Owner parent)
    {
        string path = owner.Path;
        XElement saved = owner.Saved, source = owner.Source;
        // This first supported branch has no armor, capacity, generated-owner,
        // selection or effect contribution. Nonempty variants remain closed
        // until their arithmetic and owner relationships have a typed consumer.
        string[] common = ["name", "category", "armor", "armorcapacity", "gearcapacity",
            "maxrating", "rating", "avail", "cost", "bonus", "wirelessbonus", "source", "page"];
        var savedFields = common.Concat(["guid", "sourceid", "id", "equipped", "included", "wirelesson",
            "extra", "notes", "notesColor", "discountedcost", "sortorder", "stolen", "gears"]).ToHashSet(StringComparer.Ordinal);
        var sourceFields = common.Concat(["id", "translate", "altpage", "nameonpage", "notes", "altnotes"])
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (row, allowed) in new[] { (saved, savedFields), (source, sourceFields) })
        {
            Need(!row.HasAttributes && row.Elements().GroupBy(e => e.Name).All(g => g.Count() == 1)
                && row.Nodes().All(n => n is XElement || n is XText text && string.IsNullOrWhiteSpace(text.Value))
                && row.DescendantsAndSelf().All(e => e.Name.Namespace == XNamespace.None
                    && !e.Nodes().OfType<XProcessingInstruction>().Any()), "armor-mod-shape", path);
            foreach (var field in row.Elements())
                Need(allowed.Contains(field.Name.LocalName), "armor-mod-field-unconsumed", path + "/" + field.Name.LocalName);
        }
        Need(owner.Rating >= 0 && Int(source, "maxrating", 0) >= owner.Rating
            && Int(saved, "maxrating", 0) == Int(source, "maxrating", 0), "armor-mod-rating", path);
        Need(owner.Extra.Length == 0 && !Flag(saved, "included", false), "armor-mod-selection-unconsumed", path);
        foreach (string field in new[] { "armor", "armorcapacity", "gearcapacity", "category", "avail", "cost" })
            Need(Text(saved, field, "") == Text(source, field, ""), "armor-mod-source-mismatch", path + "/" + field);
        bool stockSoftweave = IsStockSoftweave10793(owner);
        Need(Text(source, "armor") == "0" && (stockSoftweave || Text(source, "armorcapacity", "") is "" or "[0]")
            && Text(source, "gearcapacity", "") == "", "armor-mod-mechanic-unconsumed", path);
        foreach (string field in new[] { "bonus", "wirelessbonus", "gears" })
            Need(Empty3474(saved, field) && Empty3474(source, field), "armor-mod-mechanic-unconsumed", path + "/" + field);
        _ = Flag(saved, "wirelesson", false);
        _ = Flag(saved, "discountedcost", false);
        _ = Flag(saved, "stolen", false);
        // Availability and price are retained source metadata, not permission to
        // acquire a mod. Require the bounded literal branch understood here.
        if (stockSoftweave)
        {
            _ = StockSoftweaveCapacity10793(parent);
            Need(Node(parent.Saved, "armormods")!.Elements().Count(mod => Text(mod, "name") == Text(source, "name")) == 1,
                "softweave-duplicate-installation", path);
            return;
        }
        string availability = Text(source, "avail"), cost = Text(source, "cost");
        Need(int.TryParse(availability, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)
            && decimal.TryParse(cost, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal price)
            && price >= 0, "armor-mod-acquisition-expression-unconsumed", path);
    }
}
