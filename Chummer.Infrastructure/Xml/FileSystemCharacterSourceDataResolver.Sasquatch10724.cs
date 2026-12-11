using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext : ICharacterCreationSasquatchSourceContext10724
    {
        private CharacterCreationMetatypeCatalogAuthority? _sasquatchProjection10724;
        private CharacterCreationSasquatchSource10724? _sasquatchSource10724;

        private CharacterCreationMetatypeCatalogAuthority AdmitSasquatch10724(CharacterCreationMetatypeCatalogAuthority catalog)
        {
            if (!catalog.Options.Any(o => o.OptionId == CharacterCreationSasquatch10724.MetatypeId && o.IsEnabled)) return catalog;
            _sasquatchProjection10724 = catalog;
            bool valid;
            try { valid = CharacterCreationSasquatch10724.TryBuild(this,
                CharacterCreationFinalizationDigest.Compute(catalog.SourceContext), out _); }
            finally { _sasquatchProjection10724 = null; }
            return valid ? catalog : catalog with { Options = catalog.Options.Select(o => o.OptionId == CharacterCreationSasquatch10724.MetatypeId
                ? o with { IsEnabled = false, Blockers = ["sasquatch-biological-grants-unavailable"] } : o).ToArray() };
        }

        public bool TryResolveSasquatchSource10724(out CharacterCreationSasquatchSource10724? source)
        {
            using IDisposable scope = _sourceInputs.Enter();
            source = null;
            if (_sourceInputs.HasSourceDrift || _buildMethod != CharacterCreationBuildMethods.LifeModules) return false;
            // Enter validates every previously observed file/inventory before
            // reuse. Cache only this immutable character/source context, and
            // detach all collections before exposing a receipt to the caller.
            lock (_completionProjectionSync)
                if (_sasquatchSource10724 is { } captured)
                { source = CopySasquatchSource10724(captured); return true; }
            var catalog = _sasquatchProjection10724;
            if (_sourceInputs.HasSourceDrift || _buildMethod != CharacterCreationBuildMethods.LifeModules
                || catalog is null && !TryResolveCreationMetatypeCatalog(out catalog) || !catalog.IsAuthoritative
                || !TryEnumerateTargets("metatypes.xml", ["metatypes"], "metatype", out var rows)) return false;
            var matches = rows.Where(row => Guid.TryParse(row.Element("id")?.Value, out var id)
                    && id == Guid.Parse(CharacterCreationSasquatch10724.MetatypeId)
                || row.Element("name")?.Value == "Sasquatch").ToArray();
            // Enumeration applies the selected profile, enabled books and current
            // custom inputs. This source-only seam does not relax target admission.
            if (matches is not [var row]
                || !CharacterCreationMetatypeCatalogProjector.TryProjectSasquatchSource10724(row, catalog.SourceContext, out var projection)
                || !SheetReceipt("Metatype", Guid.Parse(projection.OptionId), projection.Label, projection.SourceBook,
                    "metatypes.xml", row, out var receipt) || receipt is null
                || !TryResolveCentaurWeaponCategory10680(out var category) || category is null
                || !TryResolveCentaurPowers10686(row, out var powers, expectedCount: 3)
                || _sourceInputs.HasSourceDrift) return false;
            var resolved = new CharacterCreationSasquatchSource10724(projection, catalog.SourceContext, receipt, category) { Powers = powers };
            lock (_completionProjectionSync) { _sasquatchSource10724 = CopySasquatchSource10724(resolved); }
            source = CopySasquatchSource10724(resolved);
            return true;
        }

        private static CharacterCreationSasquatchSource10724 CopySasquatchSource10724(CharacterCreationSasquatchSource10724 source)
            => source with
            {
                Metatype = CopyMetatypeOption8582(source.Metatype),
                Context = source.Context with
                {
                    EnabledSourcebooks = source.Context.EnabledSourcebooks.ToArray(),
                    SourceAnchorIds = source.Context.SourceAnchorIds.ToArray(),
                    Blockers = source.Context.Blockers.ToArray()
                },
                Powers = source.Powers.Select(power => power with { OrderedCandidateIds = power.OrderedCandidateIds.ToArray() }).ToArray()
            };

    }
}
