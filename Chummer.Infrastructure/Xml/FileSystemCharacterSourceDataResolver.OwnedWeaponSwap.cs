using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext
    {
        public bool TryResolveOwnedWeaponSwapCatalog(string characterXml, out CharacterOwnedWeaponSwapCatalog? catalog)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            catalog = null;
            // The same effective source enumeration used by the vehicle workshop includes
            // ordered custom data/amends and enabled books. Retained resolvers cannot fall
            // back to machine files when an imported private rules closure is incomplete.
            if (_sourceInputs.HasSourceDrift
                || !TryEnumerateTargets("vehicles.xml", ["vehicles"], "vehicle", out XElement[] vehicles)
                || !TryEnumerateTargets("vehicles.xml", ["weaponmounts"], "weaponmount", out XElement[] mounts)
                || !TryEnumerateTargets("weapons.xml", ["weapons"], "weapon", out XElement[] weapons)) return false;
            catalog = CharacterOwnedWeaponSwapTransaction.Capture(characterXml,
                mounts.Where(r => IsEnabledSource(ReadValue(r, "source"))).ToArray(), weapons.Where(r => IsEnabledSource(ReadValue(r, "source"))).ToArray(), vehicles.Where(r => IsEnabledSource(ReadValue(r, "source"))).ToArray());
            return !_sourceInputs.HasSourceDrift;
        }
    }
}
