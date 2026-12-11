using System.Xml.Linq;
using Chummer.Application.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext
    {
        public bool TryResolveSheetInstalledSource(IReadOnlyList<CharacterSheetOwnerSource> parents,
            string kind, string identity, out CharacterSheetOwnerSource? source)
        {
            using IDisposable scope = _sourceInputs.Enter();
            source = null;
            if (parents.Count is < 1 or > 16 || _sourceInputs.HasSourceDrift
                || !TryResolveSheetOwnerSource(parents[0].Kind, parents[0].SourceId, out var parent)
                || parent is null || parent != parents[0]) return false;
            var visited = new HashSet<(string, Guid)> { (parent.Kind, parent.SourceId) };
            foreach (var expected in parents.Skip(1))
            {
                if (!visited.Add((expected.Kind, expected.SourceId))
                    || !TryResolveInstalledChild1807(parent, expected.Kind, expected.SourceId.ToString("D"), out var child)
                    || child is null || child != expected) return false;
                parent = child;
            }
            return TryResolveInstalledChild1807(parent, kind, identity, out source) && !_sourceInputs.HasSourceDrift;
        }

        private bool TryResolveInstalledChild1807(CharacterSheetOwnerSource parent, string kind, string identity,
            out CharacterSheetOwnerSource? source)
        {
            source = null;
            bool accessory = parent.Kind == "Weapon" && kind == "WeaponAccessory";
            bool gear = parent.Kind is "Gear" or "WeaponAccessory" or "Cyberware" or "Bioware" && kind == "Gear";
            if ((!accessory && !gear) || string.IsNullOrWhiteSpace(identity)) return false;
            var declaration = XElement.Parse(parent.SourceXml);
            var containers = declaration.Elements(accessory ? "accessories" : "gears").ToArray();
            if (containers is not [var container] || container.Attributes().Any(a => !gear
                    || a.Name != "startcollapsed" || !bool.TryParse(a.Value, out _))) return false;
            string entry = accessory ? "accessory" : "usegear";
            if (container.Elements().Any(e => e.Name != entry)
                || container.Nodes().Any(n => n is not XElement && n is not XComment
                    && (n is not XText text || !string.IsNullOrWhiteSpace(text.Value)))) return false;

            // Inventory only: preserve the effective catalog, raw duplicate checks,
            // custom inputs and drift fence. Restore book filtering before policy
            // receipt construction. Never cache this as an ordinary sheet source.
            XElement? row;
            string name, book;
            Guid id;
            bool previous = _readingSourcebooks800;
            try
            {
                _readingSourcebooks800 = true;
                var location = SheetLocation(kind);
                if (!TryEnumerateTargets(location.File, [location.Container], location.Entry, out var rows)) return false;
                bool byId = Guid.TryParse(identity, out var requested);
                var matches = rows.Where(r => byId ? Guid.TryParse(r.Element("id")?.Value, out var candidate) && candidate == requested
                    : r.Element("name")?.Value == identity).ToArray();
                if (matches is not [var selected] || !Guid.TryParse(selected.Element("id")?.Value, out id)
                    || !TryResolveTarget(location.File, [location.Container], location.Entry, id.ToString("D"), "",
                        out row, out bool ambiguous, inspectIdentity: true)
                    || row is null || ambiguous || !SheetOwnerIdentity(kind, row, location.Entry, id, out name, out book)
                    || rows.Count(r => r.Element("name")?.Value == name) != 1) return false;
            }
            finally { _readingSourcebooks800 = previous; }
            var instructions = container.Elements().Where(e => e.Element("name")?.Value == name).ToArray();
            if (instructions is not [var instruction] || instruction.HasAttributes
                || instruction.Nodes().Any(n => n is not XElement && n is not XComment
                    && (n is not XText text || !string.IsNullOrWhiteSpace(text.Value)))
                || instruction.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
                || instruction.Elements().Any(e => e.HasAttributes || e.HasElements || e.Name.Namespace != XNamespace.None
                    || !(accessory ? e.Name.LocalName == "name"
                        : e.Name.LocalName is "name" or "category" or "rating" or "capacity" or "maxrating"))
                || gear && instruction.Element("category")?.Value != row.Element("category")?.Value) return false;
            return SheetReceipt(kind, id, name, book, SheetLocation(kind).File, row, out source)
                && source!.ProfileDigest == parent.ProfileDigest && source.PolicyDigest == parent.PolicyDigest
                && !_sourceInputs.HasSourceDrift;
        }
    }
}
