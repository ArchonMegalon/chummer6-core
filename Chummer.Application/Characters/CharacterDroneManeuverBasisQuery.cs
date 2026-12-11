using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

/// <summary>
/// Quotes an owned drone's ordinary autonomous Handling test from the supplied source resolver.
/// The caller must obtain that resolver from the admitted retained environment. This query does
/// not open ambient sources, select a profile, establish running state, spend actions or roll.
/// </summary>
public static class CharacterDroneManeuverBasisQuery
{
    public const string StandardPolicy = "sr5-owned-drone-handling-199-201-269/v1";
    public const string OverrideElement = "dronemaneuverpolicy";
    public static readonly Guid ManeuveringSourceId = new("9d81218f-ee70-4304-9a09-ac865d84b8e0");

    public static CharacterDroneManeuverBasisReview Review(string rulesetId, string characterXml,
        ICharacterSourceDataResolver? resolver, CharacterDroneManeuverBasisSelection selection)
    {
        var result = new CharacterDroneManeuverBasisReview(selection, StandardPolicy, Hash(characterXml),
            null, null, null, null, null, null, null, null, null, null, "Source basis unavailable.", null);
        try
        {
            Require(rulesetId == "sr5", "An SR5 runner is required.");
            Require(selection.Control == CharacterDroneManeuverControl.Autonomous,
                "This quotation supports autonomous control only.");
            Require(selection.Limit == CharacterDroneManeuverLimit.Handling,
                "Speed tests and chase actions require a separate rule scope.");
            Require(selection.PilotAware && selection.UncontestedControl && selection.RoutineCommand
                && selection.ClearConditions, "Surprise, overridden control, novel commands and environmental penalties require separate resolution.");
            Require(Enum.IsDefined(selection.Terrain) && selection.BaseThreshold is >= 1 and <= 100,
                "Choose terrain and the GM's positive base threshold; everyday driving does not require this test.");
            // A fresh context prevents a caller from accidentally pairing this character with a
            // context created for another character/profile. There is no default-resolver fallback.
            var context = resolver?.TryCreateContext(characterXml);
            Require(context is ICharacterSheetOwnerSourceContext, "Current owned-source evidence is unavailable.");
            var sources = (ICharacterSheetOwnerSourceContext)context!;
            Require(context!.TryResolveDroneAutosoftCatalog(characterXml, out var catalog) && catalog is not null,
                "The retained drone/autosoft sources are unavailable.");
            Require(context.TryResolveCareerSettingsProfile(out var settingsXml, out var state)
                && !string.IsNullOrWhiteSpace(state), "The selected settings authority is unavailable.");
            var settings = Parse(settingsXml);
            var admission = catalog!.RccConfigurationPolicy;
            // Existing source admission proves SR5 is enabled and binds this exact settings/source
            // read. It supplies no maneuver arithmetic; that policy is explicitly versioned above.
            Require(admission is { PolicyId: CharacterRccConfigurationQuery.StandardPolicy, Book: "SR5" }
                && admission.SettingsDigest == Hash(settingsXml) && admission.AuthorityDigest == Hash(state)
                && settings.Name == "settings" && !settings.Descendants().Any(e => e.Name.LocalName == OverrideElement),
                "The selected SR5 book/settings do not admit this maneuver policy.");
            result = result with { SettingsDigest = admission!.SettingsDigest, AuthorityDigest = admission.AuthorityDigest };

            var drone = One(catalog.Drones.Where(d => d.Id == selection.DroneId));
            Require(drone is not null && drone.Id != Guid.Empty && drone.SourceId != Guid.Empty,
                "Choose one saved owned drone.");
            Require(drone!.Blocker is null, drone.Blocker ?? "Drone source unavailable.");
            CharacterDroneAutosoftCopy? copy;
            if (selection.ConsoleId is { } consoleId)
            {
                var console = One(catalog.Consoles?.Where(c => c.Id == consoleId) ?? []);
                Require(console is not null && console.Blocker is null && console.Id != Guid.Empty,
                    "Choose one source-backed owned RCC.");
                copy = One(console!.Copies.Where(c => c.Id == selection.ProgramId));
            }
            else copy = One(drone.Assigned.Where(c => c.Id == selection.ProgramId));
            Require(copy is not null && copy.Id != Guid.Empty && copy.SourceId == ManeuveringSourceId
                && copy.Rating is >= 1 and <= 6 && copy.Blocker is null && copy.Model == drone.Name,
                "Choose a saved Maneuvering autosoft for this exact drone model.");
            Require(IsDigest(drone.Fingerprint) && IsDigest(copy!.Fingerprint), "Owned-source fingerprints are unavailable.");
            Require(sources.TryResolveSheetOwnerSource("Vehicle", drone.SourceId, out var source)
                && source is not null && source.Kind == "Vehicle" && source.SourceId == drone.SourceId && source.Name == drone.Name,
                "The selected amended chassis source is unavailable.");
            Require(new[] { source!.CatalogDigest, source.CustomDataDigest, source.ProfileDigest, source.PolicyDigest }
                .All(CharacterCreationFinalizationDigest.IsCanonical),
                "The chassis source binding is incomplete.");
            var chassis = Parse(source.SourceXml);
            Require(chassis.Name == "vehicle", "The source row is not a vehicle chassis.");
            var root = Parse(characterXml);
            Require(root.Name == "character" && root.Elements("ruleset").Count() <= 1
                && (root.Element("ruleset") is null || Text(root, "ruleset") == "sr5"), "Character edition is inconsistent.");
            var saved = One(root.Elements("vehicles").Elements("vehicle")
                .Where(v => Guid.TryParse(Text(v, "guid"), out var id) && id == drone.Id));
            Require(saved is not null, "The owned drone is no longer present.");
            int pilot = Number(chassis, "pilot", 1, 6);
            // v1 only admits one unambiguous Handling value. Unequal on/off-road pairs and
            // Speed limits are deliberately unquoted, rather than choosing a road regime silently.
            var handlingParts = Text(chassis, "handling").Split('/');
            Require(handlingParts.Length is 1 or 2 && handlingParts.Distinct(StringComparer.Ordinal).Count() == 1,
                "Road-dependent Handling needs an explicit source-backed road regime.");
            int handling = Scalar(handlingParts[0], 1, 100);
            Require(Number(saved!, "pilot", 1, 6) == pilot && Number(saved!, "handling", 1, 100) == handling
                && (Text(saved!, "offroadhandling") == "" || Number(saved!, "offroadhandling", 1, 100) == handling),
                "Saved chassis ratings do not match the current amended source.");
            Require(Text(chassis, "category").StartsWith("Drones", StringComparison.Ordinal), "This quotation requires a drone chassis.");
            Require(!HasContent(saved!, "mods") && !HasContent(chassis, "mods")
                || CharacterStockDroneFactory1855.TryRead(saved!, context, out _),
                "Only reconciled stock drone modifications are supported.");
            foreach (var node in new[] { chassis, saved! })
                Require(!HasContent(node, "bonus") && !HasContent(node, "wirelessbonus")
                    && !HasContent(node, "cyberwares") && Text(node, "programlimit") == "",
                    "Additional chassis effects require a separate maneuver policy.");
            Require(Text(chassis, "programs") == "" && Zero(saved!, "physicalcmfilled") && Zero(saved!, "matrixcmfilled"),
                "Program overrides and damaged drones are outside this undamaged quotation.");

            // Revalidate after the dependent source reads. No stale or ambient source substitution.
            Require(sources.TryResolveSheetOwnerSource("Vehicle", drone.SourceId, out var finalSource) && finalSource == source
                && context.TryResolveCareerSettingsProfile(out var finalSettings, out var finalState)
                && finalSettings == settingsXml && finalState == state
                && context.TryResolveDroneAutosoftCatalog(characterXml, out var finalCatalog)
                && JsonSerializer.Serialize(finalCatalog) == JsonSerializer.Serialize(catalog), "The source inputs changed during quotation.");
            int terrain = selection.Terrain switch { CharacterDroneManeuverTerrain.Open => 0,
                CharacterDroneManeuverTerrain.Light => 1, CharacterDroneManeuverTerrain.Restricted => 2,
                CharacterDroneManeuverTerrain.Tight => 4, _ => throw new InvalidOperationException("Unknown terrain.") };
            result = result with { DroneFingerprint = drone.Fingerprint, ProgramFingerprint = copy.Fingerprint,
                ChassisSourceDigest = Hash(JsonSerializer.Serialize(source)), Pilot = pilot, Maneuvering = copy.Rating,
                DicePool = checked(pilot + copy.Rating), Handling = handling,
                Threshold = checked(selection.BaseThreshold + terrain), Blocker = null };
            return result with { QuoteDigest = Hash(JsonSerializer.Serialize(result)) };
        }
        catch (Exception error) when (error is InvalidOperationException or XmlException or FormatException or OverflowException or ArgumentException)
        {
            return result with { Pilot = null, Maneuvering = null, DicePool = null, Handling = null,
                Threshold = null, Blocker = error is BasisUnavailable ? error.Message : "Unsupported source shape.", QuoteDigest = null };
        }
    }

    private sealed class BasisUnavailable(string message) : InvalidOperationException(message) { }
    private static void Require(bool value, string message) { if (!value) throw new BasisUnavailable(message); }
    private static T? One<T>(IEnumerable<T> values) where T : class { var rows = values.Take(2).ToArray(); return rows.Length == 1 ? rows[0] : null; }
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static bool IsDigest(string? value) => value is { Length: 64 }
        && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static XElement Parse(string xml) { using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }); return XElement.Load(reader); }
    private static string Text(XElement node, string key) => node.Elements(key).SingleOrDefault()?.Value.Trim() ?? "";
    private static int Scalar(string value, int min, int max) { Require(int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= min && n <= max, "Unsupported chassis scalar."); return n; }
    private static int Number(XElement node, string key, int min, int max) => Scalar(Text(node, key), min, max);
    private static bool Zero(XElement node, string key) => Text(node, key) is "" or "0";
    private static bool HasContent(XElement node, string key) => node.Elements(key).SingleOrDefault() is { } e
        && (e.HasAttributes || e.HasElements || !string.IsNullOrWhiteSpace(e.Value));
}
