using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public static partial class CharacterCurrentRuleEnvironmentConsumers
{
    // A Career sheet can have a variant even if its Creation method cannot select
    // one today. Resolve the saved parent/child pair through the sheet catalogue.
    // This read carries condition authority only and never constructs a Creation quote.
    internal sealed record ImportedAiConditionRead(string SettingsId, Guid ParentId,
        string SettingsXml, string ParentXml, string ConditionDigest,
        IReadOnlyList<(string Kind, Guid SourceId, string SourceXml)> Sources);

    private static ImportedAiConditionRead? ReadImportedAiCondition(
        CharacterCurrentRuleEnvironmentContext current, ICharacterSourceDataContext source)
    {
        if (!CurrentCharacterRuleSourceSemantics.IsImportedAiConditionProfile10990(
                current.SemanticsProfile, current.SemanticsFingerprint) || current.Stage != CharacterCurrentRuleStage.Career
            || !current.VerifyRetainedArchive() || source is not ICharacterSheetOwnerSourceContext ownerSource)
            return null;
        // Only the issuer's existing synchronous evaluation can reuse this
        // source-bound calculation. A different character, owner, revision,
        // mutable input, source object or thread always gets a fresh observation.
        var evaluation = RetainedEvaluationFor2764(current, source);
        if (evaluation?.ImportedAiCondition is { } prior) return prior;
        var root = ParseCreation1949(current.CharacterXml);
        // A retained AI condition projection cannot stand in for an unimplemented
        // skill, talent, purchase, advancement or played-character operation.
        if (!HasImportedAiConditionScope(current.Current, root)) return null;
        if (!source.TryResolveCreationSourceProfile(out var profile)
            || profile.BuildMethod != CharacterCreationBuildMethods.Karma
            || profile.SettingsProfileId != (string?)root.Element("settings")
            || !HasImportedSettingsIdentity5691(profile)
            || !CharacterCreationPrerequisiteAuthorityDigest.IsCanonical(profile.RawProfileInputsDigest)
            || !source.TryResolveCareerSettingsProfile(out string settings, out string settingsState)
            || string.IsNullOrWhiteSpace(settingsState)
            || !CharacterSheetDerivedQuery.TryMetatype(root, source, out string selectedMetatype, out string metatypeState, out var parentId)
            || !ownerSource.TryResolveSheetNamedSource("Metatype", parentId.ToString("D"), out var parent)
            || parent is null || parent.SourceId != parentId)
            return null;

        var observed = CharacterSheetDerivedQuery.ParseImportedCareerForEvaluation6371(
            current, source, evaluation);
        if (!observed.IsCurrent || observed.Owners is not { ImportedArtificialIntelligence10863: true } owners
            || observed.Sheet is not { AiCondition: { } ai, Condition: null, AuthorityDigest: { } sheetDigest }
            || !current.VerifyRetainedArchive()) return null;
        var sources = owners.AiSelectedSources10990();
        if (sources.Any(owner => owner.Kind is not ("Metatype" or "Quality" or "Gear"))) return null;
        string digest = CharacterCreationFinalizationDigest.Compute(new {
            current.BindingDigest, profile.RawProfileInputsDigest, settingsState,
            selectedMetatype, metatypeState, parentId, owners.AuthorityDigest, sheetDigest, ai
        });
        var result = new ImportedAiConditionRead(profile.SettingsProfileId, parentId, settings,
            parent.SourceXml, digest, sources);
        if (evaluation is not null)
        {
            if (!ReferenceEquals(evaluation, RetainedEvaluationFor2764(current, source))) return null;
            evaluation.ImportedAiCondition = result;
        }
        return result;
    }

    // A character with other populated domains keeps its existing rules profile.
    // Saving session damage may add a transfer to the otherwise unchanged workspace.
    internal static bool HasImportedAiConditionScope(
        Chummer.Application.Workspaces.WorkspaceStoredDocument workspace, XElement root)
        => (workspace.Document.AuxiliaryState with { SessionConditionTransfers = null }).IsEmpty
            && OnlyImportedAiConditionDomains(root);

    private static bool OnlyImportedAiConditionDomains(XElement root)
    {
        if (!CreationXmlSafe1950(root)) return false;
        foreach (var name in new[] { "priorities", "prioritytalent", "priorityskills", "priorityspecial",
            "prioritymetatype", "priorityattributes", "priorityresources", "skills", "skillgroups",
            "knowledgeskills", "weapons", "armors", "powers", "spells", "complexforms", "tradition",
            "stream", "lifestyles", "mentors", "spirits", "metamagics", "arts", "aiprograms",
            "vehicles", "cyberwares", "biowares", "martialarts", "sustainedspells", "stackedfoci" })
        {
            var rows = root.Elements(name).ToArray();
            if (rows.Length > 1 || rows.Any(row => row.HasAttributes || row.HasElements
                    || !string.IsNullOrWhiteSpace(row.Value))) return false;
        }
        var skillContainers = root.Elements("newskills").ToArray();
        return skillContainers.Length <= 1 && skillContainers.All(skills => !skills.HasAttributes
            && !DirectSkillText1949(skills) && skills.Elements().GroupBy(row => row.Name).All(group => group.Count() == 1)
            && skills.Elements().All(row => row.Name.LocalName is "skills" or "skillgroups" or "knowledgeskills"
                && !row.HasAttributes && !row.HasElements && string.IsNullOrWhiteSpace(row.Value)));
    }

    private static IReadOnlyDictionary<string, XElement>? ImportedAiSelectedRows(
        CharacterCurrentRuleDomain domain, ImportedAiConditionRead read)
    {
        var rows = new Dictionary<string, XElement>(StringComparer.Ordinal);
        if (domain == CharacterCurrentRuleDomain.Profile)
            rows.Add("settings/id:" + read.SettingsId, ParseCreation1949(read.SettingsXml));
        else if (domain == CharacterCurrentRuleDomain.Metatypes)
            rows.Add("metatypes/id:" + read.ParentId.ToString("D"), ParseCreation1949(read.ParentXml));
        else
        {
            var (kind, container) = domain switch {
                CharacterCurrentRuleDomain.Gear => ("Gear", "gears"),
                CharacterCurrentRuleDomain.Qualities => ("Quality", "qualities"),
                _ => (string.Empty, string.Empty)
            };
            if (kind.Length == 0) return rows; // Absence was checked against the document and the reconciled owner graph.
            foreach (var owner in read.Sources.Where(owner => owner.Kind == kind))
            {
                string key = container + "/id:" + owner.SourceId.ToString("D");
                var node = ParseCreation1949(owner.SourceXml);
                // A quality can have several saved instances from the same source.
                if (rows.TryGetValue(key, out var previous)
                    && !XNode.DeepEquals(CreationComparisonTree1949(previous), CreationComparisonTree1949(node)))
                    return null;
                rows[key] = node;
            }
        }
        return rows;
    }

    private static bool ImportedAiInputMatches(CharacterCurrentRuleEnvironmentContext current,
        CharacterCurrentRuleCatalogInput input)
    {
        string? expected = input.Domain switch {
            CharacterCurrentRuleDomain.Profile => "settings.xml",
            CharacterCurrentRuleDomain.Metatypes => "metatypes.xml",
            CharacterCurrentRuleDomain.Qualities => "qualities.xml",
            CharacterCurrentRuleDomain.Gear => "gear.xml",
            _ => Enum.IsDefined(input.Domain) ? input.Domain.ToString().ToLowerInvariant() + ".xml" : null
        };
        return expected is not null && input.Query == expected && input.Blockers.Count == 0
            && current.IsUnchanged && input.ContextDigest == current.BindingDigest
            && input.Dependencies.SequenceEqual(new[] {current.CaptureDigest, current.EffectivePolicyDigest,
                current.RequiredPackageSetDigest ?? string.Empty, current.SemanticsProfile, current.SemanticsFingerprint})
            && input.Entries.Count is > 0 and <= 65536
            && input.Entries.Select(row => row.Key).Distinct(StringComparer.Ordinal).Count() == input.Entries.Count
            && input.Entries.Count(row => row.Key == "$global") == 1;
    }

    private static bool ImportedAiGlobalMatches(CharacterCurrentRuleDomain domain, XElement root)
    {
        if (domain is CharacterCurrentRuleDomain.Profile or CharacterCurrentRuleDomain.Metatypes or CharacterCurrentRuleDomain.Priorities)
            return CreationSyntax1949(root, domain);
        if (domain == CharacterCurrentRuleDomain.Lifestyles)
            return CreationSyntax1949(root, domain, lifestyleQualities: true, lifestyleAvailability: true, stockLifestyles: true);
        if (domain == CharacterCurrentRuleDomain.Skills) return ValidSkillsGlobal1949(root);
        if (TalentsLoadoutDomain1949(domain))
        {
            try { ValidateTalentsGlobal1949(domain, root); return true; }
            catch (Exception error) when (TalentsFailure1949(error)) { return false; }
        }
        if (domain is not (CharacterCurrentRuleDomain.Qualities or CharacterCurrentRuleDomain.Gear)
            || root.Name != "chummer" || root.HasAttributes || DirectSkillText1949(root)
            || !CurrentBlackMarketCategoryMetadata1960(root)) return false;
        return root.Elements().GroupBy(node => node.Name).All(group => group.Count() == 1)
            && root.Elements().All(node => node.Name == "categories"
                ? !node.HasAttributes && node.Elements().All(category => category.Name == "category"
                    && !category.HasElements && category.Attributes().All(attr => attr.Name == "translate" || attr.Name == "blackmarket"))
                : domain == CharacterCurrentRuleDomain.Qualities && node.Name == "xpathqueries"
                    && NativeQualitySearchMetadata1958(node));
    }

    public static CharacterCurrentRuleCatalogValidation? ValidateImportedAiCatalog10990(
        CharacterCurrentRuleEnvironmentContext current, CharacterCurrentRuleCatalogInput input,
        ICharacterSourceDataContext source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ImportedAiInputMatches(current, input))
            return null;
        var read = ReadImportedAiCondition(current, source);
        if (read is null || ImportedAiSelectedRows(input.Domain, read) is not { } selected) return null;
        var found = new HashSet<string>(StringComparer.Ordinal);
        // The retained merger issues the ordered observations. Refuse any operation
        // that does not name this file and exact dependency set.
        for (int index = 0; index < input.Operations.Count; index++)
        {
            var op = input.Operations[index];
            if (op.Order != index || op.Query != input.Query
                || !CharacterCreationFinalizationDigest.IsCanonical(op.SourceIdentity)
                || !CharacterCreationFinalizationDigest.IsCanonical(op.SourceDigest)
                || op.Phase is not ("amend_" or "custom_" or "override_")
                || op.Operation is not ("" or "RECURSE" or "REPLACE" or "REMOVE" or "APPEND" or "ADDNODE")
                || !op.Dependencies.SequenceEqual(input.Dependencies, StringComparer.Ordinal)) return null;
        }
        var entries = new List<CharacterCurrentRuleCatalogEntry>(input.Entries.Count);
        foreach (var row in input.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.State == CharacterCurrentRuleEntryState.Tombstone)
            {
                if (!input.Operations.Any(op => op.IsTombstone && op.BeforeXml == row.Xml)) return null;
                entries.Add(row);
                continue;
            }
            if (row.State != CharacterCurrentRuleEntryState.AvailableNotSelected || row.UnavailableReason is not null)
                return null;
            var node = ParseCreation1949(row.Xml);
            if (!CreationXmlSafe1950(node) && (row.Key == "$global" || selected.ContainsKey(row.Key))) return null;
            if (row.Key == "$global")
            {
                if (!ImportedAiGlobalMatches(input.Domain, node)) return null;
                entries.Add(row);
            }
            else if (selected.TryGetValue(row.Key, out var expected))
            {
                if (input.Domain == CharacterCurrentRuleDomain.Profile) node = new XElement("settings", node.Nodes());
                if (!XNode.DeepEquals(CreationComparisonTree1949(node), CreationComparisonTree1949(expected))
                    || !found.Add(row.Key)) return null;
                entries.Add(row);
            }
            else entries.Add(row with {
                State = CharacterCurrentRuleEntryState.Unavailable,
                UnavailableReason = "imported-ai-condition-unselected-source"
            });
        }
        if (found.Count != selected.Count || !current.IsUnchanged) return null;
        return CharacterCurrentRuleCatalogValidation.CreateSnapshot(input, entries.AsReadOnly(), [],
            "chummer.imported-ai-retained-condition.v1");
    }

    public static CharacterCurrentRuleDomainExecution? ExecuteImportedAiDomain10990(
        CharacterCurrentRuleEnvironmentContext current, CharacterCurrentRuleCatalogValidation catalog,
        ICharacterSourceDataContext source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!catalog.IsComplete || !ImportedAiInputMatches(current, catalog.Input)
            || catalog.GrammarProfile != "chummer.imported-ai-retained-condition.v1") return null;
        var read = ReadImportedAiCondition(current, source);
        if (read is null || ImportedAiSelectedRows(catalog.Domain, read) is not { } selected) return null;
        var keys = selected.Keys.Order(StringComparer.Ordinal).ToArray();
        if (!catalog.Entries.Where(row => row.Key != "$global" && row.State == CharacterCurrentRuleEntryState.AvailableNotSelected)
                .Select(row => row.Key).Order(StringComparer.Ordinal).SequenceEqual(keys)) return null;
        return new(current, catalog, keys.Length > 0 ? CharacterCurrentRuleConsumptionState.Evaluated
            : CharacterCurrentRuleConsumptionState.NotConfigured, keys,
            CharacterCreationFinalizationDigest.Compute(new {read.ConditionDigest, keys, catalog.Domain}), []);
    }
}
