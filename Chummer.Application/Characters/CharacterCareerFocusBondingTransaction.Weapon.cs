using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public static partial class CharacterCareerFocusBondingTransaction
{
    // Chummer5a AddImprovementCollection.CreateWeaponSpecificImprovement selects
    // from Character.Weapons with RangeType == "Melee", records InternalId in
    // WeaponSpecificDice.ImprovedName, and keeps the weapon Name in Gear.Extra.
    // Never infer an owned identity from a name or from Gear.weaponguid.
    private static CharacterCareerFocusBondingWeapon ReadFocusWeapon(XElement root, XElement weapon)
    {
        Need(weapon.Name == "weapon" && !weapon.HasAttributes && weapon.Parent == Node(root, "weapons"),
            "focus_bonding_weapon_owner_unsupported");
        Guid id = Identity(weapon);
        Need(root.Descendants().Where(x => x.Name.LocalName == "guid")
            .Count(x => Guid.TryParse(x.Value, out var other) && id == other) == 1,
            "focus_bonding_weapon_identity_ambiguous");
        Need(Scalar(weapon, "type") == "Melee", "focus_bonding_weapon_type_unsupported");
        string name = Scalar(weapon, "name");
        Need(name.Length is > 0 and <= 256 && name.Trim() == name, "focus_bonding_weapon_name_invalid");
        return new(id, name);
    }

    private static CharacterCareerFocusBondingWeapon ResolveFocusWeapon(XElement root, XElement gear, Guid? requested)
    {
        bool bonded = Flag(gear, "bonded");
        if (bonded)
        {
            var effects = OwnedEffects(root, Identity(gear));
            Need(effects.Length == 1 && Scalar(effects[0], "improvementttype") == "WeaponSpecificDice",
                "focus_bonding_weapon_effect_invalid");
            Guid retained = GuidValue(effects[0], "improvedname");
            Need(requested is null || requested == retained, "focus_bonding_weapon_cannot_change");
            requested = retained;
        }
        Need(requested is not null && requested != Guid.Empty, "focus_bonding_weapon_required");
        var weapons = Box(root, "weapons").Elements().Where(x => x.Name.LocalName == "weapon")
            .Where(x => Guid.TryParse(Scalar(x, "guid", ""), out var id) && id == requested).ToArray();
        Need(weapons.Length == 1, "focus_bonding_weapon_not_owned");
        var selected = ReadFocusWeapon(root, weapons[0]);
        string extra = Scalar(gear, "extra");
        Need(extra == selected.Name || !bonded && extra == "", "focus_bonding_weapon_selection_mismatch");
        return selected;
    }

    private static CharacterCareerFocusBondingEntry WithFocusWeapons(XElement root, CharacterCareerFocusBondingEntry entry)
    {
        if (entry.Name != "Weapon Focus" || entry.UnsupportedReason is not null) return entry;
        try
        {
            var gear = Box(root, "gears").Elements("gear").Single(x => Identity(x) == entry.GearId);
            if (entry.Bonded)
            {
                var weapon = ResolveFocusWeapon(root, gear, null);
                return entry with { WeaponId = weapon.WeaponId, Weapons = [weapon] };
            }
            string extra = Scalar(gear, "extra");
            var choices = new List<CharacterCareerFocusBondingWeapon>();
            foreach (var node in Node(root, "weapons")?.Elements() ?? [])
            {
                try
                {
                    var weapon = ReadFocusWeapon(root, node);
                    if (extra == "" || extra == weapon.Name) choices.Add(weapon);
                }
                catch (Exception error) when (Malformed(error)) { }
            }
            return choices.Count > 0 ? entry with { Weapons = choices }
                : entry with { UnsupportedReason = "This focus type requires an unsupported effect or selection." };
        }
        catch (Exception error) when (Malformed(error))
        {
            return entry with { UnsupportedReason = "This focus type requires an unsupported effect or selection." };
        }
    }
}
