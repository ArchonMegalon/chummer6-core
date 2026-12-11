using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

/// <summary>Bound biological grants shared by acquisition and retained-owner reconstruction.</summary>
public static class CharacterCreationLifeModulePixie9115
{
    public const string SourceId = "2f51fff5-131a-465d-b054-b64d54059f28";

    public static bool IsPixie(CharacterCreationMetatypeOptionProjection metatype)
        => metatype.OptionId == SourceId && metatype.Label == "Pixie" && metatype.Category == "Metasapient"
            && metatype.MetatypeIdentity is null
            && metatype.BaseBonuses is { InnateMagic9115: true, CritterTab9115: true };

    internal static bool RequiresSavedAuthority9142(XElement root)
        => root.Elements().Any(row => row.Name.LocalName == "metatype" && row.Value == "Pixie"
            || (row.Name.LocalName is "metatypeid" or "metatypeguid")
                && Guid.TryParse(row.Value, out var id) && id.ToString("D") == SourceId);

    // Construction requires the real saved finalization archive, current source rows,
    // deterministic power owners and their exact native links. This is not a flag
    // supplied by a caller or a catalog-derived permission. Module ownership is
    // additionally authenticated by each of the two consumers before use.
    internal sealed class SavedPowerAuthority9142
    {
        private readonly string characterXml;
        private readonly string[] powers;
        private readonly string[] links;
        internal CharacterCreationMetatypeOptionProjection Metatype { get; }
        internal string Digest { get; }
        internal IEnumerable<XElement> Powers => powers.Select(XElement.Parse);
        internal IEnumerable<XElement> Links => links.Select(XElement.Parse);

        private SavedPowerAuthority9142(WorkspaceStoredDocument saved, XElement root,
            CharacterCreationMetatypeCatalogAuthority catalog, XElement[] powers, XElement[] links,
            CharacterCreationMetatypeOptionProjection metatype)
        {
            characterXml = root.ToString(SaveOptions.DisableFormatting);
            this.powers = powers.Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray();
            this.links = links.Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray();
            Metatype = metatype;
            Digest = CharacterCreationFinalizationDigest.Compute(new
            {
                Semantics = "life-module-pixie-saved-power-authority/v1", saved.Id,
                saved.ContentRevision, saved.SavedRevision, saved.Document.AuxiliaryStateDigest,
                Character = CharacterCreationFoundationDraftLedgerIntegrity.ComputeRawCharacterXmlDigest(saved.Document.Content),
                Catalog = catalog, Powers = this.powers, Links = this.links
            });
        }

        internal bool Matches(XElement root)
        {
            // Native calculations can preserve formatting whitespace while other
            // readers use LoadOptions.None. Use the same existing parser on both;
            // every element, attribute, scalar value and order still participates.
            return CharacterCurrentRuleEnvironmentConsumers.ParsePurchaseXml(root.ToString(SaveOptions.DisableFormatting)) is { } candidate
                && CharacterCurrentRuleEnvironmentConsumers.ParsePurchaseXml(characterXml) is { } original
                && XNode.DeepEquals(candidate, original);
        }

        internal static bool TryObserve(WorkspaceStoredDocument saved, ICharacterSourceDataContext source,
            out SavedPowerAuthority9142? authority)
        {
            authority = null;
            try
            {
                var root = CharacterCurrentRuleEnvironmentConsumers.ParsePurchaseXml(saved.Document.Content);
                var state = saved.Document.AuxiliaryState;
                if (saved.Document.RulesetId != "sr5" || saved.ContentRevision <= 0
                    || saved.SavedRevision <= 0 || saved.SavedRevision > saved.ContentRevision || root is null
                    || root.Name != "character" || root.HasAttributes || !RequiresSavedAuthority9142(root)
                    || root.Elements("buildmethod").ToArray() is not [var method] || method.HasAttributes || method.HasElements
                    || method.Value != CharacterCreationBuildMethods.LifeModules
                    || root.Elements("created").ToArray() is not [var created] || created.HasAttributes || created.HasElements
                    || !bool.TryParse(created.Value, out bool isCreated) || !isCreated
                    || state.CharacterCreationFoundationDraft is not null
                    || state.CharacterCreationFinalizationReceipts is not { Count: 1 } receipts
                    || state.CharacterCreationFinalizationArchive is not { LifeModuleAuthority: { } life } archive
                    || receipts[0].Receipt.ContentRevision > saved.ContentRevision
                    || receipts[0].Receipt.SavedRevision > saved.SavedRevision
                    || !CharacterCreationLifeModuleFinalizationTransaction.IsValidArchive(saved.Id, archive, receipts[0].Receipt)
                    || !source.TryResolveCreationMetatypeCatalog(out var catalog) || !catalog.IsAuthoritative
                    || catalog.Blockers.Count != 0 || !catalog.SourceContext.IsAuthoritative
                    || catalog.SourceContext.Blockers.Count != 0
                    || CharacterCreationMetatypeSelectionRules.ResolveSaved(catalog, root, true)
                        is not { IsEnabled: true, Blockers.Count: 0 } metatype || !IsPixie(metatype)
                    || !source.TryResolveCreationLifeModuleMetatypeSources(new CharacterCreationMetatypeSelectionIdentity(metatype.OptionId), out var racial)
                    || racial.Count != metatype.GrantedQualities.Count
                    || !racial.All(CharacterCreationTalentQualitySourceRules.IsValidSource)
                    || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(life.Parts.Racial.Metatype, metatype)
                    || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(life.Parts.Racial.Sources, racial))
                    return false;
                var archived = life.Parts.Racial;
                string seed = CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(new
                { Semantics = "life-module-racial-contribution/v1", archived.DraftDigest,
                    PlanDigest = archived.EffectPlanDigest, Metatype = metatype, CatalogContext = archived.SourceContext, Sources = racial });
                if (!TryCompilePowers(metatype, seed, out var powers, out var links)
                    || archived.CritterPowerXml9115 is null
                    || !archived.CritterPowerXml9115.SequenceEqual(powers.Select(row => row.ToString(SaveOptions.DisableFormatting)), StringComparer.Ordinal)
                    || root.Elements("critterpowers").ToArray() is not [var box]
                    || box.HasAttributes || box.Nodes().Any(node => node is not XElement and not XComment
                        && (node is not XText text || !string.IsNullOrWhiteSpace(text.Value)))
                    || box.Elements().Count() != powers.Length
                    || !box.Elements().Zip(powers).All(pair => SameSavedPower9142(pair.First, pair.Second))) return false;
                var owners = powers.Select(row => Guid.Parse(row.Element("guid")!.Value)).ToHashSet();
                if (owners.Count != powers.Length || owners.Any(owner => root.Descendants("guid")
                        .Count(row => Guid.TryParse(row.Value, out var id) && id == owner) != 1)
                    || root.Elements("improvements").ToArray() is not [var effects]
                    || effects.HasAttributes || effects.Nodes().Any(node => node is not XElement and not XComment
                        && (node is not XText text || !string.IsNullOrWhiteSpace(text.Value)))) return false;
                // Validate even unselected rows before reading scalar identities.
                if (!CharacterCurrentRuleEnvironmentConsumers.SameCurrentEffects1960(effects.Elements(), effects.Elements())) return false;
                bool IsOwner(string value) => Guid.TryParse(value, out var id) && owners.Contains(id);
                var ownedLinks = effects.Elements().Where(row =>
                    row.Element("improvementttype")?.Value == "CritterPower"
                    || IsOwner(row.Element("improvedname")?.Value ?? "")
                    || IsOwner(row.Element("sourcename")?.Value ?? "")
                    || row.Element("sourcename")?.Value == SourceId
                        && (row.Element("improvementttype")?.Value == "Attribute" && row.Element("improvedname")?.Value == "MAG"
                            || row.Element("improvementttype")?.Value == "SpecialTab" && row.Element("improvedname")?.Value == "Critter"));
                if (!CharacterCurrentRuleEnvironmentConsumers.SameCurrentEffects1960(ownedLinks, InnateEffects(metatype).Concat(links))
                    || !source.TryResolveCreationMetatypeCatalog(out var finalCatalog)
                    || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(catalog, finalCatalog)
                    || !source.TryResolveCreationLifeModuleMetatypeSources(new CharacterCreationMetatypeSelectionIdentity(metatype.OptionId), out var finalRacial)
                    || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(racial, finalRacial)) return false;
                authority = new(saved, root, catalog, powers, links, metatype);
                return true;
            }
            catch (Exception error) when (error is XmlException or InvalidDataException or ArgumentException
                or InvalidOperationException or FormatException or OverflowException or IOException or UnauthorizedAccessException)
            { return false; }
        }
    }

    // CritterPower.Save emits rating and all source/selection fields, omits
    // the generated count=1, and emits four zero defaults plus Boolean.ToString().
    // Keep generated/archive bytes unchanged; normalize only this typed contract.
    internal static bool SameSavedPower9142(XElement actual, XElement expected)
    {
        static XElement? Normalize(XElement original)
        {
            string[] fields = ["sourceid", "guid", "name", "category", "type", "action", "range", "duration",
                "source", "page", "rating", "extra", "count", "counttowardslimit", "bonus",
                "grade", "karma", "points", "sortorder", "notes", "notesColor"];
            if (original.Name != "critterpower" || original.HasAttributes
                || original.Nodes().Any(node => node is not XElement and not XComment
                    && (node is not XText text || !string.IsNullOrWhiteSpace(text.Value)))
                || original.Elements().GroupBy(row => row.Name).Any(group => group.Count() != 1)
                || original.Elements().Any(row => row.Name.Namespace != XNamespace.None
                    || !fields.Contains(row.Name.LocalName, StringComparer.Ordinal) || row.HasAttributes || row.HasElements
                    || row.Nodes().Any(node => node is not XText and not XComment))) return null;
            var copy = new XElement(original);
            // The loader's default is true: absence must never mean a racial grant.
            if (copy.Element("counttowardslimit") is not { } limit
                || !bool.TryParse(limit.Value, out bool limited) || limited) return null;
            limit.Value = "False";
            if (copy.Element("count") is { } count && (!int.TryParse(count.Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int quantity) || quantity != 1)) return null;
            copy.SetElementValue("count", "1");
            foreach (string name in new[] { "grade", "karma", "sortorder" })
            {
                if (copy.Element(name) is not { } field) continue;
                if (!int.TryParse(field.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out int value) || value != 0) return null;
                field.Remove();
            }
            if (copy.Element("points") is { } points)
            {
                if (!decimal.TryParse(points.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal value) || value != 0) return null;
                points.Remove();
            }
            return copy;
        }
        return Normalize(actual) is { } saved && Normalize(expected) is { } canonical
            && CharacterCurrentRuleEnvironmentConsumers.SameCurrentInstance1960(saved, canonical);
    }

    internal static string Origin(CharacterCreationMetatypeOptionProjection metatype, string name)
        => metatype.GrantedQualities.Single(row => row.Name == name).Removable9115 == true
            ? "MetatypeRemovable" : "Metatype";

    internal static bool HasBoundMetatypeRequirement(CharacterCreationMetatypeOptionProjection metatype,
        CharacterCreationTalentQualitySource source)
        => IsPixie(metatype) && CharacterCreationLifeModuleRacialGrants8590.IsBoundGrant(metatype, source)
            && XElement.Parse(source.CanonicalSourceXml).Elements("required").ToArray() is [var gate]
            && XNode.DeepEquals(gate, new XElement("required", new XElement("allof",
                new XElement("metatype", metatype.Label))));

    internal static XElement[] InnateEffects(CharacterCreationMetatypeOptionProjection metatype)
        => IsPixie(metatype)
            ? [CharacterCreationAwakenedLegacyProjector.Improvement("Attribute", "MAG", SourceId,
                    "Metatype", 0, "enableattribute", 0),
                CharacterCreationAwakenedLegacyProjector.Improvement("SpecialTab", "Critter", SourceId,
                    "Metatype", 0, "enabletab", 0)]
            : [];

    // A removable origin does not by itself authorize a missing racial owner.
    // The existing Career transaction/correction ledger owns the buy-off.
    internal static bool WasRemoved(WorkspaceStoredDocument saved, string sourceId, string sourceXml)
    {
        var state = saved.Document.AuxiliaryState;
        var racial = state.CharacterCreationFinalizationArchive?.LifeModuleAuthority?.Parts.Racial;
        if (racial is null || !IsPixie(racial.Metatype) || !CharacterCareerQualityTransaction.IsValidHistory(saved)
            || racial.Sources.SingleOrDefault(candidate => candidate.SourceId == sourceId) is not { } source
            || !XNode.DeepEquals(XElement.Parse(source.CanonicalSourceXml), XElement.Parse(sourceXml))
            || Origin(racial.Metatype, source.Name) != "MetatypeRemovable") return false;
        var original = racial.QualityXml.Select(XElement.Parse).SingleOrDefault(row => row.Element("sourceid")?.Value == sourceId);
        if (original is null || !Guid.TryParseExact(original.Element("guid")?.Value, "D", out var owner)) return false;
        var corrected = (state.CharacterCareerQualityCorrections ?? [])
            .Select(entry => entry.Correction.OriginalTransactionId).ToHashSet();
        var removal = (state.CharacterCareerQualityTransactions ?? [])
            .Where(entry => entry.Plan.AffectedInternalIds.Contains(owner) && !corrected.Contains(entry.Plan.TransactionId))
            .OrderBy(entry => entry.Plan.TargetWorkspaceRevision).LastOrDefault();
        return removal is not null
            && removal.Plan.Operation is CharacterCareerQualityOperation.RemoveLevel or CharacterCareerQualityOperation.RemoveAllLevels
            && removal.RemovedNodes.Any(node => node.Container == "qualities"
                && CharacterCurrentRuleEnvironmentConsumers.SameCurrentInstance1960(XElement.Parse(node.Xml), original))
            && !XElement.Parse(saved.Document.Content).Elements("qualities").Elements("quality")
                .Any(row => row.Element("sourceid")?.Value == sourceId);
    }

    public static bool TryCompilePowers(CharacterCreationMetatypeOptionProjection metatype, string seed,
        out XElement[] powers, out XElement[] links)
    {
        powers = []; links = [];
        try
        {
            if (!IsPixie(metatype) || !CharacterCreationFoundationDraftLedgerIntegrity.IsCanonicalDigest(seed)
                || metatype.CritterPowers9115 is not { Count: 2 } sources
                || sources.Select(row => row.SourceId).Distinct(StringComparer.Ordinal).Count() != 2)
                return false;
            var saved = new List<XElement>();
            var effects = new List<XElement>();
            for (int index = 0; index < sources.Count; index++)
            {
                var source = sources[index];
                // These are source-declared selections, not inferred power ratings.
                if (source.Name != (index == 0 ? "Concealment" : "Vanishing")
                    || source.Selection != (index == 0 ? "Self-Only" : "Upon Death")
                    || !Guid.TryParseExact(source.SourceId, "D", out var id) || id == Guid.Empty
                    || !CharacterCreationFoundationDraftLedgerIntegrity.IsCanonicalDigest(source.InputsDigest)
                    || source.SourceNodeDigest != CharacterCreationQualitiesRules.ComputeSourceNodeDigest(source.SourceXml))
                    return false;
                var row = XElement.Parse(source.SourceXml);
                string[] fields = ["id", "name", "category", "type", "action", "range", "duration", "source", "page"];
                if (row.Name != "power" || row.HasAttributes || row.Elements().Count() != fields.Length
                    || fields.Any(field => row.Elements(field).ToArray() is not [var value]
                        || value.HasElements || value.HasAttributes || string.IsNullOrWhiteSpace(value.Value)
                        || value.Value != value.Value.Trim())
                    || row.DescendantsAndSelf().Any(node => node.Name.Namespace != XNamespace.None
                        || node.Nodes().Any(item => item is not XElement and not XComment and not XText)
                        || node.HasElements && node.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)))
                    || row.Element("id")!.Value != source.SourceId || row.Element("name")!.Value != source.Name
                    || row.Element("source")!.Value != source.SourceBook
                    || !int.TryParse(row.Element("page")!.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int page)
                    || page <= 0) return false;
                string owner = CharacterCreationFinalizationProjector.StableGuid(
                    $"life-module-critter-power:{seed}:{index}:{source.SourceId}").ToString("D");
                saved.Add(new XElement("critterpower", new XElement("sourceid", source.SourceId),
                    new XElement("guid", owner), fields.Where(field => field != "id").Select(field => new XElement(row.Element(field)!)),
                    new XElement("rating", 0), new XElement("extra", source.Selection),
                    new XElement("count", 1), new XElement("counttowardslimit", false), new XElement("bonus")));
                // Native metatype links identify the owned power in improvedname;
                // sourcename is empty, unlike the direct metatype bonus markers.
                effects.Add(CharacterCreationAwakenedLegacyProjector.Improvement("CritterPower", owner,
                    string.Empty, "Metatype", 0));
            }
            powers = saved.ToArray(); links = effects.ToArray(); return true;
        }
        catch (Exception error) when (error is XmlException or InvalidDataException or ArgumentException
            or InvalidOperationException or FormatException or OverflowException)
        { return false; }
    }
}
