using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    // Internal compiler state only; no saved boolean or display name confers
    // this identity, and no mutation/creation capability is issued.
    internal bool ImportedArtificialIntelligence10863 { get; private set; }

    private void ObserveImportedArtificialIntelligence10863(XElement metatype)
    {
        if (!Flag(root, "depenabled", false)) return;
        Need(Flag(root, "created", false), "ai-fresh-creation-unconsumed", "created");
        Need(!Flag(root, "magenabled", false) && !Flag(root, "resenabled", false)
            && !Flag(root, "adept", false) && !Flag(root, "magician", false)
            && !Flag(root, "technomancer", false), "ai-talent-conflict", "depenabled");
        var attributes = Node(root, "attributes");
        Need(attributes is not null && !attributes.HasAttributes
            && attributes.Elements().All(a => a.Name == "attribute"), "ai-attribute-shape", "attributes");
        foreach (string name in new[] { "BOD", "AGI", "REA", "STR" })
        {
            string key = name.ToLowerInvariant();
            var rows = attributes!.Elements("attribute").Where(a => Text(a, "name") == name).ToArray();
            Need(rows is [_] && !rows[0].HasAttributes, "ai-physical-attribute-identity", "attributes/" + name);
            var row = rows[0];
            Need(Int(metatype, key + "min") == 0 && Int(metatype, key + "max") == 0 && Int(metatype, key + "aug") == 0
                && Int(row, "metatypemin") == 0 && Int(row, "metatypemax") == 0 && Int(row, "metatypeaugmax") == 0
                && Int(row, "base") == 0 && Int(row, "karma") == 0 && Text(row, "metatypecategory", "Standard") == "Standard",
                "ai-physical-source-range", "attributes/" + name);
        }
        // The metatype comes from the selected source context. Its bonus must
        // grant DEP; Compile still reconciles every saved improvement row.
        Need(Node(metatype, "bonus")?.Elements("enableattribute").Any(n => Text(n, "name") == "DEP") == true,
            "ai-depth-source-grant-required", "metatype/bonus");
        ImportedArtificialIntelligence10863 = true;
    }

    private void CompileImportedDepth10863(XElement metatype, XElement settings)
    {
        // Implanted/essence-loss AI and grade history need their own domain.
        Need(ware.Count == 0 && Int(root, "initiategrade", 0) == 0 && Int(root, "submersiongrade", 0) == 0
            && !expected.Any(e => Text(e, "improvementsource", "") is "EssenceLoss" or "EssenceLossChargen"
                || Text(e, "improvementttype") is "ReplaceAttribute" or "Essence" or "EssencePenalty" or "DepthPenalty"),
            "ai-depth-loss-or-replacement-unconsumed", "attributes/DEP");
        int min = Int(metatype, "depmin"), max = Int(metatype, "depmax"), aug = Int(metatype, "depaug");
        var rows = Node(root, "attributes")!.Elements("attribute").Where(a => Text(a, "name") == "DEP").ToArray();
        Need(rows is [_] && !rows[0].HasAttributes, "ai-depth-attribute-identity", "attributes/DEP");
        var row = rows[0];
        Need(min >= 1 && max >= min && aug >= max && Int(row, "metatypemin") == min
            && Int(row, "metatypemax") == max && Int(row, "metatypeaugmax") == aug
            && Text(row, "metatypecategory", "Standard") == "Standard", "ai-depth-source-range", "attributes/DEP");
        int allocated = Int(row, "base"), karma = Int(row, "karma");
        var native = Attribute("DEP", min, max, aug, allocated, karma, Flag(settings, "unclampattributeminimum", false));
        Need(allocated >= 0 && karma >= 0 && (long)min + allocated + karma <= native.Maximum && native.Current > 0,
            "ai-depth-allocation-range", "attributes/DEP");
        SpecialAttributes = [new CharacterSheetAttributeValue("DEP", native.Current) { Unaugmented = native.Value,
            AllocatedBase = allocated, AllocatedKarma = karma, AugmentedModifier = native.Current - native.Value }];
    }
}
