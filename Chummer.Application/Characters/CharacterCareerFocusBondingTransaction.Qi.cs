using System.Text.Json;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public static partial class CharacterCareerFocusBondingTransaction
{
    // Native selectpowers stores Power.CurrentDisplayName in Gear.Extra; the
    // improvement uses Name + Extra, not a power GUID. The command binds a GUID
    // as well, so identical labels or later retargeting never become authority.
    // Secondary/localized prompts and creating a new power remain unavailable.
    private static CharacterCareerFocusBondingPower ReadQiPower(XElement root, Guid id)
    {
        Need(Flag(root, "adept", false) && Flag(root, "magenabled", false), "focus_bonding_qi_requires_adept");
        var rows = Box(root, "powers").Elements().Where(x => x.Name == "power" && Identity(x) == id).ToArray();
        Need(rows.Length == 1 && !rows[0].HasAttributes && root.Descendants("guid")
            .Count(x => Guid.TryParse(x.Value, out var other) && other == id) == 1, "focus_bonding_power_identity_invalid");
        string name = Scalar(rows[0], "name"), extra = Scalar(rows[0], "extra");
        Need(name.Length is > 0 and <= 256 && name.Trim() == name && extra == "",
            "focus_bonding_power_secondary_choice_unavailable");
        Need(Box(root, "powers").Elements().Count(x => Scalar(x, "name") == name && Scalar(x, "extra") == extra) == 1,
            "focus_bonding_power_choice_ambiguous");
        return new(id, name, extra);
    }

    private static CharacterCareerFocusBondingPower ResolveQiPower(XElement root, XElement gear, Guid? requested)
    {
        string retained = Scalar(gear, "extra");
        if (Flag(gear, "bonded"))
        {
            var effects = OwnedEffects(root, Identity(gear));
            Need(effects.Length == 1 && Scalar(effects[0], "improvementttype") == "AdeptPowerFreePoints",
                "focus_bonding_qi_effect_invalid");
            var rows = Box(root, "powers").Elements().Where(x => Scalar(x, "name") == Scalar(effects[0], "improvedname")
                && Scalar(x, "extra") == Scalar(effects[0], "unique", "")).ToArray();
            Need(rows.Length == 1, "focus_bonding_power_binding_invalid");
            Guid id = Identity(rows[0]);
            Need(requested is null || requested == id, "focus_bonding_power_cannot_change");
            requested = id;
        }
        Need(requested is not null && requested != Guid.Empty, "focus_bonding_power_required");
        var power = ReadQiPower(root, requested.Value);
        Need(retained == power.DisplayName || !Flag(gear, "bonded") && retained == "", "focus_bonding_power_selection_mismatch");
        return power;
    }

    private static CharacterCareerFocusBondingEntry WithQiPowers(XElement root, CharacterCareerFocusBondingEntry entry)
    {
        if (entry.Name != "Qi Focus" || entry.UnsupportedReason is not null) return entry;
        try
        {
            Need(Flag(root, "adept", false) && Flag(root, "magenabled", false), "focus_bonding_qi_requires_adept");
            var gear = Box(root, "gears").Elements("gear").Single(x => Identity(x) == entry.GearId);
            if (entry.Bonded)
            {
                var power = ResolveQiPower(root, gear, null);
                return entry with { PowerId = power.PowerId, Powers = [power] };
            }
            var choices = new List<CharacterCareerFocusBondingPower>();
            foreach (var row in Box(root, "powers").Elements())
                try
                {
                    var power = ReadQiPower(root, Identity(row));
                    if (Scalar(gear, "extra") == "" || Scalar(gear, "extra") == power.DisplayName) choices.Add(power);
                }
                catch (Exception error) when (Malformed(error)) { }
            return entry with { Powers = choices.ToArray(), UnsupportedReason = choices.Count == 0
                ? "Qi bonding needs an existing owned power without a secondary choice matching the retained focus association." : null };
        }
        catch (Exception error) when (Malformed(error))
        { return entry with { UnsupportedReason = "Qi bonding requires a Career adept and an unambiguous owned power association." }; }
    }

    internal sealed record QiGrantProof11153(CharacterCareerPowerGrant Grant, string SourceXml, string ClauseXml, string Authority);

    internal static QiGrantProof11153 ProveQiGrant11153(XElement root, XElement effect, ICharacterSourceDataContext context)
    {
        var inventory = ReadInventory(root);
        Guid id = GuidValue(effect, "sourcename");
        var gear = inventory.Gear.Single(x => Identity(x) == id);
        Need(gear.Parent == Node(root, "gears") && Scalar(gear, "name") == "Qi Focus"
            && Flag(gear, "bonded") && Flag(gear, "equipped"), "focus_bonding_qi_grant_owner_invalid");
        Guid sourceId = GuidValue(gear, "sourceid");
        Need(context.TryResolveCareerGearPurchaseSource(sourceId, out var source) && source is not null
            && source.SourceId == sourceId && source.Name == "Qi Focus" && source.SourceBook == Scalar(gear, "source")
            && IsSourceDigest(source.CatalogDigest) && IsSourceDigest(source.ProfileDigest) && IsSourceDigest(source.CustomDataDigest),
            "focus_bonding_qi_source_unavailable");
        var node = Parse(source!.SourceXml, "gear");
        var power = ResolveQiPower(root, gear, null);
        var compiled = CompileFocus(gear, node, null, power);
        Need(EquivalentEffects(OwnedEffects(root, id), compiled) && EquivalentEffects([effect], compiled),
            "focus_bonding_qi_grant_drift");
        return new(new("Gear", id, sourceId, power.Name, power.Extra, 0, Integer(gear, "rating"), 0),
            source.SourceXml, node.Element("bonus")!.Element("selectpowers")!.Element("selectpower")!.ToString(SaveOptions.DisableFormatting),
            Hash(JsonSerializer.Serialize(source)));
    }
}
