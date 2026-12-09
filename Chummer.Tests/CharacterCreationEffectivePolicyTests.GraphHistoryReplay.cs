using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using K = Chummer.Contracts.Characters.CharacterCreationCompleteObligationKind;
using C = Chummer.Contracts.Characters.CharacterCreationCompleteCoverage;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow("graph352", "CHUMMER_GRAPH352_REPLAY_PATH",
        "1775a17fa9bebe1d84b0e0a6076659f5ce73fa8fbfd298ee597a1e5c76b9cae3", 9)]
    [DataRow("history540", "CHUMMER_V1_HISTORY540_REPLAY",
        "349c59dae9f1800c69c04ae5fe15b063a0a90091468405e490d97ec955748de8", 17)]
    public void CompletionHistory_Packaged_inputs_preserve_frozen_bytes(
        string name, string environmentVariable, string manifestDigest, int payloads)
    {
        using var fixture = OpenCompletionHistory(name, environmentVariable);
        byte[] manifest = fixture.Read("sha256.json");
        Assert.AreEqual(manifestDigest, Convert.ToHexString(SHA256.HashData(manifest)).ToLowerInvariant());
        var hashes = JsonSerializer.Deserialize<SortedDictionary<string, string>>(manifest)!;
        Assert.AreEqual(payloads, hashes.Count);
        foreach (var row in hashes)
            Assert.AreEqual(row.Value, Convert.ToHexString(SHA256.HashData(fixture.Read(row.Key))).ToLowerInvariant(), row.Key);
        CollectionAssert.AreEqual(manifest, fixture.Read("sha256.json"));
    }

    // PHASE 2 ONLY, after graph integration. Read-only: no Capture, encoding,
    // witness digest recomputation, current source resolution, or fixture writing.
    [TestMethod]
    public void Complete352_History_phase2_replay_exact_pre_graph_V2_bytes()
    {
        using var fixture = OpenCompletionHistory("graph352", "CHUMMER_GRAPH352_REPLAY_PATH");
        byte[] manifestBytes = fixture.Read("sha256.json");
        Assert.AreEqual("1775a17fa9bebe1d84b0e0a6076659f5ce73fa8fbfd298ee597a1e5c76b9cae3",
            Convert.ToHexString(SHA256.HashData(manifestBytes)).ToLowerInvariant(), "Pinned pre-graph baseline.");
        var hashes = JsonSerializer.Deserialize<SortedDictionary<string, string>>(manifestBytes)!;
        var originalOptions = new JsonSerializerOptions();
        originalOptions.Converters.Add(new HistoricalWorkspaceDocumentReader352());
        var original = JsonSerializer.Deserialize<WorkspaceStoredDocument>(Bytes("original.json"), originalOptions)!;
        Assert.AreEqual(Bytes("original.json"), JsonSerializer.Serialize(original));
        var inputs = Read<CharacterCreationCompletionReviewInputs>("inputs.json");
        var request = Read<CharacterCreationCompletionReviewRequest>("request.json");
        var archive = Read<CharacterCreationCompletionReplayArchive>("archive.json");
        Assert.AreEqual(CharacterCreationCompleteAssessment.SchemaV2, request.CompleteAssessmentSchema);
        Assert.IsTrue(CharacterCreationCompletionReplayCodec.TryDecode(archive, out var bootstrap, out var witness));
        Assert.AreEqual(Bytes("bootstrap.json"), JsonSerializer.Serialize(bootstrap));
        Assert.AreEqual(Bytes("witness.json"), JsonSerializer.Serialize(witness));
        Assert.AreEqual(Bytes("assessment.json"), JsonSerializer.Serialize(witness.CompleteAssessment));
        var full = CharacterCreationCompletionReviewService.Review(inputs, request);
        Assert.AreEqual(Bytes("review.json"), JsonSerializer.Serialize(full));
        var replay = CharacterCreationSelectedCompletionEvaluator.Replay(original, bootstrap, witness, request);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, replay.Outcome, string.Join(",", replay.Blockers));
        Assert.AreEqual(Bytes("replay.json"), JsonSerializer.Serialize(replay));
        Assert.AreEqual(Bytes("assessment.json"), JsonSerializer.Serialize(replay.Value!.CompleteAssessment));
        var graph = replay.Value.CompleteAssessment!.Obligations.Where(row => row.Kind == K.ActiveGraph).ToArray();
        Assert.AreEqual(8, graph.Length);
        Assert.IsTrue(graph.All(row => row.Coverage == C.Unresolved && row.EvaluationDigest is null));
        Assert.AreEqual(Bytes("original.json"), JsonSerializer.Serialize(original));
        Assert.AreEqual(Bytes("request.json"), JsonSerializer.Serialize(request));
        Assert.AreEqual(Bytes("witness.json"), JsonSerializer.Serialize(witness));
        foreach (string name in hashes.Keys) _ = Bytes(name);
        CollectionAssert.AreEqual(manifestBytes, fixture.Read("sha256.json"));

        T Read<T>(string name) => JsonSerializer.Deserialize<T>(Bytes(name))!;
        string Bytes(string name)
        {
            byte[] bytes = fixture.Read(name);
            Assert.AreEqual(hashes[name], Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), name);
            return Encoding.UTF8.GetString(bytes);
        }
    }

    // Both replay suites consume the original synthetic captures. This transport never
    // invokes a producer, resolves current catalogues, extracts files, or reseals bytes.
    private static CompletionHistoryFixture OpenCompletionHistory(string name, string environmentVariable)
    {
        string? directory = Environment.GetEnvironmentVariable(environmentVariable);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Assert.IsTrue(Path.IsPathFullyQualified(directory), "Historical fixture override must be absolute.");
            Assert.IsTrue(Directory.Exists(directory), "Historical fixture override is missing.");
            return new(directory, null);
        }
        string testDirectory = Path.GetDirectoryName(typeof(CharacterCreationEffectivePolicyTests).Assembly.Location)!;
        string archive = Path.Combine(testDirectory, "TestFiles", "CompletionHistory", name + ".zip");
        Assert.IsTrue(File.Exists(archive), "Missing checked-in completion history archive: " + name);
        return new(null, ZipFile.OpenRead(archive));
    }

    private sealed class CompletionHistoryFixture(string? directory, ZipArchive? archive) : IDisposable
    {
        public byte[] Read(string name)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(name));
            Assert.IsFalse(name.Contains('/') || name.Contains('\\') || name is "." or "..");
            Assert.AreEqual(Path.GetFileName(name), name);
            if (directory is not null) return File.ReadAllBytes(Path.Combine(directory, name));
            var matches = archive!.Entries.Where(entry => entry.FullName == name).ToArray();
            Assert.AreEqual(1, matches.Length, "Missing or duplicate historical payload: " + name);
            Assert.IsTrue(matches[0].Length <= 16 * 1024 * 1024, "Historical payload exceeds its bound.");
            using var input = matches[0].Open();
            using var output = new MemoryStream();
            input.CopyTo(output);
            return output.ToArray();
        }

        public void Dispose() => archive?.Dispose();
    }

    // Test-only materialization of the original serialized state. WorkspaceDocument has
    // several public constructors; this does not change its production serialization contract.
    private sealed class HistoricalWorkspaceDocumentReader352 : JsonConverter<WorkspaceDocument>
    {
        public override WorkspaceDocument Read(ref Utf8JsonReader reader, Type typeToConvert,
            JsonSerializerOptions options)
        {
            using var json = JsonDocument.ParseValue(ref reader);
            var root = json.RootElement;
            var state = root.GetProperty("State");
            var restored = new WorkspaceDocumentState(state.GetProperty("RulesetId").GetString()!,
                state.GetProperty("SchemaVersion").GetInt32(), state.GetProperty("PayloadKind").GetString()!,
                state.GetProperty("Payload").GetString()!)
            {
                AuxiliaryState = state.GetProperty("AuxiliaryState").Deserialize<WorkspaceDocumentAuxiliaryState>(options)!
            };
            return new(restored, (WorkspaceDocumentFormat)root.GetProperty("Format").GetInt32());
        }

        public override void Write(Utf8JsonWriter writer, WorkspaceDocument value, JsonSerializerOptions options)
            => throw new NotSupportedException("Historical fixture reader must not write or reseal fixtures.");
    }
}
