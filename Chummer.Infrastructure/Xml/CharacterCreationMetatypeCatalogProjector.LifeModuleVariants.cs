using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

internal static partial class CharacterCreationMetatypeCatalogProjector
{
    internal static bool TryProjectPriorityVariant(XElement parent, string variantId, IReadOnlyList<string> books,
        out CharacterCreationMetatypeOptionProjection option, string? sourceExecutionSchema = null)
    {
        option = null!;
        if (!TryProjectPriorityVariantParent(parent, books, out var parentOption, sourceExecutionSchema)
            || !Guid.TryParseExact(variantId, "D", out var id) || id == Guid.Empty) return false;
        return TryProjectPriorityVariant(parent, parentOption, id, books, out option, sourceExecutionSchema);
    }

    private static bool TryProjectPriorityVariantParent(XElement parent, IReadOnlyList<string> books,
        out CharacterCreationMetatypeOptionProjection parentOption, string? sourceExecutionSchema)
    {
        bool validParent = Read(parent, "name") == "Human"
            ? TryProjectCurrentOption(parent, 1, 1, books, out parentOption, sourceExecutionSchema)
            : TryProjectPriorityRacialOption(parent, books, out parentOption, sourceExecutionSchema);
        // TryProjectOption already validated every locator, including duplicate
        // IDs/names. Retain the container admission check before reusing them.
        return validParent && parentOption.IsEnabled && parentOption.Blockers.Count == 0
            && parent.Elements("metavariants").ToArray() is [var container] && !container.HasAttributes;
    }

    private static bool TryProjectPriorityVariant(XElement parent, CharacterCreationMetatypeOptionProjection parentOption,
        Guid id, IReadOnlyList<string> books, out CharacterCreationMetatypeOptionProjection option,
        string? sourceExecutionSchema)
    {
        option = null!;
        string canonicalId = id.ToString("D");
        var locator = parentOption.ExcludedMetavariants.SingleOrDefault(item => item.OptionId == canonicalId);
        if (locator is null || !TryProjectNestedVariant(parent, parentOption, locator, 1, 1, books,
                out var candidate, sourceExecutionSchema)
            || !candidate.IsEnabled || candidate.Blockers.Count != 0) return false;
        option = candidate;
        return true;
    }

    // Private parsed facts for one read-only prerequisite projection. The same
    // retained trees, books and schema feed heritage fields, quality collection
    // and racial binding. Never retain this object on a resolver/context or
    // expose its mutable collections as a caller-owned authority.
    internal sealed class PriorityVariantProjection(IReadOnlyList<string> books, string? sourceExecutionSchema)
    {
        private readonly Dictionary<XElement, Family?> _families = new(ReferenceEqualityComparer.Instance);

        internal bool TryProject(XElement parent, string variantId, out CharacterCreationMetatypeOptionProjection option)
        {
            option = null!;
            if (!_families.TryGetValue(parent, out var family))
            {
                family = TryProjectPriorityVariantParent(parent, books, out var parentOption, sourceExecutionSchema)
                    ? new Family(parentOption) : null;
                _families.Add(parent, family);
            }
            if (family is null || !Guid.TryParseExact(variantId, "D", out var id) || id == Guid.Empty) return false;
            if (!family.Variants.TryGetValue(id, out var projected))
            {
                projected = TryProjectPriorityVariant(parent, family.Parent, id, books, out var candidate,
                    sourceExecutionSchema) ? candidate : null;
                family.Variants.Add(id, projected);
            }
            option = projected!;
            return projected is not null;
        }

        private sealed class Family(CharacterCreationMetatypeOptionProjection parent)
        {
            internal CharacterCreationMetatypeOptionProjection Parent { get; } = parent;
            internal Dictionary<Guid, CharacterCreationMetatypeOptionProjection?> Variants { get; } = new();
        }
    }

    // Enumerate the actual nested source, including unsupported rows. Never consult
    // a private inventory, flatten global children, or inherit a parent's bonuses.
    internal static CharacterCreationMetatypeCatalogAuthority ProjectLifeModuleVariants(
        XDocument document, CharacterCreationMetatypeCatalogAuthority catalog, string? schema,
        bool careerCondition5497 = false)
    {
        if (!catalog.IsAuthoritative || catalog.SourceContext.MetatypeKarmaMultiplier is not int multiplier
            || catalog.SourceContext.MinimumInitiativeDiceFallback is not int dice) return catalog;
        var variants = new List<CharacterCreationMetatypeOptionProjection>();
        foreach (var parent in catalog.Options.Where(option => option.OptionId is HumanId or ElfId or OrkId or DwarfId or TrollId))
        {
            var parents = document.Root?.Element("metatypes")?.Elements("metatype")
                .Where(row => Read(row, "id") == parent.OptionId && Read(row, "name") == parent.Label).ToArray();
            if (parents is not [var source]) return Blocked(catalog.SourceContext, CharacterCreationMetatypeCatalogBlockers.BaseEntryInvalid);
            var containers = source.Elements("metavariants").ToArray();
            if (containers.Length == 0) continue;
            if (containers is not [var container] || container.HasAttributes
                || !TryReadMetavariants(source, parent.OptionId, out var locators))
                return Blocked(catalog.SourceContext, CharacterCreationMetatypeCatalogBlockers.BaseEntryDuplicate);
            foreach (var locator in locators)
            {
                string anchor = $"metatypes.xml#metatype:{parent.OptionId}/metavariant:{locator.OptionId}";
                if (TryProjectNestedVariant(source, parent, locator, multiplier, dice,
                    catalog.SourceContext.EnabledSourcebooks, out var projected, schema, careerCondition5497))
                {
                    variants.Add(projected);
                    continue;
                }
                variants.Add(new(locator.OptionId, locator.Label, "Metavariant", locator.SourceBook ?? string.Empty,
                    locator.SourcePage ?? 0, 0, 0, [], new(0, 0, 0, 0),
                    CharacterCreationMetatypeMovementProjection.Unavailable, [], [], false,
                    new[] { CharacterCreationMetatypeCatalogBlockers.MetavariantUnsupported }
                        .Concat(parent.IsEnabled ? [] : parent.Blockers).Distinct(StringComparer.Ordinal).ToArray(),
                    [$"metatypes.xml#metatype:{parent.OptionId}", anchor])
                {
                    MetatypeIdentity = new(parent.OptionId, locator.OptionId),
                    ParentMetatypeLabel = parent.Label, ParentMetatypeCategory = parent.Category
                });
            }
        }
        return catalog with { MetavariantOptions = variants.Count == 0 ? null : variants.ToArray() };
    }

    private static bool TryProjectNestedVariant(XElement source, CharacterCreationMetatypeOptionProjection parent,
        CharacterCreationMetatypeExcludedChoice locator, int multiplier, int dice, IReadOnlyList<string> books,
        out CharacterCreationMetatypeOptionProjection option, string? schema, bool careerCondition5497 = false)
    {
        option = null!;
        var rows = source.Element("metavariants")?.Elements("metavariant")
            .Where(item => string.Equals(Read(item, "id"), locator.OptionId, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (rows is not [var row] || Read(row, "category") != "Metavariant"
            || row.DescendantsAndSelf().Any(node => node.Name.Namespace != XNamespace.None
                || node.Nodes().Any(child => child is not XElement && child is not XComment
                    && (child is not XText text || text.GetType() != typeof(XText)))
                || node.HasElements && node.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)))
            || row.Elements().Any(field => !SupportedBaseFields.Contains(field.Name.LocalName)
                && !(schema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4 && field.Name == "initiativedice")
                || field.Name == "metavariants")
            || row.Elements().GroupBy(field => field.Name).Any(group => group.Count() != 1)) return false;
        var effective = new XElement(row);
        var movementAnchors = new List<string>();
        // Only movement falls back per field. Child ranges, Karma, qualities and
        // bonuses never inherit parent effects; an absent/empty child bonus is valid.
        foreach (string field in new[] { "movement", "walk", "run", "sprint" })
            if (!effective.Elements(field).Any() && source.Element(field) is { } fallback)
            {
                effective.Add(new XElement(fallback));
                movementAnchors.Add($"metatypes.xml#metatype:{parent.OptionId}/{field}");
            }
        if (!effective.Elements("bonus").Any()) effective.Add(new XElement("bonus"));
        if (!TryProjectOption(effective, locator.OptionId, locator.Label, multiplier, dice, books,
            effective.Element("bonus")!.HasElements, out var projected, schema, careerCondition5497, metavariant: true)) return false;
        string anchor = $"metatypes.xml#metatype:{parent.OptionId}/metavariant:{locator.OptionId}";
        string oldAnchor = $"metatypes.xml#metatype:{locator.OptionId}";
        option = projected with
        {
            MetatypeIdentity = new(parent.OptionId, locator.OptionId),
            ParentMetatypeLabel = parent.Label, ParentMetatypeCategory = parent.Category,
            IsEnabled = parent.IsEnabled && projected.IsEnabled,
            Blockers = projected.Blockers.Concat(parent.IsEnabled ? [] : parent.Blockers).Distinct(StringComparer.Ordinal).ToArray(),
            SourceAnchorIds = new[] { $"metatypes.xml#metatype:{parent.OptionId}", anchor }.Concat(movementAnchors).ToArray(),
            GrantedQualities = projected.GrantedQualities.Select(quality => quality with
            { SourceAnchorIds = quality.SourceAnchorIds.Select(value => value.Replace(oldAnchor, anchor, StringComparison.Ordinal)).ToArray() }).ToArray()
        };
        return true;
    }
}
