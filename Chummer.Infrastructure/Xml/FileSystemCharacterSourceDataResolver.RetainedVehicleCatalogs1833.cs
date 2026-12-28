using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext
    {
        private CharacterCurrentRuleEnvironmentContext? catalogCurrent1833;
        private CharacterCurrentRuleEnvironmentConsumers.RetainedEvaluation2764? catalogEvaluation1833;
        private (SheetSourceKey10809 Key, CharacterVehicleWorkshopCatalog Catalog)? vehicleCatalog1833;
        private (SheetSourceKey10809 Key, string CharacterXml, bool Ranges, CharacterDroneAutosoftCatalog Catalog)? droneCatalog1833;

        internal void BeginRetainedCatalogEvaluation1833(CharacterCurrentRuleEnvironmentContext current,
            CharacterCurrentRuleEnvironmentConsumers.RetainedEvaluation2764 evaluation)
        {
            EndRetainedCatalogEvaluation1833();
            catalogCurrent1833 = current;
            catalogEvaluation1833 = evaluation;
        }

        internal void EndRetainedCatalogEvaluation1833()
        {
            // Policy digest reuse belongs to this one evaluation too. Never
            // retain its observation for another current admission.
            sheetPolicyDigest10816 = null;
            vehicleCatalog1833 = null;
            droneCatalog1833 = null;
            if (_customDirectories.Count != 0) _retainedGearNames = null;
            _retainedAmendedGearOwners.Clear();
            _retainedAmendedGearOwnerBytes = 0;
            catalogCurrent1833 = null;
            catalogEvaluation1833 = null;
        }

        private SheetSourceKey10809? RetainedCatalogKey1833(string kind)
        {
            // Only the concrete private evaluation can reuse pure projections.
            // Observe its owner/revisions/character/auxiliary binding and retained
            // source identity on every hit. Temporary policy/sourcebook semantics,
            // live contexts, other threads and a retired/poisoned scope stay cold.
            var current = catalogCurrent1833;
            var evaluation = catalogEvaluation1833;
            if (current is not null && evaluation is not null && evaluation.Allows(current, this)
                && Environment.CurrentManagedThreadId == sheetSourceThread10809
                && _sourceInputs.HasImmutableRetainedInputs7956 && !_readingSourcebooks800
                && _sourceInputs.Accounting is { CurrentSourceSemantics: true } accounting
                && !UsesLegacyQualityKnowledgePolicy6530 && _sourceInputs.StandaloneSettings5691 is null
                && _sourceInputs.TryAdmitReuse(_catalog) && evaluation.Allows(current, this))
            {
                // Unlike the historical sheet-row cache, these projections are
                // computed under the admitted CURRENT grammar. Bind that exact
                // profile/fingerprint and sourcebook mode; temporary legacy reads
                // may not reuse them.
                var semantics = accounting.SheetSourceSemantics10809;
                return new(kind, string.Empty, false, _sourceInputs.Sourcebooks800,
                    semantics.Profile, semantics.Fingerprint);
            }
            vehicleCatalog1833 = null;
            droneCatalog1833 = null;
            return null;
        }

        // Snapshot every collection, including nested lists. The remaining sealed
        // records contain only scalars, strings or immutable scalar records. Public
        // callers cannot mutate a cached result through an array/List downcast.
        private static CharacterVehicleWorkshopCatalog FreezeVehicleCatalog1833(CharacterVehicleWorkshopCatalog value)
            => value with
            {
                Chassis = Array.AsReadOnly(value.Chassis.Select(row => row with
                {
                    FactoryGears = Array.AsReadOnly(row.FactoryGears.ToArray()),
                    FactoryModifications = Array.AsReadOnly(row.FactoryModifications.ToArray())
                }).ToArray()),
                Modifications = Array.AsReadOnly(value.Modifications.Select(row => row with
                {
                    AllowedChassis = Array.AsReadOnly(row.AllowedChassis.ToArray())
                }).ToArray()),
                WeaponMountComponents = Array.AsReadOnly(value.WeaponMountComponents.Select(row => row with
                {
                    AllowedChassis = Array.AsReadOnly(row.AllowedChassis.ToArray()),
                    RequiredComponents = Array.AsReadOnly(row.RequiredComponents.ToArray()),
                    ForbiddenComponents = Array.AsReadOnly(row.ForbiddenComponents.ToArray())
                }).ToArray())
            };

        private static CharacterDroneAutosoftCatalog FreezeDroneCatalog1833(CharacterDroneAutosoftCatalog value)
            => value with
            {
                Drones = Array.AsReadOnly(value.Drones.Select(row => row with
                {
                    Assigned = Array.AsReadOnly(row.Assigned.ToArray()),
                    Weapons = row.Weapons is null ? null : Array.AsReadOnly(row.Weapons.ToArray())
                }).ToArray()),
                Inventory = Array.AsReadOnly(value.Inventory.ToArray()),
                Consoles = value.Consoles is null ? null : Array.AsReadOnly(value.Consoles.Select(row => row with
                {
                    Copies = Array.AsReadOnly(row.Copies.ToArray())
                }).ToArray()),
                Attacks = value.Attacks is null ? null : Array.AsReadOnly(value.Attacks.Select(row => row with
                {
                    Ranges = Array.AsReadOnly(row.Ranges.ToArray())
                }).ToArray())
            };
    }
}
