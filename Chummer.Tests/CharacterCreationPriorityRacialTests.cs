using System.Reflection;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationPriorityRacialTests
{
    // Independent historical oracle. Read movement directly from the original
    // child XML rather than using the current projection's inheritance metadata.
    private static CharacterCreationPrerequisiteAuthority PreVariantAuthority(
        CharacterCreationPrerequisiteAuthority current)
    {
        var metatypes = LoadRacialData("metatypes.xml");
        CharacterCreationPriorityHeritageOptionProjection Earlier(CharacterCreationPriorityHeritageOptionProjection row)
        {
            if (row.MetavariantName is null && row.MetatypeName != "Troll") return row;
            var disabled = row with
            {
                IsEnabled = false, BaseBonuses = null, RacialGrantMetatype = null, RacialQualitySources = null,
                Blockers = [CharacterCreationPrerequisiteBlockers.HeritageSelectionUnsupported]
            };
            if (row.MetavariantSourceId is null) return disabled;
            var child = FindRacialRow(metatypes, row.MetatypeName).Element("metavariants")!
                .Elements("metavariant").Single(node => node.Element("id")?.Value == row.MetavariantSourceId);
            if (child.Element("movement") is not null
                || new[] { "walk", "run", "sprint" }.All(field => child.Element(field) is not null))
                return disabled with { SourceAnchorIds = [row.SourceAnchorIds[0],
                    $"metatypes.xml#metatype:{row.MetatypeSourceId}:metavariant:{row.MetavariantSourceId}"] };
            return disabled with
            {
                MetatypeSourceId = "", MetavariantSourceId = null, Movement = CharacterCreationMetatypeMovementProjection.Unavailable,
                SourceAnchorIds = [row.SourceAnchorIds[0], $"metatypes.xml#unresolved:{row.MetatypeName}"]
            };
        }

        var prior = current with { Options = current.Options.Select(rank => rank with
            { HeritageOptions = rank.HeritageOptions.Select(Earlier).ToArray() }).ToArray() };
        return prior with { AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(prior) };
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Priority_heritage_reopens_pre_variant_catalog_without_granting_new_choices(string method)
    {
        using var context = ReadyContext.Create(true, buildMethod: method);
        var saved = context.Store.Get(context.WorkspaceId).Value!;
        var source = context.Resolver.TryCreateContext(saved.Document.Content)!;
        Assert.IsTrue(source.TryResolveCreationPrerequisiteAuthority(out var current));
        var prior = PreVariantAuthority(current);
        Assert.AreNotEqual(current.AuthorityDigest, prior.AuthorityDigest);
        var human = saved.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft! with { AuthorityDigest = prior.AuthorityDigest };
        human = human with { DraftDigest = CharacterCreationPrerequisiteDraftIntegrity.ComputeDigest(human) };
        Assert.IsTrue(CharacterCreationPriorityAuthorityCompatibility.TryReconstructLegacyPendingDraftAuthority(
            human, current, out var restored));
        Assert.AreEqual(prior.AuthorityDigest, CharacterCreationPrerequisiteAuthorityDigest.Compute(restored!));
        var troll = current.Options.SelectMany(row => row.HeritageOptions)
            .First(option => option.IsEnabled && option.MetatypeName == "Troll" && option.MetavariantName is null);
        var forged = human with { HeritageSelection = human.HeritageSelection! with
            { SelectionId = troll.SelectionId, MetatypeName = troll.MetatypeName, MetatypeSourceId = troll.MetatypeSourceId } };
        forged = forged with { DraftDigest = CharacterCreationPrerequisiteDraftIntegrity.ComputeDigest(forged) };
        Assert.IsFalse(CharacterCreationPriorityAuthorityCompatibility.MatchesLegacyPendingDraftAuthority(forged, current));
        var changed = current with { RawMetatypesXmlDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8("changed") };
        changed = changed with { AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(changed) };
        Assert.IsFalse(CharacterCreationPriorityAuthorityCompatibility.MatchesLegacyPendingDraftAuthority(human, changed));
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Priority_heritage_admits_complete_troll_and_source_priced_oni(string method)
    {
        var metatypes = LoadRacialData("metatypes.xml");
        var priorities = LoadRacialData("priorities.xml");
        var qualities = LoadRacialData("qualities.xml");
        var authority = ProjectRacialData(method, priorities, metatypes, qualities);
        Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));
        var troll = FindRacialRow(metatypes, "Troll");
        var ork = FindRacialRow(metatypes, "Ork");
        var oni = ork.Element("metavariants")!.Elements("metavariant").Single(row => row.Element("name")!.Value == "Oni");
        foreach (var rank in authority.Options.Where(row => row.CategoryId == CharacterCreationPriorityCategoryIds.Heritage))
        {
            var sourceRank = priorities.Root!.Element("priorities")!.Elements("priority")
                .Single(row => row.Element("category")!.Value == "Heritage" && row.Element("value")!.Value == rank.Rank
                    && row.Element("prioritytable") is null);
            foreach (var option in rank.HeritageOptions.Where(option => option.MetatypeName == "Troll" && option.MetavariantName is null
                || option.MetatypeName == "Ork" && option.MetavariantName == "Oni" && rank.Rank != "C"))
            {
                Assert.IsTrue(option.IsEnabled, $"{method}/{rank.Rank}/{option.MetatypeName}: {string.Join(",", option.Blockers)}");
                var source = option.MetavariantName is null ? troll : oni;
                var sourceChoice = sourceRank.Element("metatypes")!.Elements("metatype")
                    .Single(row => row.Element("name")!.Value == option.MetatypeName);
                if (option.MetavariantName is not null)
                    sourceChoice = sourceChoice.Element("metavariants")!.Elements("metavariant")
                        .Single(row => row.Element("name")!.Value == "Oni");
                Assert.AreEqual(int.Parse(sourceChoice.Element("value")!.Value), option.SpecialAttributePoints);
                Assert.AreEqual(int.Parse(sourceChoice.Element("karma")!.Value), option.KarmaCost);
                Assert.AreEqual((option.MetavariantName is null ? troll : ork).Element("id")!.Value, option.MetatypeSourceId);
                Assert.AreEqual(option.MetavariantName is null ? null : oni.Element("id")!.Value, option.MetavariantSourceId);
                AssertRacialAttributes(source, option.Attributes);
                var grants = option.RacialQualitySources!;
                CollectionAssert.AreEqual(source.Element("qualities")!.Descendants("quality").Select(row => row.Value).ToArray(),
                    grants.Select(row => row.Name).ToArray());
                Assert.IsTrue(grants.All(CharacterCreationTalentQualitySourceRules.IsValidSource));
                foreach (var grant in grants)
                    Assert.AreEqual(qualities.Root!.Element("qualities")!.Elements("quality")
                        .Single(row => row.Element("name")!.Value == grant.Name).Element("id")!.Value, grant.SourceId);
                Assert.AreEqual(option.MetavariantName is null ? new CharacterCreationMetatypeBaseBonuses(1, 1, 100) : null, option.BaseBonuses);
                Assert.IsFalse(option.HalvesNormalAttributePoints);
            }
        }
        Assert.AreEqual(2, authority.Options.SelectMany(row => row.HeritageOptions)
            .Count(option => option.IsEnabled && option.MetatypeName == "Troll" && option.MetavariantName is null));
        foreach (var rank in authority.Options.Where(row => row.CategoryId == CharacterCreationPriorityCategoryIds.Heritage))
        {
            var dwarf = rank.HeritageOptions.Where(option => option.MetatypeName == "Dwarf").ToArray();
            if (rank.Rank is "D" or "E")
            {
                Assert.AreEqual(0, dwarf.Length);
                Assert.IsFalse(rank.HeritageOptions.Any(row => row.MetatypeName == "Troll"));
                continue;
            }
            int points = rank.Rank switch { "A" => 7, "B" => 4, _ => 1 };
            foreach (var (name, karma) in new (string? Name, int Karma)[] { (null, 0), ("Menehune", 2), ("Hanuman", 5) })
            {
                var choice = dwarf.Single(row => row.MetavariantName == name);
                Assert.IsTrue(choice.IsEnabled && choice.Blockers.Count == 0, $"{method}/{rank.Rank}/Dwarf/{name}");
                Assert.AreEqual(points, choice.SpecialAttributePoints);
                Assert.AreEqual(karma, choice.KarmaCost);
                Assert.IsTrue(choice.RacialQualitySources is { Count: > 0 });
            }
        }
        var oniC = authority.Options.Single(row => row.CategoryId == CharacterCreationPriorityCategoryIds.Heritage && row.Rank == "C")
            .HeritageOptions.Single(option => option.MetatypeName == "Ork" && option.MetavariantName == "Oni");
        Assert.IsFalse(oniC.IsEnabled);
        CollectionAssert.Contains(oniC.Blockers.ToArray(), CharacterCreationPrerequisiteBlockers.HeritageSelectionUnsupported);
        Assert.AreEqual(-4, oniC.KarmaCost);
        string parentAnchor = $"metatypes.xml#metatype:{ork.Element("id")!.Value}";
        CollectionAssert.Contains(oniC.SourceAnchorIds.ToArray(), parentAnchor);
        CollectionAssert.Contains(oniC.SourceAnchorIds.ToArray(), $"{parentAnchor}/metavariant:{oni.Element("id")!.Value}");
        CollectionAssert.Contains(oniC.SourceAnchorIds.ToArray(), $"{parentAnchor}/walk");

        // Rank costs and points come from the selected priority child, not from
        // the variant's Karma-method price or an inventory of stock grants.
        var changedChoice = priorities.Root!.Element("priorities")!.Elements("priority")
            .Single(row => row.Element("category")!.Value == "Heritage" && row.Element("value")!.Value == "C"
                && row.Element("prioritytable") is null).Element("metatypes")!.Elements("metatype")
            .Single(row => row.Element("name")!.Value == "Ork").Element("metavariants")!.Elements("metavariant")
            .Single(row => row.Element("name")!.Value == "Oni");
        changedChoice.Element("karma")!.Value = "-7";
        changedChoice.Element("value")!.Value = "2";
        var changed = ProjectRacialData(method, priorities, metatypes, qualities);
        var changedOni = changed.Options.Single(row => row.CategoryId == CharacterCreationPriorityCategoryIds.Heritage && row.Rank == "C")
            .HeritageOptions.Single(option => option.MetatypeName == "Ork" && option.MetavariantName == "Oni");
        Assert.IsFalse(changedOni.IsEnabled);
        Assert.AreEqual(-7, changedOni.KarmaCost);
        Assert.AreEqual(2, changedOni.SpecialAttributePoints);
        Assert.AreNotEqual(oniC.PriorityChildNodeDigest, changedOni.PriorityChildNodeDigest);
        Assert.AreNotEqual(authority.AuthorityDigest, changed.AuthorityDigest);
        Assert.AreEqual(changed.AuthorityDigest, CharacterCreationPrerequisiteAuthorityDigest.Compute(changed));
    }

    [TestMethod]
    [DataRow("Human", "Nartaki")]
    [DataRow("Elf", "Dryad")]
    [DataRow("Ork", "Oni")]
    [DataRow("Ork", "Satyr")]
    [DataRow("Dwarf", "Menehune")]
    [DataRow("Troll", "Cyclops")]
    public void Priority_variant_projection_reuses_child_effects_and_movement_fallback(string parentName, string variantName)
    {
        var document = LoadRacialData("metatypes.xml");
        var parent = FindRacialRow(document, parentName);
        var child = parent.Element("metavariants")!.Elements("metavariant").Single(row => row.Element("name")!.Value == variantName);
        string parentId = parent.Element("id")!.Value, childId = child.Element("id")!.Value;
        Assert.IsTrue(CharacterCreationMetatypeCatalogProjector.TryProjectPriorityVariant(parent, childId, ["SR5", "RF"], out var option));
        Assert.AreEqual(new CharacterCreationMetatypeSelectionIdentity(parentId, childId), option.MetatypeIdentity);
        Assert.AreEqual(parentName, option.ParentMetatypeLabel);
        Assert.AreEqual(variantName, option.Label);
        Assert.AreEqual(int.Parse(child.Element("karma")!.Value), option.BaseKarma);
        AssertRacialAttributes(child, option.Attributes);
        Assert.AreEqual(int.Parse(child.Element("inimin")!.Value), option.Initiative.Minimum);
        Assert.AreEqual(int.Parse(child.Element("inimax")!.Value), option.Initiative.Maximum);
        Assert.AreEqual(int.Parse(child.Element("iniaug")!.Value), option.Initiative.AugmentedMaximum);
        foreach (var (field, rate) in new[] { ("walk", option.Movement.Walk), ("run", option.Movement.Run), ("sprint", option.Movement.Sprint) })
        {
            var values = (child.Element(field) ?? parent.Element(field))!.Value.Split('/');
            Assert.AreEqual(decimal.Parse(values[0]), rate.Ground);
            Assert.AreEqual(decimal.Parse(values[1]), rate.Swim);
            Assert.AreEqual(decimal.Parse(values[2]), rate.Fly);
        }
        if (parentName == "Troll") Assert.AreEqual(new CharacterCreationMetatypeBaseBonuses(0, 1, 100), option.BaseBonuses);
        else Assert.IsNull(option.BaseBonuses, "Absent/empty child bonuses must not inherit parent effects.");
        string anchor = $"metatypes.xml#metatype:{parentId}/metavariant:{childId}";
        Assert.IsTrue(option.GrantedQualities.All(quality => quality.SourceAnchorIds.All(value => value.StartsWith(anchor + "/", StringComparison.Ordinal))));
        var context = CharacterCreationMetatypeSourceContextAuthority.Unavailable with
        {
            IsAuthoritative = true, Blockers = [], EnabledSourcebooks = ["SR5", "RF"],
            MetatypeKarmaMultiplier = 1, MinimumInitiativeDiceFallback = 1
        };
        var catalog = CharacterCreationMetatypeCatalogProjector.Project(document, context, includeKarmaBaseBonuses: true);
        var lifeModules = CharacterCreationMetatypeCatalogProjector.ProjectLifeModuleVariants(document, catalog, null)
            .MetavariantOptions!.Single(variant => variant.OptionId == childId);
        Assert.IsTrue(lifeModules.IsEnabled, string.Join(",", lifeModules.Blockers));
        Assert.AreEqual(option.BaseBonuses, lifeModules.BaseBonuses);
        Assert.AreEqual(option.Movement, lifeModules.Movement);
        CollectionAssert.AreEqual(option.SourceAnchorIds.ToArray(), lifeModules.SourceAnchorIds.ToArray());
    }

    [TestMethod]
    [DataRow("missing-quality")]
    [DataRow("duplicate-quality")]
    [DataRow("polarity")]
    [DataRow("quality-book")]
    [DataRow("quality-effect")]
    [DataRow("parent-book")]
    [DataRow("child-book")]
    [DataRow("parent-id")]
    [DataRow("duplicate-parent-id")]
    [DataRow("duplicate-child-id")]
    [DataRow("duplicate-child-name")]
    [DataRow("duplicate-container")]
    [DataRow("child-effect")]
    [DataRow("child-selector")]
    [DataRow("child-range")]
    [DataRow("child-movement")]
    public void Priority_variant_admission_rejects_incomplete_ambiguous_or_unsupported_sources(string change)
    {
        var document = LoadRacialData("metatypes.xml");
        var qualities = LoadRacialData("qualities.xml");
        var parent = FindRacialRow(document, "Ork");
        var child = parent.Element("metavariants")!.Elements("metavariant").Single(row => row.Element("name")!.Value == "Oni");
        var quality = qualities.Root!.Element("qualities")!.Elements("quality")
            .Single(row => row.Element("name")!.Value == "Striking Skin Pigmentation");
        switch (change)
        {
            case "missing-quality": quality.Remove(); break;
            case "duplicate-quality": quality.AddAfterSelf(new XElement(quality)); break;
            case "polarity": quality.Element("category")!.Value = "Positive"; break;
            case "quality-book": quality.Element("source")!.Value = "disabled-book"; break;
            case "quality-effect": quality.Element("bonus")!.Add(new XElement("unknown-effect")); break;
            case "parent-book": parent.Element("source")!.Value = "disabled-book"; break;
            case "child-book": child.Element("source")!.Value = "disabled-book"; break;
            case "parent-id": parent.Element("id")!.Value = "11111111-2222-3333-4444-555555555555"; break;
            case "duplicate-parent-id": FindRacialRow(document, "Human").Element("id")!.Value = parent.Element("id")!.Value; break;
            case "duplicate-child-id":
                var duplicateId = new XElement(child);
                duplicateId.Element("name")!.Value = "Ambiguous Oni";
                child.AddAfterSelf(duplicateId);
                break;
            case "duplicate-child-name":
                var duplicateName = new XElement(child);
                duplicateName.Element("id")!.Value = "11111111-2222-3333-4444-555555555555";
                child.AddAfterSelf(duplicateName);
                break;
            case "duplicate-container": parent.Add(new XElement(parent.Element("metavariants")!)); break;
            case "child-effect": child.Element("bonus")!.Add(new XElement("unknown-effect")); break;
            case "child-selector": child.Element("qualities")!.Descendants("quality").First().SetAttributeValue("select", "unresolved"); break;
            case "child-range": child.Element("bodmax")!.Value = "0"; break;
            case "child-movement": child.Add(new XElement("walk", "invalid")); break;
        }
        var authority = ProjectRacialData(CharacterCreationBuildMethods.Priority, LoadRacialData("priorities.xml"), document, qualities);
        var choices = authority.Options.SelectMany(row => row.HeritageOptions).Where(option => option.MetavariantName == "Oni").ToArray();
        Assert.IsTrue(choices.Length > 0);
        Assert.IsTrue(choices.All(option => !option.IsEnabled && option.RacialQualitySources is null), change);
        Assert.AreEqual(authority.AuthorityDigest, CharacterCreationPrerequisiteAuthorityDigest.Compute(authority));
    }

    [TestMethod]
    public void Priority_heritage_keeps_unsupported_grants_and_incomplete_troll_bonuses_disabled()
    {
        var document = LoadRacialData("metatypes.xml");
        var troll = FindRacialRow(document, "Troll");
        foreach (var effect in troll.Element("bonus")!.Elements())
        {
            var changed = new XElement(troll);
            changed.Element("bonus")!.Element(effect.Name)!.Remove();
            Assert.IsFalse(CharacterCreationMetatypeCatalogProjector.TryProjectPriorityRacialOption(changed, ["SR5"], out _), effect.Name.ToString());
        }
        var oni = FindRacialRow(document, "Ork").Element("metavariants")!.Elements("metavariant")
            .Single(row => row.Element("name")!.Value == "Oni");
        Assert.IsFalse(CharacterCreationMetatypeCatalogProjector.TryProjectPriorityVariant(troll, oni.Element("id")!.Value, ["SR5", "RF"], out _));
        var authority = ProjectRacialData(CharacterCreationBuildMethods.Priority, LoadRacialData("priorities.xml"), document, LoadRacialData("qualities.xml"));
        foreach (string name in new[] { "Nocturna", "Gnome" })
        {
            var choices = authority.Options.SelectMany(row => row.HeritageOptions).Where(option => option.MetavariantName == name).ToArray();
            Assert.IsTrue(choices.Length > 0, name);
            Assert.IsTrue(choices.All(option => !option.IsEnabled && option.RacialQualitySources is null), name);
        }
    }

    private static XDocument LoadRacialData(string name) => XDocument.Load(Path.Combine(FindCoreRoot(), "Chummer", "data", name));

    private static XElement FindRacialRow(XDocument document, string name) => document.Root!.Element("metatypes")!
        .Elements("metatype").Single(row => row.Element("name")!.Value == name);

    private static void AssertRacialAttributes(XElement row, IReadOnlyList<CharacterCreationMetatypeAttributeProjection> attributes)
    {
        Assert.AreEqual(13, attributes.Count);
        foreach (var attribute in attributes)
        {
            string prefix = attribute.AttributeId.ToLowerInvariant();
            Assert.AreEqual(int.Parse(row.Element(prefix + "min")!.Value), attribute.Minimum);
            Assert.AreEqual(int.Parse(row.Element(prefix + "max")!.Value), attribute.Maximum);
            Assert.AreEqual(int.Parse(row.Element(prefix + "aug")!.Value), attribute.AugmentedMaximum);
        }
    }

    [TestMethod]
    [DataRow("explicit-first", 450000)]
    [DataRow("explicit-last", 450000)]
    [DataRow("only-default", 400000)]
    [DataRow("ambiguous-table", 0)]
    [DataRow("ambiguous-default", 0)]
    [DataRow("empty-table", 0)]
    public void Priority_resource_rows_require_a_unique_matching_table_or_default(string scenario, int expected)
    {
        var priorities = LoadRacialData("priorities.xml");
        var selected = priorities.Root!.Element("priorities")!.Elements("priority").Single(row =>
            row.Element("category")?.Value == "Resources" && row.Element("value")?.Value == "A"
            && row.Element("prioritytable")?.Value == "Standard");
        var fallback = new XElement(selected);
        fallback.Element("prioritytable")!.Remove();
        fallback.Element("resources")!.Value = "400000";
        fallback.Element("id")!.Value = "91aaeb1f-c0fb-45e2-b71f-040c85942937";
        selected.AddAfterSelf(fallback);
        switch (scenario)
        {
            case "explicit-first": break;
            case "explicit-last":
                fallback.Remove();
                selected.AddBeforeSelf(fallback);
                break;
            case "only-default": selected.Remove(); break;
            case "ambiguous-table": selected.AddAfterSelf(new XElement(selected)); break;
            case "ambiguous-default":
                selected.Remove();
                fallback.AddAfterSelf(new XElement(fallback));
                break;
            case "empty-table":
                selected.Remove();
                fallback.Add(new XElement("prioritytable", ""));
                break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }

        var authority = ProjectRacialData(CharacterCreationBuildMethods.Priority, priorities,
            LoadRacialData("metatypes.xml"), LoadRacialData("qualities.xml"));
        if (expected == 0)
        {
            Assert.IsFalse(authority.IsAuthoritative);
            Assert.IsTrue(authority.Blockers.Contains(CharacterCreationPrerequisiteBlockers.PriorityRowsInvalid));
            return;
        }

        Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));
        var option = authority.Options.Single(row =>
            row.CategoryId == CharacterCreationPriorityCategoryIds.Resources && row.Rank == "A");
        Assert.AreEqual((decimal?)expected, option.BaseResourceNuyen);
        Assert.AreEqual(CharacterCreationPrerequisiteAuthorityDigest.Compute(authority), authority.AuthorityDigest);
    }

    private static CharacterCreationPrerequisiteAuthority ProjectRacialData(string method, XDocument priorities,
        XDocument metatypes, XDocument qualities)
    {
        var skills = LoadRacialData("skills.xml");
        string Digest(XDocument document) => CharacterCreationMagicResonanceDigest.ComputeUtf8(document.ToString(SaveOptions.DisableFormatting));
        string profileDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8("racial projection profile");
        string[] books = ["SR5", "RF"];
        var context = new CharacterCreationPrerequisiteProjectionContext(
            "racial-test", method, 25, ["A", "B", "C", "D", "E"], "Standard", method == CharacterCreationBuildMethods.SumToTen ? 10 : null,
            profileDigest, Digest(priorities), Digest(priorities), profileDigest, profileDigest,
            Digest(metatypes), Digest(metatypes), Digest(skills), Digest(skills), books, 1, 5, false, false, [], [],
            CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4);
        return CharacterCreationPrerequisiteAuthorityProjector.Project(priorities, metatypes, skills, context,
            authority => CharacterCreationPriorityRacialAuthority.BindOptions(authority, metatypes,
                qualities.Root!.Element("qualities")!.Elements("quality").ToArray(), Digest(qualities), books, context.SourceExecutionSchema));
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Priority_racial_extension_preserves_existing_human_drafts(string method)
    {
        ICharacterSourceDataResolver currentResolver = null!;
        using var context = ReadyContext.Create(true, buildMethod: method, wrapResolver: inner =>
        {
            currentResolver = inner;
            return new LegacyResolver(inner);
        });
        var original = context.Store.Get(context.WorkspaceId).Value!;
        var store = new FileWorkspaceStore(context.Directory);
        var finalizer = ReadyContext.BuildFinalizer(store, context.Queries, currentResolver);
        var state = finalizer.Load(new(context.WorkspaceId)).Value!;
        Assert.IsTrue(state.CanReview, string.Join(",", state.Blockers));
        var reloaded = store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(original.Document.Content, reloaded.Document.Content);
        Assert.AreEqual(original.Document.AuxiliaryStateDigest, reloaded.Document.AuxiliaryStateDigest);
        Assert.AreEqual(original.ContentRevision, reloaded.ContentRevision);
        var sourceContext = currentResolver.TryCreateContext(original.Document.Content)!;
        Assert.IsTrue(sourceContext.TryResolveCreationPrerequisiteAuthority(out var authority));
        var originalDigest = original.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!.AuthorityDigest;
        foreach (var changed in new[]
        {
            authority with { RawMetatypesXmlDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8("different metatypes") },
            authority with { RawProfileInputsDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8("different profile") },
            authority with { CreationKarmaTotal = authority.CreationKarmaTotal + 1 }
        })
        {
            var rehashed = changed with { AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(changed) };
            Assert.IsFalse(CharacterCreationPriorityAuthorityCompatibility.MatchesLegacyHumanCatalog(originalDigest, rehashed));
        }
        Assert.IsTrue(sourceContext.TryResolveCreationDefaultStartingNuyen(out var cash));
        var review = finalizer.Review(new(state.Binding)
            { StartingCash = new(cash!.AuthorityDigest, cash.Dice) }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        var command = new CharacterCreationFinalizationConfirmRequest(state.Binding, review.PreviewDigest,
            review.Plan!.PlanDigest, "historical-human-finalize", true) { StartingCash = review.Plan.StartingCash };
        var applied = finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, applied.Outcome, string.Join(",", applied.Blockers));
        var coldStore = new FileWorkspaceStore(context.Directory);
        var coldFinalizer = ReadyContext.BuildFinalizer(coldStore, context.Queries, currentResolver);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, coldFinalizer.Confirm(command).Outcome);
        Assert.AreEqual("Human", XElement.Parse(coldStore.Get(context.WorkspaceId).Value!.Document.Content).Element("metatype")!.Value);
    }

    [TestMethod]
    public void Priority_racial_cached_sources_fail_closed_after_quality_change_and_restore()
    {
        using var context = ReadyContext.Create(true, metatypeName: "Elf", amendSettings: _ => { });
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var sourceContext = context.Resolver.TryCreateContext(before.Document.Content)!;
        Assert.IsTrue(sourceContext.TryResolveCreationPrerequisiteAuthority(out var authority));
        Assert.IsTrue(authority.IsAuthoritative);
        string path = Path.Combine(context.Directory, "source", "data", "qualities.xml");
        string bytes = File.ReadAllText(path);
        var xml = XDocument.Parse(bytes);
        var lowLight = xml.Root!.Element("qualities")!.Elements("quality")
            .Single(item => item.Element("name")!.Value == "Low-Light Vision");
        lowLight.Element("bonus")!.Add(new XElement("unknown-effect"));
        File.WriteAllText(path, xml.ToString());
        Assert.IsFalse(sourceContext.TryResolveCreationPrerequisiteAuthority(out var changed) && changed.IsAuthoritative);
        File.WriteAllText(path, bytes);
        Assert.IsFalse(sourceContext.TryResolveCreationPrerequisiteAuthority(out var restored) && restored.IsAuthoritative,
            "A previously drifted source context must not revive after ABA restoration.");
        var freshResolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(
            Path.Combine(context.Directory, "source"), Path.Combine(context.Directory, "source"), null));
        var freshContext = freshResolver.TryCreateContext(before.Document.Content)!;
        Assert.IsTrue(freshContext.TryResolveCreationPrerequisiteAuthority(out var fresh));
        Assert.IsTrue(fresh.IsAuthoritative, string.Join(",", fresh.Blockers));
        Assert.AreEqual(authority.AuthorityDigest, fresh.AuthorityDigest);
        Assert.AreEqual(before.Document.AuxiliaryStateDigest, context.Store.Get(context.WorkspaceId).Value!.Document.AuxiliaryStateDigest);
    }

    [TestMethod]
    public void Priority_racial_sources_are_detached_and_rehashed_forgery_is_rejected()
    {
        using var context = ReadyContext.Create(true, metatypeName: "Elf");
        var workspace = context.Store.Get(context.WorkspaceId).Value!;
        var sourceContext = context.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(sourceContext.TryResolveCreationPrerequisiteAuthority(out var first));
        var firstElf = first.Options.SelectMany(item => item.HeritageOptions)
            .First(item => item.IsEnabled && item.MetatypeName == "Elf");
        var source = firstElf.RacialQualitySources!.Single();
        ((IList<string>)source.SourceAnchorIds)[0] = "caller mutation";
        Assert.IsTrue(sourceContext.TryResolveCreationPrerequisiteAuthority(out var fresh));
        Assert.AreEqual(fresh.AuthorityDigest, CharacterCreationPrerequisiteAuthorityDigest.Compute(fresh));
        var actual = fresh.Options.SelectMany(item => item.HeritageOptions)
            .First(item => item.IsEnabled && item.MetatypeName == "Elf").RacialQualitySources!.Single();
        Assert.AreNotEqual("caller mutation", actual.SourceAnchorIds[0]);
        var draft = workspace.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!;
        var forgedSource = actual with { EffectiveSourceDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8("forged input") };
        forgedSource = forgedSource with { SourceNodeDigest = CharacterCreationTalentQualitySourceRules.ComputeSourceNodeDigest(
            forgedSource.EffectiveSourceDigest, forgedSource.SourceId, forgedSource.CanonicalSourceXml) };
        Assert.IsTrue(CharacterCreationTalentQualitySourceRules.IsValidSource(forgedSource));
        var forged = draft with { HeritageSelection = draft.HeritageSelection! with { RacialQualitySources = [forgedSource] } };
        forged = forged with { DraftDigest = CharacterCreationPrerequisiteDraftIntegrity.ComputeDigest(forged) };
        Assert.IsFalse(CharacterCreationPrerequisiteDraftIntegrity.IsValidPending(forged, workspace.Id,
            workspace.ContentRevision, draft.BaseRawCharacterXmlDigest, fresh));
        Assert.IsTrue(CharacterCreationPrerequisiteDraftIntegrity.IsValidPending(draft, workspace.Id,
            workspace.ContentRevision, draft.BaseRawCharacterXmlDigest, fresh));
        Assert.AreEqual(workspace.Document.AuxiliaryStateDigest, context.Store.Get(context.WorkspaceId).Value!.Document.AuxiliaryStateDigest);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("duplicate")]
    [DataRow("polarity")]
    [DataRow("disabled-book")]
    [DataRow("unsupported-bonus")]
    [DataRow("duplicate-field")]
    [DataRow("metatype-bonus")]
    public void Priority_racial_authority_rejects_incomplete_sources(string change)
    {
        using var context = ReadyContext.CreateUnprepared(CharacterCreationBuildMethods.Priority);
        var workspace = context.Store.Get(context.WorkspaceId).Value!;
        var sourceContext = context.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(sourceContext.TryResolveCreationPrerequisiteAuthority(out var current));
        var baseline = HumanOnlyLegacyAuthority(current);
        var quality = XElement.Parse(current.Options.SelectMany(item => item.HeritageOptions)
            .First(item => item.IsEnabled && item.MetatypeName == "Elf").RacialQualitySources!.Single().CanonicalSourceXml);
        var document = XDocument.Load(Path.Combine(FindCoreRoot(), "Chummer", "data", "metatypes.xml"));
        var elf = document.Root!.Element("metatypes")!.Elements("metatype").Single(row => row.Element("name")!.Value == "Elf");
        XElement[] definitions = [quality];
        string[] books = ["SR5"];
        switch (change)
        {
            case "missing": definitions = []; break;
            case "duplicate": definitions = [quality, new XElement(quality)]; break;
            case "polarity": quality.Element("category")!.Value = "Negative"; break;
            case "disabled-book": books = []; break;
            case "unsupported-bonus": quality.Element("bonus")!.Add(new XElement("unknown-effect")); break;
            case "duplicate-field": quality.Add(new XElement("karma", "0")); break;
            case "metatype-bonus": elf.Element("bonus")!.Add(new XElement("reach", 1)); break;
        }
        var result = CharacterCreationPriorityRacialAuthority.Bind(baseline, document, definitions,
            CharacterCreationMagicResonanceDigest.ComputeUtf8("test source graph"), books);
        Assert.IsTrue(result.Options.SelectMany(row => row.HeritageOptions)
            .Where(item => item.MetatypeName == "Elf" && item.MetavariantSourceId is null)
            .All(item => !item.IsEnabled && item.RacialQualitySources is null));
        Assert.AreEqual(result.AuthorityDigest, CharacterCreationPrerequisiteAuthorityDigest.Compute(result));
    }

    [TestMethod]
    public void Priority_racial_dwarf_requires_exact_nonnull_lifestyle_surcharge()
    {
        // Gen3 C4: admitted standard Dwarf rows must carry the claimed exact
        // 20% lifestyle surcharge as a NON-null projection. An empty bonus
        // element must fail closed (no null-vacuous admission), while
        // Human/Elf/Ork keep their legitimate null projections.
        var document = XDocument.Load(Path.Combine(FindCoreRoot(), "Chummer", "data", "metatypes.xml"));
        var root = document.Root!.Element("metatypes")!;
        var dwarf = root.Elements("metatype")
            .Single(row => row.Element("name")!.Value == "Dwarf");
        Assert.IsTrue(CharacterCreationMetatypeCatalogProjector.TryProjectPriorityRacialOption(
            dwarf, ["SR5"], out var dwarfOption));
        Assert.IsTrue(dwarfOption.IsEnabled, string.Join(",", dwarfOption.Blockers));
        Assert.AreEqual(0, dwarfOption.Blockers.Count);
        var bonuses = dwarfOption.BaseBonuses;
        Assert.IsNotNull(bonuses);
        Assert.AreEqual(20, bonuses.LifestyleCostPercent);
        Assert.AreEqual(0, bonuses.Armor);
        Assert.AreEqual(0, bonuses.Reach);

        var emptied = new XElement(dwarf);
        emptied.Element("bonus")!.ReplaceWith(new XElement("bonus"));
        Assert.IsFalse(CharacterCreationMetatypeCatalogProjector.TryProjectPriorityRacialOption(
            emptied, ["SR5"], out var emptiedOption));
        if (emptiedOption is not null)
        {
            Assert.IsFalse(emptiedOption.IsEnabled);
            Assert.IsNull(emptiedOption.BaseBonuses);
            Assert.IsTrue(emptiedOption.Blockers.Contains(
                CharacterCreationMetatypeCatalogBlockers.SpecialSemanticsUnsupported),
                string.Join(",", emptiedOption.Blockers));
        }

        // Task10011 restores published Priority admission while retaining the
        // phone's broader parser. Unsupported or malformed source effects must
        // still be refused before an authority can carry BaseBonuses.
        foreach (string invalidBonus in new[]
        {
            "<bonus><lifestylecost>-20</lifestylecost></bonus>",
            "<bonus><lifestylecost>21</lifestylecost></bonus>",
            "<bonus><lifestylecost>20</lifestylecost><armor group='0'>1</armor></bonus>",
            "<bonus><lifestylecost>20</lifestylecost><reach>1</reach></bonus>",
            "<bonus><lifestylecost>20</lifestylecost><unknown>1</unknown></bonus>",
            "<bonus><lifestylecost>20</lifestylecost><lifestylecost>20</lifestylecost></bonus>",
            "<bonus><lifestylecost>20</lifestylecost><conditionmonitor><overflow>1</overflow></conditionmonitor></bonus>"
        })
        {
            var changed = new XElement(dwarf);
            changed.Element("bonus")!.ReplaceWith(XElement.Parse(invalidBonus));
            Assert.IsFalse(CharacterCreationMetatypeCatalogProjector.TryProjectPriorityRacialOption(
                changed, ["SR5"], out _), invalidBonus);
        }
        Assert.IsFalse(CharacterCreationMetatypeCatalogProjector.IsDwarfLifestyleSurcharge(
            new(0, 0, 20) { ConditionOverflow5497 = 1 }));

        foreach (string name in new[] { "Elf", "Ork" })
        {
            var row = root.Elements("metatype")
                .Single(candidate => candidate.Element("name")!.Value == name);
            Assert.IsTrue(CharacterCreationMetatypeCatalogProjector.TryProjectPriorityRacialOption(
                row, ["SR5"], out var option), name);
            Assert.IsTrue(option.IsEnabled, name);
            Assert.IsNull(option.BaseBonuses, name);
        }
    }

    [TestMethod]
    [DataRow("Dwarf", false)]
    [DataRow("Dwarf", true)]
    [DataRow("Troll", false)]
    [DataRow("Troll", true)]
    public void Current_racial_catalog_requires_present_nonempty_dwarf_and_troll_bonuses(string name, bool remove)
    {
        var document = XDocument.Load(Path.Combine(FindCoreRoot(), "Chummer", "data", "metatypes.xml"));
        var row = document.Root!.Element("metatypes")!.Elements("metatype")
            .Single(candidate => candidate.Element("name")!.Value == name);
        Assert.IsTrue(CharacterCreationMetatypeCatalogProjector.TryProjectCurrentOption(
            row, 1, 1, ["SR5"], out var original));
        Assert.IsTrue(original.IsEnabled, string.Join(",", original.Blockers));
        Assert.IsNotNull(original.BaseBonuses);
        if (remove) row.Element("bonus")!.Remove();
        else row.Element("bonus")!.ReplaceWith(new XElement("bonus"));
        Assert.IsTrue(CharacterCreationMetatypeCatalogProjector.TryProjectCurrentOption(
            row, 1, 1, ["SR5"], out var changed));
        Assert.IsFalse(changed.IsEnabled);
        Assert.IsNull(changed.BaseBonuses);
        CollectionAssert.Contains(changed.Blockers.ToArray(),
            CharacterCreationMetatypeCatalogBlockers.SpecialSemanticsUnsupported);
        if (name == "Dwarf")
            Assert.IsFalse(CharacterCreationMetatypeCatalogProjector.TryProjectPriorityRacialOption(row, ["SR5"], out _));
    }

    [TestMethod]
    [DataRow("Human")]
    [DataRow("Elf")]
    [DataRow("Ork")]
    public void Current_racial_catalog_retains_empty_bonus_and_admitted_condition_effects(string name)
    {
        var document = XDocument.Load(Path.Combine(FindCoreRoot(), "Chummer", "data", "metatypes.xml"));
        var row = document.Root!.Element("metatypes")!.Elements("metatype")
            .Single(candidate => candidate.Element("name")!.Value == name);
        Assert.IsTrue(CharacterCreationMetatypeCatalogProjector.TryProjectCurrentOption(
            row, 1, 1, ["SR5"], out var original));
        Assert.IsTrue(original.IsEnabled);
        Assert.IsNull(original.BaseBonuses);
        row.Element("bonus")!.ReplaceWith(XElement.Parse("<bonus><conditionmonitor><overflow>1</overflow></conditionmonitor></bonus>"));
        Assert.IsTrue(CharacterCreationMetatypeCatalogProjector.TryProjectCurrentOption(
            row, 1, 1, ["SR5"], out var admitted, careerCondition5497: true));
        Assert.IsTrue(admitted.IsEnabled, string.Join(",", admitted.Blockers));
        Assert.AreEqual(1, admitted.BaseBonuses!.ConditionOverflow5497);
        Assert.IsTrue(CharacterCreationMetatypeCatalogProjector.TryProjectCurrentOption(
            row, 1, 1, ["SR5"], out var unsupported));
        Assert.IsFalse(unsupported.IsEnabled);
    }

    [TestMethod]
    public void Current_racial_catalog_retains_pixie_magic_and_critter_effects()
    {
        var document = XDocument.Load(Path.Combine(FindCoreRoot(), "Chummer", "data", "metatypes.xml"));
        var row = document.Root!.Element("metatypes")!.Elements("metatype")
            .Single(candidate => candidate.Element("name")!.Value == "Pixie");
        var context = CharacterCreationMetatypeSourceContextAuthority.Unavailable with
        {
            MetatypeKarmaMultiplier = 1, MinimumInitiativeDiceFallback = 1,
            EnabledSourcebooks = [row.Element("source")!.Value], Blockers = [], IsAuthoritative = true
        };
        Assert.IsTrue(CharacterCreationMetatypeCatalogProjector.TryProjectPixie9115(
            row, context, null, out var option));
        Assert.IsTrue(option.IsEnabled, string.Join(",", option.Blockers));
        Assert.AreEqual(true, option.BaseBonuses!.InnateMagic9115);
        Assert.AreEqual(true, option.BaseBonuses.CritterTab9115);
    }

    /// <summary>
    /// Reproduces the pre-Elf/Ork Human-only catalog (every standard racial
    /// row disabled with the unsupported blocker). Used by bind-rejection
    /// tests that exercise the upgrade path from a disabled row.
    /// </summary>
    internal static CharacterCreationPrerequisiteAuthority HumanOnlyLegacyAuthority(CharacterCreationPrerequisiteAuthority current)
    {
        current = PreVariantAuthority(current);
        var baseline = current with { Options = current.Options.Select(row => row with
        { HeritageOptions = row.HeritageOptions.Select(option => option.RacialQualitySources is null ? option
            : option with { RacialQualitySources = null, BaseBonuses = null, IsEnabled = false,
                Blockers = [CharacterCreationPrerequisiteBlockers.HeritageSelectionUnsupported] }).ToArray() }).ToArray() };
        return baseline with { AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(baseline) };
    }

    internal static CharacterCreationPrerequisiteAuthority LegacyAuthority(CharacterCreationPrerequisiteAuthority current)
    {
        current = PreVariantAuthority(current);
        // Reproduce the exact 80584eff baseline, not a relaxed validator:
        // Elf/Ork stay enabled WITH racial sources, only the newly admitted
        // standard Dwarf rows are downgraded, and no row carries BaseBonuses
        // (the field post-dates that baseline).
        var baseline = current with { Options = current.Options.Select(row => row with
        { HeritageOptions = row.HeritageOptions.Select(option =>
            !option.IsEnabled || option.MetavariantSourceId is not null
                || (option.MetatypeName != "Elf" && option.MetatypeName != "Ork"
                    && option.MetatypeName != "Dwarf")
                ? option
                : option.MetatypeName == "Dwarf"
                    ? option with { RacialQualitySources = null, BaseBonuses = null, IsEnabled = false,
                        Blockers = [CharacterCreationPrerequisiteBlockers.HeritageSelectionUnsupported] }
                    : option with { BaseBonuses = null }).ToArray() }).ToArray() };
        return baseline with { AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(baseline) };
    }

    private sealed class LegacyResolver(ICharacterSourceDataResolver inner, bool beforeVariants = false) : ICharacterSourceDataResolver
    {
        public ICharacterSourceDataContext? TryCreateContext(string characterXml)
        {
            var source = inner.TryCreateContext(characterXml);
            if (source is null) return null;
            var proxy = DispatchProxy.Create<ICharacterSourceDataContext, LegacyContext>();
            ((LegacyContext)proxy).Inner = source;
            ((LegacyContext)proxy).BeforeVariants = beforeVariants;
            return proxy;
        }
    }

    public class LegacyContext : DispatchProxy
    {
        public ICharacterSourceDataContext Inner { get; set; } = null!;
        public bool BeforeVariants { get; set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(ICharacterSourceDataContext.TryResolveCreationPrerequisiteAuthority))
            {
                bool resolved = Inner.TryResolveCreationPrerequisiteAuthority(out var authority);
                args![0] = BeforeVariants ? PreVariantAuthority(authority) : LegacyAuthority(authority);
                return resolved;
            }
            if (BeforeVariants && method.Name == nameof(ICharacterSourceDataContext.TryResolveCreationMagicResonanceAuthority))
            {
                if (!Inner.TryResolveCreationPrerequisiteAuthority(out var priorities)
                    || !Inner.TryResolveCreationMagicResonanceAuthority(out var magic)) return false;
                var earlier = magic with
                {
                    PrerequisiteAuthorityDigest = PreVariantAuthority(priorities).AuthorityDigest,
                    AuthorityDigest = string.Empty
                };
                args![0] = earlier with { AuthorityDigest = CharacterCreationMagicResonanceDigest.Compute(earlier) };
                return true;
            }
            return method.Invoke(Inner, args);
        }
    }

    private static string FindCoreRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Chummer", "data", "metatypes.xml"))) return directory.FullName;
        throw new DirectoryNotFoundException("Canonical data missing.");
    }
    [TestMethod]
    [DataRow("Human", CharacterCreationBuildMethods.Priority)]
    [DataRow("Human", CharacterCreationBuildMethods.SumToTen)]
    [DataRow("Elf", CharacterCreationBuildMethods.Priority)]
    [DataRow("Elf", CharacterCreationBuildMethods.SumToTen)]
    [DataRow("Ork", CharacterCreationBuildMethods.Priority)]
    [DataRow("Ork", CharacterCreationBuildMethods.SumToTen)]
    public void Baseline_authority_drafts_save_coldload_review_finalize(string metatype, string method)
    {
        ICharacterSourceDataResolver currentResolver = null!;
        using var context = ReadyContext.Create(true, buildMethod: method, metatypeName: metatype, wrapResolver: inner =>
        {
            currentResolver = inner;
            return new LegacyResolver(inner);
        });
        var original = context.Store.Get(context.WorkspaceId).Value!;
        var store = new FileWorkspaceStore(context.Directory);
        var finalizer = ReadyContext.BuildFinalizer(store, context.Queries, currentResolver);
        var state = finalizer.Load(new(context.WorkspaceId)).Value!;
        Assert.IsTrue(state.CanReview, string.Join(",", state.Blockers));
        var reloaded = store.Get(context.WorkspaceId).Value!;
        Assert.AreEqual(original.Document.Content, reloaded.Document.Content);
        Assert.AreEqual(original.Document.AuxiliaryStateDigest, reloaded.Document.AuxiliaryStateDigest);
        Assert.AreEqual(original.ContentRevision, reloaded.ContentRevision);
        var draft = original.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!;
        Assert.AreEqual(metatype, draft.HeritageSelection!.MetatypeName);
        var sourceContext = currentResolver.TryCreateContext(reloaded.Document.Content)!;
        Assert.IsTrue(sourceContext.TryResolveCreationPrerequisiteAuthority(out var authority));
        Assert.AreNotEqual(draft.AuthorityDigest, authority.AuthorityDigest,
            "the current authority must differ from the persisted baseline digest for this to exercise legacy compatibility");
        Assert.IsTrue(sourceContext.TryResolveCreationDefaultStartingNuyen(out var cash));
        var review = finalizer.Review(new(state.Binding)
            { StartingCash = new(cash!.AuthorityDigest, cash.Dice) }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        var command = new CharacterCreationFinalizationConfirmRequest(state.Binding, review.PreviewDigest,
            review.Plan!.PlanDigest, "historical-" + metatype.ToLowerInvariant() + "-finalize", true)
            { StartingCash = review.Plan.StartingCash };
        var applied = finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, applied.Outcome, string.Join(",", applied.Blockers));
        var coldStore = new FileWorkspaceStore(context.Directory);
        var coldFinalizer = ReadyContext.BuildFinalizer(coldStore, context.Queries, currentResolver);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, coldFinalizer.Confirm(command).Outcome);
        Assert.AreEqual(metatype, XElement.Parse(coldStore.Get(context.WorkspaceId).Value!.Document.Content).Element("metatype")!.Value);
    }

    [TestMethod]
    public void Priority_heritage_reopens_finalized_play_with_original_grant_digest()
    {
        ICharacterSourceDataResolver current = null!;
        using var context = ReadyContext.Create(true, wrapResolver: inner =>
        {
            current = inner;
            return new LegacyResolver(inner, beforeVariants: true);
        });
        var id = context.WorkspaceId;
        var state = context.Finalizer.Load(new(id)).Value!;
        var source = context.Resolver.TryCreateContext(context.Store.Get(id).Value!.Document.Content)!;
        Assert.IsTrue(source.TryResolveCreationDefaultStartingNuyen(out var cash));
        var review = context.Finalizer.Review(new(state.Binding)
            { StartingCash = new(cash!.AuthorityDigest, cash.Dice) }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        var command = new CharacterCreationFinalizationConfirmRequest(state.Binding, review.PreviewDigest,
            review.Plan!.PlanDigest, "pre-variant-play", true) { StartingCash = review.Plan.StartingCash };
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, context.Finalizer.Confirm(command).Outcome);

        var stored = new FileWorkspaceStore(context.Directory).Get(id).Value!;
        string GrantDigest(ICharacterSourceDataResolver resolver)
        {
            var reader = resolver.TryCreateContext(stored.Document.Content)!;
            var proof = CharacterCreationPriorityGrantAuthority3563.Capture(stored, reader);
            Assert.IsNotNull(proof);
            Assert.IsTrue(proof.TryResolve(XElement.Parse(stored.Document.Content), reader, out _, out _, out var digest));
            return digest;
        }
        Assert.AreEqual(GrantDigest(context.Resolver), GrantDigest(current));
    }

    [TestMethod]
    public void Legacy_eligibility_binds_to_matched_reconstruction_and_80584_oracle()
    {
        // C3 gen3: the legacy compatibility gate must bind the DRAFT'S
        // SELECTED heritage to the MATCHED historical reconstruction, and
        // the production reconstruction must be provable against an
        // independently written exact-80584 oracle.
        using var context = ReadyContext.Create(true, metatypeName: "Ork");
        var workspace = context.Store.Get(context.WorkspaceId).Value!;
        var sourceContext = context.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(sourceContext.TryResolveCreationPrerequisiteAuthority(out var authority));
        var baseline = CharacterCreationPriorityRacialTests.LegacyAuthority(authority);
        var humanOnly = CharacterCreationPriorityRacialTests.HumanOnlyLegacyAuthority(authority);
        var draft = workspace.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!;
        Assert.AreEqual("Ork", draft.HeritageSelection!.MetatypeName);

        // The pending-draft gate admits an Ork draft persisted under the
        // 80584eff baseline era (Ork was enabled there): re-stamp the draft's
        // authority digest to the baseline and recompute its draft digest.
        var orkLegacy = draft with { AuthorityDigest = baseline.AuthorityDigest };
        orkLegacy = orkLegacy with
        {
            DraftDigest = CharacterCreationPrerequisiteDraftIntegrity.ComputeDigest(orkLegacy),
        };
        Assert.IsTrue(CharacterCreationPriorityAuthorityCompatibility
            .MatchesLegacyPendingDraftAuthority(orkLegacy, authority),
            "An Ork draft from the 80584eff era must keep its legacy eligibility.");

        // Counterexample 1: a Dwarf draft (newly admitted today) wearing the
        // 80584eff baseline digest must be REFUSED - Dwarf was disabled there.
        var dwarfSelection = draft.HeritageSelection with
        {
            SelectionId = FindDisabledDwarfSelectionId(authority),
            MetatypeName = "Dwarf",
            MetatypeSourceId = FindDisabledDwarfMetatypeSourceId(authority),
        };
        var dwarfDraft = draft with
        {
            AuthorityDigest = baseline.AuthorityDigest,
            HeritageSelection = dwarfSelection,
        };
        dwarfDraft = dwarfDraft with
        {
            DraftDigest = CharacterCreationPrerequisiteDraftIntegrity.ComputeDigest(dwarfDraft),
        };
        Assert.IsFalse(CharacterCreationPriorityAuthorityCompatibility
            .MatchesLegacyPendingDraftAuthority(dwarfDraft, authority),
            "A Dwarf draft must not bind to the Dwarf-disabled 80584eff history.");

        // Counterexample 2: the same Dwarf draft wearing the Human-only
        // digest must also be refused.
        var dwarfHuman = dwarfDraft with { AuthorityDigest = humanOnly.AuthorityDigest };
        dwarfHuman = dwarfHuman with
        {
            DraftDigest = CharacterCreationPrerequisiteDraftIntegrity.ComputeDigest(dwarfHuman),
        };
        Assert.IsFalse(CharacterCreationPriorityAuthorityCompatibility
            .MatchesLegacyPendingDraftAuthority(dwarfHuman, authority),
            "A Dwarf draft must not bind to the Human-only history either.");

        // Counterexample 3: an Elf draft (enabled at 80584eff) wearing the
        // Human-only digest must be REFUSED - Elf was not admitted there.
        var elfSelection = draft.HeritageSelection with
        {
            SelectionId = FindEnabledRacialSelectionId(authority, "Elf"),
            MetatypeName = "Elf",
            MetatypeSourceId = FindEnabledRacialMetatypeSourceId(authority, "Elf"),
        };
        var elfHuman = draft with
        {
            AuthorityDigest = humanOnly.AuthorityDigest,
            HeritageSelection = elfSelection,
        };
        elfHuman = elfHuman with
        {
            DraftDigest = CharacterCreationPrerequisiteDraftIntegrity.ComputeDigest(elfHuman),
        };
        Assert.IsFalse(CharacterCreationPriorityAuthorityCompatibility
            .MatchesLegacyPendingDraftAuthority(elfHuman, authority),
            "An Elf draft must not bind to the Human-only history.");

        // Independent 80584 oracle: the production reconstruction must be
        // byte-equal to this test's own independently derived oracle.
        Assert.IsTrue(CharacterCreationPriorityAuthorityCompatibility
            .TryReconstructLegacyElfOrkEnabledBaseline(baseline.AuthorityDigest, authority, out var produced));
        Assert.IsNotNull(produced);
        string oracleDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(
            Oracle80584Baseline(authority));
        Assert.AreEqual(oracleDigest,
            CharacterCreationPrerequisiteAuthorityDigest.Compute(produced),
            "Production reconstruction must equal the independent 80584 oracle.");
        Assert.IsFalse(CharacterCreationPriorityAuthorityCompatibility
            .TryReconstructLegacyElfOrkEnabledBaseline(authority.AuthorityDigest, authority, out _),
            "The current extended authority must not reconstruct the 80584 baseline.");
    }

    /// <summary>Independent exact-80584 oracle written from the era's
    /// recorded facts (NOT by calling the production reconstructor):
    /// Elf/Ork enabled WITH racial sources, every standard Dwarf row
    /// disabled with its racial sources and base bonuses stripped (the
    /// BaseBonuses field post-dates that baseline), all other rows
    /// untouched.</summary>
    private static CharacterCreationPrerequisiteAuthority Oracle80584Baseline(
        CharacterCreationPrerequisiteAuthority current)
    {
        current = PreVariantAuthority(current);
        var options = current.Options
            .Select(row => row with
            {
                HeritageOptions = row.HeritageOptions
                    .Select(option =>
                        option.MetatypeName == "Dwarf"
                            && option.MetavariantSourceId is null
                            && option.IsEnabled
                            ? option with
                            {
                                IsEnabled = false,
                                RacialQualitySources = null,
                                BaseBonuses = null,
                                Blockers = [CharacterCreationPrerequisiteBlockers.HeritageSelectionUnsupported],
                            }
                            : option)
                    .ToArray()
            })
            .ToArray();
        var oracle = current with { Options = options };
        return oracle with { AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(oracle) };
    }

    private static string FindDisabledDwarfSelectionId(
        CharacterCreationPrerequisiteAuthority authority)
    {
        var row = authority.Options.SelectMany(item => item.HeritageOptions)
            .First(item => item.MetatypeName == "Dwarf" && item.MetavariantSourceId is null);
        return row.SelectionId;
    }

    private static string FindDisabledDwarfMetatypeSourceId(
        CharacterCreationPrerequisiteAuthority authority)
    {
        var row = authority.Options.SelectMany(item => item.HeritageOptions)
            .First(item => item.MetatypeName == "Dwarf" && item.MetavariantSourceId is null);
        return row.MetatypeSourceId;
    }

    private static string FindEnabledRacialSelectionId(
        CharacterCreationPrerequisiteAuthority authority, string metatype)
    {
        var row = authority.Options.SelectMany(item => item.HeritageOptions)
            .First(item => item.MetatypeName == metatype && item.MetavariantSourceId is null && item.IsEnabled);
        return row.SelectionId;
    }

    private static string FindEnabledRacialMetatypeSourceId(
        CharacterCreationPrerequisiteAuthority authority, string metatype)
    {
        var row = authority.Options.SelectMany(item => item.HeritageOptions)
            .First(item => item.MetatypeName == metatype && item.MetavariantSourceId is null && item.IsEnabled);
        return row.MetatypeSourceId;
    }
    [TestMethod]
    public void Compatibility_recognizers_match_only_exact_baseline_reconstructions()
    {
        using var context = ReadyContext.Create(true, metatypeName: "Ork");
        var before = context.Store.Get(context.WorkspaceId).Value!;
        var sourceContext = context.Resolver.TryCreateContext(before.Document.Content)!;
        Assert.IsTrue(sourceContext.TryResolveCreationPrerequisiteAuthority(out var authority));
        var baseline = CharacterCreationPriorityRacialTests.LegacyAuthority(authority);
        var humanOnly = CharacterCreationPriorityRacialTests.HumanOnlyLegacyAuthority(authority);

        // The 80584eff baseline (Elf/Ork enabled) matches ONLY the
        // Dwarf-only downgrade reconstruction; the Human-only
        // reconstruction (which also disables Elf/Ork) must NOT match.
        Assert.IsTrue(CharacterCreationPriorityAuthorityCompatibility
            .MatchesLegacyElfOrkEnabledBaseline(baseline.AuthorityDigest, authority));
        Assert.IsFalse(CharacterCreationPriorityAuthorityCompatibility
            .MatchesLegacyHumanCatalog(baseline.AuthorityDigest, authority));
        // The Human-only catalog matches ONLY the full downgrade.
        Assert.IsTrue(CharacterCreationPriorityAuthorityCompatibility
            .MatchesLegacyHumanCatalog(humanOnly.AuthorityDigest, authority));
        Assert.IsFalse(CharacterCreationPriorityAuthorityCompatibility
            .MatchesLegacyElfOrkEnabledBaseline(humanOnly.AuthorityDigest, authority));
        // The current extended authority matches neither reconstruction.
        Assert.IsFalse(CharacterCreationPriorityAuthorityCompatibility
            .MatchesLegacyElfOrkEnabledBaseline(authority.AuthorityDigest, authority));
        Assert.IsFalse(CharacterCreationPriorityAuthorityCompatibility
            .MatchesLegacyHumanCatalog(authority.AuthorityDigest, authority));
        // Tampered authorities fail closed.
        var tampered = authority with
        {
            RawProfileInputsDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8("different profile")
        };
        var rehashed = tampered with { AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(tampered) };
        Assert.IsFalse(CharacterCreationPriorityAuthorityCompatibility
            .MatchesLegacyElfOrkEnabledBaseline(baseline.AuthorityDigest, rehashed));
        Assert.IsFalse(CharacterCreationPriorityAuthorityCompatibility
            .MatchesLegacyHumanCatalog(baseline.AuthorityDigest, rehashed));
    }
}
