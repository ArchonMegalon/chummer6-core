using System.Text.Json;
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
public sealed class CharacterCreationDwarfPriorityTests
{
    private static IReadOnlyDictionary<string, string> RanksWithHeritageC =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [CharacterCreationPriorityCategoryIds.Heritage] = "C",
            [CharacterCreationPriorityCategoryIds.Talent] = "E",
            [CharacterCreationPriorityCategoryIds.Attributes] = "B",
            [CharacterCreationPriorityCategoryIds.Skills] = "D",
            [CharacterCreationPriorityCategoryIds.Resources] = "A"
        };

    [TestMethod]
    public void Dwarf_priority_C_is_enabled_with_one_special_point_and_zero_karma()
    {
        using var context = ReadyContext.Create(true, metatypeName: "Dwarf",
            rankAssignments: RanksWithHeritageC);
        var workspace = context.Store.Get(context.WorkspaceId).Value!;
        var sourceContext = context.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(sourceContext.TryResolveCreationPrerequisiteAuthority(out var authority));
        Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));

        var rankCandidates = authority.Options.Where(
            option => option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage
                      && option.Rank == "C").ToArray();
        Assert.AreEqual(1, rankCandidates.Length,
            string.Join(" | ", rankCandidates.Select(item => item.SourceId)));
        var rankC = rankCandidates[0];
        var dwarves = rankC.HeritageOptions.Where(option => option.MetatypeName == "Dwarf").ToArray();
        var dwarf = dwarves.Single(option => option.MetavariantName is null);
        Assert.IsNull(dwarf.MetavariantSourceId);
        Assert.IsTrue(dwarf.IsEnabled, string.Join(",", dwarf.Blockers));
        Assert.AreEqual(1, dwarf.SpecialAttributePoints);
        Assert.AreEqual(0, dwarf.KarmaCost);
        Assert.IsFalse(dwarf.HalvesNormalAttributePoints);
        Assert.IsNotNull(dwarf.BaseBonuses, "Dwarf must carry its source-bound lifestyle surcharge.");
        Assert.AreEqual(0, dwarf.BaseBonuses.Armor);
        Assert.AreEqual(0, dwarf.BaseBonuses.Reach);
        Assert.AreEqual(20, dwarf.BaseBonuses.LifestyleCostPercent);
        Assert.AreEqual(2, dwarf.RacialQualitySources!.Count);

        var variants = dwarves.Where(option => option.IsEnabled && option.MetavariantName is not null)
            .OrderBy(option => option.MetavariantName, StringComparer.Ordinal).ToArray();
        Assert.AreEqual(2, variants.Length);
        Assert.AreEqual("Hanuman", variants[0].MetavariantName);
        Assert.AreEqual("d04fedc3-5595-4b36-8f5b-4250e265d8b2", variants[0].MetavariantSourceId);
        Assert.AreEqual(5, variants[0].KarmaCost);
        Assert.AreEqual("Menehune", variants[1].MetavariantName);
        Assert.AreEqual("46e73ddf-5e6e-45ec-97ec-55ae3ca6b6ca", variants[1].MetavariantSourceId);
        Assert.AreEqual(2, variants[1].KarmaCost);
        foreach (var variant in variants)
        {
            Assert.AreEqual(dwarf.MetatypeSourceId, variant.MetatypeSourceId);
            Assert.AreEqual(1, variant.SpecialAttributePoints);
        }
    }

    [TestMethod]
    public void Dwarf_is_unavailable_at_priority_D_and_E()
    {
        using var context = ReadyContext.Create(true, metatypeName: "Human");
        var workspace = context.Store.Get(context.WorkspaceId).Value!;
        var sourceContext = context.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(sourceContext.TryResolveCreationPrerequisiteAuthority(out var authority));
        foreach (string rank in new[] { "D", "E" })
        {
            var rankRow = authority.Options.Single(
                option => option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage
                          && option.Rank == rank);
            Assert.IsTrue(rankRow.HeritageOptions.All(
                    option => option.MetatypeName != "Dwarf" || !option.IsEnabled),
                $"Dwarf must not be enabled at priority {rank}.");
        }
    }

    [TestMethod]
    public void Human_elf_ork_options_carry_no_base_bonuses_so_digests_stay_stable()
    {
        using var context = ReadyContext.Create(true, metatypeName: "Human");
        var workspace = context.Store.Get(context.WorkspaceId).Value!;
        var sourceContext = context.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(sourceContext.TryResolveCreationPrerequisiteAuthority(out var authority));
        var heritageOptions = authority.Options
            .Where(option => option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage)
            .SelectMany(option => option.HeritageOptions);
        foreach (var option in heritageOptions.Where(item =>
                     item.MetatypeName is "Human" or "Elf" or "Ork"))
        {
            Assert.IsNull(option.BaseBonuses,
                $"{option.MetatypeName} must not gain a base-bonus projection.");
        }
    }

    private static void AssertDwarfFinalization(string method)
    {
        using var context = ReadyContext.Create(true, buildMethod: method, metatypeName: "Dwarf",
            rankAssignments: RanksWithHeritageC);
        var store = context.Store;
        var finalizer = ReadyContext.BuildFinalizer(store, context.Queries, context.Resolver);
        var state = finalizer.Load(new(context.WorkspaceId)).Value!;
        Assert.IsTrue(state.CanReview, string.Join(",", state.Blockers));
        var workspace = store.Get(context.WorkspaceId).Value!;
        var sourceContext = context.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(sourceContext.TryResolveCreationDefaultStartingNuyen(out var cash));
        var review = finalizer.Review(new(state.Binding)
            { StartingCash = new(cash!.AuthorityDigest, cash.Dice) }).Value!;
        Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
        var command = new CharacterCreationFinalizationConfirmRequest(state.Binding, review.PreviewDigest,
            review.Plan!.PlanDigest, "dwarf-priority-finalize", true) { StartingCash = review.Plan.StartingCash };
        var applied = finalizer.Confirm(command);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, applied.Outcome,
            string.Join(",", applied.Blockers));

        string finalXml = store.Get(context.WorkspaceId).Value!.Document.Content;
        var root = XElement.Parse(finalXml);
        Assert.AreEqual("Dwarf", root.Element("metatype")!.Value);

        // 20% lifestyle surcharge materialized through the Karma metatype-bonus grammar.
        var improvements = root.Element("improvements");
        Assert.IsNotNull(improvements, "Finalized document must carry an improvements container.");
        var lifestyle = improvements.Elements("improvement").Single(
            item => item.Element("improvementttype")!.Value == "LifestyleCost");
        Assert.AreEqual("20", lifestyle.Element("val")!.Value);
        Assert.AreEqual("Metatype", lifestyle.Element("improvementsource")!.Value);
        Assert.IsTrue(review.OrderedDeltas.Any(item =>
            item.DeltaId == "priority-metatype-bonus:LifestyleCost"));

        // Admitted heritage movement persists source-bound exactly once
        // (fix 3: the ordinary finalizer writes heritage.Movement via the
        // shared CharacterCreationHeritageGraph832.ApplyMovement materializer).
        var movement = root.Element("movement");
        Assert.IsNotNull(movement, "Finalized Dwarf must persist a movement element.");
        Assert.AreEqual(string.Empty, movement.Value);
        Assert.AreEqual("2/1/0", root.Element("walk")!.Value, "Dwarf walk must persist.");
        Assert.AreEqual("4/0/0", root.Element("run")!.Value, "Dwarf run must persist.");
        Assert.AreEqual("1/1/0", root.Element("sprint")!.Value, "Dwarf sprint must persist.");
        // Racial qualities and their literal resistance effects are retained.
        var qualities = root.Elements("qualities").Descendants("quality").ToList();
        Assert.IsTrue(qualities.Any(item => item.Element("name")!.Value == "Thermographic Vision"),
            "Dwarf's Thermographic Vision quality must be written.");
        Assert.IsTrue(qualities.Any(item =>
                item.Element("name")!.Value.StartsWith("Resistance to Pathogens", StringComparison.OrdinalIgnoreCase)
                || item.Element("name")!.Value.StartsWith("Resistance to Toxins", StringComparison.OrdinalIgnoreCase)
                || item.Element("name")!.Value.Contains("Pathogens")
                || item.Element("name")!.Value.Contains("Toxins")),
            "Dwarf's pathogen/toxin resistance quality must be written.");
        foreach (string resistanceType in new[]
                 {
                     "PathogenContactResist", "PathogenIngestionResist", "PathogenInhalationResist",
                     "PathogenInjectionResist", "ToxinContactResist", "ToxinIngestionResist",
                     "ToxinInhalationResist", "ToxinInjectionResist"
                 })
        {
            Assert.IsTrue(improvements.Elements("improvement").Any(
                    item => item.Element("improvementttype")!.Value == resistanceType),
                $"Resistance improvement {resistanceType} must be materialized.");
        }
    }

    [TestMethod]
    public void Racial_resistance_effects_are_admitted_for_completion_independence()
    {
        // C1 gen3: the lifestyles/contacts completion independence proof must
        // admit the exact shared literal resistance grammar for racial grants
        // (the Dwarf's source-bound qualities carry these effects). Unknown
        // or malformed racial effects still fail closed. The racial sources
        // come from the real seeded Dwarf Priority-C workspace so every
        // digest/identity field is genuine; only the bonus grammar is varied.
        using var context = ReadyContext.Create(true, metatypeName: "Dwarf",
            rankAssignments: RanksWithHeritageC);
        var prerequisiteService = new CharacterCreationPrerequisiteService(
            context.Store, context.Queries, context.Resolver);
        var state = prerequisiteService.Load(new(context.WorkspaceId)).Value!;
        var prerequisite = state.PendingDraft;
        Assert.IsNotNull(prerequisite, "The seeded Dwarf Priority-C workspace must carry a pending draft.");
        var heritage = prerequisite.HeritageSelection;
        Assert.IsNotNull(heritage, "Dwarf draft must carry a heritage selection.");
        Assert.IsNotNull(heritage.RacialQualitySources, "Dwarf draft must carry racial quality sources.");
        Assert.IsTrue(CharacterCreationLegacySourceProjector.AreCompletionGrantEffectsIndependent(
            prerequisite, []), "Dwarf racial resistance effects must be admitted.");

        // An unknown racial effect fails closed (grammar-varied source with
        // recomputed digests so validation reaches the effect switch).
        Assert.IsFalse(AreIndependentWithBonus(prerequisite, heritage,
            "<bonus><someunknownbonus>1</someunknownbonus></bonus>"),
            "Unknown racial effects must fail closed.");

        // A negative resistance value fails closed.
        Assert.IsFalse(AreIndependentWithBonus(prerequisite, heritage,
            "<bonus><toxincontactresist>-1</toxincontactresist></bonus>"),
            "Negative resistance values must fail closed.");

        // A well-formed resistance value is still admitted.
        Assert.IsTrue(AreIndependentWithBonus(prerequisite, heritage,
            "<bonus><toxincontactresist>2</toxincontactresist></bonus>"),
            "Well-formed resistance values must be admitted.");
    }

    [TestMethod]
    public void Pending_heritage_lifestyle_surcharge_quotes_2400_before_materialization()
    {
        // C2 gen3: PriceSelectedCompletion must bind the pending heritage's
        // source-backed 20% into the effective MetatypeCostPercent exactly once
        // (Standard Low Lifestyle quotes 2400, not 2000) before any graph
        // materialization, with provenance digests folded the same way the
        // resolver folds the materialized improvement.
        using var context = ReadyContext.Create(true, metatypeName: "Dwarf",
            rankAssignments: RanksWithHeritageC);
        var workspace = context.Store.Get(context.WorkspaceId).Value!;
        var sourceContext = context.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(sourceContext.TryResolveCreationLifestylesAuthority(out var authority),
            "The pending Dwarf workspace must resolve a lifestyles authority.");
        Assert.IsTrue(CharacterCreationLifestylesRules.IsValidAuthority(authority));
        Assert.AreEqual(0m, authority.MetatypeCostPercent,
            "Nothing is materialized yet, so the retained percent must be zero.");
        var prerequisiteService = new CharacterCreationPrerequisiteService(
            context.Store, context.Queries, context.Resolver);
        var prerequisite = prerequisiteService.Load(new(context.WorkspaceId)).Value!.PendingDraft;
        Assert.IsNotNull(prerequisite);
        var heritage = prerequisite.HeritageSelection;
        Assert.IsNotNull(heritage?.BaseBonuses, "Dwarf draft must carry its base bonuses.");
        Assert.AreEqual(20, heritage.BaseBonuses.LifestyleCostPercent);

        var priced = CharacterCreationLifestylesService.PriceSelectedCompletion(
            new(authority, prerequisite, [],
                [], CharacterCreationMagicResonanceDigest.ComputeUtf8("t750-c2-provenance"),
                [LowConfiguration(authority, out var lowId)], lowId, 50000m, ["gear.xml"], []));
        Assert.AreEqual(CharacterCreationLifestyleOutcomes.Available, priced.Outcome,
            string.Join(",", priced.Blockers));
        var value = priced.Value!;
        Assert.AreEqual(20m, value.Authority.MetatypeCostPercent,
            "The heritage surcharge must be bound exactly once into the effective authority.");
        Assert.AreEqual(2400m, value.FullLifestyleCost,
            "Standard Low Lifestyle must quote 2400 for the Dwarf pending heritage.");
        Assert.AreEqual(2400m, value.Lifestyles.Single().Economics.CostPerIncrement);

        // Human control: no pending base bonuses, so pricing stays byte-for-byte.
        using var humanContext = ReadyContext.Create(true, metatypeName: "Human");
        var humanWorkspace = humanContext.Store.Get(humanContext.WorkspaceId).Value!;
        var humanSource = humanContext.Resolver.TryCreateContext(humanWorkspace.Document.Content)!;
        Assert.IsTrue(humanSource.TryResolveCreationLifestylesAuthority(out var humanAuthority));
        var humanPrerequisite = new CharacterCreationPrerequisiteService(
            humanContext.Store, humanContext.Queries, humanContext.Resolver)
            .Load(new(humanContext.WorkspaceId)).Value!.PendingDraft;
        Assert.IsNotNull(humanPrerequisite);
        Assert.IsNull(humanPrerequisite.HeritageSelection?.BaseBonuses,
            "Human must not gain a base-bonus projection.");
        var humanPriced = CharacterCreationLifestylesService.PriceSelectedCompletion(
            new(humanAuthority, humanPrerequisite,
                humanPrerequisite.HeritageSelection?.RacialQualitySources ?? [],
                [], CharacterCreationMagicResonanceDigest.ComputeUtf8("t750-c2-provenance"),
                [LowConfiguration(humanAuthority, out var humanLowId)], humanLowId, 50000m, ["gear.xml"], []));
        Assert.AreEqual(CharacterCreationLifestyleOutcomes.Available, humanPriced.Outcome,
            string.Join(",", humanPriced.Blockers));
        Assert.AreEqual(0m, humanPriced.Value!.Authority.MetatypeCostPercent);
        Assert.AreEqual(2000m, humanPriced.Value.FullLifestyleCost,
            "Human Standard Low Lifestyle must still quote 2000.");

        // Historical replay guard: a nonzero incoming percent is refused so the
        // same source-backed bonus can never be bound twice.
        var prebound = authority with
        {
            MetatypeCostPercent = 20m,
            AuthorityDigest = string.Empty,
        };
        prebound = prebound with
        {
            AuthorityDigest = CharacterCreationLifestylesRules.ComputeAuthorityDigest(prebound),
        };
        var refused = CharacterCreationLifestylesService.PriceSelectedCompletion(
            new(prebound, prerequisite, [],
                [], CharacterCreationMagicResonanceDigest.ComputeUtf8("t750-c2-provenance"),
                [LowConfiguration(authority, out var refusedLowId)], refusedLowId, 50000m, ["gear.xml"], []));
        Assert.AreEqual(CharacterCreationLifestyleOutcomes.Blocked, refused.Outcome,
            "Double-binding the heritage surcharge must be refused.");
        Assert.IsTrue(refused.Blockers.Contains("creation-lifestyles-unsupported-semantics"),
            "Double-binding must be refused as unsupported semantics; actual: " + string.Join("|", refused.Blockers));
    }

    private static CharacterCreationLifestyleConfiguration LowConfiguration(
        CharacterCreationLifestylesAuthority authority, out Guid lowId)
    {
        var option = authority.LifestyleOptions.Single(row => row.Name == "Low");
        lowId = Guid.NewGuid();
        return new(lowId, option.OptionId, "Low home", CharacterCreationLifestyleStyleIds.Standard,
            option.DefaultIncrementId, 1, 100m, 0, false, false, 0, 0, 0, 0, string.Empty,
            string.Empty, string.Empty, []);
    }
    /// <summary>Builds a draft whose single racial source carries the given    /// <summary>Builds a draft whose single racial source carries the given
    /// bonus grammar grafted onto the REAL seeded Dwarf racial quality row
    /// (identity scalars stay genuine; digests recomputed) so validation
    /// passes and the independence proof reaches the racial effect switch.</summary>
    private static bool AreIndependentWithBonus(
        CharacterCreationPrerequisiteDraft prerequisite,
        CharacterCreationPriorityHeritageSelection heritage,
        string bonusXml)
    {
        CharacterCreationTalentQualitySource real = heritage.RacialQualitySources!
            .FirstOrDefault(s => XElement.Parse(s.CanonicalSourceXml).Element("bonus") is not null)
            ?? heritage.RacialQualitySources[0];
        var row = XElement.Parse(real.CanonicalSourceXml);
        row.Element("bonus")!.Remove();
        row.Add(XElement.Parse(bonusXml));
        string canonical = row.ToString(SaveOptions.DisableFormatting);
        string inputsDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8(canonical);
        var source = real with
        {
            CanonicalSourceXml = canonical,
            CanonicalSourceXmlDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8(canonical),
            EffectiveSourceDigest = inputsDigest,
            SourceNodeDigest = CharacterCreationTalentQualitySourceRules.ComputeSourceNodeDigest(
                inputsDigest, real.SourceId, canonical),
        };
        Assert.IsTrue(CharacterCreationTalentQualitySourceRules.IsValidSource(source),
            "The grafted source must be valid so the effect switch is reached.");
        return CharacterCreationLegacySourceProjector.AreCompletionGrantEffectsIndependent(
            prerequisite with
            {
                HeritageSelection = heritage with { RacialQualitySources = [source] }
            },
            []);
    }

    [TestMethod]
    public void Dwarf_priority_C_finalization_writes_surcharge_and_resistances()
    {
        AssertDwarfFinalization(CharacterCreationBuildMethods.Priority);
    }

    [TestMethod]
    public void Dwarf_sum_to_ten_finalization_writes_surcharge_and_resistances()
    {
        AssertDwarfFinalization(CharacterCreationBuildMethods.SumToTen);
    }

    [TestMethod]
    public void Selected_graph_materializes_shared_metatype_base_bonus_surcharge()
    {
        // The selected/completion graph sites (CharacterCreationSelectedPrerequisiteConsumer
        // and CompileSelectedGraph) must materialize the Priority Dwarf heritage
        // base bonuses (20% LifestyleCost surcharge) through the SAME shared strict
        // source-bound materializer the ordinary finalization projector uses:
        // identical Metatype-owned improvement element and matching review delta,
        // so both execution paths cannot drift. The prerequisite draft comes from
        // the real Dwarf Priority-C seeded workspace via the prerequisite service;
        // the wire pair under test is exactly what both completion sites execute
        // after racial TryApply: CharacterCreationMetatypeBaseBonusMaterializer.TryApply
        // with the shared GetOrCreateDirectContainer semantics.
        using var context = ReadyContext.Create(true, metatypeName: "Dwarf",
            rankAssignments: RanksWithHeritageC);
        var prerequisiteService = new CharacterCreationPrerequisiteService(
            context.Store, context.Queries, context.Resolver);
        var state = prerequisiteService.Load(new(context.WorkspaceId)).Value!;
        var prerequisite = state.PendingDraft;
        Assert.IsNotNull(prerequisite, "The seeded Dwarf Priority-C workspace must carry a pending draft.");
        Assert.IsNotNull(prerequisite!.HeritageSelection, "Dwarf draft must carry a heritage selection.");
        Assert.IsNotNull(prerequisite.HeritageSelection!.BaseBonuses,
            "Dwarf selection must retain its source-bound base bonuses.");
        Assert.AreEqual(20, prerequisite.HeritageSelection.BaseBonuses!.LifestyleCostPercent);

        // The wired completion-site pair: racial TryApply, then the shared materializer
        // through the same GetOrCreateDirectContainer the ordinary projector delegates to.
        var root = new XElement("character", new XElement("qualities"), new XElement("gears"),
            new XElement("metatype", "Dwarf"));
        foreach (string flag in new[] { "magenabled", "resenabled", "depenabled" })
            root.Add(new XElement(flag, "False"));
        var deltas = new List<CharacterCreationFinalizationDelta>();
        int order = 0;
        Assert.IsTrue(CharacterCreationPriorityRacialQualities.TryApply(root, prerequisite.HeritageSelection,
            prerequisite.DraftDigest, deltas, ref order));
        Assert.IsTrue(CharacterCreationMetatypeBaseBonusMaterializer.TryApply(prerequisite.HeritageSelection,
            root, deltas, ref order));
        var improvements = root.Element("improvements");
        Assert.IsNotNull(improvements, "The shared materializer must create the improvements container.");
        var lifestyle = improvements.Elements("improvement").Single(
            item => item.Element("improvementttype")!.Value == "LifestyleCost");
        Assert.AreEqual("20", lifestyle.Element("val")!.Value);
        Assert.AreEqual("Metatype", lifestyle.Element("improvementsource")!.Value);
        Assert.AreEqual(prerequisite.HeritageSelection.MetatypeSourceId,
            lifestyle.Element("sourcename")!.Value);
        var delta = deltas.Single(item => item.DeltaId == "priority-metatype-bonus:LifestyleCost");
        Assert.AreEqual("20", delta.AfterValue);
        Assert.AreEqual("0", delta.BeforeValue);
        Assert.AreEqual(CharacterCreationFinalizationDeltaKinds.Metatype, delta.Kind);
        CollectionAssert.Contains(delta.SourceAnchorIds.ToArray(),
            "metatypes.xml#metatype:" + prerequisite.HeritageSelection.MetatypeSourceId + "/bonus/lifestylecost");
        // The Dwarf source binds only the lifestyle surcharge: no Armor/Reach deltas.
        Assert.IsFalse(deltas.Any(item => item.DeltaId.StartsWith("priority-metatype-bonus:", StringComparison.Ordinal)
                                          && item.DeltaId != "priority-metatype-bonus:LifestyleCost"));
    }
    [TestMethod]
    public void Heritage10011_rehashed_base_bonus_and_source_tampering_cannot_validate()
    {
        using var context = ReadyContext.Create(true, metatypeName: "Dwarf",
            rankAssignments: RanksWithHeritageC);
        var workspace = context.Store.Get(context.WorkspaceId).Value!;
        var source = context.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(source.TryResolveCreationPrerequisiteAuthority(out var authority));
        var draft = workspace.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!;
        var heritage = draft.HeritageSelection!;
        Assert.AreEqual(new CharacterCreationMetatypeBaseBonuses(0, 0, 20), heritage.BaseBonuses);
        Assert.IsTrue(CharacterCreationPrerequisiteDraftIntegrity.IsValidPending(draft, workspace.Id,
            workspace.ContentRevision, draft.BaseRawCharacterXmlDigest, authority));
        var roundTrip = JsonSerializer.Deserialize<CharacterCreationPrerequisiteDraft>(JsonSerializer.Serialize(draft))!;
        Assert.IsTrue(CharacterCreationPrerequisiteDraftIntegrity.IsValidPending(roundTrip, workspace.Id,
            workspace.ContentRevision, draft.BaseRawCharacterXmlDigest, authority));

        foreach (var changed in new[]
        {
            heritage with { BaseBonuses = null },
            heritage with { BaseBonuses = new(0, 0, 0) },
            heritage with { BaseBonuses = new(0, 0, -20) },
            heritage with { BaseBonuses = new(1, 0, 20) },
            heritage with { BaseBonuses = new(0, 1, 20) },
            heritage with { BaseBonuses = new(0, 0, 20) { ConditionOverflow5497 = 1 } },
            heritage with { MetatypeSourceNodeDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8("foreign source") }
        })
        {
            var forged = draft with { HeritageSelection = changed };
            forged = forged with { DraftDigest = CharacterCreationPrerequisiteDraftIntegrity.ComputeDigest(forged) };
            Assert.IsFalse(CharacterCreationPrerequisiteDraftIntegrity.IsValidPending(forged, workspace.Id,
                workspace.ContentRevision, draft.BaseRawCharacterXmlDigest, authority),
                "Rehashing the caller's draft must not replace fresh source authority.");
        }
        Assert.AreEqual(workspace.Document.AuxiliaryStateDigest,
            context.Store.Get(context.WorkspaceId).Value!.Document.AuxiliaryStateDigest);
    }

    [TestMethod]
    public void Heritage10011_null_and_zero_materialization_are_no_ops_and_negative_values_do_not_write()
    {
        using var context = ReadyContext.Create(true, metatypeName: "Human");
        var workspace = context.Store.Get(context.WorkspaceId).Value!;
        var heritage = workspace.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!.HeritageSelection!;
        Assert.IsNull(heritage.BaseBonuses);
        using (var json = JsonDocument.Parse(JsonSerializer.Serialize(heritage)))
            Assert.IsFalse(json.RootElement.TryGetProperty("BaseBonuses", out _),
                "Absent bonuses must preserve the historical JSON/digest shape.");

        foreach (var bonuses in new CharacterCreationMetatypeBaseBonuses?[]
        {
            null, new(0, 0, 0), new(-1, 0, 20), new(0, -1, 20), new(0, 0, -1)
        })
        {
            var root = XElement.Parse("<character><name>unchanged</name></character>");
            string before = root.ToString(SaveOptions.DisableFormatting);
            var deltas = new List<CharacterCreationFinalizationDelta>();
            int order = 7;
            bool applied = CharacterCreationMetatypeBaseBonusMaterializer.TryApply(
                heritage with { BaseBonuses = bonuses }, root, deltas, ref order);
            Assert.AreEqual(bonuses is null || bonuses == new CharacterCreationMetatypeBaseBonuses(0, 0, 0), applied);
            Assert.AreEqual(before, root.ToString(SaveOptions.DisableFormatting));
            Assert.AreEqual(0, deltas.Count);
            Assert.AreEqual(7, order);
        }
    }

    [TestMethod]
    public void Heritage10011_materializer_retains_armor_reach_and_lifestyle_source_anchors()
    {
        using var context = ReadyContext.Create(true, metatypeName: "Dwarf",
            rankAssignments: RanksWithHeritageC);
        var draft = context.Store.Get(context.WorkspaceId).Value!.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!;
        // Exercise the shared materialization kernel, not Priority admission:
        // a Dwarf source with armor or reach remains rejected by the parser tests.
        var heritage = draft.HeritageSelection! with { BaseBonuses = new(1, 2, 20) };
        var root = new XElement("character");
        var deltas = new List<CharacterCreationFinalizationDelta>();
        int order = 0;
        Assert.IsTrue(CharacterCreationMetatypeBaseBonusMaterializer.TryApply(heritage, root, deltas, ref order));
        Assert.AreEqual(3, root.Element("improvements")!.Elements("improvement").Count());
        Assert.AreEqual(3, deltas.Count);
        foreach (var (type, value, unique, field) in new[]
        {
            ("Armor", "1", "group0", "armor"),
            ("Reach", "2", "", "reach"),
            ("LifestyleCost", "20", "", "lifestylecost")
        })
        {
            var improvement = root.Element("improvements")!.Elements("improvement")
                .Single(row => row.Element("improvementttype")!.Value == type);
            Assert.AreEqual(value, improvement.Element("val")!.Value);
            Assert.AreEqual(unique, improvement.Element("unique")?.Value ?? string.Empty);
            Assert.AreEqual("Metatype", improvement.Element("improvementsource")!.Value);
            Assert.AreEqual(heritage.MetatypeSourceId, improvement.Element("sourcename")!.Value);
            var delta = deltas.Single(row => row.DeltaId == "priority-metatype-bonus:" + type);
            Assert.AreEqual(value, delta.AfterValue);
            CollectionAssert.AreEqual(new[] { "metatypes.xml#metatype:" + heritage.MetatypeSourceId + "/bonus/" + field },
                delta.SourceAnchorIds.ToArray());
        }
    }

}
