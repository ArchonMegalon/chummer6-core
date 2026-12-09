using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using D = Chummer.Application.Characters.CharacterCreationSourceOperationDisposition;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    internal static CharacterCreationSpellCategorySource8908? BindSpellCategory8908(
        XElement spell, ICharacterSheetOwnerSourceContext context)
    {
        if (!context.TryResolveSheetSpellCategory((string?)spell.Element("category") ?? string.Empty, out var category)
            || category is null
            || !CharacterCreationSpellCategoryRules8908.TrySelect(spell, XElement.Parse(category.SourceXml),
                false, false, out var selected)
            || !context.TryResolveSheetNamedSource("Skill", selected!.Skill, out var skill) || skill is null) return null;
        var source = new CharacterCreationSpellCategorySource8908(category.SourceXml, category.CatalogDigest,
            skill.SourceXml, skill.CatalogDigest, skill.CustomDataDigest);
        return CharacterCreationSpellCategoryRules8908.TryResolve(spell, source, false, false, out _) ? source : null;
    }

    private sealed partial class SourceDataContext
    {
        private CharacterCreationSpellCategorySource8908? ResolveCreationSpellCategory8908(XElement spell)
        {
            using var read = _sourceInputs.Enter();
            // Existing sheet source readers reject ambiguous identities and
            // unsupported category amendments; never fall back to bundled data.
            if (_sourceInputs.HasSourceDrift) return null;
            var source = BindSpellCategory8908(spell, this);
            return _sourceInputs.HasSourceDrift ? null : source;
        }

        private void ConsumeSpellCategories8908(XElement categories,
            CharacterCreationCompiledSourceEffect[] active, SourceScopeLedger ledger)
        {
            var rows = categories.Elements().ToArray();
            if (rows.Any(row => !CharacterCreationSpellCategoryRules8908.IsCategory(row))
                || rows.Select(row => row.Value).Distinct(StringComparer.Ordinal).Count() != rows.Length) return;
            // Re-project from the same retained Core-selected catalog. Its node
            // digest already binds the complete spells input, including categories.
            // Do not enrich the persisted catalog: that would invalidate authentic
            // manual drafts even when their authoritative inputs are unchanged.
            if (!TryResolveCreationMagicResonanceAuthority(out var authority)
                || !authority.IsAuthoritative) return;
            var uses = new List<SpellCategoryUse8908>();
            foreach (var effect in active)
            {
                var options = authority.Spells.Where(option => option.Identity == effect.Source.Identity).ToArray();
                if (options is not [var option]
                    || !CharacterCreationMagicResonanceFinalizationRules.TryProjectOption(option, 1, out var projected)
                    || projected is null || effect.ProjectionDigest != projected.ProjectionDigest
                    || effect.SourceXml != NormalizeSource(XElement.Parse(projected.CanonicalSourceXml))) return;
                var current = ResolveCreationSpellCategory8908(XElement.Parse(effect.SourceXml));
                if (!TryObserveSpellCategory8908(effect, current, out var selection)
                    || rows.SingleOrDefault(row => row.Value == selection!.Category) is not { } category
                    || NormalizeSource(category) != NormalizeSource(XElement.Parse(current!.CategoryXml))) return;
                uses.Add(new(effect.SourceId, effect.ProjectionDigest, selection!,
                    CharacterCreationFinalizationDigest.Compute(current)));
            }
            if (_sourceInputs.HasSourceDrift) return;
            ledger.Node(categories, D.Structural, "spell-category-domain");
            foreach (var row in rows)
            {
                var selected = uses.Where(use => use.Selection.Category == row.Value).ToArray();
                if (selected.Length == 0)
                    ledger.Tree(row, D.NotSelected, new { Category = row.Value, ActualSpellSelections = uses.ToArray() });
                else ledger.SpellCategory8908(row, selected);
            }
        }
    }

    // This observes the emitted ordinary spell; it never adds category fallback
    // to saved useskill (which would incorrectly override subsequent casting modes).
    // Called only after the ledger has rebound the option to the retained catalog.
    private static bool TryObserveSpellCategory8908(CharacterCreationCompiledSourceEffect effect,
        CharacterCreationSpellCategorySource8908? current,
        out CharacterCreationSpellCategorySelection8908? selection)
    {
        selection = null;
        if (effect.Scope != "spells" || current is null
            || effect.ProjectionDigest != CharacterCreationMagicResonanceFinalizationRules.ComputeOptionProjectionDigest(effect.Source))
            return false;
        XElement spell = XElement.Parse(effect.SourceXml), saved = XElement.Parse(effect.EffectXml);
        bool Exactly(string field, string value) => saved.Elements(field).ToArray() is [var row]
            && !row.HasAttributes && !row.HasElements && row.Value == value;
        return saved.Name == "spell" && effect.Source.Category == (string?)spell.Element("category")
            && Exactly("sourceid", effect.SourceId)
            && Exactly("category", (string?)spell.Element("category") ?? string.Empty)
            && Exactly("type", (string?)spell.Element("type") ?? string.Empty)
            && Exactly("useskill", (string?)spell.Element("useskill") ?? string.Empty)
            && Exactly("alchemical", "False") && Exactly("barehandedadept", "False")
            && CharacterCreationSpellCategoryRules8908.TryResolve(spell, current, false, false, out selection);
    }

    private sealed record SpellCategoryUse8908(string SourceId, string ProjectionDigest,
        CharacterCreationSpellCategorySelection8908 Selection, string CurrentSourceDigest);

    private sealed partial class SourceScopeLedger
    {
        internal void SpellCategory8908(XElement row, SpellCategoryUse8908[] uses)
        {
            Consume(new XObject[] { row }.Concat(row.Nodes()), D.SelectorEvaluated,
                new { Category = row.Value, ActualSpellSelections = uses });
            foreach (var attribute in row.Attributes())
            {
                var consumers = uses.Where(use => use.Selection.CategoryAttribute == attribute.Name.LocalName).ToArray();
                // Negative evidence is specific to the observed casting modes
                // and explicit overrides, including every active selected spell.
                Consume([attribute], consumers.Length == 0 ? D.NotSelected : D.Compiled,
                    new { Attribute = attribute.Name.LocalName, Consumers = consumers, ActualSpellSelections = uses });
            }
        }
    }
}
