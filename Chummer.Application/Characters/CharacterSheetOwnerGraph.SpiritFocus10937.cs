using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private readonly Dictionary<string, (int RawPool, bool CanRoll)> spiritFocusSkills10937 = new(StringComparer.Ordinal);

    private void BindSpiritFocusType10937(Owner owner)
    {
        if (!CharacterSpiritFocusRules10937.RequiresSpiritType(Text(owner.Saved, "name"))) return;
        string type = Text(owner.Saved, "extra");
        if (type == "" && !Flag(owner.Saved, "bonded")) return;
        Need(CharacterSpiritFocusRules10937.IsSpiritType(type)
            && context.TryResolveSpiritCatalogNames("Spirit", out var names)
            && names.Count(x => x == type) == 1, "focus-spirit-type-unavailable", owner.Path);
        // Re-resolve into a stable captured sequence; the resolver also rejects source drift.
        Need(context.TryResolveSpiritCatalogNames("Spirit", out var captured), "focus-spirit-source-unavailable", owner.Path);
        var snapshot = captured.ToArray();
        sourceEvidence.Add(CharacterCreationFinalizationDigest.Compute(snapshot));
        checks.Add(() => context.TryResolveSpiritCatalogNames("Spirit", out var current)
            && current.SequenceEqual(snapshot, StringComparer.Ordinal));
    }

    internal void RecordSpiritFocusSkill10937(string name, int rawPool, bool canRoll)
    {
        if (name is "Summoning" or "Binding")
            spiritFocusSkills10937[name] = (rawPool, canRoll);
    }

    internal IReadOnlyList<CharacterSpiritFocusTest10937>? SpiritFocusTests10937()
    {
        var active = owners.Where(o => retainedFocusEffects6511.TryGetValue(o.Id, out var rows)
            && rows.Any(e => Text(e, "improvementttype") == "Text" && Flag(e, "enabled"))
            && CharacterSpiritFocusRules10937.RequiresSpiritType(Text(o.Saved, "name"))).ToArray();
        if (active.Length == 0) return null;
        var power = retainedFocusEffects6511.Values.SelectMany(x => x).Where(e => Flag(e, "enabled")
            && Text(e, "improvementttype") == "SkillAttribute" && Text(e, "improvedname") == "MAG"
            && Text(e, "unique", "") == "precedence0").ToArray();
        var result = new List<CharacterSpiritFocusTest10937>();
        // Keep unsupported Banishing separate from the verified dice-focus calculation.
        foreach (var focus in active.Where(o => Text(o.Saved, "name") == "Banishing Focus"))
            result.Add(new(focus.Id, "Banishing", Text(focus.Saved, "extra"), Int(focus.Saved, "rating"), null, 0,
                CharacterSpiritFocusRules10937.BanishingEffectUnavailable));
        foreach (var group in active.Where(o => CharacterSpiritFocusRules10937.Skill(Text(o.Saved, "name")) is not null)
                     .GroupBy(o => (Skill: CharacterSpiritFocusRules10937.Skill(Text(o.Saved, "name"))!,
                     Spirit: Text(o.Saved, "extra"))))
        {
            // SR5 p.318: a single focus contributes to a dice pool. Keep deterministic identity on ties.
            var selected = group.OrderByDescending(o => Int(o.Saved, "rating")).ThenBy(o => o.Id).First();
            int force = Int(selected.Saved, "rating");
            bool available = power.Length <= 1 && spiritFocusSkills10937.TryGetValue(group.Key.Skill, out var skill)
                && skill.CanRoll;
            int additional = power.Length <= 1 ? Math.Max(0, force - (power.Length == 0 ? 0 : (int)Dec(power[0], "val"))) : 0;
            // Use the un-clamped source-derived pool; wounds/sustaining are already applied exactly once.
            int? pool = available ? Math.Max(0, checked(spiritFocusSkills10937[group.Key.Skill].RawPool + additional)) : null;
            result.Add(new(selected.Id, group.Key.Skill, group.Key.Spirit, force, pool, additional,
                available ? null : "The skill pool or competing Power Focus effects require resolution."));
        }
        return result.OrderBy(x => x.Skill, StringComparer.Ordinal).ThenBy(x => x.SpiritType, StringComparer.Ordinal).ToArray();
    }
}
