using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

// Optional capability: existing string-only and edition-aware implementations remain compatible.
internal interface ICharacterEditionInventoryQueries
{
    CharacterGearSection ParseGear(CharacterDocument document);
    CharacterCyberwaresSection ParseCyberwares(CharacterDocument document);
    CharacterVehiclesSection ParseVehicles(CharacterDocument document);
    CharacterSpiritsSection ParseSpirits(CharacterDocument document);
}

public sealed partial class CharacterSectionService : ICharacterEditionInventoryQueries
{
    public CharacterGearSection ParseGear(CharacterDocument document)
        => ParseGear(document.Content, document.ProjectionRulesetId);

    public CharacterCyberwaresSection ParseCyberwares(CharacterDocument document)
        => ParseCyberwares(document.Content, document.ProjectionRulesetId);

    public CharacterVehiclesSection ParseVehicles(CharacterDocument document)
        => ParseVehicles(document.Content, document.ProjectionRulesetId);

    public CharacterSpiritsSection ParseSpirits(CharacterDocument document)
        => ParseSpirits(document.Content, document.ProjectionRulesetId);

    // These are saved inventory facts, including historical editionless SR6 projections.
    // No SR5 source lookup, formula, condition maximum, or mutation authority is inferred.
    private static CharacterGearSection ParseSr6Gear(XElement character)
    {
        List<CharacterGearSummary> gear = [];
        foreach (XElement item in character.Element("gears")?.Elements("gear") ?? [])
            FlattenSr6Gear(item, gear);
        return new(gear.Count, gear);
    }

    private static void FlattenSr6Gear(XElement item, List<CharacterGearSummary> gear,
        string parentGuid = "", string parentName = "", string hierarchyPath = "", int depth = 0)
    {
        string guid = ReadValue(item, "guid");
        string name = ReadValue(item, "name");
        string path = string.IsNullOrWhiteSpace(hierarchyPath) ? name
            : string.IsNullOrWhiteSpace(name) ? hierarchyPath : $"{hierarchyPath} / {name}";
        XElement[] children = item.Element("children")?.Elements("gear").ToArray() ?? [];
        if (!string.IsNullOrWhiteSpace(name))
        {
            gear.Add(new CharacterGearSummary(
                Guid: guid, Name: name, Category: ReadValue(item, "category"),
                Rating: ReadValue(item, "rating"), Quantity: ReadValue(item, "qty"),
                Cost: ReadValue(item, "cost"), Equipped: ParseBool(ReadValue(item, "equipped")),
                Location: ReadValue(item, "location"), Source: ReadValue(item, "source"),
                Notes: ReadValue(item, "notes"), CustomName: ReadValue(item, "extra"),
                GearName: ReadValue(item, "gearname"), WirelessEnabled: ParseBool(ReadValue(item, "wirelesson")),
                HomeNode: ParseBool(ReadValue(item, "homenode")), ParentGuid: parentGuid, ParentName: parentName,
                HierarchyPath: path, Depth: depth, ChildCount: children.Length,
                MatrixDamage: ParseInt(ReadValue(item, "matrixcmfilled"))));
        }
        foreach (XElement child in children)
            FlattenSr6Gear(child, gear, guid, name, path, depth + 1);
    }

    private static CharacterCyberwaresSection ParseSr6Cyberwares(XElement character)
    {
        List<CharacterCyberwareSummary> cyberwares = [];
        foreach (XElement item in character.Element("cyberwares")?.Elements("cyberware") ?? [])
            FlattenSr6Cyberware(item, cyberwares);
        return new(cyberwares.Count, cyberwares);
    }

    private static void FlattenSr6Cyberware(XElement item, List<CharacterCyberwareSummary> cyberwares,
        string parentGuid = "", string parentName = "", string hierarchyPath = "", int depth = 0)
    {
        string guid = ReadValue(item, "guid");
        string name = ReadValue(item, "name");
        string path = string.IsNullOrWhiteSpace(hierarchyPath) ? name
            : string.IsNullOrWhiteSpace(name) ? hierarchyPath : $"{hierarchyPath} > {name}";
        XElement[] children = EnumerateCyberwareChildren(item).ToArray();
        string mountSlot = ReadFirstNonEmptyValue(item, "plugsintomodularmount", "plugintomodularmount", "modularmount");
        if (!string.IsNullOrWhiteSpace(name))
        {
            cyberwares.Add(new CharacterCyberwareSummary(
                Guid: guid, Name: name, Category: ReadValue(item, "category"),
                Essence: ReadValue(item, "ess"), Capacity: ReadValue(item, "capacity"),
                Rating: ReadValue(item, "rating"), Cost: ReadValue(item, "cost"), Grade: ReadValue(item, "grade"),
                Location: ReadValue(item, "location"), ParentGuid: parentGuid, ParentName: parentName,
                MountSlot: mountSlot, HierarchyPath: path, Depth: depth, ChildCount: children.Length,
                IsModular: !string.IsNullOrWhiteSpace(mountSlot) || ParseBool(ReadValue(item, "hasmodularmount")),
                Source: ReadValue(item, "source"), Notes: ReadValue(item, "notes"), CustomName: ReadValue(item, "extra"),
                Equipped: ParseBool(ReadValue(item, "equipped")), WirelessEnabled: ParseBool(ReadValue(item, "wirelesson")),
                HomeNode: ParseBool(ReadValue(item, "homenode")), MatrixDamage: ParseInt(ReadValue(item, "matrixcmfilled"))));
        }
        foreach (XElement child in children)
            FlattenSr6Cyberware(child, cyberwares, guid, name, path, depth + 1);
    }

    private static CharacterVehiclesSection ParseSr6Vehicles(XElement character)
    {
        CharacterVehicleSummary[] vehicles = character.Element("vehicles")?.Elements("vehicle")
            .Where(item => !string.IsNullOrWhiteSpace(ReadValue(item, "name")))
            .Select(BuildSr6VehicleSummary).ToArray() ?? [];
        return new(vehicles.Length, vehicles);
    }

    private static CharacterVehicleSummary BuildSr6VehicleSummary(XElement item)
    {
        CharacterLocationSummary[] locations = item.Element("locations")?.Elements("location")
            .Select(location => new CharacterLocationSummary(ReadValue(location, "guid"),
                ReadValue(location, "name"), ReadValue(location, "notes"))).ToArray() ?? [];
        return new CharacterVehicleSummary(
            Guid: ReadValue(item, "guid"), Name: ReadValue(item, "name"), Category: ReadValue(item, "category"),
            Handling: ReadValue(item, "handling"), Speed: ReadValue(item, "speed"), Body: ReadValue(item, "body"),
            Armor: ReadValue(item, "armor"), Sensor: ReadValue(item, "sensor"), Seats: ReadValue(item, "seats"),
            Cost: ReadValue(item, "cost"), ModCount: item.Element("mods")?.Elements("mod").Count() ?? 0,
            WeaponCount: item.Element("weapons")?.Elements("weapon").Count() ?? 0,
            Source: ReadValue(item, "source"), Notes: ReadValue(item, "notes"), CustomName: ReadValue(item, "extra"),
            PhysicalDamage: ParseInt(ReadValue(item, "physicalcmfilled")),
            MatrixDamage: ParseInt(ReadValue(item, "matrixcmfilled")), HomeNode: ParseBool(ReadValue(item, "homenode")),
            LocationCount: locations.Length, Locations: locations)
        {
            OnboardEquipment = BuildSr6VehicleEquipment(item, "Vehicle")
        };
    }

    private static CharacterVehicleEquipmentSummary BuildSr6VehicleEquipment(XElement owner, string ownerKind)
    {
        List<CharacterGearSummary> gear = [];
        foreach (XElement item in owner.Element("gears")?.Elements("gear") ?? [])
            FlattenSr6Gear(item, gear, ReadValue(owner, "guid"), ReadValue(owner, "name"));

        CharacterWeaponSummary[] weapons = owner.Element("weapons")?.Elements("weapon")
            .Where(item => !string.IsNullOrWhiteSpace(ReadValue(item, "name")))
            .Select(item => new CharacterWeaponSummary(
                Guid: ReadValue(item, "guid"), Name: ReadValue(item, "name"), Category: ReadValue(item, "category"),
                Type: ReadValue(item, "type"), Damage: ReadValue(item, "damage"), AP: ReadValue(item, "ap"),
                Accuracy: ReadValue(item, "accuracy"), Mode: ReadValue(item, "mode"), Ammo: ReadValue(item, "ammo"),
                Cost: ReadValue(item, "cost"), Equipped: ParseBool(ReadValue(item, "equipped")),
                Source: ReadValue(item, "source"), Notes: ReadValue(item, "notes"), CustomName: ReadValue(item, "extra"),
                WirelessEnabled: ParseBool(ReadValue(item, "wirelesson")), MatrixDamage: ParseInt(ReadValue(item, "matrixcmfilled"))))
            .ToArray() ?? [];
        List<CharacterVehicleEquipmentSummary> children = [];
        foreach ((string container, string element, string kind) in new[]
        {
            ("weaponmounts", "weaponmount", "Weapon mount"),
            ("mods", "mod", "Vehicle modification"),
            ("weapons", "weapon", "Weapon contents")
        })
            foreach (XElement child in owner.Element(container)?.Elements(element) ?? [])
                children.Add(BuildSr6VehicleEquipment(child, kind));

        return new(ReadValue(owner, "guid"), ownerKind, ReadValue(owner, "name"), weapons, gear, children);
    }

    private static CharacterSpiritsSection ParseSr6Spirits(XElement character)
    {
        CharacterSpiritSummary[] spirits = character.Element("spirits")?.Elements("spirit")
            .Select(BuildSr6SpiritSummary)
            .Where(spirit => !string.IsNullOrWhiteSpace(spirit.Name)).ToArray() ?? [];
        return new(spirits.Length, spirits) { Created = ParseBool(ReadValue(character, "created")) };
    }

    private static CharacterSpiritSummary BuildSr6SpiritSummary(XElement spirit)
    {
        string linkedFileName = ReadValue(spirit, "file");
        string linkedRelativeFileName = ReadValue(spirit, "relative");
        bool linked = !string.IsNullOrWhiteSpace(linkedFileName) || !string.IsNullOrWhiteSpace(linkedRelativeFileName);
        XElement? identity = spirit.Element("chummercomplete")?.Element("linkedcharacter");
        return new CharacterSpiritSummary(
            Name: spirit.HasElements ? ReadValue(spirit, "name") : spirit.Value.Trim(),
            Force: ParseInt(ReadValue(spirit, "force")), Services: ParseInt(ReadValue(spirit, "services")),
            Bound: ParseBool(ReadValue(spirit, "bound")), Guid: ReadValue(spirit, "guid"),
            Notes: ReadValue(spirit, "notes"), CustomName: ReadValue(spirit, "extra"))
        {
            EntityType = NormalizeSpiritEntityType(ReadValue(spirit, "type")),
            CritterName = ReadValue(spirit, "crittername"),
            LinkedCharacter = new CharacterLinkedAssociationSummary(
                IsLinked: linked,
                IdentityResolved: linked && !string.IsNullOrWhiteSpace(identity?.Element("name")?.Value),
                FileName: linkedFileName, RelativeFileName: linkedRelativeFileName,
                DisplayName: FirstNonBlank(identity?.Element("displayname")?.Value.Trim() ?? string.Empty,
                    Path.GetFileName(FirstNonBlank(linkedFileName, linkedRelativeFileName)) ?? string.Empty,
                    linked ? "Linked runner" : string.Empty))
        };
    }
}
