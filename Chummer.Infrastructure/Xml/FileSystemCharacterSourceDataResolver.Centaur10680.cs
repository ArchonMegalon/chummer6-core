using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext : ICharacterCreationCentaurSourceContext10680
    {
        public bool TryResolveCentaurSource10680(out CharacterCreationCentaurSource10680? source)
        {
            using IDisposable scope = _sourceInputs.Enter();
            source = null;
            if (_sourceInputs.HasSourceDrift || _buildMethod != CharacterCreationBuildMethods.LifeModules
                || !TryResolveCreationMetatypeCatalog(out var catalog) || !catalog.IsAuthoritative
                || !TryEnumerateTargets("metatypes.xml", ["metatypes"], "metatype", out var rows)) return false;
            var matches = rows.Where(row => Guid.TryParse(row.Element("id")?.Value, out var id)
                    && id == Guid.Parse(CharacterCreationCentaurNaturalWeapon10680.MetatypeId)
                || row.Element("name")?.Value == "Centaur").ToArray();
            // Enumeration applies the selected profile, enabled books and current
            // custom inputs. This source-only seam does not relax target admission.
            if (matches is not [var row]
                || !CharacterCreationMetatypeCatalogProjector.TryProjectCentaurSource10680(row, catalog.SourceContext, out var projection)
                || !SheetReceipt("Metatype", Guid.Parse(projection.OptionId), projection.Label, projection.SourceBook,
                    "metatypes.xml", row, out var receipt) || receipt is null
                || !TryResolveCentaurWeaponCategory10680(out var category) || category is null
                || !TryResolveCentaurPowers10686(row, out var powers)
                || _sourceInputs.HasSourceDrift) return false;
            source = new(projection, catalog.SourceContext, receipt, category) { Powers = powers };
            return true;
        }

        private bool TryResolveCentaurWeaponCategory10680(out CharacterSheetOwnerSource? source)
        {
            source = null;
            if (!TryLoadCurrentCatalogBaseDocument("weapons.xml", out var document)
                || document?.Root?.Elements("categories").ToArray() is not [var categories]
                || categories.HasAttributes) return false;
            // Same category-level source boundary as the spell-category reader:
            // item amendments are supported, category amendments are not guessed.
            foreach (var directory in _customDirectories)
            foreach (string path in EnumerateSourceFiles(directory.Path, "*_weapons.xml", SearchOption.AllDirectories)
                .Where(path => IsLegacyCustomDataInputFor(path, "weapons.xml")))
            {
                string phase = Path.GetFileName(path).StartsWith("amend_", StringComparison.OrdinalIgnoreCase) ? "amend_"
                    : Path.GetFileName(path).StartsWith("override_", StringComparison.OrdinalIgnoreCase) ? "override_" : "custom_";
                if (!TryLoadXml(path, out var fragment) || fragment?.Root is not { } root
                    || !AdmitCurrentFragment(root, phase, [("weapons", "weapon"), ("accessories", "accessory")], spriteCatalog5751: false)) return false;
            }
            var matches = categories.Elements("category").Where(c => c.Value == "Quality").ToArray();
            if (matches.Length > 1) return false;
            // Weapon.Create falls back to Category.ToLowerInvariant when the
            // source has no matching category declaration (stock Quality).
            var category = matches.Length == 0 ? new XElement("category", "Quality") : matches[0];
            if (category.HasElements || category.Attributes().Any(a => a.Name.Namespace != XNamespace.None
                || a.Name.LocalName is not ("type" or "translate"))) return false;
            return SheetReceipt("WeaponCategory", Guid.Empty, "Quality", "", "weapons.xml", category, out source);
        }
    }
}
