using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;
using Chummer.Application.Workspaces;

namespace Chummer.Application.Characters;

// Read-only compatibility for a complete historical Sum-to-Ten selection.
// The profile's Priority default is NOT a proof for this creation method:
// independently bind all five saved ranks to its table/weights/target, then
// replay the explicitly saved choices. No new draft, spend or grant is issued.
internal static class CharacterLegacySumToTenTalent10801
{
    internal const string MysticAdept = "9d53e1e4-3f31-40cb-bfbe-4b94f5ba757e";
    internal static void Review(XElement root, ICharacterSourceDataContext context,
        List<CharacterLegacyQualityRecovery10790.QualityChange> changes,
        List<string> digests, List<Func<bool>> rechecks)
    {
        if (!TryResolve(root, context, "Metatype", out var grants, out _, out _, out _, out _, out var digest)) return;
        var original = new XElement(root);
        var owner = root.Element("qualities")!.Elements("quality").Single(q =>
            q.Element("id")?.Value == MysticAdept || q.Element("sourceid")?.Value == MysticAdept);
        changes.Add(new("Quality", CharacterSheetOwnerGraph.Id(owner, "guid"), Guid.Parse(MysticAdept), "Mystic Adept", "SR5", "69",
            "Saved origin: Metatype. Human does not grant Mystic Adept. The 5.202.0 save does not attest how this origin was written. "
                + "Saved creation method: Sum-to-Ten; this profile currently defaults to Priority. These are distinct methods.",
            "Choose Heritage for this talent in a separate copy, using the saved Sum-to-Ten ranks and choices against the retained table, "
                + "rank weights and target. All five ranks total the source target; selected skill grants: "
                + string.Join(", ", grants.Skills.Values.Select(g => g.CanonicalName + " " + g.BaseRating))
                + ". This is a present owner choice, not proof of the historical creator. Keep Human, Sum-to-Ten, the selected sources, "
                + "paid skill ranks, Karma, spells and all effects unchanged. This choice authorizes no creation, purchase or new grant."));
        digests.Add(digest);
        rechecks.Add(() => TryResolve(original, context, "Metatype", out _, out _, out _, out _, out _, out var final) && final == digest);
        owner.Element("qualitysource")!.Value = "Heritage";
    }
    internal static bool TryResolve(XElement root, ICharacterSourceDataContext context, string origin,
        out CharacterCreationTalentSkillGrants grants, out IReadOnlyList<string> groups,
        out IReadOnlyList<CharacterCreationTalentQualitySource> qualities,
        out int? magic, out int? resonance, out string digest)
    {
        grants = null!; groups = []; qualities = []; magic = null; resonance = null; digest = "";
        try
        {
            string Scalar(XElement parent, string name)
            {
                var nodes = parent.Elements(name).ToArray();
                if (nodes is not [var node] || node.HasAttributes || node.HasElements
                    || node.Nodes().Any(n => n is not XText)) throw new InvalidDataException("Missing or ambiguous saved choice.");
                return node.Value;
            }
            if (root.Name != "character" || root.HasAttributes
                || Scalar(root, "gameedition") != "SR5" || !bool.Parse(Scalar(root, "created"))
                || Scalar(root, "buildmethod") != CharacterCreationBuildMethods.SumToTen
                || Scalar(root, "appversion") != "5.202.0"
                || root.Elements(CharacterCreationLifestyleMechanicsRules.CapabilityElement).Any()
                || Scalar(root, "prioritytalent") != "Mystic Adept"
                || Scalar(root, "metatype") != "Human" || Scalar(root, "metavariant") != "") return false;
            var facts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var field in new[] { "settings", "buildmethod", "appversion", "metatype", "metavariant", "prioritytalent",
                "prioritymetatype", "priorityattributes", "priorityspecial", "priorityresources" }) facts.Add(field, Scalar(root, field));
            var skillNodes = root.Elements("priorityskills").ToArray();
            var rankNodes = skillNodes.Where(n => !n.HasElements && !string.IsNullOrWhiteSpace(n.Value)).ToArray();
            if (rankNodes is not [var skillRank] || skillRank.HasAttributes || skillNodes.Length != 2) return false;
            var choiceNode = skillNodes.Single(n => n != skillRank);
            if (choiceNode.HasAttributes || choiceNode.Nodes().Any(n => n is not XElement && (n is not XText t || !string.IsNullOrWhiteSpace(t.Value)))
                || choiceNode.Elements().Any(n => n.Name != "priorityskill" || n.HasAttributes || n.HasElements
                    || n.Value.Length == 0 || n.Value != n.Value.Trim())) return false;
            facts.Add("priorityskills", skillRank.Value);
            string[] choices = choiceNode.Elements().Select(n => n.Value).ToArray();
            bool hasChoices = true;
            if (choices.Length is < 1 or > CharacterCreationTalentSkillGrantTypes.MaximumPromptSlots
                || choices.Distinct(StringComparer.Ordinal).Count() != choices.Length) return false;
            if (!context.TryResolveCreationPrerequisiteAuthority(out var authority)
                || !authority.IsAuthoritative || authority.Blockers.Count != 0
                || authority.Schema != CharacterCreationPrerequisiteSchemas.AuthorityV1
                || authority.BuildMethod is not (CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen)
                || authority.SettingsProfileId != facts["settings"]
                || authority.AuthorityDigest != CharacterCreationPrerequisiteAuthorityDigest.Compute(authority)
                || authority.SumToTenTarget is not > 0) return false;
            var assignments = new List<CharacterCreationPriorityOptionProjection>();
            foreach (var (field, category) in new[] {
                ("prioritymetatype", CharacterCreationPriorityCategoryIds.Heritage),
                ("priorityattributes", CharacterCreationPriorityCategoryIds.Attributes),
                ("priorityspecial", CharacterCreationPriorityCategoryIds.Talent),
                ("priorityskills", CharacterCreationPriorityCategoryIds.Skills),
                ("priorityresources", CharacterCreationPriorityCategoryIds.Resources) })
            {
                var options = authority.Options.Where(o => o.CategoryId == category
                    && string.Create(CultureInfo.InvariantCulture, $"{o.Rank},{o.SumToTenValue}") == facts[field]).ToArray();
                if (options is not [var option] || authority.RankWeights.Count(w => w.Rank == option.Rank && w.Value == option.SumToTenValue) != 1) return false;
                assignments.Add(option);
            }
            if (assignments.Sum(a => a.SumToTenValue) != authority.SumToTenTarget) return false;
            var heritages = assignments.Single(a => a.CategoryId == CharacterCreationPriorityCategoryIds.Heritage).HeritageOptions
                .Where(h => h.MetatypeName == facts["metatype"] && string.IsNullOrEmpty(h.MetavariantSourceId)
                    && !string.IsNullOrEmpty(h.MetatypeSourceId) && string.IsNullOrEmpty(h.MetavariantName)).ToArray();
            if (heritages is not [var heritage] || !heritage.IsEnabled || heritage.Blockers.Count != 0
                || !CharacterSheetDerivedQuery.TryMetatype(root, context, out var metatypeXml, out _, out _)
                || CharacterSheetOwnerGraph.Text(CharacterSheetOwnerGraph.Parse(metatypeXml), "id") != heritage.MetatypeSourceId) return false;
            // Windows writes a rank letter. Native-written imported files may
            // contain the explicit rank/value pair. Match either exact persisted
            // spelling to one retained option; never reconstruct other ranks.
            var ranks = authority.Options.Where(option => option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                && (option.Rank == facts["priorityspecial"] || string.Create(CultureInfo.InvariantCulture,
                    $"{option.Rank},{option.SumToTenValue}") == facts["priorityspecial"])).ToArray();
            if (ranks is not [var rank]) return false;
            if (authority.Options.Count(option => option.CategoryId == CharacterCreationPriorityCategoryIds.Skills
                && (option.Rank == facts["priorityskills"] || string.Create(CultureInfo.InvariantCulture,
                    $"{option.Rank},{option.SumToTenValue}") == facts["priorityskills"])) != 1) return false;
            var talents = rank.TalentOptions.Where(option => option.Value == facts["prioritytalent"]).ToArray();
            if (talents is not [var talent] || !talent.IsEnabled || talent.Blockers.Count != 0 || talent.Depth is not null
                || talent.ActiveSkillGrant is not null && talent.SkillGroupGrant is not null) return false;

            string[] activeIds = [], groupIds = [];
            if (talent.ActiveSkillGrant is { } active)
            {
                if (!hasChoices) return false;
                var ids = new List<string>();
                foreach (string name in choices)
                {
                    var matches = active.Options.Where(option => option.CanonicalName == name).ToArray();
                    if (matches is not [var option]) return false;
                    ids.Add(option.SelectionId);
                }
                activeIds = ids.ToArray();
            }
            else if (talent.SkillGroupGrant is { } grouped)
            {
                if (!hasChoices) return false;
                var ids = new List<string>();
                foreach (string name in choices)
                {
                    var matches = grouped.Options.Where(option => option.CanonicalName == name).ToArray();
                    if (matches is not [var option]) return false;
                    ids.Add(option.SelectionId);
                }
                groupIds = ids.ToArray();
            }
            else if (choices.Length != 0) return false;

            var blockers = new List<string>();
            var plan = CharacterCreationPrerequisiteService.ResolveTalentGrantPlan(talent, activeIds, groupIds, blockers);
            if (blockers.Count != 0
                || !context.TryResolveCreationSkillsCatalog(out var catalog)
                || !CharacterCreationSkillsCatalogAuthority.IsValid(catalog)
                || catalog!.SettingsProfileId != authority.SettingsProfileId
                || catalog.RawProfileInputsDigest != authority.RawProfileInputsDigest
                || catalog.SkillsInputsDigest != authority.EffectiveSkillsInputsDigest
                || !context.TryResolveCareerSettingsProfile(out string settingsXml, out _)
                || !CharacterCreationStandardPrioritySkillsRules.TryReadCreationRatingLimit(
                    CharacterSheetOwnerGraph.Parse(settingsXml), "maxskillratingcreate", "maxskillrating", out int maximum)
                || !CharacterCreationStandardPrioritySkillsRules.IsSupportedCreationRatingLimit(maximum)
                || !CharacterCreationTalentSkillGrants.TryResolveImportedPlan5693(plan, catalog, maximum, out grants)
                || !context.TryResolveCreationMagicResonanceAuthority(out var magicAuthority)
                || !CharacterCreationMagicResonanceDraftIntegrity.IsValidAuthority(magicAuthority,
                    null)
                || !magicAuthority.IsAuthoritative || magicAuthority.Blockers.Count != 0
                || magicAuthority.SettingsProfileId != authority.SettingsProfileId
                || magicAuthority.PrerequisiteAuthorityDigest != authority.AuthorityDigest) return false;
            var magicTalents = magicAuthority.Talents.Where(option => option.Identity.PrioritySourceId == rank.SourceId
                && option.Rank == rank.Rank && option.Identity.TalentSelectionId == talent.SelectionId
                && option.Identity.TalentValue == talent.Value
                && option.SourceNodeDigest == talent.PriorityChildNodeDigest).ToArray();
            if (magicTalents is not [var magicTalent] || !magicTalent.IsEnabled || magicTalent.Blockers.Count != 0
                || !CharacterCreationTalentQualitySourceRules.MatchesTalent(
                    magicTalent.CanonicalSourceXml, magicTalent.GrantedQualitySources)
                || !talent.GrantedQualities.SequenceEqual(
                    magicTalent.GrantedQualitySources!.Select(quality => quality.Reference), StringComparer.Ordinal)) return false;

            if (magicTalent.GrantedQualitySources is not [var quality] || quality.SourceId != MysticAdept
                || quality.ForcedSelection != "" || talent.Value != "Mystic Adept" || talent.Resonance is not null
                || talent.Magic is not > 0 || grants.Groups.Count != 0 || groups.Count != 0) return false;
            var qualityOwners = root.Element("qualities")?.Elements("quality").Where(q =>
                q.Element("id")?.Value == MysticAdept || q.Element("sourceid")?.Value == MysticAdept).ToArray();
            if (qualityOwners is not [var owner] || Scalar(owner, "qualitysource") != origin
                || Scalar(owner, "name") != "Mystic Adept" || Scalar(owner, "extra") != ""
                || Scalar(owner, "source") != "SR5" || Scalar(owner, "qualitytype") != "Positive"
                || !Guid.TryParse(Scalar(owner, "guid"), out var instance) || instance == Guid.Empty
                || owner.Elements("id").Any(n => n.HasAttributes || n.HasElements || n.Value != MysticAdept)
                || owner.Elements("sourceid").Any(n => n.HasAttributes || n.HasElements || n.Value != MysticAdept)
                || owner.Elements("id").Count() > 1 || owner.Elements("sourceid").Count() > 1
                || context is not ICharacterSheetOwnerSourceContext sources
                || !sources.TryResolveSheetOwnerSource("Quality", Guid.Parse(MysticAdept), out var qualitySource)
                || qualitySource is null || !XNode.DeepEquals(CharacterSheetOwnerGraph.Parse(qualitySource.SourceXml), CharacterSheetOwnerGraph.Parse(quality.CanonicalSourceXml))) return false;
            var canonical = CharacterSheetOwnerGraph.Parse(quality.CanonicalSourceXml);
            foreach (string field in new[] { "bonus", "firstlevelbonus" })
            {
                var saved = CharacterSheetOwnerGraph.Node(owner, field);
                var source = CharacterSheetOwnerGraph.Node(canonical, field);
                if (saved is not null && (saved.HasElements || saved.HasAttributes || !string.IsNullOrWhiteSpace(saved.Value))
                    && !XNode.DeepEquals(saved, source is null ? null : new XElement(field, source.Nodes()))) return false;
            }
            if (!CharacterSheetOwnerGraph.MatchesLegacyTalentRows10801(root, grants)) return false;
            foreach (var grant in grants.Skills.Values)
            {
                var skills = root.Element("newskills")?.Element("skills")?.Elements("skill")
                    .Where(s => s.Element("suid")?.Value == grant.SourceId).ToArray();
                if (skills is not [var skill] || !int.TryParse(Scalar(skill, "base"), out int paid) || paid < 0
                    || !int.TryParse(Scalar(skill, "karma"), out int karma) || karma < 0) return false;
            }
            groups = []; qualities = magicTalent.GrantedQualitySources;
            magic = talent.Magic; resonance = null;
            digest = CharacterCreationFinalizationDigest.Compute(new {
                Schema = "chummer.sr5-legacy-sumtoten-talent-read10801/v1", Facts = facts, Choices = choices,
                Root = CharacterCreationOwnedGearGraph1233.GraphDigest(root), Assignments = assignments, Heritage = heritage,
                Prerequisite = authority, Skills = catalog, Magic = magicAuthority, Plan = plan, Quality = qualitySource
            });
            return true;
        }
        catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException or FormatException or OverflowException or InvalidOperationException)
        { return false; }
    }
}

internal sealed partial class CharacterSheetOwnerGraph
{
    internal static bool MatchesLegacyTalentRows10801(XElement root, CharacterCreationTalentSkillGrants grants)
    {
        var saved = (Node(root, "improvements")?.Elements() ?? []).Where(e => Text(e, "improvementttype", "") is "SkillBase" or "SkillGroupBase");
        var expected = grants.Skills.Values.Select(g => CharacterCreationAwakenedLegacyProjector.Improvement("SkillBase", g.CanonicalName, "", "Heritage", g.BaseRating));
        return saved.Select(Key).Order(StringComparer.Ordinal).SequenceEqual(expected.Select(Key).Order(StringComparer.Ordinal));
    }
}

internal sealed partial class CharacterCreationPriorityGrantAuthority3563
{
    private readonly LegacySumToTen10801? legacySumToTen10801;
    private CharacterCreationPriorityGrantAuthority3563(LegacySumToTen10801 read) : this(null!, default, 0, "", "") => legacySumToTen10801 = read;
    private static CharacterCreationPriorityGrantAuthority3563? CaptureLegacySumToTen10801(WorkspaceStoredDocument observation, ICharacterSourceDataContext? context)
    {
        var aux = observation.Document.AuxiliaryState;
        if (context is null || observation.Document.RulesetId != "sr5" || aux.CharacterCreationFinalizationArchive is not null
            || aux.CharacterCreationFinalizationReceipts is { Count: > 0 }) return null;
        var root = CharacterSheetOwnerGraph.Parse(observation.Document.Content);
        return CharacterLegacySumToTenTalent10801.TryResolve(root, context, "Heritage", out _, out _, out _, out _, out _, out string digest)
            ? new(new LegacySumToTen10801(digest)) : null;
    }
    private sealed class LegacySumToTen10801(string captured)
    {
        internal bool TryResolve(XElement root, ICharacterSourceDataContext context,
            out CharacterCreationTalentSkillGrants grants, out IReadOnlyList<string> groups,
            out IReadOnlyList<CharacterCreationTalentQualitySource> qualities, out int? magic, out int? resonance, out string digest)
            => CharacterLegacySumToTenTalent10801.TryResolve(root, context, "Heritage", out grants, out groups, out qualities, out magic, out resonance, out digest)
                && digest == captured;
    }
}
