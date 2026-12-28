using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext : Chummer.Application.Session.ISessionDroneAttackSourceContext
    {
        public bool TryResolveDroneAutosoftCatalog(string characterXml, out CharacterDroneAutosoftCatalog? catalog)
            => TryResolveDroneCatalog(characterXml, true, out catalog);

        public bool TryResolveDroneEquipmentCatalog(string characterXml, out CharacterDroneAutosoftCatalog? catalog)
            => TryResolveDroneCatalog(characterXml, false, out catalog);

        bool Chummer.Application.Session.ISessionDroneAttackSourceContext.TryResolveDroneAutosoftCatalog(
            string characterXml, Lazy<CharacterCreationPriorityGrantAuthority3563?> priorityGrants,
            out CharacterDroneAutosoftCatalog? catalog)
            => TryResolveDroneCatalog(characterXml, true, out catalog, priorityGrants, retainCatalog: false);

        private bool TryResolveDroneCatalog(string characterXml, bool includeAttacks, out CharacterDroneAutosoftCatalog? catalog,
            Lazy<CharacterCreationPriorityGrantAuthority3563?>? priorityGrants = null, bool retainCatalog = true)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            // Workspace proof and the resulting readiness belong only to this call.
            // Never reuse an XML-only result or publish proof-bearing results to the cache.
            var retainedKey1833 = retainCatalog ? RetainedCatalogKey1833("drone-autosoft") : null;
            bool ranges1833 = includeAttacks && _sourceInputs.CanReadDroneAttackRanges11100;
            if (retainedKey1833 is not null && droneCatalog1833 is { } retained1833
                && retained1833.Key == retainedKey1833 && retained1833.Ranges == ranges1833
                && string.Equals(retained1833.CharacterXml, characterXml, StringComparison.Ordinal))
            {
                catalog = retained1833.Catalog;
                return true;
            }
            catalog = null;
            // An owned RCC can be inspected before the runner owns a vehicle.
            // Such a retained closure has no vehicle-source dependency. Prove
            // the actual empty inventory before omitting that source read;
            // populated or malformed inventories keep the full source checks.
            var character = CharacterGearEquipmentCapture.Parse(characterXml).Root!;
            bool noVehicles = character.Name == "character"
                && character.Elements("vehicles").Count() <= 1
                && character.Elements("vehicles").All(container => !container.HasAttributes && !container.HasElements
                    && string.IsNullOrWhiteSpace(container.Value))
                && !character.Descendants().Any(node => node.Name.LocalName == "vehicle");
            XElement[] vehicles = [];
            if (_sourceInputs.HasSourceDrift
                || !noVehicles && !TryEnumerateTargets("vehicles.xml", ["vehicles"], "vehicle", out vehicles)
                || !TryEnumerateTargets("gear.xml", ["gears"], "gear", out XElement[] gears)) return false;
            // Missing weapon authority blocks Targeting selection, not the existing five loadouts.
            XElement[] mounts = [];
            XElement[] weapons = [];
            bool hasWeapons = !noVehicles && TryEnumerateTargets("weapons.xml", ["weapons"], "weapon", out weapons)
                && TryEnumerateTargets("vehicles.xml", ["weaponmounts"], "weaponmount", out mounts);
            catalog = CharacterDroneAutosoftTransaction.Capture(characterXml,
                gears.Where(r => IsEnabledSource(ReadValue(r, "source"))).ToArray(),
                vehicles.Where(r => IsEnabledSource(ReadValue(r, "source"))).ToArray(),
                hasWeapons ? weapons.Where(r => IsEnabledSource(ReadValue(r, "source"))).ToArray() : null,
                hasWeapons ? mounts.Where(r => IsEnabledSource(ReadValue(r, "source"))).ToArray() : null);
            catalog = catalog with { RccConfigurationPolicy = ResolveRccConfigurationPolicy(),
                Consoles = catalog.Consoles?.Select(c => c with {
                    ConfigurationBlocker = RccConfigurationSourceBlocker(c, gears) }).ToArray() };
            // Read-only Play facts are outside assignment commands. Resolve every range leaf
            // through the same current/amended source path as the owned equipment.
            if (hasWeapons && ranges1833
                && TryReadDroneAttackRanges11100(out var ranges, out var modifiers))
                catalog = catalog with { Attacks = Chummer.Application.Session.SessionDroneAttackSources.Capture(
                    characterXml, catalog, vehicles, weapons, ranges, modifiers, this, priorityGrants) };
            if (_sourceInputs.HasSourceDrift) return false;
            if (retainedKey1833 is not null && retainedKey1833 == RetainedCatalogKey1833("drone-autosoft")
                && ranges1833 == (includeAttacks && _sourceInputs.CanReadDroneAttackRanges11100))
            {
                catalog = FreezeDroneCatalog1833(catalog);
                // One exact XML value only; a different runner/graph replaces it.
                droneCatalog1833 = (retainedKey1833, characterXml, ranges1833, catalog);
            }
            return true;
        }

        private bool TryReadDroneAttackRanges11100(out XElement[] ranges, out XElement modifiers)
        {
            ranges = [];
            modifiers = new XElement("modifiers");
            if (!TryLoadCurrentCatalogBaseDocument("ranges.xml", out var document)
                || document?.Root is not { } root || root.Name != "chummer"
                || root.Elements("modifiers").ToArray() is not [var values]) return false;
            // Named range rows use the ordinary catalog resolver below. Modifiers
            // have no catalog identity: merge their admitted scalar amendments on
            // this detached document with the same Core engine and frozen ordering.
            // Never read a live/global override outside the retained input scope.
            foreach (var directory in _customDirectories)
            {
                var paths = EnumerateSourceFiles(directory.Path, "*_ranges.xml", SearchOption.AllDirectories)
                    .Where(path => IsLegacyCustomDataInputFor(path, "ranges.xml"))
                    .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                    .ThenBy(path => path, StringComparer.Ordinal).ToArray();
                foreach (string phase in new[] { "override_", "custom_", "amend_" })
                foreach (string path in paths.Where(path => Path.GetFileName(path).StartsWith(phase, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!TryLoadXml(path, out var fragment) || fragment?.Root is not { } custom
                        || !AdmitDroneRangeFragment11120(custom, phase)) return false;
                    if (custom.Element("modifiers") is { } amendment
                        && !TryMergeAmendment(values, amendment,
                            currentSemantics: _sourceInputs.Accounting?.CurrentSourceSemantics == true))
                        return false;
                }
            }
            if (values.HasAttributes || HasDirectScopeText(values)
                || values.Elements().Any(value => value.Name.Namespace != XNamespace.None
                    || value.Name.LocalName is not ("short" or "medium" or "long" or "extreme"))) return false;
            foreach (string band in new[] { "short", "medium", "long", "extreme" })
            {
                if (values.Elements(band).ToArray() is not [var value] || value.HasAttributes || value.HasElements
                    || !int.TryParse(value.Value.Trim(), System.Globalization.NumberStyles.AllowLeadingSign,
                        System.Globalization.CultureInfo.InvariantCulture, out int penalty) || penalty is < -100 or > 0) return false;
                modifiers.Add(new XElement(value));
            }
            return TryEnumerateTargets("ranges.xml", ["ranges"], "range", out ranges) && !_sourceInputs.HasSourceDrift;
        }

        private bool AdmitDroneRangeFragment11120(XElement root, string phase)
        {
            if (root.Name != "chummer" || root.HasAttributes || HasDirectScopeText(root)
                || root.DescendantNodes().Any(node => node is XProcessingInstruction)
                || root.Elements().Any(node => node.Name != "ranges" && node.Name != "modifiers")
                || root.Elements().GroupBy(node => node.Name).Any(group => group.Count() != 1)) return false;
            if (root.Element("ranges") is { } ranges
                && (!AdmitCurrentFragment(new XElement("chummer", new XElement(ranges)), phase,
                    [("ranges", "range")], spriteCatalog5751: false, literalAmends: _sourceInputs.UsesLiteralAmendFilters)
                    || ranges.Elements().SelectMany(row => row.Elements()).Any(field => field.HasElements
                        || field.Name.LocalName is not ("name" or "min" or "short" or "medium" or "long" or "extreme")))) return false;
            // Whole-container override/custom scalar semantics are not catalog-row
            // semantics. Only explicit, finite leaf amendments are admitted here.
            if (root.Element("modifiers") is { } modifiers
                && (phase != "amend_" || modifiers.HasAttributes || HasDirectScopeText(modifiers)
                    || modifiers.Elements().Any(value => value.Name.Namespace != XNamespace.None || value.HasElements
                        || value.Name.LocalName is not ("short" or "medium" or "long" or "extreme")
                        || value.Attributes().Any(attribute => attribute.Name != "amendoperation")
                        || value.Attribute("amendoperation") is { } operation && operation.Value != operation.Value.Trim()
                        || ReadOperation(value) is not ("" or "RECURSE" or "REPLACE" or "REMOVE" or "APPEND" or "ADDNODE")))) return false;
            return true;
        }
    }
}
