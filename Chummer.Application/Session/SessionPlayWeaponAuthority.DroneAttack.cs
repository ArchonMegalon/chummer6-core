using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using static Chummer.Application.Session.WorkspaceSessionPlayAuthorityResolver;

namespace Chummer.Application.Session;

internal static partial class SessionPlayWeaponAuthority
{
    // Read-only proof. The full sheet owns mount/declaration validation; the
    // existing physical projection owns slot, round compatibility and shared
    // stock allocation. Its context resolves equipment without re-entering
    // attack capture. No clip is loaded or spent by this preview.
    internal static bool TryReadLoadedDroneAttack(XElement root, string xml,
        ICharacterSourceDataContext context, Guid weaponId, out string blocker,
        CharacterCreationPriorityGrantAuthority3563? priorityGrants = null)
    {
        blocker = "Loaded ammunition needs current owner, slot and shared-stock authority before this attack can be calculated.";
        // Custody may retain a proven flag whose attack semantics are unsupported.
        // Preserve the existing attack refusal before asking for round custody.
        if (CharacterPhysicalRoutineEffectBoundary3828.UnsupportedShape5701(root) is not null)
        {
            blocker = "This drone attack cannot account for one or more character effects.";
            return false;
        }
        var states = ResolveForPhysicalRoutine3828(root, xml, new PhysicalRoutineContext3828(xml, context), [], out var custody,
            priorityGrants);
        var weapon = custody?.Weapons.SingleOrDefault(w => w.WeaponId == weaponId);
        var state = states.SingleOrDefault(w => w.Identity.WeaponId == weaponId);
        var inventory = custody?.Inventory.SingleOrDefault(a => a.GearId == weapon?.LoadedGearId);
        if (weapon is null || state is null || inventory is null || weapon.AmmoSlot != 1
            || weapon.LoadedGearId == Guid.Empty || weapon.LoadedRounds <= 0
            || !weapon.CompatibleGearIds.Contains(weapon.LoadedGearId)
            || state.Identity.AmmoSlot != weapon.AmmoSlot || state.Identity.AmmoGearId != weapon.LoadedGearId
            || state.AmmoRemaining != weapon.LoadedRounds || state.AmmoGearQuantity != inventory.TotalRounds
            || !CharacterWeaponFireRules.TryCreatePlan(state, state.Revision, CharacterWeaponFireMode.SingleShot, out var plan)
            || plan.RequiresPartialConfirmation || plan.RoundsConsumed != 1)
            return false;

        blocker = "This loaded ammunition requires a separate source-backed attack calculation; its effects are not included in this preview.";
        // Reuse the existing ordinary-round effect evaluator, including its
        // complete source grammar. An absent bonus or a familiar display name
        // alone never supplies zero modifiers for unknown or amended rounds.
        if (context is not ICharacterSheetOwnerSourceContext sources
            || !sources.TryResolveSheetOwnerSource("Gear", inventory.SourceId, out var source) || source is null
            || !CharacterCreationCompleteRuleSourceExecution.IsOrdinaryAmmunitionSource(source)
            || !context.TryResolveCareerGearPurchaseSource(inventory.SourceId, out var purchased) || purchased is null
            || !XNode.DeepEquals(Parse(source.SourceXml), Parse(purchased.SourceXml)))
            return false;
        var effects = new CharacterCreationAmmunitionEffects(inventory.GearId, inventory.SourceId,
            CharacterCreationFinalizationDigest.ComputeUtf8(source.SourceXml), inventory.TotalRounds,
            inventory.AvailableRounds, 0, 0);
        if (effects.TotalRounds < weapon.LoadedRounds || effects.AvailableRounds < 0
            || !sources.TryResolveSheetOwnerSource("Gear", source.SourceId, out var current) || current != source
            || !context.TryResolveCareerGearPurchaseSource(inventory.SourceId, out var currentPurchase) || currentPurchase != purchased)
            return false;
        blocker = "";
        return true;
    }
}
