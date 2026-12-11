using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext
    {
        private string? RccConfigurationSourceBlocker(CharacterRccAutosoftConsole console, XElement[] gears)
        {
            var rows = gears.Where(g => Guid.TryParse(ReadValue(g, "id"), out var id) && id == console.SourceId).ToArray();
            string[] fields = ["id", "name", "category", "rating", "minrating", "source", "page", "avail", "capacity", "cost",
                "devicerating", "dataprocessing", "firewall", "programs", "canformpersona", "gears", "translate", "altpage"];
            if (rows is not [var row] || !IsEnabledSource(ReadValue(row, "source")) || row.HasAttributes
                || row.Elements().Any(e => e.Name.Namespace != XNamespace.None || !fields.Contains(e.Name.LocalName))
                || row.Elements().GroupBy(e => e.Name).Any(g => g.Count() > 1)
                || row.Elements().Where(e => e.Name != "gears").Any(e => e.HasAttributes || e.HasElements)
                || row.Nodes().Any(n => n is not XElement and not XComment && (n is not XText t || !string.IsNullOrWhiteSpace(t.Value)))
                || row.Element("gears") is { } included && (included.HasAttributes
                    || included.Elements().Any(e => e.Name != "usegear" || e.HasAttributes
                        || e.Elements().Count() != 2 || e.Elements().Any(f => f.HasAttributes || f.HasElements)
                        || e.Elements("name").Count() != 1 || e.Element("name")!.Value != "Commlink Functionality"
                        || e.Elements("category").Count() != 1 || e.Element("category")!.Value != "Electronics Accessories")))
                return "The RCC source has unsupported configuration effects; review it on Windows.";
            var saved = _character.Element("gears")?.Elements("gear")
                .SingleOrDefault(g => Guid.TryParse(ReadValue(g, "guid"), out var id) && id == console.Id);
            if (saved is null || new[] { "bonus", "wirelessbonus", "weaponbonus", "flechetteweaponbonus" }.Any(name =>
                    saved.Elements(name).Any(e => e.HasAttributes || e.HasElements || !string.IsNullOrWhiteSpace(e.Value))))
                return "Saved RCC effects require desktop configuration review.";
            return null;
        }

        private CharacterRccConfigurationPolicy? ResolveRccConfigurationPolicy()
        {
            // Use the same pinned input scope as the owned gear projection. Never substitute
            // an ambient profile when a retained source is missing, disabled or has drifted.
            if (_sourceInputs.HasSourceDrift || !IsEnabledSource("SR5")
                || _character.Elements("ruleset").Count() > 1
                || _character.Element("ruleset") is { } edition && edition.Value != "sr5"
                || !TryResolveCareerSettingsProfile(out var settingsXml, out var state)
                || string.IsNullOrWhiteSpace(state)) return null;
            XElement settings;
            try { settings = XElement.Parse(settingsXml); }
            catch (System.Xml.XmlException) { return null; }
            // No numeric fallback for a house rule this interpreter cannot understand.
            if (settings.Name != "settings" || settings.Descendants().Any(e =>
                    e.Name.LocalName == CharacterRccConfigurationQuery.OverrideElement)) return null;
            return new(CharacterRccConfigurationQuery.StandardPolicy,
                CharacterCareerGearEquipmentTransaction.Hash(settingsXml),
                CharacterCareerGearEquipmentTransaction.Hash(state), "SR5", "267,269-270");
        }
    }
}
