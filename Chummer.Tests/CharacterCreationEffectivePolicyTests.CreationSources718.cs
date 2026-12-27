using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Ready718 = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;
using D718 = Chummer.Application.Characters.CharacterCreationSourceOperationDisposition;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void CurrentCreation718_row_lookup_matches_full_scan_without_changing_source_xml()
    {
        XElement Parse(string xml) => XElement.Parse(xml, LoadOptions.PreserveWhitespace);
        XElement[] rows =
        [
            Parse("<lifestyle><id>shared</id><cost>1</cost></lifestyle>"),
            Parse("<lifestyle><id>shared</id><cost>2</cost></lifestyle>"),
            Parse("<lifestyle flag='yes'>\n <id>attribute</id>\n</lifestyle>"),
            Parse("<lifestyle><id>comment</id><!--keep--></lifestyle>"),
            Parse("<lifestyle><id>cdata</id><![CDATA[ ]]></lifestyle>"),
            Parse("<lifestyle><id>instruction</id><?keep value?></lifestyle>"),
            Parse("<lifestyle xmlns='urn:source'><id>namespace</id></lifestyle>")
        ];
        XElement[] probes =
        [
            Parse("<lifestyle>\n <id>shared</id>\n <cost>1</cost>\n</lifestyle>"),
            Parse("<lifestyle><cost>1</cost><id>shared</id></lifestyle>"),
            Parse("<lifestyle><id>attribute</id></lifestyle>"),
            Parse("<lifestyle><id>comment</id></lifestyle>"),
            Parse("<lifestyle><id>cdata</id> </lifestyle>"),
            Parse("<lifestyle><id>instruction</id></lifestyle>"),
            Parse("<lifestyle><id>namespace</id></lifestyle>")
        ];
        foreach (var effective in new[]
        {
            rows, rows.Reverse().ToArray(),
            rows.Append(probes[0]).ToArray(), // Structurally equal, differently formatted row.
            rows.Append(rows[0]).ToArray() // Repeated references remain ambiguous too.
        })
        {
            var before = effective.Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray();
            var lookup = CurrentCreationRowLookup718(effective);
            foreach (var candidate in rows.Concat(probes))
            {
                var normalized = NormalizeCurrentCreationRow718(candidate);
                // Preserve the former independent full-scan oracle, including
                // duplicate counts and the identity returned to the coverage set.
                var matches = effective.Where(row => XNode.DeepEquals(
                    NormalizeCurrentCreationRow718(row), normalized)).ToArray();
                bool unique = lookup.TryGetValue(normalized, out var actual) && actual is not null;
                Assert.AreEqual(matches.Length == 1, unique, candidate.ToString());
                if (unique) Assert.AreSame(matches[0], actual);
            }
            CollectionAssert.AreEqual(before,
                effective.Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray());
        }
    }

    [TestMethod]
    public void CurrentCreation718_row_lookup_rebuilds_after_row_and_membership_drift()
    {
        var row = XElement.Parse("<lifestyle><id>same</id><cost>1</cost></lifestyle>");
        var original = new XElement(row);
        var first = CurrentCreationRowLookup718([row]);
        Assert.AreSame(row, first[original]);

        row.SetElementValue("cost", 2);
        var changed = CurrentCreationRowLookup718([row]);
        Assert.IsFalse(changed.ContainsKey(original));
        Assert.AreSame(row, changed[row]);
        Assert.IsTrue(first.ContainsKey(original), "Lookup keys must own detached trees.");
        Assert.IsFalse(first.ContainsKey(row));

        var ambiguous = CurrentCreationRowLookup718([row, new XElement(row)]);
        Assert.IsTrue(ambiguous.TryGetValue(row, out var duplicate));
        Assert.IsNull(duplicate);
        Assert.AreEqual(0, CurrentCreationRowLookup718([]).Count);
        Assert.AreSame(original, CurrentCreationRowLookup718([original])[original]);
    }

    [TestMethod]
    [DataRow(CharacterCurrentRuleDomain.Profile)]
    [DataRow(CharacterCurrentRuleDomain.Metatypes)]
    [DataRow(CharacterCurrentRuleDomain.Priorities)]
    [DataRow(CharacterCurrentRuleDomain.Lifestyles)]
    public void CurrentCreation718_catalog_and_execution_match_unleased_recomputation_and_honor_cancellation(
        CharacterCurrentRuleDomain domain)
    {
        using var fixture = CreateQualityGridCareerFixture();
        string before = fixture.Xml;
        CharacterCurrentRuleEnvironmentContext? observedCurrent = null;
        CharacterCreationRuleSourceResolution? observedResolution = null;
        string? catalogJson = null;
        string? executionJson = null;
        ObserveQualityGridCareer(fixture, (current, resolution, source) =>
        {
            var catalog = resolution.ValidateCurrentRuleCatalog(current, domain);
            Assert.IsNotNull(catalog);
            var execution = resolution.ExecuteCurrentRuleDomain(current, catalog);
            Assert.IsNotNull(execution);
            Assert.IsTrue(resolution.HasExecutedCurrentRuleDomain(current, catalog, execution));
            catalogJson = JsonSerializer.Serialize(catalog);
            executionJson = JsonSerializer.Serialize(execution);
            observedCurrent = current;
            observedResolution = resolution;

            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.ThrowsExactly<OperationCanceledException>(() =>
                resolution.ValidateCurrentRuleCatalog(current, domain, cancellation.Token));
            Assert.ThrowsExactly<OperationCanceledException>(() =>
                resolution.ExecuteCurrentRuleDomain(current, catalog, cancellation.Token));
        });
        Assert.IsNotNull(observedCurrent);
        Assert.IsNotNull(observedResolution);
        Assert.IsNull(observedCurrent.RetainedEvaluation2764);
        var recomputed = observedResolution.ValidateCurrentRuleCatalog(observedCurrent, domain);
        Assert.IsNotNull(recomputed);
        var executed = observedResolution.ExecuteCurrentRuleDomain(observedCurrent, recomputed);
        Assert.IsNotNull(executed);
        Assert.AreEqual(catalogJson, JsonSerializer.Serialize(recomputed));
        Assert.AreEqual(executionJson, JsonSerializer.Serialize(executed));
        Assert.AreEqual(before, fixture.Xml);
    }

    private static Dictionary<XElement, XElement?> CurrentCreationRowLookup718(XElement[] rows)
    {
        var source = typeof(FileSystemCharacterSourceDataResolver).GetNestedType("SourceDataContext",
            System.Reflection.BindingFlags.NonPublic)!;
        var method = source.GetMethod("CreateCurrentCreationRowLookup1949",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        return (Dictionary<XElement, XElement?>)method.Invoke(null, new object[] { rows })!;
    }

    private static XElement NormalizeCurrentCreationRow718(XElement row)
    {
        var copy = new XElement(row);
        copy.DescendantNodes().OfType<XText>().Where(text => text.GetType() == typeof(XText)
            && string.IsNullOrWhiteSpace(text.Value)).Remove();
        return copy;
    }

    [TestMethod]
    public void CreationSources718_Priority_Cyclops_V3_reviews_racial_dice_without_complete_policy_admission()
        => VerifyCyclopsCompletionReview718(v4: false);

    [TestMethod]
    public void CreationSources718_Priority_Cyclops_V4_reviews_racial_dice_without_complete_policy_admission()
        => VerifyCyclopsCompletionReview718(v4: true);

    private static void VerifyCyclopsCompletionReview718(bool v4)
    {
        using var context = Ready718.Create(includeGearReview: true, buildMethod: CharacterCreationBuildMethods.Priority,
            metatypeName: "Troll", metavariantName: "Cyclops", rankAssignments: new Dictionary<string, string>
            {
                [CharacterCreationPriorityCategoryIds.Heritage] = "A",
                [CharacterCreationPriorityCategoryIds.Attributes] = "B",
                [CharacterCreationPriorityCategoryIds.Skills] = "C",
                [CharacterCreationPriorityCategoryIds.Resources] = "D",
                [CharacterCreationPriorityCategoryIds.Talent] = "E"
            }, amendSettings: profile =>
            {
                if (!profile.Element("books")!.Elements("book").Any(book => book.Value == "RF"))
                    profile.Element("books")!.Add(new XElement("book", "RF"));
            });
        // These public readers opt into V3 movement or V4 initiative execution;
        // changing a schema string on older inputs would not reproduce the service path.
        var prepared = PrepareProfileSourcebooks935(context, v4, books: true);
        var inputs = prepared.Inputs;
        Assert.AreEqual(v4 ? CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
            : CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV3, inputs.RuleSourceExecutionSchema);
        var original = context.Store.Get(context.WorkspaceId).Value!;
        string before = CharacterCreationFinalizationDigest.Compute(original);
        var draft = inputs.Skills.PrerequisiteDraft;
        var heritage = draft.HeritageSelection!;
        Assert.AreEqual(original.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!.DraftDigest, draft.DraftDigest);
        Assert.AreEqual(CharacterCreationBuildMethods.Priority, draft.BuildMethod);
        Assert.AreEqual("Troll", heritage.MetatypeName);
        Assert.AreEqual("Cyclops", heritage.MetavariantName);
        Assert.IsNotNull(heritage.RacialGrantMetatype);
        var eyeSource = heritage.RacialQualitySources!.Single(row => row.Name == "Cyclopean Eye");
        Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(eyeSource.SourceNodeDigest));
        Assert.IsTrue(CharacterCreationPriorityRacialQualities.TryProjectCurrent(heritage.RacialQualitySources,
            draft.DraftDigest, out var qualities, out var effects, heritage.RacialGrantMetatype));
        string eyeOwner = qualities.Single(row => row.Element("sourceid")!.Value == eyeSource.SourceId)
            .Element("guid")!.Value;
        var eyeEffects = effects.Where(row => row.Element("sourcename")!.Value == eyeOwner).ToArray();
        Assert.AreEqual(2, eyeEffects.Length, "The stock grant must exercise both Cyclopean Eye dice channels.");
        foreach (var (type, name) in new[] { ("SkillCategory", "Combat Active"), ("Skill", "Gunnery") })
        {
            var effect = eyeEffects.Single(row => row.Element("improvementttype")!.Value == type);
            Assert.AreEqual(name, effect.Element("improvedname")!.Value);
            Assert.AreEqual("-1", effect.Element("val")!.Value);
            Assert.AreEqual("0", effect.Element("addtorating")!.Value);
            Assert.AreEqual("1", effect.Element("enabled")!.Value);
        }

        var request = SourcebookRequest800(inputs);
        Assert.AreEqual(inputs.RuleSourceExecutionSchema, request.RuleSourceExecutionSchema);
        Assert.AreEqual(CharacterCreationCompleteAssessment.SchemaV4, request.CompleteAssessmentSchema);
        Assert.AreEqual(CharacterCreationPolicyRequirement.Complete, request.PolicyRequirement);
        // Observe718 restores the real capture and retains the original owner/history
        // before calling CharacterCreationCompletionReviewService.Review.
        var observed = Observe718(context, prepared, request);
        var review = observed.Review;
        Assert.AreEqual(true, review.CompleteAssessment!.MechanicalSucceeded, Diagnostic772(review));
        AssertBooks800(inputs, review.CompleteAssessment);
        var invocation = observed.Capture.Invocations.Single(row => row.CreationDraft718 is not null);
        Assert.AreEqual(draft.DraftDigest, invocation.CreationDraft718!.DraftDigest);
        Assert.AreEqual(inputs.RuleSourceCaptureDigest, invocation.CaptureDigest);
        Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(request), invocation.RequestDigest);
        Assert.IsTrue(invocation.SourceExecution832);
        Assert.IsNotNull(invocation.CompiledMovement832);
        // V3 reaches the matcher through BindRacialDeclaration718 even though it
        // has no physical-initiative projection. V4 executes both paths.
        Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(new
        {
            draft.DraftDigest, Heritage = heritage, invocation.GraphDigest
        }), invocation.CompiledRacialDeclaration718);
        if (v4)
        {
            Assert.IsNotNull(invocation.PhysicalInitiative886);
            Assert.AreEqual(inputs.PhysicalInitiative886, invocation.PhysicalAuthority886);
            var initiative = invocation.PhysicalInitiative886!;
            Assert.AreEqual(invocation.Attributes718!.Attributes.Single(row => row.AttributeId == "REA").Current
                + invocation.Attributes718.Attributes.Single(row => row.AttributeId == "INT").Current, initiative.Value);
            Assert.AreEqual(1, initiative.BaseDice);
            Assert.AreEqual(1, initiative.Dice);
            Assert.AreEqual(0, initiative.DiceImprovement);
            Assert.AreEqual(0, initiative.AdditiveDiceImprovement);
            Assert.IsFalse(initiative.Created);
        }
        else
        {
            Assert.IsNull(invocation.PhysicalAuthority886);
            Assert.IsNull(invocation.PhysicalInitiative886);
        }

        Assert.IsFalse(review.CompleteAssessment!.SatisfiesComplete);
        CollectionAssert.AreEqual(new[] { CharacterCreationEffectivePolicyContext.CoverageUnavailable }, review.Blockers.ToArray());
        Assert.IsFalse(observed.Capture.Reports.Single(row => row.Scope == "profile").IsComplete);
        AssertSource696(inputs, review.CompleteAssessment, "profile", CharacterCreationCompleteCoverage.Unresolved);
        Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(context.Store.Get(context.WorkspaceId).Value!));
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority, false)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, false)]
    [DataRow(CharacterCreationBuildMethods.Priority, true)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, true)]
    public void CreationSources718_Canonical_selection_uses_default_and_changed_numeric_source(string method, bool changed)
    {
        using var context = Ready718.Create(includeGearReview: true, buildMethod: method,
            amendSettings: settings =>
            {
                if (changed)
                {
                    settings.SetElementValue("buildpoints", 37);
                    settings.SetElementValue("priorityarray", string.Empty);
                }
            }, prepareSource: root =>
            {
                if (!changed) return;
                string path = Path.Combine(root, "data", "priorities.xml");
                var document = XDocument.Load(path);
                AttributePriority718(document).SetElementValue("attributes", 22);
                document.Save(path);
            });
        var prepared = PrepareSources696(context);
        var request = SourceRequest696(prepared.Inputs);
        string before = CharacterCreationFinalizationDigest.Compute(context.Store.Get(context.WorkspaceId).Value!);
        var observed = Observe718(context, prepared, request);
        Assert.AreEqual(true, observed.Review.CompleteAssessment!.MechanicalSucceeded);
        Assert.AreEqual(CharacterCreationPolicyRequirement.Complete, observed.Review.Request.PolicyRequirement);
        var invocation = observed.Capture.Invocations.Last(i => i.CreationDraft718 is not null);
        Assert.AreEqual(changed ? 22 : 20, invocation.CreationDraft718!.EffectiveNormalAttributePoints);
        Assert.AreEqual(9, invocation.CreationDraft718.TotalSpecialAttributePoints);
        Assert.AreEqual(changed ? 37 : 25, invocation.CreationDraft718.CreationKarmaTotal);
        Assert.AreEqual(method, invocation.CreationDraft718.BuildMethod);
        Assert.AreEqual(prepared.Inputs.EffectivePolicy!.PolicyDigest, invocation.PolicyDigest);
        Assert.AreEqual(prepared.Inputs.RuleSourceCaptureDigest, invocation.CaptureDigest);
        Assert.AreEqual("{}", JsonSerializer.Serialize(invocation));
        var priorities = observed.Capture.Reports.Single(r => r.Scope == "priorities");
        Assert.IsTrue(priorities.IsComplete, string.Join(",", priorities.Operations
            .Where(o => o.Disposition == D718.Unconsumed).Select(o => o.Path)));
        AssertSource696(prepared.Inputs, observed.Review.CompleteAssessment, "priorities",
            CharacterCreationCompleteCoverage.Evaluated);
        Assert.IsTrue(priorities.Operations.Any(o => o.Path.Contains("/attributes[", StringComparison.Ordinal)
            && o.ConsumedValue718 == (changed ? "22" : "20") && o.Disposition == D718.Compiled
            && o.OperationResult718!.Contains("ResolveAttributePointPools", StringComparison.Ordinal)));
        Assert.IsTrue(priorities.Operations.Any(o => o.Path.Contains("/resources[", StringComparison.Ordinal)
            && o.ConsumedValue718 == "50000" && o.OperationResult718!.Contains("PriceSelectedCompletion", StringComparison.Ordinal)));
        var profile = observed.Capture.Reports.Single(r => r.Scope == "profile");
        Assert.IsTrue(profile.Operations.Any(o => o.Path.Contains("/buildpoints[", StringComparison.Ordinal)
            && o.ConsumedValue718 == (changed ? "37" : "25") && o.Disposition == D718.Compiled));
        // Partial consumers retain the rest of the selected source verbatim as
        // unresolved obligations. This is not a replacement strict Finish gate.
        Assert.IsTrue(profile.Operations.Any(o => o.Disposition == D718.Unconsumed));
        Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(context.Store.Get(context.WorkspaceId).Value!));
    }

    [TestMethod]
    [DataRow(false, 20)]
    [DataRow(true, 6)]
    public void CreationSources718_Profile_house_rules_reach_paid_attribute_cost(bool alternate, int expectedCost)
        => VerifyPaidAttributeCost718(alternate, expectedCost, currentSchema: false);

    [TestMethod]
    [DataRow(false, 20)]
    [DataRow(true, 6)]
    public void CreationSources718_Profile_house_rules_reach_paid_attribute_cost_V4(bool alternate, int expectedCost)
        => VerifyPaidAttributeCost718(alternate, expectedCost, currentSchema: true);

    private static void VerifyPaidAttributeCost718(bool alternate, int expectedCost, bool currentSchema)
    {
        using var context = Ready718.Create(includeGearReview: true, amendSettings: settings =>
        {
            settings.Element("karmacost")!.SetElementValue("karmaattribute", alternate ? 3 : 5);
            settings.SetElementValue("alternatemetatypeattributekarma", alternate);
            settings.SetElementValue("reverseattributepriorityorder", alternate);
        });
        var prepared = currentSchema
            ? PrepareProfileSourcebooks935(context, v4: true, books: true)
            : PrepareSources696(context);
        var request = currentSchema ? GroupRequest940(prepared.Inputs) : SourceRequest696(prepared.Inputs);
        request = request with { Selections = request.Selections with
            { AttributeAllocations = request.Selections.AttributeAllocations.Where(row => row.AttributeId != "EDG")
            .Append(new CharacterCreationAttributeAllocation("EDG", 1, 1)).ToArray() } };
        string before = System.Text.Json.JsonSerializer.Serialize(context.Store.Get(context.WorkspaceId).Value);
        var locked = Observe718(context, prepared, request).Review;
        Assert.IsTrue(locked.Blockers.Contains(CharacterCreationCompletionReviewSchemas.SelectionPreservationConflict),
            Diagnostic772(locked));
        Assert.AreEqual(false, locked.CompleteAssessment!.MechanicalSucceeded, Diagnostic772(locked));
        AssertNoMechanics695(locked.CompleteAssessment);
        request = request with { Selections = request.Selections with
        { ChangeableAttributeIds = request.Selections.ChangeableAttributeIds.Append("EDG").Distinct(StringComparer.Ordinal).ToArray() } };
        var observed = Observe718(context, prepared, request);
        AssertCompleteMechanics772(observed.Review);
        Assert.AreEqual(before, System.Text.Json.JsonSerializer.Serialize(context.Store.Get(context.WorkspaceId).Value));
        var edge = observed.Review.Skills!.Attributes.Attributes.Single(a => a.AttributeId == "EDG");
        Assert.AreEqual(4, edge.Current);
        Assert.AreEqual(expectedCost, edge.KarmaCost);
        var profile = observed.Capture.Reports.Single(r => r.Scope == "profile");
        var inputs = prepared.Inputs;
        Assert.AreEqual(currentSchema ? CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
            : CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV2, inputs.RuleSourceExecutionSchema);
        string selected = SelectedProfilePath935(profile, inputs.EffectivePolicy!.SettingsProfileId);
        var prices = profile.Operations.Where(o => o.Path.StartsWith(selected + "/karmacost[", StringComparison.Ordinal)
            && o.Path.Contains("/karmaattribute[", StringComparison.Ordinal)).ToArray();
        Assert.AreEqual(2, prices.Length, "The selected rate and its text must both have execution evidence.");
        foreach (var price in prices)
        {
            Assert.AreEqual(D718.Compiled, price.Disposition);
            Assert.AreEqual(alternate ? "3" : "5", price.ConsumedValue718);
            using var details = JsonDocument.Parse(price.OperationResult718!);
            var trace = details.RootElement;
            Assert.AreEqual(currentSchema ? "canonical-attribute-Karma-price" : "TryCalculateAllocation",
                trace.GetProperty("Operation").GetString());
            var result = trace.GetProperty("Result").Deserialize<CharacterCreationAttributesPreview>()!;
            Assert.AreEqual(expectedCost, result.Attributes.Single(row => row.AttributeId == "EDG").KarmaCost);
        }
        foreach (string field in new[] { "alternatemetatypeattributekarma", "reverseattributepriorityorder" })
        {
            if (!currentSchema)
            {
                // V2 prices the allocation but does not emit per-switch execution receipts.
                AssertUnexecutedGroupField940(profile, inputs.EffectivePolicy.SettingsProfileId, field);
                continue;
            }

            var operations = GroupField940(profile, inputs.EffectivePolicy.SettingsProfileId, field);
            Assert.AreEqual(2, operations.Length, field);
            foreach (var operation in operations)
            {
                Assert.AreEqual(D718.Compiled, operation.Disposition, field);
                using var details = JsonDocument.Parse(operation.OperationResult718!);
                var trace = details.RootElement;
                Assert.AreEqual("TryCalculateAllocation-paid-base", trace.GetProperty("Operation").GetString(), field);
                Assert.AreEqual(alternate, trace.GetProperty("Value").GetBoolean(), field);
                Assert.IsFalse(trace.GetProperty("NoPaidTargets").GetBoolean(), field);
                var result = trace.GetProperty("Result").Deserialize<CharacterCreationAttributesPreview>()!;
                Assert.AreEqual(expectedCost, result.Attributes.Single(row => row.AttributeId == "EDG").KarmaCost, field);
            }
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CreationSources718_Empty_purchases_execute_Street_terms_and_real_explicit_cash(bool changed)
    {
        using var context = Ready718.Create(includeGearReview: true, prepareSource: root =>
        {
            if (!changed) return;
            string path = Path.Combine(root, "data", "lifestyles.xml");
            var document = XDocument.Load(path);
            var street = document.Root!.Element("lifestyles")!.Elements("lifestyle")
                .Single(n => n.Element("name")!.Value == "Street");
            street.SetElementValue("dice", 2);
            street.SetElementValue("multiplier", 35);
            document.Save(path);
        });
        var prepared = PrepareSources696(context);
        var observed = Observe718(context, prepared, SourceRequest696(prepared.Inputs));
        Assert.AreEqual(true, observed.Review.CompleteAssessment!.MechanicalSucceeded);
        var invocation = observed.Capture.Invocations.Last(i => i.Lifestyles718 is not null);
        Assert.AreEqual(0, invocation.Lifestyles718!.Count);
        var report = observed.Capture.Reports.Single(r => r.Scope == "lifestyles");
        Assert.IsTrue(report.Operations.Any(o => o.Path.Contains("/dice[", StringComparison.Ordinal)
            && o.Disposition == D718.Compiled && o.ConsumedValue718 == (changed ? "2" : "1")));
        Assert.IsTrue(report.Operations.Any(o => o.Path.Contains("/multiplier[", StringComparison.Ordinal)
            && o.Disposition == D718.Compiled && o.ConsumedValue718 == (changed ? "35" : "20")));
        Assert.IsTrue(report.Operations.Any(o => o.OperationResult718?.Contains("\"CashChoiceExecuted\":false", StringComparison.Ordinal) == true));
        // Freegrid/supporting-source operations are still present. Empty
        // purchases are never allowed to make the source look inactive.
        Assert.IsFalse(report.IsComplete);
        AssertSource696(prepared.Inputs, observed.Review.CompleteAssessment, "lifestyles",
            CharacterCreationCompleteCoverage.Unresolved);

        var current = context.Resolver.TryCreateContext(context.Store.Get(context.WorkspaceId).Value!.Document.Content)!;
        Assert.IsTrue(current.TryResolveCreationDefaultStartingNuyen(out var source));
        var authority = invocation.LifestyleAuthority718!;
        // This is an explicit test choice submitted to the actual Finish cash
        // consumer. It is not a choice fabricated by the source accounting.
        int roll = changed ? 7 : 4;
        Assert.IsTrue(CharacterCreationFinalizationStartingCashRules.TryPrepare(source, authority,
            new CharacterCreationStartingCashChoice(source!.AuthorityDigest, roll), out var cash));
        Assert.IsTrue(CharacterCreationFinalizationStartingCashRules.TryProject(context.WorkspaceId, cash,
            out decimal amount, out var saved));
        Assert.AreEqual(changed ? 245m : 80m, amount);
        Assert.AreEqual("0", saved!.Element("cost")!.Value);
        Assert.AreEqual(changed ? "2" : "1", saved.Element("dice")!.Value);
        Assert.AreEqual(changed ? "35" : "20", saved.Element("multiplier")!.Value);
        Assert.IsFalse(CharacterCreationFinalizationStartingCashRules.TryPrepare(source, authority,
            new CharacterCreationStartingCashChoice(source.AuthorityDigest, source.Dice * 6 + 1), out _));
    }

    [TestMethod]
    [DataRow("profile", false)]
    [DataRow("priorities", false)]
    [DataRow("priorities", true)]
    public void CreationSources718_Unknown_influential_leaf_remains_in_ledger(string scope, bool amendment)
    {
        using var context = Ready718.Create(includeGearReview: true,
            amendSettings: settings =>
            {
                if (scope == "profile") settings.Add(new XElement("unknown718", 0));
            }, prepareSource: root =>
            {
                if (scope != "priorities") return;
                string path = Path.Combine(root, "data", "priorities.xml");
                var doc = XDocument.Load(path);
                var unknown = new XElement("unknown718", 0);
                if (amendment) unknown.SetAttributeValue("amendoperation", "unsupported718");
                AttributePriority718(doc).Add(unknown);
                doc.Save(path);
            });
        var prepared = PrepareSources696(context);
        var observed = Observe718(context, prepared, SourceRequest696(prepared.Inputs));
        Assert.AreEqual(true, observed.Review.CompleteAssessment!.MechanicalSucceeded);
        var report = observed.Capture.Reports.Single(r => r.Scope == scope);
        Assert.IsTrue(report.Operations.Any(o => o.Path.Contains("/unknown718[", StringComparison.Ordinal)
            && o.Disposition == D718.Unconsumed && o.ExecutionDigest is null));
        AssertSource696(prepared.Inputs, observed.Review.CompleteAssessment, scope, CharacterCreationCompleteCoverage.Unresolved);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CreationSources718_Live_source_change_or_malformed_root_cannot_reuse_execution(bool malformed)
    {
        using var context = Ready718.Create(includeGearReview: true, prepareSource: _ => { });
        var prepared = PrepareSources696(context);
        string path = Path.Combine(context.Directory, "source", "data", "priorities.xml");
        var document = XDocument.Load(path);
        if (malformed) document.Root!.Name = "wrong-root718";
        else AttributePriority718(document).SetElementValue("attributes", 23);
        document.Save(path);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var reader = new OwnerBoundCharacterCreationCompletionReader(context.Store, owners, context.Resolver, context.Queries);
        var fresh = reader.LoadCompletionInputsWithPurchaseSourceExecution(owners.Capture(), new(context.WorkspaceId), includeLoadout: true);
        if (fresh.Value is { } value)
        {
            var review = CharacterCreationCompletionReviewService.Review(value.Inputs, SourceRequest696(value.Inputs), ruleSources: value.Execution);
            Assert.IsTrue(review.Value?.CompleteAssessment is null
                || FindSource696(value.Inputs, review.Value.CompleteAssessment, "priorities").Coverage != CharacterCreationCompleteCoverage.Evaluated);
        }
        else Assert.AreNotEqual(CharacterCreationFoundationOutcomes.Success, fresh.Outcome);
        Assert.AreEqual(0, owners.ActiveLeases);
    }

    [TestMethod]
    public void CreationSources718_Retained_cold_source_runs_same_consumers_without_live_files()
    {
        using var context = Ready718.Create(includeGearReview: true, prepareSource: _ => { });
        var prepared = PrepareSources696(context);
        var request = SourceRequest696(prepared.Inputs);
        var before = Observe718(context, prepared, request);
        Directory.Delete(Path.Combine(context.Directory, "source"), recursive: true);
        var after = Observe718(context, prepared, request);
        Assert.AreEqual(JsonSerializer.Serialize(before.Review.CompleteAssessment),
            JsonSerializer.Serialize(after.Review.CompleteAssessment));
        Assert.AreEqual(JsonSerializer.Serialize(before.Capture.Reports), JsonSerializer.Serialize(after.Capture.Reports));
        Assert.AreEqual(string.Join("\n", before.Capture.Reports.SelectMany(r => r.Operations).Select(o => o.OperationResult718)),
            string.Join("\n", after.Capture.Reports.SelectMany(r => r.Operations).Select(o => o.OperationResult718)));
    }

    private static XElement AttributePriority718(XDocument document) => document.Root!.Element("priorities")!
        .Elements("priority").Single(n => n.Element("category")?.Value == "Attributes"
            && n.Element("value")?.Value == "B" && n.Element("prioritytable") is null);

    private static (CharacterCreationCompletionReview Review, ObservedCapture718 Capture) Observe718(
        Ready718 context, CharacterCreationRuleSourcePreparation prepared, CharacterCreationCompletionReviewRequest request)
    {
        // Retain the same owner and local choice history as the ordinary reader.
        // Reconstructing from public XML/auxiliary state loses that provenance.
        var owner = context.SourcebooksOwner800 ?? OwnerScope.LocalSingleUser;
        Assert.IsTrue(string.Equals(owner.Value, prepared.Execution.HistoricalObservationOwner, StringComparison.Ordinal),
            "The observer must retain the admitted owner.");
        var original = (owner.IsLocalSingleUser ? context.Store.Get(context.WorkspaceId)
            : context.Store.Get(owner, context.WorkspaceId)).Value;
        Assert.IsNotNull(original);
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
            prepared.Execution.ExportPrivateInputs(), prepared.Inputs.RuleSourceCaptureDigest!, out var retained));
        var capture = new ObservedCapture718(retained!);
        var review = CharacterCreationCompletionReviewService.Review(prepared.Inputs, request,
            ruleSources: new CharacterCreationRuleSourceExecutionContext(capture, context.Queries, owner.Value, original!));
        Assert.IsNotNull(review.Value, string.Join(",", review.Blockers));
        return (review.Value!, capture);
    }

    // Test-only observation of the real retained resolution. No method changes
    // a source, request, arithmetic result, assessment or history byte.
    private sealed class ObservedCapture718(CharacterCreationRuleSourceCapture inner) : CharacterCreationRuleSourceCapture
    {
        internal List<CharacterCreationRuleSourceScopeResult> Reports { get; } = [];
        internal List<CharacterCreationRuleSourceScopeInvocation> Invocations { get; } = [];
        public override string IntegrityDigest => inner.IntegrityDigest;
        public override string EffectivePolicyDigest => inner.EffectivePolicyDigest;
        public override CharacterCreationSourcebookSelectionAuthority? SourcebookSelection => inner.SourcebookSelection;
        public override byte[] ExportPrivateInputs() => inner.ExportPrivateInputs();
        public override ICharacterSourceDataResolver CreateReplayResolver() => inner.CreateReplayResolver();
        public override bool MatchesOriginalCharacter(string xml) => inner.MatchesOriginalCharacter(xml);
        public override CharacterCreationRuleSourceResolution? CreateExecutionResolution()
            => inner.CreateExecutionResolution() is { } resolution ? new ObservedResolution718(resolution, this) : null;
        public override CharacterCreationRuleSourceResolution? CreateExecutionResolution(string? schema)
            => inner.CreateExecutionResolution(schema) is { } resolution ? new ObservedResolution718(resolution, this) : null;
    }

    private sealed class ObservedResolution718(CharacterCreationRuleSourceResolution inner, ObservedCapture718 observer)
        : CharacterCreationRuleSourceResolution
    {
        public override ICharacterSourceDataResolver Resolver => inner.Resolver;
        public override bool BindRetainedPrerequisite(CharacterCreationPrerequisiteDraft prerequisite)
            => inner.BindRetainedPrerequisite(prerequisite);
        public override bool EnablePrePurchaseInputReconstruction() => inner.EnablePrePurchaseInputReconstruction();
        public override ICharacterSourceDataResolver? CreateCompiledGraphRead(CharacterCreationCompiledGraphRead invocation)
            => inner.CreateCompiledGraphRead(invocation);
        public override bool EnablePurchaseSourceExecution() => inner.EnablePurchaseSourceExecution();
        public override bool EnableCompleteSkillCapSourceExecution() => inner.EnableCompleteSkillCapSourceExecution();
        public override bool EnableCandidateSourcebookSelection() => inner.EnableCandidateSourcebookSelection();
        public override CharacterCreationSourcebookSelectionProjection.Result? ConsumeSourcebookSelection(
            CharacterCreationCompletionReviewInputs inputs, CharacterCreationCompletionReviewRequest request)
            => inner.ConsumeSourcebookSelection(inputs, request);
        public override string? ExecuteAmendmentAbsence954() => inner.ExecuteAmendmentAbsence954();
        public override bool HasExecutedSourceScope955(CharacterCreationRuleSourceScopeInvocation invocation,
            CharacterCreationRuleSourceScopeResult report) => inner.HasExecutedSourceScope955(invocation, report);
        public override bool HasExecutedProfileSetting1203(CharacterCreationRuleSourceScopeInvocation invocation,
            CharacterCreationRuleSourceScopeResult report, int operationOrder)
            => inner.HasExecutedProfileSetting1203(invocation, report, operationOrder);
        public override bool TryGetExecutedProfileMetadata1209(CharacterCreationRuleSourceScopeInvocation invocation,
            string field, out string? digest) => inner.TryGetExecutedProfileMetadata1209(invocation, field, out digest);
        public override CharacterCreationEssenceExecution1222? ExecuteEssence1222(CharacterCreationEssenceInvocation1222 invocation)
            => inner.ExecuteEssence1222(invocation);
        public override bool HasExecutedEssence1222(CharacterCreationEssenceInvocation1222 invocation,
            CharacterCreationEssenceExecution1222 execution) => inner.HasExecutedEssence1222(invocation, execution);
        public override IReadOnlyDictionary<string, string> ConsumeGrantedQualitySources8906(
            CharacterCreationQualitiesAuthority authority, CharacterCreationQualitiesCompletionEvaluation evaluated,
            IReadOnlyList<CharacterCreationTalentQualitySource> racial,
            IReadOnlyList<CharacterCreationTalentQualitySource> talent, string execution)
            => inner.ConsumeGrantedQualitySources8906(authority, evaluated, racial, talent, execution);
        public override IReadOnlyDictionary<string, string> ConsumeSkillLimits(IReadOnlyDictionary<string, int> consumed)
            => inner.ConsumeSkillLimits(consumed);
        public override IReadOnlyDictionary<string, string> ConsumeGearAndQualitySources(
            CharacterCreationGearAuthority gear, CharacterCreationQualitiesAuthority qualities,
            IReadOnlyList<CharacterCreationGearLine> lines, CharacterCreationGearBudget budget,
            CharacterCreationQualitiesCompletionEvaluation evaluatedQualities, IReadOnlyList<CharacterCreationTalentGearSource> grantedGear)
            => inner.ConsumeGearAndQualitySources(gear, qualities, lines, budget, evaluatedQualities, grantedGear);
        public override IReadOnlyDictionary<string, string> ConsumeSkillsSource(CharacterCreationSkillsAuthority skills,
            CharacterCreationCompletionSelections selections, CharacterCreationAttributeSkillsPreview result)
            => inner.ConsumeSkillsSource(skills, selections, result);
        public override IReadOnlyList<CharacterCreationRuleSourceScopeResult> ExecuteRemainingSourceScopes(
            CharacterCreationRuleSourceScopeInvocation invocation)
        {
            observer.Invocations.Add(invocation);
            var result = inner.ExecuteRemainingSourceScopes(invocation);
            observer.Reports.AddRange(result);
            return result;
        }
    }
}
