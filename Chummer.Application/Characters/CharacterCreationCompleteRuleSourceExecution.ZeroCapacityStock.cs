using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterCreationCompleteRuleSourceExecution
{
    private string? compiledZeroCapacityGear;
    private string? compiledPersonaQualities;

    // Only the canonical private compiler calls this after all talent/stock
    // owners are present. Rebuild every priced source item; saved zeroes alone
    // never establish absence of capacity consumption.
    internal void ObserveCompiledZeroCapacityGear(XElement graph, IReadOnlyList<CharacterCreationGearLine> lines)
    {
        compiledZeroCapacityGear = null;
        compiledPersonaQualities = null;
        if (!original.MatchesInputs(Inputs.SnapshotDigest) || graph.Name != "character" || graph.Elements("gears").Count() != 1) return;
        var gear = graph.Element("gears")!;
        var rows = gear.Elements().ToArray();
        if (rows.Any(row => row.Name != "gear")) return;
        // A Technomancer's Living Persona is granted, never a priced line.
        // Match it by compiler custody before accounting for all purchases.
        if (rows.Length != lines.Count)
        {
            if (Inputs.Magic.SelectedTalent.Kind != CharacterCreationMagicResonanceKinds.Technomancer
                || rows.Length != lines.Count + 1
                || graph.Elements("qualities").ToArray() is not [var qualities]
                || rows.Where(row => CharacterCreationAwakenedLegacyProjector.IsCompiledPersonaGrant(graph, row))
                    .ToArray() is not [var persona]) return;
            compiledPersonaQualities = CharacterCreationOwnedGearGraph1233.GraphDigest(qualities);
            rows = rows.Where(row => row != persona).ToArray();
        }
        if (lines.Select(row => row.SourceId).Distinct().Count() != lines.Count) return;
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

    internal bool HasCompiledLivingPersona(XElement graph)
        => compiledPersonaQualities is not null && TryReadCompiledZeroCapacityGear(graph, out _);

    internal bool TryReadCompiledZeroCapacityGear(XElement graph, out IReadOnlySet<XElement> targets)
    {
        targets = new HashSet<XElement>();
        if (compiledZeroCapacityGear is null || graph.Elements("gears").Count() != 1
            || CharacterCreationOwnedGearGraph1233.GraphDigest(graph.Element("gears")!) != compiledZeroCapacityGear
            || compiledPersonaQualities is not null
                && (graph.Elements("qualities").ToArray() is not [var qualities]
                    || CharacterCreationOwnedGearGraph1233.GraphDigest(qualities) != compiledPersonaQualities)) return false;
        targets = graph.Element("gears")!.Descendants("gear").ToHashSet();
        return true;
    }
}
