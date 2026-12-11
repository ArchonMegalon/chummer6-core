using System.Globalization;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>Historical reservation integrity and lossless append of already admitted installations.
/// Digests establish identity, not write authority; the store admits only the typed transaction.</summary>
public static class CharacterCreationAugmentationRules
{
    public static string DraftDigest(CharacterCreationAugmentationDraft draft)
        => CharacterCreationFinalizationDigest.Compute(draft with { DraftDigest = string.Empty });
    public static string PreviewDigest(CharacterCreationAugmentationPreview preview)
        => CharacterCreationFinalizationDigest.Compute(preview with { PreviewDigest = string.Empty });
    public static string ReceiptDigest(CharacterCreationAugmentationReceipt receipt)
        => CharacterCreationFinalizationDigest.Compute(receipt with { ReceiptDigest = string.Empty });

    public static string ContextDigest(WorkspaceStoredDocument saved)
    {
        var a = saved.Document.AuxiliaryState;
        return CharacterCreationFinalizationDigest.Compute(new { Schema = "sr5-create-augmentation-context/v1",
            saved.Id, Raw = CharacterCreationFinalizationDigest.ComputeUtf8(saved.Document.Content),
            a.CharacterCreationBootstrapBinding, a.CharacterCreationPrerequisiteDraft, a.CharacterCreationAttributesDraft,
            a.CharacterCreationSkillsDraft, a.CharacterCreationQualitiesDraft, a.CharacterCreationMagicResonanceDraft });
    }

    public static bool IsValidLedger(CharacterWorkspaceId id, long revision, CharacterCreationAugmentationDraft? draft,
        IReadOnlyList<CharacterCreationAugmentationReceipt>? receipts)
    {
        if (draft is null) return receipts is null;
        if (receipts is not { Count: > 0 and <= 128 }) return false;
        try
        {
            string previous = string.Empty;
            string? owner = null;
            long priorRevision = 0;
            CharacterCreationAugmentationDraft? priorDraft = null;
            var operations = new HashSet<Guid>();
            foreach (var receipt in receipts)
            {
                if (receipt is null || string.IsNullOrWhiteSpace(receipt.OwnerId) || receipt.WorkspaceId != id
                    || receipt.OperationId == Guid.Empty || !operations.Add(receipt.OperationId)
                    || receipt.PreviousRevision < priorRevision || receipt.PreviousRevision < 1
                    || receipt.PreviousRevision == long.MaxValue || receipt.ContentRevision != receipt.PreviousRevision + 1
                    || receipt.ContentRevision > revision || receipt.PreviousReceiptDigest != previous
                    || !CharacterCreationFinalizationDigest.IsCanonical(receipt.CommandDigest)
                    || receipt.ReceiptDigest != ReceiptDigest(receipt) || !IsValidDraft(receipt.Draft)
                    || owner is not null && owner != receipt.OwnerId
                    || receipt.Draft.Lines.Count != (priorDraft?.Lines.Count ?? 0) + 1
                    || priorDraft is not null && (receipt.Draft.ContextDigest != priorDraft.ContextDigest
                        || !Same(receipt.Draft.Lines.Take(priorDraft.Lines.Count).ToArray(), priorDraft.Lines))) return false;
                owner = receipt.OwnerId; previous = receipt.ReceiptDigest; priorRevision = receipt.ContentRevision;
                priorDraft = receipt.Draft;
            }
            return Same(priorDraft, draft);
        }
        catch (Exception error) when (error is ArgumentException or OverflowException or InvalidOperationException
            or System.Xml.XmlException) { return false; }
    }

    public static bool IsValidDraft(CharacterCreationAugmentationDraft? draft)
    {
        if (draft is null || !CharacterCreationFinalizationDigest.IsCanonical(draft.ContextDigest) || draft.DraftDigest != DraftDigest(draft)
            || draft.Lines is not { Count: > 0 and <= 128 } || draft.SpecialAttributeEffects is null
            || draft.Lines.Any(l => l is null) || draft.SpecialAttributeEffects.Any(e => e is null)
            || draft.Lines.Select(l => l.InstanceId).Distinct().Count() != draft.Lines.Count) return false;
        decimal cost = 0;
        foreach (var line in draft.Lines)
        {
            if (line.Selection is null || line.Quote is not { Allowed: true, BlockReason: null } quote
                || quote.Selection != line.Selection || line.Selection.Quantity != 1 || line.Selection.FreeCost
                || line.Selection.MarkupPercent != 0 || line.Selection.BlackMarketDiscount || line.Selection.EssenceDiscountPercent != 0
                || !Enum.IsDefined(line.Selection.Kind) || line.Selection.SourceId == Guid.Empty || line.Selection.GradeId == Guid.Empty
                || line.InstanceId == Guid.Empty || line.InstanceId == line.Selection.SourceId || line.InstanceId == line.Selection.GradeId
                // Catalog and quote hashes belong to the augmentation authority (64 hex),
                // while the enclosing Create context, draft and receipts use sha256: hashes.
                || !CharacterCyberwarePurchaseRules.IsCanonicalDigest(line.CatalogDigest)
                || !CharacterCyberwarePurchaseRules.IsCanonicalDigest(quote.QuoteDigest)
                || quote.ChargedCost < 0 || quote.NuyenDelta != -quote.ChargedCost || quote.InstalledEssence < 0
                || quote.Effects is null || quote.PreviousEssence is null || quote.NewEssence is null || quote.NewEssence <= 0
                || quote.PreviousEssence - quote.InstalledEssence != quote.NewEssence
                || !ValidInstallation(line)) return false;
            cost = checked(cost + quote.ChargedCost);
        }
        return cost == draft.PurchaseCost && Same(draft.SpecialAttributeEffects,
            draft.Lines[^1].Quote.Effects.Where(e => e.ImprovementSource == "EssenceLossChargen").ToArray())
            && draft.SpecialAttributeEffects.All(e => e.Type == "Attribute" && e.ImprovementSource == "EssenceLossChargen"
                && e.ImprovedName is "MAG" or "MAGAdept" or "RES" && e.Minimum <= 0 && e.Maximum <= 0
                && e.Value == 0 && e.Augmented == 0 && e.Rating == 1);
    }

    private static bool ValidInstallation(CharacterCreationAugmentationLine line)
    {
        if (line.InstalledXml is not { Length: > 0 and <= 262144 }) return false;
        var xml = XElement.Parse(line.InstalledXml);
        if (xml.Name != "installation" || xml.HasAttributes
            || xml.Elements().Any(e => e.Name.LocalName is not ("cyberwares" or "improvements" or "limitmodifiers" or "creationfields")
                || e.Name.NamespaceName.Length != 0 || e.HasAttributes)
            || xml.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)) return false;
        var wares = xml.Element("cyberwares")?.Elements().ToArray() ?? [];
        return xml.Element("creationfields")?.Elements().All(e => e.Name.LocalName is "excon" or "essenceatspecialstart"
                && e.Name.NamespaceName.Length == 0 && !e.HasElements && !e.HasAttributes) != false
            && wares.Length == 1 && wares[0].Name == "cyberware"
            && wares[0].Element("guid")?.Value == line.InstanceId.ToString("D")
            && wares[0].Element("sourceid")?.Value == line.Selection.SourceId.ToString("D")
            && wares[0].Element("grade")?.Value == line.Quote.GradeName
            && wares[0].Element("rating")?.Value == line.Selection.Rating.ToString(CultureInfo.InvariantCulture)
            && wares[0].Element("improvementsource")?.Value == line.Selection.Kind.ToString();
    }

    public static bool TryApply(WorkspaceStoredDocument saved, string projectedXml, out string result)
    {
        result = projectedXml;
        var state = saved.Document.AuxiliaryState;
        var draft = state.CharacterCreationAugmentationDraft;
        if (draft is null) return state.CharacterCreationAugmentationReceipts is null;
        try
        {
            if (!IsValidLedger(saved.Id, saved.ContentRevision, draft, state.CharacterCreationAugmentationReceipts)
                || draft.ContextDigest != ContextDigest(saved)) return false;
            var root = XElement.Parse(projectedXml);
            if (root.Name != "character" || root.Elements("cyberwares").Count() > 1
                || root.Elements("improvements").Count() > 1 || root.Elements("limitmodifiers").Count() > 1) return false;
            foreach (var line in draft.Lines)
            {
                var installation = XElement.Parse(line.InstalledXml);
                var ids = installation.Descendants("guid").Select(e => e.Value).ToArray();
                if (ids.Any(id => root.Descendants("guid").Any(e => e.Value.Equals(id, StringComparison.OrdinalIgnoreCase)))) return false;
                foreach (var container in installation.Elements())
                {
                    if (container.Name == "creationfields")
                    {
                        foreach (var field in container.Elements())
                        {
                            var present = root.Elements(field.Name).ToArray();
                            if (present.Length > 1 || present.Length == 1 && present[0].Value != field.Value) return false;
                            if (present.Length == 0) root.Add(new XElement(field));
                        }
                        continue;
                    }
                    var target = root.Element(container.Name);
                    if (target is null) { target = new XElement(container.Name); root.Add(target); }
                    target.Add(container.Elements().Select(e => new XElement(e)));
                }
            }
            if (draft.SpecialAttributeEffects.Count != 0)
            {
                var improvements = root.Element("improvements");
                if (improvements is null) { improvements = new XElement("improvements"); root.Add(improvements); }
                // Never erase an original or unrelated special-attribute effect.
                if (improvements.Elements("improvement").Any(i => i.Element("improvementsource")?.Value == "EssenceLossChargen")) return false;
                improvements.Add(draft.SpecialAttributeEffects.Select(SaveSpecialEffect));
            }
            result = root.ToString(SaveOptions.DisableFormatting);
            return true;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.Xml.XmlException
            or OverflowException) { return false; }
    }

    private static XElement SaveSpecialEffect(CharacterAugmentationPurchaseEffect effect)
    {
        var row = new XElement("improvement");
        foreach (string field in new[] { "unique", "target", "sourcename", "exclude", "condition", "customname", "customid", "customgroup", "notes" })
            row.Add(new XElement(field, string.Empty));
        foreach (string field in new[] { "aug", "augmax", "val", "addtorating", "order" }) row.Add(new XElement(field, "0"));
        row.Add(new XElement("improvedname", effect.ImprovedName), new XElement("min", effect.Minimum.ToString(CultureInfo.InvariantCulture)),
            new XElement("max", effect.Maximum.ToString(CultureInfo.InvariantCulture)), new XElement("rating", "1"),
            new XElement("improvementttype", "Attribute"), new XElement("improvementsource", "EssenceLossChargen"),
            new XElement("custom", "False"), new XElement("enabled", "1"), new XElement("notesColor", "Chocolate"));
        return row;
    }

    public static bool ContainsMaterialization(string xml, CharacterCreationAugmentationDraft draft)
    {
        try
        {
            if (!IsValidDraft(draft)) return false;
            var root = XElement.Parse(xml);
            if (root.Name != "character" || root.Element("created")?.Value != "True") return false;
            foreach (var line in draft.Lines)
            foreach (var container in XElement.Parse(line.InstalledXml).Elements())
            foreach (var element in container.Elements())
            {
                var candidates = container.Name == "creationfields" ? root.Elements(element.Name)
                    : root.Elements(container.Name).Elements(element.Name);
                if (candidates.Count(e => XNode.DeepEquals(e, element)) != 1) return false;
            }
            return draft.SpecialAttributeEffects.All(effect => root.Elements("improvements").Elements("improvement")
                .Count(row => XNode.DeepEquals(row, SaveSpecialEffect(effect))) == 1);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.Xml.XmlException)
        { return false; }
    }

    internal static bool Same<T>(T left, T right)
        => CharacterCreationFinalizationDigest.Compute(left) == CharacterCreationFinalizationDigest.Compute(right);
}
