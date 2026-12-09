using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public static partial class CharacterCurrentRuleEnvironmentConsumers
{
    // Both species must pass their exact current source/owner compiler before
    // these natural values can enter the native magic policy. Species identity
    // alone never grants an attribute value or admits a saved improvement.
    private static bool UsesSourceBackedMagicAttributes10774(CharacterCreationMetatypeOptionProjection metatype)
        => CharacterCreationLifeModulePixie9115.IsPixie(metatype)
            || metatype.OptionId == CharacterCreationSasquatch10724.MetatypeId;

    private static bool TryValidateSourceBackedNaturalAttributeSources10774(
        CharacterCurrentRuleEnvironmentContext current, XElement root,
        ICharacterSourceDataContext source, CurrentCareerEffects1960? careerEffects)
    {
        if (careerEffects is null || !UsesSourceBackedMagicAttributes10774(careerEffects.Metatype))
            return false;
        RequireTalents1949(ReferenceEquals(root, careerEffects.Graph)
            && SourceBackedMagicAttributeAuthority10774.Create(current, root, source) is not null,
            "current-source-backed-natural-attribute-authority-unavailable");
        return true;
    }

    // An in-process proof of the real current compiler's natural values, not a
    // caller-provided total or a flag permitting arbitrary Attribute effects.
    internal sealed class SourceBackedMagicAttributeAuthority10774
    {
        private readonly CharacterCurrentRuleEnvironmentContext _current;
        private readonly XElement _graph;
        private readonly ICharacterSourceDataContext _source;
        private readonly string _xml;
        private readonly IReadOnlyDictionary<string, int> _values;

        private SourceBackedMagicAttributeAuthority10774(CharacterCurrentRuleEnvironmentContext current,
            XElement graph, ICharacterSourceDataContext source, IReadOnlyDictionary<string, int> values)
        {
            _current = current; _graph = graph; _source = source;
            _xml = graph.ToString(SaveOptions.DisableFormatting); _values = values;
        }

        internal static SourceBackedMagicAttributeAuthority10774? Create(CharacterCurrentRuleEnvironmentContext current,
            XElement graph, ICharacterSourceDataContext source)
        {
            if (current.Stage != CharacterCurrentRuleStage.Career || !UsesNativeMethods1958(current)
                || !current.IsUnchanged) return null;
            var blockers = new List<string>();
            var selected = CompileCurrentCareerEffects1960(current, source, blockers);
            if (selected is null || !UsesSourceBackedMagicAttributes10774(selected.Metatype)
                || !XNode.DeepEquals(graph, selected.Graph)
                || !source.TryResolveCreationAttributePolicy(out var policy) || policy is null) return null;
            var attributes = EvaluateCareerAttributes1960(current, source, policy, blockers);
            if (blockers.Count != 0 || !current.IsUnchanged
                || new[] { "BOD", "AGI", "REA", "STR", "CHA", "INT", "LOG", "WIL", "EDG", "MAG" }
                    .Any(name => !attributes.Any(row => row.Identity.Abbreviation == name))) return null;
            var values = attributes.ToDictionary(row => row.Identity.Abbreviation, row => row.EffectiveValue,
                StringComparer.Ordinal);
            // The canonical evaluator above also checks every disabled row's
            // source bounds, zero allocation and saved total before omitting its
            // advancement quote. Keep those actual zero values for expressions.
            foreach (var row in graph.Elements("attributes").Elements("attribute"))
            {
                string name = row.Element("name")?.Value ?? "";
                if (name is "RES" or "DEP" && !values.ContainsKey(name)
                    && row.Element("base")?.Value == "0" && row.Element("karma")?.Value == "0"
                    && row.Element("metatypemin")?.Value == "0" && row.Element("metatypemax")?.Value == "0")
                    values.Add(name, 0);
            }
            return new(current, graph, source, values);
        }

        internal bool Matches(CharacterCurrentRuleEnvironmentContext current, XElement graph,
            ICharacterSourceDataContext source)
            => ReferenceEquals(current, _current) && ReferenceEquals(source, _source) && MatchesGraph(graph);

        private bool MatchesGraph(XElement graph) => ReferenceEquals(graph, _graph) && _current.IsUnchanged
            && graph.ToString(SaveOptions.DisableFormatting) == _xml;

        internal int Natural(XElement graph, string name)
        {
            if (!MatchesGraph(graph) || !_values.TryGetValue(name, out int value))
                throw new InvalidDataException("current-talents-current-source-backed-natural-authority-changed");
            return value;
        }
    }
}
