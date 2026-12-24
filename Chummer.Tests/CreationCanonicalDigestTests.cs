using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.LifeModules;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CreationCanonicalDigestTests
{
    [TestMethod]
    public void Foundation_digest_reuses_only_complete_ordered_property_shapes()
    {
        using var rows = JsonDocument.Parse("""
            [{"z":1,"a":2,"a":3},{"z":4,"a":5,"a":6},
             {"a":5,"z":4,"a":6},{"z":4,"b":5,"a":6},
             {"é":"first","x":{"z":-0,"a":1e+20}},
             {"\u00e9":"second","x":{"z":1.0,"a":1E+20}},
             {"z":null,"a":false,"a":[true,"東京 😀 <>&"]}]
            """);
        string expected = "sha256:" + LegacyDigest(rows.RootElement);
        Assert.AreEqual(expected,
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(rows.RootElement));

        // Fill and exceed both scratch bounds. Different dictionaries must not
        // borrow another row's names or canonical order, including on fallback.
        var varied = Enumerable.Range(0, 80).Select(i =>
            new Dictionary<string, object?> { ["z" + i] = i, ["a" + i] = rows.RootElement }).ToList();
        varied.Add(Enumerable.Range(0, 80).ToDictionary(i => "key" + i, i => (object?)i));
        Assert.AreEqual("sha256:" + LegacyDigest(varied),
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(varied));
        string before = CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(varied);
        varied[0]["z0"] = "changed";
        Assert.AreNotEqual(before,
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(varied));
        Parallel.For(0, 4, _ => Assert.AreEqual("sha256:" + LegacyDigest(varied),
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(varied)));
    }

    [TestMethod]
    public void Foundation_digest_shape_matching_keeps_invalid_name_rejection_and_recovers()
    {
        foreach (string json in new[]
        {
            """[{"a":1,"b":2},{"a":3,"\uD800":4}]""",
            """[{"a":1,"b":2},{"\uDC00":3,"b":4}]""",
            """[{"a":1,"b":2},{"a":3,"b":"\uD800"}]"""
        })
        {
            var value = new RawEqualityValue(json);
            Type? expectedFailure = null;
            try { LegacyDigest(value); }
            catch (Exception exception) { expectedFailure = exception.GetType(); }
            Assert.IsNotNull(expectedFailure, "The retained traversal must reject malformed Unicode.");
            Type? actualFailure = null;
            try { CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(value); }
            catch (Exception exception) { actualFailure = exception.GetType(); }
            Assert.AreEqual(expectedFailure, actualFailure);
        }
        var valid = new[] { new { z = 1, a = "first" }, new { z = 2, a = "second" } };
        Assert.AreEqual("sha256:" + LegacyDigest(valid),
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(valid));
    }

    [TestMethod]
    public void Completion_archive_and_receipt_extensions_preserve_historical_null_bytes()
    {
        const string legacyReceiptJson = """
            {"Schema":"fixture","ReceiptId":"receipt","WorkspaceId":{"Value":"runner"},
             "IdempotencyKeyDigest":"key","CommandDigest":"command","PreviousContentRevision":1,
             "ContentRevision":2,"PreviousSavedRevision":1,"SavedRevision":2,
             "PreviousRawCharacterXmlDigest":"before","RawCharacterXmlDigest":"after",
             "PreviousAuxiliaryStateDigest":"auxiliary","AuthorityDigest":"authority",
             "PreviewDigest":"review","PlanDigest":"plan","BuildMethod":"Priority",
             "CharacterCreated":true,"RequiresFreshCareerReopen":true,
             "PreviousReceiptDigest":"root","ReceiptDigest":"receipt-digest"}
            """;
        using var legacy = JsonDocument.Parse(legacyReceiptJson);
        var receipt = JsonSerializer.Deserialize<CharacterCreationFinalizationReceipt>(legacyReceiptJson)!;
        using var current = JsonSerializer.SerializeToDocument(receipt);
        Assert.IsFalse(current.RootElement.TryGetProperty("CompletionAuthorityDigest", out _));
        Assert.AreEqual("sha256:" + LegacyDigest(legacy.RootElement), CharacterCreationFinalizationDigest.Compute(receipt));
        var archive = new CharacterCreationFinalizationArchive(WorkspaceDocumentAuxiliaryState.Empty);
        using var archiveJson = JsonSerializer.SerializeToDocument(archive);
        Assert.IsFalse(archiveJson.RootElement.TryGetProperty("CompletionAuthority", out _));
        Assert.AreEqual("sha256:" + LegacyDigest(new { State = WorkspaceDocumentAuxiliaryState.Empty }),
            CharacterCreationFinalizationDigest.Compute(archive));
    }

    [TestMethod]
    public void Finalization_preview_generated_snapshot_preserves_default_bytes_and_observes_mutation()
    {
        var sources = new List<string> { "z", "a", "Zoë 東京 😀 <>&\"\\\r\n\t" };
        var blockers = new List<string> { "pending" };
        var preview = new CharacterCreationFoundationFinalizationPreview("preview",
            new(new("snapshot-fixture"), 2, 2, "raw", "raw-semantics", "source", "source-semantics", true, sources),
            new("compilation", "runtime", 1, "draft", [], [], blockers, false, "digest"),
            blockers, true, false, false, false, false, "");
        foreach (CharacterCreationFoundationFinalizationPreview? value in new[] { null, preview })
        {
            using var captured = WorkspaceDocumentAuxiliaryStateJsonConverter.CaptureFinalizationPreview(value);
            Assert.AreEqual(JsonSerializer.Serialize(value), captured.RootElement.GetRawText());
            Assert.AreEqual("sha256:" + LegacyDigest(value),
                CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(value));
        }

        using var before = WorkspaceDocumentAuxiliaryStateJsonConverter.CaptureFinalizationPreview(preview);
        string digest = CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(preview);
        sources.Reverse();
        blockers.Add("changed");
        Assert.AreNotEqual(digest, CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(preview));
        Assert.AreNotEqual(JsonSerializer.Serialize(preview), before.RootElement.GetRawText(),
            "The returned snapshot must not retain mutable caller collections.");
        Parallel.For(0, 4, _ =>
        {
            using var fresh = WorkspaceDocumentAuxiliaryStateJsonConverter.CaptureFinalizationPreview(preview);
            Assert.AreEqual(JsonSerializer.Serialize(preview), fresh.RootElement.GetRawText());
            Assert.AreEqual("sha256:" + LegacyDigest(preview),
                CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(preview));
        });
    }

    [TestMethod]
    public void Quality_source_node_digest_preserves_raw_XML_nulls_unicode_and_large_values()
    {
        foreach (string? xml in new string?[]
        {
            null, "", "<quality />", "<quality></quality>",
            "<quality>\r\nZoë 東京 😀 e\u0301 é &amp; &lt; \"quoted\"\t</quality>",
            "<quality>\uD800</quality>", "<quality>\uDC00</quality>",
            new string('x', 4095), new string('x', 4096), new string('x', 4097),
            "<quality>" + new string('x', 300_000) + "😀&amp;</quality>"
        })
        {
            string expected = "sha256:" + LegacyDigest(new
            {
                Schema = "chummer.sr5.priority-creation-quality-source-node.v1",
                Xml = xml ?? string.Empty
            });
            Assert.AreEqual(expected, CharacterCreationQualitiesRules.ComputeSourceNodeDigest(xml!));
            Parallel.For(0, 4, _ => Assert.AreEqual(expected,
                CharacterCreationQualitiesRules.ComputeSourceNodeDigest(xml!)));
        }
        Assert.AreNotEqual(CharacterCreationQualitiesRules.ComputeSourceNodeDigest("<quality />"),
            CharacterCreationQualitiesRules.ComputeSourceNodeDigest("<quality></quality>"));
    }

    [TestMethod]
    public void Quality_source_node_digest_avoids_DOM_allocations_and_recomputes_changed_input()
    {
        string xml = "<quality><name>Zoë</name><bonus>" + new string('x', 65_536) + "</bonus></quality>";
        Func<string> legacy = () => "sha256:" + LegacyDigest(new
        {
            Schema = "chummer.sr5.priority-creation-quality-source-node.v1",
            Xml = xml
        });
        Func<string> direct = () => CharacterCreationQualitiesRules.ComputeSourceNodeDigest(xml);
        string before = legacy();
        Assert.AreEqual(before, direct());
        long directBytes = Allocations(direct);
        long legacyBytes = Allocations(legacy);
        Console.WriteLine($"Quality source-node allocation: direct={directBytes}; DOM={legacyBytes}.");
        Assert.IsTrue(directBytes < legacyBytes / 3,
            $"Expected no DOM/output-copy allocation: {directBytes} versus {legacyBytes}.");
        xml += " ";
        Assert.AreNotEqual(before, direct());
        Assert.AreEqual(legacy(), direct());
    }

    [TestMethod]
    public void Magic_digest_preserves_canonical_keys_duplicates_and_scalar_tokens()
    {
        foreach (string json in new[]
        {
            "null", "[]", "{}", "[true,false,1,1.0,1e+20,1E+20,-0]",
            """{"z":0,"a":1,"a":2,"nested":{"é":"Zoë 東京 😀","\u00e9":null}}""",
            """{"a":"\u0061\u002f","b":"<>&\"\\\r\n\t"}"""
        })
        {
            using var document = JsonDocument.Parse(json);
            string expected = "sha256:" + LegacyDigest(document.RootElement);
            Assert.AreEqual(expected, CharacterCreationMagicResonanceDigest.Compute(document.RootElement));
            Parallel.For(0, 8, _ => Assert.AreEqual(expected,
                CharacterCreationMagicResonanceDigest.Compute(document.RootElement)));
        }
    }

    [TestMethod]
    public void Magic_digest_observes_mutation_and_serializes_each_snapshot_once()
    {
        var value = State(3);
        string before = CharacterCreationMagicResonanceDigest.Compute(value);
        var values = (Dictionary<string, string>)value.CharacterCreationFoundationDraft!.FollowUpValues;
        values["choice-1"] += "changed";
        Assert.AreNotEqual(before, CharacterCreationMagicResonanceDigest.Compute(value));
        Assert.AreEqual("sha256:" + LegacyDigest(value), CharacterCreationMagicResonanceDigest.Compute(value));
        var singleSnapshot = new RawEqualityValue("""{"z":2,"a":1}""");
        CharacterCreationMagicResonanceDigest.Compute(singleSnapshot);
        Assert.AreEqual(1, singleSnapshot.Writes);
    }

    [TestMethod]
    public void Magic_digest_rejects_invalid_unicode_and_recovers_buffers()
    {
        foreach (string json in new[] { """{"value":"\uD800"}""", """{"\uDC00":1}""" })
        {
            using var document = JsonDocument.Parse(json);
            Assert.ThrowsExactly<JsonException>(() => LegacyDigest(document.RootElement));
            Assert.ThrowsExactly<JsonException>(() => CharacterCreationMagicResonanceDigest.Compute(document.RootElement));
        }
        Assert.ThrowsExactly<ArgumentException>(() => CharacterCreationMagicResonanceDigest.Compute(double.NaN));
        Assert.Throws<JsonException>(() => CharacterCreationMagicResonanceDigest.Compute(new RawEqualityValue("{")));
        Assert.AreEqual("sha256:" + LegacyDigest(new { valid = true }),
            CharacterCreationMagicResonanceDigest.Compute(new { valid = true }));
    }

    [TestMethod]
    public void Magic_digest_bounds_catalog_sorting_allocations_and_keeps_large_values()
    {
        var catalog = Enumerable.Range(0, 1024).Select(i => new
        {
            z = i, y = i + 1, x = i + 2, w = i + 3,
            nested = new { d = true, c = false, b = i, a = "catalog" },
            b = "name", a = "source"
        }).ToArray();
        string expected = "sha256:" + LegacyDigest(catalog);
        Assert.AreEqual(expected, CharacterCreationMagicResonanceDigest.Compute(catalog));
        long legacy = Allocations(() => LegacyDigest(catalog));
        long actual = Allocations(() => CharacterCreationMagicResonanceDigest.Compute(catalog));
        Console.WriteLine($"Magic digest warm allocations: actual={actual}; legacy={legacy}.");
        Assert.IsTrue(actual < legacy / 3,
            $"Expected bounded catalog sorting buffers: {actual:N0} versus {legacy:N0} bytes.");
        foreach (int size in new[] { 300_000, 1, 65_536, 0 })
        {
            var value = new { z = new string('x', size) + "é😀<>&\"", a = new[] { 1, 2, 3 } };
            string digest = "sha256:" + LegacyDigest(value);
            Parallel.For(0, 4, _ => Assert.AreEqual(digest,
                CharacterCreationMagicResonanceDigest.Compute(value)));
        }
    }

    [TestMethod]
    public void Lifestyle_digest_preserves_legacy_bytes_and_duplicate_key_order()
    {
        foreach (string json in new[]
        {
            "null", "[]", "{}", "[true,false,1,1.0,1e+20,1E+20,-0]",
            """{"z":0,"a":1,"a":2,"nested":{"é":"Zoë 東京 😀","\u00e9":null}}""",
            """{"a":"\u0061\u002f","b":"<>&\"\\\r\n\t"}"""
        })
        {
            using var document = JsonDocument.Parse(json);
            string expected = "sha256:" + LegacyDigest(document.RootElement);
            Assert.AreEqual(expected, ComputeLifestyleDigest(document.RootElement));
            Parallel.For(0, 8, _ => Assert.AreEqual(expected,
                ComputeLifestyleDigest(document.RootElement)));
        }
    }

    [TestMethod]
    public void Lifestyle_digest_observes_mutation_and_serializes_each_snapshot_once()
    {
        var value = State(3);
        string before = ComputeLifestyleDigest(value);
        var values = (Dictionary<string, string>)value.CharacterCreationFoundationDraft!.FollowUpValues;
        string original = values["choice-1"];
        values["choice-1"] += "changed";
        Assert.AreNotEqual(before, ComputeLifestyleDigest(value));
        Assert.AreEqual("sha256:" + LegacyDigest(value), ComputeLifestyleDigest(value));
        values["choice-1"] = original;
        Assert.AreEqual(before, ComputeLifestyleDigest(value));
        var snapshot = new RawEqualityValue("""{"z":2,"a":1}""");
        ComputeLifestyleDigest(snapshot);
        Assert.AreEqual(1, snapshot.Writes);
    }

    [TestMethod]
    public void Lifestyle_digest_rejects_invalid_unicode_and_recovers_buffers()
    {
        foreach (string json in new[] { """{"value":"\uD800"}""", """{"\uDC00":1}""" })
        {
            using var document = JsonDocument.Parse(json);
            Assert.ThrowsExactly<JsonException>(() => LegacyDigest(document.RootElement));
            Assert.ThrowsExactly<JsonException>(() => ComputeLifestyleDigest(document.RootElement));
        }
        Assert.ThrowsExactly<ArgumentException>(() => ComputeLifestyleDigest(double.NaN));
        Assert.Throws<JsonException>(() => ComputeLifestyleDigest(new RawEqualityValue("{")));
        Assert.AreEqual("sha256:" + LegacyDigest(new { valid = true }),
            ComputeLifestyleDigest(new { valid = true }));
    }

    [TestMethod]
    public void Lifestyle_digest_avoids_repeated_graph_and_sorting_allocations()
    {
        var value = Enumerable.Range(0, 1024).Select(i => new
        {
            z = i, y = i + 1, x = i + 2, w = i + 3,
            nested = new { d = true, c = false, b = i, a = "catalog" },
            b = "name", a = "source"
        }).ToArray();
        string expected = "sha256:" + LegacyDigest(value);
        Assert.AreEqual(expected, ComputeLifestyleDigest(value));
        long legacy = Allocations(() => LegacyDigest(value));
        long actual = Allocations(() => ComputeLifestyleDigest(value));
        Console.WriteLine($"Lifestyle digest warm allocations: actual={actual}; legacy={legacy}.");
        Assert.IsTrue(actual < legacy / 3, $"Expected bounded sorting/hash buffers: {actual:N0} versus {legacy:N0} bytes.");
        foreach (int size in new[] { 300_000, 1, 65_536, 0 })
        {
            var text = new { z = new string('x', size) + "é😀<>&\"", a = new[] { 1, 2, 3 } };
            string digest = "sha256:" + LegacyDigest(text);
            Parallel.For(0, 4, _ => Assert.AreEqual(digest, ComputeLifestyleDigest(text)));
        }
    }

    [TestMethod]
    public void Finalization_digest_preserves_legacy_bytes_and_duplicate_key_order()
    {
        foreach (string json in new[]
        {
            "null", "[]", "{}", "[true,false,1,1.0,1e+20,1E+20,-0]",
            """{"z":0,"a":1,"a":2,"nested":{"é":"Zoë 東京 😀","\u00e9":null}}""",
            """{"a":"\u0061\u002f","b":"<>&\"\\\r\n\t"}"""
        })
        {
            using var document = JsonDocument.Parse(json);
            string expected = "sha256:" + LegacyDigest(document.RootElement);
            Assert.AreEqual(expected, CharacterCreationFinalizationDigest.Compute(document.RootElement));
            Parallel.For(0, 8, _ => Assert.AreEqual(expected,
                CharacterCreationFinalizationDigest.Compute(document.RootElement)));
        }
    }

    [TestMethod]
    public void Finalization_digest_observes_mutation_and_serializes_each_snapshot_once()
    {
        var value = State(3);
        string before = CharacterCreationFinalizationDigest.Compute(value);
        var values = (Dictionary<string, string>)value.CharacterCreationFoundationDraft!.FollowUpValues;
        string original = values["choice-1"];
        values["choice-1"] += "changed";
        Assert.AreNotEqual(before, CharacterCreationFinalizationDigest.Compute(value));
        Assert.AreEqual("sha256:" + LegacyDigest(value), CharacterCreationFinalizationDigest.Compute(value));
        values["choice-1"] = original;
        Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(value));
        var snapshot = new RawEqualityValue("""{"z":2,"a":1}""");
        CharacterCreationFinalizationDigest.Compute(snapshot);
        Assert.AreEqual(1, snapshot.Writes);
    }

    [TestMethod]
    public void Finalization_digest_rejects_invalid_unicode_and_recovers_buffers()
    {
        foreach (string json in new[] { """{"value":"\uD800"}""", """{"\uDC00":1}""" })
        {
            using var document = JsonDocument.Parse(json);
            Assert.ThrowsExactly<JsonException>(() => LegacyDigest(document.RootElement));
            Assert.ThrowsExactly<JsonException>(() => CharacterCreationFinalizationDigest.Compute(document.RootElement));
        }
        Assert.ThrowsExactly<ArgumentException>(() => CharacterCreationFinalizationDigest.Compute(double.NaN));
        Assert.Throws<JsonException>(() => CharacterCreationFinalizationDigest.Compute(new RawEqualityValue("{")));
        Assert.AreEqual("sha256:" + LegacyDigest(new { valid = true }),
            CharacterCreationFinalizationDigest.Compute(new { valid = true }));
    }

    [TestMethod]
    public void Finalization_digest_avoids_repeated_graph_and_sorting_allocations()
    {
        var value = Enumerable.Range(0, 1024).Select(i => new
        {
            z = i, y = i + 1, x = i + 2, w = i + 3,
            nested = new { d = true, c = false, b = i, a = "catalog" },
            b = "name", a = "source"
        }).ToArray();
        string expected = "sha256:" + LegacyDigest(value);
        Assert.AreEqual(expected, CharacterCreationFinalizationDigest.Compute(value));
        long legacy = Allocations(() => LegacyDigest(value));
        long actual = Allocations(() => CharacterCreationFinalizationDigest.Compute(value));
        Console.WriteLine($"Finalization digest warm allocations: actual={actual}; legacy={legacy}.");
        Assert.IsTrue(actual < legacy / 3, $"Expected bounded sorting/hash buffers: {actual:N0} versus {legacy:N0} bytes.");
        foreach (int size in new[] { 300_000, 1, 65_536, 0 })
        {
            var text = new { z = new string('x', size) + "é😀<>&\"", a = new[] { 1, 2, 3 } };
            string digest = "sha256:" + LegacyDigest(text);
            Parallel.For(0, 4, _ => Assert.AreEqual(digest, CharacterCreationFinalizationDigest.Compute(text)));
        }
    }

    [TestMethod]
    public void Origin_acceptance_digest_preserves_legacy_bytes_and_duplicate_key_order()
    {
        foreach (string json in new[]
        {
            "null", "[]", "{}", "[true,false,1,1.0,1e+20,1E+20,-0]",
            """{"z":0,"a":1,"a":2,"nested":{"é":"Zoë 東京 😀","\u00e9":null}}""",
            """{"a":"\u0061\u002f","b":"<>&\"\\\r\n\t"}"""
        })
        {
            using var document = JsonDocument.Parse(json);
            string expected = LegacyDigest(document.RootElement);
            Assert.AreEqual(expected, LifeModuleDecisionAcceptanceIntegrity.ComputeCanonicalDigest(document.RootElement));
            Parallel.For(0, 8, _ => Assert.AreEqual(expected,
                LifeModuleDecisionAcceptanceIntegrity.ComputeCanonicalDigest(document.RootElement)));
        }
    }

    [TestMethod]
    public void Origin_acceptance_digest_observes_mutation_and_returns_no_shared_authority()
    {
        var value = State(3);
        string before = LifeModuleDecisionAcceptanceIntegrity.ComputeCanonicalDigest(value);
        var values = (Dictionary<string, string>)value.CharacterCreationFoundationDraft!.FollowUpValues;
        string original = values["choice-1"];
        values["choice-1"] += "changed";
        Assert.AreNotEqual(before, LifeModuleDecisionAcceptanceIntegrity.ComputeCanonicalDigest(value));
        Assert.AreEqual(LegacyDigest(value), LifeModuleDecisionAcceptanceIntegrity.ComputeCanonicalDigest(value));
        values["choice-1"] = original;
        Assert.AreEqual(before, LifeModuleDecisionAcceptanceIntegrity.ComputeCanonicalDigest(value));
        var singleSnapshot = new RawEqualityValue("""{"z":2,"a":1}""");
        LifeModuleDecisionAcceptanceIntegrity.ComputeCanonicalDigest(singleSnapshot);
        Assert.AreEqual(1, singleSnapshot.Writes);
    }

    [TestMethod]
    public void Origin_acceptance_digest_rejects_invalid_unicode_and_recovers_rented_buffers()
    {
        foreach (string json in new[] { """{"value":"\uD800"}""", """{"\uDC00":1}""" })
        {
            using var document = JsonDocument.Parse(json);
            Assert.ThrowsExactly<JsonException>(() => LegacyDigest(document.RootElement));
            Assert.ThrowsExactly<JsonException>(() =>
                LifeModuleDecisionAcceptanceIntegrity.ComputeCanonicalDigest(document.RootElement));
        }
        var value = new { valid = "after failed hashing" };
        Assert.AreEqual(LegacyDigest(value), LifeModuleDecisionAcceptanceIntegrity.ComputeCanonicalDigest(value));
    }

    [TestMethod]
    public void Origin_acceptance_digest_avoids_repeated_graph_and_sorting_allocations()
    {
        var value = Enumerable.Range(0, 1024).Select(i => new
        {
            z = i, y = i + 1, x = i + 2, w = i + 3,
            nested = new { d = true, c = false, b = i, a = "catalog" },
            b = "name", a = "source"
        }).ToArray();
        string expected = LegacyDigest(value);
        Assert.AreEqual(expected, LifeModuleDecisionAcceptanceIntegrity.ComputeCanonicalDigest(value));
        long legacy = Allocations(() => LegacyDigest(value));
        long actual = Allocations(() => LifeModuleDecisionAcceptanceIntegrity.ComputeCanonicalDigest(value));
        Console.WriteLine($"Origin acceptance digest warm allocations: actual={actual}; legacy={legacy}.");
        Assert.IsTrue(actual < legacy / 3, $"Expected bounded sorting/hash buffers: {actual:N0} versus {legacy:N0} bytes.");
        foreach (int size in new[] { 300_000, 1, 65_536, 0 })
        {
            var text = new { z = new string('x', size) + "é😀<>&\"", a = new[] { 1, 2, 3 } };
            string digest = LegacyDigest(text);
            Parallel.For(0, 4, _ => Assert.AreEqual(digest,
                LifeModuleDecisionAcceptanceIntegrity.ComputeCanonicalDigest(text)));
        }
    }

    [TestMethod]
    public void Magic_source_node_digest_preserves_raw_XML_and_legacy_canonical_bytes()
    {
        foreach (string? kind in new string?[] { "metatype", "tradition", "stream", "adept-power", "spell", "complex-form", "é\"😀", null })
        foreach (string? xml in new string?[] { null, "", "<spell>\n  <name>Zoë 東京 😀</name>\n</spell>",
                     "é <>&\"\\\r\n\t\ud800", new string('x', 300_000) + "é😀" })
        {
            string? inputs = xml is null ? null : "sha256:" + new string('a', 64);
            string? id = xml is null ? null : "source-\"é😀";
            var reference = new
            {
                Schema = $"chummer.sr5.standard_priority_magic_resonance_{kind}_source.v1",
                EffectiveInputsDigest = inputs, SourceId = id, RawNode = xml
            };
            string expected = "sha256:" + LegacyDigest(reference);
            Assert.AreEqual(expected, CharacterCreationMagicResonanceDigest.ComputeSourceNodeDigest(kind!, inputs!, id!, xml!));
            Parallel.For(0, 4, _ => Assert.AreEqual(expected,
                CharacterCreationMagicResonanceDigest.ComputeSourceNodeDigest(kind!, inputs!, id!, xml!)));
        }
        string before = CharacterCreationMagicResonanceDigest.ComputeSourceNodeDigest("spell", "source", "id", "<spell> </spell>");
        Assert.AreNotEqual(before, CharacterCreationMagicResonanceDigest.ComputeSourceNodeDigest("spell", "source", "id", "<spell></spell>"));
        Assert.AreNotEqual(before, CharacterCreationMagicResonanceDigest.ComputeSourceNodeDigest("spell", "changed", "id", "<spell> </spell>"));
        Assert.AreNotEqual(before, CharacterCreationMagicResonanceDigest.ComputeSourceNodeDigest("spell", "source", "changed", "<spell> </spell>"));
        Assert.AreNotEqual(before, CharacterCreationMagicResonanceDigest.ComputeSourceNodeDigest("stream", "source", "id", "<spell> </spell>"));
    }

    [TestMethod]
    public void Magic_source_node_digest_avoids_DOM_allocations_for_large_rows()
    {
        string xml = new string('x', 300_000) + "é😀<>&\"";
        Func<string> direct = () => CharacterCreationMagicResonanceDigest.ComputeSourceNodeDigest("spell", "inputs", "id", xml);
        Func<string> legacy = () => CharacterCreationMagicResonanceDigest.Compute(new
        {
            Schema = "chummer.sr5.standard_priority_magic_resonance_spell_source.v1",
            EffectiveInputsDigest = "inputs", SourceId = "id", RawNode = xml
        });
        Assert.AreEqual(legacy(), direct());
        long directBytes = Allocations(direct);
        long legacyBytes = Allocations(legacy);
        Console.WriteLine($"Magic source-node allocation: direct={directBytes}; DOM={legacyBytes}.");
        Assert.IsTrue(directBytes < 4096, $"Fixed-shape source digest allocated {directBytes:N0} bytes after warmup.");
        Assert.AreEqual(legacy(), direct());
    }

    [TestMethod]
    public void Foundation_equality_preserves_canonical_keys_duplicates_arrays_and_numeric_tokens()
    {
        (string Left, string Right, bool Equal)[] cases =
        [
            ("null", "null", true),
            ("null", "{}", false),
            ("""{"z":2,"a":{"y":null,"x":[true,false,"é😀"]}}""",
             """{"a":{"x":[true,false,"\u00e9\ud83d\ude00"],"y":null},"z":2}""", true),
            ("""{"z":0,"a":1,"a":2}""", """{"a":1,"z":0,"a":2}""", true),
            ("""{"a":1,"a":2}""", """{"a":2,"a":1}""", false),
            ("""{"é":1,"\u00e9":2}""", """{"é":2,"é":1}""", false),
            ("[1,2]", "[2,1]", false),
            ("[1,2]", "[1,2,3]", false),
            ("1", "1.0", false),
            ("1e+20", "1E+20", false),
            ("0", "-0", false),
            ("""{"value":"\u0061\u002f"}""", """{"value":"a/"}""", true)
        ];
        foreach (var pair in cases)
        {
            using var left = JsonDocument.Parse(pair.Left);
            using var right = JsonDocument.Parse(pair.Right);
            Assert.AreEqual(pair.Equal, LegacyDigest(left.RootElement) == LegacyDigest(right.RootElement));
            Assert.AreEqual(pair.Equal, CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(
                left.RootElement, right.RootElement), $"{pair.Left} versus {pair.Right}");
        }
    }

    [TestMethod]
    public void Foundation_equality_observes_mutated_catalogs_without_caching_reference_identity()
    {
        var left = State(3);
        var right = State(3);
        Assert.IsTrue(CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(left, right));
        var values = (Dictionary<string, string>)right.CharacterCreationFoundationDraft!.FollowUpValues;
        values["choice-1"] += "changed";
        Assert.IsFalse(CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(left, right));
        values["choice-1"] = left.CharacterCreationFoundationDraft!.FollowUpValues["choice-1"];
        Assert.IsTrue(CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(left, right));
        Parallel.For(0, 8, _ => Assert.IsTrue(
            CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(left, right)));
    }

    [TestMethod]
    public void Foundation_equality_does_not_accept_identical_invalid_values()
    {
        foreach (string json in new[] { """{"value":"\uD800"}""", """{"\uDC00":1}""" })
        {
            using var invalid = JsonDocument.Parse(json);
            Assert.ThrowsExactly<JsonException>(() =>
                CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(invalid.RootElement, invalid.RootElement));
        }
        Assert.ThrowsExactly<ArgumentException>(() =>
            CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(double.NaN, double.NaN));
        var changing = new ChangingEqualityValue();
        Assert.IsFalse(CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(changing, changing));
        Assert.AreEqual(2, changing.Reads, "Even the same object must be freshly serialized for each side.");
    }

    [TestMethod]
    public void Foundation_equality_rejects_raw_converter_output_like_the_existing_digest()
    {
        foreach (string json in new[] { "{", """{"value":"\uD800"}""", """{"\uDC00":1}""" })
        {
            var invalid = new RawEqualityValue(json);
            var expected = Assert.Throws<Exception>(() =>
                CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(invalid));
            Assert.IsTrue(expected is JsonException or InvalidOperationException,
                "The reference digest must reject invalid JSON/Unicode, not fail for an unrelated reason.");
            var actual = Assert.Throws<Exception>(() =>
                CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(invalid, invalid));
            Assert.AreEqual(expected.GetType(), actual.GetType());
            Assert.IsTrue(CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(
                new { valid = "after failed construction" }, new { valid = "after failed construction" }));
        }
    }

    [TestMethod]
    public void Foundation_equality_fallback_uses_each_serialized_snapshot_exactly_once()
    {
        var left = new RawEqualityValue("""{"z":2,"a":1}""");
        var right = new RawEqualityValue("""{"a":1,"z":2}""");
        Assert.IsTrue(CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(left, right));
        Assert.AreEqual(1, left.Writes);
        Assert.AreEqual(1, right.Writes);
    }

    [TestMethod]
    public void Foundation_equality_reuses_buffers_across_large_values_fallback_and_parallel_calls()
    {
        foreach (int length in new[] { 0, 15, 4096, 65536, 300000, 1 })
        {
            string value = new string('x', length) + "é😀<>&\"\\\r\n\t";
            var left = new Dictionary<string, string> { ["z"] = value, ["a"] = "tail" };
            var right = new Dictionary<string, string> { ["a"] = "tail", ["z"] = value };
            Parallel.For(0, 4, _ =>
            {
                Assert.IsTrue(CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(left, left));
                Assert.IsTrue(CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(left, right));
            });
            right["z"] += "changed";
            Assert.IsFalse(CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(left, right));
        }
    }

    [TestMethod]
    public void Foundation_equality_bounds_allocations_for_identical_large_catalogs()
    {
        var left = Enumerable.Range(0, 1024).Select(i => new
        {
            z = i, y = i + 1, x = i + 2, w = i + 3,
            nested = new { d = true, c = false, b = i, a = "catalog" },
            b = "name", a = "source"
        }).ToArray();
        var right = left.ToArray();
        Func<string> hashed = () => string.Equals(
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(left),
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(right),
            StringComparison.Ordinal).ToString();
        Func<string> compared = () => CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(left, right).ToString();
        Assert.AreEqual(bool.TrueString, hashed());
        Assert.AreEqual(bool.TrueString, compared());
        long hashBytes = Allocations(hashed);
        long equalityBytes = Allocations(compared);
        Console.WriteLine($"Canonical equality warm allocation: equality={equalityBytes}; two-digests={hashBytes}.");
        // Canonical hashing also reuses property layouts now. Keep a fixed
        // allocation bound instead of requiring another optimized path to
        // allocate at least four times as much as equality.
        Assert.IsTrue(equalityBytes < 16_384,
            $"Identical catalogs must avoid per-row copies: {equalityBytes:N0} bytes.");
    }

    private sealed class ChangingEqualityValue
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public int Reads { get; private set; }
        public int Value => ++Reads;
    }

    [System.Text.Json.Serialization.JsonConverter(typeof(RawEqualityValueConverter))]
    private sealed class RawEqualityValue(string json)
    {
        public string Json { get; } = json;
        public int Writes { get; set; }
    }

    private sealed class RawEqualityValueConverter : System.Text.Json.Serialization.JsonConverter<RawEqualityValue>
    {
        public override RawEqualityValue Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, RawEqualityValue value, JsonSerializerOptions options)
        {
            value.Writes++;
            writer.WriteRawValue(value.Json, skipInputValidation: true);
        }
    }

    [TestMethod]
    public void Skill_projection_digest_preserves_legacy_scalars_nested_arrays_and_flags()
    {
        foreach (string? text in new[] { null, "", "Zoë 東京 😀 e\u0301 é <>&\"\\\r\n\t", "\ud800",
                     new string('x', 300_000) + "é😀\"" })
        {
            var input = SkillProjection(text!);
            string expected = "sha256:" + LegacyDigest(input);
            Assert.AreEqual(expected, input.Digest());
            Parallel.For(0, 4, _ => Assert.AreEqual(expected, input.Digest()));
        }
        var digests = new HashSet<string>(StringComparer.Ordinal);
        for (int flags = 0; flags < 128; flags++)
        {
            var input = SkillProjection("Skill") with
            {
                IsExotic = (flags & 1) != 0, CanDefault = (flags & 2) != 0,
                IgnoresSourceDisabled = (flags & 4) != 0, RequiresGroundMovement = (flags & 8) != 0,
                RequiresSwimMovement = (flags & 16) != 0, RequiresFlyMovement = (flags & 32) != 0,
                CanBeNativeLanguage = (flags & 64) != 0, Specializations = [], SourceAnchorIds = []
            };
            Assert.AreEqual("sha256:" + LegacyDigest(input), input.Digest());
            Assert.IsTrue(digests.Add(input.Digest()), "Every capability bit must remain bound.");
        }
    }

    [TestMethod]
    public void Skill_projection_digest_recomputes_mutable_inputs_and_preserves_array_order()
    {
        var input = SkillProjection("Skill");
        var specializations = (CharacterCreationSkillSpecializationOption[])input.Specializations;
        var anchors = (string[])input.SourceAnchorIds;
        string before = input.Digest();
        specializations[0] = specializations[0] with { Name = "Changed specialization" };
        Assert.AreNotEqual(before, input.Digest());
        Assert.AreEqual("sha256:" + LegacyDigest(input), input.Digest());
        before = input.Digest();
        Array.Reverse(specializations);
        Assert.AreNotEqual(before, input.Digest());
        Assert.AreEqual("sha256:" + LegacyDigest(input), input.Digest());
        before = input.Digest();
        anchors[0] = "changed source";
        Assert.AreNotEqual(before, input.Digest());
        Assert.AreEqual("sha256:" + LegacyDigest(input), input.Digest());
        before = input.Digest();
        Array.Reverse(anchors);
        Assert.AreNotEqual(before, input.Digest());
        Assert.AreEqual("sha256:" + LegacyDigest(input), input.Digest());
        Assert.AreNotEqual(input.Digest(), (input with { SkillGroup = string.Empty }).Digest());
        Assert.ThrowsExactly<ArgumentNullException>(() => (input with { Specializations = null! }).Digest());
        Assert.ThrowsExactly<ArgumentNullException>(() => (input with { SourceAnchorIds = null! }).Digest());
    }

    [TestMethod]
    public void Skill_projection_digest_avoids_JSON_DOM_and_output_copy_allocations()
    {
        var input = SkillProjection(new string('x', 4096) + "é😀");
        string expected = "sha256:" + LegacyDigest(input);
        Assert.AreEqual(expected, input.Digest());
        long legacy = Allocations(() => LegacyDigest(input));
        long direct = Allocations(input.Digest);
        Console.WriteLine($"Skill projection warm allocation: direct={direct}; legacy={legacy}.");
        Assert.IsTrue(direct < legacy / 4, $"Skill projection {direct:N0}; legacy {legacy:N0}.");
        Assert.AreEqual(expected, input.Digest());
    }

    private static SkillProjectionInput SkillProjection(string text) => new(
        "sha256:" + new string('a', 64), "source-id", "active", text, "Combat Active", "AGI", null, false,
        new CharacterCreationSkillSpecializationOption[] { new("option-z", text, "source-z"), null!, new("option-a", "", null!) },
        new string[] { "source-z", null!, "source-a", "source-z" });

    private sealed record SkillProjectionInput(
        string EffectiveSkillsInputsDigest, string SourceSkillId, string Kind, string Name,
        string Category, string DefaultAttribute, string? SkillGroup, bool IsExotic,
        IReadOnlyList<CharacterCreationSkillSpecializationOption> Specializations,
        IReadOnlyList<string> SourceAnchorIds, bool CanDefault = false, bool IgnoresSourceDisabled = false,
        bool RequiresGroundMovement = false, bool RequiresSwimMovement = false,
        bool RequiresFlyMovement = false, bool CanBeNativeLanguage = false)
    {
        public string Schema => CharacterCreationSkillsSchemas.CatalogProjectionV2;

        public string Digest() => CharacterCreationStandardPrioritySkillsRules.ComputeCatalogProjectionDigest(
            EffectiveSkillsInputsDigest, SourceSkillId, Kind, Name, Category, DefaultAttribute, SkillGroup,
            IsExotic, Specializations, SourceAnchorIds, CanDefault, IgnoresSourceDisabled,
            RequiresGroundMovement, RequiresSwimMovement, RequiresFlyMovement, CanBeNativeLanguage);
    }

    [TestMethod]
    public void Auxiliary_digest_preserves_legacy_bytes_for_empty_nested_and_large_states()
    {
        Assert.AreEqual(LegacyDigest(WorkspaceDocumentAuxiliaryState.Empty),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(null));
        foreach (var state in new[] { WorkspaceDocumentAuxiliaryState.Empty, State(3), State(256),
                     new WorkspaceDocumentAuxiliaryState(CharacterCreationFinalizationArchive: new(State(3))) })
        {
            string expected = LegacyDigest(state);
            Assert.AreEqual(expected, WorkspaceDocumentAuxiliaryStateDigest.Compute(state));
            Assert.AreEqual(expected, WorkspaceDocumentAuxiliaryStateDigest.Compute(
                JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>(JsonSerializer.Serialize(state))));
        }
    }

    [TestMethod]
    public void Auxiliary_metadata_defers_unrelated_sr6_decision_graph_until_a_value_is_read()
    {
        // Inspect the primary generated contract, not process-wide timing or
        // test-order-dependent static initialization. SR6 decisions must be an
        // opaque converter leaf here; their own contract is used on demand.
        var property = typeof(WorkspaceDocumentAuxiliaryStateJsonConverter).GetProperty("TypeInfo",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var auxiliary = (System.Text.Json.Serialization.Metadata.JsonTypeInfo)property.GetValue(null)!;
        var decision = auxiliary.Options.GetTypeInfo(typeof(Sr6CreationFoundationDecision));
        Assert.AreEqual(System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.None, decision.Kind);
        Assert.IsTrue(auxiliary.Options.IsReadOnly);
        Assert.AreEqual(0, auxiliary.Options.Converters.Count,
            "A global converter disables generated writers for every SR5 child contract.");
        var fastPath = typeof(System.Text.Json.Serialization.Metadata.JsonTypeInfo).GetProperty(
            "CanUseSerializeHandler", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        foreach (var type in new[] { typeof(CharacterCreationSkillsDraft), typeof(CharacterCreationGearDraft) })
            Assert.IsTrue((bool)fastPath.GetValue(auxiliary.Options.GetTypeInfo(type))!,
                $"The generated {type.Name} writer was disabled by unrelated lazy SR6 metadata.");
    }

    [TestMethod]
    public void Auxiliary_generated_converter_preserves_default_wire_shape_and_fresh_reads()
    {
        var options = new JsonSerializerOptions();
        options.Converters.Add(new WorkspaceDocumentAuxiliaryStateJsonConverter());
        foreach (WorkspaceDocumentAuxiliaryState? state in new WorkspaceDocumentAuxiliaryState?[]
                 { null, WorkspaceDocumentAuxiliaryState.Empty, State(3), State(256),
                     new(CharacterCreationFinalizationArchive: new(State(3))) })
        {
            string json = JsonSerializer.Serialize(state);
            Assert.AreEqual(json, JsonSerializer.Serialize(state, options));
            var first = JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>(json, options);
            var second = JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>(json, options);
            Assert.AreEqual(json, JsonSerializer.Serialize(first));
            Assert.AreEqual(json, JsonSerializer.Serialize(second));
            if (state is not null)
            {
                Assert.AreNotSame(first, second);
                Assert.AreEqual(LegacyDigest(state), WorkspaceDocumentAuxiliaryStateDigest.Compute(first));
            }
        }
        Assert.ThrowsExactly<JsonException>(() =>
            JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>(
                """{"CharacterCreationFoundationDraft": []}""", options));
        Assert.AreEqual(LegacyDigest(WorkspaceDocumentAuxiliaryState.Empty),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(
                JsonSerializer.Deserialize<WorkspaceDocumentAuxiliaryState>("{}", options)));
    }

    [TestMethod]
    public void Foundation_digest_preserves_ordinal_keys_array_order_and_all_JSON_value_kinds()
    {
        using var document = JsonDocument.Parse("""
            {"z":null,"Z":true,"a":false,"é":"Zoë 東京 😀 e\u0301 é <>&\"\\\r\n\t",
             "nested":{"z":2.00,"a":-0,"A":1e+20},"items":[null,true,false,1,2.5,"text",{},[]]}
            """);
        var value = document.RootElement;
        string expected = "sha256:" + LegacyDigest(value);
        Assert.AreEqual(expected, CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(value));
        Assert.AreEqual(CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(new { z = 2, a = 1 }),
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(new { a = 1, z = 2 }));
        Assert.AreNotEqual(CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(new[] { 1, 2 }),
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(new[] { 2, 1 }));
        Parallel.For(0, 8, _ => Assert.AreEqual(expected,
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(value)));
    }

    [TestMethod]
    public void Canonical_digest_keeps_long_single_values_and_observes_caller_mutation()
    {
        var state = State(1);
        var values = (Dictionary<string, string>)state.CharacterCreationFoundationDraft!.FollowUpValues;
        values["long"] = new string('x', 300_000) + "é😀\"";
        string before = WorkspaceDocumentAuxiliaryStateDigest.Compute(state);
        Assert.AreEqual(LegacyDigest(state), before);
        Assert.AreEqual("sha256:" + before,
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(state));
        values["long"] += "changed";
        Assert.AreNotEqual(before, WorkspaceDocumentAuxiliaryStateDigest.Compute(state));
        Assert.AreEqual(LegacyDigest(state), WorkspaceDocumentAuxiliaryStateDigest.Compute(state));
        Assert.AreEqual("sha256:" + LegacyDigest(state),
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(state));
    }

    [TestMethod]
    public void Large_creation_digests_do_not_allocate_a_second_complete_output_buffer()
    {
        var state = State(512);
        string expected = LegacyDigest(state);
        // Warm serializer metadata and pooled buffers before comparing allocations,
        // not wall-clock timings. Fixture construction is outside the measurement.
        WorkspaceDocumentAuxiliaryStateDigest.Compute(state);
        CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(state);
        long legacy = Allocations(() => LegacyDigest(state));
        long auxiliary = Allocations(() => WorkspaceDocumentAuxiliaryStateDigest.Compute(state));
        long foundation = Allocations(() => CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(state));
        Assert.IsTrue(auxiliary < legacy * 0.8, $"Auxiliary {auxiliary:N0}; buffered legacy {legacy:N0}.");
        Assert.IsTrue(foundation < legacy * 0.8, $"Foundation {foundation:N0}; buffered legacy {legacy:N0}.");
        Assert.AreEqual(expected, WorkspaceDocumentAuxiliaryStateDigest.Compute(state));
        Assert.AreEqual("sha256:" + expected,
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(state));
    }

    [TestMethod]
    public void Foundation_digest_reuses_output_buffer_for_large_single_values()
    {
        var value = new { text = new string('x', 300_000) + "é😀\"", tail = new[] { 1, 2, 3 } };
        string expected = "sha256:" + LegacyDigest(value);
        Assert.AreEqual(expected, CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(value));
        long allocated = Allocations(() => CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(value));
        // Neither scalar traversal nor the UTF-8 output buffer should require
        // another large text/output copy after the scratch buffers are warm.
        Assert.IsTrue(allocated < 1_000_000, $"Canonical digest allocated {allocated:N0} bytes.");
        for (int i = 0; i < 3; i++)
        {
            Assert.AreEqual(expected, CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(value));
            Assert.AreEqual("sha256:" + LegacyDigest(new { small = i }),
                CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(new { small = i }));
        }
        Parallel.For(0, 4, _ => Assert.AreEqual(expected,
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(value)));
    }

    [TestMethod]
    public void Foundation_digest_keeps_stable_duplicate_property_order()
    {
        using var document = JsonDocument.Parse("""
            {"z":0,"a":1,"a":2,"b":3,"a":4,"d":5,"a":6,"f":7,"a":8,
             "h":9,"a":10,"j":11,"a":12,"l":13,"a":14,"n":15,"a":16,
             "nested":{"é":1,"\u00e9":2,"z":3,"é":4},"A":17,"a":18}
            """);
        string expected = "sha256:" + LegacyDigest(document.RootElement);
        for (int i = 0; i < 3; i++)
            Assert.AreEqual(expected,
                CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(document.RootElement));
        Parallel.For(0, 8, _ => Assert.AreEqual(expected,
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(document.RootElement)));
    }

    [TestMethod]
    public void Foundation_digest_keeps_nested_properties_across_scratch_buffer_sizes()
    {
        foreach (int count in new[] { 0, 1, 15, 16, 17, 128, 1, 0 })
        {
            var properties = Enumerable.Range(0, count).Reverse().ToDictionary(
                i => "key-" + i, i => new { z = i, a = new { value = i }, empty = new { } });
            var value = new { z = properties, a = new[] { properties, properties } };
            string expected = "sha256:" + LegacyDigest(value);
            Assert.AreEqual(expected, CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(value));
        }
    }

    [TestMethod]
    public void Foundation_digest_bounds_allocations_for_many_small_catalog_objects()
    {
        var value = Enumerable.Range(0, 1024).Select(i => new
        {
            z = i, y = i + 1, x = i + 2, w = i + 3,
            nested = new { d = true, c = false, b = i, a = "catalog" },
            b = "name", a = "source"
        }).ToArray();
        string expected = "sha256:" + LegacyDigest(value);
        Assert.AreEqual(expected, CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(value));
        long legacy = Allocations(() => LegacyDigest(value));
        long allocated = Allocations(() => CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(value));
        Assert.IsTrue(allocated < legacy * 0.65,
            $"Catalog digest allocated {allocated:N0}; original canonical traversal {legacy:N0}.");
        Assert.AreEqual(expected, CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(value));
    }

    [TestMethod]
    public void Gear_direct_digests_preserve_canonical_bytes_across_large_values_and_reused_buffers()
    {
        foreach (int length in new[] { 0, 15, 4096, 65536, 300000, 1 })
        {
            string xml = new string('x', length) + "Zoë 東京 😀 e\u0301 é <>&\"\\\r\n\t";
            var option = GearDigestOption(xml);
            Assert.AreEqual(CharacterCreationGearRules.Compute(new
                { Schema = "chummer.sr5.creation-gear.source-node.v1", Xml = xml }),
                CharacterCreationGearRules.ComputeSourceNodeDigest(xml));
            Assert.AreEqual(CharacterCreationGearRules.Compute(option with { OptionDigest = string.Empty }),
                CharacterCreationGearRules.ComputeOptionDigest(option));
            var authority = GearDigestAuthority([option, null!]);
            string expected = CharacterCreationGearRules.Compute(authority with { AuthorityDigest = string.Empty });
            Assert.AreEqual(expected, CharacterCreationGearRules.ComputeAuthorityDigest(authority));
            Parallel.For(0, 4, _ => Assert.AreEqual(expected,
                CharacterCreationGearRules.ComputeAuthorityDigest(authority)));
        }
    }

    [TestMethod]
    public void Gear_direct_digests_preserve_nested_sources_and_focus_legacy_bytes()
    {
        const string unusual = "Zoë 東京 😀 e\u0301 é <>&\"\\/\0\b\f\r\n\t\u2028\u2029\uD800x\uDC00";
        var source = new CharacterCreationGearIncludedSource(
            Guid.Parse("abcdef01-2345-6789-abcd-ef0123456789"), unusual, unusual);
        var focus = new CharacterCreationFocusSource(source.SourceId, unusual, unusual,
            int.MinValue, int.MaxValue, "Rating * 1.00 " + unusual, "-0 " + unusual,
            unusual, unusual, false);
        IReadOnlyList<CharacterCreationGearIncludedSource>?[] includedVariants =
        [
            null,
            Array.Empty<CharacterCreationGearIncludedSource>(),
            new[] { source, new CharacterCreationGearIncludedSource(Guid.Empty, "", "") }
        ];
        CharacterCreationFocusSource?[] focusVariants =
        [
            null,
            focus,
            focus with
            {
                SourceId = Guid.Empty, Name = "", Category = "", MinimumRating = 0, MaximumRating = 0,
                CostExpression = "0.00", AvailabilityExpression = "1E+20", SourceBook = "", Page = "",
                SelectTradition = true, RequiredQuality1253 = ""
            },
            focus with { MinimumRating = 1, MaximumRating = 6, RequiredQuality1253 = unusual }
        ];
        foreach (var included in includedVariants)
        foreach (var focusSource in focusVariants)
        {
            var option = GearDigestOption("<gear />") with { IncludedSources = included, FocusSource = focusSource };
            Assert.AreEqual("sha256:" + LegacyDigest(option with { OptionDigest = string.Empty }),
                CharacterCreationGearRules.ComputeOptionDigest(option));
            var authority = GearDigestAuthority([option, GearDigestOption("<plain />")]);
            Assert.AreEqual("sha256:" + LegacyDigest(authority with { AuthorityDigest = string.Empty }),
                CharacterCreationGearRules.ComputeAuthorityDigest(authority));
        }
    }

    [TestMethod]
    public void Gear_direct_digests_observe_nested_source_mutation_and_focus_replacement()
    {
        var included = new List<CharacterCreationGearIncludedSource>
        {
            new(Guid.Empty, "<first />", "first-digest"),
            new(Guid.Parse("abcdef01-2345-6789-abcd-ef0123456789"), "<second />", "second-digest")
        };
        var focus = new CharacterCreationFocusSource(Guid.Empty, "Focus", "Foci", 1, 6,
            "Rating * 1000", "Rating", "SR5", "1", false);
        var options = new[] { GearDigestOption("<gear />") with { IncludedSources = included, FocusSource = focus } };
        var authority = GearDigestAuthority(options);
        string? previousOption = null;
        string? previousAuthority = null;
        void AssertFreshDigests()
        {
            string optionDigest = CharacterCreationGearRules.ComputeOptionDigest(options[0]);
            string authorityDigest = CharacterCreationGearRules.ComputeAuthorityDigest(authority);
            Assert.AreEqual("sha256:" + LegacyDigest(options[0] with { OptionDigest = string.Empty }), optionDigest);
            Assert.AreEqual("sha256:" + LegacyDigest(authority with { AuthorityDigest = string.Empty }), authorityDigest);
            Assert.AreNotEqual(previousOption, optionDigest);
            Assert.AreNotEqual(previousAuthority, authorityDigest);
            previousOption = optionDigest;
            previousAuthority = authorityDigest;
        }

        AssertFreshDigests();
        included[0] = included[0] with { SourceNodeXml = "<changed>é😀&amp;\r\n</changed>" };
        AssertFreshDigests();
        included[0] = included[0] with { SourceNodeDigest = "changed-digest" };
        AssertFreshDigests();
        included[0] = included[0] with { SourceId = included[1].SourceId };
        AssertFreshDigests();
        included.Reverse();
        AssertFreshDigests();
        included.Add(new(Guid.Empty, "<third />", "third-digest"));
        AssertFreshDigests();
        included.Clear();
        AssertFreshDigests();
        options[0] = options[0] with { IncludedSources = null };
        AssertFreshDigests();
        options[0] = options[0] with
        {
            IncludedSources = new[] { new CharacterCreationGearIncludedSource(Guid.Empty, "", "") }
        };
        AssertFreshDigests();
        options[0] = options[0] with { FocusSource = focus with { RequiredQuality1253 = "" } };
        AssertFreshDigests();
        options[0] = options[0] with { FocusSource = focus with { RequiredQuality1253 = "é😀<>&\"\\\r\n" } };
        AssertFreshDigests();
        options[0] = options[0] with
        {
            FocusSource = focus with { MinimumRating = 0, MaximumRating = int.MaxValue, SelectTradition = true }
        };
        AssertFreshDigests();
        options[0] = options[0] with { FocusSource = null };
        AssertFreshDigests();
        options[0] = options[0] with { FocusSource = focus };
        AssertFreshDigests();
    }

    [TestMethod]
    public void Auxiliary_digest_reuses_output_buffer_for_large_single_values()
    {
        var state = State(1);
        var values = (Dictionary<string, string>)state.CharacterCreationFoundationDraft!.FollowUpValues;
        values["long"] = new string('x', 300_000) + "é😀";
        string expected = LegacyDigest(state);
        Assert.AreEqual(expected, WorkspaceDocumentAuxiliaryStateDigest.Compute(state));
        long allocated = Allocations(() => WorkspaceDocumentAuxiliaryStateDigest.Compute(state));
        Console.WriteLine($"Auxiliary digest warm allocation: {allocated:N0} bytes.");
        Assert.IsTrue(allocated < 1_000_000, $"Auxiliary digest allocated {allocated:N0} bytes after warmup.");
        Parallel.For(0, 4, _ => Assert.AreEqual(expected, WorkspaceDocumentAuxiliaryStateDigest.Compute(state)));
        values["long"] += "changed";
        Assert.AreNotEqual(expected, WorkspaceDocumentAuxiliaryStateDigest.Compute(state));
        Assert.AreEqual(LegacyDigest(state), WorkspaceDocumentAuxiliaryStateDigest.Compute(state));
    }

    [TestMethod]
    public void Gear_catalog_digest_does_not_allocate_a_complete_output_copy_or_cache_mutable_inputs()
    {
        var options = Enumerable.Repeat(GearDigestOption(new string('x', 16384)), 128).ToArray();
        var authority = GearDigestAuthority(options);
        string expected = CharacterCreationGearRules.Compute(authority with { AuthorityDigest = string.Empty });
        Assert.AreEqual(expected, CharacterCreationGearRules.ComputeAuthorityDigest(authority));
        long bytes = Allocations(() => CharacterCreationGearRules.ComputeAuthorityDigest(authority));
        Console.WriteLine($"Gear catalog digest warm allocation: {bytes:N0} bytes.");
        Assert.IsTrue(bytes < 256_000, $"Gear catalog digest allocated {bytes:N0} bytes after warmup.");
        options[0] = options[0] with { Name = "Changed after the first digest" };
        Assert.AreNotEqual(expected, CharacterCreationGearRules.ComputeAuthorityDigest(authority));
        Assert.AreEqual(CharacterCreationGearRules.Compute(authority with { AuthorityDigest = string.Empty }),
            CharacterCreationGearRules.ComputeAuthorityDigest(authority));
    }

    [TestMethod]
    public void Canonical_digest_writes_JSON_scalars_without_allocating_decoded_text_copies()
    {
        var state = State(128);
        var values = (Dictionary<string, string>)state.CharacterCreationFoundationDraft!.FollowUpValues;
        values["large"] = new string('x', 300_000) + "é😀<>&\"\\\r\n\t";
        string expected = LegacyDigest(state);
        Assert.AreEqual(expected, WorkspaceDocumentAuxiliaryStateDigest.Compute(state));
        Assert.AreEqual("sha256:" + expected,
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(state));
        long auxiliary = Allocations(() => WorkspaceDocumentAuxiliaryStateDigest.Compute(state));
        long foundation = Allocations(() => CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(state));
        Console.WriteLine($"Scalar traversal allocations: auxiliary={auxiliary}; foundation={foundation}.");
        Assert.IsTrue(auxiliary < 100_000, $"Auxiliary scalar traversal allocated {auxiliary:N0} bytes.");
        Assert.IsTrue(foundation < 100_000, $"Foundation scalar traversal allocated {foundation:N0} bytes.");
        values["large"] += "changed";
        Assert.AreNotEqual(expected, WorkspaceDocumentAuxiliaryStateDigest.Compute(state));
        Assert.AreEqual(LegacyDigest(state), WorkspaceDocumentAuxiliaryStateDigest.Compute(state));
        Assert.AreEqual("sha256:" + LegacyDigest(state),
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(state));
    }

    [TestMethod]
    public void Foundation_digest_preserves_escaped_scalar_values_and_numeric_spellings()
    {
        foreach (string json in new[]
        {
            """{"value":"\u0061\u002f\u0022\u005c\u000a","number":-0.00}""",
            """{"value":"\u00e9\uD83D\uDE00\u003c\u003e\u0026","number":1.234567890123456789e+100}""",
            """{"value":"é😀/\t\b\f\r\n","number":1E-100}""",
            """{"value":"","number":18446744073709551616}"""
        })
        {
            using var document = JsonDocument.Parse(json);
            string expected = "sha256:" + LegacyDigest(document.RootElement);
            Assert.AreEqual(expected,
                CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(document.RootElement));
        }
        using var escaped = JsonDocument.Parse("""{"value":"\u0061"}""");
        Assert.AreEqual(CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(new { value = "a" }),
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(escaped.RootElement));
        foreach (string json in new[] { """{"value":"\uD800"}""", """{"value":"\uDC00"}""" })
        {
            using var invalid = JsonDocument.Parse(json);
            Assert.ThrowsExactly<JsonException>(() => LegacyDigest(invalid.RootElement));
            Assert.ThrowsExactly<JsonException>(() =>
                CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(invalid.RootElement));
        }
    }

    private static CharacterCreationGearCatalogOption GearDigestOption(string xml) => new(
        "digest-gear", Guid.Parse("aaaaaaaa-1111-4111-8111-111111111111"), "Zoë 東京", "Gear", 12.50m, 3, 2,
        CharacterCreationGearLegality.Restricted, "SR5", "123", true, true, true, [], ["source-b", "source-a"],
        xml, "sha256:" + new string('a', 64), "sha256:" + new string('b', 64));

    private static CharacterCreationGearAuthority GearDigestAuthority(CharacterCreationGearCatalogOption[] options) => new(
        CharacterCreationGearSchemas.AuthorityV1, "sr5", "settings", 12, 4096, 1000000, options,
        ["source-z", "source-a"], [], true, "source", "profile", "rules", "runtime", "old-authority-digest");

    private static WorkspaceDocumentAuxiliaryState State(int count)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = count - 1; i >= 0; i--)
            values.Add("choice-" + i, new string('x', 4096) + "Zoë 東京 😀 e\u0301 é <>&\"\\\r\n\t");
        return new(new CharacterCreationFoundationDraftLedger(
            CharacterCreationFoundationSchemas.DraftLedgerV1, new("digest-fixture"), 2, 1,
            "sha256:" + new string('a', 64), "sha256:" + new string('b', 64), "Human",
            new("nationality", null), [], [], values, ["source-z", "source-a"], "compiled", false, ""));
    }

    // Exercise the existing internal boundary without widening the production
    // API. A typed delegate preserves the original exception and allocation
    // behavior; reflection and delegate creation happen once per input type.
    private static string ComputeLifestyleDigest<T>(T value) => LifestyleDigest<T>.Compute(value);

    private static class LifestyleDigest<T>
    {
        public static readonly Func<T, string> Compute = typeof(CharacterCreationLifestylesRules).Assembly
            .GetType("Chummer.Contracts.Characters.CharacterCreationLifestylesDigest", throwOnError: true)!
            .GetMethod("Compute")!.MakeGenericMethod(typeof(T)).CreateDelegate<Func<T, string>>();
    }

    private static long Allocations(Func<string> action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        string digest = action();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(digest);
        return bytes;
    }

    // Independent retained pre-streaming implementation: changing the hash's
    // wire format would invalidate persisted draft/receipt/archive authority.
    private static string LegacyDigest<T>(T value)
    {
        JsonElement root = JsonSerializer.SerializeToElement(value);
        ArrayBufferWriter<byte> buffer = new();
        using (var writer = new Utf8JsonWriter(buffer)) WriteCanonical(root, writer);
        return Convert.ToHexStringLower(SHA256.HashData(buffer.WrittenSpan));
    }

    private static void WriteCanonical(JsonElement value, Utf8JsonWriter writer)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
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
            case JsonValueKind.String: writer.WriteStringValue(value.GetString()); break;
            case JsonValueKind.Number: writer.WriteRawValue(value.GetRawText(), skipInputValidation: true); break;
            case JsonValueKind.True: writer.WriteBooleanValue(true); break;
            case JsonValueKind.False: writer.WriteBooleanValue(false); break;
            case JsonValueKind.Null:
            case JsonValueKind.Undefined: writer.WriteNullValue(); break;
            default: throw new InvalidOperationException();
        }
    }
}
