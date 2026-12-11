using System.Xml.Linq;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    internal static void ReviewReflexesExclusion10801(XElement root, ICharacterSourceDataContext context,
        List<CharacterLegacyQualityRecovery10790.QualityChange> changes, List<CharacterSheetOwnerSource> receipts, List<Func<bool>> rechecks)
    {
        const string id = "fea9e769-5f2c-4bae-9610-56c0825e145a";
        if (!Flag(root, "created", false) || Text(root, "gameedition", "") != "SR5" || context is not ICharacterSheetOwnerSourceContext sources) return;
        var matches = (Node(root, "powers")?.Elements("power") ?? []).Where(p => Text(p, "id", "") == id || Text(p, "sourceid", "") == id).ToArray();
        if (matches is not [var saved] || new[] { "id", "sourceid" }.Any(f => Node(saved, f) is not null && Id(saved, f).ToString("D") != id)
            || !sources.TryResolveSheetOwnerSource("Power", Guid.Parse(id), out var receipt) || receipt is null) return;
        var source = Parse(receipt.SourceXml);
        var bonus = XElement.Parse("<bonus><disablequality>3564b678-7721-4a8d-ac79-1600cf92dc14</disablequality><initiativepass precedence=\"0\">Rating</initiativepass><specificattribute><name>REA</name><val>Rating</val></specificattribute></bonus>");
        int rating = Int(saved, "rating");
        if (rating is < 1 or > 3 || Text(saved, "name") != receipt.Name || Text(saved, "extra", "") != ""
            || Text(saved, "source") != receipt.SourceBook || !XNode.DeepEquals(Node(source, "bonus"), bonus)
            || !XNode.DeepEquals(Node(saved, "bonus"), bonus)) return;
        var owner = new Owner("Power", Id(saved, "guid"), Guid.Parse(id), saved, source, rating, "", true, "powers");
        var container = Node(root, "improvements");
        if (container is null || container.HasAttributes) return;
        var existing = container.Elements().Where(e => Text(e, "sourcename", "") == owner.Id.ToString("D")).ToArray();
        var expected = new[] {
            Improvement(owner, "", true, "InitiativeDice", "", rating, 0, 0, 0, 0, false, "", 1, "precedence0", ""),
            Improvement(owner, "", true, "Attribute", "REA", 0, rating, 0, 0, 0, false, "", 1, "", "") };
        if (!existing.Select(Key).Order(StringComparer.Ordinal).SequenceEqual(expected.Select(Key).Order(StringComparer.Ordinal))) return;
        const string excluded = "3564b678-7721-4a8d-ac79-1600cf92dc14";
        if (!sources.TryResolveSheetOwnerSource("Quality", Guid.Parse(excluded), out var excludedSource) || excludedSource is null) return;
        receipts.Add(receipt); receipts.Add(excludedSource);
        rechecks.Add(() => sources.TryResolveSheetOwnerSource("Power", Guid.Parse(id), out var final) && final == receipt
            && sources.TryResolveSheetOwnerSource("Quality", Guid.Parse(excluded), out var finalExcluded) && finalExcluded == excludedSource);
        changes.Add(new("Power exclusion effect", owner.Id, Guid.Parse(id), receipt.Name, receipt.SourceBook, Text(source, "page"),
            "The installed Improved Reflexes definition excludes " + excludedSource.Name + ", but the legacy save has no corresponding exclusion row. Its existing initiative and Reaction effects match and remain unchanged.",
            "Add only the installed exclusion of " + excludedSource.Name + " in this separate copy. Keep the paid power rating, power-point investment, initiative, Reaction and all other saved modifiers."));
        container.Add(Improvement(owner, "", true, "DisableQuality", excluded, 0, 0, 0, 0, 0, false, "", 1, "", ""));
    }
}
