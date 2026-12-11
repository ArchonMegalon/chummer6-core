using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    // A scalar tradition has no instance or source GUID in the save. Its owner record
    // exists only after the retained catalog, drain, and spirit choices have matched.
    internal Guid? GetVerifiedLegacyTraditionSourceId(XElement saved)
    {
        var tradition = owners.SingleOrDefault(owner => owner.Kind == "Tradition" && owner.Id == Guid.Empty);
        return tradition is not null && XNode.DeepEquals(tradition.Saved, saved) ? tradition.SourceId : null;
    }

    private void ValidateLegacyTradition10799(XElement saved, XElement projected, XElement source)
    {
        const string path = "tradition";
        Need(Text(root, "gameedition", "") == "SR5" && !saved.HasAttributes
            && saved.Nodes().All(n => n is XText) && saved.Value.Length > 0
            && saved.Value == saved.Value.Trim() && saved.Value == Text(source, "name")
            && Id(source, "id") != CharacterTraditionNameRules.CustomMagicalTraditionSourceId,
            "tradition-legacy-identity-unconsumed", path);
        Need(Text(root, "stream", "").Length == 0 && Text(root, "traditionname", "").Length == 0,
            "tradition-legacy-choice-unconsumed", path);
        string expression = Text(source, "drain");
        // LegacyLoad braces attribute names. Compare only these two exact source
        // spellings; never evaluate, default, or replace a saved drain expression.
        string legacyExpression = expression;
        foreach (string attribute in new[] { "BOD", "AGI", "REA", "STR", "CHA", "INT", "LOG", "WIL", "MAG", "MAGAdept", "RES", "EDG", "DEP" })
            legacyExpression = legacyExpression.Replace("{" + attribute + "}", attribute, StringComparison.Ordinal);
        string savedDrain = Text(root, "traditiondrain");
        Need(savedDrain == expression || savedDrain == legacyExpression,
            "tradition-legacy-drain-source-mismatch", path);
        foreach (string field in new[] { "spiritcombat", "spiritdetection", "spirithealth", "spiritillusion", "spiritmanipulation" })
            Need(Text(root, field, "") is "" || Text(root, field) == Text(projected, field),
                "tradition-legacy-spirit-source-mismatch", path + "/" + field);
    }
}
