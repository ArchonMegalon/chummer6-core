using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

/// <summary>Effect coverage only. Success is never owner/source proof: callers
/// must also obtain the complete current sheet authority before using its pool.
/// In particular an invented or stale saved improvement cannot pass that proof.</summary>
internal static class CharacterPhysicalRoutineEffectBoundary3828
{
    internal static string? UnsupportedReason(XElement root, CharacterSheetOwnerGraph? provenOwners5701 = null)
        => Inspect(root, type => provenOwners5701?.ConsumesPhysicalNonAttack5701(root, type) == true);

    // Custody retains source-proven hand and native Matrix grants without evaluating an attack.
    // Keep the shared attack checks on their existing effect policy.
    internal static string? UnsupportedCustodyReason5701(XElement root, CharacterSheetOwnerGraph provenOwners5701)
        => Inspect(root, type => provenOwners5701.ConsumesPhysicalNonAttack5701(root, type)
            || provenOwners5701.AllowsAmmunitionCustodyEffect5701(root, type),
            row => provenOwners5701.ConsumesTechnomancerCustody12589(root, row));

    // Diagnostic preflight only. Classified source channels still require the private
    // graph in ProjectAmmunition5701 before any attack or round state is returned.
    internal static string? UnsupportedShape5701(XElement root)
        // This flag is only a possible ammunition consumer. The actual path below
        // must execute Contacts against the proven graph; shared melee classification
        // must not gain support from this diagnostic preflight.
        => Inspect(root, type => type == "FriendsInHighPlaces"
            || CharacterSheetOwnerGraph.HasPhysicalNonAttackConsumer5701(type));

    private static string? Inspect(XElement root, Func<string, bool> consumedNonAttack,
        Func<XElement, bool>? consumedCustody = null)
    {
        if (root.Descendants("limitmodifier").Any()
            || root.Elements().Any(e => (e.Name.LocalName is "sustained" or "sustainedspells" or "drugs") && e.HasElements))
            return "Contextual limits, sustained effects and drugs need an action adapter; all selections are retained.";
        foreach (var row in root.Descendants("improvement"))
        {
            string type = row.Element("improvementttype")?.Value ?? "";
            // Only custody can use this exact native owner/consumer proof. The
            // generic attack path still refuses contextual Matrix skill rows.
            if (consumedCustody?.Invoke(row) == true) continue;
            // Attribute and SkillModifier channels are already in the actual sheet
            // pool. Initiative channels are source-proven by that same sheet and
            // do not change this first ordinary shot. DisableQuality is resolved
            // by the graph's owner activation/reconciliation before that pool.
            // Do not add any effect a second time or discard its owner.
            if (type is not ("Attribute" or "Skill" or "SkillGroup" or "SkillCategory" or "SkillAttribute"
                or "Initiative" or "InitiativeDice" or "InitiativeDiceAdd" or "DisableQuality")
                && !consumedNonAttack(type))
                return "Physical action effect '" + type + "' has no consumed attack/custody semantics in this adapter.";
            // Native lifecycle conditions on an executed purchase-cost channel
            // select a cost interval, not an attack context. Loading/firing an
            // owned round buys no skill. Keep the row, its bounds and condition;
            // the actual owner/source consumer remains required above and here.
            bool lifecycleCost = CharacterCreationSkillKarmaModifierRules.IsSupportedType(type)
                && row.Element("condition")?.Value is "create" or "career"
                && consumedNonAttack(type);
            if (row.Element("condition")?.Value is { Length: > 0 } && !lifecycleCost)
                return "Conditional effect '" + type + "' needs its actual attack context; a generic pool is not substituted.";
        }
        return null;
    }
}
