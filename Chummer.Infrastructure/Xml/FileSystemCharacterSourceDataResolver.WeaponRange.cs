using System.Xml.Linq;
using Chummer.Application.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext
    {
        public bool TryResolveSheetWeaponRange(string name, out CharacterSheetOwnerSource? source)
        {
            using var read = _sourceInputs.Enter();
            source = null;
            // Reuse the established effective range compiler: named rows and
            // scalar modifier amendments share frozen ordering/source admission.
            // Older retained snapshots without ranges must remain usable by the
            // other sheet consumers; do not request an uncaptured dependency.
            if (string.IsNullOrWhiteSpace(name) || _sourceInputs.HasSourceDrift
                || !_sourceInputs.CanReadDroneAttackRanges11100
                || !TryReadDroneAttackRanges11100(out var ranges, out var modifiers)) return false;
            var matches = ranges.Where(r => r.Element("name")?.Value == name).ToArray();
            return matches is [var range] && SheetReceipt("WeaponRange", Guid.Empty, name, "", "ranges.xml",
                new XElement("weaponrange", new XElement(range), new XElement(modifiers)), out source);
        }
    }
}
