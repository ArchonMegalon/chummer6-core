using System;
using System.Buffers;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationSkillsDigestStreamingTests
{
    [TestMethod]
    public void Streaming_digest_preserves_materialized_bytes_and_fresh_mutable_values()
    {
        using var raw = JsonDocument.Parse("{\"z\":1.2300,\"a\":[1e+20,-0,true,null,\"é<&\\\\\"]}");
        var mutable = new List<string> { new('x', 300_000), "<character>é & Ω</character>" };
        object?[] values = [null, "", "\ud83d\ude80\r\n\t<>&\"", 1.2300m, raw.RootElement,
            new { Z = mutable, A = new { Null = (string?)null, Flag = false, Number = -12.50m } }];
        foreach (var value in values)
            Assert.AreEqual(MaterializedDigest(value), CharacterCreationSkillsDigest.Compute(value));
        foreach (string value in new[] { mutable[0], mutable[1], "\ud800", "\ud83d\ude80\r\n\t<>&\"" })
            Assert.AreEqual(MaterializedDigest(value), CharacterCreationSkillsDigest.Compute(value));
        string before = CharacterCreationSkillsDigest.Compute(mutable);
        mutable[1] = "changed source";
        Assert.AreNotEqual(before, CharacterCreationSkillsDigest.Compute(mutable));
        Assert.AreEqual(MaterializedDigest(mutable), CharacterCreationSkillsDigest.Compute(mutable));
        mutable[1] = "<character>é & Ω</character>";
        Assert.AreEqual(before, CharacterCreationSkillsDigest.Compute(mutable));
        Assert.AreEqual(MaterializedDigest<string?>(null), CharacterCreationSkillsDigest.Compute<string?>(null));
    }

    // The pre-change materialization path is the byte oracle. Invoke the shared
    // canonical writer so this test isolates document lifetime and streaming,
    // including large strings, numeric spelling and the declared serializer type.
    private static string MaterializedDigest<T>(T value)
    {
        JsonElement element = JsonSerializer.SerializeToElement(value);
        var bytes = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(bytes))
            typeof(CharacterCreationSkillsDigest).GetMethod("WriteCanonical", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [element, writer]);
        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes.WrittenSpan));
    }
}
