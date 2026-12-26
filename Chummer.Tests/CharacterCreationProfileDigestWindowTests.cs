using System.Text.Json.Serialization;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Validator = Chummer.Application.Characters.CharacterCreationCompleteRuleSourceExecution.ProfileSettingInputValidation1203;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationProfileDigestWindowTests
{
    // ASCII alone exceeds the retention floor without building a large graph.
    private static readonly string LargePadding = new('x', 1024 * 1024 + 257);

    [TestMethod]
    [DataRow("def", true)]
    [DataRow("de", false)]
    [DataRow("defg", false)]
    [DataRow("dXf", false)]
    public void Stream_compares_complete_chunks_and_reconstructs_only_the_fresh_bytes(string suffix, bool equal)
    {
        var original = "abcdef"u8.ToArray();
        using var stream = new Validator.FreshJsonComparisonStream(original);
        stream.Write("abc"u8);
        Assert.IsFalse(stream.IsExactMatch);
        stream.Write(System.Text.Encoding.UTF8.GetBytes(suffix));
        Assert.AreEqual(equal, stream.IsExactMatch);
        Assert.AreEqual("abc" + suffix, System.Text.Encoding.UTF8.GetString(stream.GetCapturedJson().Span));
        Assert.IsTrue("abcdef"u8.SequenceEqual(original));
    }

    [TestMethod]
    public void Window_observes_same_length_nested_mutation_restore_and_dictionary_order()
    {
        using var validator = new Validator();
        using var window = Validator.BeginComparisonWindow();
        var value = new ProfileFixture();
        string original = Warm(validator, value);
        var choices = value.Groups[0]["z"];

        string before = choices[0];
        choices[0] = "delta";
        Assert.AreEqual(before.Length, choices[0].Length);
        Assert.AreNotEqual(original, Warm(validator, value),
            "Equal-length changes after the large common prefix must be read freshly.");
        choices[0] = before;
        Assert.AreEqual(original, AssertDigest(validator, value));

        choices.Reverse();
        Assert.AreNotEqual(original, AssertDigest(validator, value));
        choices.Reverse();
        Assert.AreEqual(original, AssertDigest(validator, value));

        // Different serialized property order still has the same canonical digest.
        value.Groups[0] = new() { ["a"] = value.Groups[0]["a"], ["z"] = choices };
        Assert.AreEqual(original, AssertDigest(validator, value));
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(1)]
    public void Window_observes_shorter_and_longer_serializations_and_restore(int lengthChange)
    {
        using var validator = new Validator();
        using var window = Validator.BeginComparisonWindow();
        var value = new ProfileFixture();
        string original = Warm(validator, value);

        value.Padding = lengthChange < 0 ? LargePadding[..^1] : LargePadding + "x";
        Assert.AreEqual(LargePadding.Length + lengthChange, value.Padding.Length);
        Assert.AreNotEqual(original, Warm(validator, value));
        value.Padding = LargePadding;
        Assert.AreEqual(original, Warm(validator, value));
    }

    [TestMethod]
    public void Window_reads_a_stateful_getter_once_and_uses_its_current_serialized_value()
    {
        using var validator = new Validator();
        using var window = Validator.BeginComparisonWindow();
        var value = new ProfileFixture();
        string original = Warm(validator, value);

        value.AdvanceOnRead = true;
        string previous = original;
        for (int i = 0; i < 3; i++)
        {
            string current = AssertDigest(validator, value);
            Assert.AreNotEqual(previous, current);
            previous = current;
        }
        value.AdvanceOnRead = false;
        Assert.AreEqual(original, AssertDigest(validator, value));
    }

    [TestMethod]
    public void Nested_windows_dispose_in_order_and_validator_remains_reusable_outside_them()
    {
        using var validator = new Validator();
        var value = new ProfileFixture();
        var outer = Validator.BeginComparisonWindow();
        string original;
        using (outer)
        {
            original = Warm(validator, value);
            var inner = Validator.BeginComparisonWindow();
            using (inner)
            {
                Assert.ThrowsExactly<InvalidOperationException>(outer.Dispose);
                Assert.AreEqual(original, AssertDigest(validator, value));
                value.Groups[0]["z"][0] = "delta";
                Assert.AreNotEqual(original, Warm(validator, value));
            }
            inner.Dispose();
            value.Groups[0]["z"][0] = "alpha";
            Assert.AreEqual(original, Warm(validator, value));
        }
        outer.Dispose();

        value.Groups.Add(new() { ["new"] = ["after disposal"] });
        Assert.AreNotEqual(original, AssertDigest(validator, value));
        value.Groups.RemoveAt(1);
        Assert.AreEqual(original, AssertDigest(validator, value));
        using var next = Validator.BeginComparisonWindow();
        Assert.AreEqual(original, Warm(validator, value));
    }

    [TestMethod]
    public void Serialization_failures_unwind_windows_and_do_not_poison_validator_reuse()
    {
        using var validator = new Validator();
        var value = new ProfileFixture { FailOnRead = true };
        Assert.ThrowsExactly<InvalidOperationException>(() => validator.CanonicalDigest8544(value));
        Assert.AreEqual(1, value.Reads, "A failing cold serialization must not be replayed.");

        value.FailOnRead = false;
        string original = AssertDigest(validator, value);
        int readsAtFailure = 0;
        Assert.ThrowsExactly<InvalidOperationException>(() =>
        {
            using var window = Validator.BeginComparisonWindow();
            Assert.AreEqual(original, Warm(validator, value));
            readsAtFailure = value.Reads;
            value.FailOnRead = true;
            validator.CanonicalDigest8544(value);
        });
        Assert.AreEqual(readsAtFailure + 1, value.Reads,
            "Failure after the large prefix must not retry getters or retain a partial snapshot.");

        value.FailOnRead = false;
        Assert.AreEqual(original, AssertDigest(validator, value));
        using var next = Validator.BeginComparisonWindow();
        Assert.AreEqual(original, Warm(validator, value));
        value.FailOnRead = true;
        readsAtFailure = value.Reads;
        Assert.ThrowsExactly<InvalidOperationException>(() => validator.CanonicalDigest8544(value));
        Assert.AreEqual(readsAtFailure + 1, value.Reads);
        value.FailOnRead = false;
        Assert.AreEqual(original, AssertDigest(validator, value));
        value.Groups[0]["z"][0] = "delta";
        Assert.AreNotEqual(original, Warm(validator, value));
        value.Groups[0]["z"][0] = "alpha";
        Assert.AreEqual(original, AssertDigest(validator, value));
    }

    [TestMethod]
    public void Distinct_validators_keep_independent_digests_when_one_is_disposed()
    {
        using var first = new Validator();
        using var second = new Validator();
        using var window = Validator.BeginComparisonWindow();
        var left = new ProfileFixture();
        var right = new ProfileFixture();
        right.Groups[0]["z"][0] = "delta";
        string leftDigest = Warm(first, left);
        string rightDigest = Warm(second, right);
        Assert.AreNotEqual(leftDigest, rightDigest);
        Assert.AreEqual(leftDigest, AssertDigest(first, left));
        Assert.AreEqual(rightDigest, AssertDigest(second, right));

        right.Groups[0]["z"][0] = "alpha";
        Assert.AreEqual(leftDigest, AssertDigest(second, right));
        left.Groups[0]["z"][0] = "delta";
        Assert.AreEqual(rightDigest, AssertDigest(first, left));

        first.Dispose();
        int reads = left.Reads;
        Assert.ThrowsExactly<ObjectDisposedException>(() => first.CanonicalDigest8544(left));
        Assert.AreEqual(reads, left.Reads, "A disposed validator must reject before serialization.");
        right.Groups[0]["z"][0] = "delta";
        Assert.AreEqual(rightDigest, Warm(second, right));
    }

    private static string Warm(Validator validator, ProfileFixture value)
    {
        // Validate, repeat the fresh serialization, then exercise exact comparison.
        string digest = AssertDigest(validator, value);
        for (int i = 0; i < 2; i++) Assert.AreEqual(digest, AssertDigest(validator, value));
        return digest;
    }

    private static string AssertDigest(Validator validator, ProfileFixture value)
    {
        int reads = value.Reads;
        // The oracle gets an independent getter counter at the same state so a
        // changing getter is compared against this call's value, without replay.
        string expected = CharacterCreationFinalizationDigest.Compute(value.CopyForOracle());
        string actual = validator.CanonicalDigest8544(value);
        Assert.AreEqual(reads + 1, value.Reads, "Every call must serialize the current graph exactly once.");
        Assert.AreEqual(expected, actual);
        return actual;
    }

    private sealed class ProfileFixture
    {
        public string Padding { get; set; } = LargePadding;
        public List<Dictionary<string, List<string>>> Groups { get; set; } =
        [
            new() { ["z"] = ["alpha", "bravo"], ["a"] = ["Zoë 東京 😀 <>&\"\\\r\n\t"] }
        ];

        public int Observation
        {
            get
            {
                Reads++;
                if (FailOnRead) throw new InvalidOperationException("profile getter failed");
                return AdvanceOnRead ? Reads : 0;
            }
        }

        [JsonIgnore] public int Reads { get; private set; }
        [JsonIgnore] public bool AdvanceOnRead { get; set; }
        [JsonIgnore] public bool FailOnRead { get; set; }

        internal ProfileFixture CopyForOracle() => new()
        {
            Padding = Padding,
            Groups = Groups,
            Reads = Reads,
            AdvanceOnRead = AdvanceOnRead,
            FailOnRead = FailOnRead
        };
    }
}
