using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

/// <summary>A reviewed local-file conversion, never a campaign grant or workspace mutation.</summary>
public static class CharacterLegacyQualityRecovery10790
{
    public sealed record QualityChange(string Kind, Guid InstanceId, Guid SourceId, string Name, string Book,
        string Page, string SavedEffects, string CanonicalEffects);

    public sealed class Review
    {
        internal Review(string payload, List<QualityChange> changes,
            List<CharacterSheetOwnerSource> sources, List<QualityChange> pendingChoices, List<QualityChange> drugInventory, string copy,
            List<string> supplementalDigests)
        {
            PayloadDigest = Digest(payload); Changes = changes.AsReadOnly();
            Sources = sources.AsReadOnly(); PendingChoices = pendingChoices.AsReadOnly(); Copy = copy;
            DrugInventory = drugInventory.AsReadOnly();
            SupplementalDigests = supplementalDigests.AsReadOnly();
        }
        internal string PayloadDigest { get; }
        internal IReadOnlyList<CharacterSheetOwnerSource> Sources { get; }
        internal string Copy { get; }
        internal IReadOnlyList<string> SupplementalDigests { get; }
        public IReadOnlyList<QualityChange> Changes { get; }
        public IReadOnlyList<QualityChange> PendingChoices { get; }
        public IReadOnlyList<QualityChange> DrugInventory { get; }
    }

    /// <summary>Reviews selected qualities, powers and gear against owned canonical sources in one separate copy.</summary>
    public static Review? Prepare(string xml, ICharacterSourceDataResolver resolver)
    {
        try
        {
            var root = CharacterSheetOwnerGraph.Parse(xml);
            if (root.Name != "character" || !CharacterSheetOwnerGraph.Flag(root, "created", false)
                || resolver.TryCreateContext(xml) is not ICharacterSheetOwnerSourceContext sources) return null;

            var instances = new HashSet<Guid>();
            var changes = new List<QualityChange>();
            var receipts = new List<CharacterSheetOwnerSource>();
            var pendingChoices = new List<QualityChange>();
            var rechecks = new List<Func<bool>>();
            var drugInventory = new List<QualityChange>();
            var supplementalDigests = new List<string>();
            // Inspect historical effects before any stock conversion can replace
            // a saved bonus. Drug use is never an inferred stock-rule change.
            if (resolver.TryCreateContext(xml) is { } drugContext)
                CharacterSheetOwnerGraph.ReviewDrugInventory10797(root, drugContext, drugInventory, receipts, rechecks);
            string QualityName(Guid id)
            {
                if (!sources.TryResolveSheetOwnerSource("Quality", id, out var reference) || reference is null
                    || reference.Kind != "Quality" || reference.SourceId != id
                    || !new[] { reference.CatalogDigest, reference.CustomDataDigest, reference.ProfileDigest, reference.PolicyDigest }
                        .All(CharacterCreationFinalizationDigest.IsCanonical))
                    throw new InvalidDataException("Unresolved effect reference.");
                var definition = CharacterSheetOwnerGraph.Parse(reference.SourceXml);
                if (definition.Name != "quality" || CharacterSheetOwnerGraph.Id(definition, "id") != id
                    || CharacterSheetOwnerGraph.Text(definition, "name") != reference.Name
                    || CharacterSheetOwnerGraph.Text(definition, "source") != reference.SourceBook)
                    throw new InvalidDataException("Unresolved effect reference.");
                receipts.Add(reference);
                rechecks.Add(() => sources.TryResolveSheetOwnerSource("Quality", id, out var current) && current == reference);
                return reference.Name;
            }
            foreach (var (container, element, kind) in new[] {
                ("qualities", "quality", "Quality"), ("powers", "power", "Power"), ("gears", "gear", "Gear") })
            {
                var owners = CharacterSheetOwnerGraph.Node(root, container);
                if (owners is null) continue;
                if (owners.HasAttributes) return null;
                foreach (var saved in owners.Elements())
                {
                    if (saved.Name != element || saved.HasAttributes) return null;
                    var instance = CharacterSheetOwnerGraph.Id(saved, "guid");
                    if (!instances.Add(instance)) return null;
                    if (kind == "Quality" && CharacterSheetOwnerGraph.Text(saved, "qualitysource", "") != "Selected") continue;
                    string name = CharacterSheetOwnerGraph.Text(saved, "name");
                    bool named = CharacterSheetOwnerGraph.Node(saved, "sourceid") is null && CharacterSheetOwnerGraph.Node(saved, "id") is null;
                    CharacterSheetOwnerSource? source;
                    bool resolved = named ? sources.TryResolveSheetNamedSource(kind, name, out source)
                        : sources.TryResolveSheetOwnerSource(kind, CharacterSheetOwnerGraph.Id(saved,
                            CharacterSheetOwnerGraph.Node(saved, "sourceid") is null ? "id" : "sourceid"), out source);
                    if (!resolved || source is null
                        || source.Kind != kind || named && source.Name != name || string.IsNullOrWhiteSpace(name) || name != name.Trim()
                        || source.SourceBook != CharacterSheetOwnerGraph.Text(saved, "source")
                        || !new[] { source.CatalogDigest, source.CustomDataDigest, source.ProfileDigest, source.PolicyDigest }
                            .All(CharacterCreationFinalizationDigest.IsCanonical)
                        || !sources.TryResolveSheetOwnerSource(kind, source.SourceId, out var byId) || byId != source)
                        return null;
                    foreach (string field in new[] { "sourceid", "id" })
                        if (CharacterSheetOwnerGraph.Node(saved, field) is not null
                            && CharacterSheetOwnerGraph.Id(saved, field) != source.SourceId) return null;
                    var canonical = CharacterSheetOwnerGraph.Parse(source.SourceXml);
                    if (canonical.Name != element || CharacterSheetOwnerGraph.Id(canonical, "id") != source.SourceId
                        || CharacterSheetOwnerGraph.Text(canonical, "name") != source.Name
                        || CharacterSheetOwnerGraph.Text(canonical, "source") != source.SourceBook
                        || kind == "Quality" && CharacterSheetOwnerGraph.Text(canonical, "category") != CharacterSheetOwnerGraph.Text(saved, "qualitytype")
                        || kind == "Gear" && CharacterSheetOwnerGraph.Text(canonical, "category") != CharacterSheetOwnerGraph.Text(saved, "category"))
                        return null;
                    receipts.Add(source);
                    rechecks.Add(() => sources.TryResolveSheetOwnerSource(kind, source.SourceId, out var final)
                        && final == source && (!named || sources.TryResolveSheetNamedSource(kind, name, out var namedFinal)
                            && namedFinal == source));
                    var fields = kind == "Quality" ? new[] { "bonus", "firstlevelbonus" } : new[] { "bonus" };
                    XElement? NativeEffect(string key) => CharacterSheetOwnerGraph.Node(canonical, key) is { } value
                        ? new XElement(key, value.Nodes()) : null;
                    bool SameEffect(string key)
                    {
                        var old = CharacterSheetOwnerGraph.Node(saved, key);
                        var next = NativeEffect(key);
                        bool Empty(XElement? node) => node is null || !node.HasAttributes && !node.HasElements
                            && string.IsNullOrWhiteSpace(node.Value);
                        // The ordinary owner graph already treats an absent/empty saved effect as
                        // no override. Do not manufacture a conversion for canonical-only metadata.
                        return Empty(old) || XNode.DeepEquals(old, next);
                    }
                    if (fields.All(SameEffect)) continue;
                    string previous = Describe(saved, QualityName), selected = Describe(canonical, QualityName);
                    var change = new QualityChange(kind, instance, source.SourceId, source.Name, source.SourceBook,
                        CharacterSheetOwnerGraph.Text(canonical, "page", ""), previous, selected);
                    // A changed prompt/filter can invalidate a retained selection. This lane has
                    // no selector authority: disclose it and preserve it for an explicit choice review.
                    XElement[] Selectors(XElement owner) => fields.SelectMany(key =>
                        CharacterSheetOwnerGraph.Node(owner, key)?.Descendants() ?? [])
                        .Where(node => node.Name.LocalName.StartsWith("select", StringComparison.Ordinal)).ToArray();
                    var oldSelectors = Selectors(saved); var newSelectors = Selectors(canonical);
                    if (oldSelectors.Length != newSelectors.Length || oldSelectors.Zip(newSelectors)
                        .Any(pair => !XNode.DeepEquals(pair.First, pair.Second)))
                    {
                        if (kind == "Gear" && resolver.TryCreateContext(xml) is { } clipContext
                            && CharacterSheetOwnerGraph.ReviewSpareClip10797(root, clipContext, saved, canonical, receipts, rechecks))
                            change = change with { CanonicalEffects = selected + "\nRetain existing selected weapon: "
                                + CharacterSheetOwnerGraph.Text(saved, "extra")
                                + ". Its unique owned source satisfies the installed clip/drum filter. Only the selector changes; the linked Text effect, clip contents and selection remain unchanged." };
                        else
                        {
                            pendingChoices.Add(change);
                            continue;
                        }
                    }
                    foreach (string field in fields.Where(key => !SameEffect(key)))
                    {
                        var old = CharacterSheetOwnerGraph.Node(saved, field);
                        var next = NativeEffect(field);
                        if (old is not null) { if (next is null) old.Remove(); else old.ReplaceWith(next); }
                        else if (next is not null) saved.Add(next);
                    }
                    changes.Add(change);
                }
            }
            // Batch supported source-bound differences in one reviewed separate copy.
            if (resolver.TryCreateContext(xml) is { } armorContext)
            {
                CharacterSheetOwnerGraph.ReviewStockSoftweave10793(root, armorContext, changes, receipts, rechecks);
                CharacterSheetOwnerGraph.ReviewGeneratedGear10796(root, armorContext, changes, receipts, rechecks);
                CharacterSheetOwnerGraph.ReviewVehicleSensor10798(root, armorContext, changes, receipts, rechecks);
                CharacterLegacySumToTenTalent10801.Review(root, armorContext, changes, supplementalDigests, rechecks);
                CharacterSheetOwnerGraph.ReviewMissingSkillCostMinimum10801(root, armorContext, changes, receipts, rechecks);
                CharacterSheetOwnerGraph.ReviewWitnessEffects10801(root, armorContext, changes, receipts, rechecks);
                CharacterSheetOwnerGraph.ReviewReflexesExclusion10801(root, armorContext, changes, receipts, rechecks);
                CharacterSheetOwnerGraph.ReviewUnresolvedEffects10801(root, armorContext, pendingChoices, receipts, rechecks);
            }
            if ((changes.Count > 0 || drugInventory.Count > 0 || pendingChoices.Count > 0) && rechecks.All(check => check()))
                return new Review(xml, changes, receipts, pendingChoices, drugInventory, root.ToString(SaveOptions.DisableFormatting), supplementalDigests);
        }
        catch (Exception e) when (e is InvalidDataException or XmlException or FormatException or OverflowException) { }
        return null;
    }

    /// <summary>Revalidates the original bytes and source immediately before exporting a separately reviewed copy.</summary>
    public static byte[]? CreateCopy(string original, ICharacterSourceDataResolver resolver, Review review)
        => CreateCopy(original, resolver, review, false);

    public static byte[]? CreateCopy(string original, ICharacterSourceDataResolver resolver, Review review, bool noDrugEffectsForPlay)
    {
        if (Digest(original) != review.PayloadDigest || review.DrugInventory.Count > 0 && !noDrugEffectsForPlay) return null;
        var current = Prepare(original, resolver);
        return current is not null && current.Changes.SequenceEqual(review.Changes) && current.Sources.SequenceEqual(review.Sources)
            && current.PendingChoices.SequenceEqual(review.PendingChoices)
            && current.DrugInventory.SequenceEqual(review.DrugInventory)
            && current.SupplementalDigests.SequenceEqual(review.SupplementalDigests)
            && current.Copy == review.Copy ? SavePlayChoice(current) : null;
    }

    private static byte[] SavePlayChoice(Review review)
    {
        if (review.DrugInventory.Count == 0) return Encoding.UTF8.GetBytes(review.Copy);
        var root = CharacterSheetOwnerGraph.Parse(review.Copy);
        var notes = CharacterSheetOwnerGraph.Node(root, "notes");
        if (notes is not null && (notes.HasAttributes || notes.HasElements))
            throw new InvalidDataException("Unsupported character notes shape.");
        string statement = "Stock-copy play choice: I confirm no active, pending, crash or other drug after-effects apply to this copy. Carried inventory is unchanged: "
            + string.Join("; ", review.DrugInventory.Select(i => i.Name + " (" + i.Book + " " + i.Page + ")"))
            + ". Historical use/timing was not established by the save. This note records my choice; it does not calculate effects or authorize Use.";
        // CreateCopy still requires the current explicit affirmative choice.
        // Re-reviewing another item must not duplicate a previously identical note.
        if ((notes?.Value ?? "").Split('\n').Contains(statement, StringComparer.Ordinal))
            return Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting));
        string value = (notes?.Value ?? "") + "\n\n" + statement;
        if (notes is null) root.Add(new XElement("notes", value)); else notes.Value = value;
        return Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting));
    }
    private static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string Describe(XElement owner, Func<Guid, string> qualityName)
    {
        // Keep attributes and nesting: selector restrictions and effect precedence
        // change meaning even when the leaf text is identical.
        var effects = new[] { "bonus", "firstlevelbonus" }
            .Select(key => CharacterSheetOwnerGraph.Node(owner, key))
            .Where(node => node is not null && (node.HasElements || node.HasAttributes || !string.IsNullOrWhiteSpace(node.Value)))
            .Select(node => node!.ToString(SaveOptions.None));
        string Detail(XElement effect)
        {
            string label = effect.Name.LocalName switch
            {
                "activeskillkarmacost" => "Active skill Karma cost adjustment",
                "knowledgeskillkarmacost" => "Knowledge skill Karma cost adjustment",
                "knowledgeskillkarmacostmin" => "Minimum knowledge skill Karma cost",
                "skillcategorykarmacost" => "Skill category Karma cost adjustment",
                "skillcategorykarmacostmultiplier" => "Skill category Karma cost multiplier (%)",
                "skillcategoryspecializationkarmacostmultiplier" => "Skill category specialization Karma multiplier (%)",
                "skillcategorypointcostmultiplier" => "Skill category point cost multiplier (%)",
                "initiativepass" => "Initiative dice adjustment",
                "specificattribute" => "Attribute adjustment",
                "nativelanguagelimit" => "Native language limit adjustment",
                "selectweapon" => "Weapon selection restriction",
                _ => effect.Name.LocalName
            };
            if (effect.Name == "disablequality" && Guid.TryParse(effect.Value, out var id))
                return "Disable quality: " + qualityName(id) + ".";
            string Leaf(XElement leaf) => (leaf.Name.LocalName switch
            { "name" => "Target", "val" => "Amount", "min" => "Minimum", "max" => "Maximum", "condition" => "Condition", _ => leaf.Name.LocalName })
                + "=" + (string.IsNullOrWhiteSpace(leaf.Value) ? "all" : leaf.Value);
            return label + ": " + string.Join(", ", effect.DescendantsAndSelf().Where(node => !node.HasElements).Select(Leaf)) + ".";
        }
        string summary = string.Join("\n", new[] { "bonus", "firstlevelbonus" }
            .SelectMany(key => CharacterSheetOwnerGraph.Node(owner, key)?.Elements() ?? []).Select(Detail));
        return string.Join("\n", effects) is { Length: > 0 } text
            ? summary + "\nExact effect details:\n" + text : "No stored effects";
    }
}
