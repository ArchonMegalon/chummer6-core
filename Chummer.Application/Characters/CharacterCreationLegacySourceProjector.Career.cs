using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public static partial class CharacterCreationLegacySourceProjector
{
    // Recognition for retained owned-quality serialization, not acquisition
    // eligibility. Keep the original requirements in the authenticated source.
    internal static bool HasRetainedPainToleranceRequirements(XElement source)
        => source.Element("id")?.Value == "b7866fb4-3747-4caf-9240-69cbdd79ce78"
            && source.Element("name")?.Value == "High Pain Tolerance"
            && source.Element("source")?.Value == "SR5" && source.Element("required") is null
            && XNode.DeepEquals(source.Element("forbidden"), XElement.Parse(
                "<forbidden><oneof><bioware>Damage Compensators</bioware><bioware>Damage Compensators (2050)</bioware><power>Pain Resistance</power></oneof></forbidden>"));

    // Shared legacy serialization, not creation pricing or creation admission.
    // Requirements, prompted effects and other uncompiled source semantics are
    // deliberately not stripped to manufacture a usable Career definition.
    internal static bool TryBuildCareerQualityInstance(
        string sourceXml, Guid sourceId, Guid internalId, int? armCount,
        bool includeFirstLevelBonus, out CharacterCareerQualityDefinition definition,
        out XElement quality, out XElement[] improvements, bool importedCareerEffects5698 = false)
    {
        definition = null!;
        quality = new XElement("quality");
        improvements = [];
        if (sourceId == Guid.Empty || internalId == Guid.Empty
            || sourceXml is not { Length: > 0 and <= CharacterCreationQualitiesRules.MaximumSourceNodeLength })
            return false;
        try
        {
            using var input = new StringReader(sourceXml);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = CharacterCreationQualitiesRules.MaximumSourceNodeLength
            });
            var original = XElement.Load(reader);
            var allowed = new HashSet<string>(s_QualitySourceChildren, StringComparer.Ordinal)
                { "chargenonly", "refundkarma" };
            if (original.Nodes().OfType<XText>().Any(node => !string.IsNullOrWhiteSpace(node.Value))
                || ParseBoundedSource(original.ToString(SaveOptions.DisableFormatting), "quality", allowed,
                    allowRetainedPainTolerance: importedCareerEffects5698) is null)
                return false;
            foreach (string marker in new[] { "careeronly", "chargenonly", "onlyprioritygiven", "refundkarma", "nolevels" })
                if (original.Element(marker) is { } node && !IsEmptyMarker(node)) return false;

            // These flags affect Career admission/costs, not Quality.Save's shape.
            XElement metadata = new(original);
            metadata.Elements("chargenonly").Remove();
            metadata.Elements("refundkarma").Remove();
            if (!TryReadQualityDefinition(metadata, out var parsed, armCount,
                    // Career's current sheet/skill consumers own Notoriety and
                    // category-defaulting effects for native and imported runners.
                    // Keep their complete source-defined records; Creation's
                    // narrower selectable-quality filter remains unchanged.
                    importedCareerEffects5698: true)
                || parsed.SourceId != sourceId || parsed.Name.Length > CharacterCareerQualityRules.MaximumTextLength
                || parsed.Karma is < -CharacterCareerQualityRules.MaximumKarma or > CharacterCareerQualityRules.MaximumKarma)
                return false;
            bool noLevels = original.Element("nolevels") is not null;
            bool unlimited = !noLevels && string.Equals(ReadOptionalScalar(original, "limit"),
                "False", StringComparison.OrdinalIgnoreCase);
            definition = new(sourceId, parsed.Name,
                parsed.Type == CharacterCreationQualityType.Positive
                    ? CharacterCareerQualityType.Positive : CharacterCareerQualityType.Negative,
                parsed.Karma, parsed.Implemented, SourceEnabled: true,
                CareerOnly: original.Element("careeronly") is not null,
                ChargenOnly: original.Element("chargenonly") is not null,
                OnlyPriorityGiven: original.Element("onlyprioritygiven") is not null,
                DoubleCostCareer: parsed.DoubleCareer, StagedPurchase: parsed.StagedPurchase,
                RefundKarmaOnRemove: original.Element("refundkarma") is not null,
                NoLevels: noLevels, LimitIsUnlimited: unlimited, LevelLimit: unlimited ? 0 : parsed.MaximumRating,
                Metagenic: parsed.Metagenic, ContributeToBp: parsed.ContributeToBuildPoints,
                CostDiscountDefined: false, CostDiscountProjectionIsExact: true,
                CostDiscountRequirementsMet: false, CostDiscountValue: 0);
            string id = internalId.ToString("D", CultureInfo.InvariantCulture);
            quality = BuildSavedQuality(original, parsed, id);
            improvements = parsed.BonusEffects.Concat(includeFirstLevelBonus ? parsed.FirstLevelEffects : [])
                .Select(effect => BuildImprovement(effect, id, parsed.NotesColor)).ToArray();
            return true;
        }
        catch (Exception exception) when (exception is XmlException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    // Chummer5a specificattribute/val becomes Improvement.Augmented, not Value.
    // affectbase selects the Base target in that same channel; it never edits allocations or limits.
    // Selectors, expressions, precedence and natural/augmented bounds need separate authority.
    private static bool TryReadCareerLiteralAttribute(XElement effect, out CompiledEffect compiled)
    {
        compiled = null!;
        var children = effect.Elements().ToArray();
        if (effect.Name != "specificattribute" || effect.HasAttributes
            || effect.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value))
            || children.Length is < 2 or > 3 || children.Any(child => child.HasAttributes || child.HasElements)
            || children.Count(child => child.Name == "name") != 1
            || children.Count(child => child.Name == "val") != 1
            || children.Any(child => child.Name != "name" && child.Name != "val" && child.Name != "affectbase")
            || effect.Element("affectbase") is { } affectBase && !IsEmptyMarker(affectBase))
            return false;
        string name = effect.Element("name")!.Value;
        if (name is not ("BOD" or "AGI" or "REA" or "STR" or "CHA" or "INT" or "LOG" or "WIL" or "EDG")
            || !int.TryParse(effect.Element("val")!.Value, NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out int value) || value is < -100 or > 100)
            return false;
        compiled = new CompiledEffect("Attribute", name + (effect.Element("affectbase") is null ? "" : "Base"),
            0m, Augmented: value);
        return true;
    }

}
