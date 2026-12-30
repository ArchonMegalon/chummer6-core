using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;

namespace Chummer.Rulesets.Sr6;

/// <summary>Reads the edition-owned persisted projection without running effects,
/// rebuilding creation values or granting authority to XML provenance labels.</summary>
internal static class Sr6SheetDerivedProjection
{
    internal static XElement ReadRoot(string payload)
    {
        using var input = new StringReader(payload.TrimStart('\uFEFF'));
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 64 * 1024 * 1024
        });
        return XElement.Load(reader);
    }

    internal static Sr6SheetDerivedSection Parse(WorkspacePayloadEnvelope envelope)
    {
        if (!string.Equals(envelope.RulesetId?.Trim(), RulesetDefaults.Sr6, StringComparison.OrdinalIgnoreCase)
            || envelope.SchemaVersion != Sr6WorkspaceCodec.SchemaVersion
            || envelope.PayloadKind != Sr6WorkspaceCodec.Sr6PayloadKind)
            return Sr6SheetDerivedSection.Unavailable("sr6_sheet_envelope_mismatch");

        if (string.IsNullOrWhiteSpace(envelope.Payload))
            return Sr6SheetDerivedSection.Unavailable("sr6_sheet_invalid_xml");

        XElement? root;
        try
        {
            root = ReadRoot(envelope.Payload);
        }
        catch (XmlException)
        {
            return Sr6SheetDerivedSection.Unavailable("sr6_sheet_invalid_xml");
        }

        try
        {
            if (root is null || CharacterXmlEditionResolver.Resolve(root) != RulesetDefaults.Sr6)
                return Sr6SheetDerivedSection.Unavailable("sr6_sheet_edition_mismatch");
        }
        catch (XmlException)
        {
            return Sr6SheetDerivedSection.Unavailable("sr6_sheet_edition_mismatch");
        }

        // Both lifecycle stages are native read-only projections. Multiple
        // containers, including a stale draft beside a finalized one, are ambiguous.
        XElement[] projections = root.Elements().Where(element =>
            element.Name.LocalName is "sr6creation" or "sr6creationprojection").Take(2).ToArray();
        if (projections.Length != 1)
            return Sr6SheetDerivedSection.Unavailable("sr6_sheet_projection_unavailable");
        XElement projection = projections[0];
        if (!bool.TryParse(Text(Child(root, "created")), out bool created)
            || !(created && projection.Name == "sr6creation" && (string?)projection.Attribute("stage") == "finalized"
                || !created && projection.Name == "sr6creationprojection"
                    && (string?)projection.Attribute("stage") == "materialized-draft"))
            return Sr6SheetDerivedSection.Unavailable("sr6_sheet_projection_unavailable");

        XElement? attributes = Child(projection, "passiveattributes");
        XElement? derived = Child(projection, "derived");
        if (attributes is null && derived is null)
            return Sr6SheetDerivedSection.Unavailable("sr6_sheet_projection_unavailable");

        // These IDs and meanings come from Sr6CreationPassiveValuesRules.Project;
        // Career rewrites the same rows. Overflow is capacity, not saved damage;
        // unarmored defense rating is separate from the defense dice pool.
        return new Sr6SheetDerivedSection(
            Array.AsReadOnly(Sr6CreationAttributeIds.Ordered.Select(id => Attribute(attributes, id)).ToArray()),
            Stat("physical-monitor"), Stat("stun-monitor"), Stat("overflow"),
            Stat("initiative-base"), Stat("initiative-dice"), Stat("unarmored-defense-rating"),
            Stat("defense-dice-pool"), Stat("unarmed-attack-rating"), null)
        {
            PhysicalDamage = Counter(root, "physicalcmfilled"),
            StunDamage = Counter(root, "stuncmfilled"),
            OverflowDamage = Counter(root, "physicalcmoverflow"),
            AvailableEdge = Counter(root, "sr6availableedge", Sr6EdgeProvider.MaximumEdgePoints)
        };

        int? Stat(string id)
        {
            int? value = Number(Child(Row(derived, "stat", id), "value"), 1);
            return id == "initiative-dice" && value > 5 ? null : value;
        }
    }

    // Field names, scalar syntax and Edge bounds follow Sr6PlayRules.TryReadState.
    // Unlike the mutation reader, an observation never supplies zero for absence.
    // Sr6SavedRunnerAuthority validates the transition history; this is display
    // data only. Do not clamp injury to current capacities or infer overflow from
    // a full monitor: existing overflow can survive a capacity increase.
    private static int? Counter(XElement root, string name, int maximum = int.MaxValue)
    {
        XElement? counter = Child(root, name);
        if (counter is null || counter.HasAttributes || counter.Nodes().Any(node => node is not XText))
            return null;
        return int.TryParse(counter.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            && value >= 0 && value <= maximum ? value : null;
    }

    private static Sr6SheetPassiveAttributeValue Attribute(XElement? attributes, string id)
    {
        XElement? row = Row(attributes, "attribute", id);
        int minimum = id is "Magic" or "Resonance" ? 0 : 1;
        int? natural = Number(Child(row, "natural"), minimum);
        int? bonus = Number(Child(row, "bonus"), 0);
        int? effective = Number(Child(row, "effective"), minimum);
        // Check representation consistency only. Never calculate a missing value.
        if (natural is null || bonus is null || effective is null
            || (long)natural.Value + bonus.Value != effective.Value)
            effective = null;
        return new(id, natural, bonus, effective);
    }

    private static XElement? Child(XElement? parent, string name)
    {
        XElement[] matches = parent?.Elements().Where(element => element.Name.LocalName == name).Take(2).ToArray() ?? [];
        return matches.Length == 1 && matches[0].Name == name ? matches[0] : null;
    }

    private static XElement? Row(XElement? parent, string name, string id)
    {
        XElement[] matches = parent?.Elements().Where(element => element.Name.LocalName == name
            && (string?)element.Attribute("id") == id).Take(2).ToArray() ?? [];
        return matches.Length == 1 && matches[0].Name == name ? matches[0] : null;
    }

    private static string? Text(XElement? element)
        => element is { HasElements: false, HasAttributes: false } ? element.Value.Trim() : null;

    private static int? Number(XElement? element, int minimum)
        => int.TryParse(Text(element), NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            && value >= minimum ? value : null;
}
