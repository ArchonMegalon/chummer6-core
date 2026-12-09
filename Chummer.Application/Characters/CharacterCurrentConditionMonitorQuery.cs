using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

/// <summary>Projection of an already admitted saved runner; never grants damage-edit authority.</summary>
public static class CharacterCurrentConditionMonitorQuery
{
    public static CharacterConditionMonitorSection Project(WorkspaceStoredDocument saved,
        ICharacterSourceDataResolver sources, ICharacterCreationRuleSourceRecovery? recovery = null)
    {
        string xml = saved.Document.Content;
        if (xml.Length > 0 && xml[0] == '\uFEFF') xml = xml[1..];
        using var input = new StringReader(xml);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var root = XDocument.Load(reader).Root ?? throw new InvalidDataException("Missing character.");
        if (root.Name != "character" || !Boolean("created")) throw new InvalidDataException("Saved Career runner required.");
        // This legacy editor contract aliases alternate tracks to Physical/Stun
        // and includes biological recovery/overflow. AI reads use the separately
        // typed sheet AiCondition until the display/editor has an AI handler.
        if (Boolean("depenabled") || Boolean("ai"))
            throw new InvalidDataException("AI conditions require the typed Core/Home display handler.");
        // Absence is unknown, even when a legacy scalar reader defaults to zero.
        if (Text("physicalcmfilled") is null || Text("stuncmfilled") is null)
            throw new InvalidDataException("Saved condition damage is unavailable.");
        int physical = Integer("physicalcmfilled"), stun = Integer("stuncmfilled"), overflow = Integer("physicalcmoverflow");
        bool core = Boolean("physicalcmiscorecm"), matrix = Boolean("stuncmismatrixcm");
        if (physical < 0 || stun < 0 || overflow < 0) throw new InvalidDataException("Invalid saved damage.");
        if (core || matrix)
        {
            // Alternate tracks remain explicitly labelled, saved display fields.
            // They must never be substituted with ordinary BOD/WIL calculations.
            int physicalTrack = Integer("physicalcm"), stunTrack = Integer("stuncm");
            if (physicalTrack <= 0 || stunTrack <= 0 || stun > stunTrack)
                throw new InvalidDataException("Alternate saved tracks unavailable.");
            return new(physicalTrack, physical, overflow, Integer("physicalcmthresholdoffset"), Text("physicalcmnaturalrecovery") ?? "",
                stunTrack, stun, Integer("stuncmthresholdoffset"), Text("stuncmnaturalrecovery") ?? "", core, matrix, true);
        }

        // Damage remains cumulative. The display query reconciles any nonzero root
        // overflow declaration against current source-derived capacity; nested
        // Windows calculatedvalues are never used as current authority.
        var sheet = CharacterSheetDerivedQuery.ParseConditionDisplay9590(saved, sources, recovery);
        if (sheet.UnavailableReason is not null || sheet.AuthorityDigest is null || sheet.Condition is not { } condition
            || condition.PhysicalMaximum <= 0 || condition.StunMaximum <= 0 || stun > condition.StunMaximum)
            throw new InvalidDataException("Current condition calculation unavailable.");
        var bodies = sheet.Attributes.Where(x => x.Name == "BOD").ToArray();
        if (bodies.Length != 1 || bodies[0].Total <= 0)
            throw new InvalidDataException("Current overflow capacity unavailable.");
        int overflowCapacity = checked(bodies[0].Total + condition.OverflowModifier);
        if (overflowCapacity < 0 || physical > checked(condition.PhysicalMaximum + overflowCapacity))
            throw new InvalidDataException("Invalid current overflow capacity or damage.");
        var damaged = condition.WithDamage(Math.Min(physical, condition.PhysicalMaximum), stun);
        // This section's editor contract keeps cumulative filled boxes and an
        // overflow allowance. It must not replace either with current overflow damage.
        return new(condition.PhysicalMaximum, physical, overflowCapacity, damaged.PhysicalThresholdOffset,
            condition.PhysicalRecoveryPool.ToString(CultureInfo.InvariantCulture), condition.StunMaximum, stun,
            damaged.StunThresholdOffset, condition.StunRecoveryPool.ToString(CultureInfo.InvariantCulture), false, false, true)
        {
            SourceDerivedEditAvailable = true,
            SourceAuthorityDigest = sheet.AuthorityDigest,
            // Derived tracks are display data, not cached limits for the legacy
            // XML-only editor. Owner-bound Play commands resolve current sources
            // again before recording damage and transferring it to the save.
            LegacySavedEditAvailable = LegacyLimitMatches("physicalcm", condition.PhysicalMaximum)
                && LegacyLimitMatches("stuncm", condition.StunMaximum)
        };

        bool LegacyLimitMatches(string name, int maximum)
        {
            var nodes = root.Elements(name).ToArray();
            return nodes.Length == 1 && !nodes[0].HasElements && !nodes[0].HasAttributes
                && int.TryParse(nodes[0].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int limit)
                && limit is > 0 and <= 1000 && limit == maximum;
        }

        string? Text(string name)
        {
            var nodes = root.Elements(name).ToArray();
            if (nodes.Length > 1 || nodes.Any(x => x.HasElements || x.HasAttributes))
                throw new InvalidDataException("Malformed condition scalar.");
            return nodes.SingleOrDefault()?.Value;
        }
        int Integer(string name)
        {
            string? text = Text(name);
            return text is null ? 0 : int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                ? value : throw new InvalidDataException("Invalid condition number.");
        }
        bool Boolean(string name)
        {
            string? text = Text(name);
            return text is null ? false : bool.TryParse(text, out bool value)
                ? value : throw new InvalidDataException("Invalid condition flag.");
        }
    }
}
