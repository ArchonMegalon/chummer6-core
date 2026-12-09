using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal static partial class CharacterCareerPowerGraph
{
    internal sealed record QiProjection11153(string Xml, CharacterCareerFocusBondingPowerEffect Effect);

    // Reuse Career's source/prerequisite/point/effect compiler. The focus
    // transaction supplies only a changed Gear/Foci/grant graph, never rules or
    // a caller-authored power bonus. Paid ratings and power rows stay intact.
    internal static QiProjection11153 ProjectQiFocus11153(WorkspaceStoredDocument saved, string proposedXml,
        ICharacterSourceDataContext context, CharacterCareerFocusBondingPower power, int force, bool bonding)
    {
        Need(CharacterFinalizedLifeModuleOwnership.TryObserve(saved, context, out var modules),
            "power_finalized_module_ownership_unavailable");
        var before = EvaluateReadCore(saved.Document.Content, context, modules, out _, out _);
        Need(before.Blockers.Count == 0, "focus_bonding_qi_existing_power_graph_unavailable");
        var original = before.ProvenPowers.Single(x => x.Identity.InternalId == power.PowerId);
        var root = XDocument.Parse(proposedXml, LoadOptions.PreserveWhitespace).Root!;
        Need(context.TryResolveCareerSettingsProfile(out var settingsXml, out var settingsState), "power_settings_unavailable");
        Need(context.TryResolveCareerQualityMetatype(out var metatypeXml, out var metatypeState), "power_metatype_unavailable");
        Need(context.TryResolveCareerPowerCatalog(out var catalog), "power_source_unavailable");
        var settings = Parse(settingsXml);
        var evidence = new List<string> { settingsState, metatypeState, JsonSerializer.Serialize(catalog) };
        var policy = new SourcePolicy(context, root, evidence, catalog, modules);
        policy.ValidateOwnedSources();
        var effects = Container(root, "improvements", "improvement");
        var grants = policy.Grants(effects);
        int magic = Magic(root, context, settings, Parse(metatypeXml), effects, evidence, modules);
        var states = new List<PowerState>();
        foreach (var row in Container(root, "powers", "power").Elements())
        {
            var identity = new CharacterCareerPowerIdentity(GuidValue(row, "guid"), PowerSourceId(row), Value(row, "extra"));
            var source = catalog.Single(x => x.SourceId == identity.SourceId);
            var state = State(root, source, identity, row, Int(row, "rating"), Bool(row, "discounted", false), magic, grants, policy);
            states.Add(state);
            var prior = before.ProvenPowers.Single(x => x.Identity == identity);
            var oldEffects = CompileEffects(Parse(prior.SourceXml), identity, prior.Cost.TotalRating);
            var actual = effects.Elements().Where(e => Value(e, "sourcename", "")
                .Equals(identity.InternalId.ToString("D"), StringComparison.OrdinalIgnoreCase)).ToArray();
            Need(EquivalentEffects(actual, oldEffects), "power_existing_effect_mismatch");
            if (state.Cost.TotalRating == prior.Cost.TotalRating) continue;
            var replacement = CompileEffects(state.Source, identity, state.Cost.TotalRating);
            Need(replacement.Length == actual.Length, "power_effect_shape_changed");
            for (int i = 0; i < replacement.Length; i++)
            {
                var old = actual.Single(e => EffectKey(e) == EffectKey(oldEffects[i]));
                foreach (string name in new[] { "notes", "notesColor", "order" })
                    if (old.Element(name) is { } value) replacement[i].SetElementValue(name, value.Value);
                old.ReplaceWith(replacement[i]);
            }
        }
        var target = states.Single(x => x.Identity.InternalId == power.PowerId);
        // The retained selectpower clause supplies Force quarter-points. Keep
        // exotic entry-fee and secondary-choice selection outside this bounded
        // path; normal level/cost/Magic caps come from the existing evaluator.
        Need(target.Input.PointsPerLevel > 0 && target.Input.ExtraPointCost == 0 && power.Extra == ""
            && force * 0.25m >= target.Input.PointsPerLevel, "focus_bonding_qi_force_or_power_cost_unsupported");
        RecalculateAttributeCaches(root, effects, states, Parse(metatypeXml), modules);
        string xml = root.ToString(SaveOptions.DisableFormatting);
        var after = EvaluateReadCore(xml, context, modules, out _, out _);
        Need(after.Blockers.Count == 0, "focus_bonding_qi_proposed_power_graph_unavailable");
        var current = original.Cost;
        var proposed = target.Cost;
        return new(xml, new(power.PowerId, power.DisplayName, current.TotalRating, proposed.TotalRating,
            force * 0.25m, current.UsedPoints, proposed.UsedPoints,
            CharacterCareerPowerTransaction.Hash(JsonSerializer.Serialize(new { before.SourceDigest, After = after.SourceDigest, evidence }))));
    }
}
