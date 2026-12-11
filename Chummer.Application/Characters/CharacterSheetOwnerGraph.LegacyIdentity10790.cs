using System.Xml.Linq;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private Guid ReadSavedSourceIdentity10790(string kind, XElement saved, string path)
    {
        // A present modern identity must validate; never repair malformed IDs by name.
        if (Node(saved, "sourceid") is not null)
        {
            Guid current = Id(saved, "sourceid");
            if (Node(saved, "id") is not null)
                Need(Id(saved, "id") == current, "conflicting-owner-source-identity", path);
            return current;
        }

        // Native Load/GetNode resolves older saves against their canonical catalog
        // name. Require the current source context's unique, enabled, amended row;
        // neither an instance guid nor saved effects can supply source authority.
        // Keep this compatibility read restricted to the ordinary saved domains.
        Need(kind is "Quality" or "Power" or "Gear" or "Spell" or "ArmorMod" or "WeaponAccessory" or "Vehicle", "missing-field", "sourceid");
        // Older saves can retain the catalog key as id. It disambiguates renamed
        // and same-name rows; ResolveSource still admits its exact kind/book and
        // full current source receipt. The instance identity remains guid.
        if (Node(saved, "id") is not null) return Id(saved, "id");
        string name = Text(saved, "name"), book = Text(saved, "source");
        CharacterSheetOwnerSource? receipt = null;
        Need(name.Length > 0 && name == name.Trim() && sources is not null
            && sources.TryResolveSheetNamedSource(kind, name, out receipt) && receipt is not null,
            "legacy-owner-source-unavailable", path);
        var bound = receipt!;
        Need(bound.Kind == kind && bound.Name == name && bound.SourceBook == book
            && bound.SourceId != Guid.Empty, "owner-source-identity", path);
        // ResolveSource immediately authenticates the full receipt and records its
        // source/policy digests. Recheck the unique name too: later ambiguity fails.
        checks.Add(() => sources!.TryResolveSheetNamedSource(kind, name, out var final) && final == bound);
        return bound.SourceId;
    }
}
