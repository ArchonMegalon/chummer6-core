using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProfileReadValidator = Chummer.Application.Characters.CharacterCreationCompleteRuleSourceExecution.ProfileSettingInputValidation1203;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void ProfileRead_large_primed_xml_reuses_default_bytes_and_observes_late_drift()
    {
        using var context = OriginalContext396();
        string xml = ProfileReadXml('x');
        var inputs = ProfileReadInputs(LoadOriginal396(context), xml);
        using var validator = new ProfileReadValidator();

        Assert.IsTrue(8L * xml.Length + 2 > 4 * 1024 * 1024,
            "This input must exceed the old worst-case admission estimate.");
        Assert.IsTrue(validator.Matches(inputs));
        var encodings = ProfileReadEncodings(validator);
        Assert.IsTrue(encodings.TryGetValue(xml, out byte[]? encoded),
            "Repeated reads must reuse the default token instead of escaping the large XML again.");
        CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(xml), encoded!);
        Assert.IsTrue(encodings.Sum(row => 2L * row.Key.Length + row.Value.Length) <= 4 * 1024 * 1024);
        Assert.IsTrue(validator.Matches(inputs));
        Assert.AreSame(encoded, encodings[xml]);
        Assert.IsFalse(validator.Matches(inputs with { SnapshotDigest = "stale" }));

        string changedXml = xml.Replace("tailA", "tailB", StringComparison.Ordinal);
        Assert.AreEqual(xml.Length, changedXml.Length);
        var changed = inputs with { OriginalCharacter = inputs.OriginalCharacter! with { RawCharacterXml = changedXml } };
        Assert.IsFalse(validator.Matches(changed), "An equal-length change near the end must be read freshly.");
        Assert.IsTrue(validator.Matches(ProfileReadInputs(inputs, changedXml)));
        Assert.IsTrue(validator.Matches(inputs), "Restoring the original bytes must restore the original digest.");

        string copiedXml = new(xml.ToCharArray());
        Assert.AreNotSame(xml, copiedXml);
        Assert.IsTrue(validator.Matches(inputs with
        {
            OriginalCharacter = inputs.OriginalCharacter! with { RawCharacterXml = copiedXml }
        }));
        Assert.IsTrue(encodings.Sum(row => 2L * row.Key.Length + row.Value.Length) <= 4 * 1024 * 1024);
        validator.Dispose();
        Assert.AreEqual(0, encodings.Count);
        Assert.ThrowsExactly<ObjectDisposedException>(() => validator.Matches(inputs));
    }

    [TestMethod]
    public void ProfileRead_cached_xml_still_enumerates_mutable_and_adversarial_inputs_on_every_read()
    {
        using var context = OriginalContext396();
        var original = LoadOriginal396(context);
        Assert.IsNotNull(original.EffectivePolicy);
        var books = new ProfileReadBooks();
        var inputs = ProfileReadInputs(original with
        {
            EffectivePolicy = original.EffectivePolicy! with { EnabledSourcebooks = books }
        }, ProfileReadXml('x'));
        using var validator = new ProfileReadValidator();

        AssertRead(true);
        AssertRead(true);
        books.First = "delta";
        AssertRead(false);
        books.First = "alpha";
        AssertRead(true);
        books.AlternateOnRead = true;
        AssertRead(false);
        AssertRead(true);

        void AssertRead(bool expected)
        {
            int before = books.Enumerations;
            Assert.AreEqual(expected, validator.Matches(inputs));
            Assert.AreEqual(before + 1, books.Enumerations,
                "A cached immutable XML token must not skip or replay a mutable collection observer.");
        }
    }

    [TestMethod]
    public void ProfileRead_escape_heavy_xml_falls_back_without_repeating_admission_work()
    {
        using var context = OriginalContext396();
        string xml = ProfileReadXml('\u2603');
        var inputs = ProfileReadInputs(LoadOriginal396(context), xml);
        using var validator = new ProfileReadValidator();

        Assert.IsTrue(validator.Matches(inputs));
        var encodings = ProfileReadEncodings(validator);
        Assert.IsFalse(encodings.ContainsKey(xml), "UTF-16 keys and escaped bytes must fit the existing budget together.");
        Assert.IsTrue(validator.Matches(inputs));
        string asciiXml = ProfileReadXml('x');
        Assert.IsTrue(validator.Matches(ProfileReadInputs(inputs, asciiXml)));
        Assert.IsFalse(encodings.ContainsKey(asciiXml),
            "Only one refined scan is allowed per cache; later misses must take the ordinary writer path.");
        Assert.IsTrue(encodings.Sum(row => 2L * row.Key.Length + row.Value.Length) <= 4 * 1024 * 1024);
    }

    [TestMethod]
    [DataRow(0, true)]
    [DataRow(1, false)]
    public void ProfileRead_refined_admission_preserves_scalar_budget_boundary(int extraAscii, bool admitted)
    {
        using var context = OriginalContext396();
        const int budget = 4 * 1024 * 1024;
        string special = new string(Enumerable.Range(0, 128).Select(value => (char)value).ToArray())
            + "\u00e9\u2028\ud83d\ude00\ud800";
        // Independent scalar oracle for the original conservative admission
        // rule: two UTF-16 bytes plus either one or six JSON bytes per unit.
        long specialBytes = special.Sum(character => character <= 0x7f
            && !System.Text.Encodings.Web.JavaScriptEncoder.Default.WillEncode(character) ? 3L : 8L);
        int escapedCount = 256 * 1024;
        while ((budget - 2 - specialBytes - 8L * escapedCount) % 3 != 0) escapedCount--;
        int asciiCount = (int)((budget - 2 - specialBytes - 8L * escapedCount) / 3);
        string xml = new string('x', asciiCount + extraAscii) + special + new string('\u2603', escapedCount);
        var inputs = ProfileReadInputs(LoadOriginal396(context), xml);
        using var validator = new ProfileReadValidator();

        Assert.IsTrue(8L * xml.Length + 2 > budget, "Exercise refined admission, not the worst-case shortcut.");
        Assert.AreEqual(budget + 3L * extraAscii,
            2 + 3L * (asciiCount + extraAscii) + specialBytes + 8L * escapedCount);
        Assert.IsTrue(validator.Matches(inputs));
        var encodings = ProfileReadEncodings(validator);
        Assert.AreEqual(admitted, encodings.ContainsKey(xml),
            "Keep the conservative boundary even when the actual default token could be smaller.");
        if (admitted) CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(xml), encodings[xml]);
        Assert.IsTrue(encodings.Sum(row => 2L * row.Key.Length + row.Value.Length) <= budget);
        Assert.IsTrue(validator.Matches(inputs));
        Assert.IsFalse(validator.Matches(inputs with
        {
            OriginalCharacter = inputs.OriginalCharacter! with { RawCharacterXml = xml[..^1] + "x" }
        }), "The admission fast path must still observe equal-length drift at the end.");
        Assert.IsTrue(validator.Matches(inputs));
    }

    [TestMethod]
    public void ProfileRead_scopes_keep_thread_nesting_and_expiry_boundaries()
    {
        using var context = OriginalContext396();
        var inputs = ProfileReadInputs(LoadOriginal396(context), ProfileReadXml('x'));
        using var outer = CharacterCreationProfileInputRead8576.Begin();
        Assert.IsTrue(CharacterCreationProfileInputRead8576.Matches(inputs));
        using (var inner = CharacterCreationProfileInputRead8576.Begin())
        {
            Assert.ThrowsExactly<InvalidOperationException>(outer.Dispose);
            Assert.IsTrue(CharacterCreationProfileInputRead8576.Matches(inputs));
        }

        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { outer.Dispose(); }
            catch (Exception caught) { error = caught; }
        });
        thread.Start();
        thread.Join();
        Assert.IsInstanceOfType<InvalidOperationException>(error);
        Assert.IsTrue(CharacterCreationProfileInputRead8576.Matches(inputs));
        outer.Dispose();
        var changed = inputs with { OriginalCharacter = inputs.OriginalCharacter! with { RawCharacterXml = "<character/>" } };
        Assert.IsFalse(CharacterCreationProfileInputRead8576.Matches(changed));
        using var fresh = CharacterCreationProfileInputRead8576.Begin();
        Assert.IsFalse(CharacterCreationProfileInputRead8576.Matches(changed));
        Assert.IsTrue(CharacterCreationProfileInputRead8576.Matches(inputs));
    }

    [TestMethod]
    public void ProfileRead_capability_profile_digest_preserves_whitespace_freshness_and_mutable_observations()
    {
        using var context = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true);
        var prepared = PrepareProfileSourcebooks935(context, v4: true, books: true);
        var inputs = prepared.Inputs;
        Assert.IsTrue(Chummer.Infrastructure.Xml.FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
            prepared.Execution.ExportPrivateInputs(), inputs.RuleSourceCaptureDigest!, out var capture));
        Assert.IsTrue(CharacterCreationOriginalCharacterSource.TryFromFull(inputs, out var original));
        var source = inputs.Magic.Authority.MysticAdeptPowerPointPolicy!;
        var tree = System.Xml.Linq.XElement.Parse(source.CanonicalSourceXml, System.Xml.Linq.LoadOptions.PreserveWhitespace);
        var observations = new RetainedFastRejectReads<CharacterCreationSettingObservation>(
            inputs.EffectivePolicy!.SettingObservations!.Settings);
        string? previous = null;
        string? priorityId = null;
        for (int pass = 0; pass < 3; pass++)
        {
            // Same valid leaves, different preserved private profile bytes on a fresh execution.
            if (pass != 0) tree.Add(new System.Xml.Linq.XText("\n  "));
            if (pass == 2) observations.Items.Add(observations.Items.Single(row => row.SettingId == priorityId));
            string xml = tree.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
            string expected = CharacterCreationFinalizationDigest.Compute(xml);
            var current = inputs with
            {
                EffectivePolicy = inputs.EffectivePolicy! with
                {
                    SettingObservations = inputs.EffectivePolicy!.SettingObservations! with { Settings = observations }
                },
                Magic = inputs.Magic with
                {
                    Authority = inputs.Magic.Authority with
                    {
                        MysticAdeptPowerPointPolicy = source with { CanonicalSourceXml = xml }
                    }
                }
            };
            var request = SourcebookRequest800(current);
            var resolution = capture!.CreateExecutionResolution(current.RuleSourceExecutionSchema);
            Assert.IsNotNull(resolution);
            var execution = new CharacterCreationCompleteRuleSourceExecution(current, request, resolution,
                original!, capture.EffectivePolicyDigest);
            var method = typeof(CharacterCreationCompleteRuleSourceExecution).GetMethod(
                "ProfileSettingCapabilities1203", BindingFlags.Instance | BindingFlags.NonPublic)!;
            int reads = observations.Enumerations;
            var capabilities = (IDictionary)method.Invoke(execution, null)!;
            Assert.IsTrue(observations.Enumerations > reads, "Every fresh execution must reread mutable observations.");
            Assert.IsTrue(capabilities.Count >= (pass == 2 ? 1 : 2), "Exercise independently validated profile leaves.");
            foreach (DictionaryEntry entry in capabilities)
            {
                object capability = entry.Value!;
                Assert.AreEqual(expected, capability.GetType().GetProperty("ProfileDigest")!.GetValue(capability));
                if (pass == 0 && (string)capability.GetType().GetProperty("Field")!.GetValue(capability)! == "priorityarray")
                    priorityId = (string)entry.Key;
            }
            Assert.IsNotNull(priorityId);
            if (pass == 2) Assert.IsFalse(capabilities.Contains(priorityId), "Duplicate observations must still reject the leaf.");
            if (previous is not null) Assert.AreNotEqual(previous, expected);
            previous = expected;
        }
    }

    // These are digest/serialization fixtures, not source-admission receipts.
    // Include default-encoder escapes, non-ASCII, a surrogate pair and an unpaired
    // surrogate so the cached token must match the ordinary serializer exactly.
    private static string ProfileReadXml(char padding)
        => "<character><notes>" + new string(padding, 600 * 1024)
            + new string(Enumerable.Range(0, 128).Select(value => (char)value).ToArray())
            + "\u00e9\u2028\ud83d\ude00\ud800 tailA</notes></character>";

    private static CharacterCreationCompletionReviewInputs ProfileReadInputs(
        CharacterCreationCompletionReviewInputs inputs, string xml)
    {
        var changed = inputs with { OriginalCharacter = inputs.OriginalCharacter! with { RawCharacterXml = xml } };
        return changed with { SnapshotDigest = CharacterCreationCompletionReviewRules.ComputeInputsDigest(changed) };
    }

    private static Dictionary<string, byte[]> ProfileReadEncodings(ProfileReadValidator validator)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object cache = typeof(ProfileReadValidator).GetField("stringValueEncodings", flags)!.GetValue(validator)!;
        return (Dictionary<string, byte[]>)cache.GetType().GetField("encodings", flags)!.GetValue(cache)!;
    }

    private sealed class ProfileReadBooks : IReadOnlyList<string>
    {
        private readonly List<string> values = ["alpha", "omega"];
        internal string First { set => values[0] = value; }
        internal int Enumerations { get; private set; }
        internal bool AlternateOnRead { get; set; }
        public int Count => values.Count;
        public string this[int index] => values[index];

        public IEnumerator<string> GetEnumerator()
        {
            Enumerations++;
            if (AlternateOnRead) values[0] = values[0] == "alpha" ? "delta" : "alpha";
            return values.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
