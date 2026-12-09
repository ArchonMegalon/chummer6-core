using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

// Pure canonical stock serialization shared by Creation and Career. Callers own
// source admission, quote validation, budget and persistence; this is not a writer.
public static class CharacterVehicleStockSerializer
{
    public static XElement Create(CharacterVehicleWorkshopChassisEntry chassis,
        CharacterVehicleInstanceId instanceId, string customName = "",
        bool legacySlotBudget = false, bool legacyAdditionalSlots = false, bool legacyCategorySlots = false)
    {
        var mods = new XElement("mods", chassis.FactoryModifications.OrderBy(row => row.Ordinal)
            .Select(row => CreateFactoryModification(row, instanceId)));
        var gears = new XElement("gears", chassis.FactoryGears.OrderBy(row => row.Ordinal)
            .Select(row => CreateFactoryGear(row, instanceId)));
        return new XElement("vehicle",
            Scalar("sourceid", chassis.SourceId.Value.ToString("D")),
            Scalar("guid", instanceId.Value.ToString("D")),
            Scalar("name", chassis.Name),
            Scalar("category", chassis.Category),
            Scalar("handling", chassis.Handling), Scalar("offroadhandling", chassis.OffRoadHandling),
            Scalar("accel", chassis.Acceleration), Scalar("offroadaccel", chassis.OffRoadAcceleration),
            Scalar("speed", chassis.Speed), Scalar("offroadspeed", chassis.OffRoadSpeed),
            Scalar("pilot", chassis.Pilot), Scalar("body", chassis.Body), Scalar("seats", chassis.Seats),
            Scalar("armor", chassis.Armor), Scalar("sensor", chassis.Sensor),
            Scalar("avail", FormatAvailability(chassis.Availability)),
            Scalar("cost", chassis.Cost),
            Scalar("addslots", legacyAdditionalSlots ? 0 : chassis.SourceAdditionalModificationSlots!.Value),
            // Only historical receipt reconstruction may reproduce the previous persistence bug.
            Scalar("modslots", legacySlotBudget ? chassis.ModificationSlots : chassis.SourceDroneModificationSlots!.Value),
            Scalar("powertrainmodslots", legacyCategorySlots ? 0 : chassis.SourceCategoryModificationSlots!.Powertrain),
            Scalar("protectionmodslots", legacyCategorySlots ? 0 : chassis.SourceCategoryModificationSlots!.Protection),
            Scalar("weaponmodslots", legacyCategorySlots ? 0 : chassis.SourceCategoryModificationSlots!.Weapons),
            Scalar("bodymodslots", legacyCategorySlots ? 0 : chassis.SourceCategoryModificationSlots!.Body),
            Scalar("electromagneticmodslots", legacyCategorySlots ? 0 : chassis.SourceCategoryModificationSlots!.Electromagnetic),
            Scalar("cosmeticmodslots", legacyCategorySlots ? 0 : chassis.SourceCategoryModificationSlots!.Cosmetic),
            Scalar("source", chassis.SourceBook), Scalar("page", chassis.Page), Scalar("parentid", string.Empty),
            Scalar("sortorder", 0), Scalar("stolen", false), Scalar("physicalcmfilled", 0),
            Scalar("matrixcmfilled", 0), Scalar("vehiclename", customName),
            mods, new XElement("weaponmounts"), gears, new XElement("weapons"), Scalar("location", string.Empty),
            Scalar("notes", string.Empty), Scalar("notesColor", "Chocolate"), Scalar("discountedcost", false),
            Scalar("dealerconnection", false), Scalar("active", false), Scalar("homenode", false),
            Scalar("devicerating", chassis.Pilot), Scalar("programlimit", string.Empty), Scalar("overclocked", "None"),
            Scalar("attack", string.Empty), Scalar("sleaze", string.Empty), Scalar("dataprocessing", string.Empty),
            Scalar("firewall", string.Empty), Scalar("attributearray", string.Empty), Scalar("modattack", string.Empty),
            Scalar("modsleaze", string.Empty), Scalar("moddataprocessing", string.Empty),
            Scalar("modfirewall", string.Empty), Scalar("modattributearray", string.Empty),
            Scalar("canswapattributes", false));
    }

    private static XElement CreateFactoryGear(
        CharacterVehicleWorkshopFactoryGearEntry entry,
        CharacterVehicleInstanceId vehicleInstanceId)
    {
        CharacterVehicleFactoryGearInstanceId instanceId =
            CharacterVehicleWorkshopRules.DeriveFactoryGearInstanceId(vehicleInstanceId, entry.ProjectionId);
        return new XElement("gear",
            Scalar("sourceid", entry.SourceId.Value.ToString("D")),
            Scalar("guid", instanceId.Value.ToString("D")),
            Scalar("name", entry.Name),
            Scalar("category", entry.Category),
            Scalar("capacity", entry.Capacity),
            Scalar("armorcapacity", entry.ArmorCapacity),
            Scalar("minrating", entry.MinimumRating),
            Scalar("maxrating", entry.MaximumRating),
            Scalar("rating", entry.Rating),
            Scalar("qty", entry.Quantity),
            Scalar("avail", FormatAvailability(entry.Availability)),
            Scalar("cost", 0),
            Scalar("weight", entry.Weight),
            Scalar("extra", string.Empty),
            Scalar("bonded", false),
            Scalar("equipped", true),
            Scalar("wirelesson", false),
            Scalar("stolen", false),
            Scalar("bonus", string.Empty),
            Scalar("wirelessbonus", string.Empty),
            Scalar("weaponbonus", string.Empty),
            Scalar("flechetteweaponbonus", string.Empty),
            Scalar("source", entry.SourceBook),
            Scalar("page", entry.Page),
            Scalar("isflechetteammo", false),
            Scalar("ammoforweapontype", string.Empty),
            Scalar("canformpersona", string.Empty),
            Scalar("devicerating", string.Empty),
            Scalar("gearname", string.Empty),
            Scalar("forcedvalue", string.Empty),
            Scalar("matrixcmfilled", 0),
            Scalar("matrixcmbonus", 0),
            Scalar("parentid", vehicleInstanceId.Value.ToString("D")),
            Scalar("allowrename", false),
            new XElement("children"),
            Scalar("location", string.Empty),
            Scalar("notes", string.Empty),
            Scalar("notesColor", "Chocolate"),
            Scalar("discountedcost", false),
            Scalar("programlimit", string.Empty),
            Scalar("overclocked", "None"),
            Scalar("attack", string.Empty),
            Scalar("sleaze", string.Empty),
            Scalar("dataprocessing", string.Empty),
            Scalar("firewall", string.Empty),
            Scalar("attributearray", string.Empty),
            Scalar("modattack", string.Empty),
            Scalar("modsleaze", string.Empty),
            Scalar("moddataprocessing", string.Empty),
            Scalar("modfirewall", string.Empty),
            Scalar("modattributearray", string.Empty),
            Scalar("canswapattributes", false),
            Scalar("active", false),
            Scalar("homenode", false),
            Scalar("sortorder", 0));
    }

    private static XElement CreateFactoryModification(
        CharacterVehicleWorkshopFactoryModificationEntry entry,
        CharacterVehicleInstanceId vehicleInstanceId)
    {
        CharacterVehicleFactoryModificationInstanceId instanceId = CharacterVehicleWorkshopRules
            .DeriveFactoryModificationInstanceId(vehicleInstanceId, entry.InstructionId);
        return new XElement("mod",
            Scalar("sourceid", entry.SourceId.Value.ToString("D")),
            Scalar("guid", instanceId.Value.ToString("D")),
            Scalar("name", entry.Name),
            Scalar("category", entry.Category),
            Scalar("limit", entry.Limit),
            Scalar("slots", entry.Slots),
            Scalar("capacity", entry.Capacity),
            Scalar("rating", entry.Rating),
            Scalar("maxrating", entry.MaximumRating),
            Scalar("ratinglabel", entry.RatingLabel),
            Scalar("conditionmonitor", entry.ConditionMonitor),
            Scalar("avail", FormatAvailability(entry.Availability)),
            Scalar("cost", entry.Cost),
            Scalar("extra", entry.Extra),
            Scalar("source", entry.SourceBook),
            Scalar("page", entry.Page),
            Scalar("included", true),
            Scalar("equipped", true),
            Scalar("wirelesson", false),
            Scalar("subsystems", entry.Subsystems),
            Scalar("weaponmountcategories", entry.WeaponMountCategories),
            Scalar("ammobonus", entry.AmmoBonus),
            Scalar("ammobonuspercent", entry.AmmoBonusPercent),
            Scalar("ammoreplace", entry.AmmoReplace),
            new XElement("weapons"),
            Scalar("notes", string.Empty),
            Scalar("notesColor", "Chocolate"),
            Scalar("discountedcost", false),
            Scalar("useownattributesforweapon", entry.UseOwnAttributesForWeapon),
            Scalar("sortorder", 0),
            Scalar("stolen", false));
    }

    private static string FormatAvailability(CharacterVehicleWorkshopAvailability value)
        => (value.AddToParent ? "+" : string.Empty)
           + value.Value.ToString(CultureInfo.InvariantCulture)
           + (value.Legality switch
           {
               CharacterVehicleWorkshopLegality.Restricted => "R",
               CharacterVehicleWorkshopLegality.Forbidden => "F",
               _ => string.Empty
           });

    private static XElement Scalar(string name, object value)
        => new(name, Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);

}
