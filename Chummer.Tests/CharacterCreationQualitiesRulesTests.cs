using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationQualitiesRulesTests
{
    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Completion_from_empty_preserves_proposal_bytes_and_admits_the_single_binding(string method)
    {
        var disabled = Option("disabled", CharacterCreationQualityType.Positive, 3) with
        { IsSelectable = false, DisableReasonKey = "requires-choice" };
        disabled = disabled with { OptionDigest = CharacterCreationQualitiesRules.ComputeOptionDigest(disabled) };
        var authority = Authority(Option("chosen", CharacterCreationQualityType.Positive, 5),
            Option("expensive", CharacterCreationQualityType.Positive, 30),
            Option("negative", CharacterCreationQualityType.Negative, -10), disabled);
        foreach (var policy in new CharacterCreationQualityCostPolicy?[] { null, new(2, true, true) })
        foreach (bool savedAttributes in new[] { false, true })
        {
            var current = authority with { CostPolicy = policy };
            current = current with { AuthorityDigest = CharacterCreationQualitiesRules.ComputeAuthorityDigest(current) };
            var baseline = Binding(current) with { BuildMethod = method };
            if (!savedAttributes) baseline = baseline with { AttributesDraftRevision = 0, AttributesDraftDigest = "" };
            foreach (var binding in new[] { baseline,
                baseline with { CreationKarmaUsedBeforeQualities = 20 },
                baseline with { CreationKarmaUsedBeforeQualities = 26 },
                baseline with { SavedRevision = baseline.SavedRevision - 1 },
                baseline with { AuthorityDigest = Digest('f') },
                baseline with { RuntimeDigest = Digest('f') },
                baseline with { AttributesDraftRevision = 0, AttributesDraftDigest = Digest('8') },
                baseline with { CharacterCreated = true } })
            foreach (int karma in new[] { -1, 0, 20, 26 })
            foreach (string[] selected in new string[][]
                { [], ["chosen"], ["chosen", "negative"], ["chosen", "chosen"], ["expensive"], ["disabled"], ["missing"] })
            {
                var expectedBaseline = CharacterCreationQualitiesRules.EvaluateCompletion(
                    new(binding, current, []), binding.CreationKarmaUsedBeforeQualities);
                int attributeCalls = 0;
                var actual = CharacterCreationQualitiesRules.EvaluateCompletionFromEmpty(new(binding, current, selected),
                    () => { attributeCalls++; return karma; });
                bool admitted = expectedBaseline.Blockers.Count == 0;
                Assert.AreEqual(admitted ? 1 : 0, attributeCalls);
                if (!admitted)
                    Assert.IsNull(actual);
                else
                    Assert.AreEqual(JsonSerializer.Serialize(CharacterCreationQualitiesRules.EvaluateCompletion(
                        new(binding, current, selected), karma)), JsonSerializer.Serialize(actual));
            }
        }
    }

    [TestMethod]
    public void Completion_from_empty_detaches_nested_data_and_revalidates_unused_rows_on_next_call()
    {
        string[] optionAnchors = ["qualities.xml#chosen"];
        string[] grantAnchors = ["metatypes.xml#heritage"];
        string[] authorityAnchors = ["settings.xml#test"];
        var chosen = Option("chosen", CharacterCreationQualityType.Positive, 5) with { SourceAnchorIds = optionAnchors };
        chosen = chosen with { OptionDigest = CharacterCreationQualitiesRules.ComputeOptionDigest(chosen) };
        var other = Option("unused", CharacterCreationQualityType.Positive, 3);
        CharacterCreationQualityCatalogOption[] options = [chosen, other];
        var grant = new CharacterCreationGrantedQuality("heritage", Guid.NewGuid(), "heritage", "Heritage",
            CharacterCreationQualityType.Negative, 1, -3, false, true, true, "Heritage", grantAnchors, "");
        grant = grant with { GrantDigest = CharacterCreationQualitiesRules.ComputeGrantDigest(grant) };
        var authority = Authority(options) with
        { GrantedQualities = [grant], SourceAnchorIds = authorityAnchors, CostPolicy = new(2, true, true) };
        authority = authority with { AuthorityDigest = CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority) };
        var binding = Binding(authority);
        string expected = JsonSerializer.Serialize(CharacterCreationQualitiesRules.EvaluateCompletion(
            new(binding, authority, ["chosen"]), 1));
        string[] selections = ["chosen"];
        var result = CharacterCreationQualitiesRules.EvaluateCompletionFromEmpty(new(binding, authority, selections), () =>
        {
            optionAnchors[0] = "changed-option";
            grantAnchors[0] = "changed-grant";
            authorityAnchors[0] = "changed-authority";
            options[1] = other with { KarmaCost = 999 };
            selections[0] = "missing";
            return 1;
        });
        Assert.IsNotNull(result);
        Assert.AreEqual(expected, JsonSerializer.Serialize(result));
        int attributeCalls = 0;
        Assert.IsNull(CharacterCreationQualitiesRules.EvaluateCompletionFromEmpty(new(binding, authority, ["chosen"]),
            () => { attributeCalls++; return 0; }));
        Assert.AreEqual(0, attributeCalls);

        // A valid changed unused row still requires a fresh full-authority digest.
        optionAnchors[0] = "qualities.xml#chosen";
        grantAnchors[0] = "metatypes.xml#heritage";
        authorityAnchors[0] = "settings.xml#test";
        var unusedChanged = other with { SourceAnchorIds = ["changed-unused-source"] };
        options[1] = unusedChanged with { OptionDigest = CharacterCreationQualitiesRules.ComputeOptionDigest(unusedChanged) };
        Assert.IsNull(CharacterCreationQualitiesRules.EvaluateCompletionFromEmpty(new(binding, authority, ["chosen"]),
            () => { attributeCalls++; return 0; }));
        Assert.AreEqual(0, attributeCalls);
        var refreshed = authority with { AuthorityDigest = CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority) };
        var next = CharacterCreationQualitiesRules.EvaluateCompletionFromEmpty(new(Binding(refreshed), refreshed, ["chosen"]), () => 1);
        Assert.IsNotNull(next);
        Assert.AreEqual(0, next.Blockers.Count);
        Assert.AreEqual(refreshed.AuthorityDigest, next.AuthorityDigest);
        Assert.AreNotEqual(result.AuthorityDigest, next.AuthorityDigest);
        Assert.AreEqual(expected, JsonSerializer.Serialize(result));
        string nextJson = JsonSerializer.Serialize(next);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<string>)next.Selections[0].SourceAnchorIds)[0] = "changed-output");
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<string>)next.GrantedQualities[0].SourceAnchorIds)[0] = "changed-output");
        ((IList<CharacterCreationQualitySelection>)next.Selections)[0] = next.Selections[0] with { KarmaCost = 999 };
        ((IList<CharacterCreationGrantedQuality>)next.GrantedQualities)[0] = next.GrantedQualities[0] with { KarmaCost = -999 };
        Assert.AreEqual(nextJson, JsonSerializer.Serialize(CharacterCreationQualitiesRules.EvaluateCompletionFromEmpty(
            new(Binding(refreshed), refreshed, ["chosen"]), () => 1)));
    }

    [TestMethod]
    public void Completion_from_empty_requires_the_empty_baseline_before_attributes_and_proposed_selections()
    {
        var authority = Authority(Option("negative", CharacterCreationQualityType.Negative, -10));
        var grant = new CharacterCreationGrantedQuality("heritage", Guid.NewGuid(), "heritage", "Heritage",
            CharacterCreationQualityType.Positive, 1, 30, false, false, true, "Heritage", ["metatypes.xml#heritage"], "");
        grant = grant with { GrantDigest = CharacterCreationQualitiesRules.ComputeGrantDigest(grant) };
        authority = authority with { GrantedQualities = [grant] };
        authority = authority with { AuthorityDigest = CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority) };
        var proposal = new CharacterCreationQualitiesInput(Binding(authority), authority, ["negative"]);
        Assert.AreEqual(0, CharacterCreationQualitiesRules.EvaluateCompletion(proposal, 0).Blockers.Count);
        int attributeCalls = 0;
        Assert.IsNull(CharacterCreationQualitiesRules.EvaluateCompletionFromEmpty(proposal,
            () => { attributeCalls++; return 0; }));
        Assert.AreEqual(0, attributeCalls, "A proposal cannot repair the baseline to admit Attributes.");
    }

    [TestMethod]
    public void Completion_from_empty_reads_catalog_once_and_stops_on_attribute_refusal_or_cancellation()
    {
        var authority = Authority(Option("chosen", CharacterCreationQualityType.Positive, 5),
            Option("unused", CharacterCreationQualityType.Positive, 3));
        var options = new ObservedList<CharacterCreationQualityCatalogOption>(authority.Options, () => { });
        authority = authority with { Options = options };
        var proposal = new CharacterCreationQualitiesInput(Binding(authority), authority, ["chosen"]);
        int attributeCalls = 0;
        var result = CharacterCreationQualitiesRules.EvaluateCompletionFromEmpty(proposal,
            () => { attributeCalls++; return 7; });
        Assert.AreEqual(1, options.Enumerations);
        Assert.AreEqual(1, attributeCalls);
        Assert.AreEqual(JsonSerializer.Serialize(CharacterCreationQualitiesRules.EvaluateCompletion(proposal, 7)),
            JsonSerializer.Serialize(result));
        Assert.IsNull(CharacterCreationQualitiesRules.EvaluateCompletionFromEmpty(proposal with { SelectedOptionIds = ["missing"] },
            () => { attributeCalls++; return null; }));
        Assert.AreEqual(2, attributeCalls);
        Assert.ThrowsExactly<OperationCanceledException>(() => CharacterCreationQualitiesRules.EvaluateCompletionFromEmpty(
            proposal, () => { attributeCalls++; return 0; }, new CancellationToken(true)));
        using var duringCopy = new CancellationTokenSource();
        var canceled = authority with
        { Options = new ObservedList<CharacterCreationQualityCatalogOption>(authority.Options, duringCopy.Cancel) };
        Assert.ThrowsExactly<OperationCanceledException>(() => CharacterCreationQualitiesRules.EvaluateCompletionFromEmpty(
            proposal with { Authority = canceled }, () => { attributeCalls++; return 0; }, duringCopy.Token));
        Assert.AreEqual(2, attributeCalls);
        foreach (int? cost in new int?[] { 0, null })
        {
            using var duringAttributes = new CancellationTokenSource();
            Assert.ThrowsExactly<OperationCanceledException>(() => CharacterCreationQualitiesRules.EvaluateCompletionFromEmpty(
                proposal, () => { duringAttributes.Cancel(); return cost; }, duringAttributes.Token));
        }
        Assert.ThrowsExactly<InvalidOperationException>(() => CharacterCreationQualitiesRules.EvaluateCompletionFromEmpty(
            proposal, () => throw new InvalidOperationException("attribute preview failed")));
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Addition_batch_preserves_individual_quotes_budgets_blockers_and_digests(string method)
    {
        var disabled = Option("disabled", CharacterCreationQualityType.Positive, 3) with
        { IsSelectable = false, EligibilityIsExact = false, DisableReasonKey = "requires-choice" };
        disabled = disabled with { OptionDigest = CharacterCreationQualitiesRules.ComputeOptionDigest(disabled) };
        var authority = Authority(
            Option("positive", CharacterCreationQualityType.Positive, 5),
            Option("expensive", CharacterCreationQualityType.Positive, 30),
            Option("negative", CharacterCreationQualityType.Negative, -10),
            Option("meta-positive", CharacterCreationQualityType.Positive, 5, true),
            Option("meta-negative", CharacterCreationQualityType.Negative, -5, true), disabled);
        string[] additions = ["positive", "expensive", "negative", "meta-positive", "meta-negative", "disabled", "missing"];
        foreach (var policy in new CharacterCreationQualityCostPolicy?[] { null, new(2, true, true) })
        foreach (int karma in new[] { 0, 25, 100 })
        foreach (string[] selected in new string[][] { [], ["positive"], ["meta-positive"], ["positive", "positive"] })
        {
            var current = authority with { CostPolicy = policy };
            current = current with { AuthorityDigest = CharacterCreationQualitiesRules.ComputeAuthorityDigest(current) };
            var binding = Binding(current, karma) with { BuildMethod = method };
            AssertAdditionQuotesEqual(new(binding, current, selected), additions);
        }
        var ready = new CharacterCreationQualitiesInput(Binding(authority), authority, []);
        Assert.IsTrue(CharacterCreationQualitiesRules.EvaluateAdditions(ready, ["positive"])[0].CanConfirm);
        Assert.IsFalse(CharacterCreationQualitiesRules.EvaluateAdditions(ready, ["expensive"])[0].CanConfirm);
        Assert.AreEqual(0, CharacterCreationQualitiesRules.EvaluateAdditions(ready, []).Count);
    }

    [TestMethod]
    public void Addition_batch_rejects_stale_binding_and_tampered_unselected_authority()
    {
        var chosen = Option("chosen", CharacterCreationQualityType.Positive, 5);
        var other = Option("other", CharacterCreationQualityType.Positive, 3);
        var authority = Authority(chosen, other);
        var binding = Binding(authority);
        CharacterCreationQualitiesInput[] invalid =
        [
            new(binding with { SavedRevision = binding.SavedRevision - 1 }, authority, []),
            new(binding with { AuthorityDigest = Digest('f') }, authority, []),
            new(binding with { CharacterCreated = true }, authority, []),
            new(binding, authority with { Options = [chosen, other with { KarmaCost = 1 }] }, []),
            new(binding, authority with { Options = [chosen, other, other] }, []),
            new(binding, authority with { Blockers = ["source-unavailable"] }, [])
        ];
        foreach (var input in invalid)
        {
            AssertAdditionQuotesEqual(input, ["chosen"]);
            Assert.IsFalse(CharacterCreationQualitiesRules.EvaluateAdditions(input, ["chosen"])[0].CanConfirm);
        }
    }

    [TestMethod]
    public void Addition_batch_owns_nested_snapshots_and_revalidates_the_next_call()
    {
        string[] optionAnchors = ["qualities.xml#chosen"];
        string[] grantAnchors = ["metatypes.xml#heritage"];
        string[] authorityAnchors = ["settings.xml#test"];
        var option = Option("chosen", CharacterCreationQualityType.Positive, 5) with { SourceAnchorIds = optionAnchors };
        option = option with { OptionDigest = CharacterCreationQualitiesRules.ComputeOptionDigest(option) };
        var grant = new CharacterCreationGrantedQuality("heritage", Guid.NewGuid(), "heritage", "Heritage",
            CharacterCreationQualityType.Negative, 1, -3, false, true, true, "Heritage", grantAnchors, "");
        grant = grant with { GrantDigest = CharacterCreationQualitiesRules.ComputeGrantDigest(grant) };
        var authority = Authority(option) with
        { GrantedQualities = [grant], SourceAnchorIds = authorityAnchors, CostPolicy = new(2, true, true) };
        authority = authority with { AuthorityDigest = CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority) };
        var input = new CharacterCreationQualitiesInput(Binding(authority), authority, []);
        AssertAdditionQuotesEqual(input, ["chosen"]);
        var result = CharacterCreationQualitiesRules.EvaluateAdditions(input, ["chosen"]);
        Assert.IsTrue(result[0].CanConfirm);
        string before = JsonSerializer.Serialize(result);
        optionAnchors[0] = "forged-option";
        grantAnchors[0] = "forged-grant";
        authorityAnchors[0] = "forged-authority";
        Assert.AreEqual(before, JsonSerializer.Serialize(result), "No quote may retain caller-owned nested lists.");
        Assert.IsFalse(CharacterCreationQualitiesRules.EvaluateAdditions(input, ["chosen"])[0].CanConfirm,
            "A previous batch must not authorize changed source bytes.");
    }

    [TestMethod]
    public void Addition_batch_supports_cancellation_and_rejects_oversized_inputs()
    {
        var authority = Authority(Option("chosen", CharacterCreationQualityType.Positive, 5));
        var input = new CharacterCreationQualitiesInput(Binding(authority), authority, []);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            CharacterCreationQualitiesRules.EvaluateAdditions(input, ["chosen"], cancellation.Token));
        using var duringCopy = new CancellationTokenSource();
        var additions = new ObservedList<string>(["chosen"], duringCopy.Cancel);
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            CharacterCreationQualitiesRules.EvaluateAdditions(input, additions, duringCopy.Token));
        Assert.ThrowsExactly<ArgumentException>(() =>
            CharacterCreationQualitiesRules.EvaluateAdditions(input, new string[65_537]));
        Assert.ThrowsExactly<ArgumentException>(() => CharacterCreationQualitiesRules.EvaluateAdditions(
            input with { SelectedOptionIds = new string[65_537] }, ["chosen"]));
        Assert.ThrowsExactly<ArgumentException>(() => CharacterCreationQualitiesRules.EvaluateAdditions(
            input with { Authority = authority with { Options = new CharacterCreationQualityCatalogOption[65_537] } }, ["chosen"]));
    }

    [TestMethod]
    public void Addition_batch_reads_caller_catalog_once_and_reduces_catalog_quote_work()
    {
        var authority = Authority(Enumerable.Range(0, 256)
            .Select(index => Option("option-" + index, CharacterCreationQualityType.Positive, index % 30)).ToArray());
        var options = new ObservedList<CharacterCreationQualityCatalogOption>(authority.Options, () => { });
        authority = authority with { Options = options };
        var input = new CharacterCreationQualitiesInput(Binding(authority), authority, []);
        var additions = authority.Options.Select(option => option.OptionId).ToArray();
        _ = CharacterCreationQualitiesRules.Evaluate(input);
        _ = CharacterCreationQualitiesRules.EvaluateAdditions(input, additions);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var individual = additions.Select(id => CharacterCreationQualitiesRules.Evaluate(input with { SelectedOptionIds = [id] })).ToArray();
        double individualMs = timer.Elapsed.TotalMilliseconds;
        long individualBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        options.Enumerations = 0;
        before = GC.GetAllocatedBytesForCurrentThread();
        timer.Restart();
        var batch = CharacterCreationQualitiesRules.EvaluateAdditions(input, additions);
        double batchMs = timer.Elapsed.TotalMilliseconds;
        long batchBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(1, options.Enumerations, "Copy caller data once; never reuse it per quote.");
        Assert.AreEqual(JsonSerializer.Serialize(individual), JsonSerializer.Serialize(batch));
        Assert.IsLessThan(individualBytes / 4, batchBytes, "Shared catalog validation must not allocate once per option.");
        Console.WriteLine($"quality-batch synthetic options={additions.Length}: individual={individualMs:F2}ms/{individualBytes}B; batch={batchMs:F2}ms/{batchBytes}B");
    }

    private static void AssertAdditionQuotesEqual(CharacterCreationQualitiesInput input, string[] additions)
    {
        var batch = CharacterCreationQualitiesRules.EvaluateAdditions(input, additions);
        Assert.AreEqual(additions.Length, batch.Count);
        for (int index = 0; index < additions.Length; index++)
        {
            var expected = CharacterCreationQualitiesRules.Evaluate(input with
            { SelectedOptionIds = [.. input.SelectedOptionIds, additions[index]] });
            Assert.AreEqual(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(batch[index]), additions[index]);
        }
    }

    private sealed class ObservedList<T>(IReadOnlyList<T> values, Action onRead) : IReadOnlyList<T>
    {
        public int Enumerations { get; set; }
        public int Count => values.Count;
        public T this[int index] => values[index];
        public IEnumerator<T> GetEnumerator()
        {
            Enumerations++;
            foreach (T item in values) { onRead(); yield return item; }
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [TestMethod]
    public void Free_quality_allowances_are_rounded_after_summing_and_before_caps()
    {
        CharacterCreationQualityCostItem[] items = [new(20, true, true, false), new(-20, true, true, false),
            new(3, false, true, false), new(-3, false, true, false)];
        Assert.IsTrue(CharacterCreationQualityCostRules.TryCalculate(new(2, true, true), 25, items, 3,
            0.2m + 0.3m, -0.2m - 0.3m, out var result));
        Assert.AreEqual(59, result.PositiveLimitKarma); // 40+3-1=42; +17 excess.
        Assert.AreEqual(65, result.PositiveKarmaSpent); // Exempt six added afterwards.
        Assert.AreEqual(25, result.NegativeLimitKarma);
        Assert.AreEqual(31, result.NegativeKarmaGranted);
        Assert.AreEqual(34, result.NetKarmaSpent);
        Assert.IsTrue(CharacterCreationQualityCostRules.TryCalculate(new(2, false, false), 25,
            [new(-5, true, true, false)], 0, 0m, -0.6m, out var fractional));
        Assert.AreEqual(9, fractional.NegativeLimitKarma); // Unscaled allowance rounds to -1.
        Assert.AreEqual(8, fractional.NegativeKarmaGranted); // -1.2 rounds to -2, not -1.
        Assert.IsFalse(CharacterCreationQualityCostRules.TryCalculate(new(2, false, false), 25,
            [], 0, decimal.MaxValue, 0m, out _));
    }

    [TestMethod]
    public void Free_quality_offsets_preserve_signed_costs_instead_of_clamping_leftovers()
    {
        Assert.IsTrue(CharacterCreationQualityCostRules.TryCalculate(new(1, false, false), 25,
            [], 0, 5m, -10m, out var result));
        Assert.AreEqual(-5, result.PositiveKarmaSpent);
        Assert.AreEqual(-10, result.NegativeKarmaGranted);
        Assert.AreEqual(5, result.NetKarmaSpent);
    }

    [TestMethod]
    public void Contact_points_round_every_fraction_away_from_zero_and_reject_overflow()
    {
        foreach (var (discount, minimum, expected) in new[] { (0.1m, 0m, 5), (-0.9m, 0m, 4), (-4m, 0.1m, 3), (0m, 0m, 4) })
        {
            Assert.IsTrue(CharacterCreationContactCostRules.TryCalculate(2, 2, false, false, false, discount, minimum, out int cost));
            Assert.AreEqual(expected, cost);
        }
        Assert.IsTrue(CharacterCreationContactCostRules.TryCalculate(2, 2, true, true, true, decimal.MaxValue, decimal.MaxValue, out int free));
        Assert.AreEqual(0, free);
        Assert.IsFalse(CharacterCreationContactCostRules.TryCalculate(2, 2, false, false, false, decimal.MaxValue, 0, out _));
        Assert.IsFalse(CharacterCreationContactCostRules.TryCalculate(0, 2, false, false, false, 0, 0, out _));
        Assert.IsFalse(CharacterCreationContactCostRules.TryCalculate(2, 2, false, false, false, -4.1m, -3m, out _));
    }

    [TestMethod]
    public void Group_contacts_enter_shared_positive_cap_before_excess_without_quality_multiplier()
    {
        CharacterCreationQualityCostItem[] items = [new(10, true, true, false), new(2, false, true, false), new(-2, true, true, false)];
        Assert.IsTrue(CharacterCreationQualityCostRules.TryCalculate(new(2, true, false), 25, items, 10, out var costs));
        Assert.AreEqual(35, costs.PositiveLimitKarma); // 20+10 + five excess.
        Assert.AreEqual(39, costs.PositiveKarmaSpent); // Plus cap-exempt four.
        Assert.AreEqual(4, costs.NegativeKarmaGranted);
        Assert.AreEqual(35, costs.NetKarmaSpent);
        Assert.IsFalse(CharacterCreationQualityCostRules.TryCalculate(new(1, false, false), 25, items, -1, out _));
        Assert.IsFalse(CharacterCreationQualityCostRules.TryCalculate(new(1, false, false), 25, items, int.MaxValue, out _));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(2)]
    public void Quality_option_digest_preserves_canonical_bytes_for_every_field_and_nullable_shape(int? arms)
    {
        var option = Option("digest-option", CharacterCreationQualityType.Positive, 7) with { ResolvedArmCount = arms };
        option = option with { OptionDigest = CharacterCreationQualitiesRules.ComputeOptionDigest(option) };
        var baseline = System.Text.Json.JsonSerializer.SerializeToElement(option);
        // Exercise every serialized property independently. A future added field
        // must not silently disappear from the specialized canonical writer.
        foreach (var property in baseline.EnumerateObject())
        {
            var changed = System.Text.Json.Nodes.JsonNode.Parse(baseline.GetRawText())!.AsObject();
            changed[property.Name] = property.Value.ValueKind switch
            {
                System.Text.Json.JsonValueKind.True => System.Text.Json.Nodes.JsonValue.Create(false),
                System.Text.Json.JsonValueKind.False => System.Text.Json.Nodes.JsonValue.Create(true),
                System.Text.Json.JsonValueKind.Number => System.Text.Json.Nodes.JsonValue.Create(-123),
                System.Text.Json.JsonValueKind.Array => new System.Text.Json.Nodes.JsonArray("b", "a", "ä<&\"\\\n"),
                _ => System.Text.Json.Nodes.JsonValue.Create(property.Name == nameof(option.SourceId)
                    ? "beacfaaa-1234-5678-9012-ffffffffffff" : "ä español 日本語 😀 <xml>&\"\\\n\t\u2028")
            };
            var value = System.Text.Json.JsonSerializer.Deserialize<CharacterCreationQualityCatalogOption>(changed.ToJsonString())!;
            Assert.AreEqual(ReferenceOptionDigest(value), CharacterCreationQualitiesRules.ComputeOptionDigest(value), property.Name);
            if (property.Name != nameof(option.OptionDigest))
                Assert.AreNotEqual(option.OptionDigest, CharacterCreationQualitiesRules.ComputeOptionDigest(value), property.Name);

            if (property.Value.ValueKind is System.Text.Json.JsonValueKind.String
                or System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Array
                && property.Name != nameof(option.SourceId))
            {
                changed[property.Name] = null;
                value = System.Text.Json.JsonSerializer.Deserialize<CharacterCreationQualityCatalogOption>(changed.ToJsonString())!;
                Assert.AreEqual(ReferenceOptionDigest(value), CharacterCreationQualitiesRules.ComputeOptionDigest(value), "null " + property.Name);
            }
        }
        Assert.AreEqual(ReferenceOptionDigest(option), option.OptionDigest);
    }

    [TestMethod]
    public void Quality_option_digest_does_not_cache_a_mutable_anchor_collection()
    {
        string[] anchors = ["first", "second"];
        var option = Option("mutable-anchors", CharacterCreationQualityType.Negative, -7)
            with { SourceAnchorIds = anchors };
        string before = CharacterCreationQualitiesRules.ComputeOptionDigest(option);
        anchors[1] = "changed";
        string after = CharacterCreationQualitiesRules.ComputeOptionDigest(option);
        Assert.AreNotEqual(before, after);
        Assert.AreEqual(ReferenceOptionDigest(option), after);
    }

    [TestMethod]
    public void Karma_quality_catalog_digest_matches_historical_canonical_bytes_including_nested_fields()
    {
        var policy = new CharacterCreationKarmaQualitiesPolicy(CharacterCreationKarmaQualitiesPolicy.SchemaV1,
            "profile", "profile-digest", "source-digest", 25, false, true, 10,
            new(2, true, false), ["profile-anchor"], "policy-digest");
        var catalog = new CharacterCreationKarmaQualitiesCatalog(CharacterCreationKarmaQualitiesCatalog.SchemaV1,
            policy, [Option("first", CharacterCreationQualityType.Positive, 5),
                Option("second", CharacterCreationQualityType.Negative, -7)], "ignored");
        var root = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(catalog))!.AsObject();
        string original = CharacterCreationKarmaQualitiesCatalogAuthority.ComputeDigest(catalog);
        AssertEquivalent(catalog);
        int checkedFields = 0;
        Visit(root, "");
        Assert.IsTrue(checkedFields > 50, "Must include the policy, costs and every nested option field.");

        void Visit(System.Text.Json.Nodes.JsonNode node, string path)
        {
            if (node is System.Text.Json.Nodes.JsonObject obj)
            {
                foreach (var entry in obj.ToArray())
                {
                    string key = entry.Key;
                    string childPath = path + "/" + key;
                    if (entry.Value is System.Text.Json.Nodes.JsonObject or System.Text.Json.Nodes.JsonArray)
                        Visit(entry.Value, childPath);
                    else
                    {
                        var value = entry.Value is null ? default : JsonSerializer.SerializeToElement(entry.Value);
                        obj[key] = value.ValueKind switch
                        {
                            JsonValueKind.True => System.Text.Json.Nodes.JsonValue.Create(false),
                            JsonValueKind.False => System.Text.Json.Nodes.JsonValue.Create(true),
                            JsonValueKind.Number => System.Text.Json.Nodes.JsonValue.Create(value.GetDecimal() + 1),
                            _ => System.Text.Json.Nodes.JsonValue.Create(key == "SourceId"
                                ? "beacfaaa-1234-5678-9012-ffffffffffff" : "ä español 日本語 😀 <xml>&\"\\\n\t\u2028")
                        };
                        var changed = root.Deserialize<CharacterCreationKarmaQualitiesCatalog>()!;
                        AssertEquivalent(changed);
                        if (childPath != "/CatalogDigest")
                            Assert.AreNotEqual(original, CharacterCreationKarmaQualitiesCatalogAuthority.ComputeDigest(changed), childPath);
                        checkedFields++;
                        obj[key] = entry.Value;
                    }
                    if (entry.Value is null or System.Text.Json.Nodes.JsonObject or System.Text.Json.Nodes.JsonArray
                        || entry.Value.GetValueKind() == JsonValueKind.String && key != "SourceId")
                    {
                        obj[key] = null;
                        AssertEquivalent(root.Deserialize<CharacterCreationKarmaQualitiesCatalog>()!);
                        obj[key] = entry.Value;
                    }
                }
            }
            else if (node is System.Text.Json.Nodes.JsonArray array)
            {
                for (int index = 0; index < array.Count; index++)
                {
                    if (array[index] is System.Text.Json.Nodes.JsonObject child) Visit(child, path + "/" + index);
                    else
                    {
                        var old = array[index];
                        array[index] = "changed-anchor";
                        AssertEquivalent(root.Deserialize<CharacterCreationKarmaQualitiesCatalog>()!);
                        Assert.AreNotEqual(original, CharacterCreationKarmaQualitiesCatalogAuthority.ComputeDigest(
                            root.Deserialize<CharacterCreationKarmaQualitiesCatalog>()!), path);
                        array[index] = old;
                    }
                }
            }
        }

        static void AssertEquivalent(CharacterCreationKarmaQualitiesCatalog value)
            => Assert.AreEqual(ReferenceCanonicalDigest(value with { CatalogDigest = string.Empty }),
                CharacterCreationKarmaQualitiesCatalogAuthority.ComputeDigest(value));
    }

    [TestMethod]
    public void Karma_quality_catalog_digest_preserves_order_and_observes_mutable_collections()
    {
        string[] anchors = ["first", "second"];
        CharacterCreationQualityCatalogOption[] options =
            [Option("first", CharacterCreationQualityType.Positive, 5) with { SourceAnchorIds = anchors },
                Option("second", CharacterCreationQualityType.Negative, -7)];
        var policy = new CharacterCreationKarmaQualitiesPolicy(CharacterCreationKarmaQualitiesPolicy.SchemaV1,
            "profile", "profile-digest", "source-digest", 25, false, false, 0,
            CharacterCreationQualityCostPolicy.Default, ["profile-anchor"], "policy-digest");
        var catalog = new CharacterCreationKarmaQualitiesCatalog(CharacterCreationKarmaQualitiesCatalog.SchemaV1,
            policy, options, "ignored");
        string before = CharacterCreationKarmaQualitiesCatalogAuthority.ComputeDigest(catalog);
        anchors[1] = "changed";
        string changed = CharacterCreationKarmaQualitiesCatalogAuthority.ComputeDigest(catalog);
        Assert.AreNotEqual(before, changed);
        Assert.AreEqual(ReferenceCanonicalDigest(catalog with { CatalogDigest = string.Empty }), changed);
        Array.Reverse(options);
        string reversed = CharacterCreationKarmaQualitiesCatalogAuthority.ComputeDigest(catalog);
        Assert.AreNotEqual(changed, reversed);
        Assert.AreEqual(ReferenceCanonicalDigest(catalog with { CatalogDigest = string.Empty }), reversed);
        options[0] = null!;
        Assert.AreEqual(ReferenceCanonicalDigest(catalog with { CatalogDigest = string.Empty }),
            CharacterCreationKarmaQualitiesCatalogAuthority.ComputeDigest(catalog));
        catalog = catalog with { Options = [] };
        Assert.AreEqual(ReferenceCanonicalDigest(catalog with { CatalogDigest = string.Empty }),
            CharacterCreationKarmaQualitiesCatalogAuthority.ComputeDigest(catalog));
    }

    [TestMethod]
    public void Magic_digest_preserves_historical_scalar_tokens_escaping_and_property_order()
    {
        string[] documents =
        [
            "null", "true", "false", "[]", "{}",
            """{"z":[1.00,-0,1e+42,1E-42,18446744073709551615],"a":null}""",
            """{"z":"ä español 日本語 😀 <xml>&\"\\\n\t\u2028","a":{"z":false,"a":true}}""",
            """{"a":"\u0061\u003C\/","A":"a</","z":[null,"",{},[]]}"""
        ];
        foreach (string json in documents)
        {
            using JsonDocument document = JsonDocument.Parse(json);
            Assert.AreEqual(ReferenceCanonicalDigest(document.RootElement),
                CharacterCreationMagicResonanceDigest.Compute(document.RootElement), json);
        }
        foreach (string json in new[] { """{"value":"\uD800"}""", """{"\uDC00":1}""" })
        {
            using JsonDocument invalid = JsonDocument.Parse(json);
            Assert.ThrowsExactly<JsonException>(() => ReferenceCanonicalDigest(invalid.RootElement));
            Assert.ThrowsExactly<JsonException>(() => CharacterCreationMagicResonanceDigest.Compute(invalid.RootElement));
        }
        Assert.AreEqual(ReferenceCanonicalDigest("after invalid input"),
            CharacterCreationMagicResonanceDigest.Compute("after invalid input"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Pooled_creation_digest_reads_changed_collections_without_reusing_previous_state(bool magic)
    {
        string[] anchors = ["first", "second"];
        var authority = Authority(Option("pooled", CharacterCreationQualityType.Positive, 5))
            with { SourceAnchorIds = anchors, AuthorityDigest = string.Empty };
        string Compute() => magic ? CharacterCreationMagicResonanceDigest.Compute(authority)
            : CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority);
        string original = Compute();
        anchors[1] = "changed ä <source>&";
        string changed = Compute();
        Assert.AreNotEqual(original, changed);
        Assert.AreEqual(ReferenceCanonicalDigest(authority), changed);
        anchors[1] = "second";
        Assert.AreEqual(original, Compute());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Pooled_creation_digest_preserves_large_catalog_bytes_with_less_temporary_allocation(bool magic)
    {
        string xml = "<quality>" + string.Concat(Enumerable.Repeat("ä 日本語 😀 <bonus>&\"\\\n", 400)) + "</quality>";
        var option = Option("large", CharacterCreationQualityType.Positive, 5) with { SourceNodeXml = xml };
        Assert.AreEqual(ReferenceOptionDigest(option), CharacterCreationQualitiesRules.ComputeOptionDigest(option));
        var authority = Authority(Enumerable.Range(0, 24)
            .Select(index => option with { OptionId = "option-" + index }).ToArray())
            with { AuthorityDigest = string.Empty };
        string Compute() => magic ? CharacterCreationMagicResonanceDigest.Compute(authority)
            : CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority);
        // Warm both implementations, then compare allocations, not elapsed time.
        // The oracle deliberately retains the historical whole-output buffer.
        string expected = ReferenceCanonicalDigest(authority);
        Assert.AreEqual(expected, Compute());
        long start = GC.GetAllocatedBytesForCurrentThread();
        string reference = ReferenceCanonicalDigest(authority);
        long historicalBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        string actual = Compute();
        long pooledBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.AreEqual(reference, actual);
        Assert.IsTrue(pooledBytes < historicalBytes * 0.8,
            $"Expected fewer temporary allocations for a large catalog: pooled={pooledBytes}, historical={historicalBytes}.");
        Console.WriteLine($"Creation digest allocation: magic={magic}, pooled={pooledBytes}, historical={historicalBytes}");
    }

    private static string ReferenceOptionDigest(CharacterCreationQualityCatalogOption option)
        => ReferenceCanonicalDigest(option with { OptionDigest = string.Empty });

    [TestMethod]
    public void Quality_authority_and_state_digests_preserve_all_canonical_fields()
    {
        foreach (string? text in new[] { null, "", "Zoë 東京 😀 <>&\"\\\r\n\t", "\ud800" })
        foreach (bool optional in new[] { false, true })
        {
            var option = Option("first", (CharacterCreationQualityType)7, -3) with
            {
                Name = text!, SourceNodeXml = text!, FollowUpChoiceId = text,
                SourceAnchorIds = ["second", text!, "first"], ResolvedArmCount = optional ? 4 : null
            };
            var authority = Authority(option, option with { OptionId = "second" }, null!) with
            {
                Schema = text!, RulesetId = text!, SettingsProfileId = text!,
                QualityKarmaLimit = -9, MayExceedPositiveQualityLimit = true,
                MayExceedNegativeQualityLimit = true, MetagenicLimit = 17,
                SourceDigest = text!, ProfileDigest = text!, GmPolicyDigest = text!, RuntimeDigest = text!,
                IsAuthoritative = false, Blockers = ["z", text!, "a"], SourceAnchorIds = [text!, "z", "a"],
                CostPolicy = optional ? new(2, true, true) : null,
                GrantedQualities = [new("grant", option.SourceId, text!, text!, (CharacterCreationQualityType)7,
                    2, -3, true, false, true, text!, [text!], "retained-grant-digest"), null!]
            };
            AssertQualityDigests(authority);
            AssertQualityDigests(authority with { Options = null!, GrantedQualities = null!,
                Blockers = null!, SourceAnchorIds = null! });
        }
    }

    [TestMethod]
    public void Quality_authority_and_state_digests_observe_nested_mutation_and_order()
    {
        var first = Option("first", CharacterCreationQualityType.Positive, 3);
        CharacterCreationQualityCatalogOption[] options = [first, first with { OptionId = "second" }];
        string[] anchors = ["a", "b"];
        var authority = Authority(options) with { SourceAnchorIds = anchors };
        string before = CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority);
        options[0] = first with { OptionDigest = "changed embedded digest", SourceNodeXml = "<changed />" };
        Assert.AreNotEqual(before, CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority));
        AssertQualityDigests(authority);
        before = CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority);
        Array.Reverse(options);
        Assert.AreNotEqual(before, CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority));
        AssertQualityDigests(authority);
        before = CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority);
        Array.Reverse(anchors);
        Assert.AreNotEqual(before, CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority));
        AssertQualityDigests(authority);
        Parallel.For(0, 8, _ => AssertQualityDigests(authority));
    }

    [TestMethod]
    public void Quality_authority_and_state_hashing_avoid_catalog_DOM_allocations()
    {
        var option = Option("large", CharacterCreationQualityType.Positive, 3) with
        { SourceNodeXml = new string('x', 12_000) + "é😀<>&\"" };
        var authority = Authority(Enumerable.Range(0, 160)
            .Select(index => option with { OptionId = index.ToString() }).ToArray());
        var state = DigestState(authority);
        Check(() => ReferenceCanonicalDigest(authority with { AuthorityDigest = string.Empty }),
            () => CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority));
        Check(() => ReferenceCanonicalDigest(state with { SnapshotDigest = string.Empty }),
            () => CharacterCreationQualitiesRules.ComputeStateDigest(state));
        static void Check(Func<string> reference, Func<string> current)
        {
            Assert.AreEqual(reference(), current());
            long start = GC.GetAllocatedBytesForCurrentThread();
            string expected = reference();
            long baseline = GC.GetAllocatedBytesForCurrentThread() - start;
            start = GC.GetAllocatedBytesForCurrentThread();
            string actual = current();
            long measured = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.AreEqual(expected, actual);
            Console.WriteLine($"Quality catalog digest allocation: direct={measured}; DOM={baseline}");
            Assert.IsTrue(measured < 128_000 && measured < baseline / 4,
                $"Catalog hashing still allocates a full DOM: {measured} bytes versus {baseline}.");
        }
    }

    private static void AssertQualityDigests(CharacterCreationQualitiesAuthority authority)
    {
        Assert.AreEqual(ReferenceCanonicalDigest(authority with { AuthorityDigest = string.Empty }),
            CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority));
        var state = DigestState(authority);
        Assert.AreEqual(ReferenceCanonicalDigest(state with { SnapshotDigest = string.Empty }),
            CharacterCreationQualitiesRules.ComputeStateDigest(state));
        Assert.AreEqual(ReferenceCanonicalDigest(state with { Authority = null!, SnapshotDigest = string.Empty }),
            CharacterCreationQualitiesRules.ComputeStateDigest(state with { Authority = null! }));
    }

    private static CharacterCreationQualitiesState DigestState(CharacterCreationQualitiesAuthority authority)
        => new(CharacterCreationQualitiesSchemas.StateV1, Binding(authority), authority,
            null, null, null, null!, ["z", "a"], true, "ignored-state-digest");

    private static string ReferenceCanonicalDigest<T>(T value)
    {
        var root = JsonSerializer.SerializeToElement(value);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) WriteCanonical(root, writer);
        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(buffer.WrittenSpan));

        static void WriteCanonical(JsonElement value, Utf8JsonWriter writer)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject();
                    foreach (var property in value.EnumerateObject().OrderBy(item => item.Name, StringComparer.Ordinal))
                    {
                        writer.WritePropertyName(property.Name);
                        WriteCanonical(property.Value, writer);
                    }
                    writer.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    foreach (var item in value.EnumerateArray()) WriteCanonical(item, writer);
                    writer.WriteEndArray();
                    break;
                case JsonValueKind.String:
                    writer.WriteStringValue(value.GetString());
                    break;
                case JsonValueKind.Number:
                    writer.WriteRawValue(value.GetRawText(), skipInputValidation: true);
                    break;
                default:
                    value.WriteTo(writer);
                    break;
            }
        }
    }

    [TestMethod]
    [DataRow(false, false, 30, 40, 104)]
    [DataRow(true, false, 35, 40, 99)]
    [DataRow(false, true, 30, 25, 89)]
    [DataRow(true, true, 35, 25, 84)]
    public void Quality_cost_policy_applies_multiplier_and_excess_before_cap_exempt_purchases(
        bool doublePositive, bool capNegative, int positiveLimit, int negativeLimit, int remaining)
    {
        var exemptPositive = Option("exempt-positive", CharacterCreationQualityType.Positive, 7)
            with { CountsAgainstQualityLimit = false };
        exemptPositive = exemptPositive with { OptionDigest = CharacterCreationQualitiesRules.ComputeOptionDigest(exemptPositive) };
        var exemptNegative = Option("exempt-negative", CharacterCreationQualityType.Negative, -4)
            with { CountsAgainstQualityLimit = false };
        exemptNegative = exemptNegative with { OptionDigest = CharacterCreationQualitiesRules.ComputeOptionDigest(exemptNegative) };
        var authority = Authority(Option("positive", CharacterCreationQualityType.Positive, 15),
            Option("negative", CharacterCreationQualityType.Negative, -20), exemptPositive, exemptNegative)
            with { CostPolicy = new(2, doublePositive, capNegative),
                MayExceedPositiveQualityLimit = true, MayExceedNegativeQualityLimit = true };
        authority = authority with { AuthorityDigest = CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority) };
        var preview = CharacterCreationQualitiesRules.Evaluate(new(Binding(authority, 100), authority,
            authority.Options.Select(option => option.OptionId).ToArray()));
        Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));
        Assert.AreEqual(positiveLimit, preview.PositiveQualityBudget.Used);
        Assert.AreEqual(negativeLimit, preview.NegativeQualityBudget.Used);
        Assert.AreEqual(remaining, preview.KarmaRemaining);
        Assert.AreEqual(15, preview.Selections.Single(item => item.OptionId == "positive").KarmaCost,
            "Legacy source BP must not be scaled in the serialized quality instance.");
    }

    [TestMethod]
    public void Quality_cost_policy_keeps_free_limit_contributions_and_metagenic_balance_separate()
    {
        Assert.IsTrue(CharacterCreationQualityCostRules.TryCalculate(new(2, true, true), 25,
            [new(10, true, false, false), new(6, true, true, true),
             new(-5, true, true, true), new(-30, true, false, false),
             new(80, false, false, false)], out var totals));
        Assert.AreEqual(39, totals.PositiveLimitKarma); // 32 + 7 excess, includes free limit-only quality.
        Assert.AreEqual(25, totals.NegativeLimitKarma);
        Assert.AreEqual(12, totals.PositiveKarmaSpent); // Only actual purchases affect the cost excess.
        Assert.AreEqual(10, totals.NegativeKarmaGranted);
        Assert.AreEqual(2, totals.NetKarmaSpent);
        Assert.AreEqual(6, totals.MetagenicPositiveKarma); // Metagenic balance is source BP, not multiplied.
        Assert.AreEqual(5, totals.MetagenicNegativeKarma);
    }

    [TestMethod]
    public void Quality_cost_policy_rejects_overflow_and_negative_multiplier_without_exceptions()
    {
        Assert.IsFalse(CharacterCreationQualityCostRules.TryCalculate(new(-1, false, false), 25,
            [], out _));
        Assert.IsFalse(CharacterCreationQualityCostRules.TryCalculate(new(int.MaxValue, true, false), 25,
            [new(int.MaxValue, true, true, false), new(int.MaxValue, true, true, false),
             new(int.MaxValue, true, true, false)], out _));
        Assert.IsFalse(CharacterCreationQualityCostRules.TryCalculate(new(1, false, false), 25,
            [new(int.MinValue, true, true, false)], out _));
        Assert.IsTrue(CharacterCreationQualityCostRules.TryCalculate(new(0, true, true), 25,
            [new(6, true, true, true), new(-5, true, true, true)], out var free));
        Assert.AreEqual(0, free.NetKarmaSpent);
        Assert.AreEqual(6, free.MetagenicPositiveKarma);

        var authority = Authority(Option("overflow", CharacterCreationQualityType.Positive, int.MaxValue))
            with { CostPolicy = new(2, false, false) };
        authority = authority with { AuthorityDigest = CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority) };
        var preview = CharacterCreationQualitiesRules.Evaluate(new(Binding(authority), authority, ["overflow"]));
        Assert.IsFalse(preview.CanConfirm);
        CollectionAssert.Contains(preview.Blockers.ToArray(), CharacterCreationQualitiesBlockers.AuthorityUnavailable);
    }

    [TestMethod]
    public void Quality_cost_policy_is_digest_bound_and_does_not_rewrite_historical_v1_authority()
    {
        var historical = Authority(Option("quality", CharacterCreationQualityType.Positive, 10));
        string json = System.Text.Json.JsonSerializer.Serialize(historical);
        Assert.IsFalse(json.Contains("CostPolicy", StringComparison.Ordinal));
        var roundtrip = System.Text.Json.JsonSerializer.Deserialize<CharacterCreationQualitiesAuthority>(json)!;
        Assert.AreEqual(historical.AuthorityDigest, CharacterCreationQualitiesRules.ComputeAuthorityDigest(roundtrip));
        Assert.AreEqual(15, CharacterCreationQualitiesRules.Evaluate(new(Binding(roundtrip), roundtrip, ["quality"])).KarmaRemaining);

        var changed = historical with { CostPolicy = new(2, false, false) };
        Assert.AreNotEqual(historical.AuthorityDigest, CharacterCreationQualitiesRules.ComputeAuthorityDigest(changed));
        var forged = CharacterCreationQualitiesRules.Evaluate(new(Binding(historical), changed, ["quality"]));
        Assert.IsFalse(forged.CanConfirm);
        changed = changed with { AuthorityDigest = CharacterCreationQualitiesRules.ComputeAuthorityDigest(changed) };
        var valid = CharacterCreationQualitiesRules.Evaluate(new(Binding(changed), changed, ["quality"]));
        Assert.IsTrue(valid.CanConfirm, string.Join(",", valid.Blockers));
        Assert.AreEqual(5, valid.KarmaRemaining);
    }

    [TestMethod]
    public void Heritage_quality_retains_source_cost_but_consumes_no_budget_and_cannot_be_bought_again()
    {
        var option = Option("heritage-source", CharacterCreationQualityType.Positive, 30, metagenic: true);
        var grant = new CharacterCreationGrantedQuality("talent-quality", option.SourceId, option.SelectionKey,
            option.Name, option.Type, 1, 30, true, false, false, "Heritage", option.SourceAnchorIds, string.Empty);
        grant = grant with { GrantDigest = CharacterCreationQualitiesRules.ComputeGrantDigest(grant) };
        var authority = Authority(option) with { GrantedQualities = [grant], AuthorityDigest = string.Empty };
        authority = authority with { AuthorityDigest = CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority) };
        var preview = CharacterCreationQualitiesRules.Evaluate(new(Binding(authority, creationKarma: 25), authority, []));
        Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));
        Assert.AreEqual(25, preview.KarmaRemaining);
        Assert.AreEqual(0, preview.PositiveQualityBudget.Used);
        Assert.AreEqual(0, preview.MetagenicPositiveKarma);
        Assert.AreEqual(30, preview.GrantedQualities.Single().KarmaCost);
        var duplicate = CharacterCreationQualitiesRules.Evaluate(new(Binding(authority), authority, [option.OptionId]));
        Assert.IsFalse(duplicate.CanConfirm);
        CollectionAssert.Contains(duplicate.Blockers.ToArray(), CharacterCreationQualitiesBlockers.DuplicateSelection);
    }

    [TestMethod]
    public void Evaluate_resolves_only_stable_authority_options_and_computes_separate_limits()
    {
        CharacterCreationQualitiesAuthority authority = Authority(
            Option("positive-1", CharacterCreationQualityType.Positive, 12),
            Option("negative-1", CharacterCreationQualityType.Negative, -8));
        CharacterCreationQualitiesPreview preview = CharacterCreationQualitiesRules.Evaluate(new(
            Binding(authority, creationKarma: 25),
            authority,
            ["negative-1", "positive-1"]));

        Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));
        Assert.AreEqual(12, preview.PositiveQualityBudget.Used);
        Assert.AreEqual(8, preview.NegativeQualityBudget.Used);
        Assert.AreEqual(21, preview.KarmaRemaining);
        CollectionAssert.AreEqual(
            new[] { "negative-1", "positive-1" },
            preview.Selections.Select(static item => item.OptionId).ToArray());
        Assert.IsTrue(preview.Selections.All(static item => item.SourceAnchorIds.Count == 1));
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority, true)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, true)]
    [DataRow(CharacterCreationBuildMethods.Karma, false)]
    [DataRow(CharacterCreationBuildMethods.LifeModules, false)]
    [DataRow("sumtoten", false)]
    [DataRow("unknown", false)]
    public void Priority_table_quality_lane_admits_only_exact_supported_methods(string method, bool admitted)
    {
        var authority = Authority(Option("positive", CharacterCreationQualityType.Positive, 5));
        var binding = Binding(authority) with { BuildMethod = method };
        var preview = CharacterCreationQualitiesRules.Evaluate(new(binding, authority, ["positive"]));
        Assert.AreEqual(admitted, preview.CanConfirm, string.Join(",", preview.Blockers));
        Assert.AreEqual(!admitted,
            preview.Blockers.Contains(CharacterCreationQualitiesBlockers.UnsupportedBuildMethod));
        if (admitted)
        {
            Assert.AreEqual(20, preview.KarmaRemaining);
            var overBudget = CharacterCreationQualitiesRules.Evaluate(new(
                binding with { CreationKarmaTotal = 4 }, authority, ["positive"]));
            Assert.IsFalse(overBudget.CanConfirm);
            CollectionAssert.Contains(overBudget.Blockers.ToArray(), CharacterCreationQualitiesBlockers.KarmaExceeded);
        }
    }

    [TestMethod]
    public void Evaluate_fails_closed_for_unknown_duplicate_disabled_and_inexact_choices()
    {
        CharacterCreationQualityCatalogOption disabled = Option(
            "disabled",
            CharacterCreationQualityType.Positive,
            5) with
        {
            IsSelectable = false,
            DisableReasonKey = "quality-requirement-missing",
            OptionDigest = string.Empty
        };
        disabled = disabled with
        {
            OptionDigest = CharacterCreationQualitiesRules.ComputeOptionDigest(disabled)
        };
        CharacterCreationQualitiesAuthority authority = Authority(disabled);

        CharacterCreationQualitiesPreview preview = CharacterCreationQualitiesRules.Evaluate(new(
            Binding(authority),
            authority,
            ["disabled", "disabled", "invented"]));

        Assert.IsFalse(preview.CanConfirm);
        CollectionAssert.Contains(preview.Blockers.ToList(),
            CharacterCreationQualitiesBlockers.DuplicateSelection);
        CollectionAssert.Contains(preview.Blockers.ToList(), "quality-requirement-missing");
        CollectionAssert.Contains(preview.Blockers.ToList(),
            CharacterCreationQualitiesBlockers.InvalidSelection);
        Assert.HasCount(0, preview.Selections);
    }

    [TestMethod]
    public void Evaluate_enforces_profile_caps_karma_and_metagenic_balance()
    {
        CharacterCreationQualitiesAuthority authority = Authority(
            Option("positive", CharacterCreationQualityType.Positive, 26),
            Option("negative", CharacterCreationQualityType.Negative, -26),
            Option("meta-positive", CharacterCreationQualityType.Positive, 6, metagenic: true),
            Option("meta-negative", CharacterCreationQualityType.Negative, -4, metagenic: true));
        CharacterCreationQualitiesPreview preview = CharacterCreationQualitiesRules.Evaluate(new(
            Binding(authority, creationKarma: 0),
            authority,
            ["positive", "negative", "meta-positive", "meta-negative"]));

        Assert.IsFalse(preview.CanConfirm);
        CollectionAssert.Contains(preview.Blockers.ToList(),
            CharacterCreationQualitiesBlockers.PositiveLimitExceeded);
        CollectionAssert.Contains(preview.Blockers.ToList(),
            CharacterCreationQualitiesBlockers.NegativeLimitExceeded);
        CollectionAssert.Contains(preview.Blockers.ToList(),
            CharacterCreationQualitiesBlockers.MetagenicLimitExceeded);
        CollectionAssert.Contains(preview.Blockers.ToList(),
            CharacterCreationQualitiesBlockers.MetagenicImbalanced);
        CollectionAssert.Contains(preview.Blockers.ToList(),
            CharacterCreationQualitiesBlockers.KarmaExceeded);
    }

    [TestMethod]
    public void TryPlan_requires_fresh_explicit_review_and_never_changes_character_document()
    {
        CharacterCreationQualitiesAuthority authority = Authority(
            Option("positive", CharacterCreationQualityType.Positive, 5));
        CharacterCreationQualitiesPreview preview = CharacterCreationQualitiesRules.Evaluate(new(
            Binding(authority), authority, ["positive"]));
        Guid transactionId = Guid.NewGuid();

        Assert.IsFalse(CharacterCreationQualitiesRules.TryPlan(
            preview, preview.PreviewDigest, "quality-draft-1", false, false, transactionId, out _));
        Assert.IsFalse(CharacterCreationQualitiesRules.TryPlan(
            preview, preview.PreviewDigest, "quality-draft-1", true, true, transactionId, out _));
        Assert.IsFalse(CharacterCreationQualitiesRules.TryPlan(
            preview, Digest('f'), "quality-draft-1", true, false, transactionId, out _));
        Assert.IsTrue(CharacterCreationQualitiesRules.TryPlan(
            preview,
            preview.PreviewDigest,
            "quality-draft-1",
            true,
            false,
            transactionId,
            out CharacterCreationQualitiesDraftPlan plan));
        Assert.IsFalse(plan.CharacterDocumentChanged);
        Assert.AreEqual(preview.Binding.ContentRevision + 1, plan.TargetContentRevision);
        Assert.AreEqual(preview.Binding.SavedRevision + 1, plan.TargetSavedRevision);
        Assert.AreEqual(preview.AuthorityDigest, plan.AuthorityDigest);
    }

    [TestMethod]
    public void Binding_and_command_digest_fail_closed_and_are_order_independent()
    {
        CharacterCreationQualitiesAuthority authority = Authority(
            Option("positive", CharacterCreationQualityType.Positive, 5),
            Option("negative", CharacterCreationQualityType.Negative, -5));
        CharacterCreationQualitiesBinding binding = Binding(authority);
        CharacterCreationQualitiesPreview preview = CharacterCreationQualitiesRules.Evaluate(new(
            binding,
            authority,
            ["positive", "negative"]));

        Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));
        Assert.AreEqual(
            CharacterCreationQualitiesRules.ComputeCommandDigest(preview),
            CharacterCreationQualitiesRules.ComputeCommandDigest(
                binding,
                ["negative", "positive"],
                preview.PreviewDigest));

        CharacterCreationQualitiesPreview forged = CharacterCreationQualitiesRules.Evaluate(new(
            binding with
            {
                SavedRevision = binding.SavedRevision - 1,
                AuxiliaryStateDigest = "not-a-digest"
            },
            authority,
            []));
        Assert.IsFalse(forged.CanConfirm);
        CollectionAssert.Contains(
            forged.Blockers.ToList(),
            CharacterCreationQualitiesBlockers.RevisionConflict);
    }

    [TestMethod]
    public void Receipt_validation_binds_cas_plan_draft_and_ledger_chain()
    {
        CharacterCreationQualitiesAuthority authority = Authority(
            Option("positive", CharacterCreationQualityType.Positive, 5));
        CharacterCreationQualitiesPreview preview = CharacterCreationQualitiesRules.Evaluate(new(
            Binding(authority), authority, ["positive"]));
        Assert.IsTrue(CharacterCreationQualitiesRules.TryPlan(
            preview,
            preview.PreviewDigest,
            "quality-draft-2",
            true,
            false,
            Guid.NewGuid(),
            out CharacterCreationQualitiesDraftPlan plan));
        string draftDigest = Digest('d');
        var receipt = new CharacterCreationQualitiesDraftReceipt(
            CharacterCreationQualitiesSchemas.ReceiptV1,
            plan.TransactionId,
            plan.WorkspaceId,
            plan.ExpectedContentRevision,
            plan.TargetContentRevision,
            plan.ExpectedSavedRevision,
            plan.TargetSavedRevision,
            plan.AuthorityDigest,
            plan.RuntimeDigest,
            plan.PreviewDigest,
            plan.IdempotencyKeyDigest,
            plan.CommandDigest,
            plan.PlanDigest,
            draftDigest,
            CharacterCreationQualitiesRules.ReceiptLedgerRootDigest,
            CharacterDocumentChanged: false,
            ReceiptDigest: string.Empty);
        receipt = receipt with
        {
            ReceiptDigest = CharacterCreationQualitiesRules.ComputeReceiptDigest(receipt)
        };

        Assert.IsTrue(CharacterCreationQualitiesRules.IsValidReceipt(receipt, plan, draftDigest));
        Assert.IsFalse(CharacterCreationQualitiesRules.IsValidReceipt(
            receipt with { ContentRevision = receipt.ContentRevision + 1 },
            plan,
            draftDigest));
        Assert.IsFalse(CharacterCreationQualitiesRules.IsValidReceipt(receipt, plan, Digest('e')));
    }

    private static CharacterCreationQualityCatalogOption Option(
        string id,
        CharacterCreationQualityType type,
        int cost,
        bool metagenic = false)
    {
        Guid sourceId = Guid.NewGuid();
        string category = type == CharacterCreationQualityType.Positive ? "Positive" : "Negative";
        string sourceNodeXml = $"<quality><id>{sourceId:D}</id><name>{id}</name><karma>{cost}</karma><category>{category}</category><bonus /><source>SR5</source><page>1</page></quality>";
        var option = new CharacterCreationQualityCatalogOption(
            id,
            sourceId,
            id,
            id,
            type,
            Rating: 1,
            KarmaCost: cost,
            MaximumSelections: 1,
            IsMetagenic: metagenic,
            CountsAgainstQualityLimit: true,
            CountsAgainstKarma: true,
            IsFreeOrGranted: false,
            IsSelectable: true,
            EligibilityIsExact: true,
            DisableReasonKey: null,
            FollowUpChoiceId: null,
            FollowUpChoiceLabel: null,
            SourceAnchorIds: [$"qualities.xml#quality:{id}"],
            SourceNodeXml: sourceNodeXml,
            SourceNodeDigest: CharacterCreationQualitiesRules.ComputeSourceNodeDigest(sourceNodeXml),
            OptionDigest: string.Empty);
        return option with
        {
            OptionDigest = CharacterCreationQualitiesRules.ComputeOptionDigest(option)
        };
    }

    private static CharacterCreationQualitiesAuthority Authority(
        params CharacterCreationQualityCatalogOption[] options)
    {
        var authority = new CharacterCreationQualitiesAuthority(
            CharacterCreationQualitiesSchemas.AuthorityV1,
            "sr5",
            "settings-profile",
            QualityKarmaLimit: 25,
            MayExceedPositiveQualityLimit: false,
            MayExceedNegativeQualityLimit: false,
            MetagenicLimit: 5,
            Options: options,
            GrantedQualities: [],
            SourceAnchorIds: ["qualities.xml", "settings.xml#setting:settings-profile"],
            Blockers: [],
            IsAuthoritative: true,
            SourceDigest: Digest('1'),
            ProfileDigest: Digest('2'),
            GmPolicyDigest: Digest('3'),
            RuntimeDigest: Digest('4'),
            AuthorityDigest: string.Empty);
        return authority with
        {
            AuthorityDigest = CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority)
        };
    }

    private static CharacterCreationQualitiesBinding Binding(
        CharacterCreationQualitiesAuthority authority,
        int creationKarma = 25) => new(
        new CharacterWorkspaceId("quality-workspace"),
        ContentRevision: 7,
        SavedRevision: 7,
        RawCharacterXmlDigest: Digest('5'),
        // Workspace auxiliary digests are raw lowercase SHA-256, unlike
        // Resources/Qualities-owned digests. Keep this fixture contract-exact.
        AuxiliaryStateDigest: new string('6', 64),
        PrerequisiteDraftRevision: 2,
        PrerequisiteDraftDigest: Digest('7'),
        AttributesDraftRevision: 3,
        AttributesDraftDigest: Digest('8'),
        RulesetId: "sr5",
        BuildMethod: CharacterCreationBuildMethods.Priority,
        CharacterCreated: false,
        CreationKarmaTotal: creationKarma,
        CreationKarmaUsedBeforeQualities: 0,
        AuthorityDigest: authority.AuthorityDigest,
        RuntimeDigest: authority.RuntimeDigest);

    private static string Digest(char value) => "sha256:" + new string(value, 64);
}
