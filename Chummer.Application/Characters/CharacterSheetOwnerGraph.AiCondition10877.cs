using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private Owner? AiHome10877()
    {
        Need(ImportedArtificialIntelligence10863, "ai-source-identity-required", "condition");
        var homes = owners.Where(o => o.Kind is "Gear" or "Vehicle" or "Armor" or "Weapon" or "Cyberware"
            && Flag(o.Saved, "homenode", false)).ToArray();
        Need(homes.Length <= 1, "home-matrix-owner-conflict", "owners");
        if (homes.Length == 0) return null;
        var home = homes[0];
        // Vehicle Core uses a different physical monitor and Pilot/DP rules.
        // Nested/non-gear homes and living-persona effects are not this consumer.
        Need(home.Kind == "Gear" && home.Saved.Parent?.Parent == root && home.Enabled
            && !suppressedOwners.Contains(home.Id) && Dec(home.Saved, "qty", 1) == 1
            && home.SourceId != LivingPersona5082
            && Text(home.Source, "canformpersona", "").Contains("Self", StringComparison.Ordinal),
            "ai-home-matrix-owner-unconsumed", home.Path);
        return home;
    }

    internal CharacterSheetAiConditionValues AiCondition10877(IReadOnlyDictionary<string, int> attributes,
        IReadOnlyList<CharacterSheetMatrixDeviceValue> devices)
    {
        var home = AiHome10877();
        Need(Int(root, "physicalcmoverflow", 0) == 0, "ai-core-overflow-unconsumed", "condition");
        // Optional legacy display flags never establish identity; validate shape.
        _ = Flag(root, "physicalcmiscorecm", false);
        _ = Flag(root, "stuncmismatrixcm", false);
        int coreFilled = Damage(root, "physicalcmfilled"), backing = Damage(root, "stuncmfilled");
        Need(attributes.TryGetValue("DEP", out int depth) && depth > 0, "ai-depth-required", "condition");
        // Pinned Character.PhysicalCM (sync) uses DEP. GetPhysicalCMAsync reads
        // BOD instead: a documented legacy discrepancy, not biological authority.
        int coreMaximum = checked(8 + (depth + 1) / 2 + Rounded("PhysicalCM"));
        int threshold = checked(3 + Rounded("CMThreshold"));
        Need(coreMaximum is > 0 and <= 100 && threshold > 0, "ai-condition-range", "condition");
        bool ignore = Effects.Any(e => Text(e, "improvementttype") == "IgnoreCMPenaltyPhysical" && Active(e));
        // Character.PhysicalCMThresholdOffset treats AI like an ignored Stun
        // track. StunCMThresholdOffset is int.MaxValue for AI in BOTH versions:
        // Home Matrix damage never contributes a wound penalty.
        int offset = ignore ? int.MaxValue
            : CharacterCreationEssenceRules1222.Round(Channel("CMThresholdOffset") + Channel("CMSharedThresholdOffset"));
        int wound = ignore ? 0 : checked(Math.Min(0, offset - Math.Min(coreFilled, coreMaximum)) / threshold);
        CharacterSheetAiHomeMatrix? matrix = null;
        if (home is not null)
        {
            var device = devices.SingleOrDefault(d => d.OwnerId == home.Id && d.SourceId == home.SourceId);
            Need(device is not null && device.DeviceRating >= 0, "ai-home-matrix-projection-required", home.Path);
            int maximum = checked(8 + (device!.DeviceRating + 1) / 2 + Bonus(home));
            Need(maximum is > 0 and <= 100, "ai-home-matrix-range", home.Path);
            matrix = new(home.Id, home.SourceId, CharacterCreationFinalizationDigest.Compute(
                home.Source.ToString(SaveOptions.DisableFormatting)), Text(home.Source, "name"), device.DeviceRating,
                new(Damage(home.Saved, "matrixcmfilled"), maximum));
        }
        return new(new(coreFilled, coreMaximum), matrix, backing, threshold, offset, ignore, wound);

        int Bonus(Owner owner)
        {
            // Gear.TotalBonusMatrixBoxes: own source bonus plus equipped children.
            // No saved bonus cache or unconsumed matrixcm expression is authority.
            Need(Empty3474(owner.Source, "matrixcm") && Empty3474(owner.Saved, "matrixcm"),
                "ai-home-matrix-expression-unconsumed", owner.Path);
            int bonus = Int(owner.Source, "matrixcmbonus", 0);
            Need(Int(owner.Saved, "matrixcmbonus", 0) == bonus, "ai-home-matrix-bonus-source-mismatch", owner.Path);
            foreach (var child in Node(owner.Saved, "children")?.Elements("gear") ?? [])
            {
                var bound = owners.Single(o => ReferenceEquals(o.Saved, child));
                int childBonus = Bonus(bound); // validate even disabled saved children
                if (Flag(child, "equipped", false)) bonus = checked(bonus + childBonus);
            }
            return bonus;
        }

        static int Damage(XElement node, string field)
        {
            int value = Int(node, field, 0);
            Need(value is >= 0 and <= 1000000, "ai-condition-damage-invalid", field);
            return value;
        }
    }
}
