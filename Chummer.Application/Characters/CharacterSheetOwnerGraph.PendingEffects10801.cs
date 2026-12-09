using System.Xml.Linq;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    internal static void ReviewUnresolvedEffects10801(XElement root, ICharacterSourceDataContext context,
        List<CharacterLegacyQualityRecovery10790.QualityChange> pending, List<CharacterSheetOwnerSource> receipts, List<Func<bool>> rechecks)
    {
        if (Text(root, "gameedition", "") != "SR5" || !Flag(root, "created", false)
            || context is not ICharacterSheetOwnerSourceContext sources) return;
        foreach (var row in Node(root, "improvements")?.Elements("improvement") ?? [])
        {
            string kind = Text(row, "improvementsource", ""), name = Text(row, "sourcename", "");
            if (!Guid.TryParse(name, out var instance) || instance == Guid.Empty) continue;
            var owners = root.Descendants().Where(n => n.Elements("guid").Count() == 1 && n.Element("guid")!.Value == name).ToArray();
            if (kind == "Quality" && Text(row, "improvementttype", "") == "Text" && Text(row, "improvedname", "") == "Public Grid" && owners.Length == 0)
            {
                pending.Add(new("Unresolved saved effect", instance, Guid.Empty, "Public Grid — missing owner", "", "",
                    "This saved Text row has no owner in the character. Its original authority cannot be reconstructed from its label: " + row.ToString(SaveOptions.DisableFormatting),
                    "Keep the row unchanged. This review cannot assign it to the existing Grid Subscription, invent a removed owner, or discard it. Supply its original owner/rule authority or make a separate explicit correction. Spell registration and casting remain unavailable."));
                continue;
            }
            if (kind != "Power" || Text(row, "improvementttype", "") != "NativeLanguageLimit" || owners is not [var saved]
                || saved.Name != "power") continue;
            Guid sourceId = Id(saved, Node(saved, "sourceid") is null ? "id" : "sourceid");
            if (sourceId != Guid.Parse("44f0bbba-184a-4e76-93de-19862ac6607b")
                || !sources.TryResolveSheetOwnerSource("Power", sourceId, out var receipt) || receipt is null
                || Text(saved, "name") != receipt.Name) continue;
            var source = Parse(receipt.SourceXml);
            if (Node(source, "bonus")?.HasElements == true || Node(source, "firstlevelbonus")?.HasElements == true) continue;
            receipts.Add(receipt);
            rechecks.Add(() => sources.TryResolveSheetOwnerSource("Power", sourceId, out var final) && final == receipt);
            pending.Add(new("Unresolved saved effect", instance, sourceId, receipt.Name, receipt.SourceBook, Text(source, "page"),
                "This owned power retains a NativeLanguageLimit modifier that its selected source does not grant: " + row.ToString(SaveOptions.DisableFormatting),
                "Keep the power, its investment and this saved modifier unchanged. The historical effect needs its actual supporting rule source or a separate explicit correction; this review cannot create that authority or silently remove the modifier. Spell registration and casting remain unavailable."));
        }
    }
}
