using System.Xml.Linq;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    // Source-bound existing inventory, not a license purchase or legal-status claim.
    // Only the actual Fake License -> Fake SIN branch is implemented here.
    private bool FakeLicensePrerequisite10801(Owner owner)
    {
        if (owner.Kind != "Gear" || owner.SourceId != Guid.Parse("8a16bbb2-8028-4c74-b22b-7aad9d001073")
            || owner.Saved.Parent?.Name != "children" || !Empty3474(owner.Source, "forbidden")) return false;
        var required = Node(owner.Source, "required");
        var expected = XElement.Parse("<required><geardetails><OR><category>Custom</category><name>Fake SIN</name><name>Credstick, Fake (2050)</name><name>Credstick, Standard (2050)</name></OR></geardetails></required>");
        if (required is null || !XNode.DeepEquals(Parse(required.ToString(SaveOptions.DisableFormatting)), expected)) return false;
        var parent = owners.SingleOrDefault(o => ReferenceEquals(o.Saved, owner.Saved.Parent.Parent));
        return parent is not null && parent.Kind == "Gear"
            && parent.SourceId == Guid.Parse("0c800bca-e6ff-475b-a014-c2069f5e364c")
            && Text(parent.Source, "name") == "Fake SIN" && Text(parent.Source, "category") == "ID/Credsticks"
            && parent.Source.Elements("addoncategory").Any(n => !n.HasAttributes && !n.HasElements && n.Value == "ID/Credsticks");
    }
}
