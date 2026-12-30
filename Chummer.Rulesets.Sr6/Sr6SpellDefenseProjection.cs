using System.Xml;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;

namespace Chummer.Rulesets.Sr6;

/// <summary>Combat spell baselines from persisted SR6 effective attributes.
/// Saved values are observations, not authority to execute effects or mutations.</summary>
public static class Sr6SpellDefenseProjection
{
    public static CharacterSpellDefenseSection Parse(CharacterDocument document)
    {
        var root = Sr6SheetDerivedProjection.ReadRoot(document.Content);
        string? edition = CharacterXmlEditionResolver.Resolve(root, allowEmptyEdition: true);
        string? authority = RulesetDefaults.NormalizeOptional(document.ProjectionRulesetId);
        if ((authority is not null && authority != RulesetDefaults.Sr6)
            || (edition is not null && edition != RulesetDefaults.Sr6)
            || (authority ?? edition) != RulesetDefaults.Sr6)
            throw new XmlException("Character edition conflicts with the SR6 spell-defense projection.");

        // The native reader validates lifecycle, uniqueness and natural + bonus =
        // effective. Missing/invalid projections never fall back to natural ratings
        // or saved SR5 defense totals. The legacy contract cannot express unknown
        // numeric values, so omit only the metrics whose inputs are unavailable.
        Sr6SheetDerivedSection sheet = Sr6SheetDerivedProjection.Parse(new WorkspacePayloadEnvelope(
            RulesetDefaults.Sr6, Sr6WorkspaceCodec.SchemaVersion, Sr6WorkspaceCodec.Sr6PayloadKind,
            document.Content));
        int? willpower = Effective("Willpower");
        var metrics = new List<CharacterSpellDefenseMetricSummary>();

        // docs/rulesets/sr6-rule-authority/SR6_MAGIC_SEED.yaml: combat_spells.
        Add("direct-defense", "Direct Combat Spell Defense (baseline)", Sum(willpower, Effective("Intuition")),
            "Willpower + Intuition; no subsequent soak");
        Add("indirect-dodge", "Indirect Combat Spell Defense (baseline)", Sum(Effective("Reaction"), willpower),
            "Reaction + Willpower");
        Add("indirect-soak", "Indirect Combat Spell Soak (baseline)", Effective("Body"), "Body only");

        // Zero here means no counterspelling modifier was applied to these baseline
        // metrics, not that the runner has no counterspelling capability. SR5 saved
        // bonuses and effect-specific resistance rows have no SR6 authority here.
        return new(metrics.Count, CurrentCounterspellingDice: 0, metrics.AsReadOnly());

        int? Effective(string id) => sheet.Attributes.SingleOrDefault(row => row.AttributeId == id)?.EffectiveRating;

        void Add(string id, string label, int? value, string formula)
        {
            if (value is { } pool)
                metrics.Add(new(id, label, pool, CounterspellingDice: 0, TotalValue: pool,
                    Formula: formula + "; counterspelling and situational effects not evaluated"));
        }
    }

    private static int? Sum(int? first, int? second)
        => first is { } left && second is { } right && (long)left + right <= int.MaxValue
            ? left + right
            : null;
}
