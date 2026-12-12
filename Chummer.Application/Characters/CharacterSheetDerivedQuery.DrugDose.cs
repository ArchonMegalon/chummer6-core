using System.Globalization;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

public static partial class CharacterSheetDerivedQuery
{
    // Called only inside the retained, owner-bound Play observation. The input
    // sheet is the complete neutral projection from that same observation.
    // Only Con/Negotiation and their Social limit are replaced. Their tolerance
    // uses the same source channels and current-track wound calculation.
    internal static CharacterSheetDerivedSection ProjectActiveDoseSocialPools(
        OwnerScope owner, WorkspaceStoredDocument saved, ICharacterSourceDataResolver sources,
        string environmentDigest, CharacterCurrentRuleEnvironmentContext? current,
        CharacterSheetDerivedSection sheet, ref SessionPlaySustainingAuthority? sustaining, out bool applied)
    {
        applied = false;
        var state = WorkspaceDrugDoseLifecycle.Read(saved, owner);
        var active = state?.Instances.Where(i => state.Time.Seconds >= i.Plan.StartsAtSeconds
            && state.Time.Seconds < i.Plan.ExpiresAtSeconds).ToArray() ?? [];
        // Old/synthetic resolved plans and review labels are not rule admission.
        if (active.Length == 0 || active.Any(i => i.Plan.TableEvidence is null)) return sheet;
        RequireDose(active.Length == 1 && WorkspaceDrugDoseTableRules.ValidEvidence(active[0].Plan)
            && saved.ContentRevision == saved.SavedRevision && !string.IsNullOrWhiteSpace(environmentDigest));
        var instance = active[0];
        var evidence = instance.Plan.TableEvidence!;
        using var operation = (sources as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
        var resolver = operation ?? sources;
        // Reobserve the exact recipe after consumption (including zero stock),
        // settings and retained catalog. A changed recipe/environment never inherits
        // the mechanical authority of an old, structurally valid saved plan.
        RequireDose(CharacterCareerCustomDrugPurchaseTransaction.TryReadDoseRecipe(owner, saved,
            instance.Plan.TargetDrugId, resolver, DoseComponentValidator.Instance,
            CharacterCareerCustomDrugPurchaseTransaction.Hash(typeof(CharacterSheetDerivedQuery).Module.ModuleVersionId.ToString("D")),
            out var snapshot, out _) && snapshot is not null);
        // The lifecycle hashes JSON strings; recipe admission hashes raw UTF-8.
        // Recreate only the consumed quantity to check each domain against the
        // original admission, without treating those different digests as equal.
        string afterRecipe = snapshot!.SavedDrugXmlBefore;
        var beforeRecipe = XElement.Parse(afterRecipe, LoadOptions.PreserveWhitespace);
        beforeRecipe.Element("quantity")!.Value = instance.QuantityBefore.ToString(CultureInfo.InvariantCulture);
        string originalRecipe = beforeRecipe.ToString(SaveOptions.DisableFormatting);
        RequireDose(WorkspaceWizardTransaction.Hash(afterRecipe) == instance.TargetAfterDigest
            && WorkspaceWizardTransaction.Hash(originalRecipe) == instance.TargetBeforeDigest
            && CharacterCareerCustomDrugPurchaseTransaction.Hash(originalRecipe) == evidence.RecipeDigest
            && snapshot.Binding.CatalogDigest == evidence.CatalogDigest
            && snapshot.Binding.RulesDigest == evidence.RulesDigest
            && snapshot.Binding.RuleStateDigest == evidence.RuleStateDigest
            && WorkspaceDrugDoseTableRules.Supports(CharacterCustomDrugRules.Quote(snapshot.Authority with
                { Purpose = CharacterCustomDrugQuotePurpose.RecipeDefinition }, snapshot.Recipe)));

        Dictionary<string, CharacterSheetSkillValue>? selected = null;
        int social = 0;
        CharacterSheetDrugDoseTolerance? tolerance = null;
        var play = new SessionPlaySustainingCapture();
        var capture = new ImportedCareerOwnerCapture5688 { Completed = (baseline, graph, root, settings, context, checks) =>
        {
            // Full owner reconciliation precedes this callback and excludes
            // pre-existing Drug improvements. Use the same still-live context,
            // including the imported skill catalog semantics, for recalculation.
            RequireDose(baseline.UnavailableReason is null && sheet.UnavailableReason is null
                && baseline.AuthorityDigest == sheet.AuthorityDigest && baseline.AiCondition is null
                && baseline.Movement is not null);
            var effective = graph.DoseEffectiveAttributes(instance.Plan, baseline,
                Boolean(settings, "unclampattributeminimum", false));
            var skills = ResolveSkills(root, settings, context, effective, 0, true,
                checks, graph, baseline.Movement!, play, requirePositiveAttribute: true);
            selected = skills.Where(IsDoseSocialSkill).ToDictionary(s => s.Guid);
            RequireDose(sheet.Skills.Where(IsDoseSocialSkill)
                .All(s => selected.ContainsKey(s.Guid)));
            social = SocialLimit(effective, sheet.Essence!.Value, graph);
            tolerance = graph.DoseSocialTolerance(instance.Plan, baseline);
        } };
        RequireDose(current is null || ReferenceEquals(current.Current, saved) && current.VerifyRetainedArchive());
        var imported = current is null ? null : ParseImportedCareerCore5688(current,
            projectUninjured: true, retainOverflow5412: true, doseCapture: capture);
        var baseline = imported?.Sheet ?? ParseCore2912(saved.Document.Content, resolver, false, out _,
            CharacterCreationPriorityGrantAuthority3563.Capture(saved, resolver),
            projectUninjured: true, observation: saved, retainOverflow5412: true, importedOwners5688: capture);
        RequireDose(baseline.UnavailableReason is null && selected is not null && tolerance is not null
            && (current is null || current.VerifyRetainedArchive()));
        var replacements = sheet.Skills.Select(s => selected!.TryGetValue(s.Guid, out var value) ? value : s).ToArray();
        // An unknown bonus can change uninjured pools too. Native drug quality
        // generation aborts on a failed requirement; it does not license a
        // partial grant or the rest of that drug's attribute improvements.
        bool unavailableGrant = tolerance!.Condition is null;
        if (unavailableGrant) replacements = replacements.Select(s => IsDoseSocialSkill(s)
            ? s with { DicePool = null, Specializations = [], UnavailableReason = tolerance!.UnavailableReason } : s).ToArray();
        if (sustaining is not null)
        {
            var raw = play.Skills.Where(s => selected!.ContainsKey(s.Id)).ToDictionary(s => s.Id);
            sustaining = sustaining with { Digest = "", Basis = sustaining.Basis with {
                Skills = sustaining.Basis.Skills.Select(s => raw.TryGetValue(s.Id, out var value) ? value : s).ToArray() } };
            sustaining = sustaining with { Digest = WorkspaceWizardTransaction.Hash(sustaining) };
        }
        applied = true;
        return sheet with { Skills = replacements, SocialLimit = unavailableGrant ? null : social, DrugDoseSocialTolerance = tolerance,
            AuthorityDigest = CharacterCreationFinalizationDigest.Compute(new {
                Semantics = "chummer.core.sr5-dose-social-pools/v2", sheet.AuthorityDigest,
                Owner = owner.NormalizedValue, saved.Id, saved.ContentRevision, environmentDigest,
                Lifecycle = state!.Digest, instance.PlanDigest, Skills = selected, SocialLimit = social, Tolerance = tolerance }) };
    }

    internal static bool IsDoseSocialSkill(CharacterSheetSkillValue skill)
        => skill.Attribute == "CHA" && skill.Name is "Con" or "Negotiation";

    private static void RequireDose(bool value)
    {
        if (!value) throw new Chummer.Application.Session.SessionPlayException(
            SessionPlayFailures.Unavailable("drug-dose-calculation-unavailable"));
    }

    private sealed class DoseComponentValidator : ICharacterCareerCustomDrugPurchaseComponentValidator
    {
        internal static readonly DoseComponentValidator Instance = new();
        public bool MatchesSavedComponent(string xml, CharacterCustomDrugComponentSource source, int level, Guid id)
            => CharacterCustomDrugSavedComponentRules.MatchesSavedComponent(xml, source, level, id);
    }
}

internal sealed partial class CharacterSheetOwnerGraph
{
    internal CharacterSheetDrugDoseTolerance DoseSocialTolerance(WorkspaceDrugDosePlan plan,
        CharacterSheetDerivedSection baseline)
    {
        const string name = "High Pain Tolerance";
        Guid id = Guid.Parse("b7866fb4-3747-4caf-9240-69cbdd79ce78");
        int requested = checked((int)plan.Contributions.Single(c => c.Target == "quality:" + name).Delta);
        int existing = owners.Count(o => o.Kind == "Quality" && (o.SourceId == id || Text(o.Source, "name") == name));
        string? digest = null;
        int? limit = null;
        CharacterSheetDrugDoseTolerance Unknown(string reason) => new(requested, existing, null, limit, digest, null,
            "Active dose High Pain Tolerance: " + reason);
        if (sources is null || !sources.TryResolveSheetOwnerSource("Quality", id, out var receipt) || receipt is null)
            return Unknown("the selected quality source is unavailable.");
        Need(receipt.Kind == "Quality" && receipt.SourceId == id && receipt.Name == name && receipt.SourceBook == "SR5"
            && new[] { receipt.CatalogDigest, receipt.CustomDataDigest, receipt.ProfileDigest, receipt.PolicyDigest }
                .All(CharacterCreationFinalizationDigest.IsCanonical), "dose-tolerance-source-receipt", "qualities");
        digest = CharacterCreationFinalizationDigest.Compute(receipt);
        checks.Add(() => sources.TryResolveSheetOwnerSource("Quality", id, out var final) && final == receipt);
        var source = Parse(receipt.SourceXml);
        Need(Id(source, "id") == id && Text(source, "name") == name && Text(source, "source") == "SR5",
            "dose-tolerance-source-identity", "qualities");
        // Stock SR5 74 and literal selected-source variants only. Do not silently
        // discard new requirements, first-level effects, suppression or overrides.
        string[] fields = ["id", "name", "karma", "category", "limit", "bonus", "forbidden", "source", "page", "translate", "altpage", "notes"];
        var offset = Node(source, "bonus")?.Element("conditionmonitor")?.Element("thresholdoffset");
        string cap = Text(source, "limit", "1");
        if (cap != "False")
        {
            if (!int.TryParse(cap, NumberStyles.None, CultureInfo.InvariantCulture, out int maximum) || maximum < 1)
                return Unknown("the selected quality limit needs rule resolution.");
            limit = maximum;
        }
        if (source.HasAttributes || source.Elements().Any(e => !fields.Contains(e.Name.LocalName))
            || source.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
            || source.Elements().Where(e => e.Name != "bonus" && e.Name != "forbidden").Any(e => e.HasAttributes || e.HasElements)
            || !CharacterCreationLegacySourceProjector.HasRetainedPainToleranceRequirements(source)
            || offset is null || offset.HasAttributes || offset.HasElements
            || !decimal.TryParse(offset.Value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out decimal perRating)
            || perRating < 0 || !XNode.DeepEquals(Node(source, "bonus"),
                new XElement("bonus", new XElement("conditionmonitor", new XElement(offset)))))
            return Unknown("the selected quality bonus or requirements are outside the supported literal threshold-offset rule.");
        if (Flag(root, "ignorerules", false) || Effects.Any(e => Active(e) && Text(e, "improvementttype") == "DisableQuality"
            && (Text(e, "improvedname") == id.ToString("D") || Text(e, "improvedname") == name)))
            return Unknown("ignore-rules or quality suppression needs explicit resolution.");
        if (limit is { } maximumRating && existing + requested > maximumRating)
            return Unknown($"existing rating {existing} plus requested rating {requested} exceeds the selected limit {maximumRating}; partial grants are not admitted.");
        bool Named(Owner o, params string[] names) => names.Contains(Text(o.Source, "name")) || names.Contains(Text(o.Saved, "name"));
        if (owners.Any(o => o.Kind == "Bioware" && Named(o, "Damage Compensators", "Damage Compensators (2050)")
            || o.Kind == "Power" && Named(o, "Pain Resistance")))
            return Unknown("the selected quality forbids an owned Damage Compensators or Pain Resistance source.");
        if (baseline.Condition is not { } condition) return Unknown("biological condition authority is unavailable.");
        // Drugs.GenerateImprovement creates ordinary Quality effects per level;
        // they are not the custom Drug attribute rows. Stock literal effects sum
        // to this transient value before the existing unique/precedence selector.
        var transient = Improvement("Quality", plan.TargetDrugId.ToString("D"), true, "CMThresholdOffset", "",
            checked(requested * perRating), 0, 0, 0, 0, false, "", 1, "", "");
        return new(requested, existing, requested, limit, digest,
            (condition with { ThresholdOffset = Channel("CMThresholdOffset", transient: transient) }).WithDamage(0, 0), null);
    }

    internal IReadOnlyDictionary<string, int> DoseEffectiveAttributes(WorkspaceDrugDosePlan plan,
        CharacterSheetDerivedSection baseline, bool unclamp)
    {
        var effective = baseline.Attributes.ToDictionary(a => a.Name, a => a.Total, StringComparer.Ordinal);
        foreach (string name in new[] { "CHA", "WIL" })
        {
            var row = Node(root, "attributes")!.Elements("attribute").Single(a => Text(a, "name") == name);
            decimal delta = plan.Contributions.Single(c => c.Target == "attribute:" + name).Delta;
            // Frozen Drugs.GenerateImprovement emits a custom, nonunique
            // augmented Attribute row (rating 1), not a base allocation or pool
            // bonus. Insert it BEFORE the existing custom/unique/precedence selector,
            // rounding, augmented cap and zero floor in Attribute/Native.
            var transient = Improvement("Drug", plan.TargetDrugId.ToString("D"), true, "Attribute", name,
                0, delta, 0, 0, 0, false, "", 1, "", "");
            transient.SetElementValue("custom", true);
            effective[name] = Attribute(name, Int(row, "metatypemin"), Int(row, "metatypemax"),
                Int(row, "metatypeaugmax"), Int(row, "base"), Int(row, "karma"),
                unclamp, transient).Current;
        }
        return effective;
    }
}
