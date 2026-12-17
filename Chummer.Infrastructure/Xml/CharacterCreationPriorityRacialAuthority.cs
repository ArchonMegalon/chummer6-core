using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

internal static class CharacterCreationPriorityRacialAuthority
{
    internal static CharacterCreationPrerequisiteAuthority Bind(CharacterCreationPrerequisiteAuthority original,
        XDocument metatypes, XElement[] qualities, string qualityDigest, IReadOnlyList<string> books)
    {
        var authority = BindOptions(original, metatypes, qualities, qualityDigest, books);
        return ReferenceEquals(authority, original) ? original : authority with
            { AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(authority) };
    }

    // Only the enclosing prerequisite projector publishes/digests this graph.
    internal static CharacterCreationPrerequisiteAuthority BindOptions(CharacterCreationPrerequisiteAuthority original,
        XDocument metatypes, XElement[] qualities, string qualityDigest, IReadOnlyList<string> books, string? sourceExecutionSchema = null,
        CharacterCreationMetatypeCatalogProjector.PriorityVariantProjection? priorityVariants = null)
    {
        if (!original.IsAuthoritative || original.Blockers.Count != 0) return original;
        if (metatypes.Root?.Elements("metatypes").ToArray() is not [var container] || container.HasAttributes) return original;
        priorityVariants ??= new(books, sourceExecutionSchema);
        var rows = container.Elements("metatype").ToArray();
        // Repeated racial grants are resolved against one immutable source
        // set, with the same books, empty selection and no gear for this call.
        var resolved = new Dictionary<string, CharacterCreationTalentQualitySource>(StringComparer.Ordinal);
        var declarations = new Dictionary<(string Parent, string? Variant),
            (CharacterCreationMetatypeOptionProjection Metatype, CharacterCreationTalentQualitySource[] Grants)>();
        foreach (string name in new[] { "Human", "Elf", "Ork", "Dwarf", "Troll" })
        {
            var matches = rows.Where(row => row.Element("name")?.Value == name).Take(2).ToArray();
            if (matches is not [var parent] || !Guid.TryParseExact(parent.Element("id")?.Value, "D", out var parentId)
                || rows.Count(row => Guid.TryParseExact(row.Element("id")?.Value, "D", out var id) && id == parentId) != 1) continue;
            if (CharacterCreationMetatypeCatalogProjector.TryProjectPriorityRacialOption(
                parent, books, out var metatype, sourceExecutionSchema)) AddDeclaration(metatype, parentId.ToString("D"), null);
            foreach (var child in parent.Element("metavariants")?.Elements("metavariant") ?? [])
            {
                string? variantId = child.Element("id")?.Value;
                if (variantId is not null && priorityVariants.TryProject(parent, variantId, out var variant))
                    AddDeclaration(variant, parentId.ToString("D"), variant.OptionId);
            }
        }

        void AddDeclaration(CharacterCreationMetatypeOptionProjection metatype, string parentId, string? variantId)
        {
            var blockers = new List<string>();
            var grants = new CharacterCreationTalentQualitySource[metatype.GrantedQualities.Count];
            for (int i = 0; i < grants.Length; i++)
            {
                string name = metatype.GrantedQualities[i].Name;
                if (!resolved.TryGetValue(name, out var grant))
                {
                    var found = CharacterCreationMagicResonanceAuthorityProjector.ResolveQualityReferences(
                        [(name, string.Empty)], qualities, [], qualityDigest, string.Empty, books, blockers);
                    if (blockers.Count != 0 || found.Length != 1) return;
                    resolved.Add(name, grant = found[0]);
                }
                grants[i] = grant;
            }
            if (grants.Select(source => (source.SourceId, source.ForcedSelection)).Distinct().Count() != grants.Length
                || grants.Where((source, index) => !string.Equals(
                    XElement.Parse(source.CanonicalSourceXml).Element("category")?.Value,
                    metatype.GrantedQualities[index].Polarity, StringComparison.OrdinalIgnoreCase)).Any()
                // This projection validates effects only. Persisted instance IDs
                // are derived later from the admitted finalization draft seed.
                || !CharacterCreationPriorityRacialQualities.TryProject(grants, qualityDigest, out _,
                    CharacterCreationPriorityRacialQualities.VariantGrantContext(metatype))) return;
            declarations.Add((parentId, variantId), (metatype, grants));
        }
        if (declarations.Count == 0) return original;
        var authority = original with
        {
            Options = original.Options.Select(priority => priority with
            {
                HeritageOptions = priority.HeritageOptions.Select(option =>
                {
                    bool variant = option.MetavariantSourceId is not null;
                    // A variant's signed cost belongs to this priority child;
                    // the catalog's Karma-method price must never replace it.
                    if (option.Kind != (variant ? CharacterCreationPriorityChildKinds.Metavariant : CharacterCreationPriorityChildKinds.Metatype)
                        // Retain the source cost. Never offer an unsupported credit as a purchase.
                        || option.KarmaCost < 0 || !variant && option.MetavariantName is not null
                        || !declarations.TryGetValue((option.MetatypeSourceId, option.MetavariantSourceId), out var declaration)
                        || option.Blockers.Count != 1
                        || option.Blockers[0] != CharacterCreationPrerequisiteBlockers.HeritageSelectionUnsupported)
                        return option;
                    var metatype = declaration.Metatype;
                    if (option.MetatypeName != (variant ? metatype.ParentMetatypeLabel : metatype.Label)
                        || variant && option.MetavariantName != metatype.Label || option.HalvesNormalAttributePoints
                        || !option.Attributes.SequenceEqual(metatype.Attributes) || option.Movement != metatype.Movement)
                        return option;
                    return option with { IsEnabled = true, Blockers = [], RacialQualitySources = declaration.Grants,
                        RacialGrantMetatype = CharacterCreationPriorityRacialQualities.VariantGrantContext(metatype),
                        BaseBonuses = metatype.BaseBonuses };
                }).ToArray()
            }).ToArray(),
            AuthorityDigest = string.Empty
        };
        return authority;
    }
}
