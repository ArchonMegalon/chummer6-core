using System.Globalization;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;

namespace Chummer.Application.Session;

// Only the concrete source context accepts detached workspace proof for one read.
// Public XML-only catalog queries cannot supply or retain this authority.
internal interface ISessionDroneAttackSourceContext
{
    bool TryResolveDroneAutosoftCatalog(string characterXml,
        Lazy<CharacterCreationPriorityGrantAuthority3563?> priorityGrants, out CharacterDroneAutosoftCatalog? catalog);
}

/// <summary>Conservative stock, local autonomous attack evidence. No equipment or running state is changed.</summary>
public static class SessionDroneAttackSources
{
    public static IReadOnlyList<SessionDroneAttackSource> Capture(string xml, CharacterDroneAutosoftCatalog catalog,
        IReadOnlyList<XElement> vehicles, IReadOnlyList<XElement> weapons, IReadOnlyList<XElement> ranges,
        XElement modifiers)
        => Capture(xml, catalog, vehicles, weapons, ranges, modifiers, null);

    public static IReadOnlyList<SessionDroneAttackSource> Capture(string xml, CharacterDroneAutosoftCatalog catalog,
        IReadOnlyList<XElement> vehicles, IReadOnlyList<XElement> weapons, IReadOnlyList<XElement> ranges,
        XElement modifiers, Chummer.Application.Characters.ICharacterSourceDataContext? factoryContext)
        => Capture(xml, catalog, vehicles, weapons, ranges, modifiers, factoryContext, null);

    internal static IReadOnlyList<SessionDroneAttackSource> Capture(string xml, CharacterDroneAutosoftCatalog catalog,
        IReadOnlyList<XElement> vehicles, IReadOnlyList<XElement> weapons, IReadOnlyList<XElement> ranges,
        XElement modifiers, ICharacterSourceDataContext? factoryContext,
        Lazy<CharacterCreationPriorityGrantAuthority3563?>? priorityGrants)
    {
        var root = Chummer.Application.Characters.CharacterGearEquipmentCapture.Parse(xml).Root!;
        var result = new List<SessionDroneAttackSource>();
        foreach (var drone in catalog.Drones)
        foreach (var weapon in drone.Weapons ?? [])
        {
            int? pilot = null, accuracy = null;
            var bands = new List<SessionDroneAttackRange>();
            string? blocker = drone.Blocker ?? weapon.Blocker;
            var equipment = SessionDroneEquipmentState.Unverified;
            var preview = SessionDroneAttackPreviewState.Unavailable;
            var readiness = SessionDroneAttackReadiness.Unavailable;
            try
            {
                var savedDrone = root.Elements("vehicles").Elements("vehicle").Single(v => Id(v, "guid") == drone.Id);
                var saved = savedDrone.Elements("weaponmounts").Elements("weaponmount")
                    .Where(m => Id(m, "guid") == weapon.MountId).Elements("weapons").Elements("weapon")
                    .Single(w => Id(w, "guid") == weapon.Id);
                var source = weapons.Single(w => Id(w, "id") == weapon.SourceId);
                if (blocker is not null || factoryContext is null
                    || !Chummer.Application.Characters.CharacterSheetOwnerGraph.TryReadMountedWeaponFacts(
                        root, saved, source, factoryContext, out var facts) || facts is null)
                    throw new InvalidOperationException("Mounted equipment ownership and source effects could not be reconciled.");
                equipment = SessionDroneEquipmentState.Representable;
                if (facts.PreviewBlocker is not null) throw new InvalidOperationException(facts.PreviewBlocker);
                var chassis = vehicles.Single(v => Id(v, "id") == drone.SourceId);
                pilot = Number(chassis, "pilot", 1, 6);
                if (Number(savedDrone, "pilot", 1, 6) != pilot)
                    throw new InvalidOperationException("Modified Pilot needs a separate source-backed attack mode.");
                // This one-program mode avoids assumptions about RCC capacity or a persisted running set.
                bool factory = factoryContext is not null
                    && Chummer.Application.Characters.CharacterStockDroneFactory1855.TryRead(savedDrone, factoryContext, out _);
                if ((HasChildren(savedDrone, "mods") || factoryContext is not null && HasChildren(chassis, "mods")) && !factory
                    || HasChildren(savedDrone, "cyberwares")
                    || Nonempty(savedDrone, "bonus") || Nonempty(savedDrone, "wirelessbonus")
                    || Text(savedDrone, "programlimit") is not ""
                    || NumberOrZero(savedDrone, "physicalcmfilled") >= 3 || NumberOrZero(savedDrone, "matrixcmfilled") >= 3)
                    throw new InvalidOperationException("Drone modifications, program overrides or damage penalties need another attack mode.");
                if (chassis.Element("mods")?.Elements("name").Any(n => n.Value != "Rigger Interface") == true
                    || Nonempty(chassis, "bonus") || Nonempty(chassis, "wirelessbonus") || Text(chassis, "programs") != "")
                    throw new InvalidOperationException("This chassis has additional rules not supported by the stock attack mode.");
                accuracy = Number(source, "accuracy", 1, 100);
                if ((Text(saved, "accuracy") != "" && Number(saved, "accuracy", 1, 100) != accuracy)
                    || new[] { "accuracybonus", "dicepool" }.Any(field =>
                        Text(saved, field) is not ("" or "0") || Text(source, field) is not ("" or "0"))
                    || Nonempty(saved, "bonus") || Nonempty(source, "bonus")
                    || Nonempty(saved, "wirelessbonus") || Nonempty(source, "wirelessbonus"))
                    throw new InvalidOperationException("Additional attack modifiers require another calculation.");
                accuracy = checked(accuracy + facts.AccuracyAdjustment!.Value);
                if (accuracy is not > 0 or > 100) throw new InvalidOperationException("Accuracy is outside the supported range.");
                // A stock source may use a named range override; never guess from display text.
                var rangeName = Text(source, "range");
                if (rangeName == "") rangeName = Text(source, "category");
                if ((Text(saved, "range") != "" && Text(saved, "range") != rangeName)
                    || Text(saved, "rangemultiply") is not ("" or "1")
                    || Text(source, "rangemultiply") is not ("" or "1"))
                    throw new InvalidOperationException("Modified range inputs need another attack mode.");
                var range = ranges.Single(r => Text(r, "name") == rangeName);
                int minimum = Number(range, "min", 0, 100000);
                foreach (string name in new[] { "short", "medium", "long", "extreme" })
                {
                    int maximum = Number(range, name, 1, 100000);
                    if (maximum <= minimum) throw new InvalidOperationException("Range bands are not ordered.");
                    bands.Add(new(name, minimum, maximum, Number(modifiers, name, -100, 0)));
                    minimum = maximum;
                }
                preview = SessionDroneAttackPreviewState.Available;
                if (!CharacterVehicleWeaponFiringModeRules.TryParseSavedValue(Text(saved, "firingmode"), out var operatingMode)
                    || operatingMode != CharacterVehicleWeaponFiringMode.DogBrain
                    || !Text(source, "mode").Split('/').Any(m => m is "SS" or "SA"))
                {
                    readiness = SessionDroneAttackReadiness.UnsupportedFiringMode;
                    blocker = "This preview requires a separately supported autonomous SS/SA firing mode before rolling.";
                }
                else if (facts.EmptyMagazine)
                {
                    readiness = SessionDroneAttackReadiness.EmptyMagazine;
                    blocker = "The mounted weapon has an empty magazine.";
                }
                else if (SessionPlayWeaponAuthority.TryReadLoadedDroneAttack(root, xml, factoryContext,
                    weapon.Id, out var ammunitionBlocker, priorityGrants?.Value))
                {
                    readiness = SessionDroneAttackReadiness.Ready;
                    blocker = null;
                }
                else
                    throw new InvalidOperationException(ammunitionBlocker);
            }
            catch (Exception e) when (e is InvalidOperationException or InvalidDataException or FormatException
                or ArgumentException or OverflowException)
            {
                blocker ??= "Current source inputs do not support this stock autonomous attack. " + e.Message;
                // Never expose a bare-weapon pool when loaded ammunition effects
                // or custody could change the quoted calculation.
                preview = SessionDroneAttackPreviewState.Unavailable;
                pilot = null;
                accuracy = null;
                bands.Clear();
            }
            result.Add(new(drone.Id, weapon.Id, pilot, accuracy, bands, blocker)
                { EquipmentState = equipment, PreviewState = preview, Readiness = readiness });
        }
        return result;
    }

    private static string Text(XElement node, string name) => node.Elements(name).SingleOrDefault()?.Value.Trim() ?? "";
    private static Guid Id(XElement node, string name) => Guid.TryParse(Text(node, name), out var id) ? id : Guid.Empty;
    private static bool HasChildren(XElement node, string name) => node.Elements(name).SingleOrDefault()?.HasElements == true;
    private static bool Nonempty(XElement node, string name) => HasChildren(node, name) || Text(node, name) != "";
    private static int NumberOrZero(XElement node, string name) => Text(node, name) == "" ? 0 : Number(node, name, 0, 100);
    private static int Number(XElement node, string name, int min, int max)
        => int.TryParse(Text(node, name), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) && n >= min && n <= max
            ? n : throw new InvalidOperationException("A required source value is missing or unsupported: " + name + ".");
}
