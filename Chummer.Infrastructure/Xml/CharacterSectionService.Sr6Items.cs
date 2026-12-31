using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class CharacterSectionService
{
    // Edition resolution selects these saved-value readers before any legacy source or
    // arithmetic work. Typed values retain their separate, existing authority checks.
    private static CharacterWeaponsSection ParseSr6Weapons(XElement character, bool includeProfile)
    {
        bool careerEditable = ParseBool(ReadValue(character, "created"));
        CharacterWeaponSummary[] weapons = character.Element("weapons")?.Elements("weapon")
            .Select(item => ReadSr6Weapon(character, item, careerEditable, includeProfile))
            .Where(item => !string.IsNullOrWhiteSpace(item.Name))
            .ToArray() ?? [];
        return new(weapons.Length, weapons);
    }

    private static CharacterWeaponSummary ReadSr6Weapon(
        XElement character, XElement item, bool careerEditable, bool includeProfile)
    {
        // Preserve the saved parent's damage and ambiguous/stale-parent fallback only;
        // resolving that relationship does not authorize SR5 maxima or persona rules.
        bool ownerExact = CharacterWeaponMatrixParentResolver.TryResolveOwner(character, item, out CharacterMatrixOwner owner);
        return new CharacterWeaponSummary(
            Guid: ReadValue(item, "guid"), Name: ReadValue(item, "name"),
            Category: ReadValue(item, "category"), Type: ReadValue(item, "type"),
            Damage: ReadValue(item, "damage"), AP: ReadValue(item, "ap"), Accuracy: ReadValue(item, "accuracy"),
            Mode: ReadValue(item, "mode"), Ammo: ReadValue(item, "ammo"), Cost: ReadValue(item, "cost"),
            Equipped: ParseBool(ReadValue(item, "equipped")), Source: ReadValue(item, "source"),
            Notes: ReadValue(item, "notes"), CustomName: ReadValue(item, "extra"),
            WirelessEnabled: ParseBool(ReadValue(item, "wirelesson")),
            MatrixDamage: ParseInt(ReadValue(ownerExact ? owner.Item : item, "matrixcmfilled")),
            CareerEditable: careerEditable)
        {
            Sr6 = includeProfile ? ReadSr6WeaponSummary(item) : null
        };
    }

    private static CharacterArmorsSection ParseSr6Armors(XElement character, bool includeProfile)
    {
        bool careerEditable = ParseBool(ReadValue(character, "created"));
        CharacterArmorSummary[] armors = character.Element("armors")?.Elements("armor")
            .Select(item => ReadSr6Armor(item, careerEditable, includeProfile))
            .Where(item => !string.IsNullOrWhiteSpace(item.Name))
            .ToArray() ?? [];
        return new(armors.Length, armors);
    }

    private static CharacterArmorSummary ReadSr6Armor(XElement item, bool careerEditable, bool includeProfile)
    {
        bool equippedExact = bool.TryParse(ReadValue(item, "equipped"), out bool equipped);
        return new CharacterArmorSummary(
            Guid: ReadValue(item, "guid"), Name: ReadValue(item, "name"), Category: ReadValue(item, "category"),
            ArmorValue: ReadValue(item, "armor"), Rating: ReadValue(item, "rating"), Cost: ReadValue(item, "cost"),
            Equipped: equippedExact && equipped, Source: ReadValue(item, "source"), Notes: ReadValue(item, "notes"),
            CustomName: ReadValue(item, "extra"), WirelessEnabled: ParseBool(ReadValue(item, "wirelesson")),
            MatrixDamage: ParseInt(ReadValue(item, "matrixcmfilled")), ActiveCommlink: ParseBool(ReadValue(item, "active")),
            IsCommlink: IsArmorCommlink(item), HomeNode: ParseBool(ReadValue(item, "homenode")),
            EquippedExact: equippedExact, CareerEditable: careerEditable)
        {
            Sr6 = includeProfile ? ReadSr6ArmorSummary(item) : null
        };
    }

    private static CharacterQualitiesSection ParseSr6Qualities(XElement character, bool includeNativeValues)
    {
        CharacterQualitySummary[] qualities = character.Element("qualities")?.Elements("quality")
            .Select(item => new CharacterQualitySummary(
                Name: ReadValue(item, "name"), Source: ReadValue(item, "source"), BP: ParseInt(ReadValue(item, "bp")),
                Guid: ReadValue(item, "guid"), Notes: ReadValue(item, "notes"), CustomName: ReadValue(item, "extra"))
            {
                Sr6 = includeNativeValues ? ReadSr6QualityValues(item) : null
            })
            .ToArray() ?? [];
        return new(qualities.Length, qualities);
    }
}
