using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace Chummer.Application.Characters;

// Capability implemented by the current, character-bound source context. Saved mount
// strings alone never grant authority, and older resolvers fail closed.
public interface ICharacterModularCyberwareSourceContext
{
    bool TryResolveModularCyberwareSource(Guid sourceId, out CharacterModularCyberwareSource? source);
}

public sealed record CharacterModularCyberwareSource(string DefinitionXml, string Authority);
public sealed record CharacterModularCyberwareTarget(Guid? MountId, string Label)
{
    public string? ConnectorName { get; init; }
    public string? ConnectorSide { get; init; }
    public int PhysicalMonitorBoxChange { get; init; }
    public Guid? ReplacedModuleId { get; init; }
    public string? ReplacedModuleName { get; init; }
    public int ReplacedAccessoryCount { get; init; }
}
public sealed record CharacterModularCyberwareReview(Guid ModuleId, string Name, Guid? CurrentMountId,
    IReadOnlyList<CharacterModularCyberwareTarget> Targets, string Revision)
{
    public int FittedAccessoryCount { get; init; }
}

/// <summary>
/// Moves an owned assembly between inventory and a compatible connector.
/// The sheet owns the fitted accessories and the saved condition monitor improvement.
/// </summary>
public static class CharacterModularCyberware
{
    private sealed record Node(XElement Saved, XElement Source, Guid Id, string Mount, string Plug,
        string Side, string Grade, string Authority);

    private sealed record Inventory(XDocument Document, XElement Wares, List<Node> Nodes, string Revision);

    public static CharacterModularCyberwareReview Review(string xml, Guid moduleId,
        ICharacterSourceDataResolver resolver)
        => ReadModule(ReadInventory(xml, resolver), moduleId).Review;

    public static CharacterModularCyberwareReview ReviewIncludingReplacements(string xml, Guid moduleId,
        ICharacterSourceDataResolver resolver)
        => ReadModule(ReadInventory(xml, resolver), moduleId, includeReplacements: true).Review;

    public static string Apply(string xml, Guid moduleId, Guid? mountId, string expectedRevision,
        ICharacterSourceDataResolver resolver)
        => Apply(xml, moduleId, mountId, expectedRevision, resolver, null);

    public static string Apply(string xml, Guid moduleId, Guid? mountId, string expectedRevision,
        ICharacterSourceDataResolver resolver, Guid? replacedModuleId)
    {
        var inventory = ReadInventory(xml, resolver);
        var current = ReadModule(inventory, moduleId, includeReplacements: replacedModuleId.HasValue);
        if (current.Review.Revision != expectedRevision
            || !current.Review.Targets.Any(t => t.MountId == mountId && t.ReplacedModuleId == replacedModuleId))
            throw new InvalidOperationException("The module, mount, rules or runner changed. Reopen and review again.");
        XElement destination = current.Root;
        if (mountId is { } id)
        {
            XElement connector = current.Nodes.Single(n => n.Id == id).Saved;
            XElement? children = connector.Elements("children").SingleOrDefault();
            if (children is null) { children = new XElement("children"); connector.Add(children); }
            destination = children;
        }
        // Both assemblies move within this private document before a single workspace write.
        if (replacedModuleId is { } outgoingId)
        {
            var outgoing = ReadModule(inventory, outgoingId);
            MoveAssembly(outgoing.Module, outgoing.MonitorEffect, current.Root, false);
        }
        MoveAssembly(current.Module, current.MonitorEffect, destination, mountId.HasValue);
        return current.Document.ToString(SaveOptions.DisableFormatting);
    }

    private static void MoveAssembly(XElement module, XElement? effect, XElement destination, bool equipped)
    {
        if (effect is not null) effect.Element("enabled")!.Value = equipped ? "1" : "0";
        module.Remove();
        destination.Add(module);
    }

    private static Inventory ReadInventory(string xml, ICharacterSourceDataResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        XDocument document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
        XElement character = document.Root is { Name.LocalName: "character" } root && root.Name.Namespace == XNamespace.None
            ? root : throw new InvalidOperationException("A native SR5 character is required.");
        if (!bool.TryParse(Scalar(character, "created"), out bool created) || !created
            || Scalar(character, "gameedition", "5") is not ("5" or "SR5"))
            throw new InvalidOperationException("Open an existing SR5 Career character.");
        if (resolver.TryCreateContext(xml) is not ICharacterModularCyberwareSourceContext sources)
            throw new InvalidOperationException("Current modular cyberware rules are unavailable.");
        XElement wares = character.Elements("cyberwares").Single();
        var nodes = new List<Node>();
        var identities = new HashSet<Guid>();
        void Visit(XElement container, int depth)
        {
            if (depth > 32 || container.Elements().Any(e => e.Name != "cyberware"))
                throw new InvalidOperationException("Unsupported cyberware hierarchy.");
            foreach (XElement saved in container.Elements("cyberware"))
            {
                if (identities.Count >= 512 || !Guid.TryParse(Scalar(saved, "guid"), out Guid id)
                    || id == Guid.Empty || !identities.Add(id))
                    throw new InvalidOperationException("Cyberware instance identity is ambiguous.");
                // Resolve every Cyberware definition so deleting a saved plug field cannot
                // hide an occupied connector. Ordinary Bioware remains outside this graph.
                string mount = Scalar(saved, "hasmodularmount", "");
                string plug = Scalar(saved, "plugsintomodularmount", "");
                if (Scalar(saved, "improvementsource", "Cyberware") != "Bioware"
                    || mount.Length != 0 || plug.Length != 0)
                {
                    if (Scalar(saved, "improvementsource", "Cyberware") != "Cyberware"
                        || !Guid.TryParse(Scalar(saved, "sourceid"), out Guid sourceId)
                        || !sources.TryResolveModularCyberwareSource(sourceId, out var resolved) || resolved is null)
                        throw new InvalidOperationException("An exact enabled cyberware source is required.");
                    XElement source = XElement.Parse(resolved.DefinitionXml);
                    if (!Guid.TryParse(Scalar(source, "id"), out Guid resolvedId) || resolvedId != sourceId
                        || string.IsNullOrWhiteSpace(resolved.Authority)
                        || mount != Scalar(source, "modularmount", "") || plug != Scalar(source, "mountsto", "")
                        || Scalar(saved, "name") != Scalar(source, "name")
                        || Scalar(saved, "blocksmounts", "") != Scalar(source, "blocksmounts", ""))
                        throw new InvalidOperationException("Saved mount metadata differs from current sources.");
                    string side = Scalar(saved, "location", "");
                    if (side is not ("" or "Left" or "Right"))
                        throw new InvalidOperationException("Unsupported cyberlimb side.");
                    nodes.Add(new(saved, source, id, mount, plug, side, Scalar(saved, "grade"), resolved.Authority));
                }
                XElement? children = saved.Elements("children").SingleOrDefault();
                if (children is not null) Visit(children, depth + 1);
            }
        }
        Visit(wares, 0);
        string revision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            "chummer.modular-owned/v1\0" + xml + "\0" + string.Join('\0', nodes.Select(n => n.Authority + "\0" + n.Source)))));
        return new(document, wares, nodes, revision);
    }

    private static (XDocument Document, XElement Root, XElement Module, XElement? MonitorEffect, List<Node> Nodes,
        CharacterModularCyberwareReview Review) ReadModule(Inventory inventory, Guid moduleId, bool includeReplacements = false)
    {
        var (document, wares, nodes, revision) = inventory;
        var character = document.Root!;
        Node module = nodes.Single(n => n.Id == moduleId);
        if (module.Plug.Length == 0 || module.Grade.Length == 0)
            throw new InvalidOperationException("Choose an owned modular cyberlimb.");
        // ParentID denotes included/generated ownership in Chummer, NOT the structural
        // parent. Do not rewrite it to the new mount. Such included modules cannot move.
        string parentId = Scalar(module.Saved, "parentid", "");
        if (parentId.Length != 0 && parentId != Guid.Empty.ToString("D"))
            throw new InvalidOperationException("Included cyberware cannot be moved independently.");
        Node? parent = module.Saved.Parent == wares ? null
            : nodes.SingleOrDefault(n => n.Saved == module.Saved.Parent?.Parent);
        if (module.Saved.Parent != wares && (parent is null || parent.Mount != module.Plug))
            throw new InvalidOperationException("The saved module is not attached to its exact mount.");
        RequireMovableEquipment(module);
        var accessories = ReadFittedAccessories(module, nodes);
        var improvements = character.Elements("improvements").SingleOrDefault()?.Elements().ToArray() ?? [];
        foreach (var accessory in accessories)
            if (OwnedRows(improvements, accessory.Id).Length != 0)
                throw new InvalidOperationException("A fitted accessory has effects that need a separate review.");

        var ownedEffects = OwnedRows(improvements, module.Id);
        var monitorEffect = ReadMonitorEffect(module, ownedEffects, parent is not null);
        if (monitorEffect is not null && parent is not null && (parent.Plug.Length != 0 || HasPluggedAncestor(parent)))
            throw new InvalidOperationException("This assembly needs a directly installed connector.");
        int monitorBoxes = monitorEffect is null ? 0 : 1;
        var targets = new List<CharacterModularCyberwareTarget>();
        if (parent is not null) targets.Add(new(null, "Detach to owned inventory") { PhysicalMonitorBoxChange = -monitorBoxes });
        foreach (Node candidate in nodes)
        {
            if (candidate.Id == moduleId || candidate.Mount != module.Plug
                || (module.Side.Length != 0 && candidate.Side != module.Side) || candidate.Grade != module.Grade
                || candidate.Saved.Ancestors().Contains(module.Saved)
                || (monitorEffect is not null && (candidate.Plug.Length != 0 || HasPluggedAncestor(candidate)))) continue;
            string connectorName = Scalar(candidate.Source, "name");
            string connectorLabel = $"{connectorName} · {candidate.Side} · {candidate.Id.ToString("N")[..8]}";
            var children = candidate.Saved.Elements("children").SelectMany(e => e.Elements("cyberware")).ToArray();
            if (!children.Any(e => Scalar(e, "plugsintomodularmount", "") == candidate.Mount))
            {
                targets.Add(new(candidate.Id, connectorLabel)
                {
                    ConnectorName = connectorName,
                    ConnectorSide = candidate.Side,
                    PhysicalMonitorBoxChange = parent is null ? monitorBoxes : 0
                });
                continue;
            }
            if (!includeReplacements || parent is not null || children.Length != 1) continue;
            var occupant = nodes.Single(n => n.Saved == children[0]);
            if (occupant.Grade != candidate.Grade || (occupant.Side.Length != 0 && occupant.Side != candidate.Side)) continue;
            // A connector can be occupied by a fixed or effect-bearing assembly that cannot be detached.
            // The same Core check that admits a stand-alone detach must admit the outgoing half.
            CharacterModularCyberwareReview outgoing;
            try { outgoing = ReadModule(inventory, occupant.Id).Review; }
            catch (InvalidOperationException) { continue; }
            var detach = outgoing.Targets.SingleOrDefault(t => t.MountId is null);
            if (outgoing.CurrentMountId != candidate.Id || detach is null) continue;
            targets.Add(new(candidate.Id, $"{connectorLabel} · replace {outgoing.Name}")
            {
                ConnectorName = connectorName,
                ConnectorSide = candidate.Side,
                ReplacedModuleId = occupant.Id,
                ReplacedModuleName = outgoing.Name,
                ReplacedAccessoryCount = outgoing.FittedAccessoryCount,
                PhysicalMonitorBoxChange = monitorBoxes + detach.PhysicalMonitorBoxChange
            });
        }
        return (document, wares, module.Saved, monitorEffect, nodes,
            new(moduleId, Scalar(module.Saved, "customname", "") is { Length: > 0 } label ? label : Scalar(module.Source, "name"),
                parent?.Id, targets, revision) { FittedAccessoryCount = accessories.Length });
    }

    internal static Dictionary<Guid, bool> ConditionMonitorOwners(string xml, XElement root, ICharacterSourceDataResolver resolver)
    {
        var owners = new Dictionary<Guid, bool>();
        var wares = root.Element("cyberwares");
        if (wares is null || !wares.Descendants("cyberware").Any(e =>
            Scalar(e, "plugsintomodularmount", "") is "shoulder" or "hip")) return owners;
        var inventory = ReadInventory(xml, resolver);
        foreach (var node in inventory.Nodes.Where(n => n.Plug is "shoulder" or "hip"))
        {
            var (saved, instance, plug) = (node.Saved, node.Id, node.Plug);
            var assembly = ReadModule(inventory, instance);
            if (assembly.MonitorEffect is null) continue;
            bool active = assembly.Review.CurrentMountId.HasValue;
            owners.Add(instance, active);
            foreach (var child in saved.Elements("children").Elements("cyberware"))
                owners.Add(Guid.Parse(Scalar(child, "guid")), active);
            var connectorIds = assembly.Review.Targets.Select(t => t.MountId).Append(assembly.Review.CurrentMountId);
            foreach (var connectorId in connectorIds.OfType<Guid>().Distinct())
            {
                var connector = assembly.Nodes.Single(n => n.Id == connectorId);
                if (connector.Saved.Parent != assembly.Root || connector.Plug.Length != 0 ||
                    Scalar(connector.Source, "limbslot") != (plug == "shoulder" ? "arm" : "leg") ||
                    connector.Side != Scalar(saved, "location", "") || connector.Grade != Scalar(saved, "grade") ||
                    connector.Source.Elements("bonus").Any() || connector.Saved.Elements("bonus").Any(e => e.HasElements) ||
                    connector.Saved.Elements("children").Elements().Count() > 1)
                    throw new InvalidOperationException("Unresolved modular connector in the saved condition monitor.");
                RequireMovableEquipment(connector);
                owners[connectorId] = true;
            }
        }
        return owners;
    }

    private static bool HasPluggedAncestor(Node node) => node.Saved.Ancestors("cyberware")
        .Any(ancestor => Scalar(ancestor, "plugsintomodularmount", "").Length != 0);

    private static XElement[] OwnedRows(XElement[] improvements, Guid owner) => improvements
        .Where(e => Scalar(e, "sourcename", "").StartsWith(owner.ToString("D"), StringComparison.OrdinalIgnoreCase))
        .ToArray();

    private static void RequireMovableEquipment(Node node)
    {
        string[] generatedOrActive = ["wirelessbonus", "pairbonus", "wirelesspairbonus", "addweapon", "addvehicle", "gears", "subsystems"];
        if (node.Saved.Descendants().Any(e => e.Name.LocalName is "gear" or "weapon" or "vehicle")
            || generatedOrActive.Any(name => node.Source.Elements(name).Any() ||
                node.Saved.Elements(name).Any(e => e.HasElements || !string.IsNullOrWhiteSpace(e.Value)))
            || new[] { "weaponguid", "vehicleguid" }.Any(name =>
                Scalar(node.Saved, name, "") is { Length: > 0 } id && id != Guid.Empty.ToString("D")))
            throw new InvalidOperationException("This assembly has generated equipment or additional effects.");
    }

    private static Node[] ReadFittedAccessories(Node module, List<Node> nodes)
    {
        var children = module.Saved.Elements("children").SingleOrDefault()?.Elements().ToArray() ?? [];
        if (children.Length == 0) return [];
        string available = Scalar(module.Source, "capacity");
        if (Scalar(module.Saved, "capacity", available) != available ||
            !int.TryParse(available, NumberStyles.None, CultureInfo.InvariantCulture, out int remaining))
            throw new InvalidOperationException("The capacity of this modular limb cannot be verified.");
        var accessories = new List<Node>(children.Length);
        foreach (var child in children)
        {
            var accessory = nodes.SingleOrDefault(n => ReferenceEquals(n.Saved, child));
            if (accessory is null || Scalar(accessory.Source, "category") != "Cyberlimb Accessory"
                || Scalar(child, "category") != "Cyberlimb Accessory"
                || accessory.Plug.Length != 0 || accessory.Mount.Length != 0
                || accessory.Source.Elements("bonus").Any()
                || child.Elements("bonus").Any(e => e.HasElements || !string.IsNullOrWhiteSpace(e.Value))
                || child.Elements("children").Any(e => e.HasElements)
                || Scalar(child, "parentid", "") is { Length: > 0 } parent && parent != Guid.Empty.ToString("D"))
                throw new InvalidOperationException("A fitted accessory has unsupported ownership or effects.");
            RequireMovableEquipment(accessory);
            var capacity = Scalar(accessory.Source, "capacity");
            if (capacity.Length < 3 || capacity[0] != '[' || capacity[^1] != ']'
                || !int.TryParse(capacity.AsSpan(1, capacity.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out int used)
                || used <= 0 || used > remaining || Scalar(child, "capacity", capacity) != capacity)
                throw new InvalidOperationException("The fitted accessories exceed the verified limb capacity.");
            remaining -= used;
            accessories.Add(accessory);
        }
        return accessories.ToArray();
    }

    private static XElement? ReadMonitorEffect(Node module, XElement[] rows, bool equipped)
    {
        var source = module.Source.Elements("bonus").SingleOrDefault();
        var saved = module.Saved.Elements("bonus").SingleOrDefault();
        if (source is null && (saved is null || !saved.HasElements && string.IsNullOrWhiteSpace(saved.Value)) && rows.Length == 0)
            return null;

        // Stock full limbs grant one physical box. Check the retained definition and its exact existing improvement.
        var physical = new XElement("bonus", new XElement("conditionmonitor", new XElement("physical", 1)));
        if (!XNode.DeepEquals(source, physical) || saved is null ||
            !XNode.DeepEquals(XElement.Parse(saved.ToString(SaveOptions.DisableFormatting)), physical)
            || rows.Length != 1 || rows[0].Name != "improvement" ||
            !CharacterSheetOwnerGraph.IsModularPhysicalMonitorRow(module.Id, equipped, rows[0]))
            throw new InvalidOperationException("The limb's saved improvements do not match its current rules.");
        return rows[0];
    }

    private static string Scalar(XElement element, string name, string? fallback = null)
    {
        XElement[] values = element.Elements(name).ToArray();
        if (values.Length == 0 && fallback is not null) return fallback;
        if (values.Length != 1 || values[0].HasElements || values[0].HasAttributes)
            throw new InvalidOperationException($"Ambiguous cyberware field: {name}.");
        return values[0].Value;
    }
}
