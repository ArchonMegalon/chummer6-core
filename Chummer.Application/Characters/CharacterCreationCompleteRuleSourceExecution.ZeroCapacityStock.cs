using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterCreationCompleteRuleSourceExecution
{
    private string? compiledZeroCapacityGear;

    // Only the canonical private compiler calls this after all talent/stock
    // owners are present. Rebuild every priced source item; saved zeroes alone
    // never establish absence of capacity consumption.
    internal void ObserveCompiledZeroCapacityGear(XElement graph, IReadOnlyList<CharacterCreationGearLine> lines)
    {
        compiledZeroCapacityGear = null;
        if (!original.MatchesInputs(Inputs.SnapshotDigest) || graph.Name != "character" || graph.Elements("gears").Count() != 1) return;
        var gear = graph.Element("gears")!;
        var rows = gear.Elements().ToArray();
        if (rows.Length != lines.Count || rows.Any(row => row.Name != "gear")) return;
        foreach (var line in lines)
        {
            var matches = rows.Where(row => (string?)row.Element("sourceid") == line.SourceId.ToString("D")).ToArray();
            if (matches is not [var saved] || line.Focus is not null
                || !CharacterCreationLegacySourceProjector.TryBuildGear(line, requestDigest, out var expected)) return;
            if (line.IncludedSources is { Count: > 0 })
            {
                if (!CharacterCreationLegacySourceProjector.IsZeroCapacityIncludedStock(line.SourceNodeXml!,
                    line.IncludedSources.Select(source => XElement.Parse(source.SourceNodeXml)), saved)) return;
            }
            else
            {
                // A retained ordinary item keeps its original instance ID.
                expected.SetElementValue("guid", (string?)saved.Element("guid"));
                if (!CharacterCreationOwnedGearGraph1233.SameStructure1277(expected, saved)
                    || !ZeroCapacityDeclaration(expected, "capacity")) return;
            }
        }
        compiledZeroCapacityGear = CharacterCreationOwnedGearGraph1233.GraphDigest(gear);
    }

    private static bool ZeroCapacityDeclaration(XElement gear, string field)
        => ((string?)gear.Element(field) ?? "") is "" or "0" or "[0]";

    internal bool TryReadCompiledZeroCapacityGear(XElement graph, out IReadOnlySet<XElement> targets)
    {
        targets = new HashSet<XElement>();
        if (compiledZeroCapacityGear is null || graph.Elements("gears").Count() != 1
            || CharacterCreationOwnedGearGraph1233.GraphDigest(graph.Element("gears")!) != compiledZeroCapacityGear) return false;
        targets = graph.Element("gears")!.Descendants("gear").ToHashSet();
        return true;
    }
}
